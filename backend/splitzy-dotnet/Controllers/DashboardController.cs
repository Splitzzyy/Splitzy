using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using splitzy_dotnet.DTO;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Models;
using splitzy_dotnet.Services.Interfaces;
using splitzy_dotnet.Services.Push;
using System.Globalization;

namespace splitzy_dotnet.Controllers
{
    [Authorize]
    [EnableRateLimiting("per-user")]
    [ApiController]
    [Route("api/[controller]")]
    public class DashboardController : ControllerBase
    {
        private readonly SplitzyContext _context;
        private readonly IMessageProducer _messageProducer;
        private readonly ILogger<DashboardController> _logger;
        private readonly IPushNotifier _push;
        private readonly IConfiguration? _configuration;

        public DashboardController(SplitzyContext context, IMessageProducer messageProducer, ILogger<DashboardController> logger,
            IPushNotifier? push = null, IConfiguration? configuration = null)
        {
            _configuration = configuration;
            _context = context;
            _messageProducer = messageProducer;
            _logger = logger;
            _push = push ?? NoPushNotifier.Instance;
        }

        /// <summary>
        /// Retrieves dashboard data for a specific user.
        /// </summary>
        [HttpGet("dashboard")]
        public async Task<ActionResult<UserDTO>> GetDashboard()
        {
            int userId = HttpContext.GetCurrentUserId();

            var user = await _context.Users
                .AsNoTracking()
                .FirstOrDefaultAsync(u => u.UserId == userId);

            if (user == null)
                return NotFound("User not found");

            // Get user's group memberships
            var groupMemberships = await _context.GroupMembers
                .Where(gm => gm.UserId == userId)
                .Select(gm => new { gm.GroupId, GroupName = gm.Group.Name, gm.Group.Currency, gm.JoinedAt, MembersCount = gm.Group.GroupMembers.Count })
                .ToListAsync();

            var userGroupIds = groupMemberships.Select(gm => gm.GroupId).ToList();

            // Only load balances for groups this user is in
            var allGroupBalances = await _context.GroupBalances
                .AsNoTracking()
                .Where(b => userGroupIds.Contains(b.GroupId))
                .ToListAsync();

            // Only load users relevant to these groups
            var relevantUserIds = allGroupBalances.Select(b => b.UserId).Distinct().ToList();
            var users = await _context.Users
                .AsNoTracking()
                .Where(u => relevantUserIds.Contains(u.UserId))
                .ToDictionaryAsync(u => u.UserId, u => u.Name);

            var groups = groupMemberships.ToDictionary(gm => gm.GroupId);

            // Of the groups in one currency: amounts in different ones are never added up
            CurrencyBalances BalancesIn(string currency)
            {
                var balances = allGroupBalances.Where(b => groups[b.GroupId].Currency == currency).ToList();
                var result = new CurrencyBalances
                {
                    Currency = currency,
                    TotalBalance = balances.Where(b => b.UserId == userId).Sum(b => b.NetBalance)
                };

                foreach (var debts in ExpenseSimplifier.DebtsWithEachPerson(userId, balances).GroupBy(d => d.PersonId))
                {
                    var net = debts.Sum(d => d.Amount);
                    if (net == 0)
                        continue;

                    (net > 0 ? result.OwedFrom : result.OweTo).Add(new PersonAmount
                    {
                        Id = debts.Key,
                        Name = users[debts.Key],
                        Amount = Math.Abs(net),
                        Groups = debts.Select(d => new GroupAmount { GroupId = d.GroupId, GroupName = groups[d.GroupId].GroupName, Amount = d.Amount }).ToList()
                    });
                }

                // From the netted person lists so numbers are consistent with breakdowns
                result.YouAreOwed = result.OwedFrom.Sum(p => p.Amount);
                result.YouOwe = result.OweTo.Sum(p => p.Amount);
                return result;
            }

            var currencies = Currency.All.Where(c => groupMemberships.Any(gm => gm.Currency == c)).Select(BalancesIn).ToList();
            var inr = currencies.FirstOrDefault(c => c.Currency == Currency.Default) ?? new CurrencyBalances();

            var myBalanceIn = allGroupBalances.Where(b => b.UserId == userId).ToDictionary(b => b.GroupId, b => b.NetBalance);

            var allowed = Currency.Allowed(_configuration);
            var latest = groupMemberships.OrderByDescending(gm => gm.JoinedAt).ThenByDescending(gm => gm.GroupId).FirstOrDefault()?.Currency;

            var groupWiseSummary = groupMemberships
                .Select(gm => new GroupSummary
                {
                    GroupId = gm.GroupId,
                    GroupName = gm.GroupName,
                    Currency = gm.Currency,
                    NetBalance = myBalanceIn.GetValueOrDefault(gm.GroupId),
                    MembersCount = gm.MembersCount
                })
                .OrderBy(g => g.NetBalance == 0) // what is still to settle comes first
                .ThenBy(g => g.GroupId)
                .ToList();

            return Ok(new UserDTO
            {
                UserId = user.UserId,
                UserName = user.Name,
                TotalBalance = inr.TotalBalance,
                YouOwe = inr.YouOwe,
                YouAreOwed = inr.YouAreOwed,
                OweTo = inr.OweTo,
                OwedFrom = inr.OwedFrom,
                GroupWiseSummary = groupWiseSummary,
                Currencies = currencies,
                NewGroupCurrencies = allowed,
                NewGroupCurrency = latest != null && allowed.Contains(latest) ? latest : Currency.Default
            });
        }

        /// <summary>
        /// Gets recent activity (expenses, payments and logs) for a specific user, newest first. If there is more, the last
        /// row has the cursor for it in `next`.
        /// </summary>
        /// <param name="limit">Number of rows, 1 to 50; values out of range are clamped.</param>
        /// <param name="before">The `next` of an earlier answer: only the rows after that one in the list. 400 for anything else.</param>
        /// <returns>List of recent activities</returns>
        [HttpGet("recent")]
        [ProducesResponseType(typeof(List<RecentActivityDTO>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(string), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(string), StatusCodes.Status500InternalServerError)]
        public async Task<IActionResult> GetRecentActivity([FromQuery] int? limit = null, [FromQuery] string? before = null)
        {
            int userId = HttpContext.GetCurrentUserId();
            // The newest rows of each kind are enough for the newest rows of all
            var rows = Math.Clamp(limit ?? 10, 1, 50);

            // Not only before != null: that is also the value of "before=", and of two of them only the first one is
            var older = before != null || Request.Query.ContainsKey("before");
            var after = Request.Query["before"].Count > 1 ? null : FeedPosition.Parse(before);
            if (older && after == null)
                return BadRequest("Invalid cursor");
            var (time, lastExpense, lastLog, lastPayment) = after is { } place
                ? (place.Time, place.LastId(FeedPosition.Expense), place.LastId(FeedPosition.Log), place.LastId(FeedPosition.Payment)) : default;

            try
            {
                var since = Group.RestorableSince();
                var memberships = await _context.GroupMembers
                    .IgnoreQueryFilters()
                    .Where(gm => gm.UserId == userId && (gm.Group.DeletedAt == null || gm.Group.DeletedAt > since))
                    .Select(gm => new { gm.GroupId, Deleted = gm.Group.DeletedAt != null })
                    .ToListAsync();

                if (memberships.Count == 0)
                    return Ok(new List<RecentActivityDTO>());

                var groupIds = memberships.Where(m => !m.Deleted).Select(m => m.GroupId).ToList();
                // Of a deleted group only who deleted it, the last time
                var deletedIds = memberships.Where(m => m.Deleted).Select(m => m.GroupId).ToList();
                var deletions = deletedIds.Count == 0 ? [] : await _context.ActivityLogs
                    .Where(a => deletedIds.Contains(a.GroupId) && a.ActionType == "DeleteGroup")
                    .GroupBy(a => a.GroupId)
                    .Select(logsOfGroup => logsOfGroup.Max(a => a.Id))
                    .ToListAsync();

                var me = userId.ToString(CultureInfo.InvariantCulture);

                // Only the columns the feed shows: no tracked entities, no user rows
                var expenses = await _context.Expenses
                    .Where(e => groupIds.Contains(e.GroupId))
                    .Where(e => (!older || (e.CreatedAt ?? DateTime.MinValue) < time
                        || ((e.CreatedAt ?? DateTime.MinValue) == time && e.ExpenseId <= lastExpense)))
                    .OrderByDescending(e => e.CreatedAt ?? DateTime.MinValue).ThenByDescending(e => e.ExpenseId)
                    .Take(rows + 1) // one more of each kind, to know whether there is more
                    .Select(e => new
                    {
                        e.ExpenseId,
                        e.GroupId,
                        e.PaidByUserId,
                        e.Amount,
                        e.Name,
                        e.CreatedAt,
                        e.Category,
                        GroupName = e.Group.Name,
                        e.Group.Currency,
                        PayerName = e.PaidByUser.Name,
                        UserSplit = e.ExpenseSplits.Where(s => s.UserId == userId).Select(s => (decimal?)s.OwedAmount).FirstOrDefault(),
                        UserPaid = e.Payers.Where(p => p.UserId == userId).Select(p => (decimal?)p.PaidAmount).FirstOrDefault(),
                        // One, or none when it was never edited. A list, because EF would number the logs of every expense there is to find the first of each.
                        // Not by group too: the database could read all logs of a large group for every expense, and they are in its group anyway
                        Added = e.ActivityLogs
                            .Where(a => a.ActionType == "AddExpense"
                                && e.ActivityLogs.Any(u => u.ActionType == "UpdateExpense"))
                            .Select(a => new
                            {
                                a.Id,
                                a.Description,
                                a.Amount,
                                Version = SplitzyContext.JsonText(a.Details, "v"),
                                Category = SplitzyContext.JsonText(a.Details, "category"),
                                PaidBy = SplitzyContext.JsonText(a.Details, "paidBy"),
                                Share = SplitzyContext.JsonText(a.Details, "shares", me),
                                Paid = SplitzyContext.JsonText(a.Details, "payers", me)
                            })
                            .ToList()
                    })
                    .ToListAsync();

                var activities = new List<RecentActivityDTO>();

                // Rows that need the name of someone, known by id: filled in below, for all of them at once
                var naming = new List<(IEnumerable<int> Ids, Action<Dictionary<int, string>> Fill)>();
                string NameOf(int id, Dictionary<int, string> names) => id == userId ? "You" : names.GetValueOrDefault(id) ?? "Someone";

                foreach (var expense in expenses)
                {
                    var payerName = expense.PayerName ?? "Someone";

                    var userSplit = expense.UserSplit ?? 0;

                    // What the caller paid (any of several payers) minus their share
                    var impactAmount = (expense.UserPaid ?? 0) - userSplit;

                    activities.Add(new RecentActivityDTO
                    {
                        Actor = expense.PaidByUserId == userId ? "You" : payerName,
                        Action = "added",
                        ExpenseName = expense.Name,
                        GroupName = expense.GroupName ?? "",
                        Currency = expense.Currency,
                        CreatedAt = expense.CreatedAt ?? DateTime.MinValue,
                        Impact = new ActivityImpact
                        {
                            Type = impactAmount >= 0 ? "get_back" : "owe",
                            Amount = Math.Abs(impactAmount)
                        },
                        GroupId = expense.GroupId,
                        ExpenseId = expense.ExpenseId,
                        Category = (int)expense.Category,
                        YourShare = userSplit
                    });

                    if (expense.Added.MinBy(a => a.Id) is not { } added)
                        continue;

                    var original = activities[^1].Original = new OriginalExpense { Name = added.Description ?? "", Amount = added.Amount };
                    if (added.Version != ExpenseSnapshot.CurrentVersion || !int.TryParse(added.Category, out var category) || !int.TryParse(added.PaidBy, out var paidBy))
                        continue;

                    var share = Amount(added.Share);
                    var lent = Amount(added.Paid) - share;
                    original.Category = category;
                    original.YourShare = share;
                    original.Impact = new ActivityImpact { Type = lent >= 0 ? "get_back" : "owe", Amount = Math.Abs(lent) };
                    naming.Add(([paidBy], names => original.PaidBy = NameOf(paidBy, names)));
                }

                // Expenses and payments have rows of their own. Every AddExpense log is written with its ExpenseId, and the
                // id is cleared only when the expense is deleted (ON DELETE SET NULL), so a log without one is kept.
                var logs = await _context.ActivityLogs
                    .IgnoreQueryFilters()
                    .Where(a => groupIds.Contains(a.GroupId) && a.ActionType != "SettleUp"
                            && !(a.ActionType == "AddExpense" && a.ExpenseId != null)
                        || deletions.Contains(a.Id))
                    .Where(a => (!older || (a.CreatedAt ?? DateTime.MinValue) < time
                        || ((a.CreatedAt ?? DateTime.MinValue) == time && a.Id <= lastLog)))
                    .OrderByDescending(a => a.CreatedAt ?? DateTime.MinValue).ThenByDescending(a => a.Id)
                    .Take(rows + 1)
                    .Select(a => new
                    {
                        a.Id,
                        a.GroupId,
                        a.ExpenseId,
                        // Any of its deletions opens it, as long as the last thing known about it is a deletion with its values.
                        // Not by group too, as above
                        DeletedExpenseId = a.ActionType == "DeleteExpense" && a.ExpenseId == null && a.ExpenseRef != null
                            && _context.ActivityLogs
                                .Where(l => l.ExpenseRef == a.ExpenseRef)
                                .OrderByDescending(l => l.Id)
                                .Select(l => l.ActionType == "DeleteExpense" ? SplitzyContext.JsonText(l.Details, "v") : null)
                                .FirstOrDefault() == ExpenseSnapshot.CurrentVersion ? a.ExpenseRef : null,
                        a.UserId,
                        a.ActionType,
                        a.Description,
                        a.CreatedAt,
                        a.Amount,
                        GroupName = a.Group.Name,
                        a.Group.Currency,
                        a.Group.DeletedAt,
                        a.Group.CreatedByUserId,
                        UserName = a.User.Name,
                        Changes = a.ActionType == "UpdateExpense" ? SplitzyContext.JsonText(a.Details, "changes") : null,
                        Version = a.ActionType == "UpdateExpense" ? SplitzyContext.JsonText(a.Details, "v") : null,
                        Category = (ExpenseCategory?)a.Expense!.Category,
                        UserSplit = a.Expense.ExpenseSplits.Where(s => s.UserId == userId).Select(s => (decimal?)s.OwedAmount).FirstOrDefault()
                    })
                    .ToListAsync();

                foreach (var log in logs)
                {
                    var groupName = log.GroupName ?? "";

                    string actorName = log.UserId == userId
                        ? "You"
                        : log.UserName ?? "Someone";

                    activities.Add(new RecentActivityDTO
                    {
                        Actor = actorName,
                        Action = log.ActionType switch
                        {
                            "AddExpense" => "added",
                            "UpdateExpense" => "updated",
                            "DeleteExpense" => "deleted",
                            "RestoreExpense" => "restored",
                            // Shown as: Bob joined "via link" in "Trip"; Ann removed "Bob" in "Trip"
                            "JoinGroup" => "joined",
                            "LeaveGroup" => "left",
                            "RemoveMember" => "removed",
                            // Ann removed "a payment of ₹1,500.00"
                            "UndoSettleUp" => "removed",
                            "RenameGroup" => "renamed",
                            // Ann deleted "Goa trip"
                            "DeleteGroup" => "deleted",
                            "RestoreGroup" => "restored",
                            // Ann updated "the currency from INR to USD"
                            "ChangeCurrency" => "updated",
                            _ => log.ActionType.ToLower()
                        },
                        ExpenseName = log.ActionType == "UndoSettleUp" ? $"a payment of {Currency.Symbol(log.Currency)}{(log.Amount ?? 0).ToString("N2", log.Currency == Currency.Default ? IndianNumbers : CultureInfo.InvariantCulture)}"
                            : log.Description ?? "",
                        GroupName = groupName,
                        Currency = log.Currency,
                        CreatedAt = log.CreatedAt,
                        Impact = new ActivityImpact
                        {
                            Type = "info",
                            Amount = log.Amount ?? 0
                        },
                        GroupId = log.DeletedAt == null ? log.GroupId : null,
                        DeletedGroupId = log.DeletedAt == null ? null : log.GroupId,
                        RestoreUntil = new Group { CreatedByUserId = log.CreatedByUserId }.CanBeDeletedBy(userId) ? log.DeletedAt + Group.DeletedRetention : null,
                        // Null once the expense is deleted (activity_log.expense_id is ON DELETE SET NULL)
                        ExpenseId = log.ExpenseId,
                        DeletedExpenseId = log.DeletedExpenseId,
                        Category = (int?)log.Category,
                        YourShare = log.ExpenseId == null ? null : log.UserSplit ?? 0,
                        LogId = log.Id,
                        LogType = log.ActionType
                    });

                    var row = activities[^1];
                    if (log.ActionType == "RemoveMember" && ActivityLog.RemovedUserId(log.Description) is int removedId)
                        naming.Add(([removedId], names => row.ExpenseName = names.GetValueOrDefault(removedId) ?? row.ExpenseName));
                    else if (log.Version == ExpenseSnapshot.CurrentVersion && ExpenseSnapshot.ReadChanges(log.Changes) is { } changes)
                        naming.Add(Summarize(row, changes, userId, NameOf));
                }

                var userIds = naming.SelectMany(n => n.Ids).Distinct().ToList();
                var found = userIds.Count == 0 ? [] : await _context.Users
                    .Where(u => userIds.Contains(u.UserId))
                    .Select(u => new { u.UserId, u.Name })
                    .ToDictionaryAsync(u => u.UserId, u => u.Name);
                foreach (var (_, fill) in naming)
                    fill(found);

                // From the settlements, not from their SettleUp logs: those don't say who was paid
                var payments = await _context.Settlements
                    .Where(s => groupIds.Contains(s.GroupId))
                    .Where(s => (!older || (s.CreatedAt ?? DateTime.MinValue) < time
                        || ((s.CreatedAt ?? DateTime.MinValue) == time && s.Id <= lastPayment)))
                    .OrderByDescending(s => s.CreatedAt ?? DateTime.MinValue).ThenByDescending(s => s.Id)
                    .Take(rows + 1)
                    .Select(s => new
                    {
                        s.Id,
                        s.GroupId,
                        s.PaidBy,
                        s.PaidTo,
                        s.Amount,
                        s.CreatedAt,
                        GroupName = s.Group.Name,
                        s.Group.Currency,
                        PaidByName = s.PaidByNavigation.Name,
                        PaidToName = s.PaidToNavigation.Name,
                        s.RecordedBy,
                        RecordedByName = s.RecordedByNavigation!.Name
                    })
                    .ToListAsync();

                activities.AddRange(payments.Select(p => new RecentActivityDTO
                {
                    Actor = p.PaidBy == userId ? "You" : p.PaidByName,
                    Action = "settleup",
                    // The text installed apps show: "Paid 1500", without the zeros of the stored 1500.00
                    ExpenseName = $"Paid {p.Amount.ToString("0.##", CultureInfo.InvariantCulture)}",
                    GroupName = p.GroupName,
                    Currency = p.Currency,
                    CreatedAt = p.CreatedAt,
                    Impact = new ActivityImpact { Type = "info", Amount = p.Amount },
                    GroupId = p.GroupId,
                    SettlementId = p.Id,
                    PaidToName = p.PaidTo == userId ? "You" : p.PaidToName,
                    RecordedByName = p.RecordedBy == userId ? "You" : p.RecordedByName
                }));

                var sortedActivities = activities
                    .Select(row => (Row: row, Place: FeedPosition.Of(row)))
                    .OrderByDescending(a => a.Place.Time).ThenBy(a => a.Place.Kind).ThenByDescending(a => a.Place.Id)
                    .Take(rows)
                    .ToList();
                if (activities.Count > rows)
                    sortedActivities[^1].Row.Next = sortedActivities[^1].Place.ToString();

                return Ok(sortedActivities.Select(a => a.Row).ToList());
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error occurred while fetching recent activity");
                return StatusCode(500, "An error occurred while fetching recent activity.");
            }
        }

        private static decimal Amount(string? json) => decimal.TryParse(json, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) ? amount : 0;

        /// <summary>Puts what the edit changed on its row, and says whose names are still missing.</summary>
        private static (IEnumerable<int>, Action<Dictionary<int, string>>) Summarize(
            RecentActivityDTO row, ExpenseChanges changes, int userId, Func<int, Dictionary<int, string>, string> nameOf)
        {
            var people = (changes.Shares ?? []).OrderBy(s => s.Key != userId).ThenBy(s => s.Key).ToList();
            var added = people.Where(s => s.Value[0] == null).Select(s => s.Key).ToList();
            var removed = people.Where(s => s.Value[1] == null).Select(s => s.Key).ToList();
            var (firstAdded, firstRemoved) = (added.Take(ExpenseChangesSummary.Names), removed.Take(ExpenseChangesSummary.Names));
            var summary = row.Changes = new ExpenseChangesSummary
            {
                Name = changes.Name is [var oldName, var newName] ? new(oldName, newName) : null,
                Amount = changes.Amount is [var oldAmount, var newAmount] ? new(oldAmount, newAmount) : null,
                Category = changes.Category is [var oldCategory, var newCategory] ? new((int)oldCategory, (int)newCategory) : null,
                Payers = changes.PaidBy != null || changes.Payers != null,
                Shares = changes.Shares != null,
                AddedCount = added.Count,
                RemovedCount = removed.Count,
                ExpenseDate = changes.ExpenseDate is [var oldDay, var newDay] ? new(oldDay, newDay) : null,
                Note = changes.Note
            };
            return (firstAdded.Concat(firstRemoved), names =>
            {
                summary.Added = [.. firstAdded.Select(id => nameOf(id, names))];
                summary.Removed = [.. firstRemoved.Select(id => nameOf(id, names))];
            });
        }

        /// <summary>1,23,456.00, whatever cultures the machine has.</summary>
        private static readonly NumberFormatInfo IndianNumbers = new() { NumberGroupSizes = [3, 2] };

        /// <summary>One reminder per creditor and debtor in this time.</summary>
        public static readonly TimeSpan ReminderCooldown = IdempotentAttribute.Retention;

        /// <summary>
        /// Sends a reminder email to someone who owes the caller money.
        /// </summary>
        /// <remarks>The caller must be the person owed (<c>OwedToUserId</c>). The debt is recomputed on the
        /// server exactly as the dashboard shows it, and the reminder states that amount, not the one in the
        /// request. No email is sent when nothing is owed, or when the caller already reminded this person within
        /// <see cref="ReminderCooldown"/>.</remarks>
        /// <param name="request">The reminder request containing the debtor and creditor. Cannot be null.</param>
        /// <returns>An IActionResult indicating the outcome of the reminder operation. Returns a success message if the reminder
        /// is sent; otherwise, returns a message describing why the reminder was not sent.</returns>
        [HttpPost("reminder")]
        [Idempotent]
        public async Task<IActionResult> SendReminder([FromBody] ReminderRequestForPayment request)
        {
            if (request.OwedUserId <= 0 || request.OwedToUserId <= 0 || request.Amount <= 0)
            {
                return BadRequest(new { success = false, message = "Invalid request data" });
            }

            int userId = HttpContext.GetCurrentUserId();

            if (request.OwedToUserId != userId)
                return StatusCode(StatusCodes.Status403Forbidden,
                    new { success = false, message = "You can only send reminders for money owed to you" });

            var currency = request.Currency ?? Currency.Default;
            if (request.OwedUserId == userId || !Currency.IsKnown(currency))
                return BadRequest(new { success = false, message = "Invalid request data" });

            var users = await _context.Users
                .Where(u => u.UserId == request.OwedUserId || u.UserId == request.OwedToUserId)
                .Select(u => new { u.UserId, u.Name, u.Email })
                .ToListAsync();

            var owedUser = users.FirstOrDefault(u => u.UserId == request.OwedUserId);
            var owedToUser = users.FirstOrDefault(u => u.UserId == request.OwedToUserId);

            if (owedUser == null || owedToUser == null)
                return NotFound(new { success = false, message = "User not found" });

            if (string.IsNullOrWhiteSpace(owedUser.Email))
                return BadRequest(new { success = false, message = "No email address found" });

            // Same numbers as the dashboard: balances of every member of the caller's groups in the currency
            var groupIds = _context.GroupMembers
                .Where(gm => gm.UserId == userId && gm.Group.Currency == currency)
                .Select(gm => gm.GroupId);

            var balances = await _context.GroupBalances
                .AsNoTracking()
                .Where(b => groupIds.Contains(b.GroupId))
                .ToListAsync();

            var amountOwed = ExpenseSimplifier.DebtsWithEachPerson(userId, balances).Where(d => d.PersonId == request.OwedUserId).Sum(d => d.Amount);

            if (amountOwed <= 0)
                return BadRequest(new { success = false, message = "This person does not owe you anything" });

            // The last reminder to this person is a row in the idempotency table: it is shared by all replicas, unique
            // per (creditor, debtor), and cleaned up after the same 24 hours. The leading space keeps it apart from
            // the clients' own keys: the Idempotency-Key header is trimmed.
            var reminderKey = $" reminder:{request.OwedUserId}";
            IdempotencyKey? reminder;

            // Locked, so of several requests at once only one sees that the cooldown is over
            await using (var transaction = await _context.Database.BeginTransactionAsync())
            {
                await _context.LockUserAsync(userId);
                var now = DateTime.UtcNow;
                reminder = await _context.IdempotencyKeys.FindAsync(userId, reminderKey);

                // 400, not 429: the Android app answers any 429 by blocking all of its requests for a minute
                if (reminder?.CreatedAt > now - ReminderCooldown)
                    return BadRequest(new { success = false, message = "You already reminded this person in the last 24 hours" });

                if (reminder == null)
                    _context.IdempotencyKeys.Add(reminder = new IdempotencyKey { UserId = userId, Key = reminderKey, RequestHash = "" });
                reminder.CreatedAt = now;

                await _context.SaveChangesAsync();
                await transaction.CommitAsync();
            }

            try
            {
                await _messageProducer.SendMessageAsync(new EmailMessage
                {
                    ToEmail = owedUser.Email,
                    TemplateType = "Reminder",
                    Payload = new { UserName = owedUser.Name, Amount = amountOwed, OwedTo = owedToUser.Name, Currency = currency }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to queue reminder. OwedUserId={OwedUserId}", request.OwedUserId);
                try
                {
                    _context.IdempotencyKeys.Remove(reminder); // nothing was sent: allow another try
                    await _context.SaveChangesAsync();
                }
                catch (Exception undoError)
                {
                    _logger.LogError(undoError, "Failed to undo the reminder cooldown. OwedUserId={OwedUserId}", request.OwedUserId);
                }
                return StatusCode(500, new { success = false, message = "Failed to send reminder" });
            }

            // The email is queued, so from here on the reminder counts as sent
            try
            {
                await _push.NotifyAsync(new PushEvent
                {
                    Type = PushEventType.Reminder,
                    ActorUserId = userId,
                    RecipientUserIds = [owedUser.UserId],
                    Amount = amountOwed,
                    Currency = currency
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to queue reminder push. OwedUserId={OwedUserId}", request.OwedUserId);
            }

            return Ok(new { success = true, message = "Reminder sent", amount = amountOwed, currency });
        }
    }
}
