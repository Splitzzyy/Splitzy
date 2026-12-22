using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;
using Moq;
using splitzy_dotnet.Application;
using splitzy_dotnet.Controllers;
using splitzy_dotnet.DTO;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Models;
using splitzy_dotnet.Services.Interfaces;
using System.Net;
using System.Reflection;
using System.Text.Json;

namespace spllitzy_dotnet_tests
{
    /// <summary>Rate limits per client, no account enumeration via forgot-password, dev-only maintenance endpoint.</summary>
    [TestFixture]
    public class AuthHardeningTests
    {
        // ---------- rate limits (the real policies from Startup, on a test server) ----------

        private WebApplication _app = null!;
        private HttpClient _client = null!;

        [SetUp]
        public async Task Setup()
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Services.AddRateLimiter(Startup.ConfigureRateLimits);
            _app = builder.Build();

            // Stand-in for UseForwardedHeaders: the client IP comes from a test header
            _app.Use((context, next) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse(context.Request.Headers["X-Test-Ip"].ToString());
                return next();
            });
            _app.UseRateLimiter();
            foreach (var policy in new[] { "login", "refresh", "global" })
                _app.MapGet("/" + policy, () => "ok").RequireRateLimiting(policy);

            await _app.StartAsync();
            _client = _app.GetTestClient();
        }

        [TearDown]
        public async Task TearDown()
        {
            _client.Dispose();
            await _app.DisposeAsync();
        }

        private async Task<HttpStatusCode> Call(string policy, string ip)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/" + policy);
            request.Headers.Add("X-Test-Ip", ip);
            return (await _client.SendAsync(request)).StatusCode;
        }

        private async Task CallTimes(string policy, string ip, int times)
        {
            for (var i = 0; i < times; i++)
                Assert.That(await Call(policy, ip), Is.EqualTo(HttpStatusCode.OK), $"{policy} call {i + 1} from {ip}");
        }

        [Test]
        public async Task Login_FivePerMinutePerIp_OtherClientsUnaffected()
        {
            await CallTimes("login", "10.0.0.1", 5);

            Assert.That(await Call("login", "10.0.0.1"), Is.EqualTo(HttpStatusCode.TooManyRequests));
            Assert.That(await Call("login", "10.0.0.2"), Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public async Task Refresh_HasItsOwnLooserLimit()
        {
            // A client that used up its login attempts can still refresh its session
            await CallTimes("login", "10.0.0.1", 5);
            await CallTimes("refresh", "10.0.0.1", 30);

            Assert.That(await Call("refresh", "10.0.0.1"), Is.EqualTo(HttpStatusCode.TooManyRequests));
            Assert.That(await Call("refresh", "10.0.0.2"), Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public async Task Global_HundredPerMinutePerIp_OtherClientsUnaffected()
        {
            await CallTimes("global", "10.0.0.1", 100);

            Assert.That(await Call("global", "10.0.0.1"), Is.EqualTo(HttpStatusCode.TooManyRequests));
            Assert.That(await Call("global", "10.0.0.2"), Is.EqualTo(HttpStatusCode.OK));
        }

        private static string? PolicyOf(string action) =>
            typeof(AuthController).GetMethod(action)!.GetCustomAttribute<EnableRateLimitingAttribute>()?.PolicyName;

        [Test]
        public void AuthEndpoints_UseTheRightPolicies()
        {
            Assert.That(PolicyOf(nameof(AuthController.Refresh)), Is.EqualTo("refresh"));
            foreach (var action in new[]
            {
                nameof(AuthController.Login), nameof(AuthController.GoogleLogin), nameof(AuthController.ForgetPassword),
                nameof(AuthController.ResetPassword), nameof(AuthController.ResendVerification)
            })
                Assert.That(PolicyOf(action), Is.EqualTo("login"), action);
        }

        // ---------- forgot-password does not reveal who has an account ----------

        [Test]
        public void EmailRequests_HaveAMinimumDuration()
        {
            foreach (var action in new[] { nameof(AuthController.ForgetPassword), nameof(AuthController.ResendVerification) })
                Assert.That(typeof(AuthController).GetMethod(action)!.GetCustomAttribute<MinimumDurationAttribute>(), Is.Not.Null, action);
        }

        private static async Task<TimeSpan> AnswerTimeAsync(int minimumMs, int actionMs, bool aborted = false)
        {
            var http = new DefaultHttpContext { RequestAborted = new CancellationToken(aborted) };
            var action = new ActionContext(http, new RouteData(), new ActionDescriptor());
            var clock = System.Diagnostics.Stopwatch.StartNew();
            await new MinimumDurationAttribute(minimumMs).OnActionExecutionAsync(
                new ActionExecutingContext(action, [], new Dictionary<string, object?>(), new object()),
                async () =>
                {
                    await Task.Delay(actionMs);
                    return new ActionExecutedContext(action, [], new object());
                });
            return clock.Elapsed;
        }

        [Test]
        public async Task MinimumDuration_CountsTheActionsOwnTime()
        {
            Assert.That((await AnswerTimeAsync(200, 0)).TotalMilliseconds, Is.InRange(180, 380), "a fast action waits");
            Assert.That((await AnswerTimeAsync(200, 190)).TotalMilliseconds, Is.InRange(180, 380), "a slow one waits no longer");
        }

        [Test]
        public async Task MinimumDuration_DoesNotWaitForAClientThatLeft() =>
            Assert.That(await AnswerTimeAsync(60_000, 0, aborted: true), Is.LessThan(TimeSpan.FromSeconds(5)));

        [Test]
        public async Task ForgetPassword_SameAnswerForRegisteredUnknownAndPlaceholder_EmailOnlyToRegistered()
        {
            using var context = TestHelper.CreateTestContext();
            context.Users.Add(TestHelper.CreateTestUser("alice@example.com", "Alice"));
            context.Users.Add(TestHelper.CreatePlaceholderUser("pending@example.com"));
            await context.SaveChangesAsync();

            var producer = new Mock<IMessageProducer>();
            var config = new Mock<ISplitzyConfig>();
            config.Setup(c => c.App).Returns(new AppSettings { FrontendBaseUrl = "https://splitzy.test" });
            var auth = new AuthController(context, new Mock<IJWTService>().Object, new Mock<ILogger<AuthController>>().Object,
                producer.Object, config.Object, new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()))
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };

            async Task<string> Answer(string email)
            {
                var result = await auth.ForgetPassword(new ForgetPasswordRequestUser { Email = email });
                Assert.That(result, Is.TypeOf<OkObjectResult>(), email);
                return JsonSerializer.Serialize(((OkObjectResult)result).Value);
            }

            var registered = await Answer("alice@example.com");
            Assert.That(await Answer("nobody@example.com"), Is.EqualTo(registered));
            Assert.That(await Answer("pending@example.com"), Is.EqualTo(registered));

            producer.Verify(p => p.SendMessageAsync(It.IsAny<EmailMessage>()), Times.Once);
            producer.Verify(p => p.SendMessageAsync(It.Is<EmailMessage>(m => m.ToEmail == "alice@example.com")), Times.Once);
        }

        // ---------- maintenance endpoint ----------

        [Test]
        public void CleanupRefreshTokens_IsDevelopmentOnly()
        {
            Assert.That(typeof(AuthController).GetMethod(nameof(AuthController.CleanupRefreshTokens))!
                .IsDefined(typeof(DevelopmentOnlyAttribute)), Is.True);
        }
    }
}
