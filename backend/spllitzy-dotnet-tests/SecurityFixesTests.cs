using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using splitzy_dotnet.Controllers;
using splitzy_dotnet.DTO;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Models;
using splitzy_dotnet.Services;
using splitzy_dotnet.Services.Interfaces;
using splitzy_dotnet.Templates;
using Microsoft.IdentityModel.Tokens;
using System.ComponentModel.DataAnnotations;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace spllitzy_dotnet_tests
{
    /// <summary>
    /// Password hashing, single-use reset tokens, email encoding, user list scoping and reminder checks.
    /// </summary>
    [TestFixture]
    public class SecurityFixesTests
    {
        private SplitzyContext _context;
        private JWTService _jwt;
        private AuthController _auth;
        private Mock<IMessageProducer> _producer;
        private Mock<ISplitzyConfig> _config;

        [SetUp]
        public void Setup()
        {
            _context = TestHelper.CreateTestContext();
            _producer = new Mock<IMessageProducer>();

            var config = _config = new Mock<ISplitzyConfig>();
            config.Setup(c => c.App).Returns(new AppSettings { FrontendBaseUrl = "https://splitzy.test" });
            config.Setup(c => c.Jwt).Returns(new JwtSettings
            {
                Key = new string('k', 64),
                Issuer = "splitzy",
                Audience = "splitzy-users",
                ExpiryMinutes = 10
            });
            config.Setup(c => c.OtpJwt).Returns(new OtpJwtSettings { Key = new string('o', 64), ExpiryMinutes = 10 });

            _jwt = new JWTService(new Mock<ILogger<JWTService>>().Object, config.Object);
            _auth = new AuthController(_context, _jwt, new Mock<ILogger<AuthController>>().Object, _producer.Object, config.Object,
                new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()))
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };
        }

        [TearDown]
        public void TearDown() => _context?.Dispose();

        private static string LegacyHash(string password) =>
            Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(password)));

        private async Task<User> AddVerifiedUserAsync(string passwordHash)
        {
            var user = TestHelper.CreateTestUser("alice@example.com", "Alice");
            user.PasswordHash = passwordHash;
            user.IsEmailVerified = true;
            _context.Users.Add(user);
            await _context.SaveChangesAsync();
            return user;
        }

        // ---------- Password hashing ----------

        [Test]
        public void HashPassword_IsSaltedAndVerifies()
        {
            var first = HashingService.HashPassword("secret123");
            var second = HashingService.HashPassword("secret123");

            Assert.That(first, Is.Not.EqualTo(second), "same password must hash differently (salt)");
            Assert.That(HashingService.VerifyPassword("secret123", first, out var rehash), Is.True);
            Assert.That(rehash, Is.False);
            Assert.That(HashingService.VerifyPassword("wrong", first), Is.False);
        }

        [Test]
        public void VerifyPassword_LegacySha256_MatchesAndAsksForRehash()
        {
            var legacy = LegacyHash("secret123");

            Assert.That(HashingService.VerifyPassword("secret123", legacy, out var rehash), Is.True);
            Assert.That(rehash, Is.True);
            Assert.That(HashingService.VerifyPassword("wrong", legacy, out rehash), Is.False);
            Assert.That(rehash, Is.False);
        }

        [Test]
        public void VerifyPassword_NonHashValue_ReturnsFalseWithoutThrowing()
        {
            // Google sign-ins store a random GUID string, and tests use plain text
            Assert.That(HashingService.VerifyPassword("anything", Guid.NewGuid().ToString()), Is.False);
            Assert.That(HashingService.VerifyPassword("anything", "hashedpassword"), Is.False);
            Assert.That(HashingService.VerifyPassword("anything", ""), Is.False);
        }

        [Test]
        public async Task Login_LegacyHash_SucceedsAndUpgradesHash()
        {
            var legacy = LegacyHash("secret123");
            var user = await AddVerifiedUserAsync(legacy);

            var result = await _auth.Login(new LoginRequestDTO { Email = "alice@example.com", Password = "secret123" });

            Assert.That(result, Is.TypeOf<OkObjectResult>());
            var stored = _context.Users.Single(u => u.UserId == user.UserId).PasswordHash!;
            Assert.That(stored, Is.Not.EqualTo(legacy));
            Assert.That(HashingService.VerifyPassword("secret123", stored, out var rehash), Is.True);
            Assert.That(rehash, Is.False);
        }

        [Test]
        public async Task Login_NewHash_WrongPassword_Returns401()
        {
            await AddVerifiedUserAsync(HashingService.HashPassword("secret123"));

            var result = await _auth.Login(new LoginRequestDTO { Email = "alice@example.com", Password = "nope" });

            Assert.That(result, Is.TypeOf<UnauthorizedObjectResult>());
        }

        /// <summary>
        /// Two requests racing on one user: <c>slow</c> has already read the user (it stays tracked with the old
        /// password hash, like a request that read before the other one committed); <c>fast</c> commits first.
        /// </summary>
        private (AuthController Slow, AuthController Fast, Func<SplitzyContext> OpenDb) RacingRequests(User user)
        {
            var options = new DbContextOptionsBuilder<SplitzyContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
                .Options;
            using (var seed = new SplitzyContext(options))
            {
                seed.Users.Add(user);
                seed.SaveChanges();
            }

            AuthController Controller(SplitzyContext db) =>
                new(db, _jwt, new Mock<ILogger<AuthController>>().Object, _producer.Object, _config.Object,
                    new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()))
                {
                    ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
                };

            var slowDb = new SplitzyContext(options);
            slowDb.Users.Single(u => u.UserId == user.UserId);
            return (Controller(slowDb), Controller(new SplitzyContext(options)), () => new SplitzyContext(options));
        }

        private static User VerifiedUser(string passwordHash)
        {
            var user = TestHelper.CreateTestUser("alice@example.com", "Alice");
            user.PasswordHash = passwordHash;
            user.IsEmailVerified = true;
            return user;
        }

        [Test]
        public async Task Login_LegacyRehash_RacingPasswordReset_DoesNotRestoreOldPassword()
        {
            var user = VerifiedUser(LegacyHash("oldpass1"));
            var (login, reset, openDb) = RacingRequests(user);
            var token = _jwt.GeneratePasswordResetToken(user.UserId, user.PasswordHash);

            // Reset commits after login has read (and verified) the legacy hash, before login saves the rehash
            var resetResult = await reset.ResetPassword(new ResetPasswordRequest { Token = token, NewPassword = "newpass1" });
            var loginResult = await login.Login(new LoginRequestDTO { Email = "alice@example.com", Password = "oldpass1" });

            Assert.That(resetResult, Is.TypeOf<OkObjectResult>());
            Assert.That(loginResult, Is.TypeOf<UnauthorizedObjectResult>(), "stale login must be aborted");
            using var db = openDb();
            var stored = db.Users.Single().PasswordHash!;
            Assert.That(HashingService.VerifyPassword("newpass1", stored), Is.True);
            Assert.That(HashingService.VerifyPassword("oldpass1", stored), Is.False);
            Assert.That(db.RefreshTokens.Any(), Is.False, "aborted login must not issue a session");
        }

        [Test]
        public async Task ResetPassword_SameLinkUsedConcurrently_OnlyOneSucceeds()
        {
            var user = VerifiedUser(HashingService.HashPassword("oldpass1"));
            var (second, first, openDb) = RacingRequests(user);
            var token = _jwt.GeneratePasswordResetToken(user.UserId, user.PasswordHash);

            // Both requests validated the stamp against the old hash; the first one commits
            var firstResult = await first.ResetPassword(new ResetPasswordRequest { Token = token, NewPassword = "newpass1" });
            var secondResult = await second.ResetPassword(new ResetPasswordRequest { Token = token, NewPassword = "attacker1" });

            Assert.That(firstResult, Is.TypeOf<OkObjectResult>());
            Assert.That(secondResult, Is.TypeOf<UnauthorizedObjectResult>());
            using var db = openDb();
            var stored = db.Users.Single().PasswordHash!;
            Assert.That(HashingService.VerifyPassword("newpass1", stored), Is.True);
            Assert.That(HashingService.VerifyPassword("attacker1", stored), Is.False);
        }

        // ---------- Password reset ----------

        [Test]
        public async Task ResetPassword_TokenWorksOnceOnly()
        {
            var user = await AddVerifiedUserAsync(HashingService.HashPassword("oldpass1"));
            var token = _jwt.GeneratePasswordResetToken(user.UserId, user.PasswordHash);

            var first = await _auth.ResetPassword(new ResetPasswordRequest { Token = token, NewPassword = "newpass1" });
            var second = await _auth.ResetPassword(new ResetPasswordRequest { Token = token, NewPassword = "attacker1" });

            Assert.That(first, Is.TypeOf<OkObjectResult>());
            Assert.That(second, Is.TypeOf<UnauthorizedObjectResult>());
            var stored = _context.Users.Single().PasswordHash!;
            Assert.That(HashingService.VerifyPassword("newpass1", stored), Is.True);
            Assert.That(HashingService.VerifyPassword("attacker1", stored), Is.False);
        }

        [Test]
        public async Task ResetPassword_MalformedToken_Returns401()
        {
            await AddVerifiedUserAsync(HashingService.HashPassword("oldpass1"));

            var result = await _auth.ResetPassword(new ResetPasswordRequest { Token = "not-a-jwt", NewPassword = "newpass1" });

            Assert.That(result, Is.TypeOf<UnauthorizedObjectResult>());
        }

        [TestCase("", false)]
        [TestCase("1234567", false)]
        [TestCase("12345678", true)]
        public void ResetPasswordRequest_RequiresEightCharacters(string password, bool valid)
        {
            var request = new ResetPasswordRequest { Token = "t", NewPassword = password };

            var isValid = Validator.TryValidateObject(request, new ValidationContext(request), new List<ValidationResult>(), true);

            Assert.That(isValid, Is.EqualTo(valid));
        }

        // ---------- Email templates ----------

        [Test]
        public void EmailTemplates_EncodeUserInput()
        {
            var html = new GroupAddedTemplate().Build("<b>Eve</b>", "<a href=\"https://evil.test\">Pay here</a>", "Bob & Co");
            var invite = new GroupInvitationTemplate().Build("<script>x</script>", "<img src=x>");

            Assert.That(html, Does.Not.Contain("<a href=\"https://evil.test\">"));
            Assert.That(html, Does.Contain("&lt;b&gt;Eve&lt;/b&gt;"));
            Assert.That(html, Does.Contain("Bob &amp; Co"));
            Assert.That(invite, Does.Not.Contain("<script>"));
            Assert.That(invite, Does.Not.Contain("<img src=x>"));
        }

        // ---------- User list ----------

        [Test]
        public async Task GetAllUsers_ExcludesPeopleOutsideCallersGroups()
        {
            await TestHelper.SeedTestDataAsync(_context); // user1..3 share a group
            _context.Users.Add(TestHelper.CreateTestUser("stranger@example.com", "Stranger"));
            await _context.SaveChangesAsync();

            var controller = new UserController(_context, new Mock<ILogger<UserController>>().Object);
            TestHelper.SetCaller(controller, _context.Users.Single(u => u.Email == "user1@example.com").UserId);

            var result = await controller.GetAll();

            var users = (List<LoginUserDTO>)((OkObjectResult)result.Result!).Value!;
            Assert.That(users.Select(u => u.Email), Is.EquivalentTo(new[] { "user1@example.com", "user2@example.com", "user3@example.com" }));
        }

        // ---------- Reminders ----------

        private async Task<(DashboardController controller, int user1, int user2, int user3)> ReminderSetupAsync(int callerEmailIndex)
        {
            // Balances: user1 +50, user2 -30, user3 -20  →  user2 owes user1 30, user3 owes user1 20
            await TestHelper.SeedTestDataAsync(_context);
            int Id(int i) => _context.Users.Single(u => u.Email == $"user{i}@example.com").UserId;

            var controller = new DashboardController(_context, _producer.Object, new Mock<ILogger<DashboardController>>().Object);
            TestHelper.SetCaller(controller, Id(callerEmailIndex));
            return (controller, Id(1), Id(2), Id(3));
        }

        private static object? Prop(IActionResult result, string name)
        {
            var value = ((ObjectResult)result).Value!;
            return value.GetType().GetProperty(name)!.GetValue(value);
        }

        [Test]
        public async Task SendReminder_UsesServerComputedDebt_AndQueuesEmail()
        {
            var (controller, user1, user2, _) = await ReminderSetupAsync(1);
            EmailMessage? queued = null;
            _producer.Setup(p => p.SendMessageAsync(It.IsAny<EmailMessage>()))
                .Callback<EmailMessage>(m => queued = m)
                .Returns(Task.CompletedTask);

            var result = await controller.SendReminder(new ReminderRequestForPayment
            {
                OwedUserId = user2,
                OwedToUserId = user1,
                Amount = 99999 // client value is ignored
            });

            Assert.That(result, Is.TypeOf<OkObjectResult>());
            Assert.That(Prop(result, "amount"), Is.EqualTo(30m));
            Assert.That(queued, Is.Not.Null);
            Assert.That(queued!.TemplateType, Is.EqualTo("Reminder"));
            Assert.That(queued.ToEmail, Is.EqualTo("user2@example.com"));
            var payload = JsonDocument.Parse(JsonSerializer.Serialize(queued.Payload)).RootElement;
            Assert.That(payload.GetProperty("Amount").GetDecimal(), Is.EqualTo(30m));
        }

        [Test]
        public async Task SendReminder_CallerIsNotCreditor_Returns403AndSendsNothing()
        {
            var (controller, user1, user2, _) = await ReminderSetupAsync(3);

            var result = await controller.SendReminder(new ReminderRequestForPayment
            {
                OwedUserId = user2,
                OwedToUserId = user1, // caller (user3) pretends to be user1
                Amount = 10
            });

            Assert.That((result as ObjectResult)?.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden));
            _producer.Verify(p => p.SendMessageAsync(It.IsAny<EmailMessage>()), Times.Never);
        }

        [Test]
        public async Task SendReminder_NoDebt_Returns400AndSendsNothing()
        {
            var (controller, _, user2, user3) = await ReminderSetupAsync(2);

            var result = await controller.SendReminder(new ReminderRequestForPayment
            {
                OwedUserId = user3, // user3 owes user1, not user2
                OwedToUserId = user2,
                Amount = 10
            });

            Assert.That(result, Is.TypeOf<BadRequestObjectResult>());
            _producer.Verify(p => p.SendMessageAsync(It.IsAny<EmailMessage>()), Times.Never);
        }

        [Test]
        public async Task SendReminder_ToSelf_Returns400AndSendsNothing()
        {
            var (controller, user1, _, _) = await ReminderSetupAsync(1);

            var result = await controller.SendReminder(new ReminderRequestForPayment
            {
                OwedUserId = user1,
                OwedToUserId = user1,
                Amount = 10
            });

            Assert.That(result, Is.TypeOf<BadRequestObjectResult>());
            _producer.Verify(p => p.SendMessageAsync(It.IsAny<EmailMessage>()), Times.Never);
        }

        [Test]
        public async Task GetDashboard_PersonBreakdown_UnchangedByNettingRefactor()
        {
            var (controller, _, user2, user3) = await ReminderSetupAsync(1);

            var dto = (UserDTO)((OkObjectResult)(await controller.GetDashboard()).Result!).Value!;

            Assert.That(dto.OwedFrom.ToDictionary(p => p.Id, p => p.Amount),
                Is.EquivalentTo(new Dictionary<int, decimal> { [user2] = 30m, [user3] = 20m }));
            Assert.That(dto.OweTo, Is.Empty);
            Assert.That(dto.YouAreOwed, Is.EqualTo(50m));

            TestHelper.SetCaller(controller, user2);
            var debtor = (UserDTO)((OkObjectResult)(await controller.GetDashboard()).Result!).Value!;
            Assert.That(debtor.OweTo.Single().Amount, Is.EqualTo(30m));
            Assert.That(debtor.YouOwe, Is.EqualTo(30m));
            Assert.That(debtor.OwedFrom, Is.Empty);
        }

        // ---------- Forgot password → reset (wiring) ----------

        [Test]
        public async Task ForgetPassword_EmailedLink_ResetsPasswordOnce()
        {
            await AddVerifiedUserAsync(HashingService.HashPassword("oldpass1"));
            EmailMessage? queued = null;
            _producer.Setup(p => p.SendMessageAsync(It.IsAny<EmailMessage>()))
                .Callback<EmailMessage>(m => queued = m)
                .Returns(Task.CompletedTask);

            await _auth.ForgetPassword(new ForgetPasswordRequestUser { Email = "alice@example.com" });

            var link = JsonDocument.Parse(JsonSerializer.Serialize(queued!.Payload)).RootElement.GetProperty("ResetLink").GetString()!;
            var token = link[(link.IndexOf("token=", StringComparison.Ordinal) + "token=".Length)..];

            Assert.That(await _auth.ResetPassword(new ResetPasswordRequest { Token = token, NewPassword = "newpass1" }), Is.TypeOf<OkObjectResult>());
            Assert.That(await _auth.ResetPassword(new ResetPasswordRequest { Token = token, NewPassword = "newpass2" }), Is.TypeOf<UnauthorizedObjectResult>());
        }

        [Test]
        public async Task ResetPassword_LinkWithoutPasswordStamp_IsRejected()
        {
            var hash = HashingService.HashPassword("oldpass1");
            var user = await AddVerifiedUserAsync(hash);
            // Issued before reset links were single-use; the last of those expired long ago
            var legacy = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
                issuer: "splitzy",
                audience: "splitzy-users",
                claims: [new Claim(JwtRegisteredClaimNames.Sub, user.UserId.ToString()), new Claim("typ", "password_reset")],
                expires: DateTime.UtcNow.AddMinutes(10),
                signingCredentials: new SigningCredentials(
                    new SymmetricSecurityKey(Encoding.UTF8.GetBytes(new string('o', 64))), SecurityAlgorithms.HmacSha256)));

            var result = await _auth.ResetPassword(new ResetPasswordRequest { Token = legacy, NewPassword = "newpass1" });

            Assert.That(result, Is.TypeOf<UnauthorizedObjectResult>());
            Assert.That(_context.Users.Single().PasswordHash, Is.EqualTo(hash));
        }

        [Test]
        public async Task ResetPassword_InvalidModel_Returns400AndKeepsPassword()
        {
            var hash = HashingService.HashPassword("oldpass1");
            var user = await AddVerifiedUserAsync(hash);
            var token = _jwt.GeneratePasswordResetToken(user.UserId, hash);
            _auth.ModelState.AddModelError(nameof(ResetPasswordRequest.NewPassword), "too short");

            var result = await _auth.ResetPassword(new ResetPasswordRequest { Token = token, NewPassword = "" });

            Assert.That(result, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(_context.Users.Single().PasswordHash, Is.EqualTo(hash));
        }

        // ---------- All email templates encode ----------

        [Test]
        public void EveryEmailTemplate_EncodesInput()
        {
            const string evil = "<i>x</i>\"";
            var outputs = new[]
            {
                new WelcomeEmailTemplate().Build(evil, evil),
                new WelcomeGoogleTemplate().Build(evil),
                new ReminderTemplate().Build(evil, 10m, evil),
                new GroupAddedTemplate().Build(evil, evil, evil),
                new ForgotPasswordTemplate().Build(evil),
                new GroupInvitationTemplate().Build(evil, evil),
            };

            foreach (var html in outputs)
            {
                Assert.That(html, Does.Not.Contain("<i>x</i>"));
                Assert.That(html, Does.Contain("&lt;i&gt;x&lt;/i&gt;&quot;"));
            }
        }

        [Test]
        public void GroupInvitation_EncodesTheSignupUrl()
        {
            var site = EmailTemplateBase.SiteUrl;
            try
            {
                EmailTemplateBase.SiteUrl = "https://x.in/?a=1&b=\"<i>";
                var html = new GroupInvitationTemplate().Build("Ann", "Trip");

                Assert.That(html, Does.Not.Contain(EmailTemplateBase.SiteUrl));
                Assert.That(html, Does.Contain(">https://x.in/?a=1&amp;b=&quot;&lt;i&gt;</a>"));
            }
            finally
            {
                EmailTemplateBase.SiteUrl = site;
            }
        }

        // ---------- Reminder email via the queue consumer ----------

        [Test]
        public async Task EmailConsumer_Reminder_KeepsSubjectAndEncodesBody()
        {
            var emailService = new Mock<IEmailService>();
            var provider = new Mock<IServiceProvider>();
            provider.Setup(p => p.GetService(typeof(IEmailService))).Returns(emailService.Object);
            var scope = new Mock<Microsoft.Extensions.DependencyInjection.IServiceScope>();
            scope.Setup(s => s.ServiceProvider).Returns(provider.Object);
            var scopeFactory = new Mock<Microsoft.Extensions.DependencyInjection.IServiceScopeFactory>();
            scopeFactory.Setup(f => f.CreateScope()).Returns(scope.Object);

            var consumer = new splitzy_dotnet.Services.BackgroundServices.EmailConsumer(
                new Mock<ILogger<splitzy_dotnet.Services.BackgroundServices.EmailConsumer>>().Object,
                scopeFactory.Object,
                new Mock<ISplitzyConfig>().Object);

            var handle = consumer.GetType().GetMethod("HandleEmailProcessing",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;

            await (Task)handle.Invoke(consumer, new object[]
            {
                new EmailMessage
                {
                    ToEmail = "user2@example.com",
                    TemplateType = "Reminder",
                    Payload = new { UserName = "<b>Eve</b>", Amount = 30m, OwedTo = "Bob" }
                }
            })!;

            emailService.Verify(e => e.SendAsync(
                "user2@example.com",
                $"Reminder: You owe ₹{30m:N2} to Bob",
                It.Is<string>(html => html.Contains("&lt;b&gt;Eve&lt;/b&gt;") && !html.Contains("<b>Eve</b>"))),
                Times.Once);
        }

        // ---------- Authorization guard ----------

        [Test]
        public void EveryControllerAction_RequiresAuthOrIsExplicitlyAnonymous()
        {
            // No global fallback policy exists, so an endpoint without [Authorize] is public by accident
            // (that is how /api/email/* became an open relay).
            var actions = typeof(AuthController).Assembly.GetTypes()
                .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract)
                .SelectMany(t => t.GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.DeclaredOnly)
                    .Where(m => !m.IsSpecialName && !m.IsDefined(typeof(NonActionAttribute), true))
                    .Select(m => (Controller: t, Action: m)))
                .ToList();

            Assert.That(actions, Has.Count.GreaterThan(20), "sanity: controller actions were found");

            var unprotected = actions
                .Where(a => !a.Controller.IsDefined(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), true)
                         && !a.Controller.IsDefined(typeof(Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute), true)
                         && !a.Action.IsDefined(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), true)
                         && !a.Action.IsDefined(typeof(Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute), true))
                .Select(a => $"{a.Controller.Name}.{a.Action.Name}")
                .ToList();

            Assert.That(unprotected, Is.Empty);
        }

        // ---------- Development-only email test endpoints ----------

        [TestCase("Development", false)]
        [TestCase("Production", true)]
        [TestCase("Beta", true)]
        public void DevelopmentOnly_Returns404OutsideDevelopment(string environment, bool blocked)
        {
            var env = new Mock<Microsoft.AspNetCore.Hosting.IWebHostEnvironment>();
            env.Setup(e => e.EnvironmentName).Returns(environment);
            var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection()
                .AddSingleton(env.Object)
                .BuildServiceProvider();
            var actionContext = new ActionContext(
                new DefaultHttpContext { RequestServices = services },
                new Microsoft.AspNetCore.Routing.RouteData(),
                new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor());
            var context = new Microsoft.AspNetCore.Mvc.Filters.ResourceExecutingContext(
                actionContext,
                new List<Microsoft.AspNetCore.Mvc.Filters.IFilterMetadata>(),
                new List<Microsoft.AspNetCore.Mvc.ModelBinding.IValueProviderFactory>());

            new DevelopmentOnlyAttribute().OnResourceExecuting(context);

            if (blocked)
                Assert.That(context.Result, Is.TypeOf<NotFoundResult>());
            else
                Assert.That(context.Result, Is.Null);
        }

        [Test]
        public void EmailController_IsDevelopmentOnly()
        {
            Assert.That(typeof(EmailController).IsDefined(typeof(DevelopmentOnlyAttribute), true), Is.True);
        }
    }
}
