using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using Moq;
using splitzy_dotnet.Application;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Services;
using splitzy_dotnet.Services.Interfaces;
using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace spllitzy_dotnet_tests
{
    /// <summary>
    /// #190: the "per-user" policy must count per signed-in user. It runs the real policy after real JWT validation of
    /// tokens from the real JWTService, so it breaks if the claim the policy reads and the claim the token carries
    /// drift apart again.
    /// </summary>
    [TestFixture]
    public class PerUserRateLimitTests
    {
        private static readonly JwtSettings Jwt = new()
        {
            Key = new string('k', 64), Issuer = "splitzy", Audience = "splitzy-users", ExpiryMinutes = 10
        };

        private WebApplication _app = null!;
        private HttpClient _client = null!;
        private JWTService _jwt = null!;

        [SetUp]
        public async Task Setup()
        {
            var config = new Mock<ISplitzyConfig>();
            config.Setup(c => c.Jwt).Returns(Jwt);
            _jwt = new JWTService(Mock.Of<ILogger<JWTService>>(), config.Object);

            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
                o.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = Jwt.Issuer,
                    ValidAudience = Jwt.Audience,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Jwt.Key)),
                    ClockSkew = TimeSpan.Zero
                });
            builder.Services.AddRateLimiter(Startup.ConfigureRateLimits);
            _app = builder.Build();

            // Stand-in for UseForwardedHeaders: the client IP comes from a test header
            _app.Use((context, next) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse(context.Request.Headers["X-Test-Ip"].ToString());
                return next();
            });
            _app.UseAuthentication();   // same order as Startup: authentication before the rate limiter
            _app.UseRateLimiter();
            _app.MapGet("/per-user", () => "ok").RequireRateLimiting("per-user");

            await _app.StartAsync();
            _client = _app.GetTestClient();
        }

        [TearDown]
        public async Task TearDown()
        {
            _client.Dispose();
            await _app.DisposeAsync();
        }

        private async Task<HttpStatusCode> Call(string ip, string? token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/per-user");
            request.Headers.Add("X-Test-Ip", ip);
            if (token is not null)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return (await _client.SendAsync(request)).StatusCode;
        }

        private async Task CallTimes(string ip, string? token, int times)
        {
            for (var i = 0; i < times; i++)
                Assert.That(await Call(ip, token), Is.EqualTo(HttpStatusCode.OK), $"call {i + 1} from {ip}");
        }

        [Test]
        public async Task TwoUsersOnTheSameIp_HaveSeparateLimits()
        {
            await CallTimes("10.0.0.1", _jwt.GenerateAccessToken(1), 60);

            Assert.That(await Call("10.0.0.1", _jwt.GenerateAccessToken(1)), Is.EqualTo(HttpStatusCode.TooManyRequests));
            Assert.That(await Call("10.0.0.1", _jwt.GenerateAccessToken(2)), Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public async Task OneUserOnTwoIps_SharesOneLimit()
        {
            await CallTimes("10.0.0.1", _jwt.GenerateAccessToken(1), 30);
            await CallTimes("10.0.0.2", _jwt.GenerateAccessToken(1), 30);

            Assert.That(await Call("10.0.0.3", _jwt.GenerateAccessToken(1)), Is.EqualTo(HttpStatusCode.TooManyRequests));
        }

        [Test]
        public async Task Anonymous_IsLimitedPerIp_AndNotCountedAgainstUsers()
        {
            await CallTimes("10.0.0.1", null, 60);

            Assert.That(await Call("10.0.0.1", null), Is.EqualTo(HttpStatusCode.TooManyRequests));
            Assert.That(await Call("10.0.0.2", null), Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await Call("10.0.0.1", _jwt.GenerateAccessToken(1)), Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public async Task InvalidToken_GetsNoUserBucket_FallsBackToIp()
        {
            // Signed with another key: not validated, so it must not unlock a fresh per-user bucket
            var forger = new Mock<ISplitzyConfig>();
            forger.Setup(c => c.Jwt).Returns(new JwtSettings { Key = new string('x', 64), Issuer = Jwt.Issuer, Audience = Jwt.Audience, ExpiryMinutes = 10 });
            var forged = new JWTService(Mock.Of<ILogger<JWTService>>(), forger.Object);

            await CallTimes("10.0.0.1", null, 60);

            Assert.That(await Call("10.0.0.1", forged.GenerateAccessToken(99)), Is.EqualTo(HttpStatusCode.TooManyRequests));
        }
    }
}
