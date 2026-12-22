using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using splitzy_dotnet.Models;
using splitzy_dotnet.Services;
using splitzy_dotnet.Services.Interfaces;
using splitzy_dotnet.Templates;
using static splitzy_dotnet.Services.WatchdogAction;

namespace spllitzy_dotnet_tests
{
    /// <summary>OPS-4: outage emails. Decide is pure; the runner is tested with a fake probe, a fake mailer and a real state file.</summary>
    [TestFixture]
    public class WatchdogTests
    {
        private static readonly DateTime T0 = new(2026, 12, 18, 6, 0, 0, DateTimeKind.Utc);
        private static DateTime At(int minutes) => T0.AddMinutes(minutes);

        private static readonly List<string> Four = ["a@x.in", "b@x.in", "c@x.in", "d@x.in"];

        /// <summary>Runs Decide once a minute over the given probe results and returns the actions taken.</summary>
        private static (WatchdogState State, List<(int Minute, WatchdogAction Action)> Actions) Simulate(
            WatchdogState state, string probes, int startMinute = 0, bool deliver = true)
        {
            var actions = new List<(int, WatchdogAction)>();
            for (var i = 0; i < probes.Length; i++)
            {
                var minute = startMinute + i;
                (state, var action) = WatchdogPolicy.Decide(state, probes[i] == '+', At(minute));
                if (action != None)
                    actions.Add((minute, action));
                if (deliver)
                    state = Deliver(state, action);
            }
            return (state, actions);
        }

        /// <summary>What the runner does after a successful send to everyone pending.</summary>
        private static WatchdogState Deliver(WatchdogState state, WatchdogAction action)
        {
            var i = state.Incident;
            return action switch
            {
                SendDown => state with { Incident = i! with { DownSentTo = [.. i.DownSentTo, .. WatchdogPolicy.DownPending(i)] } },
                SendUp => WatchdogPolicy.Closed(state),
                _ => state
            };
        }

        private static WatchdogState WithRecipients() => new() { Recipients = [.. Four] };

        // ---------- Decide ----------

        [Test]
        public void Healthy_NothingHappens()
        {
            var (state, actions) = Simulate(WithRecipients(), "++++++++++");
            Assert.That(actions, Is.Empty);
            Assert.That(state.Incident, Is.Null);
        }

        [Test]
        public void FailingForUnderFiveMinutes_NoEmail()
        {
            var (state, actions) = Simulate(WithRecipients(), "+-----+"); // failing from minute 1 to 5 (4 min)
            Assert.That(actions, Is.Empty);
            Assert.That(state.FailingSince, Is.Null, "a passing probe resets the timer");
        }

        [Test]
        public void FailingForFiveMinutes_OneDownEmail_NoRepeatWhileStillDown()
        {
            var (state, actions) = Simulate(WithRecipients(), "+" + new string('-', 60)); // down from minute 1 for an hour

            Assert.That(actions, Is.EqualTo(new[] { (6, SendDown) }), "first failure at 1, email at 1 + 5 min, never again");
            Assert.That(state.Incident!.Since, Is.EqualTo(At(1)));
        }

        [Test]
        public void PassDuringFailing_RestartsTheFiveMinutes()
        {
            var (_, actions) = Simulate(WithRecipients(), "----+----+----");
            Assert.That(actions, Is.Empty);
        }

        [Test]
        public void Recovery_NeedsTwoPasses_ThenOneUpEmail()
        {
            var (state, actions) = Simulate(WithRecipients(), "------" + "+" + "-" + "+" + "++++");

            Assert.That(actions, Is.EqualTo(new[] { (5, SendDown), (9, SendUp) }),
                "a single pass (minute 6) is not a recovery; passes at 8 and 9 are");
            Assert.That(state.Incident, Is.Null);
        }

        [Test]
        public void UpEmail_CarriesTheRecoveryTime()
        {
            var (state, _) = Simulate(WithRecipients(), "------"); // down email delivered at minute 5
            (state, _) = WatchdogPolicy.Decide(state, true, At(6));
            (state, var action) = WatchdogPolicy.Decide(state, true, At(7));

            Assert.That(action, Is.EqualTo(SendUp));
            Assert.That(state.Incident!.RecoveredAt, Is.EqualTo(At(7)), "the second pass in a row");
        }

        [Test]
        public void BlipAfterRecovery_NothingHappens()
        {
            var (state, _) = Simulate(WithRecipients(), "------++");
            var (_, actions) = Simulate(state, "---+++", startMinute: 8);
            Assert.That(actions, Is.Empty);
        }

        [Test]
        public void RecoveryWithoutDownEmail_NoUpEmail()
        {
            // Nobody could be told it was down (empty recipient cache on the first ever run)
            var (state, actions) = Simulate(new WatchdogState(), "------++");
            Assert.That(actions, Is.Empty);
            Assert.That(state.Incident, Is.Null);
        }

        [Test]
        public void DailyCap_ThreeDownEmailsPerDay_FourthIncidentIsSilent_NextDayResets()
        {
            var state = WithRecipients();
            var downs = 0;
            for (var incident = 0; incident < 4; incident++)
            {
                (state, var actions) = Simulate(state, "------++", startMinute: incident * 10);
                downs += actions.Count(a => a.Action == SendDown);
                if (incident == 3)
                    Assert.That(actions, Is.Empty, "capped: no down email, so no up email either");
            }
            Assert.That(downs, Is.EqualTo(3));

            var (_, nextDay) = Simulate(state, "------++", startMinute: 24 * 60);
            Assert.That(nextDay.Select(a => a.Action), Is.EqualTo(new[] { SendDown, SendUp }));
        }

        [Test]
        public void PartiallySentDown_IsRetriedForTheRest_AndUpGoesOnlyToThoseWhoGotDown()
        {
            var (state, actions) = Simulate(WithRecipients(), "------", deliver: false);
            Assert.That(actions.Single().Action, Is.EqualTo(SendDown));
            state = state with { Incident = state.Incident! with { DownSentTo = ["a@x.in", "b@x.in"] } };

            (state, var retry) = WatchdogPolicy.Decide(state, false, At(6));
            Assert.That(retry, Is.EqualTo(SendDown));
            Assert.That(WatchdogPolicy.DownPending(state.Incident!), Is.EqualTo(new[] { "c@x.in", "d@x.in" }));

            (state, _) = WatchdogPolicy.Decide(state, true, At(7));
            (state, var up) = WatchdogPolicy.Decide(state, true, At(8));
            Assert.That(up, Is.EqualTo(SendUp));
            Assert.That(WatchdogPolicy.UpPending(state.Incident!), Is.EqualTo(new[] { "a@x.in", "b@x.in" }));
        }

        [Test]
        public void RecipientsAreFrozenWhenTheIncidentOpens()
        {
            var (state, _) = Simulate(WithRecipients(), "------", deliver: false);
            state = state with { Recipients = ["new@x.in"] }; // cache refreshed meanwhile
            Assert.That(WatchdogPolicy.DownPending(state.Incident!), Is.EqualTo(Four));
        }

        // ---------- runner ----------

        private sealed class FakeMailer : IEmailService
        {
            public readonly List<(string To, string Subject, string Html)> Sent = [];
            public readonly List<string> Attempts = [];
            public Action? OnSent;
            public int FailAfter = int.MaxValue; // connection drops once this many messages went out in this call
            public readonly HashSet<string> Rejects = []; // the server refuses these addresses (permanent)

            public Task SendAsync(string to, string subject, string html) => throw new NotSupportedException();

            public async Task SendToEachAsync(IReadOnlyCollection<string> recipients, string subject, string html,
                Func<string, Task> onSent, Func<string, Task> onRejected)
            {
                var sentInThisCall = 0;
                foreach (var to in recipients)
                {
                    if (sentInThisCall++ == FailAfter)
                        throw new IOException("SMTP connection dropped");
                    Attempts.Add(to);
                    if (Rejects.Contains(to))
                    {
                        await onRejected(to);
                        continue;
                    }
                    Sent.Add((to, subject, html));
                    await onSent(to);
                    OnSent?.Invoke();
                }
            }
        }

        /// <summary>Counts reads of the Users set: one query per healthy run, none when unhealthy.</summary>
        private sealed class CountingContext(DbContextOptions<SplitzyContext> options) : SplitzyContext(options)
        {
            public int UserQueries;
            public override DbSet<User> Users { get { UserQueries++; return base.Users; } set => base.Users = value; }
        }

        private string _dir = null!;
        private CountingContext _db = null!;
        private FakeMailer _mailer = null!;
        private bool _healthy;

        [SetUp]
        public async Task SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "watchdog-" + Guid.NewGuid());
            _db = new CountingContext(new DbContextOptionsBuilder<SplitzyContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
            _mailer = new FakeMailer();
            _healthy = true;

            foreach (var email in Four)
                _db.Users.Add(new User { Email = email, Name = "N", IsRegistered = true, IsEmailVerified = true });
            _db.Users.Add(new User { Email = "unverified@x.in", Name = "N", IsRegistered = true, IsEmailVerified = false });
            _db.Users.Add(new User { Email = "invited@x.in", Name = "N", IsRegistered = false, IsEmailVerified = false });
            await _db.SaveChangesAsync();
            _db.ChangeTracker.Clear();
            _db.UserQueries = 0;
        }

        [TearDown]
        public void TearDown()
        {
            _db.Dispose();
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, true);
        }

        private string StatePath => Path.Combine(_dir, "state", "watchdog.json");

        private WatchdogRunner Runner(string? onlyTo = null) => new(
            _ => Task.FromResult(_healthy), _db, _mailer, new WatchdogStateFile(StatePath, NullLogger.Instance),
            new WatchdogOptions { OnlyTo = onlyTo }, NullLogger.Instance);

        private async Task RunMinutesAsync(string probes, int startMinute, string? onlyTo = null)
        {
            for (var i = 0; i < probes.Length; i++)
            {
                _healthy = probes[i] == '+';
                await Runner(onlyTo).RunOnceAsync(At(startMinute + i));
            }
        }

        [Test]
        public async Task Runner_SendFailsMidway_RetryGivesEveryUserExactlyOneDownAndOneUpEmail()
        {
            await RunMinutesAsync("+", 0); // healthy: caches the recipients
            _mailer.FailAfter = 2;
            await RunMinutesAsync("------", 1); // down email due at minute 6: 2 sent, then SMTP fails
            Assert.That(_mailer.Sent, Has.Count.EqualTo(2));

            _mailer.FailAfter = int.MaxValue;
            await RunMinutesAsync("--", 7); // retry: only the 2 who didn't get it
            _mailer.FailAfter = 1;
            await RunMinutesAsync("++", 9); // recovery: up email, 1 sent then failure
            _mailer.FailAfter = int.MaxValue;
            await RunMinutesAsync("+++", 11);

            var down = _mailer.Sent.Where(s => s.Subject == ServiceDownTemplate.Subject).Select(s => s.To);
            var up = _mailer.Sent.Where(s => s.Subject == ServiceUpTemplate.Subject).Select(s => s.To);
            Assert.That(down, Is.EquivalentTo(Four), "each verified user exactly once");
            Assert.That(up, Is.EquivalentTo(Four), "each verified user exactly once");
            Assert.That(new WatchdogStateFile(StatePath, NullLogger.Instance).Load().Incident, Is.Null, "incident closed");
        }

        [Test]
        public async Task Runner_RejectedAddress_IsSkippedForGood_OthersGetExactlyOneDownAndUp()
        {
            await RunMinutesAsync("+", 0);
            _mailer.Rejects.Add("b@x.in"); // e.g. Gmail 550 on RCPT, or a malformed stored address
            await RunMinutesAsync("------", 1); // down email at minute 6
            await RunMinutesAsync("---", 7); // still down: nothing to retry

            Assert.That(_mailer.Attempts.Count(a => a == "b@x.in"), Is.EqualTo(1), "never retried");
            await RunMinutesAsync("++++", 10);

            var down = _mailer.Sent.Where(s => s.Subject == ServiceDownTemplate.Subject).Select(s => s.To);
            var up = _mailer.Sent.Where(s => s.Subject == ServiceUpTemplate.Subject).Select(s => s.To);
            Assert.That(down, Is.EquivalentTo(new[] { "a@x.in", "c@x.in", "d@x.in" }), "the ones after the rejected address too, once");
            Assert.That(up, Is.EquivalentTo(new[] { "a@x.in", "c@x.in", "d@x.in" }), "only those who got the down email");
            Assert.That(new WatchdogStateFile(StatePath, NullLogger.Instance).Load().Incident, Is.Null, "incident closed");
        }

        [Test]
        public async Task Runner_ConnectionFailure_AbortsTheRun_AndTheRestAreRetried()
        {
            await RunMinutesAsync("+", 0);
            _mailer.FailAfter = 1;
            _healthy = false;
            for (var m = 1; m <= 6; m++)
                await Runner().RunOnceAsync(At(m));
            Assert.That(await Runner().RunOnceAsync(At(7)), Is.False, "failed run is reported (non-zero exit)");
            Assert.That(_mailer.Attempts, Has.Count.EqualTo(2), "one message per run, then the connection drops");

            _mailer.FailAfter = int.MaxValue;
            await Runner().RunOnceAsync(At(8));
            Assert.That(_mailer.Sent.Select(s => s.To), Is.EquivalentTo(Four));
        }

        [Test]
        public async Task Runner_RecipientsAreRegisteredAndVerified_OneQueryWhenHealthy_NoneWhenDown()
        {
            await Runner().RunOnceAsync(At(0));
            Assert.That(_db.UserQueries, Is.EqualTo(1));
            Assert.That(new WatchdogStateFile(StatePath, NullLogger.Instance).Load().Recipients, Is.EquivalentTo(Four));

            _db.UserQueries = 0;
            await RunMinutesAsync("------", 1);
            Assert.That(_db.UserQueries, Is.Zero, "while down the cached list is used");
            Assert.That(_mailer.Sent.Select(s => s.To), Is.EquivalentTo(Four));
        }

        [Test]
        public async Task Runner_OnlyToEmpty_EmailsEveryone_OnlyToSet_EmailsOnlyThatAddress()
        {
            await RunMinutesAsync("+------", 0, onlyTo: "");
            Assert.That(_mailer.Sent.Select(s => s.To), Is.EquivalentTo(Four));

            _mailer.Sent.Clear();
            File.Delete(StatePath);
            await RunMinutesAsync("+------", 100, onlyTo: "owner@x.in");
            Assert.That(_mailer.Sent.Select(s => s.To), Is.EqualTo(new[] { "owner@x.in" }));
        }

        [Test]
        public async Task Runner_EmptyCacheAtFirstOutage_SendsNothing_AndDoesNotThrow()
        {
            await RunMinutesAsync("-------++", 0);
            Assert.That(_mailer.Sent, Is.Empty);
        }

        [Test]
        public async Task StateFile_MissingOrCorrupt_StartsClean_AndSaveLeavesNoTempFile()
        {
            var store = new WatchdogStateFile(StatePath, NullLogger.Instance);
            Assert.That(store.Load(), Is.EqualTo(new WatchdogState()).Using<WatchdogState>(SameState));

            Directory.CreateDirectory(Path.GetDirectoryName(StatePath)!);
            await File.WriteAllTextAsync(StatePath, "{ not json");
            Assert.That(store.Load().Incident, Is.Null);

            var state = new WatchdogState { Recipients = ["a@x.in"], FailingSince = At(1) };
            store.Save(state);
            Assert.That(store.Load(), Is.EqualTo(state).Using<WatchdogState>(SameState));
            Assert.That(Directory.GetFiles(Path.GetDirectoryName(StatePath)!), Is.EqualTo(new[] { StatePath }));
        }

        [Test]
        public void StateFile_JournalIsFoldedIn_ATornLineIsSkipped_AndSaveDeletesIt()
        {
            var store = new WatchdogStateFile(StatePath, NullLogger.Instance);
            store.Save(new WatchdogState { Incident = new WatchdogIncident { Recipients = Four, DownSentTo = ["a@x.in"] } });

            store.Append(new(WatchdogDeliveryKind.DownSent, "a@x.in")); // already in the state
            store.Append(new(WatchdogDeliveryKind.DownSent, "b@x.in"));
            store.Append(new(WatchdogDeliveryKind.Rejected, "c@x.in"));
            store.Append(new(WatchdogDeliveryKind.UpSent, "d@x.in"));
            File.AppendAllBytes(StatePath + ".journal", [0xFF, 0xFE, (byte)'\n']); // not UTF-8: skipped as well
            File.AppendAllText(StatePath + ".journal", "{\"Kind\":0,\"To\":\"d@x"); // killed while writing

            var state = store.Load();
            Assert.That(state.Incident!.DownSentTo, Is.EqualTo(new[] { "a@x.in", "b@x.in" }));
            Assert.That(state.Incident.Rejected, Is.EqualTo(new[] { "c@x.in" }));
            Assert.That(state.Incident.UpSentTo, Is.EqualTo(new[] { "d@x.in" }));

            store.Save(state);
            Assert.That(File.Exists(StatePath + ".journal"), Is.False);
            Assert.That(store.Load().Incident!.DownSentTo, Is.EqualTo(new[] { "a@x.in", "b@x.in" }));

            store.Append(new(WatchdogDeliveryKind.DownSent, "old@x.in"));
            File.WriteAllText(StatePath, "{}"); // crash between Save's rename and delete, incident closed
            Assert.That(store.Load().Incident, Is.Null);
        }

        [Test]
        public async Task Runner_WritesTheWholeStateOncePerRun_NotOncePerEmail()
        {
            await RunMinutesAsync("+-----", 0);
            _healthy = false;
            var savedState = "";
            _mailer.OnSent = () =>
            {
                var now = File.ReadAllText(StatePath);
                Assert.That(savedState, Is.EqualTo("").Or.EqualTo(now), "the state file doesn't change between emails");
                savedState = now;
            };
            await Runner().RunOnceAsync(At(6)); // down email to four people

            Assert.That(_mailer.Sent, Has.Count.EqualTo(4));
            Assert.That(File.ReadAllLines(StatePath + ".journal"), Has.Length.EqualTo(4));
        }

        [Test, Platform(Exclude = "Win", Reason = "Unix file modes")]
        [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
        public void StateFiles_AreReadableByTheOwnerOnly()
        {
            var store = new WatchdogStateFile(StatePath, NullLogger.Instance);
            Directory.CreateDirectory(Path.GetDirectoryName(StatePath)!);
            File.WriteAllText(StatePath, "{}"); // written by an older version, 0644
            File.WriteAllText(StatePath + ".tmp", "{}");
            store.Save(new WatchdogState());
            store.Append(new(WatchdogDeliveryKind.DownSent, "a@x.in"));

            foreach (var file in new[] { StatePath, StatePath + ".journal" })
                Assert.That(File.GetUnixFileMode(file), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite), file);
        }

        private static bool SameState(WatchdogState a, WatchdogState b) =>
            a.FailingSince == b.FailingSince && a.Recipients.SequenceEqual(b.Recipients) && (a.Incident == null) == (b.Incident == null);

        // ---------- probe ----------

        private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
                Task.FromResult(respond(request));
        }

        [Test]
        public async Task Probe_HealthyOnlyWhenEveryUrlAnswers2xx()
        {
            string[] urls = ["https://public/api/AppVersion/android", "http://api:8080/health"];
            using var ok = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)));
            using var dbDown = new HttpClient(new StubHandler(r => new HttpResponseMessage(
                r.RequestUri!.AbsolutePath == "/health" ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK)));
            using var unreachable = new HttpClient(new StubHandler(_ => throw new HttpRequestException("refused")));

            Assert.That(await WatchdogProgram.ProbeAsync(ok, urls, default), Is.True);
            Assert.That(await WatchdogProgram.ProbeAsync(dbDown, urls, default), Is.False);
            Assert.That(await WatchdogProgram.ProbeAsync(unreachable, urls, default), Is.False);
            await Assert.ThatAsync(() => WatchdogProgram.ProbeAsync(ok, [], default), Throws.InvalidOperationException);
        }

        [TestCase("ftp://public/x")]
        [TestCase("file:///etc/passwd")]
        [TestCase("/health")]
        [TestCase("api:8080/health")]
        public async Task Probe_RefusesUrlsThatAreNotHttp_BeforeProbingAnything(string url)
        {
            var requests = 0;
            using var http = new HttpClient(new StubHandler(_ => { requests++; return new HttpResponseMessage(HttpStatusCode.OK); }));

            await Assert.ThatAsync(() => WatchdogProgram.ProbeAsync(http, ["http://api:8080/health", url], default),
                Throws.InvalidOperationException.With.Message.Contains("http or https"));
            Assert.That(requests, Is.Zero);
        }

        // ---------- templates ----------

        [Test]
        public void Templates_AreHtmlEncoded_AndLabelTheTimeZone()
        {
            var site = EmailTemplateBase.SiteUrl;
            try
            {
                EmailTemplateBase.SiteUrl = "https://x.in/\"><script>alert(1)</script>";
                var down = new ServiceDownTemplate().Build(At(1));
                var up = new ServiceUpTemplate().Build(At(1), At(9));

                foreach (var html in new[] { down, up })
                {
                    Assert.That(html, Does.Not.Contain("<script>"));
                    Assert.That(html, Does.Contain("&lt;script&gt;"));
                }
                Assert.That(down, Does.Contain("18 Dec 2026, 11:31 IST"), "06:01 UTC = 11:31 IST");
                Assert.That(up, Does.Contain("18 Dec 2026, 11:39 IST"));
                Assert.That((ServiceDownTemplate.Subject, ServiceUpTemplate.Subject), Is.EqualTo(("Splitzy is down", "Splitzy is back up")));
            }
            finally
            {
                EmailTemplateBase.SiteUrl = site;
            }
        }

        // ---------- owner alerts: RabbitMQ and the dead-letter queues ----------

        private string OwnerState => Path.Combine(_dir, "owner-alerts.json");

        /// <summary>One run a minute: '+' fine, '-' broker unreachable, 'd' a dead letter waits, '?' the queues can't be counted.</summary>
        private async Task RunOwnerAsync(string checks, int startMinute = 0)
        {
            for (var i = 0; i < checks.Length; i++)
            {
                var result = checks[i] switch
                {
                    '-' => new BrokerCheck("SocketException", null),
                    'd' => new BrokerCheck(null, 2),
                    '?' => new BrokerCheck(null, null),
                    _ => new BrokerCheck(null, 0)
                };
                await new OwnerAlertRunner(_ => Task.FromResult(result), _mailer, "owner@x.in", OwnerState, NullLogger.Instance)
                    .RunOnceAsync(At(startMinute + i));
            }
        }

        [TestCase("++++", "")]
        [TestCase("-----+", "", Description = "under 5 minutes: a restart")]
        [TestCase("----------", "RabbitMQ can't be reached")]
        [TestCase("-------+-++++", "RabbitMQ can't be reached|RabbitMQ can be reached again")]
        [TestCase("dddd", "Messages in the dead-letter queue")]
        [TestCase("d+d++++", "Messages in the dead-letter queue|The dead-letter queues are empty again")]
        [TestCase("d------", "Messages in the dead-letter queue|RabbitMQ can't be reached", Description = "unknown is not empty")]
        [TestCase("d???", "Messages in the dead-letter queue")]
        public async Task OwnerAlert_OneEmailPerProblem_AndOneWhenItIsOver(string checks, string subjects)
        {
            await RunOwnerAsync(checks);
            Assert.That(string.Join("|", _mailer.Sent.Select(m => m.Subject.Replace("Splitzy: ", ""))), Is.EqualTo(subjects));
            Assert.That(_mailer.Sent.Select(m => m.To), Is.All.EqualTo("owner@x.in"), "nobody else");
            Assert.That(File.ReadAllText(OwnerState), Does.Not.Contain("owner@x.in"));
        }

        [Test]
        public async Task OwnerAlert_MailDown_IsTriedAgainUntilItIsSentOnce()
        {
            _mailer.FailAfter = 0;
            await RunOwnerAsync("dd");
            Assert.That(_mailer.Sent, Is.Empty);
            _mailer.FailAfter = int.MaxValue;
            await RunOwnerAsync("dd", 2);
            Assert.That(_mailer.Sent, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task OwnerCheck_IsOffWithoutItsSettings_AndABrokenBrokerNeverThrows()
        {
            async Task<bool> Check(string? owner, params (string Key, string Value)[] settings)
            {
                var services = new ServiceCollection().AddLogging();
                WatchdogProgram.ConfigureServices(services, new ConfigurationBuilder()
                    .AddInMemoryCollection(settings.ToDictionary(s => s.Key, s => (string?)s.Value)).Build());
                services.AddSingleton<IEmailService>(_mailer);
                using var provider = services.BuildServiceProvider();
                return await WatchdogProgram.CheckForOwnerAsync(provider, new WatchdogOptions { OwnerEmail = owner, StateFile = StatePath },
                    NullLogger.Instance, CancellationToken.None);
            }
            (string, string)[] broker = [("MessagingService:HostName", "127.0.0.1"), ("MessagingService:Port", "1"), ("MessagingService:DeadLetterQueue", "dead")];
            var state = Path.Combine(_dir, "state", "owner-alerts.json");

            Assert.That(await Check("", broker), Is.True);
            Assert.That(await Check(null), Is.True);
            Assert.That(await Check("owner@x.in"), Is.True, "the settings of the outage check only");
            Assert.That(File.Exists(state), Is.False, "nothing was checked");

            Assert.That(await Check("owner@x.in", broker), Is.True);
            Assert.That(File.ReadAllText(state), Does.Contain("Since"));
            Assert.That(_mailer.Attempts, Is.Empty);
        }

        // ---------- the --watchdog host ----------

        [Test]
        public void WatchdogHost_RegistersNoHostedServicesNoQueueNoWebServer()
        {
            var services = new ServiceCollection().AddLogging(); // the generic host adds logging
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Postgres:ConnectionString"] = "Host=localhost", ["App:FrontendBaseUrl"] = "https://x.in"
            }).Build();

            WatchdogProgram.ConfigureServices(services, config);
            using var provider = services.BuildServiceProvider();

            Assert.That(services.Any(d => d.ServiceType == typeof(IHostedService)), Is.False, "no background services");
            Assert.That(services.Any(d => d.ServiceType == typeof(IMessageProducer)), Is.False, "no RabbitMQ");
            Assert.That(services.Any(d => d.ServiceType.FullName!.StartsWith("Microsoft.AspNetCore")), Is.False, "no web server");
            Assert.That(provider.GetRequiredService<IEmailService>(), Is.TypeOf<EMailService>(), "the API's email service, reused");
            Assert.That(provider.GetRequiredService<SplitzyContext>(), Is.Not.Null);
        }

        [Test]
        public void WatchdogArgument_IsOnlyRecognisedExactly()
        {
            Assert.That(WatchdogProgram.IsWatchdog(["--watchdog"]), Is.True);
            Assert.That(WatchdogProgram.IsWatchdog([]), Is.False, "the API starts normally without it");
            Assert.That(WatchdogProgram.IsWatchdog(["--urls", "http://+:8080"]), Is.False);
        }
    }
}
