using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using splitzy_dotnet.DTO;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Models;
using splitzy_dotnet.Services.Push;

namespace splitzy_dotnet.Controllers
{
    [Authorize]
    [EnableRateLimiting("per-user")]
    [ApiController]
    [Route("api/[controller]")]
    public class SettleupController : ControllerBase
    {
        private readonly SplitzyContext _context;
        private readonly IPushNotifier _push;

        public SettleupController(SplitzyContext context, IPushNotifier? push = null)
        {
            _context = context;
            _push = push ?? NoPushNotifier.Instance;
        }

        [HttpPost("settle-up")]
        [Idempotent]
        public async Task<IActionResult> SettleUp([FromBody] SettleUpDTO dto)
        {
            // Same rounding as expenses (paise, half away from zero), applied before any check
            var amount = Helper.Normalize(dto.Amount);

            if (amount <= 0)
                return BadRequest("Invalid amount");

            if (dto.PaidByUserId == dto.PaidToUserId)
                return BadRequest("Cannot settle with yourself");

            // Before the lock, so outsiders can't hold up a group
            var callerId = HttpContext.GetCurrentUserId();
            if (!await _context.GroupMembers.AnyAsync(gm => gm.GroupId == dto.GroupId && gm.UserId == callerId))
                return Forbid();

            using var tx = await _context.Database.BeginTransactionAsync();

            // Serialize with other balance writers in this group, so a double-submitted settlement
            // sees the first one's result and cannot over-settle
            await _context.LockGroupAsync(dto.GroupId);

            // Ensure both users belong to group
            var groupUserIds = await _context.GroupMembers
                .Where(gm => gm.GroupId == dto.GroupId)
                .Select(gm => gm.UserId)
                .ToListAsync();

            if (!groupUserIds.Contains(callerId))
                return Forbid();

            if (!groupUserIds.Contains(dto.PaidByUserId) ||
                !groupUserIds.Contains(dto.PaidToUserId))
                return BadRequest("Users do not belong to the group");

            // Fetch balances (fresh: read after the group lock)
            var balances = await _context.GroupBalances
                .Where(b => b.GroupId == dto.GroupId &&
                       (b.UserId == dto.PaidByUserId || b.UserId == dto.PaidToUserId))
                .ToListAsync();

            if (balances.Count != 2)
                return BadRequest("Balances not found");

            var payer = balances.Single(b => b.UserId == dto.PaidByUserId);     // owes (negative)
            var receiver = balances.Single(b => b.UserId == dto.PaidToUserId); // owed (positive)

            // Debt model validations
            if (payer.NetBalance >= 0)
                return BadRequest("Payer does not owe money");

            if (receiver.NetBalance <= 0)
                return BadRequest("Receiver is not owed money");

            var maxAllowed = Math.Min(
                Math.Abs(payer.NetBalance),
                receiver.NetBalance
            );

            if (amount > maxAllowed)
                return BadRequest($"Maximum allowed settlement is {maxAllowed}");

            var settlement = Record(payer, receiver, amount, callerId);

            await _context.SaveChangesAsync();
            await tx.CommitAsync();

            await _push.NotifyAsync(new PushEvent
            {
                Type = PushEventType.SettledUp,
                ActorUserId = HttpContext.GetCurrentUserId(),
                RecipientUserIds = [dto.PaidByUserId, dto.PaidToUserId],
                GroupId = dto.GroupId,
                Amount = amount,
                PaidByUserId = dto.PaidByUserId,
                PaidToUserId = dto.PaidToUserId
            });

            return Ok(new
            {
                success = true,
                message = "Settlement successful",
                amount,
                settlementId = settlement.Id
            });
        }

        /// <summary>
        /// Settles everything between the caller and one person in one currency with one payment: records the full debt of every group in it
        /// that they share, each in its own direction, or nothing at all.
        /// </summary>
        /// <returns>409 with the code BALANCE_CHANGED when the amount or its direction isn't the current net any more. It has
        /// the net and the debts per group as they are now, below 0 where the caller owes.</returns>
        [HttpPost("settle-person")]
        [Idempotent]
        public async Task<IActionResult> SettlePerson([FromBody] SettlePersonDTO dto)
        {
            var amount = Helper.Normalize(dto.Amount);

            if (amount <= 0)
                return BadRequest("Invalid amount");

            if (dto.PaidByUserId == dto.PaidToUserId)
                return BadRequest("Cannot settle with yourself");

            var currency = dto.Currency ?? Currency.Default;
            if (!Currency.IsKnown(currency))
                return BadRequest("Unknown currency");

            var callerId = HttpContext.GetCurrentUserId();
            if (callerId != dto.PaidByUserId && callerId != dto.PaidToUserId)
                return Forbid();
            var personId = callerId == dto.PaidByUserId ? dto.PaidToUserId : dto.PaidByUserId;

            var shared = _context.Groups.Where(g => g.Currency == currency &&
                g.GroupMembers.Any(gm => gm.UserId == callerId) && g.GroupMembers.Any(gm => gm.UserId == personId));

            // A group they come to share after this isn't part of the payment: the person hadn't seen it
            var locked = await shared.Select(g => g.GroupId).ToListAsync();
            if (locked.Count == 0)
                return BalanceChanged(currency, 0, []);

            using var tx = await _context.Database.BeginTransactionAsync();
            await _context.LockGroupsAsync(locked);

            // Everything is read under the locks: one of them may have left, or paid, while this waited
            var groupNames = await shared.Where(g => locked.Contains(g.GroupId)).ToDictionaryAsync(g => g.GroupId, g => g.Name);
            var balances = await _context.GroupBalances
                .AsNoTracking() // of everyone in these groups, and only two of them change
                .Where(b => groupNames.Keys.Contains(b.GroupId))
                .ToDictionaryAsync(b => (b.GroupId, b.UserId));

            // The same numbers as on the dashboard: below 0 where the caller owes
            var debts = ExpenseSimplifier.DebtsWithEachPerson(callerId, balances.Values).Where(d => d.PersonId == personId).ToList();
            var net = debts.Sum(d => d.Amount);
            if (net != (callerId == dto.PaidByUserId ? -amount : amount))
                return BalanceChanged(currency, net, [.. debts.Select(d => new GroupAmount { GroupId = d.GroupId, GroupName = groupNames[d.GroupId], Amount = d.Amount })]);

            var settlements = debts.Select(d =>
            {
                var (mine, theirs) = (balances[(d.GroupId, callerId)], balances[(d.GroupId, personId)]);
                _context.AttachRange(mine, theirs);
                return d.Amount < 0 ? Record(mine, theirs, -d.Amount, callerId) : Record(theirs, mine, d.Amount, callerId);
            }).ToList();

            await _context.SaveChangesAsync();
            await tx.CommitAsync();

            await _push.NotifyAsync(new PushEvent
            {
                Type = PushEventType.SettledUp,
                ActorUserId = callerId,
                RecipientUserIds = [personId],
                Amount = amount,
                Currency = currency,
                PaidByUserId = dto.PaidByUserId,
                PaidToUserId = dto.PaidToUserId
            });

            return Ok(new
            {
                success = true,
                message = "Settlement successful",
                amount,
                currency,
                settlementIds = settlements.Select(s => s.Id).ToList()
            });
        }

        private ConflictObjectResult BalanceChanged(string currency, decimal balance, List<GroupAmount> groups) => Conflict(new
        {
            success = false,
            code = "BALANCE_CHANGED",
            message = "The balance has changed. Nothing was recorded.",
            currency,
            balance,
            groups
        });

        /// <summary>Moves both balances and adds the payment and its log. Nothing is saved yet.</summary>
        private Settlement Record(GroupBalance payer, GroupBalance receiver, decimal amount, int recordedBy)
        {
            payer.NetBalance = Helper.Normalize(payer.NetBalance + amount);
            receiver.NetBalance = Helper.Normalize(receiver.NetBalance - amount);

            var now = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified);
            var settlement = new Settlement
            {
                GroupId = payer.GroupId,
                PaidBy = payer.UserId,
                PaidTo = receiver.UserId,
                Amount = amount,
                CreatedAt = now,
                RecordedBy = recordedBy
            };
            _context.Settlements.Add(settlement);

            _context.ActivityLogs.Add(new ActivityLog
            {
                GroupId = payer.GroupId,
                UserId = payer.UserId,
                ActionType = "SettleUp",
                Description = $"Paid {amount}",
                Amount = amount,
                CreatedAt = now
            });
            return settlement;
        }

        /// <summary>
        /// Takes back a recorded payment: its two balances go back by the amount. Any member of the group can, like
        /// deleting an expense.
        /// </summary>
        [HttpDelete("{settlementId:int}")]
        [Idempotent]
        public Task<IActionResult> UndoSettleUp(int settlementId) => TakeBackAsync([settlementId]);

        /// <summary>Takes back the payments of one <see cref="SettlePerson"/>, by the same rules: all of them or none.</summary>
        [HttpPost("settle-person/undo")]
        [Idempotent]
        public Task<IActionResult> UndoSettlePerson([FromBody] UndoSettlePersonDTO dto) => TakeBackAsync([.. dto.SettlementIds.Distinct()]);

        private async Task<IActionResult> TakeBackAsync(List<int> settlementIds)
        {
            // One in a group the caller isn't in is like one that doesn't exist, so that nobody can find out which ids do
            var callerId = HttpContext.GetCurrentUserId();
            var payments = _context.Settlements.Where(s =>
                settlementIds.Contains(s.Id) && s.Group.GroupMembers.Any(gm => gm.UserId == callerId));

            // Before the lock, so outsiders can't hold up a group
            var found = await payments.Select(s => new { s.GroupId, s.PaidBy, s.PaidTo }).ToListAsync();
            if (found.Count != settlementIds.Count)
                return NotFound("Payment not found");
            if (found.DistinctBy(s => (Math.Min(s.PaidBy, s.PaidTo), Math.Max(s.PaidBy, s.PaidTo))).Count() > 1)
                return BadRequest("These payments are not between the same two people");
            var groupIds = found.Select(s => s.GroupId).Distinct().ToList();

            using var tx = await _context.Database.BeginTransactionAsync();
            await _context.LockGroupsAsync(groupIds);

            // Read under the lock: of two undos at once, the second finds nothing, and neither does someone removed meanwhile
            var settlements = await payments.OrderBy(s => s.Id).ToListAsync();
            if (settlements.Count != settlementIds.Count)
                return NotFound("Payment not found");

            var members = (await _context.GroupMembers
                .Where(gm => groupIds.Contains(gm.GroupId))
                .Select(gm => new { gm.GroupId, gm.UserId })
                .ToListAsync()).ToLookup(gm => gm.GroupId, gm => gm.UserId);

            foreach (var group in settlements.GroupBy(s => s.GroupId))
            {
                if (await _context.FormerMembersErrorAsync("payment", group.SelectMany(s => new[] { s.PaidBy, s.PaidTo }), members[group.Key].ToHashSet()) is { } formerError)
                    return BadRequest(formerError);
            }

            if (!await _context.TryApplyBalanceChangesAsync(
                settlements.SelectMany(s => new[] { (s.GroupId, s.PaidBy, -s.Amount), (s.GroupId, s.PaidTo, s.Amount) })))
                return BadRequest(Helper.BalanceLimitError);

            _context.Settlements.RemoveRange(settlements);
            _context.ActivityLogs.AddRange(settlements.Select(settlement => new ActivityLog
            {
                GroupId = settlement.GroupId,
                UserId = callerId,
                ActionType = "UndoSettleUp",
                Amount = settlement.Amount,
                CreatedAt = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified)
            }));

            await _context.SaveChangesAsync();
            await tx.CommitAsync();

            return Ok(new { success = true, message = "Payment taken back" });
        }
    }
}
