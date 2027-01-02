using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using splitzy_dotnet.DTO;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Models;
using splitzy_dotnet.Services;
using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace splitzy_dotnet.Controllers
{
    /// <summary>
    /// #236: joining a group with an invite link, leaving it and removing members; #284: renaming it. Refusals are
    /// <c>{ success: false, code, message }</c>. Every write runs under the group lock, like the expense writes. Membership is
    /// checked before it, so outsiders can't hold up a group, and again under it.
    /// </summary>
    [Authorize]
    [EnableRateLimiting("per-user")]
    [ApiController]
    [Route("api/Group")]
    public class GroupMembershipController : ControllerBase
    {
        private readonly SplitzyContext _context;
        private readonly ILogger<GroupMembershipController> _logger;
        private readonly ISplitzyConfig _config;
        private readonly IConfiguration? _configuration;

        public GroupMembershipController(SplitzyContext context, ILogger<GroupMembershipController> logger, ISplitzyConfig config,
            IConfiguration? configuration = null)
        {
            _configuration = configuration;
            _context = context;
            _logger = logger;
            _config = config;
        }

        // ---------- the link ----------
        // These answers contain the token, so no [Idempotent]: it would store them, and only the hash may be stored.

        /// <summary>
        /// The group's invite link, for any member. Creates the first one and replaces an expired one; asking for a link
        /// that still works doesn't extend it. After a disable the answer is <c>enabled: false</c> until someone who may
        /// manage the link resets it.
        /// </summary>
        [HttpPost("{groupId:int}/invite-link")]
        public async Task<IActionResult> GetInviteLink(int groupId)
        {
            int userId = HttpContext.GetCurrentUserId();
            if (await FindMembersGroupAsync(groupId, userId) == null)
                return NotAMember();

            using var tx = await _context.Database.BeginTransactionAsync();
            await _context.LockGroupAsync(groupId); // calls at once must not each make a new link

            var group = await FindMembersGroupAsync(groupId, userId);
            if (group == null)
                return NotAMember();

            var link = await _context.GroupInviteLinks.FirstOrDefaultAsync(l => l.GroupId == groupId);
            if (link == null)
                link = AddLink(groupId, userId);
            else if (link.DisabledAt == null && link.ExpiresAt <= DateTime.UtcNow)
                Renew(link, userId);
            else if (link.DisabledAt == null)
            {
                link.ExpiresAt ??= DateTime.UtcNow + GroupInviteLink.Lifetime; // made before links expired
                if (JWTService.HashToken(TokenFor(link.LinkId)) != link.TokenHash)
                {
                    // Made with another key, so its token can't be shown any more. The old link worked until now and stops
                    // working here; its limits stay.
                    SetNewToken(link);
                    _logger.LogWarning("Invite link of group {GroupId} replaced: the key for invite links has changed", groupId);
                }
            }
            await _context.SaveChangesAsync();
            await tx.CommitAsync();

            return Ok(LinkResponse(group, userId, link));
        }

        /// <summary>Makes a new link; the old one stops working. Also turns a disabled link back on.</summary>
        [HttpPost("{groupId:int}/invite-link/reset")]
        public Task<IActionResult> ResetInviteLink(int groupId) => ManageLinkAsync(groupId, "reset", Renew);

        [HttpDelete("{groupId:int}/invite-link")]
        public Task<IActionResult> DisableInviteLink(int groupId) =>
            ManageLinkAsync(groupId, "disable", (link, _) => link.DisabledAt ??= DateTime.UtcNow);

        private async Task<IActionResult> ManageLinkAsync(int groupId, string what, Action<GroupInviteLink, int> change)
        {
            int userId = HttpContext.GetCurrentUserId();
            if (await FindMembersGroupAsync(groupId, userId) == null)
                return NotAMember();

            using var tx = await _context.Database.BeginTransactionAsync();
            await _context.LockGroupAsync(groupId);

            var group = await FindMembersGroupAsync(groupId, userId);
            if (group == null)
                return NotAMember();
            if (!group.InviteLinkCanBeManagedBy(userId))
                return OnlyTheCreator($"{what} the invite link");

            // Disabling before the first link exists creates it too, so nobody else can turn it on by asking for it
            var link = await _context.GroupInviteLinks.FirstOrDefaultAsync(l => l.GroupId == groupId) ?? AddLink(groupId, userId);
            change(link, userId);
            await _context.SaveChangesAsync();
            await tx.CommitAsync();
            _logger.LogInformation("Invite link of group {GroupId}: {Change} by {UserId}", groupId, what, userId);

            return Ok(LinkResponse(group, userId, link));
        }

        // ---------- joining ----------

        /// <summary>What someone sees before joining: the group's name, its creator's first name and the member count.</summary>
        [HttpPost("join/preview")]
        public async Task<IActionResult> PreviewInvite([FromBody] InviteTokenRequest request)
        {
            int userId = HttpContext.GetCurrentUserId();
            var hash = JWTService.HashToken(request.Token);

            var found = await _context.GroupInviteLinks
                .AsNoTracking()
                .Where(l => l.TokenHash == hash && l.DisabledAt == null)
                .Select(l => new
                {
                    // Only the columns needed
                    Link = new GroupInviteLink { GroupId = l.GroupId, ExpiresAt = l.ExpiresAt, MaxUses = l.MaxUses, UseCount = l.UseCount },
                    l.Group.Name,
                    l.Group.Currency,
                    Creator = _context.Users.Where(u => u.UserId == l.Group.CreatedByUserId).Select(u => u.Name).FirstOrDefault(),
                    MemberCount = _context.GroupMembers.Count(gm => gm.GroupId == l.GroupId),
                    AlreadyMember = _context.GroupMembers.Any(gm => gm.GroupId == l.GroupId && gm.UserId == userId)
                })
                .FirstOrDefaultAsync();

            if (found == null)
                return InvalidLink();
            if (!found.AlreadyMember && WhyNotJoinable(found.Link, found.MemberCount) is { } refusal)
                return refusal;

            return Ok(new
            {
                GroupName = found.Name,
                found.Currency,
                CreatorFirstName = found.Creator?.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(),
                found.MemberCount,
                found.AlreadyMember,
                GroupId = found.AlreadyMember ? found.Link.GroupId : (int?)null
            });
        }

        [HttpPost("join")]
        [Idempotent]
        public async Task<IActionResult> JoinGroup([FromBody] InviteTokenRequest request)
        {
            int userId = HttpContext.GetCurrentUserId();
            var hash = JWTService.HashToken(request.Token);

            var groupId = await _context.GroupInviteLinks
                .Where(l => l.TokenHash == hash && l.DisabledAt == null)
                .Select(l => (int?)l.GroupId)
                .FirstOrDefaultAsync();
            if (groupId == null)
                return InvalidLink();

            using var tx = await _context.Database.BeginTransactionAsync();
            await _context.LockGroupAsync(groupId.Value);

            // Read under the lock: the link may just have been reset, or the last place taken
            var link = await _context.GroupInviteLinks
                .Include(l => l.Group)
                .FirstOrDefaultAsync(l => l.TokenHash == hash && l.DisabledAt == null);
            if (link == null)
                return InvalidLink();

            var alreadyMember = await _context.GroupMembers.AnyAsync(gm => gm.GroupId == groupId && gm.UserId == userId);
            if (!alreadyMember)
            {
                if (WhyNotJoinable(link, await _context.GroupMembers.CountAsync(gm => gm.GroupId == groupId)) is { } refusal)
                    return refusal;

                if (!await _context.HoldAccountAsync(userId))
                    return Refuse(StatusCodes.Status401Unauthorized, "SESSION_ENDED", "This session has ended. Sign in again.");

                _context.GroupMembers.Add(new GroupMember
                {
                    GroupId = link.GroupId,
                    UserId = userId,
                    JoinedAt = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified)
                });
                _context.GroupBalances.Add(new GroupBalance { GroupId = link.GroupId, UserId = userId, NetBalance = 0 });
                link.UseCount++;
                Log(link.GroupId, userId, "JoinGroup", "via link");
                await _context.SaveChangesAsync();
                await tx.CommitAsync();
                _logger.LogInformation("User {UserId} joined group {GroupId} via link", userId, link.GroupId);
            }

            return Ok(new { link.GroupId, GroupName = link.Group.Name, AlreadyMember = alreadyMember });
        }

        // ---------- leaving ----------

        [HttpPost("{groupId:int}/leave")]
        [Idempotent]
        public Task<IActionResult> LeaveGroup(int groupId) => EndMembershipAsync(groupId, HttpContext.GetCurrentUserId());

        /// <summary>Removes a member; only for the group's creator. Groups without a recorded creator: nobody can.</summary>
        [HttpDelete("{groupId:int}/members/{userId:int}")]
        [Idempotent]
        public Task<IActionResult> RemoveMember(int groupId, int userId) => EndMembershipAsync(groupId, userId, byCreator: true);

        private async Task<IActionResult> EndMembershipAsync(int groupId, int memberId, bool byCreator = false)
        {
            int callerId = HttpContext.GetCurrentUserId();
            if (await FindMembersGroupAsync(groupId, callerId) == null)
                return NotAMember();

            using var tx = await _context.Database.BeginTransactionAsync();

            // Expenses and settlements take the same lock, so the balance below can't change before the commit
            await _context.LockGroupAsync(groupId);

            var group = await FindMembersGroupAsync(groupId, callerId);
            if (group == null)
                return NotAMember();
            if (byCreator && !group.MembersCanBeRemovedBy(callerId))
                return OnlyTheCreator("remove members");

            var member = await _context.GroupMembers
                .Include(gm => gm.User)
                .FirstOrDefaultAsync(gm => gm.GroupId == groupId && gm.UserId == memberId);
            if (member == null)
                return Refuse(StatusCodes.Status404NotFound, "MEMBER_NOT_FOUND", "This person is not in the group.");

            if (!await _context.GroupMembers.AnyAsync(gm => gm.GroupId == groupId && gm.UserId != memberId))
                return Refuse(StatusCodes.Status409Conflict, "LAST_MEMBER", "You are the only member. Delete the group instead.");
            if (group.CreatedByUserId == memberId)
                return Refuse(StatusCodes.Status409Conflict, "CREATOR_CANNOT_LEAVE",
                    "You created this group, so you can't leave it while others are in it. Delete the group instead.");

            var self = memberId == callerId;
            var balance = await _context.GroupBalances.FirstOrDefaultAsync(b => b.GroupId == groupId && b.UserId == memberId);
            if (balance != null && balance.NetBalance != 0)
            {
                var amount = balance.NetBalance;
                var who = (self, amount < 0) switch
                {
                    (true, true) => "You owe",
                    (true, false) => "You are owed",
                    (false, true) => $"{member.User.Name} owes",
                    (false, false) => $"{member.User.Name} is owed"
                };
                return Refuse(StatusCodes.Status409Conflict, "BALANCE_NOT_SETTLED",
                    $"{who} {Currency.Symbol(group.Currency)}{Math.Abs(amount).ToString("0.00", CultureInfo.InvariantCulture)} in this group. Settle up first.", amount);
            }

            _context.GroupMembers.Remove(member);
            if (balance != null)
                _context.GroupBalances.Remove(balance);
            if (self)
                Log(groupId, callerId, "LeaveGroup", "the group");
            else
                Log(groupId, callerId, "RemoveMember", ActivityLog.RemovedUser(memberId));
            await _context.SaveChangesAsync();
            await tx.CommitAsync();
            _logger.LogInformation("User {MemberId} taken out of group {GroupId} by {UserId}", memberId, groupId, callerId);

            return Ok(new { Success = true, Message = self ? "You left the group." : $"{member.User.Name} was removed from the group." });
        }

        // ---------- restoring ----------

        /// <summary>
        /// Brings back a deleted group with everything in it, for the same people as deleting, until
        /// <see cref="Group.DeletedRetention"/> is over. <c>restored: false</c> when it is there already.
        /// </summary>
        [HttpPost("{groupId:int}/restore")]
        [Idempotent]
        public async Task<IActionResult> RestoreGroup(int groupId)
        {
            int userId = HttpContext.GetCurrentUserId();
            var since = Group.RestorableSince();
            var mine = _context.Groups.IgnoreQueryFilters().Where(g => g.GroupId == groupId
                && (g.DeletedAt == null || g.DeletedAt > since) && g.GroupMembers.Any(gm => gm.UserId == userId));

            // Before the lock, so outsiders can't hold up a group
            if (!await mine.AnyAsync())
                return NotRestorable();

            using var tx = await _context.Database.BeginTransactionAsync();
            await _context.LockGroupAsync(groupId);

            var group = await mine.FirstOrDefaultAsync();
            if (group == null)
                return NotRestorable(); // erased meanwhile
            if (!group.CanBeDeletedBy(userId))
                return OnlyTheCreator("restore it");

            var restored = group.DeletedAt != null;
            if (restored)
            {
                group.DeletedAt = null;
                Log(groupId, userId, "RestoreGroup", group.Name);
                await _context.SaveChangesAsync();
                await tx.CommitAsync();
                _logger.LogInformation("Group {GroupId} restored by {UserId}", groupId, userId);
            }

            return Ok(new { Success = true, Message = restored ? "Group restored." : "The group is already there.", GroupName = group.Name, Restored = restored });
        }

        /// <summary>One answer for a group that is gone for good and one of other people.</summary>
        private ObjectResult NotRestorable() =>
            Refuse(StatusCodes.Status404NotFound, "GROUP_NOT_FOUND", "This group can't be restored any more.");

        // ---------- renaming ----------

        /// <summary>For the same people as deleting the group. Spaces around the name are dropped; the name it has already changes nothing.</summary>
        [HttpPut("{groupId:int}/name")]
        [Idempotent]
        public async Task<IActionResult> RenameGroup(int groupId, [FromBody] GroupDTO.RenameGroupRequest request)
        {
            int userId = HttpContext.GetCurrentUserId();
            if (await FindMembersGroupAsync(groupId, userId) == null)
                return NotAMember();

            var name = request.GroupName.Trim();
            if (Group.WhyNotNamed(name) is { } problem)
                return Refuse(StatusCodes.Status400BadRequest, "INVALID_NAME", problem);

            using var tx = await _context.Database.BeginTransactionAsync();
            await _context.LockGroupAsync(groupId);

            // Tracked, and read under the lock: the log needs the name that is replaced
            var group = await _context.Groups
                .FirstOrDefaultAsync(g => g.GroupId == groupId && g.GroupMembers.Any(gm => gm.UserId == userId));
            if (group == null)
                return NotAMember();
            if (!group.CanBeRenamedBy(userId))
                return OnlyTheCreator("rename it");

            if (group.Name.Trim() != name)
            {
                // Shown as: Ann renamed "Goa" to "Goa trip"
                Log(groupId, userId, "RenameGroup", $"\"{group.Name}\" to \"{name}\"");
                group.Name = name;
                await _context.SaveChangesAsync();
                await tx.CommitAsync();
                _logger.LogInformation("Group {GroupId} renamed by {UserId}", groupId, userId);
            }

            return Ok(new { Success = true, Message = "Group renamed.", GroupName = group.Name });
        }

        // ---------- currency ----------

        /// <summary>
        /// For the same people as renaming, until the group's first expense or payment: amounts are never converted. The
        /// currency it has already changes nothing.
        /// </summary>
        [HttpPut("{groupId:int}/currency")]
        [Idempotent]
        public async Task<IActionResult> ChangeCurrency(int groupId, [FromBody] GroupDTO.ChangeCurrencyRequest request)
        {
            int userId = HttpContext.GetCurrentUserId();
            if (await FindMembersGroupAsync(groupId, userId) == null)
                return NotAMember();

            using var tx = await _context.Database.BeginTransactionAsync();
            // Expenses are added under the same lock, so none can come in between the check and the change
            await _context.LockGroupAsync(groupId);

            var group = await _context.Groups
                .FirstOrDefaultAsync(g => g.GroupId == groupId && g.GroupMembers.Any(gm => gm.UserId == userId));
            if (group == null)
                return NotAMember();
            if (!group.CanBeRenamedBy(userId))
                return OnlyTheCreator("change its currency");

            if (group.Currency != request.Currency)
            {
                if (!Currency.Allowed(_configuration).Contains(request.Currency))
                    return Refuse(StatusCodes.Status400BadRequest, "INVALID_CURRENCY", "This currency is not available.");
                if (await _context.EverHadMoneyAsync(groupId))
                    return Refuse(StatusCodes.Status409Conflict, "CURRENCY_LOCKED",
                        "The currency can't be changed any more: this group has had an expense or a payment.");

                // Shown as: Ann updated "the currency from INR to USD"
                Log(groupId, userId, "ChangeCurrency", $"the currency from {group.Currency} to {request.Currency}");
                group.Currency = request.Currency;
                await _context.SaveChangesAsync();
                await tx.CommitAsync();
                _logger.LogInformation("Currency of group {GroupId} changed to {Currency} by {UserId}", groupId, group.Currency, userId);
            }

            return Ok(new { Success = true, Message = "Currency changed.", group.Currency });
        }

        // ---------- shared ----------

        /// <summary>The group if the user is in it. Null also when it doesn't exist, so outsiders can't tell which.</summary>
        private Task<Group?> FindMembersGroupAsync(int groupId, int userId) =>
            _context.Groups.AsNoTracking()
                .FirstOrDefaultAsync(g => g.GroupId == groupId && g.GroupMembers.Any(gm => gm.UserId == userId));

        private GroupInviteLink AddLink(int groupId, int userId)
        {
            var link = new GroupInviteLink { GroupId = groupId };
            Renew(link, userId);
            _context.GroupInviteLinks.Add(link);
            return link;
        }

        /// <summary>Makes it a new link: new token and lifetime, not used yet, turned on.</summary>
        private void Renew(GroupInviteLink link, int userId)
        {
            var now = DateTime.UtcNow;
            SetNewToken(link);
            (link.CreatedByUserId, link.CreatedAt) = (userId, now);
            (link.ExpiresAt, link.MaxUses, link.UseCount, link.DisabledAt) = (now + GroupInviteLink.Lifetime, null, 0, null);
        }

        private void SetNewToken(GroupInviteLink link)
        {
            link.LinkId = new Guid(RandomNumberGenerator.GetBytes(16));
            link.TokenHash = JWTService.HashToken(TokenFor(link.LinkId));
        }

        /// <summary>
        /// The link's token: 128 bits, URL-safe, made from the random id with the server's key. So any member can be shown
        /// the link again, while the database (id and hash) is not enough to use it.
        /// </summary>
        private string TokenFor(Guid linkId) =>
            Base64Url.EncodeToString(HMACSHA256.HashData(
                Encoding.UTF8.GetBytes(string.IsNullOrWhiteSpace(_config.InviteLinks.Key) ? _config.Jwt.Key : _config.InviteLinks.Key),
                Encoding.UTF8.GetBytes($"group-invite:{linkId:N}")).AsSpan(0, 16));

        private object LinkResponse(Group group, int userId, GroupInviteLink link)
        {
            var token = link.DisabledAt == null ? TokenFor(link.LinkId) : null;
            return new
            {
                Enabled = token != null,
                Url = token == null ? null : _config.App.FrontendUrl($"join/{token}"),
                Token = token,
                ExpiresAt = token == null ? null : link.ExpiresAt,
                CanManage = group.InviteLinkCanBeManagedBy(userId)
            };
        }

        private ObjectResult? WhyNotJoinable(GroupInviteLink link, int memberCount) =>
            link.ExpiresAt <= DateTime.UtcNow ? Refuse(StatusCodes.Status410Gone, "LINK_EXPIRED", "This invite link has expired. Ask for a new one.")
            : link.UseCount >= link.MaxUses ? Refuse(StatusCodes.Status410Gone, "LINK_USED_UP", "This invite link has been used up. Ask for a new one.")
            : memberCount >= Group.MaxMembers ? Refuse(StatusCodes.Status409Conflict, "GROUP_FULL", $"This group is full ({Group.MaxMembers} members).")
            : null;

        private void Log(int groupId, int userId, string action, string description) =>
            _context.ActivityLogs.Add(new ActivityLog
            {
                GroupId = groupId,
                UserId = userId,
                ActionType = action,
                Description = description,
                CreatedAt = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified)
            });

        /// <summary>One answer for unknown, reset and disabled links, so trying tokens tells nothing.</summary>
        private ObjectResult InvalidLink() =>
            Refuse(StatusCodes.Status404NotFound, "LINK_INVALID", "This invite link is no longer valid. Ask for a new one.");

        private ObjectResult NotAMember() =>
            Refuse(StatusCodes.Status403Forbidden, "NOT_ALLOWED", "You are not in this group.");

        private ObjectResult OnlyTheCreator(string what) =>
            Refuse(StatusCodes.Status403Forbidden, "NOT_ALLOWED", $"Only the person who created this group can {what}.");

        private ObjectResult Refuse(int status, string code, string message, decimal? amount = null) =>
            StatusCode(status, amount == null
                ? new { Success = false, Code = code, Message = message }
                : new { Success = false, Code = code, Message = message, Amount = amount });
    }
}
