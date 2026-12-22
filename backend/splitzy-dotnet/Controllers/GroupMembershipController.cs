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
    /// #236: joining a group with an invite link, leaving it and removing members. Refusals are
    /// <c>{ success: false, code, message }</c>. Every write runs under the group lock, like the expense writes.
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

        public GroupMembershipController(SplitzyContext context, ILogger<GroupMembershipController> logger, ISplitzyConfig config)
        {
            _context = context;
            _logger = logger;
            _config = config;
        }

        // ---------- the link ----------
        // These answers contain the token, so no [Idempotent]: it would store them, and only the hash may be stored.

        /// <summary>
        /// The group's invite link, for any member. Creates the first one. After a disable the answer is
        /// <c>enabled: false</c> until someone who may manage the link resets it.
        /// </summary>
        [HttpPost("{groupId:int}/invite-link")]
        public async Task<IActionResult> GetInviteLink(int groupId)
        {
            int userId = HttpContext.GetCurrentUserId();
            using var tx = await _context.Database.BeginTransactionAsync();
            await _context.LockGroupAsync(groupId); // two first calls at once must not create two links

            var group = await FindMembersGroupAsync(groupId, userId);
            if (group == null)
                return NotAMember();

            var link = await ActiveLinkAsync(groupId);
            if (link == null && await _context.GroupInviteLinks.AnyAsync(l => l.GroupId == groupId))
                return Ok(LinkResponse(group, userId, null));

            // The hash differs once Jwt:Key was changed: the old link can't be shown any more, so replace it
            if (link == null || JWTService.HashToken(TokenFor(link.Id)) != link.TokenHash)
            {
                link = await ReplaceLinkAsync(groupId, userId, link);
                await tx.CommitAsync();
            }

            return Ok(LinkResponse(group, userId, link));
        }

        /// <summary>Makes a new link; the old one stops working. Also turns a disabled link back on.</summary>
        [HttpPost("{groupId:int}/invite-link/reset")]
        public async Task<IActionResult> ResetInviteLink(int groupId)
        {
            int userId = HttpContext.GetCurrentUserId();
            using var tx = await _context.Database.BeginTransactionAsync();
            await _context.LockGroupAsync(groupId);

            var group = await FindMembersGroupAsync(groupId, userId);
            if (group == null)
                return NotAMember();
            if (!group.InviteLinkCanBeManagedBy(userId))
                return OnlyTheCreator("reset the invite link");

            var link = await ReplaceLinkAsync(groupId, userId, await ActiveLinkAsync(groupId));
            await tx.CommitAsync();
            _logger.LogInformation("Invite link of group {GroupId} reset by {UserId}", groupId, userId);

            return Ok(LinkResponse(group, userId, link));
        }

        [HttpDelete("{groupId:int}/invite-link")]
        public async Task<IActionResult> DisableInviteLink(int groupId)
        {
            int userId = HttpContext.GetCurrentUserId();
            using var tx = await _context.Database.BeginTransactionAsync();
            await _context.LockGroupAsync(groupId);

            var group = await FindMembersGroupAsync(groupId, userId);
            if (group == null)
                return NotAMember();
            if (!group.InviteLinkCanBeManagedBy(userId))
                return OnlyTheCreator("disable the invite link");

            // Without any link yet, make one to disable: otherwise the next member to ask would create a working one
            var link = await ActiveLinkAsync(groupId);
            if (link == null && !await _context.GroupInviteLinks.AnyAsync(l => l.GroupId == groupId))
                link = await ReplaceLinkAsync(groupId, userId, null);
            if (link != null)
                link.RevokedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();
            await tx.CommitAsync();
            _logger.LogInformation("Invite link of group {GroupId} disabled by {UserId}", groupId, userId);

            return Ok(LinkResponse(group, userId, null));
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
                .Where(l => l.TokenHash == hash && l.RevokedAt == null)
                .Select(l => new
                {
                    Link = l,
                    l.Group.Name,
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
                .Where(l => l.TokenHash == hash && l.RevokedAt == null)
                .Select(l => (int?)l.GroupId)
                .FirstOrDefaultAsync();
            if (groupId == null)
                return InvalidLink();

            using var tx = await _context.Database.BeginTransactionAsync();
            await _context.LockGroupAsync(groupId.Value);

            // Read under the lock: the link may just have been reset, or the last place taken
            var link = await _context.GroupInviteLinks
                .Include(l => l.Group)
                .FirstOrDefaultAsync(l => l.TokenHash == hash && l.RevokedAt == null);
            if (link == null)
                return InvalidLink();

            var alreadyMember = await _context.GroupMembers.AnyAsync(gm => gm.GroupId == groupId && gm.UserId == userId);
            if (!alreadyMember)
            {
                if (WhyNotJoinable(link, await _context.GroupMembers.CountAsync(gm => gm.GroupId == groupId)) is { } refusal)
                    return refusal;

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
                    $"{who} ₹{Math.Abs(amount).ToString("0.00", CultureInfo.InvariantCulture)} in this group. Settle up first.", amount);
            }

            _context.GroupMembers.Remove(member);
            if (balance != null)
                _context.GroupBalances.Remove(balance);
            if (self)
                Log(groupId, callerId, "LeaveGroup", "the group");
            else
                Log(groupId, callerId, "RemoveMember", member.User.Name);
            await _context.SaveChangesAsync();
            await tx.CommitAsync();
            _logger.LogInformation("User {MemberId} taken out of group {GroupId} by {UserId}", memberId, groupId, callerId);

            return Ok(new { Success = true, Message = self ? "You left the group." : $"{member.User.Name} was removed from the group." });
        }

        // ---------- shared ----------

        /// <summary>The group if the user is in it. Null also when it doesn't exist, so outsiders can't tell which.</summary>
        private Task<Group?> FindMembersGroupAsync(int groupId, int userId) =>
            _context.Groups.AsNoTracking()
                .FirstOrDefaultAsync(g => g.GroupId == groupId && g.GroupMembers.Any(gm => gm.UserId == userId));

        private Task<GroupInviteLink?> ActiveLinkAsync(int groupId) =>
            _context.GroupInviteLinks.FirstOrDefaultAsync(l => l.GroupId == groupId && l.RevokedAt == null);

        /// <summary>Revokes the active link, if any, and adds a new one. Call under the group lock.</summary>
        private async Task<GroupInviteLink> ReplaceLinkAsync(int groupId, int userId, GroupInviteLink? active)
        {
            if (active != null)
            {
                active.RevokedAt = DateTime.UtcNow;
                await _context.SaveChangesAsync(); // before the insert: the index allows one active link per group
            }

            var id = new Guid(RandomNumberGenerator.GetBytes(16));
            var link = new GroupInviteLink
            {
                Id = id,
                GroupId = groupId,
                TokenHash = JWTService.HashToken(TokenFor(id)),
                CreatedByUserId = userId,
                CreatedAt = DateTime.UtcNow
            };
            _context.GroupInviteLinks.Add(link);
            await _context.SaveChangesAsync();
            return link;
        }

        /// <summary>
        /// The link's token: 128 bits, URL-safe, made from the random id with the server's key. So any member can be shown
        /// the link again, while the database (id and hash) is not enough to use it.
        /// </summary>
        private string TokenFor(Guid linkId) =>
            Base64Url.EncodeToString(HMACSHA256.HashData(
                Encoding.UTF8.GetBytes(_config.Jwt.Key), Encoding.UTF8.GetBytes($"group-invite:{linkId:N}")).AsSpan(0, 16));

        private object LinkResponse(Group group, int userId, GroupInviteLink? link)
        {
            var token = link == null ? null : TokenFor(link.Id);
            return new
            {
                Enabled = token != null,
                Url = token == null ? null : _config.App.FrontendUrl($"join/{token}"),
                Token = token,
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
