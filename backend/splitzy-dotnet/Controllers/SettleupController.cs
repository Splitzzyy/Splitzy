using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using splitzy_dotnet.DTO;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Models;
using splitzy_dotnet.Services.Push;
using System.Globalization;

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

            // Apply settlement
            payer.NetBalance = Helper.Normalize(payer.NetBalance + amount);
            receiver.NetBalance = Helper.Normalize(receiver.NetBalance - amount);

            var settlement = new Settlement
            {
                GroupId = dto.GroupId,
                PaidBy = dto.PaidByUserId,
                PaidTo = dto.PaidToUserId,
                Amount = amount,
                CreatedAt = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified)
            };
            _context.Settlements.Add(settlement);

            _context.ActivityLogs.Add(new ActivityLog
            {
                GroupId = dto.GroupId,
                UserId = dto.PaidByUserId,
                ActionType = "SettleUp",
                Description = $"Paid {amount}",
                Amount = amount,
                CreatedAt = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified)
            });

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
        /// Takes back a recorded payment: its two balances go back by the amount. Any member of the group can, like
        /// deleting an expense.
        /// </summary>
        [HttpDelete("{settlementId:int}")]
        [Idempotent]
        public async Task<IActionResult> UndoSettleUp(int settlementId)
        {
            var groupId = await _context.Settlements
                .Where(s => s.Id == settlementId)
                .Select(s => (int?)s.GroupId)
                .FirstOrDefaultAsync();
            if (groupId == null)
                return NotFound("Payment not found");

            // Before the lock, so outsiders can't hold up a group
            var callerId = HttpContext.GetCurrentUserId();
            if (!await _context.GroupMembers.AnyAsync(gm => gm.GroupId == groupId && gm.UserId == callerId))
                return Forbid();

            using var tx = await _context.Database.BeginTransactionAsync();
            await _context.LockGroupAsync(groupId.Value);

            // Read under the lock: of two undos at once, the second finds nothing
            var settlement = await _context.Settlements.FirstOrDefaultAsync(s => s.Id == settlementId);
            if (settlement == null)
                return NotFound("Payment not found");

            var memberIds = await _context.GroupMembers
                .Where(gm => gm.GroupId == groupId)
                .Select(gm => gm.UserId)
                .ToHashSetAsync();
            if (!memberIds.Contains(callerId))
                return Forbid();

            if (await _context.FormerMembersErrorAsync("payment", [settlement.PaidBy, settlement.PaidTo], memberIds) is { } formerError)
                return BadRequest(formerError);

            if (!await _context.TryApplyBalanceChangesAsync(settlement.GroupId,
                [(settlement.PaidBy, -settlement.Amount), (settlement.PaidTo, settlement.Amount)]))
                return BadRequest(Helper.BalanceLimitError);

            _context.Settlements.Remove(settlement);

            _context.ActivityLogs.Add(new ActivityLog
            {
                GroupId = settlement.GroupId,
                UserId = callerId,
                ActionType = "UndoSettleUp",
                Description = $"a payment of ₹{settlement.Amount.ToString("N2", IndianNumbers)}",
                Amount = settlement.Amount,
                CreatedAt = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified)
            });

            await _context.SaveChangesAsync();
            await tx.CommitAsync();

            return Ok(new { success = true, message = "Payment taken back" });
        }

        /// <summary>1,23,456.00, whatever cultures the machine has.</summary>
        private static readonly NumberFormatInfo IndianNumbers = new() { NumberGroupSizes = [3, 2] };
    }
}
