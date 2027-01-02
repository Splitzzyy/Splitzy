using MailKit.Security;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Models;
using splitzy_dotnet.Services.Interfaces;
using splitzy_dotnet.Templates;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace splitzy_dotnet.Services.BackgroundServices
{
    public class EmailConsumer : BackgroundService
    {
        private readonly ILogger<EmailConsumer> _logger;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ISplitzyConfig _config;

        private IConnection? _connection;
        private IChannel? _channel;

        private readonly JsonSerializerOptions _jsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        public EmailConsumer(
            ILogger<EmailConsumer> logger,
            IServiceScopeFactory scopeFactory,
            ISplitzyConfig config)
        {
            _logger = logger;
            _scopeFactory = scopeFactory;
            _config = config;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("EmailConsumer starting...");

            var factory = new ConnectionFactory
            {
                HostName = _config.Messaging.HostName,
                Port = _config.Messaging.Port,
                UserName = _config.Messaging.UserName,
                Password = _config.Messaging.Password,
                AutomaticRecoveryEnabled = true
            };

            _connection = await ConnectWithRetryAsync(factory, _logger, channel => StartConsumingAsync(channel, stoppingToken), stoppingToken);

            _logger.LogInformation("EmailConsumer started. Listening to {Queue}", _config.Messaging.MainQueue);

            await Task.Delay(Timeout.Infinite, stoppingToken);
        }

        private async Task StartConsumingAsync(IChannel channel, CancellationToken stoppingToken)
        {
            _channel = channel; // before consuming: messages can arrive at once

            // QoS: max 5 unacked messages for backpressure 
            await _channel.BasicQosAsync(0, 5, false);

            // Main queue
            await _channel.QueueDeclareAsync(
                queue: _config.Messaging.MainQueue,
                durable: true,
                exclusive: false,
                autoDelete: false,
                arguments: null,
                cancellationToken: stoppingToken
            );

            // Dead letter queue
            await _channel.QueueDeclareAsync(
                queue: _config.Messaging.DeadLetterQueue,
                durable: true,
                exclusive: false,
                autoDelete: false,
                arguments: null,
                cancellationToken: stoppingToken
            );

            await DeclareRetryQueuesAsync(_channel, _config.Messaging, stoppingToken);

            var consumer = new AsyncEventingBasicConsumer(_channel);
            consumer.ReceivedAsync += OnMessageReceived;

            await _channel.BasicConsumeAsync(
                queue: _config.Messaging.MainQueue,
                autoAck: false,
                consumer: consumer
            );
        }

        private async Task OnMessageReceived(object sender, BasicDeliverEventArgs ea)
        {
            var messageJson = Encoding.UTF8.GetString(ea.Body.ToArray());

            EmailMessage? emailEvent = null;

            try
            {
                emailEvent = JsonSerializer.Deserialize<EmailMessage>(
                    messageJson,
                    _jsonOptions
                );

                if (emailEvent is null)
                    throw new UnusableEmailException("EmailMessage deserialization failed");

                await HandleEmailProcessing(emailEvent);
            }
            catch (Exception ex)
            {
                // Any other error text can contain the recipient's address: log only where it happened
                if (ex is UnusableEmailException or SslHandshakeException or AuthenticationException or SocketException)
                    _logger.LogError(ex, "Email processing failed: {Error}", ex.GetType().Name);
                else
                    _logger.LogError("Email processing failed: {Error} (inner: {InnerError}){NewLine}{StackTrace}",
                        ex.GetType().Name, ex.InnerException?.GetType().Name ?? "none", Environment.NewLine, ex.StackTrace);

                // Retrying can't fix an unusable message: null sends it to the dead-letter queue
                await HandleRetryOrDeadQueue(ex is UnusableEmailException ? null : emailEvent, ea);
                return;
            }

            // Not in the try: a failed ack must not queue a copy of an email that was sent
            await _channel!.BasicAckAsync(ea.DeliveryTag, false);
        }

        /// <summary>A message no retry can fix: unknown template, no valid recipient or missing fields.</summary>
        private sealed class UnusableEmailException(string message) : Exception(message);

        /// <summary>Publishing waits for the broker's confirm and throws without one.</summary>
        public static readonly CreateChannelOptions ConfirmedPublishing = new(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true);

        private static readonly TimeSpan MaxConnectDelay = TimeSpan.FromSeconds(30);

        /// <summary>
        /// Connects and runs <paramref name="start"/> (declare queues, consume) on a new channel, waiting 2, 4, 8 … 30 s
        /// between attempts, until both work or the host stops. An exception leaving ExecuteAsync would stop the whole API.
        /// </summary>
        public static async Task<IConnection> ConnectWithRetryAsync(IConnectionFactory factory, ILogger logger,
            Func<IChannel, Task> start, CancellationToken stoppingToken, TimeSpan? firstDelay = null)
        {
            for (var delay = firstDelay ?? TimeSpan.FromSeconds(2); ; delay = delay * 2 < MaxConnectDelay ? delay * 2 : MaxConnectDelay)
            {
                IConnection? connection = null;
                try
                {
                    connection = await factory.CreateConnectionAsync(stoppingToken);
                    await start(await connection.CreateChannelAsync(ConfirmedPublishing, stoppingToken));
                    return connection;
                }
                catch (Exception ex)
                {
                    try
                    {
                        if (connection is not null)
                            await connection.DisposeAsync(); // or it would reconnect by itself next to the new one
                    }
                    catch (Exception disposeError)
                    {
                        logger.LogWarning(disposeError, "Could not close the failed RabbitMQ connection");
                    }

                    if (stoppingToken.IsCancellationRequested)
                        throw;
                    logger.LogError(ex, "Could not start consuming from RabbitMQ; next attempt in {Delay}", delay);
                }
                await Task.Delay(delay, stoppingToken);
            }
        }

        /// <summary>Closes both, also when the broker already closed them.</summary>
        public static async Task CloseAsync(IChannel? channel, IConnection? connection, CancellationToken cancellationToken)
        {
            try
            {
                if (channel is not null)
                    await channel.CloseAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is AlreadyClosedException or ObjectDisposedException) { }

            try
            {
                if (connection is not null)
                    await connection.CloseAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is AlreadyClosedException or ObjectDisposedException) { }
        }

        /// <summary>Longest wait between two attempts, however many retries are configured.</summary>
        public static readonly TimeSpan MaxRetryDelay = TimeSpan.FromMinutes(15);

        /// <summary>
        /// Exponential backoff: retry n (1-based) waits <c>RetryDelayTimeoutSeconds</c> (milliseconds, despite
        /// the name) × 2^(n-1), capped at <see cref="MaxRetryDelay"/>. 3000 ms and 5 retries wait 3, 6, 12, 24
        /// and 48 s.
        /// </summary>
        public static int RetryDelayMs(int retry, MessagingSettings messaging)
        {
            var delay = (long)Math.Max(messaging.RetryDelayTimeoutSeconds, 0) << Math.Clamp(retry - 1, 0, 30);
            return (int)Math.Min(delay, (long)MaxRetryDelay.TotalMilliseconds);
        }

        /// <summary>
        /// One retry queue per delay, named after it (<c>{RetryQueue}.{delay}ms</c>). RabbitMQ only expires
        /// messages at the head of a queue, so different delays cannot share one queue. The name carries the
        /// delay, so changing the settings creates new queues instead of clashing with the arguments of existing
        /// ones.
        /// </summary>
        public static string RetryQueueName(int retry, MessagingSettings messaging) =>
            $"{messaging.RetryQueue}.{RetryDelayMs(retry, messaging)}ms";

        /// <summary>
        /// Where a failed message goes: the retry queue for its next attempt (it waits there for that queue's TTL,
        /// then dead-letters back to the main queue), or the dead-letter queue once <c>MaxRetryCount</c> is
        /// reached or it cannot be read. Without a retry queue configured, retries go straight back to the main
        /// queue.
        /// </summary>
        public static string NextQueue(EmailMessage? emailEvent, MessagingSettings messaging) =>
            NextQueueAfter(emailEvent?.RetryCount, messaging);

        /// <summary>Same as <see cref="NextQueue"/> for any message: <paramref name="retryCount"/> is null when it cannot be read.</summary>
        public static string NextQueueAfter(int? retryCount, MessagingSettings messaging)
        {
            if (retryCount is null || retryCount >= messaging.MaxRetryCount)
                return messaging.DeadLetterQueue;

            return string.IsNullOrEmpty(messaging.RetryQueue)
                ? messaging.MainQueue
                : RetryQueueName(retryCount.Value + 1, messaging);
        }

        /// <summary>Declares the retry queue of every attempt: TTL = that attempt's delay, then back to the main queue.</summary>
        public static async Task DeclareRetryQueuesAsync(IChannel channel, MessagingSettings messaging, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(messaging.RetryQueue))
                return;

            foreach (var retry in Enumerable.Range(1, Math.Max(messaging.MaxRetryCount, 0)).DistinctBy(r => RetryDelayMs(r, messaging)))
            {
                await channel.QueueDeclareAsync(
                    queue: RetryQueueName(retry, messaging),
                    durable: true,
                    exclusive: false,
                    autoDelete: false,
                    arguments: new Dictionary<string, object?>
                    {
                        { "x-message-ttl", RetryDelayMs(retry, messaging) },
                        { "x-dead-letter-exchange", string.Empty },
                        { "x-dead-letter-routing-key", messaging.MainQueue }
                    },
                    cancellationToken: cancellationToken);
            }
        }

        private async Task HandleRetryOrDeadQueue(
            EmailMessage? emailEvent,
            BasicDeliverEventArgs ea)
        {
            var target = NextQueue(emailEvent, _config.Messaging);

            if (target == _config.Messaging.DeadLetterQueue)
            {
                _logger.LogWarning("Email moved to DEAD queue");

                await MoveAsync(_channel!, ea, target, ea.Body, _logger);

                return;
            }

            emailEvent!.RetryCount++;

            _logger.LogWarning(
                "Retrying email (Attempt {Retry}/{Max}) via {Queue}",
                emailEvent.RetryCount,
                _config.Messaging.MaxRetryCount,
                target
            );

            var retryBody = Encoding.UTF8.GetBytes(
                JsonSerializer.Serialize(emailEvent)
            );

            await MoveAsync(_channel!, ea, target, retryBody, _logger);
        }

        /// <summary>
        /// Publishes the message's next version to the queue and removes the original once the broker confirmed that it
        /// has the copy. If it hasn't (queue gone, copy refused), the original goes back to its queue after
        /// <paramref name="wait"/> (30 s), so it is neither lost nor redelivered in a tight loop. A crash between the
        /// confirm and the ack leaves both.
        /// </summary>
        public static async Task MoveAsync(IChannel channel, BasicDeliverEventArgs ea, string queue, ReadOnlyMemory<byte> body,
            ILogger logger, TimeSpan? wait = null)
        {
            try
            {
                // mandatory: without it the broker also confirms a message for a queue that doesn't exist
                await channel.BasicPublishAsync(exchange: "", routingKey: queue, mandatory: true,
                    basicProperties: new BasicProperties { Persistent = true }, body: body, cancellationToken: ea.CancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Could not move a message to {Queue}; it goes back to its own queue", queue);
                await Task.Delay(wait ?? TimeSpan.FromSeconds(30), ea.CancellationToken);
                await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: true);
                return;
            }
            await channel.BasicAckAsync(ea.DeliveryTag, false);
        }

        private async Task HandleEmailProcessing(EmailMessage msg)
        {
            if (string.IsNullOrWhiteSpace(msg.ToEmail) || !MimeKit.MailboxAddress.TryParse(msg.ToEmail, out _))
                throw new UnusableEmailException("Email recipient missing or malformed");

            string htmlContent = string.Empty;
            string subject = string.Empty;

            // From the queue it is a JsonElement already
            var root = msg.Payload is JsonElement json ? json : JsonSerializer.SerializeToElement(msg.Payload);
            if (root.ValueKind != JsonValueKind.Object)
                throw new UnusableEmailException("Email payload missing");

            switch (msg.TemplateType)
            {
                case "Welcome":
                    if (
                        TryGetProp(root, "UserName", out var name) &&
                        TryGetProp(root, "VerificationLink", out var verificationLink)
                    )
                    {
                        htmlContent = new WelcomeEmailTemplate()
                            .Build(name, verificationLink);

                        subject = "Verify your email – Splitzy 👋";
                    }
                    break;

                case "WelcomeGoogle":
                    if (TryGetProp(root, "UserName", out var googleUserName))
                    {
                        htmlContent = new WelcomeGoogleTemplate()
                            .Build(googleUserName);

                        subject = "Welcome to Splitzy";
                    }
                    break;

                case "Reminder":
                    if (TryGetProp(root, "UserName", out var user) &&
                        TryGetProp(root, "OwedTo", out var owedTo) &&
                        root.TryGetProperty("Amount", out var amountElem) &&
                        amountElem.ValueKind == JsonValueKind.Number && amountElem.TryGetDecimal(out var amount))
                    {
                        // An API without currencies, or a message queued by it, has none
                        var currency = TryGetProp(root, "Currency", out var code) ? code : null;
                        htmlContent = new ReminderTemplate().Build(user, amount, owedTo, currency);
                        subject = $"Reminder: You owe {Currency.Symbol(currency)}{amount:N2} to {owedTo}";
                    }
                    break;

                case "GroupAdded":
                    if (TryGetProp(root, "UserName", out var gaUser) &&
                        TryGetProp(root, "GroupName", out var gaGroup) &&
                        TryGetProp(root, "AddedBy", out var addedBy))
                    {
                        htmlContent = new GroupAddedTemplate().Build(gaUser, gaGroup, addedBy);
                        subject = "You've been added to a group";
                    }
                    break;

                case "ForgotPassword":
                    if (TryGetProp(root, "ResetLink", out var resetLink))
                    {
                        htmlContent = new ForgotPasswordTemplate().Build(resetLink);
                        subject = "🔒 Reset Your Password";
                    }
                    break;

                case "GroupInvitation":
                    if (TryGetProp(root, "InviterName", out var inviter) &&
                        TryGetProp(root, "GroupName", out var giGroup))
                    {
                        htmlContent = new GroupInvitationTemplate().Build(inviter, giGroup);
                        subject = $"Invite to join {giGroup}";
                    }
                    break;

                default:
                    throw new UnusableEmailException(
                        $"Unknown email template: {msg.TemplateType}"
                    );
            }

            if (string.IsNullOrWhiteSpace(htmlContent))
                throw new UnusableEmailException("Email HTML generation failed");

            using var scope = _scopeFactory.CreateScope();
            var emailService = scope.ServiceProvider
                .GetRequiredService<IEmailService>();

            await emailService.SendAsync(msg.ToEmail, subject, htmlContent);

            _logger.LogInformation(
                "Email sent | Type: {Type}",
                msg.TemplateType
            );
        }

        private bool TryGetProp(JsonElement root, string propName, out string? value)
        {
            if (root.TryGetProperty(propName, out var elem) ||
                root.TryGetProperty(propName.ToLower(), out elem) ||
                root.TryGetProperty(char.ToLower(propName[0]) + propName[1..], out elem))
            {
                value = elem.ToString();
                return true;
            }

            value = null;
            return false;
        }

        public override async Task StopAsync(CancellationToken cancellationToken)
        {
            _logger.LogInformation("EmailConsumer stopping...");

            await CloseAsync(_channel, _connection, cancellationToken);

            await base.StopAsync(cancellationToken);
        }
    }
}