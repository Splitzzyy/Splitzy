using Microsoft.EntityFrameworkCore;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Models;
using System.Globalization;

namespace splitzy_dotnet.Services.Push
{
    /// <summary>
    /// Sends a push event to the devices of the recipients who still want it: their settings allow its kind and, for
    /// a group event, they are still members and have not muted the group. Everything is read when it is sent.
    /// </summary>
    public sealed class PushDispatcher(SplitzyContext db, IFcmSender sender, ILogger<PushDispatcher> logger)
    {
        private const int MaxBodyLength = 240;

        /// <summary>Returns the ids of the devices to try again (temporary failures).</summary>
        public async Task<List<int>> DispatchAsync(PushEvent pushEvent, CancellationToken cancellationToken)
        {
            var recipients = await WantingAsync(pushEvent, cancellationToken);
            if (recipients.Count == 0)
                return [];

            var devices = await db.PushDevices
                .Where(d => recipients.Contains(d.UserId))
                .ToListAsync(cancellationToken);
            if (pushEvent.DeviceIds is not null)
                devices = devices.Where(d => pushEvent.DeviceIds.Contains(d.Id)).ToList();
            if (devices.Count == 0)
                return [];

            var userIds = new[] { pushEvent.ActorUserId, pushEvent.PaidByUserId ?? 0, pushEvent.PaidToUserId ?? 0 }
                .Concat(recipients).Distinct().ToList();
            var names = await db.Users
                .Where(u => userIds.Contains(u.UserId))
                .ToDictionaryAsync(u => u.UserId, u => u.Name, cancellationToken);
            var eventGroup = pushEvent.GroupId is int groupId
                ? await db.Groups.Where(g => g.GroupId == groupId).Select(g => new { g.Name, g.Currency }).FirstOrDefaultAsync(cancellationToken)
                : null;

            var retry = new List<int>();
            var unregistered = new List<PushDevice>();

            foreach (var device in devices)
            {
                var (title, body) = Text(pushEvent, device.UserId, names, eventGroup?.Name, eventGroup?.Currency ?? pushEvent.Currency);
                var data = new Dictionary<string, string>
                {
                    ["eventId"] = pushEvent.EventId,
                    ["type"] = pushEvent.Type.ToString(),
                    ["userId"] = device.UserId.ToString(CultureInfo.InvariantCulture),
                    ["title"] = title,
                    ["body"] = body
                };
                if (pushEvent.GroupId is int group)
                    data["groupId"] = group.ToString(CultureInfo.InvariantCulture);
                if (pushEvent.ExpenseId is int expense)
                    data["expenseId"] = expense.ToString(CultureInfo.InvariantCulture);
                if (pushEvent.DeletedExpenseId is int deleted)
                    data["deletedExpenseId"] = deleted.ToString(CultureInfo.InvariantCulture);

                PushResult result;
                try
                {
                    result = await sender.SendAsync(device.Token, data, cancellationToken);
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    // Only this device is tried again: the devices already sent to must not get it twice
                    logger.LogWarning(ex, "Push send failed. DeviceId={DeviceId} EventId={EventId}", device.Id, pushEvent.EventId);
                    result = PushResult.Retry;
                }

                switch (result)
                {
                    case PushResult.Unregistered:
                        unregistered.Add(device);
                        break;
                    case PushResult.Retry:
                        retry.Add(device.Id);
                        break;
                    case PushResult.Failed:
                        logger.LogWarning("Push not delivered. DeviceId={DeviceId} EventId={EventId}", device.Id, pushEvent.EventId);
                        break;
                }
            }

            await RemoveAsync(unregistered, cancellationToken);
            return retry;
        }

        /// <summary>
        /// The recipients whose settings, membership and mutes allow this event. The notifier already left out the
        /// actor and duplicates.
        /// </summary>
        private async Task<List<int>> WantingAsync(PushEvent pushEvent, CancellationToken cancellationToken)
        {
            var recipients = pushEvent.RecipientUserIds.ToList();

            var optedOut = (await db.NotificationSettings
                    .Where(s => recipients.Contains(s.UserId))
                    .ToListAsync(cancellationToken))
                .Where(s => !PushEvent.Wanted(pushEvent.Type, s))
                .Select(s => s.UserId)
                .ToHashSet();
            recipients.RemoveAll(optedOut.Contains);

            if (pushEvent.GroupId is int groupId && recipients.Count > 0)
            {
                var listening = await db.GroupMembers
                    .Where(m => m.GroupId == groupId && recipients.Contains(m.UserId) && !m.NotificationsMuted)
                    .Select(m => m.UserId)
                    .ToListAsync(cancellationToken);
                recipients = recipients.Intersect(listening).ToList();
            }

            return recipients;
        }

        /// <summary>
        /// Deletes the rows of tokens FCM no longer knows. The token is a concurrency token: a row the app
        /// re-registered with a new token meanwhile, or another API pod already deleted, is left alone.
        /// </summary>
        private async Task RemoveAsync(List<PushDevice> devices, CancellationToken cancellationToken)
        {
            foreach (var device in devices)
            {
                db.PushDevices.Remove(device);
                try
                {
                    await db.SaveChangesAsync(cancellationToken);
                }
                catch (DbUpdateConcurrencyException)
                {
                    db.Entry(device).State = EntityState.Detached;
                }
            }
        }

        /// <summary>Title and body as the recipient sees them; the recipient is "you".</summary>
        public static (string Title, string Body) Text(
            PushEvent pushEvent, int recipientId, IReadOnlyDictionary<int, string> names, string? groupName, string? currency = null)
        {
            string Name(int? userId) => userId == recipientId
                ? "you"
                : userId is int id && names.TryGetValue(id, out var name) ? name : "Someone";

            var amount = pushEvent.Amount is decimal value
                ? Currency.Symbol(currency) + value.ToString("N2", CultureInfo.InvariantCulture)
                : string.Empty;
            var actor = Name(pushEvent.ActorUserId);
            var group = groupName ?? "Splitzy";

            var (title, body) = pushEvent.Type switch
            {
                PushEventType.ExpenseAdded => (group, $"{actor} added {pushEvent.ExpenseName} · {amount}"),
                PushEventType.ExpenseUpdated => (group,
                    $"{actor} {(pushEvent.DeletedExpenseId != null ? "deleted" : pushEvent.Restored ? "restored" : "updated")} {pushEvent.ExpenseName} · {amount}"),
                PushEventType.SettledUp => (group, $"{Name(pushEvent.PaidByUserId)} paid {Name(pushEvent.PaidToUserId)} {amount}"),
                PushEventType.AddedToGroup => (group, $"{actor} added you to {group}"),
                PushEventType.Reminder => ("Payment reminder", $"{actor} reminded you that you owe them {amount}"),
                _ => ("Splitzy", "Something changed")
            };

            body = char.ToUpperInvariant(body[0]) + body[1..];
            return (title, body.Length > MaxBodyLength ? body[..(MaxBodyLength - 1)] + "…" : body);
        }
    }
}
