using Microsoft.EntityFrameworkCore;
using splitzy_dotnet.DTO;
using splitzy_dotnet.Models;
using splitzy_dotnet.Services.Interfaces;

namespace splitzy_dotnet.Services
{
    /// <summary>Starting and ending a user's sessions, for AuthController and UserController.</summary>
    public static class UserSessions
    {
        /// <summary>
        /// Ends every session of the user, for the caller to save with <see cref="SaveDeletingTokensAsync"/> while it holds
        /// the user lock; after the commit, call <see cref="SessionRevocation.Forget"/>. Returns the ended tokens.
        /// </summary>
        /// <param name="exchanged">The caller's refresh token, when they get a new one for it. It then counts as rotated, not
        /// deleted: a refresh with it that is under way loses like any concurrent refresh, and leaves the new cookie alone.</param>
        public static async Task<List<RefreshToken>> EndSessionsAsync(this SplitzyContext db, int userId, string? exchanged = null)
        {
            // Rotated rows included: an old copy presented afterwards is just unknown, so it can't trigger a reuse sweep
            // that would log out the user's fresh logins
            var tokens = await db.RefreshTokens.Where(t => t.UserId == userId).ToListAsync();
            var exchangedHash = exchanged == null ? null : JWTService.HashToken(exchanged);
            db.RefreshTokens.RemoveRange(tokens.Where(t => t.TokenHash != exchangedHash));
            if (tokens.Find(t => t.TokenHash == exchangedHash) is { IsRevoked: false } current)
                (current.IsRevoked, current.ExpiresAt) = (true, DateTime.UtcNow); // as Refresh rotates it
            // ...and no phone keeps receiving their notifications: each installation registers again after login, which an
            // access token from before this can't do
            db.PushDevices.RemoveRange(await db.PushDevices.Where(d => d.UserId == userId).ToListAsync());
            if (await db.Users.FindAsync(userId) is { } user)
                user.SessionsRevokedAt = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified);
            return tokens;
        }

        /// <summary>
        /// SaveChanges that skips refresh tokens and push devices a concurrent request already deleted (or a push
        /// device re-registered with a new token): they are gone or someone else's change wins either way.
        /// Any other conflict (such as the user's password hash) is rethrown.
        /// </summary>
        public static async Task SaveDeletingTokensAsync(this SplitzyContext db)
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    await db.SaveChangesAsync();
                    return;
                }
                catch (DbUpdateConcurrencyException ex) when (attempt < 3 && ex.Entries.Count > 0
                    && ex.Entries.All(e => (e.Entity is RefreshToken or PushDevice) && e.State == EntityState.Deleted))
                {
                    foreach (var entry in ex.Entries)
                        entry.State = EntityState.Detached;
                }
            }
        }

        /// <summary>Adds a 30-day refresh token row (saved with the caller's SaveChanges) and returns the raw token.</summary>
        public static string AddRefreshToken(this SplitzyContext db, IJWTService jwt, int userId)
        {
            var refreshToken = jwt.GenerateRefreshToken();
            db.RefreshTokens.Add(new RefreshToken
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                TokenHash = JWTService.HashToken(refreshToken),
                ExpiresAt = DateTime.UtcNow.AddDays(30),
                CreatedAt = DateTime.UtcNow
            });
            return refreshToken;
        }

        /// <summary>
        /// The answer that hands over a new session: sets the refresh cookie, and puts the refresh token in the body only for
        /// mobile (<c>X-Platform: mobile</c>).
        /// </summary>
        public static ApiResponse<object> SessionResponse(this HttpContext http, string message, int userId, string accessToken, string refreshToken)
        {
            http.Response.AppendRefreshCookie(refreshToken);

            var isMobile = http.Request.Headers["X-Platform"].ToString() == "mobile";
            return new ApiResponse<object>
            {
                Success = true,
                Message = message,
                Data = new { Id = userId, Token = accessToken, RefreshToken = isMobile ? refreshToken : null }
            };
        }

        public static void AppendRefreshCookie(this HttpResponse response, string refreshToken) =>
            response.Cookies.Append("refresh_token", refreshToken,
                new CookieOptions { HttpOnly = true, Secure = true, SameSite = SameSiteMode.None, Expires = DateTime.UtcNow.AddDays(30) });

        public static void DeleteRefreshCookie(this HttpResponse response) =>
            response.Cookies.Delete("refresh_token",
                new CookieOptions { HttpOnly = true, Secure = true, SameSite = SameSiteMode.None });
    }
}
