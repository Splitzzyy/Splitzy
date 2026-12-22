using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using splitzy_dotnet.Controllers;
using splitzy_dotnet.Extensions;
using System.Net;
using System.Reflection;
using System.Text.Json;

namespace spllitzy_dotnet_tests
{
    /// <summary>Mandatory Android updates (issue #181): policy endpoint and the 426 gate, on a test server.</summary>
    [TestFixture]
    public class AndroidVersionGateTests
    {
        private WebApplication _app = null!;
        private HttpClient _client = null!;

        [SetUp]
        public async Task Setup()
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Configuration[AndroidVersionGate.ConfigKey] = "0";
            builder.Services.AddControllers().AddApplicationPart(typeof(AppVersionController).Assembly);
            _app = builder.Build();

            _app.UseAndroidVersionGate();
            _app.MapGet("/api/Group/test", () => "ok");
            _app.MapControllers();

            await _app.StartAsync();
            _client = _app.GetTestClient();
        }

        [TearDown]
        public async Task TearDown()
        {
            _client.Dispose();
            await _app.DisposeAsync();
        }

        private void SetMinimum(string value) => _app.Configuration[AndroidVersionGate.ConfigKey] = value;

        private Task<HttpResponseMessage> Get(string path, string? versionCode)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, path);
            if (versionCode != null) request.Headers.TryAddWithoutValidation(AndroidVersionGate.Header, versionCode);
            return _client.SendAsync(request);
        }

        private static async Task<JsonElement> Json(HttpResponseMessage response) =>
            JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

        [Test]
        public async Task Policy_ReturnsConfiguredMinimum_NotCached()
        {
            var response = await Get("/api/AppVersion/android", null);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await Json(response)).GetProperty("minimumVersionCode").GetInt32(), Is.EqualTo(0));
            Assert.That(response.Headers.CacheControl?.NoStore, Is.True);

            SetMinimum("19");
            response = await Get("/api/AppVersion/android", null);
            Assert.That((await Json(response)).GetProperty("minimumVersionCode").GetInt32(), Is.EqualTo(19));
        }

        [TestCase("-5")]
        [TestCase("abc")]
        [TestCase("19.0")]
        [TestCase("")]
        public async Task Policy_InvalidConfiguration_MeansDisabled(string configured)
        {
            SetMinimum(configured);

            var policy = await Json(await Get("/api/AppVersion/android", null));
            var api = await Get("/api/Group/test", "1");

            Assert.That(policy.GetProperty("minimumVersionCode").GetInt32(), Is.EqualTo(0));
            Assert.That(api.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public async Task Policy_ConfigurationWithSurroundingWhitespace_IsEnforced()
        {
            SetMinimum(" 19 ");

            Assert.That((await Json(await Get("/api/AppVersion/android", null))).GetProperty("minimumVersionCode").GetInt32(), Is.EqualTo(19));
            Assert.That((int)(await Get("/api/Group/test", "18")).StatusCode, Is.EqualTo(StatusCodes.Status426UpgradeRequired));
        }

        [Test]
        public void Policy_IsRateLimited()
        {
            Assert.That(typeof(AppVersionController).GetCustomAttribute<EnableRateLimitingAttribute>()?.PolicyName, Is.EqualTo("global"));
        }

        [TestCase("19.0", true)]
        [TestCase("-5", true)]
        [TestCase(" 19 ", false)]
        [TestCase("0", false)]
        [TestCase("", false)]
        public async Task Startup_WarnsOnceWhenMinimumIsInvalid(string configured, bool warns)
        {
            var recorder = new WarningRecorder();
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Configuration[AndroidVersionGate.ConfigKey] = configured;
            builder.Logging.AddProvider(recorder);
            await using var app = builder.Build();

            app.UseAndroidVersionGate();
            app.MapGet("/api/Group/test", () => "ok");
            await app.StartAsync();
            using var client = app.GetTestClient();
            await client.GetAsync("/api/Group/test");
            await client.GetAsync("/api/Group/test");

            Assert.That(recorder.Warnings.Count(w => w.Contains(AndroidVersionGate.ConfigKey)), Is.EqualTo(warns ? 1 : 0));
        }

        [Test]
        public async Task Disabled_AllowsEveryAndroidVersion()
        {
            Assert.That((await Get("/api/Group/test", "1")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await Get("/api/Group/test", "garbage")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public async Task Enforced_BelowMinimum_Gets426WithMinimum()
        {
            SetMinimum("19");

            var response = await Get("/api/Group/test", "18");

            Assert.That((int)response.StatusCode, Is.EqualTo(StatusCodes.Status426UpgradeRequired));
            var body = await Json(response);
            Assert.That(body.GetProperty("code").GetString(), Is.EqualTo("UPDATE_REQUIRED"));
            Assert.That(body.GetProperty("minimumVersionCode").GetInt32(), Is.EqualTo(19));
            Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
        }

        [TestCase("19")]
        [TestCase("20")]
        public async Task Enforced_AtOrAboveMinimum_Allowed(string versionCode)
        {
            SetMinimum("19");

            Assert.That((await Get("/api/Group/test", versionCode)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public async Task Enforced_NoHeader_Allowed()
        {
            SetMinimum("19");

            // Web and older Android builds that don't send the header
            Assert.That((await Get("/api/Group/test", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }

        [TestCase("abc")]
        [TestCase("-20")]
        [TestCase("19.5")]
        [TestCase("19, 20")]
        public async Task Enforced_MalformedHeader_Gets426(string versionCode)
        {
            SetMinimum("19");

            Assert.That((int)(await Get("/api/Group/test", versionCode)).StatusCode,
                Is.EqualTo(StatusCodes.Status426UpgradeRequired));
        }

        [TestCase("1")]
        [TestCase("abc")]
        public async Task Enforced_PolicyEndpointStillReachable(string versionCode)
        {
            SetMinimum("19");

            var response = await Get("/api/appversion/android", versionCode);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await Json(response)).GetProperty("minimumVersionCode").GetInt32(), Is.EqualTo(19));
        }

        [Test]
        public async Task LoweringMinimum_UnblocksWithoutRestart()
        {
            SetMinimum("19");
            Assert.That((int)(await Get("/api/Group/test", "18")).StatusCode, Is.EqualTo(StatusCodes.Status426UpgradeRequired));

            SetMinimum("0");
            Assert.That((await Get("/api/Group/test", "18")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public async Task BlockLog_IsDebugOnly_AndStripsLineBreaksFromClientValues()
        {
            // CodeQL cs/log-forging: the header and path are client-controlled; a line break would forge a log entry
            var recorder = new WarningRecorder();
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Configuration[AndroidVersionGate.ConfigKey] = "19";
            builder.Logging.AddProvider(recorder).AddFilter<WarningRecorder>(null, LogLevel.Debug);
            await using var app = builder.Build();

            app.UseAndroidVersionGate();
            await app.StartAsync();
            using var client = app.GetTestClient();
            var request = new HttpRequestMessage(HttpMethod.Get, "/api/Group/test");
            request.Headers.TryAddWithoutValidation(AndroidVersionGate.Header, "1\r\nFAKE");

            Assert.That((int)(await client.SendAsync(request)).StatusCode, Is.EqualTo(StatusCodes.Status426UpgradeRequired));
            var line = recorder.Debugs.Single(i => i.StartsWith("Blocked Android"));
            Assert.That(line, Does.Not.Contain("\r").And.Not.Contain("\n"));
            Assert.That(line, Does.Contain("versionCode 1FAKE below"));

            await app.GetTestServer().SendAsync(c =>
            {
                c.Request.Method = "GET\r\nFAKE";
                c.Request.Path = "/x";
                c.Request.Headers[AndroidVersionGate.Header] = "1";
            });
            Assert.That(recorder.Debugs.Last(i => i.StartsWith("Blocked Android")), Does.EndWith("on GETFAKE /x"));
        }

        [TestCase(null, "")]
        [TestCase("web", "web")]
        [TestCase("a\r\nb\nc\r", "abc")]
        public void ForLog_RemovesLineBreaks(string? value, string expected) =>
            Assert.That(Helper.ForLog(value), Is.EqualTo(expected));

        private sealed class WarningRecorder : ILoggerProvider, ILogger
        {
            public readonly List<string> Warnings = new();
            public readonly List<string> Debugs = new();
            public ILogger CreateLogger(string categoryName) => this;
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (logLevel == LogLevel.Warning) lock (Warnings) Warnings.Add(formatter(state, exception));
                if (logLevel == LogLevel.Debug) lock (Debugs) Debugs.Add(formatter(state, exception));
            }
            public void Dispose() { }
        }
    }
}
