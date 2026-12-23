using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using splitzy_dotnet.DTO;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Models;
using splitzy_dotnet.Services.Push;
using System.Text.Json;

namespace splitzy_dotnet.Controllers
{
    [Authorize]
    [EnableRateLimiting("per-user")]
    [ApiController]
    [Route("api/[controller]")]
    public class ExpenseController : ControllerBase
    {
        private readonly SplitzyContext _context;
        private readonly IPushNotifier _push;

        public ExpenseController(SplitzyContext context, IPushNotifier? push = null)
        {
            _context = context;
            _push = push ?? NoPushNotifier.Instance;
        }

        /// <summary>
        /// What this server supports. The Android app checks <c>multiplePayers</c> before offering several payers and
        /// before sending <c>payments</c>: an older server would ignore the field and record a single payer.
        /// </summary>
        [HttpGet("capabilities")]
        public IActionResult Capabilities() => Ok(new { multiplePayers = true });

        /// <summary>
        /// Add Expense API
        /// </summary>
        /// <param name="dto"></param>
        /// <returns></returns>
        [HttpPost("AddExpense")]
        [Idempotent]
        public async Task<IActionResult> AddExpense([FromBody] CreateExpenseDto dto)
        {
            if (dto == null)
                return BadRequest("Invalid input");

            // Before the lock, so outsiders can't hold up a group
            var callerId = HttpContext.GetCurrentUserId();
            if (!await _context.GroupMembers.AnyAsync(gm => gm.GroupId == dto.GroupId && gm.UserId == callerId))
                return await _context.Groups.AnyAsync(g => g.GroupId == dto.GroupId) ? Forbid() : BadRequest("Invalid group");

            // Before reading the members: nobody may leave between that check and the new expense
            using var tx = await _context.Database.BeginTransactionAsync();
            await _context.LockGroupAsync(dto.GroupId);

            var memberIds = await GetMemberIdsAsync(dto.GroupId);
            if (memberIds.Count == 0)
                return BadRequest("Invalid group"); // deleted meanwhile

            if (!memberIds.Contains(callerId))
                return Forbid();

            if (!memberIds.Contains(dto.PaidByUserId))
                return BadRequest("Payer must be a member");

            if (dto.SplitDetails == null || dto.SplitDetails.Count == 0)
                return BadRequest("Split details required");

            if (dto.SplitDetails.Any(s => !memberIds.Contains(s.UserId)))
                return BadRequest("All split users must be group members");

            var detailsError = ValidateDetails(dto.Name, dto.Category);
            if (detailsError != null)
                return BadRequest(detailsError);

            var amount = Helper.Normalize(dto.Amount);
            var (splits, error) = ValidateSplits(amount, dto.SplitDetails);
            if (error != null)
                return BadRequest(error);

            var (payments, paymentsError) = ResolvePayments(dto.Payments, dto.PaidByUserId, amount, memberIds);
            if (paymentsError != null)
                return BadRequest(paymentsError);

            if (!await TryApplyBalanceChangesAsync(dto.GroupId, Changes(payments, splits)))
                return BadRequest(BalanceLimitError);

            var expense = new Expense
            {
                Name = dto.Name,
                Amount = amount,
                GroupId = dto.GroupId,
                PaidByUserId = dto.PaidByUserId,
                UpdatedByUserId = callerId,
                SplitPer = JsonSerializer.Serialize(splits),
                CreatedAt = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified),
                Category = dto.Category
            };

            _context.Expenses.Add(expense);
            await _context.SaveChangesAsync();

            AddSplitAndPayerRows(expense.ExpenseId, splits, payments);

            _context.ActivityLogs.Add(new ActivityLog
            {
                GroupId = dto.GroupId,
                UserId = callerId,
                ActionType = "AddExpense",
                Description = dto.Name,
                ExpenseId = expense.ExpenseId,
                Amount = expense.Amount,
                CreatedAt = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified)
            });

            await _context.SaveChangesAsync();
            await tx.CommitAsync();

            await _push.NotifyAsync(new PushEvent
            {
                Type = PushEventType.ExpenseAdded,
                ActorUserId = callerId,
                RecipientUserIds = splits.Select(s => s.UserId).Concat(payments.Select(p => p.UserId)).ToList(),
                GroupId = dto.GroupId,
                ExpenseId = expense.ExpenseId,
                ExpenseName = expense.Name,
                Amount = expense.Amount
            });

            return Ok(new
            {
                message = "Expense added successfully",
                expenseId = expense.ExpenseId
            });
        }


        /// <summary>
        /// Delete Expense
        /// </summary>
        /// <param name="expenseId"></param>
        /// <returns></returns>
        [HttpDelete("DeleteExpense/{expenseId}")]
        [Idempotent]
        public async Task<IActionResult> DeleteExpense(int expenseId)
        {
            int userId = HttpContext.GetCurrentUserId();
            if (await IsOutsiderAsync(expenseId, userId))
                return Forbid();

            using var tx = await _context.Database.BeginTransactionAsync();

            var expense = await LoadExpenseForWriteAsync(expenseId);

            if (expense == null)
                return NotFound("Expense not found");

            var memberIds = await GetMemberIdsAsync(expense.GroupId);
            if (!memberIds.Contains(userId))
                return Forbid();

            if (await FormerMembersErrorAsync(expense, memberIds) is { } formerError)
                return BadRequest(formerError);

            if (!await TryApplyBalanceChangesAsync(expense.GroupId, Reversal(expense)))
                return BadRequest(BalanceLimitError);

            _context.ExpensePayers.RemoveRange(expense.Payers);
            _context.ExpenseSplits.RemoveRange(expense.ExpenseSplits);
            _context.Expenses.Remove(expense);

            _context.ActivityLogs.Add(new ActivityLog
            {
                GroupId = expense.GroupId,
                UserId = userId,
                ActionType = "DeleteExpense",
                Description = expense.Name,
                ExpenseId = expenseId,
                Amount = expense.Amount,
                CreatedAt = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified)
            });

            await _context.SaveChangesAsync();
            await tx.CommitAsync();

            return Ok(new { message = "Expense deleted successfully" });
        }

        /// <summary>
        /// Updates an existing expense and its associated splits based on the provided details.
        /// </summary>
        /// <remarks>This operation updates both the expense record and the balances of affected users.
        /// The request must provide consistent split details and amounts. The update is performed within a transaction
        /// to ensure data integrity.</remarks>
        /// <param name="dto">An object containing the updated expense information, including the expense ID, group ID, payer, amount, and
        /// split details. Must not be null. The sum of split amounts must match the total amount.</param>
        /// <returns>An IActionResult indicating the result of the update operation. Returns 200 OK if the update is successful,
        /// 404 Not Found if the expense does not exist, or 400 Bad Request if the split amounts do not match the total
        /// amount.</returns>
        [HttpPut("UpdateExpense")]
        [Idempotent]
        public async Task<IActionResult> UpdateExpense([FromBody] UpdateExpenseDto dto)
        {
            if (dto == null)
                return BadRequest("Invalid input");

            int userId = HttpContext.GetCurrentUserId();
            if (await IsOutsiderAsync(dto.ExpenseId, userId))
                return Forbid();

            using var tx = await _context.Database.BeginTransactionAsync();
            var expense = await LoadExpenseForWriteAsync(dto.ExpenseId);

            if (expense == null)
                return NotFound("Expense not found");

            if (dto.GroupId != expense.GroupId)
                return BadRequest("Expense does not belong to this group");

            var memberIds = await GetMemberIdsAsync(expense.GroupId);

            if (!memberIds.Contains(userId))
                return Forbid();

            if (await FormerMembersErrorAsync(expense, memberIds) is { } formerError)
                return BadRequest(formerError);

            if (dto.Payments == null && expense.Payers.Count > 1)
                return Conflict("This expense has several payers. Send payments to change it.");

            if (dto.SplitDetails == null || dto.SplitDetails.Count == 0)
                return BadRequest("Split details required");

            if (!memberIds.Contains(dto.PaidByUserId) || dto.SplitDetails.Any(s => !memberIds.Contains(s.UserId)))
                return BadRequest("Payer and all split users must be group members");

            var detailsError = ValidateDetails(dto.Name, dto.Category);
            if (detailsError != null)
                return BadRequest(detailsError);

            var amount = Helper.Normalize(dto.Amount);
            var (splits, error) = ValidateSplits(amount, dto.SplitDetails);
            if (error != null)
                return BadRequest(error);

            var (payments, paymentsError) = ResolvePayments(dto.Payments, dto.PaidByUserId, amount, memberIds);
            if (paymentsError != null)
                return BadRequest(paymentsError);

            if (!await TryApplyBalanceChangesAsync(expense.GroupId, Reversal(expense).Concat(Changes(payments, splits))))
                return BadRequest(BalanceLimitError);

            // Everyone involved before or after the change hears about it, including people taken off the expense
            var involved = expense.ExpenseSplits.Select(s => s.UserId)
                .Concat(PayersOf(expense).Select(p => p.UserId))
                .Concat(splits.Select(s => s.UserId))
                .Concat(payments.Select(p => p.UserId))
                .ToList();

            expense.Name = dto.Name;
            expense.Amount = amount;
            expense.PaidByUserId = dto.PaidByUserId;
            expense.SplitPer = JsonSerializer.Serialize(splits);
            expense.Category = dto.Category;
            expense.UpdatedByUserId = userId;

            _context.ExpenseSplits.RemoveRange(expense.ExpenseSplits);
            _context.ExpensePayers.RemoveRange(expense.Payers);
            AddSplitAndPayerRows(expense.ExpenseId, splits, payments);

            _context.ActivityLogs.Add(new ActivityLog
            {
                GroupId = dto.GroupId,
                UserId = userId,
                ActionType = "UpdateExpense",
                Description = dto.Name,
                ExpenseId = expense.ExpenseId,
                Amount = amount,
                CreatedAt = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified)
            });

            await _context.SaveChangesAsync();
            await tx.CommitAsync();

            await _push.NotifyAsync(new PushEvent
            {
                Type = PushEventType.ExpenseUpdated,
                ActorUserId = userId,
                RecipientUserIds = involved,
                GroupId = expense.GroupId,
                ExpenseId = expense.ExpenseId,
                ExpenseName = expense.Name,
                Amount = amount
            });

            return Ok(new { message = "Expense updated successfully" });
        }

        /// <summary>
        /// Retrieves the details of a specific expense, including payer and split information.
        /// </summary>
        /// <remarks>The response includes the expense's basic information, the user who paid, and a list
        /// of users with their respective split amounts. Returns a 404 response if the specified expense does not
        /// exist.</remarks>
        /// <param name="expenseId">The unique identifier of the expense to retrieve.</param>
        /// <returns>An <see cref="IActionResult"/> containing the expense details if found; otherwise, a response indicating
        /// that the expense was not found.</returns>
        [HttpGet("{expenseId:int}")]
        public async Task<IActionResult> GetExpenseDetails(int expenseId)
        {
            var expense = await _context.Expenses
                .AsNoTracking()
                .Include(e => e.Group)
                .Include(e => e.ExpenseSplits)
                .Include(e => e.Payers)
                .FirstOrDefaultAsync(e => e.ExpenseId == expenseId);

            if (expense == null)
            {
                return NotFound(new ApiResponse<object>
                {
                    Success = false,
                    Message = "Expense not found"
                });
            }

            if (!(await GetMemberIdsAsync(expense.GroupId)).Contains(HttpContext.GetCurrentUserId()))
                return Forbid();

            var userIds = expense.ExpenseSplits
                                .Select(s => s.UserId)
                                .Concat(PayersOf(expense).Select(p => p.UserId))
                                .Distinct()
                                .ToList();

            var users = await _context.Users
                                    .AsNoTracking()
                                    .Where(u => userIds.Contains(u.UserId))
                                    .ToDictionaryAsync(u => u.UserId, u => u.Name);

            // The expense itself only knows its last editor.
            var addedBy = await _context.ActivityLogs
                .Where(a => a.GroupId == expense.GroupId && a.ExpenseId == expenseId && a.ActionType == "AddExpense")
                .OrderBy(a => a.Id)
                .Select(a => new PaidByDto { UserId = a.UserId, UserName = a.User.Name })
                .FirstOrDefaultAsync();

            var response = new ExpenseDetailsResponseDto
            {
                ExpenseId = expense.ExpenseId,
                Name = expense.Name,
                Amount = expense.Amount,
                Category = expense.Category,
                PaidBy = new PaidByDto
                {
                    UserId = expense.PaidByUserId,
                    UserName = users.GetValueOrDefault(expense.PaidByUserId)
                },

                Splits = expense.ExpenseSplits.Select(s => new ExpenseSplitDto
                {
                    UserId = s.UserId,
                    UserName = users.GetValueOrDefault(s.UserId),
                    Amount = s.OwedAmount
                }).ToList(),

                Payments = PayersOf(expense).Select(p => new ExpenseSplitDto
                {
                    UserId = p.UserId,
                    UserName = users.GetValueOrDefault(p.UserId),
                    Amount = p.PaidAmount
                }).ToList(),

                GroupId = expense.GroupId,
                GroupName = expense.Group.Name,
                CreatedAt = expense.CreatedAt,
                AddedBy = addedBy
            };

            return Ok(new
            {
                Success = true,
                Message = "Expense details fetched successfully",
                Data = response
            });
        }

        private void AddSplitAndPayerRows(int expenseId, IEnumerable<SplitDetailDto> splits, IEnumerable<SplitDetailDto> payments)
        {
            _context.ExpenseSplits.AddRange(splits.Select(s => new ExpenseSplit
            {
                ExpenseId = expenseId,
                UserId = s.UserId,
                OwedAmount = s.Amount
            }));
            _context.ExpensePayers.AddRange(payments.Select(p => new ExpensePayer
            {
                ExpenseId = expenseId,
                UserId = p.UserId,
                PaidAmount = p.Amount
            }));
        }

        /// <summary>
        /// Whether the expense belongs to a group the user is not in. Checked before the lock, so outsiders can't hold
        /// up a group; the membership is checked again under it.
        /// </summary>
        private Task<bool> IsOutsiderAsync(int expenseId, int userId) =>
            _context.Expenses.AnyAsync(e => e.ExpenseId == expenseId && !e.Group.GroupMembers.Any(gm => gm.UserId == userId));

        /// <summary>
        /// Locks the expense's group, then loads the expense with its splits, so concurrent updates and
        /// deletes of the same group's expenses apply one after another to fresh balances.
        /// </summary>
        private async Task<Expense?> LoadExpenseForWriteAsync(int expenseId)
        {
            var groupId = await _context.Expenses
                .Where(e => e.ExpenseId == expenseId)
                .Select(e => (int?)e.GroupId)
                .FirstOrDefaultAsync();

            if (groupId == null)
                return null;

            await _context.LockGroupAsync(groupId.Value);

            return await _context.Expenses
                .Include(e => e.ExpenseSplits)
                .Include(e => e.Payers)
                .FirstOrDefaultAsync(e => e.ExpenseId == expenseId);
        }

        /// <summary>
        /// Checks the amount and shares and returns the shares rounded to paise so they add up to exactly
        /// the amount (see <see cref="Helper.AllocateSplits"/>), or the reason they are rejected.
        /// </summary>
        private static (List<SplitDetailDto> Splits, string? Error) ValidateSplits(decimal amount, List<SplitDetailDto> requested)
        {
            if (amount <= 0)
                return ([], "Amount must be greater than 0");

            if (amount > Helper.MaxAmount)
                return ([], "Amount cannot be more than 99,999,999.99");

            if (requested.Any(s => s.Amount < 0))
                return ([], "Split amounts cannot be negative");

            if (requested.Select(s => s.UserId).Distinct().Count() != requested.Count)
                return ([], "Each member can appear only once in the split");

            var splits = Helper.AllocateSplits(amount, requested);
            return splits == null ? ([], "Split total mismatch") : (splits, null);
        }

        /// <summary>
        /// Who paid how much. Null means the primary payer paid it all (clients without multiple payers). Otherwise
        /// every payer is a member, appears once and paid a positive amount in paise; the amounts add up to exactly
        /// the expense amount, and the primary payer (<c>PaidByUserId</c>) is one of them.
        /// </summary>
        private static (List<SplitDetailDto> Payments, string? Error) ResolvePayments(
            List<SplitDetailDto>? requested, int paidByUserId, decimal amount, HashSet<int> memberIds)
        {
            if (requested == null)
                return ([new SplitDetailDto { UserId = paidByUserId, Amount = amount }], null);

            // Range checked before the sum: a valid payment is at most the amount, so the sum cannot overflow
            string? error =
                requested.Count == 0 ? "Payments cannot be empty"
                : requested.Any(p => p == null) ? "Invalid payment"
                : requested.Any(p => !memberIds.Contains(p.UserId)) ? "All payers must be group members"
                : requested.Select(p => p.UserId).Distinct().Count() != requested.Count ? "Each member can appear only once in the payments"
                : requested.Any(p => p.Amount <= 0 || p.Amount > amount) ? "Payment amounts must be greater than 0 and at most the expense amount"
                : requested.Any(p => Helper.Normalize(p.Amount) != p.Amount) ? "Payment amounts can have at most 2 decimal places"
                : requested.Sum(p => p.Amount) != amount ? "Payments must add up to the expense amount"
                : requested.All(p => p.UserId != paidByUserId) ? "paidByUserId must be one of the payers"
                : null;

            return error == null ? (requested, null) : ([], error);
        }

        /// <summary>Rejects values the database cannot store (name column is 255 characters).</summary>
        private static string? ValidateDetails(string? name, ExpenseCategory category) =>
            name?.Length > 255 ? "Name cannot be longer than 255 characters"
            : !Enum.IsDefined(category) ? "Invalid category"
            : null;

        private const string BalanceLimitError = "This would take a balance past 99,999,999.99";

        /// <summary>Balance changes an expense makes: every payer is owed what they paid, every share is owed by its user.</summary>
        private static IEnumerable<(int UserId, decimal Change)> Changes(
            IEnumerable<SplitDetailDto> payments, IEnumerable<SplitDetailDto> splits) =>
            payments.Select(p => (p.UserId, p.Amount)).Concat(splits.Select(s => (s.UserId, -s.Amount)));

        /// <summary>
        /// Applies the changes to the group's balances, loading every affected balance in one query. Returns false,
        /// changing nothing, when a balance would go past what its column can store (a 500 from the database
        /// otherwise). Call after locking the group, before changing anything else.
        /// </summary>
        private async Task<bool> TryApplyBalanceChangesAsync(int groupId, IEnumerable<(int UserId, decimal Change)> changes)
        {
            var totals = changes.GroupBy(c => c.UserId).ToDictionary(g => g.Key, g => g.Sum(c => c.Change));
            var userIds = totals.Keys.ToList();
            var balances = await _context.GroupBalances
                .Where(b => b.GroupId == groupId && userIds.Contains(b.UserId))
                .ToDictionaryAsync(b => b.UserId);

            if (totals.Any(t => Math.Abs((balances.GetValueOrDefault(t.Key)?.NetBalance ?? 0) + t.Value) > Helper.MaxAmount))
                return false;

            foreach (var (userId, change) in totals)
            {
                if (!balances.TryGetValue(userId, out var balance))
                {
                    balance = new GroupBalance { GroupId = groupId, UserId = userId, NetBalance = 0 };
                    _context.GroupBalances.Add(balance);
                }
                balance.NetBalance = Helper.Normalize(balance.NetBalance + change);
            }

            return true;
        }

        /// <summary>
        /// Who paid the expense. An expense written by an API older than #187 (an old pod during a rolling deploy,
        /// or after a rollback) has no payer rows: its primary payer paid it all.
        /// </summary>
        private static IEnumerable<ExpensePayer> PayersOf(Expense expense) =>
            expense.Payers.Count > 0
                ? expense.Payers
                : [new ExpensePayer { ExpenseId = expense.ExpenseId, UserId = expense.PaidByUserId, PaidAmount = expense.Amount }];

        /// <summary>Balance changes that undo an expense: every payer gives back what they paid, everyone gets their share back.</summary>
        private static IEnumerable<(int UserId, decimal Change)> Reversal(Expense expense) =>
            expense.ExpenseSplits.Select(s => (s.UserId, s.OwedAmount))
                .Concat(PayersOf(expense).Select(p => (p.UserId, -p.PaidAmount)));

        /// <summary>
        /// People leave a group with a settled balance (#236). Changing or deleting an expense they were part of would
        /// give them a balance again, in a group they can't open. Null when everyone involved is still a member.
        /// </summary>
        private async Task<string?> FormerMembersErrorAsync(Expense expense, HashSet<int> memberIds)
        {
            var former = Reversal(expense).Select(c => c.UserId).Where(id => !memberIds.Contains(id)).Distinct().ToList();
            if (former.Count == 0)
                return null;

            var users = await _context.Users.Where(u => former.Contains(u.UserId)).OrderBy(u => u.UserId).Select(u => new { u.Name, u.Email }).ToListAsync();
            if (users.Any(u => Models.User.IsDeletedEmail(u.Email)))
                return "Someone in this expense has deleted their account, so it can't be changed.";

            var names = users.Select(u => u.Name).ToList();
            return $"{string.Join(", ", names)} {(names.Count == 1 ? "is" : "are")} no longer in this group. Add them back to change this expense.";
        }

        private async Task<HashSet<int>> GetMemberIdsAsync(int groupId)
        {
            return (await _context.GroupMembers
                .Where(gm => gm.GroupId == groupId)
                .Select(gm => gm.UserId)
                .ToListAsync())
                .ToHashSet();
        }
    }
}
