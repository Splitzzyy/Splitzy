using Microsoft.EntityFrameworkCore;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Models;
using splitzy_dotnet.Services.Interfaces;

namespace splitzy_dotnet.Services
{
    public class RefreshTokenCleanupService : IRefreshTokenCleanupService
    {
        private readonly SplitzyContext _db;
        private readonly ILogger<RefreshTokenCleanupService> _logger;

        public RefreshTokenCleanupService(
            SplitzyContext db,
            ILogger<RefreshTokenCleanupService> logger)
        {
            _db = db;
            _logger = logger;
        }

        /// <summary>How long a rotated token is kept after its rotation, so presenting it again is recognised as reuse.</summary>
        public static readonly TimeSpan RotatedRetention = TimeSpan.FromDays(30);

        /// <summary>
        /// Active tokens go once expired. Rotated (revoked) tokens expire at rotation and stay <see cref="RotatedRetention"/>
        /// longer, so AuthController.Refresh can still detect reuse.
        /// </summary>
        // ponytail: one row per refresh kept 30 days; shorten RotatedRetention if the table grows too big
        public static System.Linq.Expressions.Expression<Func<RefreshToken, bool>> IsRemovable(DateTime now)
        {
            var rotatedBefore = now - RotatedRetention;
            return t => t.ExpiresAt < rotatedBefore || (!t.IsRevoked && t.ExpiresAt < now);
        }

        public async Task CleanupAsync(CancellationToken cancellationToken = default)
        {
            var now = DateTime.UtcNow;

            var deleted = await _db.RefreshTokens
                .Where(IsRemovable(now))
                .ExecuteDeleteAsync(cancellationToken);

            _logger.LogInformation(
                "Refresh-token cleanup deleted {Count} rows",
                deleted
            );

            // Idempotency keys only need to outlive client retries
            var keyCutoff = now - IdempotentAttribute.Retention;
            var deletedKeys = await _db.IdempotencyKeys
                .Where(k => k.CreatedAt < keyCutoff)
                .ExecuteDeleteAsync(cancellationToken);

            _logger.LogInformation("Idempotency-key cleanup deleted {Count} rows", deletedKeys);

            // Cascades to everything in them
            var since = Group.RestorableSince();
            var erasedGroups = await _db.Groups.IgnoreQueryFilters()
                .Where(g => g.DeletedAt <= since)
                .ExecuteDeleteAsync(cancellationToken);

            _logger.LogInformation("Cleanup erased {Count} groups deleted {Days} days ago", erasedGroups, Group.DeletedRetention.Days);
        }
    }
}
