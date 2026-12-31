using Microsoft.Extensions.Diagnostics.HealthChecks;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Services.Push;

namespace splitzy_dotnet.Services
{
    /// <summary>What RabbitMQ answered. DeadLetters is null when they could not be counted.</summary>
    public sealed record BrokerCheck(string? Error, long? DeadLetters);

    /// <summary>
    /// GET /api/health/queues: healthy when RabbitMQ answers and no message waits in the email and push dead-letter queues.
    /// A singleton that keeps its answer for a minute, so calls from outside can't open a connection each time. The reason
    /// only goes to the log (the health check service writes the description there), never into the answer.
    /// </summary>
    public sealed class QueueHealthCheck(ISplitzyConfig config, ILogger<QueueHealthCheck> logger, IConnectionFactory factory, TimeProvider time) : IHealthCheck
    {
        public const string Name = "queues";
        public static readonly TimeSpan KeepFor = TimeSpan.FromMinutes(1);

        private readonly SemaphoreSlim _lock = new(1, 1);
        private HealthCheckResult? _last;
        private long _checkedAt;

        public QueueHealthCheck(ISplitzyConfig config, ILogger<QueueHealthCheck> logger)
            : this(config, logger, NewFactory(config.Messaging), TimeProvider.System)
        {
        }

        public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
        {
            await _lock.WaitAsync(cancellationToken);
            try
            {
                if (_last is { } last && time.GetElapsedTime(_checkedAt) < KeepFor)
                    return last;

                // Not the caller's token: a check that ends when its caller hangs up leaves no answer, and the next one connects again
                var broker = await CheckBrokerAsync(factory, config.Messaging, config.Push.Enabled, logger, CancellationToken.None);
                var result = broker switch
                {
                    { Error: { } error } => HealthCheckResult.Unhealthy($"RabbitMQ can't be reached ({error})"),
                    { DeadLetters: null } => HealthCheckResult.Unhealthy("The dead-letter queues can't be counted"),
                    { DeadLetters: > 0 } => HealthCheckResult.Unhealthy($"Messages waiting in the dead-letter queues: {broker.DeadLetters}"),
                    _ => HealthCheckResult.Healthy()
                };
                (_last, _checkedAt) = (result, time.GetTimestamp());
                return result;
            }
            finally
            {
                _lock.Release();
            }
        }

        public static ConnectionFactory NewFactory(MessagingSettings messaging) => new()
        {
            HostName = messaging.HostName,
            Port = messaging.Port,
            UserName = messaging.UserName,
            Password = messaging.Password,
            ClientProvidedName = "splitzy-health",
            RequestedConnectionTimeout = TimeSpan.FromSeconds(5),
            ContinuationTimeout = TimeSpan.FromSeconds(5),
            AutomaticRecoveryEnabled = false
        };

        /// <summary>Connects and asks how many messages wait in the email and push dead-letter queues. Reads and changes nothing.</summary>
        public static async Task<BrokerCheck> CheckBrokerAsync(IConnectionFactory factory, MessagingSettings messaging, bool pushEnabled,
            ILogger logger, CancellationToken ct)
        {
            try
            {
                return await CheckAsync().WaitAsync(TimeSpan.FromSeconds(12), ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                return new BrokerCheck(ex.GetBaseException().GetType().Name, null); // type only: the text can name the user
            }

            async Task<BrokerCheck> CheckAsync()
            {
                await using var connection = await factory.CreateConnectionAsync(ct);

                var pushQueue = PushQueues.For(messaging).DeadLetterQueue;
                long total = 0;
                var unknown = false;
                foreach (var queue in new[] { messaging.DeadLetterQueue, pushQueue })
                {
                    try
                    {
                        await using var channel = await connection.CreateChannelAsync(cancellationToken: ct); // an error closes it
                        total += (await channel.QueueDeclarePassiveAsync(queue, ct)).MessageCount;
                    }
                    catch (OperationInterruptedException ex) when (connection.IsOpen)
                    {
                        var code = ex.ShutdownReason?.ReplyCode;
                        if (code == Constants.NotFound && queue == pushQueue && !pushEnabled)
                            continue; // normal: nothing made it while push is off

                        logger.LogWarning("Queue check: can't count queue {Queue} (code {Code})", queue, code);
                        unknown = true;
                    }
                }
                return new BrokerCheck(null, unknown && total == 0 ? null : total);
            }
        }
    }
}
