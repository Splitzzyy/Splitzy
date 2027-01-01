using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using splitzy_dotnet.Application;
using splitzy_dotnet.Controllers;
using splitzy_dotnet.DTO;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Models;
using splitzy_dotnet.Services;
using splitzy_dotnet.Services.BackgroundServices;
using splitzy_dotnet.Services.Interfaces;
using splitzy_dotnet.Services.Push;
using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace spllitzy_dotnet_tests
{
    /// <summary>Issues #209 to #220.</summary>
    [TestFixture]
    public class BackendHardeningTests
    {
        private const string Password = "Correct-horse-1";

        private SplitzyContext _context = null!;
        private Mock<IMessageProducer> _producer = null!;
        private Mock<ISplitzyConfig> _config = null!;
        private Recorder<AuthController> _log = null!;
        private JWTService _jwt = null!;
        private AuthController _auth = null!;

        [SetUp]
        public void Setup()
        {
            _context = TestHelper.CreateTestContext();
            _producer = new Mock<IMessageProducer>();
            _config = new Mock<ISplitzyConfig>();
            _config.Setup(c => c.App).Returns(new AppSettings { FrontendBaseUrl = "https://splitzy.test" });
            _config.Setup(c => c.Jwt).Returns(new JwtSettings { Key = new string('k', 64), Issuer = "i", Audience = "a", ExpiryMinutes = 10 });
            _config.Setup(c => c.OtpJwt).Returns(new OtpJwtSettings { Key = new string('o', 64), ExpiryMinutes = 10 });
            _config.Setup(c => c.Email).Returns(new EmailSettings { Address = "from@example.com", Host = "127.0.0.1", Port = 1 });
            _config.Setup(c => c.Messaging).Returns(new MessagingSettings
            {
                MainQueue = "main", RetryQueue = "retry", DeadLetterQueue = "dead", MaxRetryCount = 5, RetryDelayTimeoutSeconds = 3000
            });
            _log = new Recorder<AuthController>();
            _jwt = new JWTService(_config.Object);
            _auth = new AuthController(_context, _jwt, _log, _producer.Object, _config.Object, new MemoryCache(new MemoryCacheOptions()))
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };
        }

        [TearDown]
        public void TearDown() => _context.Dispose();

        private sealed class Recorder<T> : ILogger<T>
        {
            public readonly List<(LogLevel Level, string Text, Exception? Exception)> Entries = [];
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> format) =>
                Entries.Add((level, format(state, ex), ex));
        }

        private async Task<User> AddUserAsync(string email, bool verified)
        {
            var user = TestHelper.CreateTestUser(email, "Ann");
            user.PasswordHash = HashingService.HashPassword(Password);
            user.IsEmailVerified = user.IsRegistered = verified;
            _context.Users.Add(user);
            await _context.SaveChangesAsync();
            return user;
        }

        private async Task<string?> LoginMessage(string email, string password) =>
            ((await _auth.Login(new LoginRequestDTO { Email = email, Password = password }) as UnauthorizedObjectResult)?
                .Value as ApiResponse<string>)?.Message;

        private static bool IsValid(object dto) =>
            Validator.TryValidateObject(dto, new ValidationContext(dto), null, validateAllProperties: true);

        // ---------- #210: test endpoint ----------

        [Test]
        public void TestController_IsGone() =>
            Assert.That(typeof(AuthController).Assembly.GetType("splitzy_dotnet.Controllers.TestController"), Is.Null);

        // ---------- #211: auth ----------

        [TestCase(nameof(AuthController.Signup))]
        [TestCase(nameof(AuthController.VerifyEmail))]
        [TestCase("VerifyEmailFromLink")]
        public void SignupAndVerifyEmail_UseTheLoginLimit(string action) =>
            Assert.That(typeof(AuthController).GetMethod(action)!
                .GetCustomAttribute<Microsoft.AspNetCore.RateLimiting.EnableRateLimitingAttribute>()?.PolicyName, Is.EqualTo("login"));

        [Test]
        public async Task Login_TellsOnlyThePasswordHolderThatTheEmailIsUnverified()
        {
            await AddUserAsync("new@example.com", verified: false);

            Assert.That(await LoginMessage("new@example.com", "wrong"), Is.EqualTo("Invalid credentials"));
            Assert.That(await LoginMessage("nobody@example.com", "wrong"), Is.EqualTo("Invalid credentials"));
            Assert.That(await LoginMessage("new@example.com", Password), Is.EqualTo("Please verify your email before logging in"));
        }

        [Test]
        public void ResetToken_WithoutAPasswordStamp_IsRejected() =>
            Assert.That(_jwt.IsPasswordStampCurrent(new PasswordResetClaims(1, null), "hash"), Is.False);

        [Test]
        public async Task VerificationTokens_Are32RandomBytes()
        {
            await _auth.Signup(new SignupRequestDTO { Name = "Ann", Email = "new@example.com", Password = Password });
            Assert.That((await _context.EmailVerifications.SingleAsync()).Token, Does.Match("^[0-9a-f]{64}$"));
        }

        [Test]
        public async Task BrokerDown_ForgetAndResend_StillAnswerOk_AndCanBeRetriedAtOnce()
        {
            await AddUserAsync("ann@example.com", verified: true);
            await AddUserAsync("new@example.com", verified: false);
            _producer.Setup(p => p.SendMessageAsync(It.IsAny<EmailMessage>())).ThrowsAsync(new Exception("broker down"));

            for (var i = 0; i < 2; i++)
            {
                Assert.That(await _auth.ForgetPassword(new ForgetPasswordRequestUser { Email = "ann@example.com" }), Is.TypeOf<OkObjectResult>());
                Assert.That(await _auth.ResendVerification("new@example.com"), Is.TypeOf<OkResult>());
            }

            _producer.Verify(p => p.SendMessageAsync(It.IsAny<EmailMessage>()), Times.Exactly(4), "a failed send starts no cooldown");
            Assert.That(_log.Entries.Count(e => e.Level == LogLevel.Error), Is.EqualTo(4));
        }

        // ---------- #212: input limits ----------

        [TestCase(100, 150, 128, true)]
        [TestCase(101, 150, 128, false)]
        [TestCase(100, 151, 128, false)]
        [TestCase(100, 150, 129, false)]
        [TestCase(100, 150, 8, true)]
        [TestCase(100, 150, 7, false)]
        public void Signup_Limits(int name, int email, int password, bool valid) =>
            Assert.That(IsValid(new SignupRequestDTO
            {
                Name = new string('n', name), Email = new string('e', email - 6) + "@ex.in", Password = new string('p', password)
            }), Is.EqualTo(valid));

        [Test]
        public void NewPasswords_CannotBeOnlySpaces()
        {
            var spaces = new string(' ', 8);
            Assert.That(IsValid(new SignupRequestDTO { Name = "Ann", Email = "a@ex.in", Password = spaces }), Is.False);
            Assert.That(IsValid(new ResetPasswordRequest { Token = "t", NewPassword = spaces }), Is.False);
        }

        [TestCase(7, false)]
        [TestCase(8, true)]
        [TestCase(128, true)]
        [TestCase(129, false)]
        public void ResetPassword_Limits(int password, bool valid) =>
            Assert.That(IsValid(new ResetPasswordRequest { Token = "t", NewPassword = new string('p', password) }), Is.EqualTo(valid));

        [TestCase(1, true)]     // passwords set under older rules must keep working
        [TestCase(1024, true)]
        [TestCase(1025, false)]
        public void Login_LimitsOnlyTheMaximumPasswordLength(int password, bool valid) =>
            Assert.That(IsValid(new LoginRequestDTO { Email = "a@ex.in", Password = new string('p', password) }), Is.EqualTo(valid));

        [Test]
        public void EmailFields_AreLimitedToTheColumnLength()
        {
            var tooLong = new string('e', 145) + "@ex.in";
            Assert.That(IsValid(new LoginRequestDTO { Email = tooLong, Password = "x" }), Is.False);
            Assert.That(IsValid(new ForgetPasswordRequestUser { Email = tooLong }), Is.False);
            Assert.That(typeof(AuthController).GetMethod(nameof(AuthController.ResendVerification))!.GetParameters()[0]
                .GetCustomAttribute<MaxLengthAttribute>()?.Length, Is.EqualTo(150));
            Assert.That(IsValid(new ResendVerificationRequest { Email = tooLong }), Is.False);
            Assert.That(typeof(AuthController).GetMethod("VerifyEmailFromLink")!.GetParameters()[0]
                .GetCustomAttribute<MaxLengthAttribute>()?.Length, Is.EqualTo(200), "like the body of the POST");
        }

        // ---------- #213: invites per request ----------

        [TestCase(500, true)]
        [TestCase(501, false)]
        public void InviteLists_AreLimitedBeforeTheyAreProcessed_AlsoWithDuplicates(int count, bool valid)
        {
            var emails = Enumerable.Repeat("a@ex.in", count).ToList();
            Assert.That(IsValid(new GroupDTO.CreateGroupRequest { GroupName = "Trip", UserEmails = emails }), Is.EqualTo(valid));
            Assert.That(IsValid(new AddUsersToGroupRequest { UserEmails = emails }), Is.EqualTo(valid));
        }

        [TestCase(50, true)]
        [TestCase(51, false)]
        public async Task Invites_AreCappedPerRequest(int count, bool accepted)
        {
            var me = await AddUserAsync("me@example.com", verified: true);
            var groups = new GroupController(_context, NullLogger<GroupController>.Instance, _producer.Object);
            TestHelper.SetCaller(groups, me.UserId);
            List<string> Emails(string prefix) => Enumerable.Range(0, count).Select(i => $"{prefix}{i}@example.com").ToList();

            var created = await groups.CreateGroup(new GroupDTO.CreateGroupRequest { GroupName = "Trip", UserEmails = Emails("a") });

            var group = TestHelper.CreateTestGroup();
            _context.Groups.Add(group);
            await _context.SaveChangesAsync();
            _context.GroupMembers.Add(TestHelper.CreateTestGroupMember(group.GroupId, me.UserId));
            await _context.SaveChangesAsync();
            var added = await groups.AddUsersToGroup(group.GroupId, new AddUsersToGroupRequest { UserEmails = Emails("b") });

            var expected = accepted ? typeof(OkObjectResult) : typeof(BadRequestObjectResult);
            Assert.That(created, Is.TypeOf(expected));
            Assert.That(added, Is.TypeOf(expected));
            Assert.That(await _context.Users.CountAsync(), Is.EqualTo(accepted ? 101 : 1));
            _producer.Verify(p => p.SendMessageAsync(It.IsAny<EmailMessage>()), Times.Exactly(accepted ? 100 : 0));
        }

        // ---------- #214: no email addresses in logs ----------

        [Test]
        public async Task AuthLogs_ContainNoEmail_AndFailedLoginsAreNotErrors()
        {
            await _auth.Signup(new SignupRequestDTO { Name = "Ann", Email = "ann@example.com", Password = Password });
            var user = await _context.Users.SingleAsync();
            user.IsEmailVerified = user.IsRegistered = true;
            await _context.SaveChangesAsync();
            await _auth.Signup(new SignupRequestDTO { Name = "Ann", Email = "ann@example.com", Password = Password });
            await LoginMessage("nobody@example.com", "wrong");
            await LoginMessage("ann@example.com", "wrong");
            await LoginMessage("ann@example.com", Password);

            Assert.That(_log.Entries, Has.Count.EqualTo(5));
            Assert.That(_log.Entries.Select(e => e.Text), Has.None.Contains("@"));
            Assert.That(_log.Entries.Select(e => e.Level), Has.None.EqualTo(LogLevel.Error));
        }

        [Test]
        public void EmailService_LogsOnlyTheErrorType()
        {
            var log = new Recorder<EMailService>();
            // Fails before connecting, with the address in the exception text
            Assert.That(() => new EMailService(log, _config.Object).SendAsync("ann@example.com", "s", "h"), Throws.Exception);
            Assert.That(log.Entries.Single().Text, Does.Match("^Error sending email: [A-Za-z]+$"));
        }

        [TestCase(null, "from@example.com")] // Gmail: settings without a user name keep working
        [TestCase("", "from@example.com")]
        [TestCase("resend", "resend")]
        public void EmailLogin_IsTheUserName_OrElseTheAddress(string? userName, string login)
        {
            var email = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Email:Address"] = "from@example.com",
                ["Email:UserName"] = userName,
            }).Build().GetSection("Email").Get<EmailSettings>()!;
            Assert.That(email.Login, Is.EqualTo(login));
            Assert.That(email.Address, Is.EqualTo("from@example.com"), "the sender stays the address");
        }

        // ---------- #215: no exception text in responses ----------

        [Test]
        public async Task Failures_AreLogged_NotReturned()
        {
            var userLog = new Recorder<UserController>();
            var dashboardLog = new Recorder<DashboardController>();
            var users = new UserController(_context, userLog);
            var dashboard = new DashboardController(_context, _producer.Object, dashboardLog);
            TestHelper.SetCaller(users, 1);
            TestHelper.SetCaller(dashboard, 1);
            await _context.DisposeAsync(); // every query now throws

            var summary = (ObjectResult)(await users.GetUserGroupSummary()).Result!;
            var recent = (ObjectResult)await dashboard.GetRecentActivity();

            Assert.That((summary.StatusCode, summary.Value), Is.EqualTo((500, (object)"An error occurred while retrieving the summary.")));
            Assert.That((recent.StatusCode, recent.Value), Is.EqualTo((500, (object)"An error occurred while fetching recent activity.")));
            Assert.That(userLog.Entries.Single().Exception, Is.TypeOf<ObjectDisposedException>());
            Assert.That(dashboardLog.Entries.Single().Exception, Is.TypeOf<ObjectDisposedException>());
        }

        [TestCase("garbage")]
        [TestCase("a.b.c")]
        [TestCase(null)] // correctly signed, but an access token
        public async Task ResetPassword_BadToken_GetsAGenericMessage(string? token)
        {
            var result = await _auth.ResetPassword(new ResetPasswordRequest { Token = token ?? _jwt.GenerateAccessToken(1), NewPassword = Password });
            Assert.That(JsonSerializer.Serialize(((UnauthorizedObjectResult)result).Value),
                Is.EqualTo("""{"success":false,"message":"Invalid or expired reset token"}"""));
        }

        // ---------- #217: superseded verification links ----------

        [Test]
        public async Task Resend_ReplacesUnusedLinks()
        {
            var user = await AddUserAsync("new@example.com", verified: false);
            _context.EmailVerifications.AddRange(
                new EmailVerification { UserId = user.UserId, Token = "old", ExpiresAt = DateTime.UtcNow.AddHours(1) },
                new EmailVerification { UserId = user.UserId, Token = "used", ExpiresAt = DateTime.UtcNow.AddHours(1), IsUsed = true });
            await _context.SaveChangesAsync();

            await _auth.ResendVerification("new@example.com");

            var tokens = await _context.EmailVerifications.Select(v => v.Token).ToListAsync();
            Assert.That(tokens, Has.Count.EqualTo(2));
            Assert.That(tokens, Does.Contain("used").And.Not.Contain("old"));
        }

        [Test]
        public async Task ForgetAndResend_SendOneEmailPerCooldown_WithTheSameAnswer()
        {
            await AddUserAsync("ann@example.com", verified: true);
            await AddUserAsync("new@example.com", verified: false);

            var answers = new List<string>();
            for (var i = 0; i < 3; i++)
            {
                answers.Add(JsonSerializer.Serialize(((OkObjectResult)await _auth.ForgetPassword(
                    new ForgetPasswordRequestUser { Email = "ann@example.com" })).Value));
                Assert.That(await _auth.ResendVerification("new@example.com"), Is.TypeOf<OkResult>());
            }

            Assert.That(answers.Distinct().Count(), Is.EqualTo(1));
            _producer.Verify(p => p.SendMessageAsync(It.Is<EmailMessage>(m => m.TemplateType == "ForgotPassword")), Times.Once);
            _producer.Verify(p => p.SendMessageAsync(It.Is<EmailMessage>(m => m.TemplateType == "Welcome")), Times.Once);
        }

        [Test]
        public async Task Reminder_OncePerPersonPerDay()
        {
            await TestHelper.SeedTestDataAsync(_context); // user2 owes user1 30, user3 owes user1 20
            var ids = await _context.Users.OrderBy(u => u.Email).Select(u => u.UserId).ToListAsync();
            var dashboard = new DashboardController(_context, _producer.Object, NullLogger<DashboardController>.Instance);
            TestHelper.SetCaller(dashboard, ids[0]);
            async Task<int?> Remind(int debtor) => ((ObjectResult)await dashboard.SendReminder(
                new ReminderRequestForPayment { OwedUserId = debtor, OwedToUserId = ids[0], Amount = 1 })).StatusCode;

            _producer.Setup(p => p.SendMessageAsync(It.IsAny<EmailMessage>())).ThrowsAsync(new Exception("broker down"));
            Assert.That(await Remind(ids[1]), Is.EqualTo(500));
            _producer.Reset();

            Assert.That(await Remind(ids[1]), Is.EqualTo(200), "a failed send does not count");
            Assert.That(await Remind(ids[1]), Is.EqualTo(400));
            Assert.That(await Remind(ids[2]), Is.EqualTo(200), "another person is unaffected");

            (await _context.IdempotencyKeys.SingleAsync(k => k.Key.EndsWith($"reminder:{ids[1]}"))).CreatedAt = DateTime.UtcNow.AddHours(-25);
            await _context.SaveChangesAsync();
            Assert.That(await Remind(ids[1]), Is.EqualTo(200));
            _producer.Verify(p => p.SendMessageAsync(It.IsAny<EmailMessage>()), Times.Exactly(3));
        }

        private async Task<(Func<Task<int?>> Remind, int Creditor, int Debtor)> ReminderAsync(SplitzyContext db, IPushNotifier? push = null)
        {
            await TestHelper.SeedTestDataAsync(db); // user2 owes user1 30
            var ids = await db.Users.OrderBy(u => u.Email).Select(u => u.UserId).ToListAsync();
            var dashboard = new DashboardController(db, _producer.Object, NullLogger<DashboardController>.Instance, push);
            TestHelper.SetCaller(dashboard, ids[0]);
            return (async () => ((ObjectResult)await dashboard.SendReminder(
                new ReminderRequestForPayment { OwedUserId = ids[1], OwedToUserId = ids[0], Amount = 1 })).StatusCode, ids[0], ids[1]);
        }

        [Test]
        public async Task Reminder_IsNotBlockedByAClientsIdempotencyKey()
        {
            var (remind, creditor, debtor) = await ReminderAsync(_context);
            _context.IdempotencyKeys.Add(new IdempotencyKey
            {
                UserId = creditor, Key = $"reminder:{debtor}", RequestHash = "x", StatusCode = 200, CreatedAt = DateTime.UtcNow
            });
            await _context.SaveChangesAsync();

            Assert.That(await remind(), Is.EqualTo(200));
            var ours = await _context.IdempotencyKeys.SingleAsync(k => k.RequestHash == "");
            Assert.That(ours.Key, Is.Not.EqualTo(ours.Key.Trim()), "the header is trimmed, so no client can send this key");
        }

        [Test]
        public async Task Reminder_CountsWhenOnlyThePushFails()
        {
            var push = new Mock<IPushNotifier>();
            push.Setup(p => p.NotifyAsync(It.IsAny<PushEvent>())).ThrowsAsync(new Exception("push down"));
            var (remind, _, _) = await ReminderAsync(_context, push.Object);

            Assert.That(await remind(), Is.EqualTo(200));
            Assert.That(await remind(), Is.EqualTo(400));
            _producer.Verify(p => p.SendMessageAsync(It.IsAny<EmailMessage>()), Times.Once);
        }

        private sealed class FailingDeletes : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
        {
            public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
                Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData data,
                Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result, CancellationToken cancellationToken = default) =>
                data.Context!.ChangeTracker.Entries().Any(e => e.State == EntityState.Deleted)
                    ? throw new DbUpdateException("database down")
                    : new(result);
        }

        [Test]
        public async Task Reminder_StillAnswers500_WhenTheCooldownCannotBeUndone()
        {
            using var db = new SplitzyContext(new DbContextOptionsBuilder<SplitzyContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
                .AddInterceptors(new FailingDeletes()).Options);
            var (remind, _, _) = await ReminderAsync(db);
            _producer.Setup(p => p.SendMessageAsync(It.IsAny<EmailMessage>())).ThrowsAsync(new Exception("broker down"));

            Assert.That(await remind(), Is.EqualTo(500));
        }

        /// <summary>Holds each lookup until another one runs as well (or 300 ms pass), so racing requests really overlap.</summary>
        private sealed class OverlappingCache : IMemoryCache
        {
            private readonly MemoryCache _inner = new(new MemoryCacheOptions());
            private readonly Barrier _both = new(2);

            public bool TryGetValue(object key, out object? value)
            {
                var found = _inner.TryGetValue(key, out value);
                _both.SignalAndWait(300);
                return found;
            }

            public ICacheEntry CreateEntry(object key) => _inner.CreateEntry(key);
            public void Remove(object key) => _inner.Remove(key);
            public void Dispose() { _inner.Dispose(); _both.Dispose(); }
        }

        [Test]
        public async Task ForgetPassword_ConcurrentRequests_SendOneEmail()
        {
            var name = Guid.NewGuid().ToString();
            SplitzyContext Db() => new(new DbContextOptionsBuilder<SplitzyContext>().UseInMemoryDatabase(name).Options);
            using (var db = Db())
            {
                db.Users.Add(TestHelper.CreateTestUser("ann@example.com", "Ann"));
                await db.SaveChangesAsync();
            }
            using var cache = new OverlappingCache();

            await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
            {
                using var db = Db();
                var auth = new AuthController(db, _jwt, NullLogger<AuthController>.Instance, _producer.Object, _config.Object, cache);
                await auth.ForgetPassword(new ForgetPasswordRequestUser { Email = "ann@example.com" });
            })));

            _producer.Verify(p => p.SendMessageAsync(It.IsAny<EmailMessage>()), Times.Once);
        }

        // ---------- #218: group summary amounts ----------

        private async Task<(int GroupId, int UserId)> SeedGroupAsync()
        {
            await TestHelper.SeedTestDataAsync(_context);
            var groupId = (await _context.Groups.SingleAsync()).GroupId;
            var ids = await _context.Users.Select(u => u.UserId).ToListAsync();
            for (var i = 1; i <= 3; i++)
            {
                _context.Expenses.Add(TestHelper.CreateTestExpense(groupId, ids[0], i, $"E{i}"));
                _context.Settlements.Add(TestHelper.CreateTestSettlement(groupId, ids[1], ids[0], 10 + i));
            }
            await _context.SaveChangesAsync();
            return (groupId, ids[0]);
        }

        [Test]
        public async Task GroupSummary_ReturnsSettlementAmounts()
        {
            var (groupId, userId) = await SeedGroupAsync();
            _context.ChangeTracker.Clear();
            var groups = new GroupController(_context, NullLogger<GroupController>.Instance, _producer.Object);
            TestHelper.SetCaller(groups, userId);

            var summary = (GroupDTO.GroupSummaryDTO)((OkObjectResult)(await groups.GetGroupSummary(groupId)).Result!).Value!;

            Assert.That(summary.Settlements.Select(s => s.Amount), Is.EquivalentTo(new[] { 11m, 12m, 13m }));
            Assert.That(summary.Expenses.Select(e => (e.PaidBy, e.PayerCount)), Has.All.EqualTo(("User One", 1)));
            Assert.That(_context.ChangeTracker.Entries(), Is.Empty);
        }

        // ---------- #220: email consumer ----------

        private async Task<string> QueueAfterFailure(string body, ILogger<EmailConsumer>? log = null, IServiceScopeFactory? scopes = null)
        {
            var consumer = new EmailConsumer(log ?? NullLogger<EmailConsumer>.Instance, scopes ?? new Mock<IServiceScopeFactory>().Object, _config.Object);
            var channel = new Mock<IChannel>();
            typeof(EmailConsumer).GetField("_channel", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(consumer, channel.Object);
            var delivery = new BasicDeliverEventArgs("tag", 1, false, "", "main", new BasicProperties(), Encoding.UTF8.GetBytes(body));
            await (Task)typeof(EmailConsumer).GetMethod("OnMessageReceived", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(consumer, [this, delivery])!;
            return (string)channel.Invocations.Single(i => i.Method.Name == nameof(IChannel.BasicPublishAsync)).Arguments[1];
        }

        [TestCase("not json", "dead")]
        [TestCase("null", "dead")]
        [TestCase("""{"TemplateType":"WelcomeGoogle","Payload":{"UserName":"A"}}""", "dead")]
        [TestCase("""{"ToEmail":" ","TemplateType":"WelcomeGoogle","Payload":{"UserName":"A"}}""", "dead")]
        [TestCase("""{"ToEmail":"a b@ex.in","TemplateType":"WelcomeGoogle","Payload":{"UserName":"A"}}""", "dead")]
        [TestCase("""{"ToEmail":"a@ex.in","TemplateType":"Nope","Payload":{}}""", "dead")]
        [TestCase("""{"ToEmail":"a@ex.in","TemplateType":"WelcomeGoogle","Payload":{}}""", "dead")]
        [TestCase("""{"ToEmail":"a@ex.in","TemplateType":"WelcomeGoogle"}""", "dead")]
        [TestCase("""{"ToEmail":"a@ex.in","TemplateType":"Reminder","Payload":{"UserName":"A","OwedTo":"B","Amount":"x"}}""", "dead")]
        [TestCase("""{"ToEmail":"a@ex.in","TemplateType":"WelcomeGoogle","Payload":{"UserName":"A"}}""", "retry.3000ms")] // sending failed: worth a retry
        public async Task FailedEmail_IsRetriedOnlyWhenARetryCanHelp(string body, string queue) =>
            Assert.That(await QueueAfterFailure(body), Is.EqualTo(queue));

        [TestCase(typeof(FormatException), false)] // any unexpected type may quote the address
        [TestCase(typeof(MailKit.Net.Smtp.SmtpProtocolException), false)]
        [TestCase(typeof(MailKit.Security.SslHandshakeException), true)] // needed to diagnose, never has a recipient
        public async Task FailedEmail_LogsTheExceptionTextOnlyWhenItIsSafe(Type error, bool logged)
        {
            var email = new Mock<IEmailService>();
            email.Setup(e => e.SendAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .ThrowsAsync((Exception)Activator.CreateInstance(error, "refused: a@ex.in")!);
            var log = new Recorder<EmailConsumer>();
            await QueueAfterFailure("""{"ToEmail":"a@ex.in","TemplateType":"WelcomeGoogle","Payload":{"UserName":"A"}}""", log,
                new ServiceCollection().AddSingleton(email.Object).BuildServiceProvider().GetRequiredService<IServiceScopeFactory>());

            var entry = log.Entries.Single(e => e.Level == LogLevel.Error);
            Assert.That(entry.Text, Does.Contain(error.Name).And.Not.Contain("a@ex.in"));
            Assert.That(entry.Exception, logged ? Is.TypeOf(error) : Is.Null);
        }

        [Test]
        public async Task FailedEmail_LogsOnlyTheTypeOfTheInnerError()
        {
            var email = new Mock<IEmailService>();
            email.Setup(e => e.SendAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .ThrowsAsync(new FormatException("a@ex.in", new TimeoutException("a@ex.in")));
            var log = new Recorder<EmailConsumer>();
            await QueueAfterFailure("""{"ToEmail":"a@ex.in","TemplateType":"WelcomeGoogle","Payload":{"UserName":"A"}}""", log,
                new ServiceCollection().AddSingleton(email.Object).BuildServiceProvider().GetRequiredService<IServiceScopeFactory>());

            Assert.That(log.Entries.Single(e => e.Level == LogLevel.Error).Text,
                Does.Contain("FormatException (inner: TimeoutException)").And.Not.Contain("a@ex.in"));
        }

        [TestCase(typeof(EmailConsumer))]
        [TestCase(typeof(PushConsumer))]
        public void Stop_WithAnAlreadyClosedConnection_DoesNotThrow(Type type)
        {
            var log = Activator.CreateInstance(typeof(NullLogger<>).MakeGenericType(type));
            var consumer = (Microsoft.Extensions.Hosting.BackgroundService)Activator.CreateInstance(
                type, log, new Mock<IServiceScopeFactory>().Object, _config.Object)!;
            var closed = new RabbitMQ.Client.Exceptions.AlreadyClosedException(new ShutdownEventArgs(ShutdownInitiator.Peer, 320, "bye"));
            var channel = new Mock<IChannel>();
            channel.Setup(c => c.CloseAsync(It.IsAny<ushort>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<CancellationToken>())).ThrowsAsync(closed);
            var connection = new Mock<IConnection>();
            connection.Setup(c => c.CloseAsync(It.IsAny<ushort>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<bool>(), It.IsAny<CancellationToken>())).ThrowsAsync(closed);
            type.GetField("_channel", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(consumer, channel.Object);
            type.GetField("_connection", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(consumer, connection.Object);

            Assert.That(() => consumer.StopAsync(CancellationToken.None), Throws.Nothing);
            Assert.That(connection.Invocations, Has.Count.EqualTo(1), "the connection is closed even when the channel already was");
        }

        // ---------- #209, #219: startup ----------

        private static readonly string KeyA = new('a', 32), KeyB = new('b', 32);

        private static IEnumerable<TestCaseData> BadKeys() =>
        [
            new(null, KeyB), new("  ", KeyB), new(new string('a', 31), KeyB), new("jwt-secret", KeyB),
            new(KeyA, null), new(KeyA, new string('b', 31)), new(KeyA, "otp-secret"), new(KeyA, KeyA)
        ];

        private static IServiceCollection Configure(string environment, string? jwtKey, string? otpKey, string? inviteKey = null)
        {
            var services = new ServiceCollection();
            services.AddLogging();
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["App:FrontendBaseUrl"] = "https://example.com",
                ["Jwt:Key"] = jwtKey, ["Jwt:Issuer"] = "iss", ["Jwt:Audience"] = "aud", ["OtpJwt:Key"] = otpKey,
                ["InviteLinks:Key"] = inviteKey
            }).Build();
            new Startup(config, Mock.Of<IWebHostEnvironment>(e => e.EnvironmentName == environment)).ConfigureServices(services);
            return services;
        }

        [TestCaseSource(nameof(BadKeys))]
        public void Startup_RejectsUnusableSigningKeys_OutsideDevelopment(string? jwtKey, string? otpKey)
        {
            var error = Assert.Throws<InvalidOperationException>(() => Configure("Production", jwtKey, otpKey));
            Assert.That(error!.Message, Does.Contain("Jwt:Key"));
            foreach (var key in new[] { jwtKey, otpKey }.Where(k => !string.IsNullOrWhiteSpace(k)))
                Assert.That(error.Message, Does.Not.Contain(key!), "the key itself is never shown");
            Assert.That(() => Configure("Development", jwtKey, otpKey), Throws.Nothing);
        }

        [Test] // #237 review: optional, but not weak or shared
        public void Startup_ChecksTheKeyOfInviteLinks_OnlyWhenItIsSet()
        {
            foreach (var key in new[] { new string('c', 31), "   ", KeyA, KeyB })
            {
                var error = Assert.Throws<InvalidOperationException>(() => Configure("Production", KeyA, KeyB, key));
                Assert.That(error!.Message, Does.StartWith("InviteLinks:Key").And.Not.Contain(key));
                Assert.That(() => Configure("Development", KeyA, KeyB, key), Throws.Nothing);
            }
            foreach (var key in new[] { null, "", new string('c', 32) })
                Assert.That(() => Configure("Production", KeyA, KeyB, key), Throws.Nothing);
        }

        [Test] // Any other origin could make calls with the cookies of a visitor
        public void Settings_AllowOnlyTheSiteAsAnOrigin()
        {
            var app = new ConfigurationBuilder()
                .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json")).Build()
                .GetSection("App").Get<AppSettings>()!;
            Assert.That(app.AllowedOrigins, Is.EqualTo(new[] { app.FrontendBaseUrl }));
        }

        [Test]
        public void Startup_ConfiguresTokenValidationFromJwtSettings()
        {
            using var provider = Configure("Production", KeyA, KeyB).BuildServiceProvider();
            var parameters = provider.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
                .Get(JwtBearerDefaults.AuthenticationScheme).TokenValidationParameters;

            Assert.That((parameters.ValidIssuer, parameters.ValidAudience, parameters.ClockSkew), Is.EqualTo(("iss", "aud", TimeSpan.Zero)));
            Assert.That(((Microsoft.IdentityModel.Tokens.SymmetricSecurityKey)parameters.IssuerSigningKey).Key, Is.EqualTo(Encoding.UTF8.GetBytes(KeyA)));
            Assert.That(parameters.ValidateIssuer && parameters.ValidateAudience && parameters.ValidateLifetime && parameters.ValidateIssuerSigningKey, Is.True);
        }

        // ---------- #216: correlation id ----------

        [TestCase("abc-DEF_1.2", true)]
        [TestCase("", false)]
        [TestCase(null, false)]
        [TestCase("a b", false)]
        [TestCase("abc\n", false)]
        [TestCase("é", false)]
        public void CorrelationId_KeepsOnlySafeValues(string? header, bool kept)
        {
            var id = Startup.ResolveCorrelationId(header);
            Assert.That(id == header, Is.EqualTo(kept));
            Assert.That(kept || Guid.TryParse(id, out _), Is.True);
        }

        [TestCase(64, true)]
        [TestCase(65, false)]
        public void CorrelationId_IsAtMost64Characters(int length, bool kept) =>
            Assert.That(Startup.ResolveCorrelationId(new string('a', length)).Length == length, Is.EqualTo(kept));

        // ---------- #217: cooldown ends ----------

#pragma warning disable CS0618 // the cache only takes this clock type
        private sealed class Clock : Microsoft.Extensions.Internal.ISystemClock
        {
            public DateTimeOffset UtcNow { get; set; } = DateTimeOffset.UtcNow;
        }

        [Test]
        public async Task ForgetAndResend_SendAgainAfterTheCooldown()
        {
            await AddUserAsync("ann@example.com", verified: true);
            await AddUserAsync("new@example.com", verified: false);
            var clock = new Clock();
            var auth = new AuthController(_context, _jwt, _log, _producer.Object, _config.Object,
                new MemoryCache(new MemoryCacheOptions { Clock = clock }));

            foreach (var (wait, sent) in new[] { (0, 1), (119, 1), (2, 2) })
            {
                clock.UtcNow = clock.UtcNow.AddSeconds(wait);
                await auth.ForgetPassword(new ForgetPasswordRequestUser { Email = "ann@example.com" });
                await auth.ResendVerification("new@example.com");
                _producer.Verify(p => p.SendMessageAsync(It.Is<EmailMessage>(m => m.TemplateType == "ForgotPassword")), Times.Exactly(sent));
                _producer.Verify(p => p.SendMessageAsync(It.Is<EmailMessage>(m => m.TemplateType == "Welcome")), Times.Exactly(sent));
            }
        }
#pragma warning restore CS0618

        // ---------- #218: paging ----------

        [TestCase(null, null, "E3,E2,E1")]
        [TestCase(2, null, "E3,E2")]
        [TestCase(2, 2, "E1")]
        [TestCase(null, 1, "E2,E1")]
        [TestCase(0, -5, "E3")] // clamped, never an error
        public async Task GroupOverview_PagesOnlyWhenAsked(int? limit, int? offset, string expected)
        {
            var (groupId, userId) = await SeedGroupAsync();
            var groups = new GroupController(_context, NullLogger<GroupController>.Instance, _producer.Object);
            TestHelper.SetCaller(groups, userId);

            var body = JsonSerializer.SerializeToElement(((OkObjectResult)await groups.GetGroupOverview(groupId, limit, offset)).Value);

            Assert.That(string.Join(",", body.GetProperty("Expenses").EnumerateArray().Select(e => e.GetProperty("Name"))), Is.EqualTo(expected));
            Assert.That(body.GetProperty("Settlements").GetArrayLength(), Is.EqualTo(expected.Split(',').Length));
            Assert.That(body.GetProperty("Balances").GetProperty("TotalBalance").GetDecimal(), Is.EqualTo(50), "totals cover the whole group");
        }

        [TestCase(null, null, 3)]
        [TestCase(2, null, 2)]
        [TestCase(2, 2, 1)]
        public async Task AllUsers_PagesOnlyWhenAsked(int? limit, int? offset, int count)
        {
            var (_, userId) = await SeedGroupAsync();
            var users = new UserController(_context, NullLogger<UserController>.Instance);
            TestHelper.SetCaller(users, userId);
            var list = (List<LoginUserDTO>)((OkObjectResult)(await users.GetAll(limit, offset)).Result!).Value!;
            Assert.That(list, Has.Count.EqualTo(count));
        }

        [Test]
        public void Page_IsAtMost200() =>
            Assert.That(Enumerable.Range(0, 500).AsQueryable().Page(1000, null).Count(), Is.EqualTo(200));

        // ---------- #220: broker not up yet ----------

        [Test]
        public async Task FailedMessage_IsRemovedOnlyAfterTheBrokerHasTheCopy([Values] bool confirmed)
        {
            var calls = new List<string>();
            var channel = new Mock<IChannel>();
            channel.Setup(c => c.BasicPublishAsync("", "retry", true, It.IsAny<BasicProperties>(), It.IsAny<ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()))
                .Returns(async () =>
                {
                    await Task.Yield();
                    calls.Add("publish");
                    if (!confirmed)
                        throw new IOException("no such queue");
                });
            channel.Setup(c => c.BasicAckAsync(5, false, It.IsAny<CancellationToken>())).Callback(() => calls.Add("ack"));
            channel.Setup(c => c.BasicNackAsync(5, false, true, It.IsAny<CancellationToken>())).Callback(() => calls.Add("back to its queue"));
            var message = new BasicDeliverEventArgs("", 5, false, "", "main", new BasicProperties(), default);

            await EmailConsumer.MoveAsync(channel.Object, message, "retry", default, NullLogger.Instance, TimeSpan.FromMilliseconds(1));

            Assert.That(calls, Is.EqualTo(new[] { "publish", confirmed ? "ack" : "back to its queue" }));
        }

        [Test]
        public async Task Connect_RetriesUntilTheBrokerIsUp()
        {
            var channel = Mock.Of<IChannel>();
            var dropped = new Mock<IConnection>();
            var connection = new Mock<IConnection>();
            foreach (var c in new[] { dropped, connection })
                c.Setup(x => x.CreateChannelAsync(It.IsAny<CreateChannelOptions?>(), It.IsAny<CancellationToken>())).ReturnsAsync(channel);
            dropped.Setup(c => c.DisposeAsync()).Throws(new IOException("already gone"));
            var factory = new Mock<IConnectionFactory>();
            factory.SetupSequence(f => f.CreateConnectionAsync(It.IsAny<CancellationToken>()))
                .ThrowsAsync(new RabbitMQ.Client.Exceptions.BrokerUnreachableException(new Exception("down")))
                .ReturnsAsync(dropped.Object)
                .ReturnsAsync(connection.Object);
            var starts = 0;

            // The broker goes away again between connecting and declaring the queues
            var result = await EmailConsumer.ConnectWithRetryAsync(factory.Object, NullLogger.Instance,
                _ => ++starts == 1 ? throw new IOException("dropped") : Task.CompletedTask,
                CancellationToken.None, TimeSpan.FromMilliseconds(1));

            Assert.That(result, Is.SameAs(connection.Object));
            Assert.That(starts, Is.EqualTo(2));
            // A retry is acked only after the broker confirmed the copy
            connection.Verify(c => c.CreateChannelAsync(It.Is<CreateChannelOptions?>(o =>
                o != null && o.PublisherConfirmationsEnabled && o.PublisherConfirmationTrackingEnabled), It.IsAny<CancellationToken>()), Times.Once);
            dropped.Verify(c => c.DisposeAsync(), Times.Once);
            connection.Verify(c => c.DisposeAsync(), Times.Never);
        }

        [Test]
        public void Connect_StopsWaitingWhenTheHostStops()
        {
            var factory = new Mock<IConnectionFactory>();
            factory.Setup(f => f.CreateConnectionAsync(It.IsAny<CancellationToken>()))
                .ThrowsAsync(new RabbitMQ.Client.Exceptions.BrokerUnreachableException(new Exception("down")));
            using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

            Assert.That(() => EmailConsumer.ConnectWithRetryAsync(factory.Object, NullLogger.Instance, _ => Task.CompletedTask, stop.Token, TimeSpan.FromMinutes(1)),
                Throws.InstanceOf<OperationCanceledException>());
        }
    }
}
