using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using splitzy_dotnet.DTO;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Models;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;

namespace splitzy_dotnet.Controllers
{
    /// <summary>
    /// Push notification devices and settings of the signed-in user. Writes lock the user's row, so concurrent calls
    /// (on any API replica) for the same user are applied one after another.
    /// </summary>
    [Authorize]
    [EnableRateLimiting("per-user")]
    [ApiController]
    [Route("api/[controller]")]
    public class NotificationsController : ControllerBase
    {
        public const int MaxTokenLength = 1024;

        private readonly SplitzyContext _context;

        public NotificationsController(SplitzyContext context)
        {
            _context = context;
        }

        /// <summary>
        /// Registers this installation for push notifications for the caller, or updates its token. An installation
        /// or token registered before (for example by another account on the same phone) now belongs to the caller.
        /// </summary>
        [HttpPut("devices/{installationId:guid}")]
        [ProducesResponseType(StatusCodes.Status204NoContent)]
        [ProducesResponseType(typeof(string), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(string), StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(typeof(string), StatusCodes.Status409Conflict)]
        public async Task<IActionResult> RegisterDevice(Guid installationId, [FromBody] RegisterPushDeviceRequest request)
        {
            var token = request.Token?.Trim() ?? string.Empty;
            if (installationId == Guid.Empty || token.Length == 0 || token.Length > MaxTokenLength)
                return BadRequest("Invalid installation or token");

            var userId = HttpContext.GetCurrentUserId();
            var now = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified);

            await using var tx = await _context.Database.BeginTransactionAsync();
            await _context.LockUserAsync(userId);

            // Under the user lock, like the revocations: a session they ended may not register a phone afterwards
            var revokedAt = await _context.Users
                .Where(u => u.UserId == userId)
                .Select(u => u.SessionsRevokedAt)
                .FirstOrDefaultAsync();
            if (revokedAt is DateTime revoked && !IssuedSince(User, revoked))
                return Unauthorized("This session has ended. Sign in again.");

            var rows = await _context.PushDevices
                .Where(d => d.InstallationId == installationId || d.Token == token)
                .ToListAsync();

            var device = rows.FirstOrDefault(d => d.InstallationId == installationId);
            _context.PushDevices.RemoveRange(rows.Where(d => d != device));

            if (device is null)
            {
                _context.PushDevices.Add(new PushDevice
                {
                    InstallationId = installationId,
                    UserId = userId,
                    Token = token,
                    CreatedAt = now,
                    UpdatedAt = now
                });
            }
            else
            {
                device.UserId = userId;
                device.Token = token;
                device.UpdatedAt = now;
            }

            try
            {
                await _context.SaveChangesAsync();
                await tx.CommitAsync();
            }
            catch (DbUpdateException)
            {
                // Another account registered the same installation or token at the same moment: the app retries
                return Conflict("The device was registered concurrently. Try again.");
            }

            return NoContent();
        }

        /// <summary>Stops push notifications to this installation (the app calls it before signing out).</summary>
        [HttpDelete("devices/{installationId:guid}")]
        [ProducesResponseType(StatusCodes.Status204NoContent)]
        public async Task<IActionResult> UnregisterDevice(Guid installationId)
        {
            var userId = HttpContext.GetCurrentUserId();
            var device = await _context.PushDevices
                .FirstOrDefaultAsync(d => d.InstallationId == installationId && d.UserId == userId);

            if (device is not null)
            {
                _context.PushDevices.Remove(device);
                try
                {
                    await _context.SaveChangesAsync();
                }
                catch (DbUpdateConcurrencyException)
                {
                    // Already deleted or re-registered meanwhile: nothing of the caller's is left to remove
                }
            }

            return NoContent();
        }

        /// <summary>The caller's notification settings. Everything is on until changed.</summary>
        [HttpGet("settings")]
        [ProducesResponseType(typeof(NotificationSettingsDto), StatusCodes.Status200OK)]
        public async Task<ActionResult<NotificationSettingsDto>> GetSettings()
        {
            return Ok(await SettingsOfAsync(HttpContext.GetCurrentUserId()));
        }

        /// <summary>Turns kinds of notifications on or off. <c>mutedGroupIds</c> in the body is ignored.</summary>
        [HttpPut("settings")]
        [ProducesResponseType(typeof(NotificationSettingsDto), StatusCodes.Status200OK)]
        public async Task<ActionResult<NotificationSettingsDto>> UpdateSettings([FromBody] NotificationSettingsDto request)
        {
            var userId = HttpContext.GetCurrentUserId();

            await using var tx = await _context.Database.BeginTransactionAsync();
            await _context.LockUserAsync(userId);

            var settings = await _context.NotificationSettings.FindAsync(userId);
            if (settings is null)
            {
                settings = new NotificationSettings { UserId = userId };
                _context.NotificationSettings.Add(settings);
            }

            settings.Expenses = request.Expenses;
            settings.Settlements = request.Settlements;
            settings.Groups = request.Groups;
            settings.Reminders = request.Reminders;
            settings.UpdatedAt = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified);

            await _context.SaveChangesAsync();
            await tx.CommitAsync();

            return Ok(await SettingsOfAsync(userId));
        }

        /// <summary>Mutes or unmutes push notifications about one group the caller is a member of.</summary>
        [HttpPut("groups/{groupId:int}/mute")]
        [ProducesResponseType(StatusCodes.Status204NoContent)]
        [ProducesResponseType(typeof(string), StatusCodes.Status404NotFound)]
        public async Task<IActionResult> MuteGroup(int groupId, [FromBody] MuteGroupRequest request)
        {
            var userId = HttpContext.GetCurrentUserId();
            var membership = await _context.GroupMembers
                .FirstOrDefaultAsync(m => m.GroupId == groupId && m.UserId == userId);

            if (membership is null)
                return NotFound("Group not found");

            membership.NotificationsMuted = request.Muted;
            await _context.SaveChangesAsync();

            return NoContent();
        }

        /// <summary>
        /// Whether the caller's access token was issued at or after <paramref name="revokedAt"/> (UTC). Its
        /// <c>iat</c> has whole seconds, so the comparison does too; a token without one is older than the check.
        /// </summary>
        public static bool IssuedSince(ClaimsPrincipal caller, DateTime revokedAt)
        {
            var revokedSeconds = new DateTimeOffset(DateTime.SpecifyKind(revokedAt, DateTimeKind.Utc)).ToUnixTimeSeconds();
            return long.TryParse(caller.FindFirst(JwtRegisteredClaimNames.Iat)?.Value, out var issued) && issued >= revokedSeconds;
        }

        private async Task<NotificationSettingsDto> SettingsOfAsync(int userId)
        {
            var settings = await _context.NotificationSettings.AsNoTracking()
                .FirstOrDefaultAsync(s => s.UserId == userId) ?? new NotificationSettings();

            return new NotificationSettingsDto
            {
                Expenses = settings.Expenses,
                Settlements = settings.Settlements,
                Groups = settings.Groups,
                Reminders = settings.Reminders,
                MutedGroupIds = await _context.GroupMembers
                    .Where(m => m.UserId == userId && m.NotificationsMuted)
                    .Select(m => m.GroupId)
                    .OrderBy(id => id)
                    .ToListAsync()
            };
        }
    }
}
