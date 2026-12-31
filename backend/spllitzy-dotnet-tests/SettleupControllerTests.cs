using Microsoft.AspNetCore.Mvc;
using splitzy_dotnet.Controllers;
using splitzy_dotnet.DTO;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Models;
using System.Text.Json;

namespace spllitzy_dotnet_tests
{
    [TestFixture]
    public class SettleupControllerTests
    {
        private SplitzyContext _context;
        private SettleupController _controller;

        [SetUp]
        public void Setup()
        {
            _context = TestHelper.CreateTestContext();
            _controller = new SettleupController(_context);
        }

        [TearDown]
        public void TearDown()
        {
            _context?.Dispose();
        }

        [Test]
        public async Task SettleUp_WithValidData_ShouldReturn200Ok()
        {
            await TestHelper.SeedTestDataAsync(_context);
            var group = _context.Groups.First();
            var users = _context.Users.Take(2).ToList();

            var payerBalance = _context.GroupBalances.FirstOrDefault(gb => gb.GroupId == group.GroupId && gb.UserId == users[0].UserId);
            var receiverBalance = _context.GroupBalances.FirstOrDefault(gb => gb.GroupId == group.GroupId && gb.UserId == users[1].UserId);

            if (payerBalance != null) payerBalance.NetBalance = -100;
            if (receiverBalance != null) receiverBalance.NetBalance = 100;
            _context.SaveChanges();

            var settleUpDto = new SettleUpDTO
            {
                GroupId = group.GroupId,
                PaidByUserId = users[0].UserId,
                PaidToUserId = users[1].UserId,
                Amount = 50
            };

            TestHelper.SetCaller(_controller, users[0].UserId);
            var result = await _controller.SettleUp(settleUpDto);
            Assert.That(result, Is.TypeOf<OkObjectResult>());
        }

        [Test]
        public async Task SettleUp_CallerNotMember_Returns403()
        {
            await TestHelper.SeedTestDataAsync(_context);
            var group = _context.Groups.First();
            var users = _context.Users.Take(2).ToList();
            var outsider = TestHelper.CreateTestUser("outsider@example.com", "Outsider");
            _context.Users.Add(outsider);
            await _context.SaveChangesAsync();

            TestHelper.SetCaller(_controller, outsider.UserId);
            var result = await _controller.SettleUp(new SettleUpDTO
            {
                GroupId = group.GroupId,
                PaidByUserId = users[1].UserId,
                PaidToUserId = users[0].UserId,
                Amount = 10
            });

            Assert.That(result, Is.TypeOf<ForbidResult>());
            Assert.That(_context.Settlements.Count(), Is.EqualTo(0));
        }

        [Test]
        public async Task SettleUp_WithZeroAmount_ShouldReturn400BadRequest()
        {
            var settleUpDto = new SettleUpDTO
            {
                GroupId = 1,
                PaidByUserId = 1,
                PaidToUserId = 2,
                Amount = 0
            };

            var result = await _controller.SettleUp(settleUpDto);
            Assert.That(result, Is.TypeOf<BadRequestObjectResult>());
        }

        [Test]
        public async Task SettleUp_WithSamePayerAndReceiver_ShouldReturn400BadRequest()
        {
            var settleUpDto = new SettleUpDTO
            {
                GroupId = 1,
                PaidByUserId = 1,
                PaidToUserId = 1,
                Amount = 50
            };

            var result = await _controller.SettleUp(settleUpDto);
            Assert.That(result, Is.TypeOf<BadRequestObjectResult>());
        }

        // ---------- #259: taking a payment back ----------

        /// <summary>A group with these balances; the first person is the caller. Returns the ids in that order.</summary>
        private async Task<(int Group, int[] People)> SeedBalancesAsync(params decimal[] balances)
        {
            var group = TestHelper.CreateTestGroup("Trip");
            var users = balances.Select((_, i) => TestHelper.CreateTestUser($"p{i}@example.com", $"P{i}")).ToList();
            _context.Add(group);
            _context.AddRange(users);
            await _context.SaveChangesAsync();
            _context.AddRange(users.Select(u => TestHelper.CreateTestGroupMember(group.GroupId, u.UserId)));
            _context.AddRange(users.Zip(balances, (u, b) => TestHelper.CreateTestGroupBalance(group.GroupId, u.UserId, b)));
            await _context.SaveChangesAsync();
            TestHelper.SetCaller(_controller, users[0].UserId);
            return (group.GroupId, [.. users.Select(u => u.UserId)]);
        }

        private async Task<int> SettleAsync(int group, int from, int to, decimal amount)
        {
            var result = await _controller.SettleUp(new SettleUpDTO { GroupId = group, PaidByUserId = from, PaidToUserId = to, Amount = amount });
            Assert.That(result, Is.TypeOf<OkObjectResult>(), (result as ObjectResult)?.Value?.ToString());
            return JsonSerializer.SerializeToElement(((OkObjectResult)result).Value).GetProperty("settlementId").GetInt32();
        }

        private decimal[] Balances(int group)
        {
            var balances = _context.GroupBalances.Where(b => b.GroupId == group).OrderBy(b => b.UserId).Select(b => b.NetBalance).ToArray();
            Assert.That(balances.Sum(), Is.Zero, "the group's balances add up to 0");
            return balances;
        }

        [TestCase(0, 1, 100)] // the caller's whole debt
        [TestCase(0, 1, 33.33)] // part of it
        [TestCase(2, 1, 20.05)] // between two other people
        public async Task UndoSettleUp_PutsEveryBalanceBack(int from, int to, decimal amount)
        {
            var (group, people) = await SeedBalancesAsync(-100m, 150.05m, -50.05m);

            var payment = await SettleAsync(group, people[from], people[to], amount);
            Assert.That(_context.Settlements.Single().Id, Is.EqualTo(payment));
            Assert.That(Balances(group), Is.Not.EqualTo(new[] { -100m, 150.05m, -50.05m }));

            Assert.That(await _controller.UndoSettleUp(payment), Is.TypeOf<OkObjectResult>());

            Assert.That(Balances(group), Is.EqualTo(new[] { -100m, 150.05m, -50.05m }));
            Assert.That(_context.Settlements, Is.Empty);
            var log = _context.ActivityLogs.OrderBy(a => a.Id).Last();
            Assert.That((log.ActionType, log.GroupId, log.UserId, log.Amount, log.ExpenseId), Is.EqualTo(("UndoSettleUp", group, people[0], (decimal?)amount, (int?)null)));
        }

        [Test]
        public async Task UndoSettleUp_AfterMoreExpensesAndPayments_TakesBackOnlyItsOwnAmount()
        {
            var (group, people) = await SeedBalancesAsync(-100m, 100m, 0m);
            var expenses = new ExpenseController(_context);
            TestHelper.SetCaller(expenses, people[2]);

            var first = await SettleAsync(group, people[0], people[1], 60m);
            Assert.That(await expenses.AddExpense(new CreateExpenseDto
            {
                GroupId = group, Name = "Dinner", Amount = 100, PaidByUserId = people[2], SplitDetails = [.. people.Select(p => new SplitDetailDto { UserId = p, Amount = 100m / 3 })]
            }), Is.TypeOf<OkObjectResult>());
            await SettleAsync(group, people[0], people[2], 10m);
            var before = Balances(group);

            Assert.That(await _controller.UndoSettleUp(first), Is.TypeOf<OkObjectResult>());

            Assert.That(Balances(group), Is.EqualTo(new[] { before[0] - 60m, before[1] + 60m, before[2] }));
            Assert.That(_context.Settlements.Single().Amount, Is.EqualTo(10m));
        }

        [Test]
        public async Task UndoSettleUp_ASecondTime_IsNotFound_AndChangesNothing()
        {
            var (group, people) = await SeedBalancesAsync(-100m, 100m);
            var payment = await SettleAsync(group, people[0], people[1], 60m);
            await _controller.UndoSettleUp(payment);

            Assert.That(await _controller.UndoSettleUp(payment), Is.TypeOf<NotFoundObjectResult>());
            Assert.That(await _controller.UndoSettleUp(99999), Is.TypeOf<NotFoundObjectResult>());

            Assert.That(Balances(group), Is.EqualTo(new[] { -100m, 100m }));
            Assert.That(_context.ActivityLogs.Count(a => a.ActionType == "UndoSettleUp"), Is.EqualTo(1));
        }

        [Test]
        public async Task UndoSettleUp_CallerNotMember_Returns404()
        {
            var (group, people) = await SeedBalancesAsync(-100m, 100m);
            var payment = await SettleAsync(group, people[0], people[1], 60m);
            var outsider = TestHelper.CreateTestUser("outsider@example.com", "Outsider");
            _context.Add(outsider);
            await _context.SaveChangesAsync();
            TestHelper.SetCaller(_controller, outsider.UserId);

            Assert.That(await _controller.UndoSettleUp(payment), Is.TypeOf<NotFoundObjectResult>(), "as if there was no such payment");

            Assert.That(Balances(group), Is.EqualTo(new[] { -40m, 40m }));
            Assert.That(_context.Settlements.Count(), Is.EqualTo(1));
        }

        [TestCase(0, "P0")]
        [TestCase(1, "P1")]
        public async Task UndoSettleUp_WhenThePayerOrReceiverLeft_IsRefused(int leaving, string name)
        {
            var (group, people) = await SeedBalancesAsync(-100m, 100m, 0m);
            var payment = await SettleAsync(group, people[0], people[1], 100m);
            _context.RemoveRange(_context.GroupMembers.Where(m => m.UserId == people[leaving]));
            _context.RemoveRange(_context.GroupBalances.Where(b => b.UserId == people[leaving]));
            await _context.SaveChangesAsync();
            TestHelper.SetCaller(_controller, people[2]);

            var result = await _controller.UndoSettleUp(payment);

            Assert.That((result as BadRequestObjectResult)?.Value, Is.EqualTo($"{name} is no longer in this group. Add them back to change this payment."));
            Assert.That(Balances(group), Is.EqualTo(new[] { 0m, 0m }), "and no new balance for who left");
            Assert.That(_context.Settlements.Count(), Is.EqualTo(1));
        }

        [Test]
        public async Task UndoSettleUp_PastTheBalanceLimit_IsRefused()
        {
            var (group, people) = await SeedBalancesAsync(-10m, 10m);
            var payment = await SettleAsync(group, people[0], people[1], 10m);
            foreach (var balance in _context.GroupBalances)
                balance.NetBalance = balance.UserId == people[0] ? -Helper.MaxAmount : Helper.MaxAmount;
            await _context.SaveChangesAsync();

            var result = await _controller.UndoSettleUp(payment);

            Assert.That((result as BadRequestObjectResult)?.Value, Is.EqualTo("This would take a balance past 99,999,999.99"));
            Assert.That(Balances(group), Is.EqualTo(new[] { -Helper.MaxAmount, Helper.MaxAmount }));
            Assert.That(_context.Settlements.Count(), Is.EqualTo(1));
        }
    }
}
