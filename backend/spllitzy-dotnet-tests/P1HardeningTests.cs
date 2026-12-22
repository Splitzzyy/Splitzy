using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using RabbitMQ.Client;
using splitzy_dotnet.Application;
using splitzy_dotnet.Controllers;
using splitzy_dotnet.DTO;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Models;
using splitzy_dotnet.Services.BackgroundServices;
using splitzy_dotnet.Services.Interfaces;
using System.Net;

namespace spllitzy_dotnet_tests
{
    /// <summary>MQ-1 retry routing, MQ-2 shared connection, PERF-1 recent activity, OPS-1 proxy trust and Swagger.</summary>
    [TestFixture]
    public class P1HardeningTests
    {
        // ---------- MQ-1: failed emails wait in the retry queue ----------

        private static readonly MessagingSettings Queues = new()
        {
            MainQueue = "main", RetryQueue = "retry", DeadLetterQueue = "dead", MaxRetryCount = 5,
            RetryDelayTimeoutSeconds = 3000
        };

        [TestCase(0, "retry.3000ms")]    // 1st retry waits 3 s
        [TestCase(1, "retry.6000ms")]    // then doubles each time
        [TestCase(2, "retry.12000ms")]
        [TestCase(3, "retry.24000ms")]
        [TestCase(4, "retry.48000ms")]   // 5th and last retry: 93 s in total
        public void FailedEmail_GoesToTheRetryQueueOfItsNextAttempt_WithExponentialDelay(int retryCount, string queue)
        {
            Assert.That(EmailConsumer.NextQueue(new EmailMessage { RetryCount = retryCount }, Queues), Is.EqualTo(queue));
        }

        [Test]
        public void RetryDelay_IsCappedAndNeverOverflows()
        {
            var many = new MessagingSettings { RetryQueue = "retry", RetryDelayTimeoutSeconds = 3000, MaxRetryCount = 100 };
            Assert.That(EmailConsumer.RetryDelayMs(9, many), Is.EqualTo(768_000));            // 12.8 min
            Assert.That(EmailConsumer.RetryDelayMs(10, many), Is.EqualTo(900_000));           // capped at 15 min
            Assert.That(EmailConsumer.RetryDelayMs(100, many), Is.EqualTo(900_000));          // no overflow
            Assert.That(EmailConsumer.RetryDelayMs(1, new MessagingSettings { RetryDelayTimeoutSeconds = -5 }), Is.Zero);
        }

        [Test]
        public async Task RetryQueues_AreDeclaredOncePerDelay_WithTtlAndDeadLetterToMain()
        {
            var channel = new Mock<IChannel>();
            var declared = new List<(string Queue, IDictionary<string, object?>? Args)>();
            channel.Setup(c => c.QueueDeclareAsync(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<bool>(),
                        It.IsAny<IDictionary<string, object?>>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                   .Callback((string q, bool _, bool _, bool _, IDictionary<string, object?>? a, bool _, bool _, CancellationToken _) => declared.Add((q, a)))
                   .ReturnsAsync(new QueueDeclareOk("", 0, 0));

            // 12 retries: delays 3 s … 15 min, the last few all capped at 15 min share one queue
            var settings = new MessagingSettings { MainQueue = "main", RetryQueue = "retry", RetryDelayTimeoutSeconds = 3000, MaxRetryCount = 12 };
            await EmailConsumer.DeclareRetryQueuesAsync(channel.Object, settings, CancellationToken.None);

            Assert.That(declared.Select(d => d.Queue), Is.EqualTo(new[]
            {
                "retry.3000ms", "retry.6000ms", "retry.12000ms", "retry.24000ms", "retry.48000ms", "retry.96000ms",
                "retry.192000ms", "retry.384000ms", "retry.768000ms", "retry.900000ms"
            }));
            Assert.That(declared[1].Args, Does.ContainKey("x-message-ttl").WithValue(6000));
            Assert.That(declared[1].Args, Does.ContainKey("x-dead-letter-exchange").WithValue(""));
            Assert.That(declared[1].Args, Does.ContainKey("x-dead-letter-routing-key").WithValue("main"));
            Assert.That(Enumerable.Range(1, 12).Select(r => EmailConsumer.RetryQueueName(r, settings)).Distinct(), Is.SubsetOf(declared.Select(d => d.Queue)),
                "every attempt has a declared queue");
        }

        [Test]
        public async Task RetryQueues_NotDeclared_WithoutARetryQueueName()
        {
            var channel = new Mock<IChannel>(MockBehavior.Strict);
            await EmailConsumer.DeclareRetryQueuesAsync(channel.Object, new MessagingSettings { RetryQueue = "", MaxRetryCount = 5 }, CancellationToken.None);
        }

        [Test]
        public void FailedEmail_AfterMaxRetriesOrUnreadable_GoesToDeadQueue()
        {
            Assert.That(EmailConsumer.NextQueue(new EmailMessage { RetryCount = 5 }, Queues), Is.EqualTo("dead"));
            Assert.That(EmailConsumer.NextQueue(null, Queues), Is.EqualTo("dead"));
        }

        [Test]
        public void FailedEmail_WithoutRetryQueueConfigured_GoesBackToMain()
        {
            var noRetry = new MessagingSettings { MainQueue = "main", RetryQueue = "", DeadLetterQueue = "dead", MaxRetryCount = 5 };
            Assert.That(EmailConsumer.NextQueue(new EmailMessage(), noRetry), Is.EqualTo("main"));
        }

        // ---------- MQ-3: retried and dead-lettered messages survive a broker restart ----------

        [TestCase(typeof(EmailConsumer), "{\"ToEmail\":\"ann@example.com\",\"TemplateType\":\"WelcomeGoogle\",\"Payload\":{\"UserName\":\"Ann\"}}", "retry.3000ms")]
        [TestCase(typeof(EmailConsumer), "not json", "dead")]
        [TestCase(typeof(PushConsumer), "{}", "retry.push.3000ms")]
        [TestCase(typeof(PushConsumer), "not json", "dead.push")]
        public async Task FailedMessage_IsRepublishedAsPersistent(Type consumerType, string body, string queue)
        {
            var config = new Mock<ISplitzyConfig>();
            config.Setup(c => c.Messaging).Returns(Queues);
            var logger = Activator.CreateInstance(typeof(Microsoft.Extensions.Logging.Abstractions.NullLogger<>).MakeGenericType(consumerType));
            var consumer = Activator.CreateInstance(consumerType, logger, new Mock<IServiceScopeFactory>().Object, config.Object)!;

            const System.Reflection.BindingFlags Private = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var channel = new Mock<IChannel>();
            consumerType.GetField("_channel", Private)!.SetValue(consumer, channel.Object);

            var delivery = new RabbitMQ.Client.Events.BasicDeliverEventArgs(
                "tag", 7, false, "", "main", new BasicProperties(), System.Text.Encoding.UTF8.GetBytes(body));
            await (Task)consumerType.GetMethod("OnMessageReceived", Private)!.Invoke(consumer, [this, delivery])!;

            var publish = channel.Invocations.Single(i => i.Method.Name == nameof(IChannel.BasicPublishAsync));
            Assert.That(publish.Arguments[1], Is.EqualTo(queue));
            Assert.That(((IReadOnlyBasicProperties)publish.Arguments[3]).Persistent, Is.True);
            channel.Verify(c => c.BasicAckAsync(7, false, It.IsAny<CancellationToken>()), Times.Once);
        }

        // ---------- MQ-2: one connection for every message ----------

        private static (RabbitMqProducer producer, Mock<IConnectionFactory> factory, Mock<IConnection> connection) Producer(
            TimeSpan? failFastWindow = null)
        {
            var config = new Mock<ISplitzyConfig>();
            config.Setup(c => c.Messaging).Returns(Queues);

            var connection = new Mock<IConnection>();
            connection.Setup(c => c.IsOpen).Returns(true);
            connection.Setup(c => c.CreateChannelAsync(It.IsAny<CreateChannelOptions?>(), It.IsAny<CancellationToken>()))
                      .ReturnsAsync(() => new Mock<IChannel>().Object);

            var factory = new Mock<IConnectionFactory>();
            factory.Setup(f => f.CreateConnectionAsync(It.IsAny<CancellationToken>())).ReturnsAsync(connection.Object);

            return (new RabbitMqProducer(new Mock<ILogger<RabbitMqProducer>>().Object, config.Object, factory.Object, failFastWindow),
                    factory, connection);
        }

        [Test]
        public async Task Producer_ReusesOneConnection_AcrossMessages()
        {
            var (producer, factory, connection) = Producer();

            await Task.WhenAll(Enumerable.Range(0, 10).Select(i => producer.SendMessageAsync(new { i })));

            factory.Verify(f => f.CreateConnectionAsync(It.IsAny<CancellationToken>()), Times.Once);
            connection.Verify(c => c.CreateChannelAsync(It.IsAny<CreateChannelOptions?>(), It.IsAny<CancellationToken>()), Times.Exactly(10));
        }

        [Test]
        public async Task Producer_ReconnectsWhenTheConnectionIsClosed()
        {
            var (producer, factory, connection) = Producer();
            await producer.SendMessageAsync(new { n = 1 });

            connection.Setup(c => c.IsOpen).Returns(false);
            await producer.SendMessageAsync(new { n = 2 });

            factory.Verify(f => f.CreateConnectionAsync(It.IsAny<CancellationToken>()), Times.Exactly(2));
        }

        [Test]
        public async Task Producer_BrokerDown_FailsThenConnectsOnceTheFailFastWindowPassed()
        {
            // A failed connect is not cached for good: after the fail-fast window the next message connects
            var (producer, factory, _) = Producer(TimeSpan.FromMilliseconds(50));
            var connection = await factory.Object.CreateConnectionAsync();
            factory.Reset();
            factory.SetupSequence(f => f.CreateConnectionAsync(It.IsAny<CancellationToken>()))
                   .ThrowsAsync(new RabbitMQ.Client.Exceptions.BrokerUnreachableException(new Exception("down")))
                   .ReturnsAsync(connection);

            await Assert.ThrowsAsync<RabbitMQ.Client.Exceptions.BrokerUnreachableException>(() => producer.SendMessageAsync(new { n = 1 }));
            await Task.Delay(100);
            await producer.SendMessageAsync(new { n = 2 });

            factory.Verify(f => f.CreateConnectionAsync(It.IsAny<CancellationToken>()), Times.Exactly(2));
        }

        [Test]
        public async Task Producer_BrokerUnreachable_ConcurrentSendsFailFast_InsteadOfQueueingConnects()
        {
            // Before: connects ran one after another, so the Nth request waited N connect timeouts
            var (producer, factory, _) = Producer();
            factory.Reset();
            factory.Setup(f => f.CreateConnectionAsync(It.IsAny<CancellationToken>()))
                   .Returns(async (CancellationToken _) =>
                   {
                       await Task.Delay(1000);
                       throw new RabbitMQ.Client.Exceptions.BrokerUnreachableException(new Exception("down"));
                   });

            var clock = System.Diagnostics.Stopwatch.StartNew();
            var sends = Enumerable.Range(0, 5).Select(async i =>
            {
                try { await producer.SendMessageAsync(new { i }); }
                catch (RabbitMQ.Client.Exceptions.BrokerUnreachableException) { return clock.ElapsedMilliseconds; }
                return -1L;
            });
            var finishedAt = await Task.WhenAll(sends);

            Assert.That(finishedAt, Has.All.InRange(0L, 1800L), "every send fails within about one connect timeout");
            factory.Verify(f => f.CreateConnectionAsync(It.IsAny<CancellationToken>()), Times.Once);
        }

        [Test]
        public void Producer_IsRegisteredAsSingleton()
        {
            var services = new ServiceCollection();
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["App:FrontendBaseUrl"] = "https://example.com",
                    ["Jwt:Key"] = new string('a', 32), ["OtpJwt:Key"] = new string('b', 32)
                })
                .Build();
            new Startup(config, Mock.Of<IWebHostEnvironment>(e => e.EnvironmentName == "Production"))
                .ConfigureServices(services);

            var registration = services.Single(s => s.ServiceType == typeof(IMessageProducer));
            Assert.That(registration.Lifetime, Is.EqualTo(ServiceLifetime.Singleton));
        }

        // ---------- PERF-1: recent activity loads names with the rows, not one query per row ----------

        /// <summary>Counts reads of the Users/Groups sets, which the old code made once per activity row.</summary>
        private sealed class CountingContext(DbContextOptions<SplitzyContext> options) : SplitzyContext(options)
        {
            public int Lookups;
            public override DbSet<User> Users { get { Lookups++; return base.Users; } set => base.Users = value; }
            public override DbSet<Group> Groups { get { Lookups++; return base.Groups; } set => base.Groups = value; }
        }

        [Test]
        public async Task RecentActivity_DoesNotQueryPerRow_AndKeepsNames()
        {
            var options = new DbContextOptionsBuilder<SplitzyContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options;
            using var context = new CountingContext(options);

            var me = TestHelper.CreateTestUser("me@example.com", "Me");
            var payer = TestHelper.CreateTestUser("payer@example.com", "Payer");
            var group = TestHelper.CreateTestGroup("Trip");
            context.AddRange(me, payer, group);
            await context.SaveChangesAsync();
            context.AddRange(
                new GroupMember { GroupId = group.GroupId, UserId = me.UserId },
                new GroupMember { GroupId = group.GroupId, UserId = payer.UserId });
            for (var i = 0; i < 5; i++)
            {
                var expense = new Expense
                {
                    GroupId = group.GroupId, PaidByUserId = payer.UserId, Name = $"E{i}", Amount = 10, SplitPer = "equal",
                    CreatedAt = DateTime.UtcNow.AddMinutes(-i)
                };
                expense.ExpenseSplits.Add(new ExpenseSplit { UserId = me.UserId, OwedAmount = 5 });
                expense.Payers.Add(new ExpensePayer { UserId = payer.UserId, PaidAmount = 10 });
                expense.ExpenseSplits.Add(new ExpenseSplit { UserId = payer.UserId, OwedAmount = 5 });
                context.Add(expense);
                context.Add(new ActivityLog
                {
                    GroupId = group.GroupId, UserId = payer.UserId, ActionType = "UpdateExpense",
                    Description = $"E{i}", CreatedAt = DateTime.UtcNow.AddMinutes(-i)
                });
            }
            await context.SaveChangesAsync();
            context.ChangeTracker.Clear();

            var controller = new DashboardController(context, Mock.Of<IMessageProducer>(), Mock.Of<ILogger<DashboardController>>());
            TestHelper.SetCaller(controller, me.UserId);
            context.Lookups = 0;

            var result = await controller.GetRecentActivity();

            var items = (List<RecentActivityDTO>)((OkObjectResult)result).Value!;
            Assert.That(context.Lookups, Is.EqualTo(0), "Users/Groups looked up per row");
            Assert.That(context.ChangeTracker.Entries(), Is.Empty, "the feed projects names; it loads no entities");
            Assert.That(items, Has.Count.EqualTo(10));
            Assert.That(items.Select(a => a.Actor), Is.All.EqualTo("Payer"));
            Assert.That(items.Select(a => a.GroupName), Is.All.EqualTo("Trip"));
        }

        [Test]
        public async Task RecentActivity_KeepsDedupeAndYou()
        {
            using var context = TestHelper.CreateTestContext();
            var me = TestHelper.CreateTestUser("me@example.com", "Me");
            var friend = TestHelper.CreateTestUser("friend@example.com", "Friend");
            var group = TestHelper.CreateTestGroup("Flat");
            context.AddRange(me, friend, group);
            await context.SaveChangesAsync();
            context.AddRange(
                new GroupMember { GroupId = group.GroupId, UserId = me.UserId },
                new GroupMember { GroupId = group.GroupId, UserId = friend.UserId });
            var expense = new Expense
            {
                GroupId = group.GroupId, PaidByUserId = me.UserId, Name = "Rent", Amount = 100, SplitPer = "equal",
                CreatedAt = DateTime.UtcNow.AddMinutes(-2)
            };
            expense.ExpenseSplits.Add(new ExpenseSplit { UserId = me.UserId, OwedAmount = 50 });
            // Every expense has its payer rows (#187; the migration backfills them for older expenses)
            expense.Payers.Add(new ExpensePayer { UserId = me.UserId, PaidAmount = 100 });
            expense.ExpenseSplits.Add(new ExpenseSplit { UserId = friend.UserId, OwedAmount = 50 });
            context.Add(expense);
            context.AddRange(
                // Same expense as the row above: must not be listed twice (AddExpense logs always carry the ExpenseId)
                new ActivityLog { GroupId = group.GroupId, UserId = me.UserId, ActionType = "AddExpense", Description = "Rent", CreatedAt = DateTime.UtcNow.AddMinutes(-2), Expense = expense },
                new ActivityLog { GroupId = group.GroupId, UserId = friend.UserId, ActionType = "DeleteExpense", Description = "Snacks", CreatedAt = DateTime.UtcNow.AddMinutes(-1) });
            await context.SaveChangesAsync();
            context.ChangeTracker.Clear();

            var controller = new DashboardController(context, Mock.Of<IMessageProducer>(), Mock.Of<ILogger<DashboardController>>());
            TestHelper.SetCaller(controller, me.UserId);
            var items = (List<RecentActivityDTO>)((OkObjectResult)await controller.GetRecentActivity()).Value!;

            Assert.That(items, Has.Count.EqualTo(2));
            Assert.That(items[0], Has.Property("Actor").EqualTo("Friend").And.Property("Action").EqualTo("deleted").And.Property("GroupName").EqualTo("Flat"));
            Assert.That(items[1], Has.Property("Actor").EqualTo("You").And.Property("ExpenseName").EqualTo("Rent"));
            Assert.That(items[1].Impact, Has.Property("Type").EqualTo("get_back").And.Property("Amount").EqualTo(50m));
        }

        // ---------- OPS-1: forwarded headers only from private networks; no Swagger in Production ----------

        private static async Task<string> ClientIpSeen(string remoteIp, string forwardedFor)
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Services.Configure<ForwardedHeadersOptions>(Startup.ConfigureForwardedHeaders);
            await using var app = builder.Build();
            app.Use((context, next) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse(remoteIp);
                return next();
            });
            app.UseForwardedHeaders();
            app.MapGet("/ip", (Microsoft.AspNetCore.Http.HttpContext c) => c.Connection.RemoteIpAddress!.ToString());
            await app.StartAsync();

            using var request = new HttpRequestMessage(HttpMethod.Get, "/ip");
            request.Headers.Add("X-Forwarded-For", forwardedFor);
            var response = await app.GetTestClient().SendAsync(request);
            return await response.Content.ReadAsStringAsync();
        }

        [TestCase("10.42.0.7")]          // k3s pod network
        [TestCase("172.18.0.3")]         // container bridge
        [TestCase("192.168.1.10")]
        [TestCase("::ffff:10.89.0.4")]   // podman network, as a dual-stack socket reports it
        [TestCase("127.0.0.1")]
        [TestCase("::1")]
        [TestCase("::ffff:127.0.0.1")]
        public async Task ForwardedFor_FromPrivateProxy_GivesTheClientIp(string proxy)
        {
            Assert.That(await ClientIpSeen(proxy, "203.0.113.9"), Is.EqualTo("203.0.113.9"));
        }

        [TestCase("10.89.0.4", "6.6.6.6, 203.0.113.9", "203.0.113.9")]   // proxy appended the real IP to a forged one
        [TestCase("198.51.100.20", "6.6.6.6", "198.51.100.20")]         // direct caller with a forged header
        public async Task LoggedClientIp_IsTheResolvedAddress_NotTheRawHeader(string remoteIp, string forwardedFor, string expected)
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Services.Configure<ForwardedHeadersOptions>(Startup.ConfigureForwardedHeaders);
            await using var app = builder.Build();
            app.Use((context, next) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse(remoteIp);
                return next();
            });
            app.UseForwardedHeaders();
            app.MapGet("/ip", (Microsoft.AspNetCore.Http.HttpContext c) => Startup.ClientIp(c));
            await app.StartAsync();

            using var request = new HttpRequestMessage(HttpMethod.Get, "/ip");
            request.Headers.Add("X-Forwarded-For", forwardedFor);
            var response = await app.GetTestClient().SendAsync(request);
            Assert.That(await response.Content.ReadAsStringAsync(), Is.EqualTo(expected));
        }

        [Test]
        public async Task ForwardedFor_FromPublicAddress_IsIgnored()
        {
            // A client reaching the API directly cannot choose the IP its rate limits are counted against
            Assert.That(await ClientIpSeen("198.51.100.20", "203.0.113.9"), Is.EqualTo("198.51.100.20"));
        }

        private static async Task<HttpStatusCode> SwaggerStatus(string environment)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
            builder.WebHost.UseTestServer();
            builder.Services.AddEndpointsApiExplorer();
            builder.Services.AddSwaggerGen();
            await using var app = builder.Build();
            Startup.UseApiDocs(app);
            await app.StartAsync();
            var client = app.GetTestClient();
            var ui = (await client.GetAsync("/swagger/index.html")).StatusCode;
            var json = (await client.GetAsync("/swagger/v1/swagger.json")).StatusCode;
            Assert.That(ui, Is.EqualTo(json), "UI and document should be on or off together");
            return json;
        }

        [Test]
        public async Task Swagger_IsOffInProduction()
        {
            Assert.That(await SwaggerStatus("Production"), Is.EqualTo(HttpStatusCode.NotFound));
        }

        [TestCase("Development")]
        [TestCase("Beta")]
        public async Task Swagger_IsOnOutsideProduction(string environment)
        {
            Assert.That(await SwaggerStatus(environment), Is.EqualTo(HttpStatusCode.OK));
        }
    }
}
