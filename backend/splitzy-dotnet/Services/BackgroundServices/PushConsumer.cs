using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Services.Push;
using System.Text;
using System.Text.Json;

namespace splitzy_dotnet.Services.BackgroundServices
{
    /// <summary>
    /// Sends queued push events, the same way <see cref="EmailConsumer"/> sends emails: manual acks, retry queues with
    /// exponential backoff, then the dead-letter queue (all with the <see cref="PushQueues"/> names).
    /// Every API replica runs one; RabbitMQ gives each message to one of them, so an event is sent once.
    /// </summary>
    public class PushConsumer : BackgroundService
    {
        private readonly ILogger<PushConsumer> _logger;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly MessagingSettings _queues;
        private readonly MessagingSettings _messaging;

        private IConnection? _connection;
        private IChannel? _channel;
        private CancellationToken _stoppingToken;

        private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

        public PushConsumer(ILogger<PushConsumer> logger, IServiceScopeFactory scopeFactory, ISplitzyConfig config)
        {
            _logger = logger;
            _scopeFactory = scopeFactory;
            _messaging = config.Messaging;
            _queues = PushQueues.For(config.Messaging);
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _stoppingToken = stoppingToken;

            var factory = new ConnectionFactory
            {
                HostName = _messaging.HostName,
                Port = _messaging.Port,
                UserName = _messaging.UserName,
                Password = _messaging.Password,
                AutomaticRecoveryEnabled = true
            };

            _connection = await EmailConsumer.ConnectWithRetryAsync(factory, _logger, channel => StartConsumingAsync(channel, stoppingToken), stoppingToken);

            _logger.LogInformation("PushConsumer started. Listening to {Queue}", _queues.MainQueue);

            await Task.Delay(Timeout.Infinite, stoppingToken);
        }

        private async Task StartConsumingAsync(IChannel channel, CancellationToken stoppingToken)
        {
            _channel = channel; // before consuming: messages can arrive at once
            await _channel.BasicQosAsync(0, 5, false);

            foreach (var queue in new[] { _queues.MainQueue, _queues.DeadLetterQueue })
            {
                await _channel.QueueDeclareAsync(queue: queue, durable: true, exclusive: false, autoDelete: false,
                    arguments: null, cancellationToken: stoppingToken);
            }
            await EmailConsumer.DeclareRetryQueuesAsync(_channel, _queues, stoppingToken);

            var consumer = new AsyncEventingBasicConsumer(_channel);
            consumer.ReceivedAsync += OnMessageReceived;
            await _channel.BasicConsumeAsync(queue: _queues.MainQueue, autoAck: false, consumer: consumer,
                cancellationToken: stoppingToken);
        }

        private async Task OnMessageReceived(object sender, BasicDeliverEventArgs ea)
        {
            PushEvent? pushEvent = null;
            List<int>? failedDevices = null;

            try
            {
                pushEvent = JsonSerializer.Deserialize<PushEvent>(Encoding.UTF8.GetString(ea.Body.Span), JsonOptions)
                    ?? throw new InvalidOperationException("PushEvent deserialization failed");

                using var scope = _scopeFactory.CreateScope();
                failedDevices = await scope.ServiceProvider.GetRequiredService<PushDispatcher>()
                    .DispatchAsync(pushEvent, _stoppingToken);

                if (failedDevices.Count == 0)
                {
                    await _channel!.BasicAckAsync(ea.DeliveryTag, false);
                    return;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Push processing failed. EventId={EventId}", pushEvent?.EventId);
                failedDevices = null;
            }

            var (queue, message) = Retry(pushEvent, failedDevices, _queues);
            if (queue == _queues.DeadLetterQueue)
                _logger.LogWarning("Push moved to DEAD queue. EventId={EventId}", pushEvent?.EventId);

            await _channel!.BasicPublishAsync(exchange: "", routingKey: queue,
                mandatory: false, basicProperties: new BasicProperties { Persistent = true },
                body: message is null ? ea.Body : Encoding.UTF8.GetBytes(JsonSerializer.Serialize(message)));
            await _channel!.BasicAckAsync(ea.DeliveryTag, false);
        }

        /// <summary>
        /// Where a push event goes for another attempt, and what to send there. <paramref name="failedDevices"/> are
        /// the devices with a temporary failure; only they are tried again, so the others get no duplicate. Null
        /// (the whole attempt failed) keeps the previous selection. An unreadable message (null event) goes to the
        /// dead-letter queue as it was received (null message).
        /// </summary>
        public static (string Queue, PushEvent? Message) Retry(PushEvent? pushEvent, List<int>? failedDevices, MessagingSettings queues)
        {
            var queue = EmailConsumer.NextQueueAfter(pushEvent?.RetryCount, queues);
            if (pushEvent is null)
                return (queue, null);

            pushEvent.DeviceIds = failedDevices ?? pushEvent.DeviceIds;
            if (queue != queues.DeadLetterQueue)
                pushEvent.RetryCount++;

            return (queue, pushEvent);
        }

        public override async Task StopAsync(CancellationToken cancellationToken)
        {
            await EmailConsumer.CloseAsync(_channel, _connection, cancellationToken);
            await base.StopAsync(cancellationToken);
        }
    }
}
