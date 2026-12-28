using System.Globalization;
using splitzy_dotnet.DTO;

namespace splitzy_dotnet.Models
{
    /// <summary>
    /// #288: the place of a row in the activity feed, which is ordered by time (none: last), kind and id, the newest first.
    /// Written as text it is the cursor for the rows after it. It says nothing about who may see them.
    /// </summary>
    public readonly record struct FeedPosition(DateTime Time, int Kind, int Id)
    {
        public const int Expense = 0, Log = 1, Payment = 2;

        public static FeedPosition Of(RecentActivityDTO row)
        {
            var time = row.CreatedAt ?? DateTime.MinValue;
            return row.SettlementId is int payment ? new(time, Payment, payment)
                : row.LogId is int log ? new(time, Log, log)
                : new(time, Expense, row.ExpenseId!.Value);
        }

        /// <summary>At the same time as this row, the rows of a kind that come after it have an id up to this one.</summary>
        public int LastId(int kind) => kind < Kind ? 0 : kind == Kind ? Id - 1 : int.MaxValue;

        /// <summary>The time in microseconds, as exact as the database has it.</summary>
        public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Time.Ticks / TimeSpan.TicksPerMicrosecond}-{Kind}-{Id}");

        /// <summary>Null for everything that <see cref="ToString"/> doesn't write.</summary>
        public static FeedPosition? Parse(string? text) =>
            text?.Split('-') is [var time, var kind, var id]
                && long.TryParse(time, NumberStyles.None, CultureInfo.InvariantCulture, out var microseconds) && microseconds <= DateTime.MaxValue.Ticks / TimeSpan.TicksPerMicrosecond
                && int.TryParse(kind, NumberStyles.None, CultureInfo.InvariantCulture, out var ofKind) && ofKind <= Payment
                && int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0
                && new FeedPosition(new DateTime(microseconds * TimeSpan.TicksPerMicrosecond), ofKind, number) is var position
                && position.ToString() == text ? position : null; // no leading zeros
    }
}
