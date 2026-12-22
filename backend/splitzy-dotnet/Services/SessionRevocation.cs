using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using splitzy_dotnet.Models;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;

namespace splitzy_dotnet.Services
{
    /// <summary>
    /// Whether a password reset or a detected refresh-token reuse (User.SessionsRevokedAt) ended the session an access
    /// token belongs to.
    /// </summary>
    public static class SessionRevocation
    {
        private static (string, int) Key(int userId) => ("sessions-revoked", userId);

        /// <summary>
        /// Checked on every request with a token. The time is cached: a revocation takes effect at once on the replica
        /// that made it (<see cref="Forget"/>) and within a minute on the others.
        /// </summary>
        public static async Task<bool> IsRevokedAsync(ClaimsPrincipal caller, SplitzyContext db, IMemoryCache cache)
        {
            if (!int.TryParse(caller.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
                return false;

            var revokedAt = await cache.GetOrCreateAsync(Key(userId), entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(1);
                return db.Users.Where(u => u.UserId == userId).Select(u => u.SessionsRevokedAt).FirstOrDefaultAsync();
            });
            return revokedAt is DateTime revoked && !IssuedSince(caller, revoked);
        }

        /// <summary>Drops the cached time. Call it after committing a revocation.</summary>
        public static void Forget(IMemoryCache cache, int userId) => cache.Remove(Key(userId));

        /// <summary>
        /// Whether the caller's access token was issued at or after <paramref name="revokedAt"/> (UTC). Its
        /// <c>iat</c> has whole seconds, so the comparison does too; a token without one is older than the check.
        /// </summary>
        public static bool IssuedSince(ClaimsPrincipal caller, DateTime revokedAt)
        {
            var revokedSeconds = new DateTimeOffset(DateTime.SpecifyKind(revokedAt, DateTimeKind.Utc)).ToUnixTimeSeconds();
            return long.TryParse(caller.FindFirst(JwtRegisteredClaimNames.Iat)?.Value, out var issued) && issued >= revokedSeconds;
        }
    }
}
