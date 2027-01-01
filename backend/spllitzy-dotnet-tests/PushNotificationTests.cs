using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using splitzy_dotnet.Controllers;
using splitzy_dotnet.DTO;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Models;
using splitzy_dotnet.Services.BackgroundServices;
using splitzy_dotnet.Services.Interfaces;
using splitzy_dotnet.Services.Push;
using Microsoft.AspNetCore.Http;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;

namespace spllitzy_dotnet_tests
{
    internal sealed class RecordingPushNotifier : IPushNotifier
    {
        public List<PushEvent> Events { get; } = [];

        public Task NotifyAsync(PushEvent pushEvent)
        {
            Events.Add(pushEvent);
            return Task.CompletedTask;
        }
    }

    internal sealed class FakeFcmSender : IFcmSender
    {
        public Func<string, PushResult> Result { get; set; } = _ => PushResult.Sent;
        public List<(string Token, IReadOnlyDictionary<string, string> Data)> Sent { get; } = [];

        public Task<PushResult> SendAsync(string token, IReadOnlyDictionary<string, string> data, CancellationToken cancellationToken)
        {
            Sent.Add((token, data));
            return Task.FromResult(Result(token));
        }
    }

    [TestFixture]
    public class NotificationsControllerTests
    {
        private SplitzyContext _context = null!;
        private NotificationsController _controller = null!;

        [SetUp]
        public async Task Setup()
        {
            _context = TestHelper.CreateTestContext();
            await TestHelper.SeedTestDataAsync(_context);
            _controller = AsUser(1);
        }

        [TearDown]
        public void TearDown() => _context.Dispose();

        private NotificationsController AsUser(int userId)
        {
            var controller = new NotificationsController(_context);
            TestHelper.SetCaller(controller, userId);
            return controller;
        }

        private static RegisterPushDeviceRequest Token(string token) => new() { Token = token };

        [Test]
        public async Task RegisterDevice_CreatesRow_ThenUpdatesTokenOfSameInstallation()
        {
            var installation = Guid.NewGuid();

            Assert.That(await _controller.RegisterDevice(installation, Token("t1")), Is.InstanceOf<NoContentResult>());
            Assert.That(await _controller.RegisterDevice(installation, Token("t2")), Is.InstanceOf<NoContentResult>());

            var device = _context.PushDevices.Single();
            Assert.That((device.InstallationId, device.UserId, device.Token), Is.EqualTo((installation, 1, "t2")));
        }

        [Test]
        public async Task RegisterDevice_InstallationOfAnotherAccount_MovesToCaller()
        {
            // Account switch on the same phone: the previous user must stop getting this phone's notifications
            var installation = Guid.NewGuid();
            await AsUser(2).RegisterDevice(installation, Token("t1"));

            await _controller.RegisterDevice(installation, Token("t1"));

            Assert.That(_context.PushDevices.Single().UserId, Is.EqualTo(1));
        }

        [Test]
        public async Task RegisterDevice_SameTokenOnNewInstallation_ReplacesOldRow()
        {
            await _controller.RegisterDevice(Guid.NewGuid(), Token("same"));
            var reinstalled = Guid.NewGuid();

            await _controller.RegisterDevice(reinstalled, Token("same"));

            Assert.That(_context.PushDevices.Single().InstallationId, Is.EqualTo(reinstalled), "one token, one row: no double delivery");
        }

        [TestCase("")]
        [TestCase("   ")]
        public async Task RegisterDevice_RejectsEmptyToken(string token)
        {
            Assert.That(await _controller.RegisterDevice(Guid.NewGuid(), Token(token)), Is.InstanceOf<BadRequestObjectResult>());
            Assert.That(_context.PushDevices.Count(), Is.Zero);
        }

        [Test]
        public async Task RegisterDevice_RejectsTooLongTokenAndEmptyInstallation()
        {
            Assert.That(await _controller.RegisterDevice(Guid.NewGuid(), Token(new string('x', NotificationsController.MaxTokenLength + 1))),
                Is.InstanceOf<BadRequestObjectResult>());
            Assert.That(await _controller.RegisterDevice(Guid.Empty, Token("t")), Is.InstanceOf<BadRequestObjectResult>());
            Assert.That(_context.PushDevices.Count(), Is.Zero);
        }

        /// <summary>The caller with an access token issued at <paramref name="issuedAt"/> (no iat claim when null).</summary>
        private NotificationsController WithToken(int userId, DateTimeOffset? issuedAt)
        {
            var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, userId.ToString()) };
            if (issuedAt is { } at)
                claims.Add(new Claim(JwtRegisteredClaimNames.Iat, at.ToUnixTimeSeconds().ToString()));
            return new NotificationsController(_context)
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test")) }
                }
            };
        }

        private async Task RevokeSessionsAsync(int userId, DateTime at)
        {
            _context.Users.Single(u => u.UserId == userId).SessionsRevokedAt = at;
            await _context.SaveChangesAsync();
        }

        [Test]
        public async Task RegisterDevice_WithAnAccessTokenFromBeforeARevocation_IsRefused()
        {
            // Password reset or token reuse ended the session, but its access token is valid until it expires:
            // it must not register a phone that would keep receiving the user's notifications afterwards
            var revoked = new DateTime(2026, 12, 16, 10, 0, 0);
            await RevokeSessionsAsync(1, revoked);

            var result = await WithToken(1, new DateTimeOffset(revoked, TimeSpan.Zero).AddMinutes(-5)).RegisterDevice(Guid.NewGuid(), Token("t"));

            Assert.That(result, Is.InstanceOf<UnauthorizedObjectResult>());
            Assert.That(_context.PushDevices.Count(), Is.Zero);
        }

        [Test]
        public async Task RegisterDevice_AfterARevocation_NeedsATokenWithIssueTime()
        {
            await RevokeSessionsAsync(1, new DateTime(2026, 12, 16, 10, 0, 0));

            Assert.That(await WithToken(1, null).RegisterDevice(Guid.NewGuid(), Token("t")), Is.InstanceOf<UnauthorizedObjectResult>());
        }

        [Test]
        public async Task RegisterDevice_WithAnAccessTokenFromAfterTheRevocation_Works()
        {
            var revoked = new DateTime(2026, 12, 16, 10, 0, 0, 400);
            await RevokeSessionsAsync(1, revoked);

            // Signed in again in the same second: iat has whole seconds, so this counts as after
            var result = await WithToken(1, new DateTimeOffset(revoked, TimeSpan.Zero)).RegisterDevice(Guid.NewGuid(), Token("t"));

            Assert.That(result, Is.InstanceOf<NoContentResult>());
        }

        [TestCase(null, -5, false, TestName = "SessionCheck_NeverRevoked_AcceptsTheToken")]
        [TestCase(null, null, false, TestName = "SessionCheck_NeverRevoked_AcceptsATokenWithoutIssueTime")]
        [TestCase(0, -5, true, TestName = "SessionCheck_IssuedBeforeTheRevocation_Refuses")]
        [TestCase(0, null, true, TestName = "SessionCheck_Revoked_RefusesATokenWithoutIssueTime")]
        [TestCase(0, 0, false, TestName = "SessionCheck_SignedInAgainInTheSameSecond_AcceptsTheToken")]
        [TestCase(0, 5, false, TestName = "SessionCheck_SignedInAfterTheRevocation_AcceptsTheToken")]
        public async Task SessionCheck(int? revokedMinute, int? issuedMinute, bool revoked)
        {
            var at = new DateTime(2026, 12, 16, 10, 0, 0, 400);
            if (revokedMinute is { } minute)
                await RevokeSessionsAsync(1, at.AddMinutes(minute));
            var caller = WithToken(1, issuedMinute is { } i ? new DateTimeOffset(at, TimeSpan.Zero).AddMinutes(i) : null).User;
            using var cache = new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions());

            Assert.That(await splitzy_dotnet.Services.SessionRevocation.IsRevokedAsync(caller, _context, cache), Is.EqualTo(revoked));
        }

        [Test]
        public async Task UnregisterDevice_RemovesOnlyTheCallersInstallation()
        {
            var mine = Guid.NewGuid();
            var theirs = Guid.NewGuid();
            await _controller.RegisterDevice(mine, Token("mine"));
            await AsUser(2).RegisterDevice(theirs, Token("theirs"));

            Assert.That(await _controller.UnregisterDevice(mine), Is.InstanceOf<NoContentResult>());
            Assert.That(await _controller.UnregisterDevice(theirs), Is.InstanceOf<NoContentResult>(), "idempotent, reveals nothing");

            Assert.That(_context.PushDevices.Select(d => d.Token), Is.EqualTo(new[] { "theirs" }));
        }

        [Test]
        public async Task Settings_AreAllOnByDefault_AndUpdatesRoundTrip()
        {
            var defaults = (NotificationSettingsDto)((OkObjectResult)(await _controller.GetSettings()).Result!).Value!;
            Assert.That(new[] { defaults.Expenses, defaults.Settlements, defaults.Groups, defaults.Reminders }, Is.All.True);
            Assert.That(defaults.MutedGroupIds, Is.Empty);

            await _controller.UpdateSettings(new NotificationSettingsDto { Expenses = false, Settlements = true, Groups = false, Reminders = true });
            await _controller.UpdateSettings(new NotificationSettingsDto { Expenses = false, Settlements = false, Groups = false, Reminders = true });

            var saved = (NotificationSettingsDto)((OkObjectResult)(await _controller.GetSettings()).Result!).Value!;
            Assert.That((saved.Expenses, saved.Settlements, saved.Groups, saved.Reminders), Is.EqualTo((false, false, false, true)));
            Assert.That(_context.NotificationSettings.Count(), Is.EqualTo(1));
        }

        [Test]
        public async Task MuteGroup_ChangesOnlyTheCallersMembership()
        {
            var groupId = _context.Groups.Single().GroupId;

            Assert.That(await _controller.MuteGroup(groupId, new MuteGroupRequest { Muted = true }), Is.InstanceOf<NoContentResult>());

            var settings = (NotificationSettingsDto)((OkObjectResult)(await _controller.GetSettings()).Result!).Value!;
            Assert.That(settings.MutedGroupIds, Is.EqualTo(new[] { groupId }));
            Assert.That(_context.GroupMembers.Count(m => m.NotificationsMuted), Is.EqualTo(1));

            await _controller.MuteGroup(groupId, new MuteGroupRequest { Muted = false });
            Assert.That(_context.GroupMembers.Any(m => m.NotificationsMuted), Is.False);
        }

        [Test]
        public async Task MuteGroup_OfAGroupTheCallerIsNotIn_IsNotFound()
        {
            var outsider = TestHelper.CreateTestUser("outsider@example.com", "Outsider");
            _context.Users.Add(outsider);
            await _context.SaveChangesAsync();

            var result = await AsUser(outsider.UserId).MuteGroup(_context.Groups.Single().GroupId, new MuteGroupRequest { Muted = true });

            Assert.That(result, Is.InstanceOf<NotFoundObjectResult>());
        }
    }

    [TestFixture]
    public class PushNotifierTests
    {
        private static Mock<ISplitzyConfig> Config(bool enabled)
        {
            var config = new Mock<ISplitzyConfig>();
            config.Setup(c => c.Push).Returns(new PushSettings { Enabled = enabled });
            config.Setup(c => c.Messaging).Returns(new MessagingSettings { MainQueue = "splitzy-beta.main-queue" });
            return config;
        }

        private static PushEvent Event(int actor, params int[] recipients) =>
            new() { Type = PushEventType.ExpenseAdded, ActorUserId = actor, RecipientUserIds = [.. recipients], GroupId = 1 };

        [Test]
        public async Task Disabled_QueuesNothing()
        {
            var producer = new Mock<IMessageProducer>();

            await new PushNotifier(producer.Object, Config(false).Object, NullLogger<PushNotifier>.Instance).NotifyAsync(Event(1, 2));

            producer.VerifyNoOtherCalls();
        }

        [Test]
        public async Task Enabled_QueuesToThePushQueue_WithoutTheActorOrDuplicates()
        {
            var producer = new Mock<IMessageProducer>();
            PushEvent? queued = null;
            producer.Setup(p => p.SendMessageAsync(It.IsAny<PushEvent>(), "splitzy-beta.main-queue.push"))
                .Callback<PushEvent, string>((e, _) => queued = e)
                .Returns(Task.CompletedTask);

            await new PushNotifier(producer.Object, Config(true).Object, NullLogger<PushNotifier>.Instance).NotifyAsync(Event(1, 1, 2, 2, 3));

            Assert.That(queued!.RecipientUserIds, Is.EqualTo(new[] { 2, 3 }));
        }

        [Test]
        public async Task Enabled_OnlyTheActorInvolved_QueuesNothing()
        {
            var producer = new Mock<IMessageProducer>();

            await new PushNotifier(producer.Object, Config(true).Object, NullLogger<PushNotifier>.Instance).NotifyAsync(Event(1, 1));

            producer.VerifyNoOtherCalls();
        }

        [Test]
        public async Task BrokerFailure_IsLoggedNotThrown()
        {
            // Called after commit: the change was saved, so the request must not fail
            var producer = new Mock<IMessageProducer>();
            producer.Setup(p => p.SendMessageAsync(It.IsAny<PushEvent>(), It.IsAny<string>()))
                .ThrowsAsync(new InvalidOperationException("broker down"));

            await Assert.DoesNotThrowAsync(() =>
                new PushNotifier(producer.Object, Config(true).Object, NullLogger<PushNotifier>.Instance).NotifyAsync(Event(1, 2)));
        }
    }

    [TestFixture]
    public class PushDispatcherTests
    {
        private SplitzyContext _context = null!;
        private FakeFcmSender _sender = null!;
        private PushDispatcher _dispatcher = null!;
        private int _groupId;

        [SetUp]
        public async Task Setup()
        {
            _context = TestHelper.CreateTestContext();
            await TestHelper.SeedTestDataAsync(_context); // users 1..3, all members of one group
            _groupId = _context.Groups.Single().GroupId;
            _context.PushDevices.AddRange(
                new PushDevice { InstallationId = Guid.NewGuid(), UserId = 1, Token = "phone-1" },
                new PushDevice { InstallationId = Guid.NewGuid(), UserId = 2, Token = "phone-2" },
                new PushDevice { InstallationId = Guid.NewGuid(), UserId = 3, Token = "phone-3" },
                new PushDevice { InstallationId = Guid.NewGuid(), UserId = 3, Token = "tablet-3" });
            await _context.SaveChangesAsync();
            _sender = new FakeFcmSender();
            _dispatcher = new PushDispatcher(_context, _sender, NullLogger<PushDispatcher>.Instance);
        }

        [TearDown]
        public void TearDown() => _context.Dispose();

        private PushEvent Expense(params int[] recipients) => new()
        {
            Type = PushEventType.ExpenseAdded,
            ActorUserId = 1,
            RecipientUserIds = [.. recipients],
            GroupId = _groupId,
            ExpenseId = 7,
            ExpenseName = "Dinner",
            Amount = 1200
        };

        private IEnumerable<string> SentTokens => _sender.Sent.Select(s => s.Token).Order();

        [Test]
        public async Task SendsToEveryDeviceOfTheRecipients()
        {
            // The notifier already left out the actor (PushNotifierTests)
            var retry = await _dispatcher.DispatchAsync(Expense(2, 3), CancellationToken.None);

            Assert.That(retry, Is.Empty);
            Assert.That(SentTokens, Is.EqualTo(new[] { "phone-2", "phone-3", "tablet-3" }));
        }

        [Test]
        public async Task Message_CarriesTextAndIdsForTheApp()
        {
            var pushEvent = Expense(2);

            await _dispatcher.DispatchAsync(pushEvent, CancellationToken.None);

            var data = _sender.Sent.Single().Data;
            Assert.That(data["eventId"], Is.EqualTo(pushEvent.EventId));
            Assert.That(data["type"], Is.EqualTo("ExpenseAdded"));
            Assert.That(data["userId"], Is.EqualTo("2"));
            Assert.That(data["groupId"], Is.EqualTo(_groupId.ToString()));
            Assert.That(data["expenseId"], Is.EqualTo("7"));
            Assert.That(data["title"], Is.EqualTo("Test Group"));
            Assert.That(data["body"], Is.EqualTo("User One added Dinner · ₹1,200.00"));
        }

        [Test]
        public async Task SkipsUsersWhoTurnedThatKindOff()
        {
            _context.NotificationSettings.Add(new NotificationSettings { UserId = 2, Expenses = false });
            await _context.SaveChangesAsync();

            await _dispatcher.DispatchAsync(Expense(2, 3), CancellationToken.None);
            await _dispatcher.DispatchAsync(new PushEvent
            {
                Type = PushEventType.SettledUp, ActorUserId = 1, RecipientUserIds = [2], GroupId = _groupId,
                PaidByUserId = 2, PaidToUserId = 1, Amount = 30
            }, CancellationToken.None);

            Assert.That(SentTokens, Is.EqualTo(new[] { "phone-2", "phone-3", "tablet-3" }), "user 2 still gets settle-ups");
            Assert.That(_sender.Sent.Single(s => s.Token == "phone-2").Data["type"], Is.EqualTo("SettledUp"));
        }

        [Test]
        public async Task SkipsMutedGroupsAndFormerMembers()
        {
            _context.GroupMembers.Single(m => m.UserId == 2).NotificationsMuted = true;
            _context.GroupMembers.Remove(_context.GroupMembers.Single(m => m.UserId == 3));
            await _context.SaveChangesAsync();

            await _dispatcher.DispatchAsync(Expense(2, 3), CancellationToken.None);

            Assert.That(_sender.Sent, Is.Empty);
        }

        [Test]
        public async Task Reminder_HasNoGroup_SoGroupMutesDoNotApply()
        {
            _context.GroupMembers.Single(m => m.UserId == 2).NotificationsMuted = true;
            await _context.SaveChangesAsync();

            await _dispatcher.DispatchAsync(new PushEvent
            {
                Type = PushEventType.Reminder, ActorUserId = 1, RecipientUserIds = [2], Amount = 30
            }, CancellationToken.None);

            var data = _sender.Sent.Single().Data;
            Assert.That(data["title"], Is.EqualTo("Payment reminder"));
            Assert.That(data["body"], Is.EqualTo("User One reminded you that you owe them ₹30.00"));
            Assert.That(data.ContainsKey("groupId"), Is.False);
        }

        [Test]
        public async Task UnregisteredToken_DeletesItsDevice()
        {
            _sender.Result = token => token == "phone-2" ? PushResult.Unregistered : PushResult.Sent;

            await _dispatcher.DispatchAsync(Expense(2, 3), CancellationToken.None);

            Assert.That(_context.PushDevices.Select(d => d.Token).Order(), Is.EqualTo(new[] { "phone-1", "phone-3", "tablet-3" }));
        }

        [Test]
        public async Task UnregisteredToken_ReRegisteredMeanwhile_IsKept()
        {
            // The phone registered a new token while FCM rejected the old one: deleting the row would drop the
            // fresh token, and the user would stop getting notifications without knowing
            var db = Guid.NewGuid().ToString();
            SplitzyContext NewContext() => new(new DbContextOptionsBuilder<SplitzyContext>()
                .UseInMemoryDatabase(db).Options);
            using var context = NewContext();
            await TestHelper.SeedTestDataAsync(context);
            context.PushDevices.Add(new PushDevice { InstallationId = Guid.NewGuid(), UserId = 2, Token = "old-token" });
            await context.SaveChangesAsync();

            var sender = new FakeFcmSender
            {
                Result = _ =>
                {
                    using var app = NewContext();
                    app.PushDevices.Single().Token = "new-token";
                    app.SaveChanges();
                    return PushResult.Unregistered;
                }
            };
            await new PushDispatcher(context, sender, NullLogger<PushDispatcher>.Instance).DispatchAsync(new PushEvent
            {
                Type = PushEventType.ExpenseAdded, ActorUserId = 1, RecipientUserIds = [2],
                GroupId = context.Groups.Single().GroupId, ExpenseName = "Dinner", Amount = 10
            }, CancellationToken.None);

            using var check = NewContext();
            Assert.That(check.PushDevices.Select(d => d.Token), Is.EqualTo(new[] { "new-token" }));
        }

        [Test]
        public async Task TemporaryFailures_ReturnOnlyThoseDevices_AndARetrySendsOnlyThem()
        {
            _sender.Result = token => token == "tablet-3" ? PushResult.Retry : PushResult.Sent;
            var pushEvent = Expense(2, 3);

            var retry = await _dispatcher.DispatchAsync(pushEvent, CancellationToken.None);

            var tablet = _context.PushDevices.Single(d => d.Token == "tablet-3").Id;
            Assert.That(retry, Is.EqualTo(new[] { tablet }));

            _sender.Sent.Clear();
            _sender.Result = _ => PushResult.Sent;
            pushEvent.DeviceIds = retry;
            Assert.That(await _dispatcher.DispatchAsync(pushEvent, CancellationToken.None), Is.Empty);
            Assert.That(SentTokens, Is.EqualTo(new[] { "tablet-3" }), "the others already have it: no duplicate");
        }

        [Test]
        public async Task SenderException_RetriesOnlyThatDevice()
        {
            // The others were sent already: failing the whole event would deliver it to them twice
            var sender = new Mock<IFcmSender>();
            sender.Setup(s => s.SendAsync(It.IsAny<string>(), It.IsAny<IReadOnlyDictionary<string, string>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(PushResult.Sent);
            sender.Setup(s => s.SendAsync("phone-2", It.IsAny<IReadOnlyDictionary<string, string>>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new IOException("service account key unreadable"));
            var dispatcher = new PushDispatcher(_context, sender.Object, NullLogger<PushDispatcher>.Instance);

            var retry = await dispatcher.DispatchAsync(Expense(2, 3), CancellationToken.None);

            Assert.That(retry, Is.EqualTo(new[] { _context.PushDevices.Single(d => d.Token == "phone-2").Id }));
            sender.Verify(s => s.SendAsync("tablet-3", It.IsAny<IReadOnlyDictionary<string, string>>(), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Test]
        public void SettleUpText_NamesTheRecipientYou()
        {
            var names = new Dictionary<int, string> { [1] = "Asha", [2] = "Ravi", [3] = "Meera" };
            var settle = new PushEvent { Type = PushEventType.SettledUp, ActorUserId = 3, PaidByUserId = 2, PaidToUserId = 1, Amount = 500 };

            Assert.That(PushDispatcher.Text(settle, 1, names, "Goa").Body, Is.EqualTo("Ravi paid you ₹500.00"));
            Assert.That(PushDispatcher.Text(settle, 2, names, "Goa").Body, Is.EqualTo("You paid Asha ₹500.00"));
            Assert.That(PushDispatcher.Text(settle, 1, names, null), Is.EqualTo(("Splitzy", "Ravi paid you ₹500.00")), "for all groups together (#305)");
        }

        [Test]
        public void LongText_IsShortened()
        {
            var pushEvent = new PushEvent { Type = PushEventType.ExpenseAdded, ActorUserId = 1, ExpenseName = new string('x', 500), Amount = 1 };

            var body = PushDispatcher.Text(pushEvent, 2, new Dictionary<int, string> { [1] = "Asha" }, "Goa").Body;

            Assert.That(body.Length, Is.EqualTo(240));
            Assert.That(body, Does.EndWith("…"));
        }
    }

    [TestFixture]
    public class FcmSenderTests
    {
        private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
        {
            public HttpRequestMessage? Request { get; private set; }
            public string? Body { get; private set; }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Request = request;
                Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
                return respond(request);
            }
        }

        private static (FcmSender Sender, StubHandler Handler) Create(Func<HttpRequestMessage, HttpResponseMessage> respond)
        {
            var config = new Mock<ISplitzyConfig>();
            config.Setup(c => c.Push).Returns(new PushSettings { Enabled = true, ProjectId = "splitzy-app" });
            var tokens = new Mock<IFcmAccessTokenSource>();
            tokens.Setup(t => t.GetAccessTokenAsync(It.IsAny<CancellationToken>())).ReturnsAsync("access-token");
            var handler = new StubHandler(respond);
            return (new FcmSender(new HttpClient(handler), config.Object, tokens.Object, NullLogger<FcmSender>.Instance), handler);
        }

        private static HttpResponseMessage Error(HttpStatusCode status, string? errorCode = null) => new(status)
        {
            Content = new StringContent(errorCode is null
                ? "{\"error\":{\"code\":" + (int)status + "}}"
                : "{\"error\":{\"code\":" + (int)status + ",\"details\":[{\"@type\":\"type.googleapis.com/google.firebase.fcm.v1.FcmError\",\"errorCode\":\"" + errorCode + "\"}]}}",
                Encoding.UTF8, "application/json")
        };

        [Test]
        public async Task SendsAHighPriorityDataMessage_ToTheProjectsV1Endpoint()
        {
            var (sender, handler) = Create(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });

            var result = await sender.SendAsync("device-token", new Dictionary<string, string> { ["title"] = "Goa" }, CancellationToken.None);

            Assert.That(result, Is.EqualTo(PushResult.Sent));
            Assert.That(handler.Request!.Method, Is.EqualTo(HttpMethod.Post));
            Assert.That(handler.Request.RequestUri!.ToString(), Is.EqualTo("https://fcm.googleapis.com/v1/projects/splitzy-app/messages:send"));
            Assert.That(handler.Request.Headers.Authorization!.ToString(), Is.EqualTo("Bearer access-token"));

            var message = JsonDocument.Parse(handler.Body!).RootElement.GetProperty("message");
            Assert.That(message.GetProperty("token").GetString(), Is.EqualTo("device-token"));
            Assert.That(message.GetProperty("data").GetProperty("title").GetString(), Is.EqualTo("Goa"));
            Assert.That(message.GetProperty("android").GetProperty("priority").GetString(), Is.EqualTo("HIGH"));
            Assert.That(message.GetProperty("android").GetProperty("ttl").GetString(), Is.EqualTo(FcmSender.TimeToLive));
            Assert.That(message.TryGetProperty("notification", out _), Is.False, "data only: the app builds the notification");
        }

        [TestCase(HttpStatusCode.NotFound, "UNREGISTERED", PushResult.Unregistered)]
        [TestCase(HttpStatusCode.Forbidden, "SENDER_ID_MISMATCH", PushResult.Unregistered)]
        [TestCase(HttpStatusCode.TooManyRequests, "QUOTA_EXCEEDED", PushResult.Retry)]
        [TestCase(HttpStatusCode.ServiceUnavailable, "UNAVAILABLE", PushResult.Retry)]
        [TestCase(HttpStatusCode.InternalServerError, "INTERNAL", PushResult.Retry)]
        [TestCase(HttpStatusCode.Unauthorized, null, PushResult.Retry)]
        [TestCase(HttpStatusCode.BadRequest, "INVALID_ARGUMENT", PushResult.Failed)]
        public async Task ClassifiesFcmErrors(HttpStatusCode status, string? errorCode, PushResult expected)
        {
            var (sender, _) = Create(_ => Error(status, errorCode));

            Assert.That(await sender.SendAsync("t", new Dictionary<string, string>(), CancellationToken.None), Is.EqualTo(expected));
        }

        [Test]
        public async Task NetworkFailure_IsTemporary()
        {
            var (sender, _) = Create(_ => throw new HttpRequestException("connection refused"));

            Assert.That(await sender.SendAsync("t", new Dictionary<string, string>(), CancellationToken.None), Is.EqualTo(PushResult.Retry));
        }
    }

    [TestFixture]
    public class PushQueueTests
    {
        private static readonly MessagingSettings Queues = PushQueues.For(new MessagingSettings
        {
            MainQueue = "splitzy-beta.main-queue",
            RetryQueue = "splitzy-beta.retry-queue",
            DeadLetterQueue = "splitzy-beta.dead-letter-queue",
            RetryDelayTimeoutSeconds = 3000,
            MaxRetryCount = 3
        });

        [Test]
        public void PushQueues_AreTheEmailQueuesWithASuffix_KeepingTheirPrefix()
        {
            Assert.That(Queues.MainQueue, Is.EqualTo("splitzy-beta.main-queue.push"));
            Assert.That(Queues.DeadLetterQueue, Is.EqualTo("splitzy-beta.dead-letter-queue.push"));
            Assert.That(EmailConsumer.RetryQueueName(1, Queues), Is.EqualTo("splitzy-beta.retry-queue.push.3000ms"));
        }

        [Test]
        public void PartialFailure_RetriesOnlyTheFailedDevices()
        {
            var (queue, message) = PushConsumer.Retry(new PushEvent { RetryCount = 0 }, [5, 9], Queues);

            Assert.That(queue, Is.EqualTo("splitzy-beta.retry-queue.push.3000ms"));
            Assert.That(message!.DeviceIds, Is.EqualTo(new[] { 5, 9 }));
            Assert.That(message.RetryCount, Is.EqualTo(1));
        }

        [Test]
        public void WholeAttemptFailure_KeepsThePreviousSelection()
        {
            var (_, message) = PushConsumer.Retry(new PushEvent { RetryCount = 1, DeviceIds = [5] }, null, Queues);

            Assert.That(message!.DeviceIds, Is.EqualTo(new[] { 5 }));
            Assert.That(message.RetryCount, Is.EqualTo(2));
        }

        [Test]
        public void LastAttempt_GoesToTheDeadLetterQueue()
        {
            var (queue, message) = PushConsumer.Retry(new PushEvent { RetryCount = 3 }, [5], Queues);

            Assert.That(queue, Is.EqualTo(Queues.DeadLetterQueue));
            Assert.That(message!.RetryCount, Is.EqualTo(3));
        }

        [Test]
        public void UnreadableMessage_IsDeadLetteredAsReceived()
        {
            Assert.That(PushConsumer.Retry(null, null, Queues), Is.EqualTo((Queues.DeadLetterQueue, (PushEvent?)null)));
        }

        [Test]
        public void PushEvent_RoundTripsThroughJson_WithTheTypeAsText()
        {
            var json = JsonSerializer.Serialize(new PushEvent { Type = PushEventType.SettledUp, RecipientUserIds = [2] });

            Assert.That(json, Does.Contain("\"SettledUp\""));
            Assert.That(JsonSerializer.Deserialize<PushEvent>(json)!.Type, Is.EqualTo(PushEventType.SettledUp));
        }
    }

    /// <summary>The changes that queue push events, and who they are for.</summary>
    [TestFixture]
    public class PushEventProducerTests
    {
        private SplitzyContext _context = null!;
        private RecordingPushNotifier _push = null!;
        private int _groupId;

        [SetUp]
        public async Task Setup()
        {
            _context = TestHelper.CreateTestContext();
            await TestHelper.SeedTestDataAsync(_context); // user1 +50, user2 -30, user3 -20
            _groupId = _context.Groups.Single().GroupId;
            _push = new RecordingPushNotifier();
        }

        [TearDown]
        public void TearDown() => _context.Dispose();

        private T As<T>(T controller, int userId) where T : ControllerBase
        {
            TestHelper.SetCaller(controller, userId);
            return controller;
        }

        private static List<SplitDetailDto> Split(params int[] userIds) =>
            userIds.Select(id => new SplitDetailDto { UserId = id, Amount = 100m / userIds.Length }).ToList();

        [Test]
        public async Task AddExpense_NotifiesEveryoneOnIt()
        {
            var controller = As(new ExpenseController(_context, _push), 1);

            var result = await controller.AddExpense(new CreateExpenseDto
            {
                GroupId = _groupId, PaidByUserId = 1, Name = "Dinner", Amount = 100, SplitDetails = Split(1, 2)
            });

            Assert.That(result, Is.InstanceOf<OkObjectResult>());
            var pushEvent = _push.Events.Single();
            Assert.That(pushEvent.Type, Is.EqualTo(PushEventType.ExpenseAdded));
            Assert.That(pushEvent.ActorUserId, Is.EqualTo(1));
            Assert.That(pushEvent.RecipientUserIds.Distinct().Order(), Is.EqualTo(new[] { 1, 2 }), "user 3 is not on it");
            Assert.That((pushEvent.GroupId, pushEvent.ExpenseName, pushEvent.Amount), Is.EqualTo(((int?)_groupId, "Dinner", (decimal?)100m)));
            Assert.That(pushEvent.ExpenseId, Is.EqualTo(_context.Expenses.Single().ExpenseId));
        }

        [Test]
        public async Task RejectedExpense_NotifiesNobody()
        {
            var controller = As(new ExpenseController(_context, _push), 1);

            await controller.AddExpense(new CreateExpenseDto { GroupId = _groupId, PaidByUserId = 1, Name = "Bad", Amount = 100 });

            Assert.That(_push.Events, Is.Empty);
        }

        [Test]
        public async Task UpdateExpense_NotifiesPeopleBeforeAndAfterTheChange()
        {
            var controller = As(new ExpenseController(_context, _push), 1);
            await controller.AddExpense(new CreateExpenseDto
            {
                GroupId = _groupId, PaidByUserId = 1, Name = "Dinner", Amount = 100, SplitDetails = Split(1, 2)
            });
            _push.Events.Clear();

            var result = await controller.UpdateExpense(new UpdateExpenseDto
            {
                ExpenseId = _context.Expenses.Single().ExpenseId, GroupId = _groupId, PaidByUserId = 1,
                Name = "Dinner", Amount = 100, SplitDetails = Split(1, 3)
            });

            Assert.That(result, Is.InstanceOf<OkObjectResult>());
            var pushEvent = _push.Events.Single();
            Assert.That(pushEvent.Type, Is.EqualTo(PushEventType.ExpenseUpdated));
            Assert.That(pushEvent.RecipientUserIds.Distinct().Order(), Is.EqualTo(new[] { 1, 2, 3 }),
                "user 2 was taken off it and user 3 put on it: both should know");
        }

        [Test]
        public async Task UpdateExpense_WithoutPayerRows_NotifiesItsPayer()
        {
            // Expenses written before #187 (or with amount <= 0) can have no payer rows: PaidByUserId paid it all
            var expense = TestHelper.CreateTestExpense(_groupId, 3, 100);
            expense.Payers.Clear(); // the helper adds one, like every expense written since #187
            _context.Expenses.Add(expense);
            await _context.SaveChangesAsync();
            _context.ExpenseSplits.Add(TestHelper.CreateTestExpenseSplit(expense.ExpenseId, 1, 100));
            await _context.SaveChangesAsync();
            var controller = As(new ExpenseController(_context, _push), 1);

            await controller.UpdateExpense(new UpdateExpenseDto
            {
                ExpenseId = expense.ExpenseId, GroupId = _groupId, PaidByUserId = 1, Name = "Dinner", Amount = 100, SplitDetails = Split(1, 2)
            });

            Assert.That(_push.Events.Single().RecipientUserIds, Does.Contain(3), "user 3 paid it before the change");
        }

        [Test]
        public async Task SettleUp_NotifiesBothParties()
        {
            var controller = As(new SettleupController(_context, _push), 3); // any member may record it

            var result = await controller.SettleUp(new SettleUpDTO { GroupId = _groupId, PaidByUserId = 2, PaidToUserId = 1, Amount = 30 });

            Assert.That(result, Is.InstanceOf<OkObjectResult>());
            var pushEvent = _push.Events.Single();
            Assert.That((pushEvent.Type, pushEvent.ActorUserId, pushEvent.PaidByUserId, pushEvent.PaidToUserId, pushEvent.Amount),
                Is.EqualTo((PushEventType.SettledUp, 3, (int?)2, (int?)1, (decimal?)30m)));
            Assert.That(pushEvent.RecipientUserIds, Is.EquivalentTo(new[] { 2, 1 }));
        }

        [Test]
        public async Task AddUsersToGroup_NotifiesAddedUsersWithAnAccount()
        {
            var newcomer = TestHelper.CreateTestUser("newcomer@example.com", "Newcomer");
            _context.Users.Add(newcomer);
            await _context.SaveChangesAsync();
            var controller = As(new GroupController(_context, new Mock<ILogger<GroupController>>().Object,
                new Mock<IMessageProducer>().Object, _push), 1);

            await controller.AddUsersToGroup(_groupId, new AddUsersToGroupRequest
            {
                UserEmails = ["newcomer@example.com", "not-signed-up@example.com"]
            });

            var pushEvent = _push.Events.Single();
            Assert.That((pushEvent.Type, pushEvent.ActorUserId, pushEvent.GroupId), Is.EqualTo((PushEventType.AddedToGroup, 1, (int?)_groupId)));
            Assert.That(pushEvent.RecipientUserIds, Is.EqualTo(new[] { newcomer.UserId }), "placeholders get the invitation email only");
        }

        [Test]
        public async Task CreateGroup_NotifiesMembersWithAnAccount()
        {
            var controller = As(new GroupController(_context, new Mock<ILogger<GroupController>>().Object,
                new Mock<IMessageProducer>().Object, _push), 1);

            await controller.CreateGroup(new GroupDTO.CreateGroupRequest
            {
                GroupName = "Goa",
                UserEmails = ["user2@example.com", "not-signed-up@example.com"]
            });

            var pushEvent = _push.Events.Single();
            Assert.That(pushEvent.Type, Is.EqualTo(PushEventType.AddedToGroup));
            Assert.That(pushEvent.RecipientUserIds.Where(id => id != 1), Is.EqualTo(new[] { 2 }));
            Assert.That(pushEvent.GroupId, Is.EqualTo(_context.Groups.Single(g => g.Name == "Goa").GroupId));
        }

        [Test]
        public async Task Reminder_NotifiesThePersonWhoOwes()
        {
            var controller = As(new DashboardController(_context, new Mock<IMessageProducer>().Object,
                new Mock<ILogger<DashboardController>>().Object, _push), 1);

            var result = await controller.SendReminder(new ReminderRequestForPayment { OwedUserId = 2, OwedToUserId = 1, Amount = 1 });

            Assert.That(result, Is.InstanceOf<OkObjectResult>());
            var pushEvent = _push.Events.Single();
            Assert.That((pushEvent.Type, pushEvent.ActorUserId, pushEvent.GroupId, pushEvent.Amount),
                Is.EqualTo((PushEventType.Reminder, 1, (int?)null, (decimal?)30m)), "the server-computed debt, not the request's amount");
            Assert.That(pushEvent.RecipientUserIds, Is.EqualTo(new[] { 2 }));
        }
    }
}
