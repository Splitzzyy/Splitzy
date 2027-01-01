using Microsoft.EntityFrameworkCore;
using splitzy_dotnet.DTO;
using splitzy_dotnet.Models;
using System.Text.Json;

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

        public const int MaxPageSize = 200;

        /// <summary>
        /// Optional paging: everything when neither value is given (as before paging existed), otherwise at most
        /// <see cref="MaxPageSize"/> rows. Out-of-range values are clamped.
        /// </summary>
        public static IQueryable<T> Page<T>(this IQueryable<T> query, int? limit, int? offset) =>
            limit is null && offset is null
                ? query
                : query.Skip(Math.Max(offset ?? 0, 0)).Take(Math.Clamp(limit ?? MaxPageSize, 1, MaxPageSize));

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

        public const string BalanceLimitError = "This would take a balance past 99,999,999.99";

        /// <summary>
        /// Applies the changes to the group's balances, loading every affected balance in one query. Returns false,
        /// changing nothing, when a balance would go past what its column can store (a 500 from the database
        /// otherwise). Call after locking the group, before changing anything else.
        /// </summary>
        public static Task<bool> TryApplyBalanceChangesAsync(this SplitzyContext db, int groupId, IEnumerable<(int UserId, decimal Change)> changes) =>
            db.TryApplyBalanceChangesAsync(changes.Select(c => (groupId, c.UserId, c.Change)));

        /// <summary>The same for several groups, still in one query: all of the changes or none.</summary>
        public static async Task<bool> TryApplyBalanceChangesAsync(this SplitzyContext db, IEnumerable<(int GroupId, int UserId, decimal Change)> changes)
        {
            var totals = changes.GroupBy(c => (c.GroupId, c.UserId)).ToDictionary(g => g.Key, g => g.Sum(c => c.Change));
            var groupIds = totals.Keys.Select(k => k.GroupId).Distinct().ToList();
            var userIds = totals.Keys.Select(k => k.UserId).Distinct().ToList();
            var balances = await db.GroupBalances
                .Where(b => groupIds.Contains(b.GroupId) && userIds.Contains(b.UserId))
                .ToDictionaryAsync(b => (b.GroupId, b.UserId));

            if (totals.Any(t => Math.Abs((balances.GetValueOrDefault(t.Key)?.NetBalance ?? 0) + t.Value) > MaxAmount))
                return false;

            foreach (var (key, change) in totals)
            {
                if (!balances.TryGetValue(key, out var balance))
                {
                    balance = new GroupBalance { GroupId = key.GroupId, UserId = key.UserId, NetBalance = 0 };
                    db.GroupBalances.Add(balance);
                }
                balance.NetBalance = Normalize(balance.NetBalance + change);
            }

            return true;
        }

        /// <summary>
        /// People leave a group with a settled balance (#236). Changing or deleting an expense or a payment they were part
        /// of would give them a balance again, in a group they can't open. Null when everyone involved is still a member.
        /// </summary>
        /// <param name="what">"expense" or "payment", for the message.</param>
        public static async Task<string?> FormerMembersErrorAsync(this SplitzyContext db, string what, IEnumerable<int> involved, HashSet<int> memberIds)
        {
            var former = involved.Where(id => !memberIds.Contains(id)).Distinct().ToList();
            if (former.Count == 0)
                return null;

            var users = await db.Users.Where(u => former.Contains(u.UserId)).OrderBy(u => u.UserId).Select(u => new { u.Name, u.Email }).ToListAsync();
            if (users.Any(u => User.IsDeletedEmail(u.Email)))
                return $"Someone in this {what} has deleted their account, so it can't be changed.";

            var names = users.Select(u => u.Name).ToList();
            return $"{string.Join(", ", names)} {(names.Count == 1 ? "is" : "are")} no longer in this group. Add them back to change this {what}.";
        }

        // Row locks held until the current transaction ends, so concurrent writers to the same group/user run
        // one after another and read each other's committed state. FOR NO KEY UPDATE still lets other
        // transactions insert rows that reference the locked one. No-op on the in-memory test provider.

        public static async Task LockGroupAsync(this SplitzyContext db, int groupId)
        {
            if (db.Database.IsRelational())
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM groups WHERE group_id = {groupId} FOR NO KEY UPDATE");
        }

        /// <summary>
        /// Whether the group ever had an expense or a payment, also deleted ones: an expense can be restored, and ₹500 must
        /// not come back as $500. From then on its currency is fixed. Call after locking the group to rely on it.
        /// </summary>
        public static async Task<bool> EverHadMoneyAsync(this SplitzyContext db, int groupId) =>
            await db.Expenses.AnyAsync(e => e.GroupId == groupId)
            || await db.Settlements.AnyAsync(s => s.GroupId == groupId)
            || await db.ActivityLogs.AnyAsync(a => a.GroupId == groupId && MoneyActions.Contains(a.ActionType));

        private static readonly string[] MoneyActions =
            ["AddExpense", "UpdateExpense", "DeleteExpense", "RestoreExpense", "SettleUp", "UndoSettleUp"];

        /// <summary>The same lock on several groups, taken in the order of their ids.</summary>
        public static async Task LockGroupsAsync(this SplitzyContext db, List<int> groupIds)
        {
            if (db.Database.IsRelational())
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM groups WHERE group_id = ANY({groupIds}) ORDER BY group_id FOR NO KEY UPDATE");
        }

        public static async Task LockUserAsync(this SplitzyContext db, int userId)
        {
            if (db.Database.IsRelational())
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM users WHERE user_id = {userId} FOR NO KEY UPDATE");
        }

        /// <summary>
        /// The user's row, locked so that nothing referring to it (a membership, an expense, a session) can be added until
        /// the current transaction ends; waits for those being added. Lock groups first, like every other writer.
        /// </summary>
        public static Task LockUserForDeletionAsync(this SplitzyContext db, int userId) =>
            db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM users WHERE user_id = {userId} FOR UPDATE");

        /// <summary>
        /// False when the account was deleted; otherwise it can't be until the current transaction ends. For adding the caller
        /// to a group: a request that was already let in could otherwise do so after the deletion.
        /// </summary>
        public static async Task<bool> HoldAccountAsync(this SplitzyContext db, int userId) =>
            !db.Database.IsRelational() || (await db.Database
                .SqlQuery<int>($"SELECT 1 AS \"Value\" FROM users WHERE user_id = {userId} AND is_registered FOR KEY SHARE")
                .ToListAsync()).Count > 0;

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

        /// <summary>
        /// #200: APIs older than #186 saved shares that missed the amount by up to a paisa each (100 / 3 saved as
        /// 33.33 × 3 = 99.99) and still credited the payer the full amount, so the group's balances stopped adding
        /// up to zero. For each such expense this hands out the missing paise the way <see cref="AllocateSplits"/>
        /// does today and moves the same paise in the group's balances, one expense per transaction. Expenses off
        /// by more than rounding explains are logged and left alone. Run at startup; normally finds nothing.
        /// Returns how many expenses it repaired.
        /// </summary>
        public static async Task<int> RepairSplitRemainders(this SplitzyContext db, ILogger logger)
        {
            var mismatched = await db.ExpenseSplits
                .GroupBy(s => new { s.ExpenseId, s.Expense.Amount })
                .Where(g => g.Sum(s => s.OwedAmount) != g.Key.Amount)
                .Select(g => g.Key.ExpenseId)
                .ToListAsync();

            var repaired = 0;
            foreach (var expenseId in mismatched)
            {
                // Forget rows loaded for earlier expenses: a tracked balance is not refreshed by a query, so a
                // live pod's write since then would be overwritten
                db.ChangeTracker.Clear();
                await using var tx = await db.Database.BeginTransactionAsync();

                // Same lock as the expense endpoints; then re-read, as a live pod may have changed it meanwhile
                var groupId = await db.Expenses.Where(e => e.ExpenseId == expenseId).Select(e => (int?)e.GroupId).FirstOrDefaultAsync();
                if (groupId == null)
                    continue;
                await db.LockGroupAsync(groupId.Value);

                var expense = await db.Expenses.Include(e => e.ExpenseSplits).FirstOrDefaultAsync(e => e.ExpenseId == expenseId);
                if (expense == null || expense.ExpenseSplits.Sum(s => s.OwedAmount) == expense.Amount)
                    continue;

                var rows = expense.ExpenseSplits.ToList();
                var shares = AllocateSplits(expense.Amount, rows.Select(s => new SplitDetailDto { UserId = s.UserId, Amount = s.OwedAmount }));
                if (shares == null)
                {
                    logger.LogWarning("Expense {ExpenseId}: shares miss the amount by more than rounding; not repaired", expenseId);
                    continue;
                }

                // A share that grows by a paisa lowers its user's balance by a paisa
                var changes = rows.Zip(shares, (row, share) => (row.UserId, Change: row.OwedAmount - share.Amount))
                    .GroupBy(c => c.UserId)
                    .ToDictionary(g => g.Key, g => g.Sum(c => c.Change));
                var userIds = changes.Keys.ToList();
                var balances = await db.GroupBalances
                    .Where(b => b.GroupId == expense.GroupId && userIds.Contains(b.UserId))
                    .ToDictionaryAsync(b => b.UserId);

                foreach (var (userId, change) in changes.Where(c => c.Value != 0))
                {
                    if (!balances.TryGetValue(userId, out var balance))
                        db.GroupBalances.Add(balance = new GroupBalance { GroupId = expense.GroupId, UserId = userId });
                    balance.NetBalance = Normalize(balance.NetBalance + change);
                }

                foreach (var (row, share) in rows.Zip(shares))
                    row.OwedAmount = share.Amount;
                expense.SplitPer = JsonSerializer.Serialize(shares);

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                repaired++;
            }

            return repaired;
        }
    }
}
