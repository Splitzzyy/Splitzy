using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using RabbitMQ.Client;
using splitzy_dotnet.Services;

namespace spllitzy_dotnet_tests
{
    /// <summary>#312: the addresses that uptime monitors ask, through the real pipeline.</summary>
    public partial class PostgresTests
    {
        /// <summary>The same for GET and HEAD: the status, one word at most, and never cached.</summary>
        private static async Task AssertHealth(HttpClient client, string path, HttpStatusCode status, string because = "")
        {
            foreach (var method in new[] { HttpMethod.Get, HttpMethod.Head })
            {
                using var request = new HttpRequestMessage(method, path);
                using var response = await client.SendAsync(request);
                Assert.That(response.StatusCode, Is.EqualTo(status), $"{method} {path} {because}");
                Assert.That(response.Headers.CacheControl?.NoStore, Is.True, $"{method} {path}");
                if (method == HttpMethod.Get)
                    Assert.That(await response.Content.ReadAsStringAsync(), Is.EqualTo(status == HttpStatusCode.OK ? "Healthy" : "Unhealthy"));
            }
        }

        private static WebApplicationFactory<Program> WithBroker(WebApplicationFactory<Program> api, IConnectionFactory broker) =>
            api.WithWebHostBuilder(host => host.ConfigureTestServices(services => services.Replace(ServiceDescriptor.Singleton(
                new QueueHealthCheck(QueueHealthCheckTests.Config(), NullLogger<QueueHealthCheck>.Instance, broker, TimeProvider.System)))));

        [Test]
        public async Task Health_FollowsTheDatabase_AndNothingElse()
        {
            await using var api = Api();
            await using var factory = api.WithWebHostBuilder(host =>
            {
                host.UseSetting("MessagingService:HostName", "127.0.0.1");
                host.UseSetting("MessagingService:Port", "1"); // nobody listens there
            });
            using var client = Client(factory);

            await AssertHealth(client, "/api/health/queues", HttpStatusCode.ServiceUnavailable);
            await AssertHealth(client, "/api/health", HttpStatusCode.OK, "without RabbitMQ");
            await AssertHealth(client, "/health", HttpStatusCode.OK, "Kubernetes must not restart the API for RabbitMQ");

            // Read for every request, so the database can go away after the start
            factory.Services.GetRequiredService<IConfiguration>()["Postgres:ConnectionString"] = "Host=127.0.0.1;Port=1;Username=x;Password=x";
            await AssertHealth(client, "/api/health", HttpStatusCode.ServiceUnavailable, "without the database");
            await AssertHealth(client, "/health", HttpStatusCode.ServiceUnavailable, "without the database");
        }

        [TestCase(0u, HttpStatusCode.OK)]
        [TestCase(1u, HttpStatusCode.ServiceUnavailable)]
        public async Task HealthOfTheQueues_AsksRabbitMqOnce_AndIsLimitedPerClient(uint deadLetters, HttpStatusCode status)
        {
            var broker = new Mock<IConnectionFactory>();
            broker.Setup(b => b.CreateConnectionAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => QueueHealthCheckTests.Broker(deadLetters, null));
            await using var api = Api();
            await using var factory = WithBroker(api, broker.Object);
            using var client = Client(factory);

            for (var call = 0; call < 15; call++)
                await AssertHealth(client, "/api/health/queues", status); // two requests each
            broker.Verify(b => b.CreateConnectionAsync(It.IsAny<CancellationToken>()), Times.Once);

            foreach (var path in new[] { "/api/health", "/api/health/queues" })
                Assert.That((await client.GetAsync(path)).StatusCode, Is.EqualTo(HttpStatusCode.TooManyRequests), path);
            Assert.That((await client.GetAsync("/health")).StatusCode, Is.EqualTo(HttpStatusCode.OK), "Kubernetes is never limited");

            // The limit "global" of the auth endpoints is another one, in both directions
            for (var call = 0; call < 100; call++)
                Assert.That((await client.GetAsync("/api/AppVersion/android")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await client.GetAsync("/api/AppVersion/android")).StatusCode, Is.EqualTo(HttpStatusCode.TooManyRequests));
        }
    }
}
