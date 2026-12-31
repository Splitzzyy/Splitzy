using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Moq;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Services;

namespace spllitzy_dotnet_tests
{
    /// <summary>#312: what GET /api/health/queues calls healthy, and that it asks RabbitMQ at most once a minute.</summary>
    [TestFixture]
    public class QueueHealthCheckTests
    {
        private sealed class Clock : TimeProvider
        {
            public TimeSpan Now;
            public override long TimestampFrequency => TimeSpan.TicksPerSecond;
            public override long GetTimestamp() => Now.Ticks;
        }

        private readonly Clock _clock = new();
        private Mock<IConnectionFactory> _factory = null!;
        private Mock<ILogger<QueueHealthCheck>> _logger = null!;

        [SetUp]
        public void SetUp()
        {
            _factory = new Mock<IConnectionFactory>();
            _logger = new Mock<ILogger<QueueHealthCheck>>();
        }

        /// <summary>A broker with these dead-letter queues: a number of messages, or the code it refuses to count them with.</summary>
        internal static IConnection Broker(uint? email, uint? push, ushort refusal = Constants.NotFound)
        {
            var connection = new Mock<IConnection>();
            connection.Setup(c => c.IsOpen).Returns(true);
            connection.Setup(c => c.CreateChannelAsync(It.IsAny<CreateChannelOptions?>(), It.IsAny<CancellationToken>())).ReturnsAsync(() =>
            {
                var channel = new Mock<IChannel>();
                foreach (var (queue, count) in new[] { ("dead", email), ("dead.push", push) })
                {
                    var passive = channel.Setup(c => c.QueueDeclarePassiveAsync(queue, It.IsAny<CancellationToken>()));
                    if (count is { } messages)
                        passive.ReturnsAsync(new QueueDeclareOk(queue, messages, 0));
                    else
                        passive.ThrowsAsync(new OperationInterruptedException(new ShutdownEventArgs(ShutdownInitiator.Peer, refusal, "refused")));
                }
                return channel.Object;
            });
            return connection.Object;
        }

        internal static ISplitzyConfig Config(bool pushEnabled = false) => Mock.Of<ISplitzyConfig>(c =>
            c.Messaging == new MessagingSettings { HostName = "broker", DeadLetterQueue = "dead" } && c.Push == new PushSettings { Enabled = pushEnabled });

        private QueueHealthCheck Check(bool pushEnabled = false) => new(Config(pushEnabled), _logger.Object, _factory.Object, _clock);

        private void Answers(IConnection connection) => _factory.Setup(f => f.CreateConnectionAsync(It.IsAny<CancellationToken>())).ReturnsAsync(connection);

        private void Connected(int times) => _factory.Verify(f => f.CreateConnectionAsync(It.IsAny<CancellationToken>()), Times.Exactly(times));

        [TestCase(0u, 0u, true, true)]
        [TestCase(0u, null, false, true, Description = "push is off, so nothing made its queue")]
        [TestCase(0u, null, true, false, Description = "push is on: its queue must be there")]
        [TestCase(1u, 0u, true, false)]
        [TestCase(0u, 1u, true, false)]
        [TestCase(0u, 1u, false, false, Description = "left over from when push was on")]
        [TestCase(null, 0u, true, false, Description = "no email queue: wrong name, or it was deleted")]
        public async Task HealthyOnlyWhenBothQueuesAreEmpty(uint? email, uint? push, bool pushEnabled, bool healthy)
        {
            Answers(Broker(email, push));
            var result = await Check(pushEnabled).CheckHealthAsync(new HealthCheckContext());
            Assert.That(result.Status, Is.EqualTo(healthy ? HealthStatus.Healthy : HealthStatus.Unhealthy), result.Description);
        }

        [Test]
        public async Task QueueThatCantBeCounted_IsUnhealthy_AndLogged_AlsoWhilePushIsOff()
        {
            Answers(Broker(0, null, Constants.AccessRefused));
            var result = await Check().CheckHealthAsync(new HealthCheckContext());

            Assert.That(result.Status, Is.EqualTo(HealthStatus.Unhealthy));
            _logger.Verify(l => l.Log(LogLevel.Warning, It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, _) => v!.ToString()!.Contains("dead.push") && v.ToString()!.Contains("403")),
                It.IsAny<Exception?>(), It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
        }

        [Test]
        public async Task BrokerUnreachable_IsUnhealthy_AndTheReasonNamesOnlyTheError()
        {
            _factory.Setup(f => f.CreateConnectionAsync(It.IsAny<CancellationToken>()))
                .ThrowsAsync(new BrokerUnreachableException(new IOException("user 'secret' at 10.0.0.1")));
            var result = await Check().CheckHealthAsync(new HealthCheckContext());

            Assert.That(result.Status, Is.EqualTo(HealthStatus.Unhealthy));
            Assert.That(result.Description, Does.Contain("IOException").And.Not.Contain("secret"));
            Assert.That(result.Exception, Is.Null);
        }

        [TestCase(true)]
        [TestCase(false)]
        public async Task ManyCalls_ConnectOnceAMinute_WhetherRabbitMqAnswersOrNot(bool reachable)
        {
            var connecting = new TaskCompletionSource<IConnection>();
            _factory.Setup(f => f.CreateConnectionAsync(It.IsAny<CancellationToken>())).Returns(connecting.Task);
            var check = Check();

            var atOnce = Enumerable.Range(0, 20).Select(_ => check.CheckHealthAsync(new HealthCheckContext())).ToList();
            if (reachable)
                connecting.SetResult(Broker(0, null));
            else
                connecting.SetException(new BrokerUnreachableException(new IOException()));
            var results = await Task.WhenAll(atOnce);
            _clock.Now += TimeSpan.FromSeconds(59);
            await check.CheckHealthAsync(new HealthCheckContext());

            Assert.That(results.Select(r => r.Status), Is.All.EqualTo(reachable ? HealthStatus.Healthy : HealthStatus.Unhealthy));
            Connected(1);
            _clock.Now += TimeSpan.FromSeconds(1);
            await check.CheckHealthAsync(new HealthCheckContext());
            Connected(2);
        }

        [Test]
        public async Task CallersWhoHangUp_DontCauseNewConnections()
        {
            var connecting = new TaskCompletionSource<IConnection>();
            _factory.Setup(f => f.CreateConnectionAsync(It.IsAny<CancellationToken>()))
                .Returns((CancellationToken ct) => connecting.Task.WaitAsync(ct));
            var check = Check();

            using var hangUp = new CancellationTokenSource();
            var first = check.CheckHealthAsync(new HealthCheckContext(), hangUp.Token);
            var second = check.CheckHealthAsync(new HealthCheckContext(), hangUp.Token);
            await hangUp.CancelAsync();
            await Assert.ThatAsync(() => second, Throws.InstanceOf<OperationCanceledException>(), "it only waited for the first");
            connecting.SetResult(Broker(0, 0));
            await first;

            Assert.That((await check.CheckHealthAsync(new HealthCheckContext())).Status, Is.EqualTo(HealthStatus.Healthy));
            Connected(1);
        }

        [Test]
        public async Task StuckMessage_StaysUnhealthyUntilTheQueueIsEmpty()
        {
            var check = Check();
            Answers(Broker(1, 0));
            for (var minute = 0; minute < 3; minute++, _clock.Now += QueueHealthCheck.KeepFor)
                Assert.That((await check.CheckHealthAsync(new HealthCheckContext())).Status, Is.EqualTo(HealthStatus.Unhealthy));

            Answers(Broker(0, 0));
            Assert.That((await check.CheckHealthAsync(new HealthCheckContext())).Status, Is.EqualTo(HealthStatus.Healthy));
        }
    }
}
