using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Services.BackgroundServices;
using splitzy_dotnet.Services.Interfaces;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

/// <summary>
/// The message was written to the broker, but no confirm came. It may still be delivered, so sending it again can
/// deliver it twice. Any other error of a send means that the broker doesn't have it.
/// </summary>
public sealed class UnconfirmedMessageException(Exception inner)
    : Exception("The broker did not confirm the message; it may still be delivered", inner);

/// <summary>
/// Publishes to the main queue over one shared connection (registered as a singleton); each message uses its
/// own short-lived channel, because channels are not safe to share between concurrent publishers. One channel behind a
/// lock saves about 4 ms per message but takes twice as long for 50 at once, and one stuck send would hold up all others.
/// </summary>
public sealed class RabbitMqProducer : IMessageProducer, IAsyncDisposable
{
    /// <summary>How long a failed connect is reported to later callers before the next attempt.</summary>
    public static readonly TimeSpan DefaultFailFastWindow = TimeSpan.FromSeconds(5);

    /// <summary>How long a request waits for the broker's confirm, e.g. while its disk is full.</summary>
    private static readonly TimeSpan ConfirmTimeout = TimeSpan.FromSeconds(5);

    private readonly ILogger<RabbitMqProducer> _logger;
    private readonly ISplitzyConfig _config;
    private readonly IConnectionFactory _factory;
    private readonly TimeSpan _failFastWindow;
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    // Queues already declared, per connection: a new connection starts with none.
    private readonly ConditionalWeakTable<IConnection, ConcurrentDictionary<string, byte>> _declared = new();
    private volatile IConnection? _connection; // read without the lock
    private Exception? _lastFailure;
    private DateTime _lastFailureAt;

    public RabbitMqProducer(ILogger<RabbitMqProducer> logger, ISplitzyConfig config)
        : this(logger, config, new ConnectionFactory
        {
            HostName = config.Messaging.HostName,
            Port = config.Messaging.Port,
            UserName = config.Messaging.UserName,
            Password = config.Messaging.Password,
            // GetConnectionAsync replaces a closed connection; a second, built-in reconnect loop would compete with it
            AutomaticRecoveryEnabled = false,
            // A request waits for this when the broker is unreachable, so keep it well under the proxy timeout
            RequestedConnectionTimeout = TimeSpan.FromSeconds(5),
            ContinuationTimeout = TimeSpan.FromSeconds(5) // the same for opening and closing a channel
        })
    {
    }

    public RabbitMqProducer(ILogger<RabbitMqProducer> logger, ISplitzyConfig config, IConnectionFactory factory,
        TimeSpan? failFastWindow = null)
    {
        _logger = logger;
        _config = config;
        _factory = factory;
        _failFastWindow = failFastWindow ?? DefaultFailFastWindow;
    }

    /// <summary>
    /// The shared connection, opened on first use and replaced when closed. Connects run one at a time; after a
    /// failed connect, callers fail at once for <see cref="DefaultFailFastWindow"/> instead of each waiting for
    /// their own connect timeout in turn.
    /// </summary>
    private async Task<IConnection> GetConnectionAsync()
    {
        // Read once: another request may replace the field between the check and the return
        var current = _connection;
        if (current is { IsOpen: true })
            return current;

        await _connectLock.WaitAsync();
        try
        {
            if (_connection is { IsOpen: true })
                return _connection;

            if (_lastFailure is not null && DateTime.UtcNow - _lastFailureAt < _failFastWindow)
                throw new BrokerUnreachableException(_lastFailure);

            if (_connection is not null)
            {
                await _connection.DisposeAsync();
                _connection = null;
            }

            try
            {
                _connection = await _factory.CreateConnectionAsync();
                _lastFailure = null;
                return _connection;
            }
            catch (Exception ex)
            {
                _lastFailure = ex;
                _lastFailureAt = DateTime.UtcNow;
                throw;
            }
        }
        finally
        {
            _connectLock.Release();
        }
    }

    public Task SendMessageAsync<T>(T message) => SendMessageAsync(message, _config.Messaging.MainQueue);

    public async Task SendMessageAsync<T>(T message, string queue)
    {
        try
        {
            var connection = await GetConnectionAsync();
            using var timeout = new CancellationTokenSource(ConfirmTimeout);
            var declared = _declared.GetOrCreateValue(connection);
            IChannel? channel = null;
            try
            {
                try
                {
                    channel = await connection.CreateChannelAsync(EmailConsumer.ConfirmedPublishing, timeout.Token);
                    if (!declared.ContainsKey(queue))
                    {
                        await channel.QueueDeclareAsync(queue: queue,
                                                        durable: true,
                                                        exclusive: false,
                                                        autoDelete: false,
                                                        arguments: null,
                                                        cancellationToken: timeout.Token);
                        declared.TryAdd(queue, 0); // only after success, so a failed declare is tried again
                    }
                }
                catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
                {
                    throw new BrokerUnreachableException(ex); // connected, but it doesn't answer
                }

                var json = JsonSerializer.Serialize(message);
                var body = Encoding.UTF8.GetBytes(json);

                var properties = new BasicProperties
                {
                    Persistent = true
                };

                try
                {
                    // Returns once the broker has the message. mandatory: or it confirms one for a missing queue too
                    await channel.BasicPublishAsync(exchange: "",
                                                    routingKey: queue,
                                                    mandatory: true,
                                                    basicProperties: properties,
                                                    body: body,
                                                    cancellationToken: timeout.Token);
                }
                catch (PublishException)
                {
                    declared.TryRemove(queue, out _); // it may have been deleted: the next message declares it again
                    throw;
                }
                catch (Exception ex)
                {
                    throw new UnconfirmedMessageException(ex);
                }
            }
            finally
            {
                if (channel is not null)
                    await CloseAsync(channel, wait: !timeout.IsCancellationRequested);
            }

            _logger.LogInformation("Message published to {Queue}", queue);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not publish message");
            throw;
        }
    }

    /// <summary>Closing waits for the broker too, so nobody waits for it once the broker has stopped answering.</summary>
    private async Task CloseAsync(IChannel channel, bool wait)
    {
        async Task Close()
        {
            try
            {
                await channel.DisposeAsync();
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Could not close a RabbitMQ channel: {Error}", ex.GetType().Name);
            }
        }

        var closing = Close();
        if (wait)
            await closing;
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
            await _connection.DisposeAsync();
        _connectLock.Dispose();
    }
}