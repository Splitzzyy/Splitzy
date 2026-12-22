using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Moq;
using splitzy_dotnet.Controllers;
using splitzy_dotnet.DTO;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Models;
using splitzy_dotnet.Services;
using splitzy_dotnet.Services.Interfaces;
using System.IdentityModel.Tokens.Jwt;
using System.Text.Json;

namespace spllitzy_dotnet_tests
{
    /// <summary>AUTH-3: presenting a rotated refresh token again revokes every session of the user.</summary>
    [TestFixture]
    public class RefreshTokenReuseTests
    {
        private string _db = null!;
        private SplitzyContext _context = null!;
        private AuthController _auth = null!;

        [SetUp]
        public void Setup()
        {
            _db = Guid.NewGuid().ToString();
            _context = NewContext();
            _auth = NewController(_context);
        }

        [TearDown]
        public void TearDown() => _context.Dispose();

        /// <summary>A context on this test's in-memory database; several of them simulate concurrent requests.</summary>
        private SplitzyContext NewContext(params IInterceptor[] interceptors) =>
            new(new DbContextOptionsBuilder<SplitzyContext>()
                .UseInMemoryDatabase(_db)
                .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
                .AddInterceptors(interceptors)
                .Options);

        private static Mock<ISplitzyConfig> Config()
        {
            var config = new Mock<ISplitzyConfig>();
            config.Setup(c => c.Jwt).Returns(new JwtSettings
            {
                Key = new string('k', 64),
                Issuer = "splitzy",
                Audience = "splitzy-users",
                ExpiryMinutes = 10
            });
            config.Setup(c => c.OtpJwt).Returns(new OtpJwtSettings { Key = new string('o', 64), ExpiryMinutes = 10 });
            return config;
        }

        private static JWTService NewJwt() => new(new Mock<ILogger<JWTService>>().Object, Config().Object);

        private static AuthController NewController(SplitzyContext context) =>
            new(context, NewJwt(), new Mock<ILogger<AuthController>>().Object, new Mock<IMessageProducer>().Object, Config().Object,
                new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()));

        /// <summary>
        /// <paramref name="rotatedAgo"/> set: rotated by Refresh that long ago (revoked, and ExpiresAt is the rotation time).
        /// Tokens ended by logout, password reset or a sweep are deleted, so they are simply not added.
        /// </summary>
        private RefreshToken AddToken(int userId, string token, TimeSpan age,
            TimeSpan? expiresIn = null, TimeSpan? rotatedAgo = null)
        {
            var row = new RefreshToken
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                TokenHash = JWTService.HashToken(token),
                CreatedAt = DateTime.UtcNow - age,
                ExpiresAt = rotatedAgo is { } ago ? DateTime.UtcNow - ago : DateTime.UtcNow + (expiresIn ?? TimeSpan.FromDays(30)),
                IsRevoked = rotatedAgo != null
            };
            _context.RefreshTokens.Add(row);
            _context.SaveChanges();
            return row;
        }

        /// <summary>Mobile refresh: token in the body, a fresh HttpContext per call like a real request.</summary>
        private Task<IActionResult> Refresh(string token, AuthController? auth = null)
        {
            auth ??= _auth;
            var http = new DefaultHttpContext();
            http.Request.Headers["X-Platform"] = "mobile";
            auth.ControllerContext = new ControllerContext { HttpContext = http };
            return auth.Refresh(new MobileRefreshRequest { RefreshToken = token });
        }

        private static string NewRefreshToken(IActionResult result) =>
            JsonDocument.Parse(JsonSerializer.Serialize(((OkObjectResult)result).Value))
                .RootElement.GetProperty("RefreshToken").GetString()!;

        private RefreshToken? Row(string token)
        {
            using var fresh = NewContext();
            return fresh.RefreshTokens.SingleOrDefault(t => t.TokenHash == JWTService.HashToken(token));
        }

        private bool IsActive(string token) => Row(token) is { IsRevoked: false };

        private AuthController Mobile(AuthController auth)
        {
            var http = new DefaultHttpContext();
            http.Request.Headers["X-Platform"] = "mobile";
            auth.ControllerContext = new ControllerContext { HttpContext = http };
            return auth;
        }

        [Test]
        public async Task Refresh_MobileHeaderWithoutBody_IgnoresTheCookie()
        {
            // #231: a script on the page could send the header and read the new HttpOnly token from the answer
            AddToken(1, "a", TimeSpan.FromHours(1));
            var auth = Mobile(_auth);
            auth.Request.Headers.Cookie = "refresh_token=a";

            Assert.That(await auth.Refresh(null), Is.InstanceOf<UnauthorizedResult>());
            Assert.That(IsActive("a"), Is.True, "not rotated: the web session goes on");
        }

        [Test]
        public async Task Refresh_ValidToken_RotatesIt()
        {
            AddToken(1, "a", TimeSpan.FromHours(1));

            var result = await Refresh("a");

            Assert.That(result, Is.InstanceOf<OkObjectResult>());
            Assert.That(Row("a")!.IsRevoked, Is.True, "kept as rotated");
            Assert.That(Row("a")!.ExpiresAt, Is.EqualTo(DateTime.UtcNow).Within(TimeSpan.FromSeconds(5)), "rotation time is recorded");
            Assert.That(IsActive(NewRefreshToken(result)), Is.True);
        }

        [Test]
        public async Task Reuse_RevokesEverySessionOfTheUser_AndAnswersAsBefore()
        {
            AddToken(1, "stolen", TimeSpan.FromHours(2), rotatedAgo: TimeSpan.FromHours(1));
            AddToken(1, "phone", TimeSpan.FromMinutes(30));
            AddToken(1, "laptop", TimeSpan.FromMinutes(10));
            AddToken(2, "other-user", TimeSpan.FromMinutes(10));

            var result = await Refresh("stolen");

            Assert.That(result, Is.InstanceOf<UnauthorizedObjectResult>());
            Assert.That(((UnauthorizedObjectResult)result).Value, Is.EqualTo("Invalid refresh token"));
            Assert.That(Row("phone"), Is.Null);
            Assert.That(Row("laptop"), Is.Null);
            Assert.That(Row("stolen"), Is.Null, "swept rows are deleted, so they can't trigger another sweep");
            Assert.That(IsActive("other-user"), Is.True, "other users are not affected");
        }

        private void AddPushDevice(int userId, string token)
        {
            _context.PushDevices.Add(new PushDevice { InstallationId = Guid.NewGuid(), UserId = userId, Token = token });
            _context.SaveChanges();
        }

        private List<string> PushTokens()
        {
            using var fresh = NewContext();
            return fresh.PushDevices.Select(d => d.Token).OrderBy(t => t).ToList();
        }

        private void AddUser(int userId)
        {
            var user = TestHelper.CreateTestUser($"user{userId}@example.com", $"User {userId}");
            user.UserId = userId;
            _context.Users.Add(user);
            _context.SaveChanges();
        }

        private DateTime? RevokedAt(int userId)
        {
            using var fresh = NewContext();
            return fresh.Users.Single(u => u.UserId == userId).SessionsRevokedAt;
        }

        [Test]
        public void AccessTokens_CarryTheirIssueTime()
        {
            var before = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            var token = new JwtSecurityTokenHandler().ReadJwtToken(NewJwt().GenerateAccessToken(1));

            Assert.That(long.Parse(token.Claims.Single(c => c.Type == JwtRegisteredClaimNames.Iat).Value),
                Is.InRange(before, DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        }

        [Test]
        public async Task Reuse_AlsoStopsPushNotificationsToTheUsersPhones()
        {
            // A stolen session may have registered the thief's phone for the victim's notifications
            AddToken(1, "stolen", TimeSpan.FromHours(2), rotatedAgo: TimeSpan.FromHours(1));
            AddPushDevice(1, "victim-phone");
            AddPushDevice(1, "thief-phone");
            AddPushDevice(2, "other-user-phone");

            AddUser(1);

            await Refresh("stolen");

            Assert.That(PushTokens(), Is.EqualTo(new[] { "other-user-phone" }));
            Assert.That(RevokedAt(1), Is.Not.Null, "the thief's still-valid access token can't register a phone again");
        }

        [Test]
        public async Task PasswordReset_AlsoStopsPushNotificationsToTheUsersPhones()
        {
            var user = TestHelper.CreateTestUser("alice@example.com", "Alice");
            user.PasswordHash = HashingService.HashPassword("oldpass1");
            _context.Users.Add(user);
            _context.SaveChanges();
            AddPushDevice(user.UserId, "alice-phone");
            AddPushDevice(user.UserId + 1, "someone-else");
            var resetToken = NewJwt().GeneratePasswordResetToken(user.UserId, user.PasswordHash);
            _auth.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };

            Assert.That(await _auth.ResetPassword(new ResetPasswordRequest { Token = resetToken, NewPassword = "newpass1" }),
                Is.InstanceOf<OkObjectResult>());

            Assert.That(PushTokens(), Is.EqualTo(new[] { "someone-else" }));
            Assert.That(RevokedAt(user.UserId), Is.Not.Null);
        }

        [Test]
        public async Task Reuse_LogsPlatformWithoutLineBreaks()
        {
            // CodeQL cs/log-forging: X-Platform is client-controlled; a line break would forge a log entry
            AddToken(1, "stolen", TimeSpan.FromHours(2), rotatedAgo: TimeSpan.FromHours(1));
            var logger = new Mock<ILogger<AuthController>>();
            var auth = new AuthController(_context, NewJwt(), logger.Object, new Mock<IMessageProducer>().Object, Config().Object,
                new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()));
            var http = new DefaultHttpContext();
            http.Request.Headers.Cookie = "refresh_token=stolen";
            http.Request.Headers["X-Platform"] = "web\r\nFAKE entry";
            auth.ControllerContext = new ControllerContext { HttpContext = http };

            await auth.Refresh();

            logger.Verify(l => l.Log(LogLevel.Warning, It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, _) => state.ToString()!.Contains("Platform=webFAKE entry")),
                It.IsAny<Exception?>(), It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
        }

        [Test]
        public async Task StolenCopyUsedAfterLegitRotation_LocksBothOut()
        {
            AddToken(1, "a", TimeSpan.FromHours(1));
            var legit = NewRefreshToken(await Refresh("a"));
            // The legitimate client rotated a while ago; now an attacker replays the old token
            _context.RefreshTokens.Single(t => t.TokenHash == JWTService.HashToken("a")).ExpiresAt -= TimeSpan.FromMinutes(5);
            _context.SaveChanges();

            Assert.That(await Refresh("a"), Is.InstanceOf<UnauthorizedObjectResult>());

            Assert.That(IsActive(legit), Is.False);
            Assert.That(await Refresh(legit), Is.InstanceOf<UnauthorizedObjectResult>(), "the whole chain is dead");
        }

        [Test]
        public async Task ReuseWithinGrace_KeepsTheWinnersSession()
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
        public async Task ActiveAttackerChain_DoesNotSuppressDetection()
        {
            // The attacker rotated the stolen token first and keeps refreshing every < 1 minute
            AddToken(1, "stolen-original", TimeSpan.FromHours(2), rotatedAgo: TimeSpan.FromHours(1));
            AddToken(1, "attacker-chain", TimeSpan.Zero);

            await Refresh("stolen-original"); // the real user presents the old token

            Assert.That(IsActive("attacker-chain"), Is.False);
        }

        [Test]
        public async Task OtherDeviceRefreshedRecently_DoesNotSuppressDetection()
        {
            AddToken(1, "stolen", TimeSpan.FromHours(2), rotatedAgo: TimeSpan.FromMinutes(30));
            AddToken(1, "laptop-just-refreshed", TimeSpan.FromSeconds(10));

            await Refresh("stolen");

            Assert.That(IsActive("laptop-just-refreshed"), Is.False);
        }

        [TestCase(null)]
        [TestCase(30)]
        public async Task AfterPasswordReset_StaleDevice_DoesNotRevokeFreshLogin(int? phoneRotatedMinutesAgo)
        {
            var user = TestHelper.CreateTestUser("alice@example.com", "Alice");
            user.PasswordHash = HashingService.HashPassword("oldpass1");
            _context.Users.Add(user);
            _context.SaveChanges();
            // The phone holds an active token, or an old one it rotated before the reset
            AddToken(user.UserId, "phone-old", TimeSpan.FromHours(2),
                rotatedAgo: phoneRotatedMinutesAgo is { } m ? TimeSpan.FromMinutes(m) : null);
            var resetToken = NewJwt().GeneratePasswordResetToken(user.UserId, user.PasswordHash);
            _auth.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
            Assert.That(await _auth.ResetPassword(new ResetPasswordRequest { Token = resetToken, NewPassword = "newpass1" }),
                Is.InstanceOf<OkObjectResult>());
            AddToken(user.UserId, "web-new", TimeSpan.FromMinutes(5)); // login after the reset

            var result = await Refresh("phone-old");

            Assert.That(((UnauthorizedObjectResult)result).Value, Is.EqualTo("Invalid refresh token"));
            Assert.That(IsActive("web-new"), Is.True);
        }

        [Test]
        public async Task SweptToken_PresentedAgain_DoesNotSweepAgain()
        {
            AddToken(1, "stolen", TimeSpan.FromHours(2), rotatedAgo: TimeSpan.FromHours(1));
            AddToken(1, "web", TimeSpan.FromHours(1));
            await Refresh("stolen");                          // sweep ends "web"
            AddToken(1, "phone-relogin", TimeSpan.FromMinutes(5));

            await Refresh("web");                             // the web's next refresh after the sweep

            Assert.That(IsActive("phone-relogin"), Is.True, "devices must not keep logging each other out");
        }

        [Test]
        public async Task ReuseAfterLogout_RevokesNothing()
        {
            // A logged-out token has no session left to protect; a lost logout response must not sweep other devices
            AddToken(1, "logged-out", TimeSpan.FromHours(3));
            AddToken(1, "tablet", TimeSpan.FromHours(1));
            Assert.That(await Mobile(_auth).Logout(new MobileRefreshRequest { RefreshToken = "logged-out" }), Is.InstanceOf<OkObjectResult>());
            Assert.That(Row("logged-out"), Is.Null, "logout deletes the row");

            Assert.That(await Refresh("logged-out"), Is.InstanceOf<UnauthorizedObjectResult>());

            Assert.That(IsActive("tablet"), Is.True);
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

        [TestCase("stolen", "Invalid refresh token")]
        [TestCase("never-issued", "Invalid refresh token")]
        [TestCase("expired", "Refresh token expired")]
        public async Task Web_Rejected_DeletesTheCookie(string presented, string message)
        {
            // Web path: no X-Platform header, token in the HttpOnly cookie. JS can't delete it, so the server must,
            // or the web app presents the dead token again on every page load.
            AddToken(1, "stolen", TimeSpan.FromHours(2), rotatedAgo: TimeSpan.FromHours(1));
            AddToken(1, "expired", TimeSpan.FromDays(31), expiresIn: TimeSpan.FromDays(-1));
            var http = new DefaultHttpContext();
            http.Request.Headers.Cookie = $"refresh_token={presented}";
            _auth.ControllerContext = new ControllerContext { HttpContext = http };

            var result = await _auth.Refresh();

            Assert.That(((UnauthorizedObjectResult)result).Value, Is.EqualTo(message));
            var setCookie = http.Response.Headers.SetCookie.ToString();
            Assert.That(setCookie, Does.StartWith("refresh_token=;"));
            Assert.That(setCookie, Does.Contain("expires=Thu, 01 Jan 1970"));
        }

        [Test]
        public async Task Web_ReuseWithinGrace_KeepsTheCookie()
        {
            // Two tabs share one cookie jar: deleting the cookie here would also drop the winner's fresh token
            AddToken(1, "a", TimeSpan.FromHours(1), rotatedAgo: TimeSpan.FromSeconds(5));
            var http = new DefaultHttpContext();
            http.Request.Headers.Cookie = "refresh_token=a";
            _auth.ControllerContext = new ControllerContext { HttpContext = http };

            var result = await _auth.Refresh();

            Assert.That(result, Is.InstanceOf<UnauthorizedObjectResult>());
            Assert.That(http.Response.Headers.SetCookie.ToString(), Is.Empty);
        }

        [Test]
        public async Task ConcurrentRotation_OnlyOneWins()
        {
            AddToken(1, "a", TimeSpan.FromHours(1));
            // Request 2 has read the token (still active) before request 1 rotates it
            using var context2 = NewContext();
            context2.RefreshTokens.Single(t => t.TokenHash == JWTService.HashToken("a"));

            var first = await Refresh("a");
            var second = await Refresh("a", NewController(context2)); // re-reads the token under the user lock

            Assert.That(first, Is.InstanceOf<OkObjectResult>());
            Assert.That(((UnauthorizedObjectResult)second).Value, Is.EqualTo("Invalid refresh token"));
            using var check = NewContext();
            Assert.That(check.RefreshTokens.Count(t => t.UserId == 1 && !t.IsRevoked), Is.EqualTo(1), "exactly one live session");
            Assert.That(IsActive(NewRefreshToken(first)), Is.True, "the winner keeps its session");
        }

        [Test]
        public async Task LegacyRevokedRow_DeletesCookie_AndSweepsNothing()
        {
            // Revoked by logout or reset in an older release: IsRevoked with its original, future expiry
            AddToken(1, "legacy", TimeSpan.FromDays(2), rotatedAgo: TimeSpan.FromDays(-28));
            AddToken(1, "phone", TimeSpan.FromHours(1));
            var http = new DefaultHttpContext();
            http.Request.Headers.Cookie = "refresh_token=legacy";
            _auth.ControllerContext = new ControllerContext { HttpContext = http };

            var result = await _auth.Refresh();

            Assert.That(((UnauthorizedObjectResult)result).Value, Is.EqualTo("Invalid refresh token"));
            Assert.That(http.Response.Headers.SetCookie.ToString(), Does.StartWith("refresh_token=;"), "the browser stops replaying it");
            Assert.That(IsActive("phone"), Is.True, "no sweep");
        }

        [Test]
        public async Task EndingSessions_NeverLeavesRevokedRows()
        {
            // IsRevoked means "rotated by Refresh"; every other ending must delete the row (see RefreshToken.IsRevoked)
            var user = TestHelper.CreateTestUser("alice@example.com", "Alice");
            user.PasswordHash = HashingService.HashPassword("oldpass1");
            _context.Users.Add(user);
            _context.SaveChanges();
            AddToken(user.UserId, "phone", TimeSpan.FromHours(1));
            AddToken(user.UserId, "web", TimeSpan.FromHours(1));
            bool AnyRevoked() { using var c = NewContext(); return c.RefreshTokens.Any(t => t.IsRevoked); }

            await Mobile(_auth).Logout(new MobileRefreshRequest { RefreshToken = "phone" });
            Assert.That(AnyRevoked(), Is.False, "logout");

            var reset = NewJwt().GeneratePasswordResetToken(user.UserId, user.PasswordHash);
            _auth.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
            await _auth.ResetPassword(new ResetPasswordRequest { Token = reset, NewPassword = "newpass1" });
            Assert.That(AnyRevoked(), Is.False, "password reset");

            AddToken(user.UserId, "stolen", TimeSpan.FromHours(2), rotatedAgo: TimeSpan.FromHours(1));
            AddToken(user.UserId, "tablet", TimeSpan.FromHours(1));
            await Refresh("stolen");
            Assert.That(AnyRevoked(), Is.False, "reuse sweep");
        }

        // A2 (a reset or sweep racing a rotation must not leave the new token alive) relies on LockUserAsync, a
        // Postgres row lock; the in-memory provider has no locks, so that race can only be checked on Postgres.

        [Test]
        public async Task Refresh_WhileTheTokenIsDeletedConcurrently_IssuesNoSession()
        {
            AddToken(1, "phone", TimeSpan.FromHours(1));
            // Between Refresh's read and its save, a logout or password reset deletes the token
            using var context2 = NewContext(new BeforeFirstSave(() =>
            {
                using var other = NewContext();
                other.RefreshTokens.Remove(other.RefreshTokens.Single(t => t.TokenHash == JWTService.HashToken("phone")));
                other.SaveChanges();
            }));

            var result = await Refresh("phone", NewController(context2));

            Assert.That(((UnauthorizedObjectResult)result).Value, Is.EqualTo("Invalid refresh token"));
        }

        [Test]
        public async Task Logout_WhileTheTokenIsDeletedConcurrently_Succeeds()
        {
            AddToken(1, "phone", TimeSpan.FromHours(1));
            // Between Logout's read and its save, another request deletes the same token
            using var context2 = NewContext(new BeforeFirstSave(() =>
            {
                using var other = NewContext();
                other.RefreshTokens.Remove(other.RefreshTokens.Single(t => t.TokenHash == JWTService.HashToken("phone")));
                other.SaveChanges();
            }));

            var result = await Mobile(NewController(context2)).Logout(new MobileRefreshRequest { RefreshToken = "phone" });

            Assert.That(result, Is.InstanceOf<OkObjectResult>());
            Assert.That(Row("phone"), Is.Null);
        }

        [Test]
        public void Cleanup_KeepsRotatedTokensForTheRetention()
        {
            var now = DateTime.UtcNow;
            var removable = RefreshTokenCleanupService.IsRemovable(now).Compile();

            Assert.That(removable(new RefreshToken { ExpiresAt = now.AddDays(-1) }), Is.True, "expired");
            Assert.That(removable(new RefreshToken { ExpiresAt = now.AddDays(10) }), Is.False, "active");
            Assert.That(removable(new RefreshToken { ExpiresAt = now.AddDays(-10), IsRevoked = true }), Is.False,
                "rotated 10 days ago must stay, or reuse can't be detected");
            Assert.That(removable(new RefreshToken { ExpiresAt = now.AddDays(-31), IsRevoked = true }), Is.True, "rotated past the retention");
        }

        /// <summary>Runs an action once, just before the context's first save: a concurrent request committing in between.</summary>
        private sealed class BeforeFirstSave(Action action) : SaveChangesInterceptor
        {
            private Action? _action = action;

            public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
                InterceptionResult<int> result, CancellationToken cancellationToken = default)
            {
                var action = _action;
                _action = null;
                action?.Invoke();
                return base.SavingChangesAsync(eventData, result, cancellationToken);
            }
        }
    }
}
