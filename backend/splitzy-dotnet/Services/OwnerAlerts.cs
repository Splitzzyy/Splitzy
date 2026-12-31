using System.Text.Json;
using splitzy_dotnet.Services.Interfaces;
using splitzy_dotnet.Templates;

namespace splitzy_dotnet.Services
{
    // Part of the --watchdog run, after the outage check: emails only the owner (Watchdog:OwnerEmail) when RabbitMQ can't
    // be reached or messages wait in a dead-letter queue. It has its own state file and never decides that the site is down.

    /// <summary>One problem that is going on.</summary>
    public sealed record OwnerAlert
    {
        public DateTime Since { get; init; }
        /// <summary>The owner has been told, so they are also told when it is over.</summary>
        public bool Emailed { get; init; }
        /// <summary>Good checks in a row since the last bad one.</summary>
        public int Passes { get; init; }
    }

    public sealed record OwnerAlertState
    {
        public OwnerAlert? Broker { get; init; }
        public OwnerAlert? DeadLetters { get; init; }
    }

    public enum OwnerAlertAction { None, SendProblem, SendOver }

    public sealed class OwnerAlertRunner(
        Func<CancellationToken, Task<BrokerCheck>> check, IEmailService mailer, string owner, string stateFile, ILogger logger)
    {
        /// <summary>The decision for one problem. Pure: no IO, no clock.</summary>
        public static (OwnerAlert? Alert, OwnerAlertAction Action) Decide(OwnerAlert? alert, bool failing, DateTime now, TimeSpan after)
        {
            if (failing)
            {
                alert = (alert ?? new OwnerAlert { Since = now }) with { Passes = 0 };
                return (alert, !alert.Emailed && now - alert.Since >= after ? OwnerAlertAction.SendProblem : OwnerAlertAction.None);
            }

            if (alert is not { Emailed: true })
                return (null, OwnerAlertAction.None);
            alert = alert with { Passes = alert.Passes + 1 };
            return (alert, alert.Passes >= WatchdogPolicy.PassesToRecover ? OwnerAlertAction.SendOver : OwnerAlertAction.None);
        }

        /// <summary>Returns false when an email could not be sent (it is tried again next run).</summary>
        public async Task<bool> RunOnceAsync(DateTime now, CancellationToken ct = default)
        {
            var state = Load();
            var result = await check(ct);
            if (result.Error != null)
                logger.LogWarning("Owner check: RabbitMQ can't be reached ({Error})", result.Error);
            else if (result.DeadLetters > 0)
                logger.LogWarning("Owner check: {Count} messages in the dead-letter queues", result.DeadLetters);

            // Restarts and deploys stay silent, as for the outage emails
            (var broker, var brokerAction) = Decide(state.Broker, result.Error != null, now, WatchdogPolicy.DownAfter);
            state = state with { Broker = broker };
            var deadLettersAction = OwnerAlertAction.None;
            if (result.DeadLetters is { } count) // unknown: leave it as it is
            {
                (var deadLetters, deadLettersAction) = Decide(state.DeadLetters, count > 0, now, TimeSpan.Zero);
                state = state with { DeadLetters = deadLetters };
            }
            Save(state);

            var brokerSent = await SendAsync(brokerAction, "RabbitMQ can't be reached", "RabbitMQ can be reached again", broker,
                $"The watchdog can't connect to RabbitMQ ({result.Error}). Emails and push notifications are not sent meanwhile.",
                a => state = state with { Broker = a });
            var deadLettersSent = await SendAsync(deadLettersAction, "Messages in the dead-letter queue", "The dead-letter queues are empty again",
                state.DeadLetters, $"{result.DeadLetters} emails or push notifications failed every retry and wait in a dead-letter queue.",
                a => state = state with { DeadLetters = a });
            return brokerSent && deadLettersSent;

            async Task<bool> SendAsync(OwnerAlertAction action, string problem, string over, OwnerAlert? alert, string details, Action<OwnerAlert?> update)
            {
                if (action == OwnerAlertAction.None)
                    return true;

                var isProblem = action == OwnerAlertAction.SendProblem;
                var title = isProblem ? problem : over;
                var html = new OwnerAlertTemplate().Build(title, isProblem ? details : "Nothing to do.", alert!.Since);
                var sent = false;
                try
                {
                    await mailer.SendToEachAsync([owner], $"Splitzy: {title}", html, _ =>
                    {
                        update(isProblem ? alert with { Emailed = true } : null);
                        Save(state); // at once, so a crash right after it doesn't email the owner again
                        sent = true;
                        return Task.CompletedTask;
                    }, _ => Task.CompletedTask);
                }
                catch (Exception ex)
                {
                    logger.LogError("Owner check: could not email the owner ({Error})", ex.GetType().Name);
                }
                logger.LogInformation("Owner check: \"{Title}\" sent={Sent}", title, sent);
                return sent;
            }
        }

        private OwnerAlertState Load()
        {
            try
            {
                return File.Exists(stateFile) ? JsonSerializer.Deserialize<OwnerAlertState>(File.ReadAllText(stateFile)) ?? new() : new();
            }
            catch (JsonException)
            {
                logger.LogWarning("Owner check: the state file is unreadable; starting from a clean state");
                return new();
            }
        }

        private void Save(OwnerAlertState state) => WatchdogStateFile.Replace(stateFile, JsonSerializer.Serialize(state));
    }
}
