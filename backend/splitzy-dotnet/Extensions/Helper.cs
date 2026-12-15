using Microsoft.EntityFrameworkCore;
using splitzy_dotnet.DTO;
using splitzy_dotnet.Models;

namespace splitzy_dotnet.Extensions
{
    public static class Helper
    {
        /// <summary>Largest value the money columns (numeric(10,2)) can store.</summary>
        public const decimal MaxAmount = 99_999_999.99m;

        public static decimal Normalize(decimal value)
        {
            return Math.Round(value, 2, MidpointRounding.AwayFromZero);
        }

        public static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();

        /// <summary>
        /// A client-controlled value made safe to log: line breaks removed, so it can't start a fake log entry.
        /// </summary>
        public static string ForLog(string? value) => (value ?? string.Empty).Replace("\r", string.Empty).Replace("\n", string.Empty);

        /// <summary>
        /// Rounds each share to paise and hands out the rounding difference one paisa at a time (largest
        /// shares first), so the shares add up to exactly the rounded amount and group balances stay zero-sum.
        /// Returns null when the shares are off by more than per-share rounding explains (half a paisa each,
        /// allowed up to one paisa per share).
        /// </summary>
        public static List<SplitDetailDto>? AllocateSplits(decimal amount, IEnumerable<SplitDetailDto> splits)
        {
            var total = Normalize(amount);
            var result = splits
                .Select(s => new SplitDetailDto { UserId = s.UserId, Amount = Normalize(s.Amount) })
                .ToList();

            var diff = total - result.Sum(s => s.Amount);
            if (diff == 0)
                return result;

            // Only people who share the cost absorb a paisa (everyone, if every share rounded to zero,
            // e.g. ₹0.01 split three ways); each gets at most one
            var sharing = result.Where(s => s.Amount > 0).ToList();
            if (sharing.Count == 0)
                sharing = result;
            sharing = sharing
                .OrderByDescending(s => s.Amount)
                .ThenBy(s => s.UserId)
                .ToList();

            if (sharing.Count == 0 || Math.Abs(diff) > 0.01m * sharing.Count)
                return null;

            var step = diff > 0 ? 0.01m : -0.01m;
            for (var i = 0; diff != 0; i++)
            {
                sharing[i].Amount += step;
                diff -= step;
            }

            return result;
        }

        // Row locks held until the current transaction ends, so concurrent writers to the same group/user run
        // one after another and read each other's committed state. FOR NO KEY UPDATE still lets other
        // transactions insert rows that reference the locked one. No-op on the in-memory test provider.

        public static async Task LockGroupAsync(this SplitzyContext db, int groupId)
        {
            if (db.Database.IsRelational())
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM groups WHERE group_id = {groupId} FOR NO KEY UPDATE");
        }

        public static async Task LockUserAsync(this SplitzyContext db, int userId)
        {
            if (db.Database.IsRelational())
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM users WHERE user_id = {userId} FOR NO KEY UPDATE");
        }

        /// <summary>
        /// Gives every expense without payer rows one: its primary payer, for the whole amount. Such expenses come
        /// from an API older than #187 writing after the migration (an old pod during a rolling deploy, or a
        /// rollback). Run at startup; normally finds nothing. Returns how many rows it added.
        /// </summary>
        public static int BackfillExpensePayers(this SplitzyContext db)
        {
            var missing = db.Expenses
                .Where(e => e.Amount > 0 && !e.Payers.Any()) // paid_amount > 0 check: see AddExpensePayers
                .Select(e => new ExpensePayer { ExpenseId = e.ExpenseId, UserId = e.PaidByUserId, PaidAmount = e.Amount })
                .ToList();

            db.ExpensePayers.AddRange(missing);
            db.SaveChanges();
            return missing.Count;
        }
    }
}
