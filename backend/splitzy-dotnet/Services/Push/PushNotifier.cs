using splitzy_dotnet.Extensions;
using splitzy_dotnet.Services.Interfaces;

namespace splitzy_dotnet.Services.Push
{
    public interface IPushNotifier
    {
        /// <summary>Queues push notifications about a change that was already saved.</summary>
        Task NotifyAsync(PushEvent pushEvent);
    }

    /// <summary>
    /// The push queues: the email queues of MessagingService with a ".push" suffix, so they need no settings of their
    /// own and keep the same prefix (beta's RabbitMQ user may only use queues starting with "splitzy-beta.").
    /// </summary>
    public static class PushQueues
    {
        public const string Suffix = ".push";

        public static MessagingSettings For(MessagingSettings messaging) => new()
        {
            MainQueue = messaging.MainQueue + Suffix,
            RetryQueue = string.IsNullOrEmpty(messaging.RetryQueue) ? messaging.RetryQueue : messaging.RetryQueue + Suffix,
            DeadLetterQueue = messaging.DeadLetterQueue + Suffix,
            RetryDelayTimeoutSeconds = messaging.RetryDelayTimeoutSeconds,
            MaxRetryCount = messaging.MaxRetryCount,
            HostName = messaging.HostName,
            Port = messaging.Port,
            UserName = messaging.UserName,
            Password = messaging.Password
        };
    }

    /// <summary>
    /// Best-effort, like the emails: called after commit, so a broker failure is logged instead of failing a request
    /// whose change was saved. Does nothing while push is disabled.
    /// </summary>
    public sealed class PushNotifier(IMessageProducer producer, ISplitzyConfig config, ILogger<PushNotifier> logger)
        : IPushNotifier
    {
        public async Task NotifyAsync(PushEvent pushEvent)
        {
            if (!config.Push.Enabled)
                return;

            pushEvent.RecipientUserIds = pushEvent.RecipientUserIds
                .Where(id => id != pushEvent.ActorUserId)
                .Distinct()
                .ToList();

            if (pushEvent.RecipientUserIds.Count == 0)
                return;

            try
            {
                await producer.SendMessageAsync(pushEvent, PushQueues.For(config.Messaging).MainQueue);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to queue push notification. Type={Type} EventId={EventId}",
                    pushEvent.Type, pushEvent.EventId);
            }
        }
    }

    /// <summary>Used where no notifier is injected, such as controllers created directly in tests.</summary>
    public sealed class NoPushNotifier : IPushNotifier
    {
        public static readonly NoPushNotifier Instance = new();

        public Task NotifyAsync(PushEvent pushEvent) => Task.CompletedTask;
    }
}
