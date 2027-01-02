using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using splitzy_dotnet.DTO;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Models;
using splitzy_dotnet.Services.Interfaces;
using splitzy_dotnet.Services.Push;
using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Data;
using static splitzy_dotnet.DTO.GroupDTO;

namespace splitzy_dotnet.Controllers
{
    [Authorize]
    [EnableRateLimiting("per-user")]
    [ApiController]
    [Route("api/[controller]")]
    public class GroupController : ControllerBase
    {
        private readonly SplitzyContext _context;
        private readonly IConfiguration? _configuration;
        private readonly ILogger<GroupController> _logger;
        private readonly IMessageProducer _messageProducer;
        private readonly IPushNotifier _push;
        private readonly CancellationToken _stopping;
        private readonly NotifyTimes _times;

        public GroupController(SplitzyContext context, ILogger<GroupController> logger, IMessageProducer messageProducer,
            IPushNotifier? push = null, IHostApplicationLifetime? lifetime = null, NotifyTimes? times = null,
            IConfiguration? configuration = null)
        {
            _configuration = configuration;
            _context = context;
            _logger = logger;
            _messageProducer = messageProducer;
            _push = push ?? NoPushNotifier.Instance;
            _stopping = lifetime?.ApplicationStopping ?? CancellationToken.None;
            _times = times ?? new NotifyTimes(TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(2));
        }

        /// <summary>
        /// Gets all groups a user is part of.
        /// </summary>
        /// <returns>List of groups</returns>
        [HttpGet("GetAllGroupByUser")]
        [ProducesResponseType(typeof(IEnumerable<UserGroupInfo>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(string), StatusCodes.Status500InternalServerError)]
        public async Task<ActionResult<IEnumerable<UserGroupInfo>>> GetAllGroupByUser()
        {
            int userId = HttpContext.GetCurrentUserId();
            try
            {
                List<GroupMember> groupMemberships = await GetUserGroupMembers(userId);

                var result = groupMemberships.Select(gm => new UserGroupInfo
                {
                    GroupId = gm.GroupId,
                    GroupName = gm.Group.Name,
                    Currency = gm.Group.Currency,
                    JoinedAt = gm.JoinedAt
                });

                return Ok(result);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Exception from GetAllGroupByUser");
                return StatusCode(500, "An error occurred while retrieving groups.");
            }
        }

        private async Task<List<GroupMember>> GetUserGroupMembers(int userId)
        {
            return await _context.GroupMembers
                                .AsNoTracking()
                                .Where(gm => gm.UserId == userId)
                                .Include(gm => gm.Group)
                                .ToListAsync();
        }

        /// <summary>
        /// Get group summary including members and expenses.
        /// </summary>
        [HttpGet("GetGroupSummary/{groupId}")]
        [ProducesResponseType(typeof(GroupSummaryDTO), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(string), StatusCodes.Status404NotFound)]
        [ProducesResponseType(typeof(string), StatusCodes.Status500InternalServerError)]
        public async Task<ActionResult<GroupSummaryDTO>> GetGroupSummary(int groupId)
        {
            try
            {
                // One snapshot for all the queries below, so a write in between can't show up in only some of them
                await using var tx = await _context.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead);

                // First, so nobody else can make the API load a whole group
                var callerId = HttpContext.GetCurrentUserId();
                if (!await _context.GroupMembers.AnyAsync(gm => gm.GroupId == groupId && gm.UserId == callerId))
                    return await _context.Groups.AnyAsync(g => g.GroupId == groupId) ? Forbid() : NotFound("Group not found.");

                // Only the columns the summary shows
                var group = await _context.Groups
                    .AsSplitQuery() // one join of all collections would return members × expenses × settlements rows
                    .Where(g => g.GroupId == groupId)
                    .Select(g => new
                    {
                        g.GroupId,
                        g.Name,
                        g.Currency,
                        Members = g.GroupMembers.OrderBy(gm => gm.UserId).Select(gm => new { gm.UserId, gm.User.Name }).ToList(),
                        Expenses = g.Expenses.OrderBy(e => e.ExpenseId).Select(e => new GroupExpenseDTO
                        {
                            PaidBy = e.PaidByUser.Name,
                            PayerCount = e.Payers.Count,
                            Name = e.Name,
                            Amount = e.Amount
                        }).ToList(),
                        Settlements = g.Settlements.Select(s => new { s.PaidBy, s.PaidTo, s.Amount, s.CreatedAt }).ToList()
                    })
                    .FirstAsync();

                var userMap = group.Members.ToDictionary(m => m.UserId, m => m.Name);

                await AddMissingNamesAsync(userMap, group.Settlements.SelectMany(s => new[] { s.PaidBy, s.PaidTo }));

                var usernames = group.Members.Select(m => m.Name).ToList();

                var settlements = group.Settlements.Select(s => new GroupSettlementDTO
                {
                    PaidBy = userMap.TryGetValue(s.PaidBy, out var paidByName) ? paidByName : "Unknown",
                    PaidTo = userMap.TryGetValue(s.PaidTo, out var paidToName) ? paidToName : "Unknown",
                    Amount = s.Amount,
                    CreatedAt = s.CreatedAt
                }).ToList();

                var summary = new GroupSummaryDTO
                {
                    GroupId = group.GroupId,
                    GroupName = group.Name,
                    Currency = group.Currency,
                    TotalMembers = usernames.Count,
                    Usernames = usernames,
                    Expenses = group.Expenses,
                    Settlements = settlements
                };

                return Ok(summary);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Exception from GetGroupSummary");
                return StatusCode(500, "An unexpected error occurred while getting the group summary.");
            }
        }

        /// <summary>People who left the group (#236) still appear in its expenses and settlements.</summary>
        private async Task AddMissingNamesAsync(Dictionary<int, string> names, IEnumerable<int> userIds)
        {
            var missing = userIds.Where(id => !names.ContainsKey(id)).Distinct().ToList();
            if (missing.Count == 0)
                return;

            foreach (var user in await _context.Users.Where(u => missing.Contains(u.UserId)).Select(u => new { u.UserId, u.Name }).ToListAsync())
                names[user.UserId] = user.Name;
        }

        /// <summary>Each new email becomes a placeholder user and an invitation email, so one request can't send many.</summary>
        public const int MaxInviteEmailsPerRequest = 50;

        private static readonly string TooManyEmails = $"At most {MaxInviteEmailsPerRequest} emails can be added at once";

        private const string AccountChanging = "Someone you are adding is changing their account right now. Please try again.";

        /// <summary>Non-blank emails, normalized, without duplicates.</summary>
        private static List<string> NormalizeEmails(IEnumerable<string>? emails) =>
            emails?
                .Where(e => !string.IsNullOrWhiteSpace(e))
                .Select(Helper.NormalizeEmail)
                .Distinct()
                .ToList() ?? new List<string>();

        private static List<string> InvalidEmails(IEnumerable<string> emails)
        {
            var validator = new EmailAddressAttribute();
            return emails.Where(e => e.Length > 150 || !validator.IsValid(e) || Models.User.IsDeletedEmail(e)).ToList(); // users.email is varchar(150)
        }

        /// <summary>
        /// Returns users for the given normalized emails, creating placeholder users for unknown ones.
        /// Call inside the request's transaction. Null when an account keeps being deleted meanwhile: answer AccountChanging.
        /// </summary>
        private async Task<List<User>?> ResolveOrCreateUsersAsync(List<string> normalizedEmails)
        {
            if (_context.Database.IsRelational())
            {
                // Insert-or-skip in one statement: a concurrent request inviting the same email (to any group)
                // waits for the other insert and then reuses that row, instead of failing. No conflict target: emails have
                // two unique indexes, users_email_key and users_email_lower_key, and either can report the conflict.
                // Sorted so concurrent multi-email invites take the unique-key locks in the same order.
                var sortedEmails = normalizedEmails.Order(StringComparer.Ordinal).ToArray();
                for (var attempt = 1; attempt <= 3; attempt++)
                {
                    await _context.Database.ExecuteSqlInterpolatedAsync($@"
                        INSERT INTO users (name, email, password_hash, is_registered, is_email_verified, created_at)
                        SELECT left(split_part(e, '@', 1), 100), e, NULL, false, false, now() AT TIME ZONE 'UTC'
                        FROM unnest({sortedEmails}) AS e
                        ORDER BY e
                        ON CONFLICT DO NOTHING");

                    // lower(email) too: the existing row may be stored in another case. Locked, so none of them can delete
                    // their account before they are added; a row whose account was just deleted no longer matches, and the
                    // next attempt creates a new one for that email.
                    var found = await _context.Users.FromSqlInterpolated($@"
                        SELECT * FROM users WHERE email = ANY({sortedEmails}) OR lower(email) = ANY({sortedEmails})
                        ORDER BY user_id FOR KEY SHARE").ToListAsync();
                    if (found.Count >= sortedEmails.Length)
                        return found;
                }
                return null;
            }

            // In-memory provider (tests): add unsaved placeholders
            var users = await _context.Users
                .Where(u => normalizedEmails.Contains(u.Email))
                .ToListAsync();

            foreach (var email in normalizedEmails.Except(users.Select(u => u.Email)))
            {
                var localPart = email.Split('@')[0];
                var placeholder = new User
                {
                    Email = email,
                    Name = localPart[..Math.Min(localPart.Length, 100)], // users.name is varchar(100)
                    PasswordHash = null,
                    IsRegistered = false,
                    IsEmailVerified = false,
                    CreatedAt = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified)
                };

                _context.Users.Add(placeholder);
                users.Add(placeholder);
            }

            return users;
        }

        /// <summary>
        /// Emails the added users, and pushes to those who have an account. Best-effort: runs after commit, so a broker
        /// failure is logged instead of returning a 500 for a change that was saved (which would invite a duplicate
        /// retry). While the broker doesn't answer, the request goes on without waiting for the rest.
        /// </summary>
        private async Task NotifyAddedUsersAsync(IReadOnlyCollection<User> users, Group group, User addedBy)
        {
            // Built before the answer: nothing below uses the request or its database context
            var emails = users.Select(u => (u.UserId, Email: GroupNotification(u, group.Name, addedBy.Name))).ToList();
            var sending = Task.WhenAll(
                QueueEmailsAsync(emails),
                _push.NotifyAsync(new PushEvent
                {
                    Type = PushEventType.AddedToGroup,
                    ActorUserId = addedBy.UserId,
                    RecipientUserIds = users.Where(u => u.IsRegistered).Select(u => u.UserId).ToList(),
                    GroupId = group.GroupId
                }));

            await sending.WaitAsync(_times.Answer).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (!sending.IsCompleted)
                _logger.LogWarning("Group {GroupId}: still waiting for the broker to take the emails to {UserIds}",
                    group.GroupId, users.Select(u => u.UserId).Order().ToList());
        }

        /// <summary>How long adding people waits for the broker, and how often and how long unsent emails are tried again.</summary>
        public sealed record NotifyTimes(TimeSpan Answer, TimeSpan RetryEvery, TimeSpan RetryFor);

        /// <summary>Batches that may wait for the broker at once; more than these are tried once.</summary>
        private const int MaxWaitingBatches = 100;
        private static int _waitingBatches;

        /// <summary>
        /// Queues the emails, five at a time. When the broker stops answering, the rest of the round is not tried; what
        /// surely wasn't sent is tried again for a while, or until the API stops. Not when the broker refuses it (no
        /// permission, or a queue with other settings): that needs someone to change the setup. Never throws.
        /// </summary>
        // ponytail: in memory, so emails still waiting are lost when the API stops; an outbox table would keep them
        private async Task QueueEmailsAsync(List<(int UserId, EmailMessage Email)> emails)
        {
            var retry = Interlocked.Increment(ref _waitingBatches) <= MaxWaitingBatches;
            var giveUpAt = DateTime.UtcNow + _times.RetryFor;
            var unconfirmed = new ConcurrentBag<int>();
            try
            {
                while (true)
                {
                    var notQueued = new ConcurrentBag<(int UserId, EmailMessage Email)>();
                    var notQueuedIds = new ConcurrentBag<int>(); // for the log, away from the addresses
                    Exception? noAnswer = null; // on its own, so a later error of another send can't hide it
                    Exception? error = null;

                    await Parallel.ForEachAsync(emails, new ParallelOptions { MaxDegreeOfParallelism = 5 }, async (email, _) =>
                    {
                        if (Volatile.Read(ref noAnswer) != null)
                        {
                            NotQueued(email);
                            return;
                        }

                        try
                        {
                            await _messageProducer.SendMessageAsync(email.Email);
                        }
                        catch (UnconfirmedMessageException ex)
                        {
                            Volatile.Write(ref noAnswer, ex);
                            unconfirmed.Add(email.UserId); // not again: it may arrive
                        }
                        catch (BrokerUnreachableException ex)
                        {
                            Volatile.Write(ref noAnswer, ex);
                            NotQueued(email);
                        }
                        catch (OperationInterruptedException ex) when (ex.ShutdownReason?.ReplyCode is Constants.AccessRefused or Constants.PreconditionFailed)
                        {
                            Volatile.Write(ref noAnswer, ex);
                            retry = false;
                            NotQueued(email);
                        }
                        catch (Exception ex)
                        {
                            error = ex;
                            NotQueued(email);
                        }
                    });

                    void NotQueued((int UserId, EmailMessage Email) email)
                    {
                        notQueued.Add(email);
                        notQueuedIds.Add(email.UserId);
                    }

                    if (notQueued.IsEmpty)
                        break;

                    if (!retry || DateTime.UtcNow >= giveUpAt || _stopping.IsCancellationRequested)
                    {
                        _logger.LogError(noAnswer ?? error, "Failed to queue {Count} group emails. UserIds={UserIds}",
                            notQueued.Count, notQueuedIds.Order().ToList());
                        break;
                    }

                    await Task.Delay(_times.RetryEvery, _stopping).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    emails = [.. notQueued];
                }

                if (!unconfirmed.IsEmpty)
                    _logger.LogWarning("The broker did not confirm {Count} group emails; they may still arrive. UserIds={UserIds}",
                        unconfirmed.Count, unconfirmed.Order().ToList());
            }
            finally
            {
                Interlocked.Decrement(ref _waitingBatches);
            }
        }

        private static EmailMessage GroupNotification(User user, string groupName, string addedBy) =>
            user.IsRegistered
                ? new EmailMessage
                {
                    ToEmail = user.Email,
                    TemplateType = "GroupAdded",
                    Payload = new { UserName = user.Name, GroupName = groupName, AddedBy = addedBy }
                }
                : new EmailMessage
                {
                    ToEmail = user.Email,
                    TemplateType = "GroupInvitation",
                    Payload = new { InviterName = addedBy, GroupName = groupName }
                };

        [HttpPost("CreateGroup")]
        [Idempotent]
        [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(string), StatusCodes.Status404NotFound)]
        [ProducesResponseType(typeof(string), StatusCodes.Status500InternalServerError)]
        public async Task<ActionResult> CreateGroup([FromBody] CreateGroupRequest request)
        {
            var creatorUserId = HttpContext.GetCurrentUserId();

            if (Group.WhyNotNamed(request.GroupName) is { } problem)
                return BadRequest(problem);

            var currency = request.Currency ?? Currency.Default;
            if (!Currency.Allowed(_configuration).Contains(currency))
                return BadRequest("This currency is not available");

            var requestedEmails = NormalizeEmails(request.UserEmails);

            if (requestedEmails.Count > MaxInviteEmailsPerRequest)
                return BadRequest(TooManyEmails);

            var invalidEmails = InvalidEmails(requestedEmails);
            if (invalidEmails.Any())
                return BadRequest($"Invalid email(s): {string.Join(", ", invalidEmails)}");

            var creator = await _context.Users.FindAsync(creatorUserId);
            if (creator == null)
                return Unauthorized("Creator not found");

            using var tx = await _context.Database.BeginTransactionAsync();

            try
            {
                if (!await _context.HoldAccountAsync(creatorUserId))
                    return Unauthorized("Creator not found");

                var group = new Group
                {
                    Name = request.GroupName,
                    Currency = currency,
                    CreatedByUserId = creatorUserId,
                    CreatedAt = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified)
                };

                _context.Groups.Add(group);

                // Unknown emails become placeholder users so they can be part of expenses right away
                if (await ResolveOrCreateUsersAsync(requestedEmails) is not { } users)
                    return Conflict(AccountChanging);
                var members = users
                    .Where(u => u != creator)
                    .Prepend(creator)
                    .ToList();

                _context.GroupMembers.AddRange(members.Select(u => new GroupMember
                {
                    Group = group,
                    User = u,
                    JoinedAt = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified)
                }));

                await _context.SaveChangesAsync();
                await tx.CommitAsync();

                _logger.LogInformation("Group {GroupId} created by {UserId} with users {UserIds}", group.GroupId, creatorUserId,
                    string.Join(", ", members.Where(u => u != creator).Select(u => u.UserId)));
                await NotifyAddedUsersAsync(members.Where(u => u != creator).ToList(), group, creator);

                return Ok(new
                {
                    group.GroupId,
                    group.Name,
                    group.Currency,
                    Members = members.Select(u => new
                    {
                        u.UserId,
                        u.Name,
                        u.Email,
                        u.IsRegistered
                    })
                });
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync();
                _logger.LogError(ex, "Exception from CreateGroup");
                return StatusCode(500, "An unexpected error occurred. Please try again later.");
            }
        }

        /// <summary>
        /// Gets group overview for a user including balances and expenses.
        /// </summary>
        /// <param name="groupId">Group ID</param>
        /// <param name="limit">Optional page size (at most 200) for both expenses and settlements, newest first.
        /// Without limit and offset, all of them are returned. Balances always cover the whole group.</param>
        /// <param name="offset">Optional number of expenses and settlements to skip.</param>
        [HttpGet("GetGroupOverview/{groupId}")]
        [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(string), StatusCodes.Status404NotFound)]
        [ProducesResponseType(typeof(string), StatusCodes.Status500InternalServerError)]
        public async Task<ActionResult> GetGroupOverview(int groupId, [FromQuery] int? limit = null, [FromQuery] int? offset = null)
        {
            int userId = HttpContext.GetCurrentUserId();

            try
            {
                //Group validation
                var group = await _context.Groups
                    .AsNoTracking()
                    .FirstOrDefaultAsync(g => g.GroupId == groupId);

                if (group == null)
                    return NotFound("Group not found.");

                var isMember = await _context.GroupMembers
                    .AsNoTracking()
                    .AnyAsync(gm => gm.GroupId == groupId && gm.UserId == userId);

                if (!isMember)
                    return Forbid();

                // Members
                var members = await _context.GroupMembers
                    .AsNoTracking()
                    .Where(gm => gm.GroupId == groupId)
                    .Select(gm => gm.UserId)
                    .ToListAsync();

                // User maps. Sorted by id, like the balances: who gets the extra paisa of an equal split depends on the order
                var memberUsers = await _context.Users
                    .AsNoTracking()
                    .Where(u => members.Contains(u.UserId))
                    .OrderBy(u => u.UserId)
                    .Select(u => new { u.UserId, u.Name, u.Email, u.IsRegistered })
                    .ToListAsync();

                var userNameMap = memberUsers.ToDictionary(u => u.UserId, u => u.Name);

                // Balances
                var balances = new SortedDictionary<int, decimal>(await _context.GroupBalances
                    .AsNoTracking()
                    .Where(b => b.GroupId == groupId)
                    .ToDictionaryAsync(b => b.UserId, b => b.NetBalance));

                // Ensure all members exist
                foreach (var memberId in members)
                {
                    if (!balances.ContainsKey(memberId))
                        balances[memberId] = 0;
                }

                var userBalance = balances[userId];
                decimal youOwe = userBalance < 0 ? Math.Abs(userBalance) : 0;
                decimal youAreOwed = userBalance > 0 ? userBalance : 0;

                // Expenses
                var expenses = await _context.Expenses
                    .AsNoTracking()
                    .Where(e => e.GroupId == groupId)
                    .Select(e => new
                    {
                        e.ExpenseId,
                        e.Name,
                        e.Amount,
                        PaidByUserId = e.PaidByUserId,
                        e.CreatedAt,
                        // Expense.DayOf
                        ExpenseDate = e.ExpenseDate ?? (e.CreatedAt == null ? null : (DateOnly?)DateOnly.FromDateTime(e.CreatedAt.Value.AddHours(5.5))),
                        YourSplit = e.ExpenseSplits
                            .Where(s => s.UserId == userId)
                            .Select(s => s.OwedAmount)
                            .FirstOrDefault(),
                        YouPaid = e.Payers
                            .Where(p => p.UserId == userId)
                            .Select(p => p.PaidAmount)
                            .FirstOrDefault(),
                        PayerCount = e.Payers.Count(),
                        e.Category
                    })
                    // PostgreSQL has NULL first in a descending order; here, as on the web, what has no day or time comes last
                    .OrderByDescending(e => e.ExpenseDate ?? DateOnly.MinValue).ThenByDescending(e => e.CreatedAt ?? DateTime.MinValue).ThenByDescending(e => e.ExpenseId)
                    .Page(limit, offset)
                    .ToListAsync();

                // Settlement Details
                var settlements = await _context.Settlements
                    .AsNoTracking()
                    .Where(s => s.GroupId == groupId)
                    .OrderByDescending(s => s.CreatedAt ?? DateTime.MinValue).ThenByDescending(s => s.Id)
                    .Page(limit, offset)
                    .Select(s => new
                    {
                        SettlementId = s.Id,
                        PaidByUserId = s.PaidBy,
                        PaidToUserId = s.PaidTo,
                        Amount = Math.Round(s.Amount, 2),
                        s.CreatedAt,
                        RecordedByUserId = s.RecordedBy
                    })
                    .ToListAsync();

                await AddMissingNamesAsync(userNameMap, expenses.Select(e => e.PaidByUserId).Concat(balances.Keys)
                    .Concat(settlements.SelectMany(s => new[] { s.PaidByUserId, s.PaidToUserId, s.RecordedByUserId ?? s.PaidByUserId })));

                // What the caller paid minus their share: positive means they lent, negative means they owe
                var expenseList = expenses.Select(e => new
                {
                    e.ExpenseId,
                    e.Name,
                    Amount = Math.Round(e.Amount, 2),
                    PaidBy = userNameMap[e.PaidByUserId],
                    e.PayerCount,
                    e.CreatedAt,
                    e.ExpenseDate,
                    YouOwe = Math.Round(Math.Max(e.YourSplit - e.YouPaid, 0), 2),
                    YouLent = Math.Round(Math.Max(e.YouPaid - e.YourSplit, 0), 2),
                    e.Category,
                    YourShare = Math.Round(e.YourSplit, 2)
                }).ToList();

                // User summaries
                var userSummaries = balances.Select(b => new
                {
                    UserId = b.Key,
                    Name = userNameMap[b.Key],
                    Balance = Math.Round(b.Value, 2)
                });

                // Who pays whom to settle the group. Sorted like the dashboard, so equal amounts are paired the same way
                var debts = ExpenseSimplifier.Simplify(balances).Select(d => new
                {
                    FromUserId = d.FromUser,
                    FromName = userNameMap[d.FromUser],
                    ToUserId = d.ToUser,
                    ToName = userNameMap[d.ToUser],
                    d.Amount
                }).ToList();

                // Only asked for when there is another currency to choose
                var canChangeCurrency = group.CanBeRenamedBy(userId) && expenses.Count == 0 && settlements.Count == 0
                    && Currency.Allowed(_configuration).Any(c => c != group.Currency) && !await _context.EverHadMoneyAsync(groupId);

                // Group balance
                var groupBalance = balances.Values
                    .Where(v => v > 0)
                    .Sum(v => v);

                var settlementList = settlements.Select(s => new
                {
                    s.SettlementId,
                    s.PaidByUserId,
                    PaidByName = userNameMap[s.PaidByUserId],
                    s.PaidToUserId,
                    PaidToName = userNameMap[s.PaidToUserId],
                    s.Amount,
                    s.CreatedAt,
                    s.RecordedByUserId,
                    RecordedByName = s.RecordedByUserId is { } recorder ? userNameMap[recorder] : null
                }).ToList();

                return Ok(new
                {
                    group.GroupId,
                    group.Name,
                    group.Currency,
                    group.CreatedAt,
                    CanDelete = group.CanBeDeletedBy(userId),
                    CanRename = group.CanBeRenamedBy(userId),
                    CanChangeCurrency = canChangeCurrency,
                    CanRemoveMembers = group.MembersCanBeRemovedBy(userId),
                    GroupBalance = Math.Round(groupBalance, 2),
                    MembersCount = members.Count,
                    Expenses = expenseList,
                    Settlements = settlementList,
                    Balances = new
                    {
                        TotalBalance = Math.Round(userBalance, 2),
                        YouOwe = Math.Round(youOwe, 2),
                        YouAreOwed = Math.Round(youAreOwed, 2)
                    },
                    Members = memberUsers.Select(m => new
                    {
                        MemberId = m.UserId,
                        MemberName = m.Name,
                        MemberEmail = m.Email,
                        m.IsRegistered
                    }),
                    UserSummaries = userSummaries,
                    Debts = debts
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Exception from GetGroupOverview");
                return StatusCode(500, "An unexpected error occurred. Please try again later.");
            }
        }

        /// <summary>
        /// Adds users to an existing group.
        /// </summary>
        /// <param name="groupId">Group ID</param>
        /// <param name="request">Request containing emails to add</param>
        /// <returns>Updated group with members</returns>
        [HttpPost("AddUsersToGroup/{groupId}")]
        [Idempotent]
        [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(string), StatusCodes.Status404NotFound)]
        [ProducesResponseType(typeof(string), StatusCodes.Status403Forbidden)]
        [ProducesResponseType(typeof(string), StatusCodes.Status500InternalServerError)]
        public async Task<ActionResult> AddUsersToGroup(int groupId, [FromBody] AddUsersToGroupRequest request)
        {
            int userId = HttpContext.GetCurrentUserId();

            try
            {
                // Validate group exists
                var group = await _context.Groups.FirstOrDefaultAsync(g => g.GroupId == groupId);
                if (group == null)
                    return NotFound("Group not found.");

                // Verify current user is a member (authorization)
                var isCurrentUserMember = await _context.GroupMembers
                    .AnyAsync(gm => gm.GroupId == groupId && gm.UserId == userId);
                if (!isCurrentUserMember)
                    return Forbid();

                // Get current user details for email notification
                var currentUser = await _context.Users.FirstOrDefaultAsync(u => u.UserId == userId);
                if (currentUser == null)
                    return Unauthorized("Current user not found");

                // Normalize and validate emails
                var requestedEmails = NormalizeEmails(request.UserEmails);

                if (!requestedEmails.Any())
                    return BadRequest("At least one email is required.");

                if (requestedEmails.Count > MaxInviteEmailsPerRequest)
                    return BadRequest(TooManyEmails);

                var invalidEmails = InvalidEmails(requestedEmails);
                if (invalidEmails.Any())
                    return BadRequest($"Invalid email(s): {string.Join(", ", invalidEmails)}");

                using var tx = await _context.Database.BeginTransactionAsync();

                try
                {
                    // Serialize concurrent adds to this group, so the same email added twice at once
                    // yields one membership and a 400 for the second request, not a constraint error
                    await _context.LockGroupAsync(groupId);

                    // Get existing members to avoid duplicates
                    var existingMembers = await _context.GroupMembers
                        .Where(gm => gm.GroupId == groupId)
                        .Select(gm => new { gm.UserId, gm.User.Email })
                        .ToListAsync();

                    // The caller may have been removed while waiting for the lock
                    if (existingMembers.All(m => m.UserId != userId))
                        return Forbid();

                    // Before unknown emails become users
                    var added = requestedEmails.Except(existingMembers.Select(m => m.Email)).Count();
                    if (added > 0 && existingMembers.Count + added > Group.MaxMembers)
                        return BadRequest($"A group can have at most {Group.MaxMembers} members.");

                    // Unknown emails become placeholder users
                    if (await ResolveOrCreateUsersAsync(requestedEmails) is not { } users)
                        return Conflict(AccountChanging);
                    var newUsers = users
                        .Where(u => existingMembers.All(m => m.UserId != u.UserId))
                        .ToList();

                    if (!newUsers.Any())
                        return BadRequest("All provided users are already members of this group.");

                    _context.GroupMembers.AddRange(newUsers.Select(u => new GroupMember
                    {
                        GroupId = groupId,
                        User = u,
                        JoinedAt = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified)
                    }));

                    _context.GroupBalances.AddRange(newUsers.Select(u => new GroupBalance
                    {
                        GroupId = groupId,
                        User = u,
                        NetBalance = 0
                    }));

                    await _context.SaveChangesAsync();
                    await tx.CommitAsync();

                    _logger.LogInformation("Users added to group {GroupId} by {UserId}: {UserIds}", groupId, userId, string.Join(", ", newUsers.Select(u => u.UserId)));

                    await NotifyAddedUsersAsync(newUsers, group, currentUser);

                    return Ok(new
                    {
                        group.GroupId,
                        group.Name,
                        Message = $"Successfully added {newUsers.Count} user(s) to the group.",
                        AddedUsers = newUsers.Select(u => new
                        {
                            u.UserId,
                            u.Name,
                            u.Email,
                            u.IsRegistered
                        }),
                        InvitedEmails = newUsers.Where(u => !u.IsRegistered).Select(u => u.Email),
                        TotalMembers = existingMembers.Count + newUsers.Count
                    });
                }
                catch (Exception ex)
                {
                    await tx.RollbackAsync();
                    _logger.LogError(ex, "Exception while adding users to group {GroupId}", groupId);
                    return StatusCode(500, "An unexpected error occurred while adding users.");
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Exception from AddUsersToGroup");
                return StatusCode(500, "An unexpected error occurred. Please try again later.");
            }
        }

        /// <summary>
        /// Deletes the specified group if the current user is a member of that group.
        /// </summary>
        /// <remarks>Only users who are members of the specified group are authorized to delete it. If the
        /// group does not exist, the method returns a 404 response. If the user is not a member, a 403 response is
        /// returned. Any unexpected errors result in a 500 (Internal Server Error) response.</remarks>
        /// <param name="groupId">The unique identifier of the group to delete.</param>
        /// <returns>An <see cref="ActionResult"/> indicating the result of the operation. Returns status code 200 (OK) with a
        /// success message if the group is deleted; 404 (Not Found) if the group does not exist; or 403 (Forbidden) if
        /// the user is not a member of the group.</returns>
        [HttpDelete("DeleteGroup/{groupId:int}")]
        [Idempotent]
        [ProducesResponseType(typeof(string), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(string), StatusCodes.Status404NotFound)]
        [ProducesResponseType(typeof(string), StatusCodes.Status500InternalServerError)]
        public async Task<IActionResult> DeleteGroup(int groupId)
        {
            int userId = HttpContext.GetCurrentUserId();

            try
            {
                // Before the lock, so outsiders can't hold up a group
                if (await _context.Groups.AnyAsync(g => g.GroupId == groupId && !g.GroupMembers.Any(gm => gm.UserId == userId)))
                    return Forbid();

                using var tx = await _context.Database.BeginTransactionAsync();

                // Wait for in-flight expenses/settlements so the balance check below is current
                await _context.LockGroupAsync(groupId);

                var group = await _context.Groups
                    .FirstOrDefaultAsync(g => g.GroupId == groupId);

                if (group == null)
                {
                    return NotFound(new ApiResponse<object>
                    {
                        Success = false,
                        Message = "Group not found."
                    });
                }

                if (!await _context.GroupMembers.AnyAsync(gm => gm.GroupId == groupId && gm.UserId == userId))
                    return Forbid();

                if (!group.CanBeDeletedBy(userId))
                    return StatusCode(StatusCodes.Status403Forbidden, new ApiResponse<object>
                    {
                        Success = false,
                        Message = "Only the person who created this group can delete it."
                    });

                var hasPendingBalance = await _context.GroupBalances
                    .AnyAsync(b => b.GroupId == groupId && b.NetBalance != 0);

                if (hasPendingBalance)
                {
                    return BadRequest(new ApiResponse<object>
                    {
                        Success = false,
                        Message = "Group cannot be deleted until all balances are settled."
                    });
                }
                // Hidden from here on, see Group.DeletedAt
                group.DeletedAt = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified);
                _context.ActivityLogs.Add(new ActivityLog
                {
                    GroupId = groupId,
                    UserId = userId,
                    ActionType = "DeleteGroup",
                    Description = group.Name,
                    CreatedAt = group.DeletedAt
                });
                await _context.SaveChangesAsync();
                await tx.CommitAsync();
                _logger.LogInformation("Group {GroupId} deleted by {UserId}", groupId, userId);

                return Ok(new ApiResponse<object>
                {
                    Success = true,
                    Message = "Group deleted successfully."
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "DeleteGroup failed for GroupId {GroupId}", groupId);

                return StatusCode(StatusCodes.Status500InternalServerError,
                    new ApiResponse<object>
                    {
                        Success = false,
                        Message = "An unexpected error occurred. Please try again later."
                    });
            }
        }

    }
}
