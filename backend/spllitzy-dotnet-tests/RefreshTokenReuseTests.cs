using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moq;
using splitzy_dotnet.Controllers;
using splitzy_dotnet.DTO;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Models;
using splitzy_dotnet.Services;
using splitzy_dotnet.Services.Interfaces;
using System.Text.Json;

namespace spllitzy_dotnet_tests
{
    /// <summary>AUTH-3: presenting a revoked refresh token again revokes every session of the user.</summary>
    [TestFixture]
    public class RefreshTokenReuseTests
    {
        private SplitzyContext _context = null!;
        private AuthController _auth = null!;

        [SetUp]
        public void Setup()
        {
            _context = TestHelper.CreateTestContext();
            var config = new Mock<ISplitzyConfig>();
            config.Setup(c => c.Jwt).Returns(new JwtSettings
            {
                Key = new string('k', 64),
                Issuer = "splitzy",
                Audience = "splitzy-users",
                ExpiryMinutes = 10
            });
            var jwt = new JWTService(new Mock<ILogger<JWTService>>().Object, config.Object);
            _auth = new AuthController(_context, jwt, new Mock<ILogger<AuthController>>().Object,
                new Mock<IMessageProducer>().Object, config.Object);
        }

        [TearDown]
        public void TearDown() => _context.Dispose();

        private RefreshToken AddToken(int userId, string token, TimeSpan age, bool revoked = false, TimeSpan? expiresIn = null)
        {
            var row = new RefreshToken
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                TokenHash = JWTService.HashToken(token),
                CreatedAt = DateTime.UtcNow - age,
                ExpiresAt = DateTime.UtcNow + (expiresIn ?? TimeSpan.FromDays(30)),
                IsRevoked = revoked
            };
            _context.RefreshTokens.Add(row);
            _context.SaveChanges();
            return row;
        }

        /// <summary>Mobile refresh: token in the body, a fresh HttpContext per call like a real request.</summary>
        private async Task<IActionResult> Refresh(string token)
        {
            var http = new DefaultHttpContext();
            http.Request.Headers["X-Platform"] = "mobile";
            _auth.ControllerContext = new ControllerContext { HttpContext = http };
            return await _auth.Refresh(new MobileRefreshRequest { RefreshToken = token });
        }

        private static string NewRefreshToken(IActionResult result) =>
            JsonDocument.Parse(JsonSerializer.Serialize(((OkObjectResult)result).Value))
                .RootElement.GetProperty("RefreshToken").GetString()!;

        private bool IsActive(string token) =>
            _context.RefreshTokens.Single(t => t.TokenHash == JWTService.HashToken(token)).IsRevoked == false;

        [Test]
        public async Task Refresh_ValidToken_RotatesIt()
        {
            AddToken(1, "a", TimeSpan.FromHours(1));

            var result = await Refresh("a");

            Assert.That(result, Is.InstanceOf<OkObjectResult>());
            Assert.That(IsActive("a"), Is.False);
            Assert.That(IsActive(NewRefreshToken(result)), Is.True);
        }

        [Test]
        public async Task Reuse_RevokesEverySessionOfTheUser_AndAnswersAsBefore()
        {
            AddToken(1, "stolen", TimeSpan.FromHours(2), revoked: true);
            AddToken(1, "phone", TimeSpan.FromMinutes(30));
            AddToken(1, "laptop", TimeSpan.FromMinutes(10));
            AddToken(2, "other-user", TimeSpan.FromMinutes(10));

            var result = await Refresh("stolen");

            Assert.That(result, Is.InstanceOf<UnauthorizedObjectResult>());
            Assert.That(((UnauthorizedObjectResult)result).Value, Is.EqualTo("Invalid refresh token"));
            Assert.That(IsActive("phone"), Is.False);
            Assert.That(IsActive("laptop"), Is.False);
            Assert.That(IsActive("other-user"), Is.True, "other users are not affected");
        }

        [Test]
        public async Task StolenCopyUsedAfterLegitRotation_LocksBothOut()
        {
            AddToken(1, "a", TimeSpan.FromHours(1));
            var legit = NewRefreshToken(await Refresh("a"));
            // The legitimate client rotated a while ago; now an attacker replays the old token
            _context.RefreshTokens.Single(t => t.TokenHash == JWTService.HashToken(legit)).CreatedAt -= TimeSpan.FromMinutes(5);
            _context.SaveChanges();

            Assert.That(await Refresh("a"), Is.InstanceOf<UnauthorizedObjectResult>());

            Assert.That(IsActive(legit), Is.False);
            Assert.That(await Refresh(legit), Is.InstanceOf<UnauthorizedObjectResult>(), "the whole chain is dead");
        }

        [Test]
        public async Task ConcurrentRefresh_WithinGrace_KeepsTheWinnersSession()
        {
            // Two tabs (or parallel 401s) refresh with the same cookie: the first wins, the second sees it revoked
            AddToken(1, "a", TimeSpan.FromHours(1));
            var winner = NewRefreshToken(await Refresh("a"));

            var loser = await Refresh("a");

            Assert.That(loser, Is.InstanceOf<UnauthorizedObjectResult>());
            Assert.That(IsActive(winner), Is.True);
            Assert.That(await Refresh(winner), Is.InstanceOf<OkObjectResult>());
        }

        [Test]
        public async Task ReuseAfterLogout_RevokesOtherSessions()
        {
            AddToken(1, "logged-out", TimeSpan.FromHours(3), revoked: true);
            AddToken(1, "tablet", TimeSpan.FromHours(1));

            await Refresh("logged-out");

            Assert.That(IsActive("tablet"), Is.False);
        }

        [Test]
        public async Task UnknownToken_RevokesNothing()
        {
            AddToken(1, "phone", TimeSpan.FromHours(1));

            Assert.That(await Refresh("never-issued"), Is.InstanceOf<UnauthorizedObjectResult>());
            Assert.That(IsActive("phone"), Is.True);
        }

        [Test]
        public async Task ExpiredToken_StillRejectedWithoutRevokingOthers()
        {
            AddToken(1, "old", TimeSpan.FromDays(31), expiresIn: TimeSpan.FromDays(-1));
            AddToken(1, "phone", TimeSpan.FromHours(1));

            var result = await Refresh("old");

            Assert.That(((UnauthorizedObjectResult)result).Value, Is.EqualTo("Refresh token expired"));
            Assert.That(IsActive("phone"), Is.True);
        }

        [Test]
        public void Cleanup_KeepsRevokedTokensUntilTheyExpire()
        {
            var now = DateTime.UtcNow;
            var removable = RefreshTokenCleanupService.IsRemovable(now).Compile();

            Assert.That(removable(new RefreshToken { ExpiresAt = now.AddDays(-1) }), Is.True, "expired");
            Assert.That(removable(new RefreshToken { ExpiresAt = now.AddDays(-1), IsRevoked = true }), Is.True, "expired and revoked");
            Assert.That(removable(new RefreshToken { ExpiresAt = now.AddDays(10), IsRevoked = true }), Is.False,
                "revoked but unexpired must stay, or reuse can't be detected");
            Assert.That(removable(new RefreshToken { ExpiresAt = now.AddDays(10) }), Is.False, "active");
        }
    }
}
