using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using splitzy_dotnet.Controllers;
using splitzy_dotnet.Extensions;
using System.Net;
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
    }
}
