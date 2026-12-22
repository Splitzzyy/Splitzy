using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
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
    /// <summary>
    /// What login, signup, resend-verification and password reset hand out: the session (refresh row, cookie, body)
    /// and the verification email. Pins the behaviour the shared AuthController helpers must keep.
    /// </summary>
    [TestFixture]
    public class AuthSessionTests
    {
        private SplitzyContext _context;
        private AuthController _controller;
        private Mock<IJWTService> _jwt;
        private List<EmailMessage> _sent;

        [SetUp]
        public void Setup()
        {
            _context = TestHelper.CreateTestContext();
            _sent = [];
            var producer = new Mock<IMessageProducer>();
            producer.Setup(x => x.SendMessageAsync(It.IsAny<EmailMessage>()))
                .Callback<EmailMessage>(_sent.Add)
                .Returns(Task.CompletedTask);

            _jwt = new Mock<IJWTService>();
            _jwt.Setup(j => j.GenerateAccessToken(It.IsAny<int>())).Returns("access-token");
            _jwt.Setup(j => j.GenerateRefreshToken()).Returns("refresh-token");

            var config = new Mock<ISplitzyConfig>();
            config.Setup(c => c.App).Returns(new AppSettings { FrontendBaseUrl = "https://splitzy.test" });

            _controller = new AuthController(_context, _jwt.Object, new Mock<ILogger<AuthController>>().Object,
                producer.Object, config.Object,
                new MemoryCache(new MemoryCacheOptions()))
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };
        }

        [TearDown]
        public void TearDown() => _context?.Dispose();

        private async Task<User> AddVerifiedUserAsync()
        {
            var user = TestHelper.CreateTestUser("alice@example.com", "Alice");
            user.PasswordHash = HashingService.HashPassword("secret123");
            user.IsEmailVerified = true;
            user.IsRegistered = true;
            _context.Users.Add(user);
            await _context.SaveChangesAsync();
            return user;
        }

        private static JsonElement Body(IActionResult result) =>
            JsonSerializer.SerializeToElement(((ObjectResult)result).Value);

        private string SetCookie => _controller.Response.Headers.SetCookie.ToString();

        [Test]
        public async Task Login_Web_SetsRefreshCookie_AndKeepsTokenOutOfBody()
        {
            var user = await AddVerifiedUserAsync();

            var result = await _controller.Login(new LoginRequestDTO { Email = "alice@example.com", Password = "secret123" });

            var body = Body(result);
            Assert.That(body.GetProperty("Success").GetBoolean(), Is.True);
            Assert.That(body.GetProperty("Message").GetString(), Is.EqualTo("Login successful"));
            Assert.That(body.GetProperty("Data").GetProperty("Id").GetInt32(), Is.EqualTo(user.UserId));
            Assert.That(body.GetProperty("Data").GetProperty("Token").GetString(), Is.EqualTo("access-token"));
            Assert.That(body.GetProperty("Data").GetProperty("RefreshToken").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(SetCookie, Does.StartWith("refresh_token=refresh-token;"));
            Assert.That(SetCookie, Does.Contain("httponly").IgnoreCase.And.Contain("secure").IgnoreCase.And.Contain("samesite=none").IgnoreCase);

            var row = _context.RefreshTokens.Single();
            Assert.That(row.UserId, Is.EqualTo(user.UserId));
            Assert.That(row.TokenHash, Is.EqualTo(JWTService.HashToken("refresh-token")));
            Assert.That(row.IsRevoked, Is.False);
            Assert.That(row.ExpiresAt, Is.EqualTo(DateTime.UtcNow.AddDays(30)).Within(TimeSpan.FromMinutes(1)));
        }

        [Test]
        public async Task Login_Mobile_ReturnsRefreshTokenInBody()
        {
            await AddVerifiedUserAsync();
            _controller.Request.Headers["X-Platform"] = "mobile";

            var result = await _controller.Login(new LoginRequestDTO { Email = "alice@example.com", Password = "secret123" });

            Assert.That(Body(result).GetProperty("Data").GetProperty("RefreshToken").GetString(), Is.EqualTo("refresh-token"));
        }

        [Test]
        public async Task Refresh_Web_RotatesToken_AndSetsNewCookie()
        {
            var user = await AddVerifiedUserAsync();
            _context.RefreshTokens.Add(new RefreshToken
            {
                Id = Guid.NewGuid(),
                UserId = user.UserId,
                TokenHash = JWTService.HashToken("old-token"),
                ExpiresAt = DateTime.UtcNow.AddDays(10),
                CreatedAt = DateTime.UtcNow
            });
            await _context.SaveChangesAsync();
            _controller.Request.Headers.Cookie = "refresh_token=old-token";

            var result = await _controller.Refresh();

            var body = Body(result);
            Assert.That(body.GetProperty("AccessToken").GetString(), Is.EqualTo("access-token"));
            Assert.That(body.GetProperty("RefreshToken").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(SetCookie, Does.StartWith("refresh_token=refresh-token;"));
            var fresh = _context.RefreshTokens.Single(t => t.TokenHash == JWTService.HashToken("refresh-token"));
            Assert.That(fresh.IsRevoked, Is.False);
            Assert.That(_context.RefreshTokens.Single(t => t.TokenHash == JWTService.HashToken("old-token")).IsRevoked, Is.True);
        }

        [Test]
        public async Task Signup_QueuesWelcomeEmail_WithTheStoredVerificationLink()
        {
            await _controller.Signup(new SignupRequestDTO { Name = "Bob", Email = "bob@example.com", Password = "secret123" });

            var user = _context.Users.Single(u => u.Email == "bob@example.com");
            var verification = _context.EmailVerifications.Single(v => v.UserId == user.UserId);
            Assert.That(verification.IsUsed, Is.False);
            Assert.That(verification.ExpiresAt, Is.EqualTo(DateTime.UtcNow.AddHours(24)).Within(TimeSpan.FromMinutes(1)));
            AssertWelcomeEmail(_sent.Single(), "bob@example.com", "Bob", verification.Token);
        }

        [Test]
        public async Task ResendVerification_UnverifiedUser_AddsTokenAndQueuesWelcomeEmail()
        {
            var user = TestHelper.CreateTestUser("carol@example.com", "Carol");
            _context.Users.Add(user);
            await _context.SaveChangesAsync();

            var result = await _controller.ResendVerification(request: new ResendVerificationRequest { Email = "Carol@Example.com" });

            Assert.That(result, Is.TypeOf<OkResult>());
            var verification = _context.EmailVerifications.Single(v => v.UserId == user.UserId);
            Assert.That(verification.ExpiresAt, Is.EqualTo(DateTime.UtcNow.AddHours(24)).Within(TimeSpan.FromMinutes(1)));
            AssertWelcomeEmail(_sent.Single(), "carol@example.com", "Carol", verification.Token);
        }

        [Test]
        public async Task ResetPassword_DeletesRefreshCookie()
        {
            var user = await AddVerifiedUserAsync();
            var claims = new PasswordResetClaims(user.UserId, "stamp");
            _jwt.Setup(j => j.ValidatePasswordResetToken("reset")).Returns(claims);
            _jwt.Setup(j => j.IsPasswordStampCurrent(claims, It.IsAny<string?>())).Returns(true);

            var result = await _controller.ResetPassword(new ResetPasswordRequest { Token = "reset", NewPassword = "newsecret" });

            Assert.That(result, Is.TypeOf<OkObjectResult>());
            Assert.That(SetCookie, Does.StartWith("refresh_token=;"));
        }

        private static void AssertWelcomeEmail(EmailMessage email, string to, string name, string token)
        {
            Assert.That(email.ToEmail, Is.EqualTo(to));
            Assert.That(email.TemplateType, Is.EqualTo("Welcome"));
            var payload = JsonSerializer.SerializeToElement(email.Payload);
            Assert.That(payload.GetProperty("UserName").GetString(), Is.EqualTo(name));
            Assert.That(payload.GetProperty("VerificationLink").GetString(),
                Is.EqualTo($"https://splitzy.test/verify-email?token={token}"));
        }
    }
}
