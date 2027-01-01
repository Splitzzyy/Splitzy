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
        /// <c>expenseDateAndNote</c> is the same for <c>expenseDate</c> and <c>note</c> (#286).
        /// </summary>
        [HttpGet("capabilities")]
        public IActionResult Capabilities() => Ok(new { multiplePayers = true, expenseDateAndNote = true });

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

            // $500 must not be saved as €500 when the currency was changed while the form was open
            if (dto.Currency != null && !await _context.Groups.AnyAsync(g => g.GroupId == dto.GroupId && g.Currency == dto.Currency))
                return Conflict(new { success = false, code = "CURRENCY_CHANGED", message = "The currency of this group has changed. Check the amount and try again." });

            if (!memberIds.Contains(dto.PaidByUserId))
                return BadRequest("Payer must be a member");

            if (dto.SplitDetails == null || dto.SplitDetails.Count == 0 || dto.SplitDetails.Any(s => s == null))
                return BadRequest("Split details required");

            if (dto.SplitDetails.Any(s => !memberIds.Contains(s.UserId)))
                return BadRequest("All split users must be group members");

            var note = dto.Note?.Trim();
            var detailsError = ValidateDetails(dto.Name, dto.Category, dto.ExpenseDate, note);
            if (detailsError != null)
                return BadRequest(detailsError);

            var amount = Helper.Normalize(dto.Amount);
            var (splits, error) = ValidateSplits(amount, dto.SplitDetails);
            if (error != null)
                return BadRequest(error);

            var (payments, paymentsError) = ResolvePayments(dto.Payments, dto.PaidByUserId, amount, memberIds);
            if (paymentsError != null)
                return BadRequest(paymentsError);

            if (!await _context.TryApplyBalanceChangesAsync(dto.GroupId, Changes(payments, splits)))
                return BadRequest(Helper.BalanceLimitError);

            var expense = new Expense
            {
                Name = dto.Name,
                Amount = amount,
                GroupId = dto.GroupId,
                PaidByUserId = dto.PaidByUserId,
                UpdatedByUserId = callerId,
                SplitPer = JsonSerializer.Serialize(splits),
                CreatedAt = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified),
                Category = dto.Category,
                ExpenseDate = dto.ExpenseDate,
                Note = string.IsNullOrEmpty(note) ? null : note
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
                ExpenseRef = expense.ExpenseId,
                Details = Snapshot(expense, payments, splits).ToJson(),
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

            if (await _context.FormerMembersErrorAsync("expense", Reversal(expense).Select(c => c.UserId), memberIds) is { } formerError)
                return BadRequest(formerError);

            if (!await _context.TryApplyBalanceChangesAsync(expense.GroupId, Reversal(expense)))
                return BadRequest(Helper.BalanceLimitError);

            // Deleting it clears their ExpenseId. The in-memory test provider can't do it
            if (_context.Database.IsRelational())
                await _context.ActivityLogs
                    .Where(a => a.GroupId == expense.GroupId && a.ExpenseId == expenseId && a.ExpenseRef == null)
                    .ExecuteUpdateAsync(set => set.SetProperty(a => a.ExpenseRef, expenseId));
            var last = Snapshot(expense);
            var involved = Reversal(expense).Select(c => c.UserId).ToList();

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
                ExpenseRef = expenseId,
                Details = last.ToJson(withNote: true),
                Amount = expense.Amount,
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
                DeletedExpenseId = expenseId,
                ExpenseName = expense.Name,
                Amount = expense.Amount
            });

            return Ok(new { message = "Expense deleted successfully" });
        }

        /// <summary>
        /// Brings a deleted expense back as it was, under its old id (#282). Any member of the group may. Does nothing when it
        /// is there already.
        /// </summary>
        [HttpPost("{expenseId:int}/restore")]
        [Idempotent]
        public async Task<IActionResult> RestoreExpense(int expenseId)
        {
            var userId = HttpContext.GetCurrentUserId();
            var (groupId, refusal) = await FindReadableAsync(expenseId, orDeleted: true);
            if (refusal != null)
                return refusal;

            using var tx = await _context.Database.BeginTransactionAsync();
            await _context.LockGroupAsync(groupId!.Value);

            var memberIds = await GetMemberIdsAsync(groupId.Value);
            if (!memberIds.Contains(userId))
                return Forbid();

            if (await _context.Expenses.AnyAsync(e => e.ExpenseId == expenseId))
                return Ok(new { message = "The expense is already there", expenseId, restored = false });

            if (await FindDeletedAsync(groupId.Value, expenseId) is not { } state)
                return ExpenseNotFound();

            List<SplitDetailDto> splits = [.. state.Order.Select(id => new SplitDetailDto { UserId = id, Amount = state.Shares[id] })];
            List<SplitDetailDto> payments = [.. state.Payers.Select(p => new SplitDetailDto { UserId = p.Key, Amount = p.Value })];
            var changes = Changes(payments, splits).ToList();

            if (await _context.FormerMembersErrorAsync("expense", changes.Select(c => c.UserId), memberIds) is { } formerError)
                return BadRequest(formerError);

            if (!await _context.TryApplyBalanceChangesAsync(groupId.Value, changes))
                return BadRequest(Helper.BalanceLimitError);

            var expense = new Expense
            {
                ExpenseId = expenseId,
                Name = state.Name,
                Amount = state.Amount,
                GroupId = groupId.Value,
                PaidByUserId = state.PaidBy,
                UpdatedByUserId = userId,
                SplitPer = JsonSerializer.Serialize(splits),
                CreatedAt = state.Date,
                Category = state.Category,
                ExpenseDate = state.ExpenseDate,
                Note = state.Note
            };
            _context.Expenses.Add(expense);
            // Old expenses can have an amount of 0, and expense_payers takes only more than that
            AddSplitAndPayerRows(expenseId, splits, payments.Where(p => p.Amount > 0));

            _context.ActivityLogs.Add(new ActivityLog
            {
                GroupId = groupId.Value,
                UserId = userId,
                ActionType = "RestoreExpense",
                Description = state.Name,
                ExpenseId = expenseId,
                ExpenseRef = expenseId,
                Details = Snapshot(expense, payments, splits).ToJson(),
                Amount = state.Amount,
                CreatedAt = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified)
            });

            await _context.SaveChangesAsync();
            // Activity shows an expense and hides its AddExpense log, which it knows by this. Only now: it refers to the expense
            // The deletion kept the note until now. Somebody may remove it from the expense, and then it should be gone
            await _context.Database.ExecuteSqlInterpolatedAsync($@"
                UPDATE activity_log SET expense_id = {expenseId}, details = details - 'note'
                WHERE group_id = {groupId} AND expense_ref = {expenseId} AND expense_id IS NULL");
            await tx.CommitAsync();

            await _push.NotifyAsync(new PushEvent
            {
                Type = PushEventType.ExpenseUpdated,
                ActorUserId = userId,
                RecipientUserIds = changes.Select(c => c.UserId).ToList(),
                GroupId = groupId,
                ExpenseId = expenseId,
                Restored = true,
                ExpenseName = state.Name,
                Amount = state.Amount
            });

            return Ok(new { message = "Expense restored", expenseId, restored = true });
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

            if (await _context.FormerMembersErrorAsync("expense", Reversal(expense).Select(c => c.UserId), memberIds) is { } formerError)
                return BadRequest(formerError);

            if (dto.Payments == null && expense.Payers.Count > 1)
                return Conflict("This expense has several payers. Send payments to change it.");

            if (dto.SplitDetails == null || dto.SplitDetails.Count == 0 || dto.SplitDetails.Any(s => s == null))
                return BadRequest("Split details required");

            if (!memberIds.Contains(dto.PaidByUserId) || dto.SplitDetails.Any(s => !memberIds.Contains(s.UserId)))
                return BadRequest("Payer and all split users must be group members");

            var note = dto.Note?.Trim();
            var detailsError = ValidateDetails(dto.Name, dto.Category, dto.ExpenseDate, note);
            if (detailsError != null)
                return BadRequest(detailsError);

            var amount = Helper.Normalize(dto.Amount);
            var (splits, error) = ValidateSplits(amount, dto.SplitDetails);
            if (error != null)
                return BadRequest(error);

            var (payments, paymentsError) = ResolvePayments(dto.Payments, dto.PaidByUserId, amount, memberIds);
            if (paymentsError != null)
                return BadRequest(paymentsError);

            if (!await _context.TryApplyBalanceChangesAsync(expense.GroupId, Reversal(expense).Concat(Changes(payments, splits))))
                return BadRequest(Helper.BalanceLimitError);

            // Everyone involved before or after the change hears about it, including people taken off the expense
            var involved = expense.ExpenseSplits.Select(s => s.UserId)
                .Concat(PayersOf(expense).Select(p => p.UserId))
                .Concat(splits.Select(s => s.UserId))
                .Concat(payments.Select(p => p.UserId))
                .ToList();

            var before = Snapshot(expense);
            await KeepHowItWasAddedAsync(expense, before);

            expense.Name = dto.Name;
            expense.Amount = amount;
            expense.PaidByUserId = dto.PaidByUserId;
            expense.SplitPer = JsonSerializer.Serialize(splits);
            expense.Category = dto.Category;
            expense.ExpenseDate = dto.ExpenseDate ?? expense.ExpenseDate;
            if (note != null)
                expense.Note = note.Length == 0 ? null : note;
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
                ExpenseRef = expense.ExpenseId,
                Details = Snapshot(expense, payments, splits).After(before).ToJson(),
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
            var (_, refusal) = await FindReadableAsync(expenseId);
            if (refusal != null)
                return refusal;

            var expense = await _context.Expenses
                .AsNoTracking()
                .Include(e => e.Group)
                .Include(e => e.ExpenseSplits)
                .Include(e => e.Payers)
                .FirstOrDefaultAsync(e => e.ExpenseId == expenseId);

            if (expense == null) // deleted meanwhile
                return ExpenseNotFound();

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
                Currency = expense.Group.Currency,
                CreatedAt = expense.CreatedAt,
                ExpenseDate = Expense.DayOf(expense.ExpenseDate, expense.CreatedAt),
                Note = expense.Note,
                AddedBy = addedBy
            };

            return Ok(new
            {
                Success = true,
                Message = "Expense details fetched successfully",
                Data = response
            });
        }

        /// <summary>
        /// A deleted expense as it was at the end (#282), in the shape of <see cref="GetExpenseDetails"/>, which answers 404
        /// for it as before. 404 also when that isn't known: deleted before #281.
        /// </summary>
        [HttpGet("{expenseId:int}/deleted")]
        public async Task<IActionResult> GetDeletedExpense(int expenseId)
        {
            var callerId = HttpContext.GetCurrentUserId();
            var last = await _context.ActivityLogs
                .Where(a => a.ExpenseRef == expenseId && !_context.Expenses.Any(e => e.ExpenseId == expenseId))
                .OrderByDescending(a => a.Id)
                .Select(a => new { a.CreatedAt, By = new PaidByDto { UserId = a.UserId, UserName = a.User.Name }, a.GroupId, GroupName = a.Group.Name, a.Group.Currency,
                    Details = a.ActionType == "DeleteExpense" ? a.Details : null })
                .FirstOrDefaultAsync();

            if (last == null || !await IsMemberAsync(last.GroupId, callerId) || ExpenseSnapshot.Read(last.Details) is not { } state)
                return ExpenseNotFound();

            var addedBy = await _context.ActivityLogs
                .Where(a => a.GroupId == last.GroupId && a.ExpenseRef == expenseId && a.ActionType == "AddExpense")
                .OrderBy(a => a.Id)
                .Select(a => new PaidByDto { UserId = a.UserId, UserName = a.User.Name })
                .FirstOrDefaultAsync();

            var userIds = PeopleIn(state).Append(state.PaidBy).Distinct().ToList();
            var names = await _context.Users
                .Where(u => userIds.Contains(u.UserId))
                .Select(u => new { u.UserId, u.Name })
                .ToDictionaryAsync(u => u.UserId, u => u.Name);
            ExpenseSplitDto Part(int id, decimal amount) => new() { UserId = id, UserName = names.GetValueOrDefault(id), Amount = amount };

            return Ok(new
            {
                Success = true,
                Message = "Deleted expense fetched successfully",
                Data = new DeletedExpenseResponseDto
                {
                    ExpenseId = expenseId,
                    Name = state.Name,
                    Amount = state.Amount,
                    Category = state.Category,
                    PaidBy = new PaidByDto { UserId = state.PaidBy, UserName = names.GetValueOrDefault(state.PaidBy) },
                    Splits = [.. state.Order.Select(id => Part(id, state.Shares[id]))],
                    Payments = [.. state.Payers.OrderBy(p => p.Key).Select(p => Part(p.Key, p.Value))],
                    GroupId = last.GroupId,
                    GroupName = last.GroupName,
                    Currency = last.Currency,
                    CreatedAt = state.Date,
                    ExpenseDate = Expense.DayOf(state.ExpenseDate, state.Date),
                    Note = state.Note,
                    AddedBy = addedBy,
                    DeletedAt = last.CreatedAt,
                    DeletedBy = last.By
                }
            });
        }

        /// <summary>
        /// The state to restore. Only when the last thing known about the expense is its deletion: one that an older API
        /// deleted again after a restore has left no values, and the ones before are outdated.
        /// </summary>
        private async Task<ExpenseSnapshot?> FindDeletedAsync(int groupId, int expenseId)
        {
            var last = await _context.ActivityLogs
                .Where(a => a.GroupId == groupId && a.ExpenseRef == expenseId)
                .OrderByDescending(a => a.Id)
                .Select(a => new { a.ActionType, a.Details })
                .FirstOrDefaultAsync();
            return last?.ActionType == "DeleteExpense" ? ExpenseSnapshot.Read(last.Details) : null;
        }

        private const int HistoryPage = 20;

        /// <summary>
        /// What happened to an expense (#281), newest first, 20 events at a time. Events from before their values were stored
        /// have only who, when, name and total: <c>details</c> and <c>changes</c> are null.
        /// </summary>
        /// <param name="expenseId">The expense.</param>
        /// <param name="before">The id of the last event of the page before.</param>
        [HttpGet("{expenseId:int}/history")]
        public async Task<IActionResult> GetExpenseHistory(int expenseId, [FromQuery] int? before = null)
        {
            var (groupId, refusal) = await FindReadableAsync(expenseId, orDeleted: true);
            if (refusal != null)
                return refusal;

            var logs = await _context.ActivityLogs
                .Where(a => a.GroupId == groupId && (a.ExpenseRef == expenseId || a.ExpenseId == expenseId) && (before == null || a.Id < before))
                .OrderByDescending(a => a.Id)
                .Take(HistoryPage + 1)
                .Select(a => new { a.Id, a.UserId, a.ActionType, a.Description, a.Amount, a.CreatedAt, a.Details })
                .ToListAsync();
            var events = logs.Take(HistoryPage).Select(log => (Log: log, Snapshot: ExpenseSnapshot.Read(log.Details))).ToList();

            // Also of people who have left the group
            var userIds = events.Select(e => e.Log.UserId)
                .Concat(events.Where(e => e.Snapshot != null).SelectMany(e => PeopleIn(e.Snapshot!)))
                .Distinct()
                .ToList();
            var names = userIds.Count == 0 ? [] : await _context.Users
                .Where(u => userIds.Contains(u.UserId))
                .Select(u => new { u.UserId, u.Name })
                .ToDictionaryAsync(u => u.UserId, u => u.Name);

            PaidByDto Person(int id) => new() { UserId = id, UserName = names.GetValueOrDefault(id) };
            ExpenseSplitDto Part(int id, decimal amount) => new() { UserId = id, UserName = names.GetValueOrDefault(id), Amount = amount };
            object[] Parts(Dictionary<int, decimal?[]>? changed) => [.. (changed ?? []).OrderBy(c => c.Key)
                .Select(c => new { UserId = c.Key, UserName = names.GetValueOrDefault(c.Key), From = c.Value[0], To = c.Value[1] })];

            return Ok(new
            {
                Events = events.Select(e => new
                {
                    e.Log.Id,
                    Type = e.Log.ActionType switch { "AddExpense" => "added", "UpdateExpense" => "updated", "DeleteExpense" => "deleted", "RestoreExpense" => "restored", _ => e.Log.ActionType.ToLower() },
                    User = Person(e.Log.UserId),
                    e.Log.CreatedAt,
                    Name = e.Log.Description,
                    e.Log.Amount,
                    Details = e.Snapshot is not { } state ? null : new
                    {
                        state.Category,
                        Payers = state.Payers.OrderBy(p => p.Key).Select(p => Part(p.Key, p.Value)),
                        Shares = state.Order.Select(id => Part(id, state.Shares[id]))
                    },
                    Changes = e.Snapshot?.Changes is not { } changes ? null : new
                    {
                        Name = FromTo(changes.Name),
                        Amount = FromTo(changes.Amount),
                        Category = FromTo(changes.Category),
                        PaidBy = changes.PaidBy is [var from, var to] ? new { From = Person(from), To = Person(to) } : null,
                        Payers = Parts(changes.Payers),
                        Shares = Parts(changes.Shares),
                        ExpenseDate = FromTo(changes.ExpenseDate),
                        changes.Note
                    }
                }),
                More = logs.Count > HistoryPage
            });
        }

        private static object? FromTo<T>(T[]? pair) => pair == null ? null : new { From = pair[0], To = pair[1] };

        private static IEnumerable<int> PeopleIn(ExpenseSnapshot state) =>
            state.Payers.Keys.Concat(state.Shares.Keys).Concat(state.Changes?.PaidBy ?? [])
                .Concat(state.Changes?.Payers?.Keys.AsEnumerable() ?? []).Concat(state.Changes?.Shares?.Keys.AsEnumerable() ?? []);

        private static ExpenseSnapshot Snapshot(Expense expense) =>
            ExpenseSnapshot.Of(expense, PayersOf(expense).Select(p => (p.UserId, p.PaidAmount)), expense.ExpenseSplits.OrderBy(s => s.Id).Select(s => (s.UserId, s.OwedAmount)));

        /// <summary>With new payers and shares that the expense doesn't have yet.</summary>
        private static ExpenseSnapshot Snapshot(Expense expense, IEnumerable<SplitDetailDto> payments, IEnumerable<SplitDetailDto> splits) =>
            ExpenseSnapshot.Of(expense, payments.Select(p => (p.UserId, p.Amount)), splits.Select(s => (s.UserId, s.Amount)));

        /// <summary>
        /// From this day on every edit is known to have left a log. A version from before 2026-01-05 could save an edit without
        /// one; the oldest deployment on record, of 2026-12-12, already has the fix.
        /// </summary>
        private static readonly DateTime EveryEditIsLogged = new(2026, 12, 13);

        /// <summary>
        /// The first edit of an expense added before #281 also stores how it was added, which is how it is until now. Only when
        /// that is certain: missing details are fine, wrong ones aren't.
        /// </summary>
        private async Task KeepHowItWasAddedAsync(Expense expense, ExpenseSnapshot now)
        {
            var added = await _context.ActivityLogs.FirstOrDefaultAsync(a =>
                a.GroupId == expense.GroupId && a.ExpenseId == expense.ExpenseId && a.ActionType == "AddExpense" && a.Details == null
                && a.CreatedAt >= EveryEditIsLogged && a.Description == expense.Name && a.Amount == expense.Amount
                && !_context.ActivityLogs.Any(u => u.ExpenseId == expense.ExpenseId && u.ActionType == "UpdateExpense"));
            if (added != null)
                added.Details = now.ToJson();
        }

        private NotFoundObjectResult ExpenseNotFound() => NotFound(new ApiResponse<object> { Success = false, Message = "Expense not found" });

        /// <summary>
        /// The expense's group, or why the caller may not see it. With <paramref name="orDeleted"/> also of a deleted one (#282),
        /// but for outsiders it is as if it had never been there. The group is found by the expense alone: together with the
        /// caller's groups, the database may read all logs of a large group.
        /// </summary>
        private async Task<(int? GroupId, IActionResult? Refusal)> FindReadableAsync(int expenseId, bool orDeleted = false)
        {
            var callerId = HttpContext.GetCurrentUserId();
            var groupId = await _context.Expenses.Where(e => e.ExpenseId == expenseId).Select(e => (int?)e.GroupId).FirstOrDefaultAsync();
            var deleted = groupId == null && orDeleted;
            if (deleted)
                groupId = await _context.ActivityLogs.Where(a => a.ExpenseRef == expenseId).Select(a => (int?)a.GroupId).FirstOrDefaultAsync();
            if (groupId == null)
                return (null, ExpenseNotFound());

            return await IsMemberAsync(groupId.Value, callerId) ? (groupId, null) : (null, deleted ? ExpenseNotFound() : Forbid());
        }

        private Task<bool> IsMemberAsync(int groupId, int userId) => _context.GroupMembers.AnyAsync(gm => gm.GroupId == groupId && gm.UserId == userId);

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

            if (requested.Any(s => s.Amount > Helper.MaxAmount)) // before the sum, which could overflow
                return ([], "Split amounts cannot be more than 99,999,999.99");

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

        private static readonly DateOnly FirstExpenseDate = new(2000, 1, 1);

        /// <summary>
        /// Rejects values the database cannot store (name column is 255 characters), and dates that are typing mistakes. Today is
        /// that of UTC+14, where the day starts first, so that nobody is refused their own.
        /// </summary>
        private static string? ValidateDetails(string? name, ExpenseCategory category, DateOnly? date, string? note) =>
            name?.Length > 255 ? "Name cannot be longer than 255 characters"
            : !Enum.IsDefined(category) ? "Invalid category"
            : date < FirstExpenseDate ? "The date cannot be before 2000"
            : date > DateOnly.FromDateTime(DateTime.UtcNow.AddHours(14)) ? "The date cannot be in the future"
            : note?.Length > Expense.MaxNoteLength ? $"The note cannot be longer than {Expense.MaxNoteLength} characters"
            : note?.Contains('\0') == true ? "Invalid note"
            : null;

        /// <summary>Balance changes an expense makes: every payer is owed what they paid, every share is owed by its user.</summary>
        private static IEnumerable<(int UserId, decimal Change)> Changes(
            IEnumerable<SplitDetailDto> payments, IEnumerable<SplitDetailDto> splits) =>
            payments.Select(p => (p.UserId, p.Amount)).Concat(splits.Select(s => (s.UserId, -s.Amount)));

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
