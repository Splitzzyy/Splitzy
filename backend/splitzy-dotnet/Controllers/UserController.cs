using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using splitzy_dotnet.DTO;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Models;
using splitzy_dotnet.Services;
using splitzy_dotnet.Services.Interfaces;
using System.Text.Json;

namespace splitzy_dotnet.Controllers
{
    [Authorize]
    [EnableRateLimiting("per-user")]
    [ApiController]
    [Route("api/[controller]")]
    public class UserController : ControllerBase
    {
        private readonly SplitzyContext _context;
        private readonly ILogger<UserController> _logger;

        public UserController(SplitzyContext context, ILogger<UserController> logger)
        {
            _context = context;
            _logger = logger;
        }

        /// <summary>
        /// Retrieves the users the caller knows: the caller and everyone who shares a group with them.
        /// </summary>
        /// <remarks>Never the whole user table: that would expose every user's email address.</remarks>
        /// <param name="limit">Optional page size (at most 200). Without limit and offset, everyone is returned.</param>
        /// <param name="offset">Optional number of users to skip.</param>
        /// <returns>A list of users.</returns>
        [HttpGet("GetAllUsers")]
        [ProducesResponseType(typeof(List<LoginUserDTO>), 200)]
        [ProducesResponseType(500)]
        public async Task<ActionResult<List<LoginUserDTO>>> GetAll([FromQuery] int? limit = null, [FromQuery] int? offset = null)
        {
            int currentUserId = HttpContext.GetCurrentUserId();
            try
            {
                var myGroupIds = _context.GroupMembers
                    .Where(gm => gm.UserId == currentUserId)
                    .Select(gm => gm.GroupId);

                var users = await _context.Users
                    .Where(u => u.UserId == currentUserId ||
                                u.GroupMembers.Any(gm => myGroupIds.Contains(gm.GroupId)))
                    .OrderBy(u => u.UserId)
                    .Page(limit, offset)
                    .Select(u => new LoginUserDTO
                    {
                        Name = u.Name,
                        Email = u.Email,
                        CreatedAt = u.CreatedAt
                    })
                    .ToListAsync();

                return Ok(users);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error occurred while retrieving users");
                return StatusCode(500, "An error occurred while retrieving users.");
            }
        }

        /// <summary>
        /// Retrieves group and expense summary for a specific user.
        /// </summary>
        /// <returns>User's group and expense summary.</returns>
        [HttpGet("summary")]
        [ProducesResponseType(typeof(UserGroupExpenseDTO), 200)]
        [ProducesResponseType(404)]
        [ProducesResponseType(500)]
        public async Task<ActionResult<UserGroupExpenseDTO>> GetUserGroupSummary()
        {
            int currentUserId = HttpContext.GetCurrentUserId();
            try
            {
                var user = await _context.Users.FindAsync(currentUserId);
                if (user == null)
                {
                    _logger.LogError(
                       "User not found while fetching group summary. UserId={UserId}",
                       currentUserId);
                    return NotFound($"User with ID {currentUserId} not found.");
                }

                var groups = await _context.GroupMembers
                    .Where(gm => gm.UserId == currentUserId)
                    .Include(gm => gm.Group)
                    .Select(gm => new UserGroupInfo
                    {
                        GroupId = gm.GroupId,
                        GroupName = gm.Group.Name,
                        Currency = gm.Group.Currency,
                        JoinedAt = gm.JoinedAt
                    }).ToListAsync();

                // What the user paid themselves, also as one of several payers
                var totalsPaid = await _context.ExpensePayers
                    .Where(p => p.UserId == currentUserId)
                    .GroupBy(p => p.Expense.Group.Currency)
                    .Select(g => new CurrencyAmount { Currency = g.Key, Amount = g.Sum(p => p.PaidAmount) })
                    .ToListAsync();

                var result = new UserGroupExpenseDTO
                {
                    UserId = user.UserId,
                    UserName = user.Name,
                    Groups = groups,
                    TotalPaid = totalsPaid.FirstOrDefault(t => t.Currency == Currency.Default)?.Amount ?? 0,
                    TotalsPaid = [.. totalsPaid.OrderBy(t => Array.IndexOf(Currency.All, t.Currency))]
                };

                return Ok(result);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error occurred while retrieving the user summary");
                return StatusCode(500, "An error occurred while retrieving the summary.");
            }
        }

        // ---------- the caller's own account ----------

        /// <summary>The caller's profile.</summary>
        [HttpGet("me")]
        [ProducesResponseType(typeof(ProfileDTO), StatusCodes.Status200OK)]
        public async Task<IActionResult> GetProfile() =>
            await FindAccountAsync(HttpContext.GetCurrentUserId()) is { } user ? Ok(Profile(user)) : SessionEnded();

        /// <summary>Changes the caller's name, with the same rules as signup.</summary>
        [HttpPut("me")]
        [ValidationMessage]
        [ProducesResponseType(typeof(ProfileDTO), StatusCodes.Status200OK)]
        public async Task<IActionResult> UpdateProfile([FromBody] UpdateProfileRequest request)
        {
            var userId = HttpContext.GetCurrentUserId();
            await using var tx = await _context.Database.BeginTransactionAsync();
            await _context.LockUserAsync(userId); // so it can't rename an account that is being deleted

            var user = await FindAccountAsync(userId);
            if (user == null)
                return SessionEnded();

            user.Name = request.Name;
            await _context.SaveChangesAsync();
            await tx.CommitAsync();
            return Ok(Profile(user));
        }

        /// <summary>
        /// Changes the password and ends every session of the user, also the caller's: the answer is a new one, like a login.
        /// </summary>
        [HttpPost("change-password")]
        [ValidationMessage]
        [EnableRateLimiting("login")]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<string>), StatusCodes.Status400BadRequest)]
        public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest request,
            [FromServices] IJWTService jwt, [FromServices] IMemoryCache cache)
        {
            var userId = HttpContext.GetCurrentUserId();
            var user = await FindAccountAsync(userId);
            if (user == null)
                return SessionEnded();
            if (!HashingService.IsPasswordHash(user.PasswordHash))
                return Refuse("This account has no password because it was made with Google. Use \"Forgot password\" to set one.");
            if (!HashingService.VerifyPassword(request.CurrentPassword ?? "", user.PasswordHash!))
                return WrongPassword(userId, $"Current password is incorrect. {GoogleHint}");

            user.PasswordHash = HashingService.HashPassword(request.NewPassword);

            await using var tx = await _context.Database.BeginTransactionAsync();
            await _context.LockUserAsync(userId);
            await _context.EndSessionsAsync(userId, Request.Cookies["refresh_token"]);
            // Issued after the revocation above, so it is valid at once
            var accessToken = jwt.GenerateAccessToken(userId);
            var refreshToken = _context.AddRefreshToken(jwt, userId);
            try
            {
                await _context.SaveDeletingTokensAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                // The password was changed or the account deleted since it was read
                return Refuse(ChangedMeanwhile);
            }
            await tx.CommitAsync();
            SessionRevocation.Forget(cache, userId);
            _logger.LogInformation("Password changed. UserId={UserId}", userId);

            return Ok(HttpContext.SessionResponse("Password changed successfully", userId, accessToken, refreshToken));
        }

        /// <summary>
        /// Deletes the caller's account. The row stays without anything personal, so expenses, settlements and other people's
        /// balances don't change; the email can sign up again as a new account. Refused while any balance is open.
        /// </summary>
        [HttpPost("delete-account")]
        [ValidationMessage]
        [EnableRateLimiting("login")]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<string>), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status409Conflict)]
        public async Task<IActionResult> DeleteAccount([FromBody] DeleteAccountRequest request, [FromServices] IMemoryCache cache)
        {
            var userId = HttpContext.GetCurrentUserId();
            var user = await FindAccountAsync(userId);
            if (user == null)
                return SessionEnded();

            if (HashingService.IsPasswordHash(user.PasswordHash))
            {
                if (!HashingService.VerifyPassword(request.Password ?? "", user.PasswordHash!))
                    return WrongPassword(userId, $"Password is incorrect. {GoogleHint}");
            }
            else if (Helper.NormalizeEmail(request.ConfirmEmail ?? "") != Helper.NormalizeEmail(user.Email))
                return Refuse("Enter the email address of this account to delete it.");

            // No index helps here, so the whole table is read before anything is locked; EraseAsync adds what is stored meanwhile
            var searchedAt = DateTime.UtcNow;
            var storedEmail = JsonSerializer.Serialize(user.Email);
            var storedFor = await _context.Database
                .SqlQuery<int>($@"SELECT DISTINCT user_id AS ""Value"" FROM idempotency_keys WHERE strpos(response_body, {storedEmail}) > 0")
                .ToListAsync();

            for (var attempt = 1; attempt <= 5; attempt++)
            {
                await using var tx = await _context.Database.BeginTransactionAsync();

                // Groups before the user, as everywhere, and in one order, so two deletions can't wait for each other
                var locked = await GroupIdsAsync(userId);
                await _context.LockGroupsAsync(locked);
                await _context.LockUserForDeletionAsync(userId);

                if (!await _context.Users.AnyAsync(u => u.UserId == userId && u.IsRegistered && u.PasswordHash == user.PasswordHash))
                    return Refuse(ChangedMeanwhile);

                // Added to another group meanwhile: locking it now would be the wrong order, so start again
                if ((await GroupIdsAsync(userId)).Except(locked).Any())
                    continue;

                var unsettled = await _context.GroupBalances
                    .Where(b => b.UserId == userId && b.NetBalance != 0)
                    .OrderBy(b => b.GroupId)
                    .Select(b => new { b.GroupId, b.Group.Name })
                    .ToListAsync();
                if (unsettled.Count > 0)
                    return Conflict(new
                    {
                        Success = false,
                        Message = "Settle up in all your groups before you delete your account.",
                        Groups = unsettled
                    });

                await LeaveAllGroupsAsync(userId);
                await EraseAsync(user, storedFor, searchedAt);
                await tx.CommitAsync();

                SessionRevocation.Forget(cache, userId);
                Response.DeleteRefreshCookie();
                _logger.LogInformation("Account deleted. UserId={UserId}", userId);
                return Ok(new { Success = true, Message = "Your account has been deleted." });
            }

            return Conflict(new { Success = false, Message = "Your groups are changing right now. Please try again.", Groups = Array.Empty<object>() });
        }

        /// <summary>Every group that a deletion of the user changes, also deleted ones: they can be restored.</summary>
        private Task<List<int>> GroupIdsAsync(int userId) =>
            _context.Groups.IgnoreQueryFilters()
                .Where(g => g.CreatedByUserId == userId || g.GroupMembers.Any(gm => gm.UserId == userId)
                    || _context.GroupBalances.Any(b => b.GroupId == g.GroupId && b.UserId == userId))
                .Select(g => g.GroupId)
                .ToListAsync();

        /// <summary>
        /// Leaves the groups like LeaveGroup, except that a creator can: the group passes to its longest-standing registered
        /// member, or to nobody. Groups with no one else in them are erased. Call it with all of them locked and settled.
        /// </summary>
        private async Task LeaveAllGroupsAsync(int userId)
        {
            // Cascades to everything in them
            await _context.Groups.IgnoreQueryFilters()
                .Where(g => g.GroupMembers.Any(gm => gm.UserId == userId) && g.GroupMembers.All(gm => gm.UserId == userId))
                .ExecuteDeleteAsync();

            await _context.Groups.IgnoreQueryFilters().Where(g => g.CreatedByUserId == userId).ExecuteUpdateAsync(set => set.SetProperty(
                g => g.CreatedByUserId,
                g => g.GroupMembers
                    .Where(gm => gm.UserId != userId && gm.User.IsRegistered)
                    .OrderBy(gm => gm.JoinedAt).ThenBy(gm => gm.Id)
                    .Select(gm => (int?)gm.UserId)
                    .FirstOrDefault()));

            _context.ActivityLogs.AddRange((await _context.GroupMembers.IgnoreQueryFilters().Where(gm => gm.UserId == userId).Select(gm => gm.GroupId).ToListAsync())
                .Select(groupId => new ActivityLog
                {
                    GroupId = groupId,
                    UserId = userId,
                    ActionType = "LeaveGroup",
                    Description = "the group",
                    CreatedAt = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified)
                }));
            await _context.SaveChangesAsync();

            await _context.GroupMembers.IgnoreQueryFilters().Where(gm => gm.UserId == userId).ExecuteDeleteAsync();
            await _context.GroupBalances.Where(b => b.UserId == userId).ExecuteDeleteAsync();
        }

        /// <summary>
        /// Removes everything personal and every way to sign in. Call it with the user locked for deletion.
        /// <paramref name="storedFor"/>: whose stored answers had the email at <paramref name="searchedAt"/>.
        /// </summary>
        private async Task EraseAsync(User user, List<int> storedFor, DateTime searchedAt)
        {
            var userId = user.UserId;
            await _context.RefreshTokens.Where(t => t.UserId == userId).ExecuteDeleteAsync();
            await _context.PushDevices.Where(d => d.UserId == userId).ExecuteDeleteAsync();
            await _context.NotificationSettings.Where(s => s.UserId == userId).ExecuteDeleteAsync();
            await _context.EmailVerifications.Where(v => v.UserId == userId).ExecuteDeleteAsync();
            await _context.IdempotencyKeys.Where(k => k.UserId == userId).ExecuteDeleteAsync();
            var anyCase = Helper.NormalizeEmail(user.Email); // rows from before emails were stored in lowercase
            await _context.GroupInvites.Where(i => i.Email.ToLower() == anyCase).ExecuteDeleteAsync();

            // Name and email in the stored answers of people who added this user to a group. Changed, not deleted: without
            // its row, a retry would run again. The age only adds rows whose answer was stored after the search: the row is
            // made when the request starts, and none runs for 5 minutes.
            var email = JsonSerializer.Serialize(user.Email);
            var person = $"(\"userId\":{userId},\"name\":)\"([^\"\\\\]|\\\\.)*\"";
            var deletedPerson = $"\\1{JsonSerializer.Serialize(Models.User.DeletedName)}";
            var deletedEmail = JsonSerializer.Serialize(Models.User.DeletedEmail(userId));
            await _context.Database.ExecuteSqlInterpolatedAsync($@"
                UPDATE idempotency_keys
                SET response_body = replace(regexp_replace(response_body, {person}, {deletedPerson}, 'g'), {email}, {deletedEmail})
                WHERE (user_id = ANY({storedFor}) OR created_at > {searchedAt.AddMinutes(-5)}) AND strpos(response_body, {email}) > 0");

            // Removals logged by name, before they were logged by id, in the groups this user is known to have been in
            await _context.ActivityLogs.IgnoreQueryFilters()
                .Where(a => a.ActionType == "RemoveMember" && a.Description == user.Name
                    && (a.Group.ActivityLogs.Any(l => l.UserId == userId)
                        || a.Group.Settlements.Any(s => s.PaidBy == userId || s.PaidTo == userId)
                        || a.Group.Expenses.Any(e => e.ExpenseSplits.Any(s => s.UserId == userId) || e.Payers.Any(p => p.UserId == userId))))
                .ExecuteUpdateAsync(set => set.SetProperty(a => a.Description, Models.ActivityLog.RemovedUser(userId)));

            await _context.Users.Where(u => u.UserId == userId).ExecuteUpdateAsync(set => set
                .SetProperty(u => u.Name, Models.User.DeletedName)
                .SetProperty(u => u.Email, Models.User.DeletedEmail(userId))
                .SetProperty(u => u.PasswordHash, (string?)null)
                .SetProperty(u => u.IsRegistered, false)
                .SetProperty(u => u.IsEmailVerified, false)
                // In the future: no access token of this user is ever valid again, also one issued in this very second
                .SetProperty(u => u.SessionsRevokedAt, new DateTime(9999, 1, 1)));
        }

        /// <summary>Null for a deleted account: another replica may accept its access token for up to a minute.</summary>
        private Task<User?> FindAccountAsync(int userId) =>
            _context.Users.FirstOrDefaultAsync(u => u.UserId == userId && u.IsRegistered);

        private static ProfileDTO Profile(User user) => new()
        {
            UserId = user.UserId,
            Name = user.Name,
            Email = user.Email,
            CreatedAt = user.CreatedAt is DateTime created ? DateTime.SpecifyKind(created, DateTimeKind.Utc) : null, // sent with a Z
            HasPassword = HashingService.IsPasswordHash(user.PasswordHash)
        };

        private const string ChangedMeanwhile = "Your account was changed in the meantime. Please try again.";

        // Accounts made with Google in some releases look as if they had a password: see HashingService.NewNoPassword
        private const string GoogleHint = "If you signed up with Google and never set a password, set one with \"Forgot password\" first.";

        /// <summary>400, not 401: the web app answers a 401 by refreshing the session.</summary>
        private BadRequestObjectResult Refuse(string message) => BadRequest(new ApiResponse<string> { Success = false, Message = message });

        private BadRequestObjectResult WrongPassword(int userId, string message)
        {
            _logger.LogWarning("Wrong password for an account change. UserId={UserId}", userId);
            return Refuse(message);
        }

        private UnauthorizedObjectResult SessionEnded() =>
            Unauthorized(new ApiResponse<string> { Success = false, Message = "This session has ended. Sign in again." });
    }
}
