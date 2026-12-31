using Microsoft.Extensions.Diagnostics.HealthChecks;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Services.Push;

namespace splitzy_dotnet.Services
{
    /// <summary>
    /// GET /api/health/queues: healthy when RabbitMQ answers and no message waits in the email and push dead-letter queues.
    /// A singleton that keeps its answer for a minute, so calls from outside can't open a connection each time. The reason
    /// only goes to the log (the health check service writes the description there), never into the answer.
    /// </summary>
    public sealed class QueueHealthCheck(ISplitzyConfig config, ILogger<QueueHealthCheck> logger, IConnectionFactory factory, TimeProvider time) : IHealthCheck
    {
        public const string Name = "queues";
        public static readonly TimeSpan KeepFor = TimeSpan.FromMinutes(1);
        public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(12);

        private readonly SemaphoreSlim _lock = new(1, 1);
        private HealthCheckResult? _last;
        private long _checkedAt;

        public QueueHealthCheck(ISplitzyConfig config, ILogger<QueueHealthCheck> logger)
            : this(config, logger, new ConnectionFactory
            {
                HostName = config.Messaging.HostName,
                Port = config.Messaging.Port,
                UserName = config.Messaging.UserName,
                Password = config.Messaging.Password,
                ClientProvidedName = "splitzy-health",
                RequestedConnectionTimeout = TimeSpan.FromSeconds(5),
                ContinuationTimeout = TimeSpan.FromSeconds(5),
                AutomaticRecoveryEnabled = false
            }, TimeProvider.System)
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
                var result = await CheckBrokerAsync();
                (_last, _checkedAt) = (result, time.GetTimestamp());
                return result;
            }
            finally
            {
                _lock.Release();
            }
        }

        /// <summary>Connects and asks how many messages wait in the email and push dead-letter queues. Reads and changes nothing.</summary>
        private async Task<HealthCheckResult> CheckBrokerAsync()
        {
            using var timeout = new CancellationTokenSource(Timeout, time);
            try
            {
                // The token ends the calls to a broker that hangs. WaitAsync: closing the connection waits for the broker too, the caller doesn't
                return await CountAsync(timeout.Token).WaitAsync(timeout.Token);
            }
            catch (Exception ex)
            {
                // Type only: the text can name the user
                var error = timeout.IsCancellationRequested ? nameof(TimeoutException) : ex.GetBaseException().GetType().Name;
                return HealthCheckResult.Unhealthy($"RabbitMQ can't be reached ({error})");
            }
        }

        private async Task<HealthCheckResult> CountAsync(CancellationToken ct)
        {
            await using var connection = await factory.CreateConnectionAsync(ct);

            var pushQueue = PushQueues.For(config.Messaging).DeadLetterQueue;
            long total = 0;
            var unknown = false;
            foreach (var queue in new[] { config.Messaging.DeadLetterQueue, pushQueue })
            {
                try
                {
                    await using var channel = await connection.CreateChannelAsync(cancellationToken: ct); // an error closes it
                    total += (await channel.QueueDeclarePassiveAsync(queue, ct)).MessageCount;
                }
                catch (OperationInterruptedException ex) when (connection.IsOpen)
                {
                    var code = ex.ShutdownReason?.ReplyCode;
                    if (code == Constants.NotFound && queue == pushQueue && !config.Push.Enabled)
                        continue; // normal: nothing made it while push is off

                    logger.LogWarning("Queue check: can't count queue {Queue} (code {Code})", queue, code);
                    unknown = true;
                }
            }

            if (total > 0)
                return HealthCheckResult.Unhealthy($"Messages waiting in the dead-letter queues: {total}");
            return unknown ? HealthCheckResult.Unhealthy("A dead-letter queue can't be counted") : HealthCheckResult.Healthy();
        }
    }
}
