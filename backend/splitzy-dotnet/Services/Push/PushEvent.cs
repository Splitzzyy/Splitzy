using splitzy_dotnet.Models;
using System.Text.Json.Serialization;

namespace splitzy_dotnet.Services.Push
{
    [JsonConverter(typeof(JsonStringEnumConverter<PushEventType>))]
    public enum PushEventType
    {
        ExpenseAdded,
        ExpenseUpdated,
        SettledUp,
        AddedToGroup,
        Reminder
    }

    /// <summary>
    /// Something that happened, queued for push notifications to the people it concerns. Holds ids and the values of
    /// the moment (expense name, amount); names are read when it is sent, and so are the recipients' settings.
    /// </summary>
    public class PushEvent
    {
        /// <summary>Same on every attempt and device, so the app can collapse a notification delivered twice.</summary>
        public string EventId { get; set; } = Guid.NewGuid().ToString("N");

        public PushEventType Type { get; set; }

        /// <summary>Who did it. Never notified about their own action.</summary>
        public int ActorUserId { get; set; }

        public List<int> RecipientUserIds { get; set; } = [];

        /// <summary>The group it happened in; null for reminders and payments that cover every shared group.</summary>
        public int? GroupId { get; set; }

        public int? ExpenseId { get; set; }

        /// <summary>
        /// The expense was deleted (#283); <see cref="ExpenseId"/> is null then, as there is none to open. This and
        /// <see cref="Restored"/> go with the type ExpenseUpdated: installed apps drop a type they don't know, and an API pod of
        /// the version before moves it to the dead-letter queue. With this one, such a pod says "updated".
        /// </summary>
        public int? DeletedExpenseId { get; set; }

        public bool Restored { get; set; }

        public string? ExpenseName { get; set; }

        public decimal? Amount { get; set; }

        /// <summary>Of the amount, when there is no <see cref="GroupId"/>; otherwise it is the group's. Null: INR.</summary>
        public string? Currency { get; set; }

        /// <summary>Settle-up: who paid whom.</summary>
        public int? PaidByUserId { get; set; }

        public int? PaidToUserId { get; set; }

        public int RetryCount { get; set; }

        /// <summary>Null: every device of the recipients. On a retry: only the devices that failed before.</summary>
        public List<int>? DeviceIds { get; set; }

        /// <summary>Whether <paramref name="settings"/> lets a user receive this kind of event.</summary>
        public static bool Wanted(PushEventType type, NotificationSettings settings) => type switch
        {
            PushEventType.ExpenseAdded or PushEventType.ExpenseUpdated => settings.Expenses,
            PushEventType.SettledUp => settings.Settlements,
            PushEventType.AddedToGroup => settings.Groups,
            PushEventType.Reminder => settings.Reminders,
            _ => false
        };
    }
}
