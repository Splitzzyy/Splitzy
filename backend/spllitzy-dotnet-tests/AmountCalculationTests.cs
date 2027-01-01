using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Text.Json;
using splitzy_dotnet.Controllers;
using splitzy_dotnet.DTO;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Models;
using splitzy_dotnet.Services.Interfaces;

namespace spllitzy_dotnet_tests
{
    /// <summary>
    /// Paise-exact money: split allocation, expense add/update/delete, settle-up, simplifier and dashboard.
    /// Invariant checked throughout: a group's balances add up to exactly 0 and match its expenses and settlements.
    /// </summary>
    [TestFixture]
    public class AmountCalculationTests
    {
        private SplitzyContext _context;
        private Group _group;
        private int _a, _b, _c;

        [SetUp]
        public async Task Setup()
        {
            _context = TestHelper.CreateTestContext();

            var users = new[] { "a", "b", "c" }
                .Select(n => TestHelper.CreateTestUser($"{n}@example.com", n.ToUpper()))
                .ToArray();
            _context.Users.AddRange(users);
            _group = TestHelper.CreateTestGroup();
            _context.Groups.Add(_group);
            await _context.SaveChangesAsync();

            _context.GroupMembers.AddRange(users.Select(u => TestHelper.CreateTestGroupMember(_group.GroupId, u.UserId)));
            await _context.SaveChangesAsync();

            (_a, _b, _c) = (users[0].UserId, users[1].UserId, users[2].UserId);
        }

        [TearDown]
        public void TearDown() => _context?.Dispose();

        // ---------- helpers ----------

        private ExpenseController Expenses(int caller)
        {
            var controller = new ExpenseController(_context);
            TestHelper.SetCaller(controller, caller);
            return controller;
        }

        private SettleupController Settle(int caller)
        {
            var controller = new SettleupController(_context);
            TestHelper.SetCaller(controller, caller);
            return controller;
        }

        private static List<SplitDetailDto> Splits(params (int user, decimal amount)[] shares) =>
            shares.Select(s => new SplitDetailDto { UserId = s.user, Amount = s.amount }).ToList();

        /// <summary>What web and Android sent before this fix: everyone gets round(total / n, 2).</summary>
        private static List<SplitDetailDto> NaiveEqual(decimal total, params int[] users) =>
            users.Select(u => new SplitDetailDto { UserId = u, Amount = Math.Round(total / users.Length, 2) }).ToList();

        private async Task<int> AddAsync(decimal amount, int paidBy, List<SplitDetailDto> splits)
        {
            var result = await Expenses(paidBy).AddExpense(new CreateExpenseDto
            {
                GroupId = _group.GroupId,
                PaidByUserId = paidBy,
                Amount = amount,
                Name = "Expense",
                SplitDetails = splits
            });
            Assert.That(result, Is.TypeOf<OkObjectResult>(), () => (result as ObjectResult)?.Value?.ToString());
            return _context.Expenses.Max(e => e.ExpenseId);
        }

        private decimal Balance(int user) =>
            _context.GroupBalances.AsNoTracking().SingleOrDefault(b => b.GroupId == _group.GroupId && b.UserId == user)?.NetBalance ?? 0;

        /// <summary>Balances sum to exactly zero and equal what expenses and settlements imply.</summary>
        private void AssertBalancesConsistent()
        {
            var balances = _context.GroupBalances.AsNoTracking().Where(b => b.GroupId == _group.GroupId).ToList();
            Assert.That(balances.Sum(b => b.NetBalance), Is.EqualTo(0m), "balances must be zero-sum");

            var expenses = _context.Expenses.AsNoTracking().Include(e => e.ExpenseSplits).Where(e => e.GroupId == _group.GroupId).ToList();
            var settlements = _context.Settlements.AsNoTracking().Where(s => s.GroupId == _group.GroupId).ToList();

            foreach (var expense in expenses)
                Assert.That(expense.ExpenseSplits.Sum(s => s.OwedAmount), Is.EqualTo(expense.Amount), $"splits of expense {expense.ExpenseId}");

            foreach (var user in new[] { _a, _b, _c })
            {
                var expected = expenses.Where(e => e.PaidByUserId == user).Sum(e => e.Amount)
                             - expenses.SelectMany(e => e.ExpenseSplits).Where(s => s.UserId == user).Sum(s => s.OwedAmount)
                             + settlements.Where(s => s.PaidBy == user).Sum(s => s.Amount)
                             - settlements.Where(s => s.PaidTo == user).Sum(s => s.Amount);
                Assert.That(Balance(user), Is.EqualTo(expected), $"balance of user {user}");
            }
        }

        // ---------- AllocateSplits ----------

        [Test]
        public void Allocate_ExactShares_Unchanged()
        {
            var result = Helper.AllocateSplits(100m, Splits((1, 50m), (2, 30m), (3, 20m)))!;
            Assert.That(result.Select(s => s.Amount), Is.EqualTo(new[] { 50m, 30m, 20m }));
        }

        [TestCase(200, 3)]  // 66.67 × 3 = 200.01
        [TestCase(100, 3)]  // 33.33 × 3 = 99.99
        [TestCase(100, 6)]  // 16.67 × 6 = 100.02 (was rejected)
        [TestCase(10, 7)]   // 1.43 × 7 = 10.01
        [TestCase(1000, 9)] // 111.11 × 9 = 999.99
        [TestCase(0.05, 3)] // 0.02 × 3 = 0.06
        public void Allocate_NaiveEqualShares_SumExactlyAndDifferByAtMostOnePaisa(decimal total, int people)
        {
            var naive = NaiveEqual(total, Enumerable.Range(1, people).ToArray());

            var result = Helper.AllocateSplits(total, naive)!;

            Assert.That(result.Sum(s => s.Amount), Is.EqualTo(total));
            Assert.That(result.Max(s => s.Amount) - result.Min(s => s.Amount), Is.LessThanOrEqualTo(0.01m));
            Assert.That(result.All(s => s.Amount == Math.Round(s.Amount, 2)), Is.True, "whole paise only");
        }

        [Test]
        public void Allocate_ThreeDecimalShares_RoundToPaiseAndSum()
        {
            var result = Helper.AllocateSplits(100m, Splits((1, 33.333m), (2, 33.333m), (3, 33.334m)))!;
            Assert.That(result.Sum(s => s.Amount), Is.EqualTo(100m));
        }

        [Test]
        public void Allocate_RoundingGoesToLargestShareFirst_DeterministicByUser()
        {
            // 66.67 × 3 = 200.01 → one paisa back from the first of the (equal) largest shares
            var result = Helper.AllocateSplits(200m, NaiveEqual(200m, 3, 1, 2))!;
            Assert.That(result.Single(s => s.UserId == 1).Amount, Is.EqualTo(66.66m));
            Assert.That(result.Where(s => s.UserId != 1).Select(s => s.Amount), Is.All.EqualTo(66.67m));

            // Unequal: the paisa goes to the largest share
            var unequal = Helper.AllocateSplits(100m, Splits((1, 10m), (2, 89.99m)))!;
            Assert.That(unequal.Single(s => s.UserId == 2).Amount, Is.EqualTo(90m));
        }

        [Test]
        public void Allocate_ZeroShareStaysZero()
        {
            var result = Helper.AllocateSplits(10m, Splits((1, 3.33m), (2, 3.33m), (3, 3.33m), (4, 0m)))!;
            Assert.That(result.Single(s => s.UserId == 4).Amount, Is.EqualTo(0m));
            Assert.That(result.Sum(s => s.Amount), Is.EqualTo(10m));
        }

        [Test]
        public void Allocate_OnePaisaSplitThreeWays_GivesItToOnePerson()
        {
            var result = Helper.AllocateSplits(0.01m, NaiveEqual(0.01m, 1, 2, 3))!; // each rounds to 0.00
            Assert.That(result.Select(s => s.Amount).OrderBy(a => a), Is.EqualTo(new[] { 0m, 0m, 0.01m }));
        }

        [TestCase(100, new[] { 50.0, 49.0 })]         // ₹1 short
        [TestCase(100, new[] { 33.33, 33.33 })]       // a whole share missing
        [TestCase(10, new[] { 5.0, 5.03 })]           // 3 paise over with 2 shares
        public void Allocate_BeyondRounding_Rejected(decimal total, double[] shares)
        {
            var splits = shares.Select((a, i) => new SplitDetailDto { UserId = i + 1, Amount = (decimal)a }).ToList();
            Assert.That(Helper.AllocateSplits(total, splits), Is.Null);
        }

        [Test]
        public void Allocate_DoesNotModifyInput()
        {
            var input = NaiveEqual(200m, 1, 2, 3);
            Helper.AllocateSplits(200m, input);
            Assert.That(input.Select(s => s.Amount), Is.All.EqualTo(66.67m));
        }

        // ---------- AddExpense ----------

        [Test]
        public async Task AddExpense_OldClientEqualSplit_100By6_IsAcceptedAndExact()
        {
            // Six members so 100/6 is possible
            var extra = Enumerable.Range(0, 3).Select(i => TestHelper.CreateTestUser($"x{i}@example.com", $"X{i}")).ToList();
            _context.Users.AddRange(extra);
            await _context.SaveChangesAsync();
            _context.GroupMembers.AddRange(extra.Select(u => TestHelper.CreateTestGroupMember(_group.GroupId, u.UserId)));
            await _context.SaveChangesAsync();

            var all = new[] { _a, _b, _c }.Concat(extra.Select(u => u.UserId)).ToArray();
            var id = await AddAsync(100m, _a, NaiveEqual(100m, all));

            var expense = _context.Expenses.Include(e => e.ExpenseSplits).Single(e => e.ExpenseId == id);
            Assert.That(expense.ExpenseSplits.Sum(s => s.OwedAmount), Is.EqualTo(100m));
            Assert.That(_context.GroupBalances.Where(b => b.GroupId == _group.GroupId).Sum(b => b.NetBalance), Is.EqualTo(0m));
        }

        [Test]
        public async Task AddExpense_200By3_BalancesExact()
        {
            await AddAsync(200m, _a, NaiveEqual(200m, _a, _b, _c));

            Assert.That(Balance(_a), Is.EqualTo(133.34m)); // A's own share absorbed the paisa: 200 - 66.66
            Assert.That(Balance(_b), Is.EqualTo(-66.67m));
            Assert.That(Balance(_c), Is.EqualTo(-66.67m));
            AssertBalancesConsistent();
        }

        [Test]
        public async Task AddExpense_PayerNotInSplit_PayerGetsFullAmount()
        {
            await AddAsync(90m, _a, Splits((_b, 45m), (_c, 45m)));

            Assert.That(Balance(_a), Is.EqualTo(90m));
            Assert.That(Balance(_b), Is.EqualTo(-45m));
            AssertBalancesConsistent();
        }

        [Test]
        public async Task AddExpense_PayerIsOnlyParticipant_NoOneOwes()
        {
            await AddAsync(250.75m, _a, Splits((_a, 250.75m)));

            Assert.That(Balance(_a), Is.EqualTo(0m));
            AssertBalancesConsistent();
        }

        [Test]
        public async Task AddExpense_AmountWithThreeDecimals_RoundedHalfUp()
        {
            await AddAsync(100.005m, _a, Splits((_a, 50m), (_b, 50m)));

            var expense = _context.Expenses.Include(e => e.ExpenseSplits).Single();
            Assert.That(expense.Amount, Is.EqualTo(100.01m));
            Assert.That(expense.ExpenseSplits.Sum(s => s.OwedAmount), Is.EqualTo(100.01m));
            AssertBalancesConsistent();
        }

        [TestCase(0, "Amount must be greater than 0")]
        [TestCase(-10, "Amount must be greater than 0")]
        [TestCase(0.004, "Amount must be greater than 0")] // rounds to ₹0.00
        public async Task AddExpense_NonPositiveAmount_Rejected(decimal amount, string message)
        {
            var result = await Expenses(_a).AddExpense(new CreateExpenseDto
            {
                GroupId = _group.GroupId, PaidByUserId = _a, Amount = amount, Name = "X",
                SplitDetails = Splits((_a, amount))
            });

            Assert.That((result as BadRequestObjectResult)?.Value, Is.EqualTo(message));
            Assert.That(_context.Expenses.Any(), Is.False);
        }

        [Test]
        public async Task AddExpense_NegativeShare_Rejected()
        {
            var result = await Expenses(_a).AddExpense(new CreateExpenseDto
            {
                GroupId = _group.GroupId, PaidByUserId = _a, Amount = 100m, Name = "X",
                SplitDetails = Splits((_a, 120m), (_b, -20m))
            });

            Assert.That((result as BadRequestObjectResult)?.Value, Is.EqualTo("Split amounts cannot be negative"));
        }

        [Test]
        public async Task AddExpense_SameMemberTwice_Rejected()
        {
            var result = await Expenses(_a).AddExpense(new CreateExpenseDto
            {
                GroupId = _group.GroupId, PaidByUserId = _a, Amount = 100m, Name = "X",
                SplitDetails = Splits((_b, 50m), (_b, 50m))
            });

            Assert.That((result as BadRequestObjectResult)?.Value, Is.EqualTo("Each member can appear only once in the split"));
        }

        [Test]
        public async Task AddExpense_SharesFarFromTotal_Rejected()
        {
            var result = await Expenses(_a).AddExpense(new CreateExpenseDto
            {
                GroupId = _group.GroupId, PaidByUserId = _a, Amount = 100m, Name = "X",
                SplitDetails = Splits((_a, 50m), (_b, 49m))
            });

            Assert.That((result as BadRequestObjectResult)?.Value, Is.EqualTo("Split total mismatch"));
            Assert.That(_context.GroupBalances.Any(), Is.False);
        }

        [Test]
        public async Task ManyExpenses_AwkwardAmounts_StayZeroSum()
        {
            var amounts = new[] { 0.01m, 0.02m, 1m, 10.10m, 99.99m, 333.33m, 1234.56m, 100m, 7m, 298.09m };
            var payers = new[] { _a, _b, _c };

            for (var i = 0; i < amounts.Length; i++)
                await AddAsync(amounts[i], payers[i % 3], NaiveEqual(amounts[i], _a, _b, _c));

            AssertBalancesConsistent();
        }

        // ---------- UpdateExpense / DeleteExpense ----------

        [Test]
        public async Task UpdateExpense_ChangeAmountPayerAndSplits_StaysExact()
        {
            var id = await AddAsync(200m, _a, NaiveEqual(200m, _a, _b, _c));

            var result = await Expenses(_b).UpdateExpense(new UpdateExpenseDto
            {
                ExpenseId = id, GroupId = _group.GroupId, PaidByUserId = _b, Amount = 100m, Name = "Changed",
                SplitDetails = NaiveEqual(100m, _a, _b, _c) // 33.33 × 3 = 99.99
            });

            Assert.That(result, Is.TypeOf<OkObjectResult>());
            Assert.That(Balance(_b), Is.EqualTo(66.67m)); // 100 - 33.33 (the extra paisa went to A, lowest id)
            Assert.That(Balance(_a), Is.EqualTo(-33.34m));
            AssertBalancesConsistent();
        }

        [Test]
        public async Task UpdateExpense_InvalidSplit_RejectedAndBalancesUntouched()
        {
            var id = await AddAsync(200m, _a, NaiveEqual(200m, _a, _b, _c));
            var before = new[] { Balance(_a), Balance(_b), Balance(_c) };

            var result = await Expenses(_a).UpdateExpense(new UpdateExpenseDto
            {
                ExpenseId = id, GroupId = _group.GroupId, PaidByUserId = _a, Amount = 100m, Name = "X",
                SplitDetails = Splits((_a, 10m))
            });

            Assert.That(result, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(new[] { Balance(_a), Balance(_b), Balance(_c) }, Is.EqualTo(before));
        }

        [Test]
        public async Task UpdateExpense_NullSplits_Returns400NotCrash()
        {
            var id = await AddAsync(50m, _a, Splits((_a, 25m), (_b, 25m)));

            var result = await Expenses(_a).UpdateExpense(new UpdateExpenseDto
            {
                ExpenseId = id, GroupId = _group.GroupId, PaidByUserId = _a, Amount = 50m, Name = "X",
                SplitDetails = null!
            });

            Assert.That(result, Is.TypeOf<BadRequestObjectResult>());
        }

        [Test]
        public async Task AddUpdateDelete_EverythingBackToZero()
        {
            var first = await AddAsync(298.09m, _a, NaiveEqual(298.09m, _a, _b, _c));
            var second = await AddAsync(282.11m, _b, NaiveEqual(282.11m, _a, _b, _c));
            await Expenses(_c).UpdateExpense(new UpdateExpenseDto
            {
                ExpenseId = first, GroupId = _group.GroupId, PaidByUserId = _c, Amount = 10m, Name = "X",
                SplitDetails = NaiveEqual(10m, _a, _b, _c)
            });
            AssertBalancesConsistent();

            await Expenses(_a).DeleteExpense(first);
            await Expenses(_a).DeleteExpense(second);

            Assert.That(new[] { Balance(_a), Balance(_b), Balance(_c) }, Is.All.EqualTo(0m));
        }

        /// <summary>
        /// #200: hundreds of random fractional adds (100/3, 10/7 ...), edits, deletes and partial settlements
        /// through the real endpoints; the group stays zero-sum and consistent after every step.
        /// </summary>
        [Test]
        public async Task RandomAddsEditsDeletesAndSettlements_StayZeroSumAfterEveryStep()
        {
            var rng = new Random(200);
            var users = new[] { _a, _b, _c };
            decimal RandomAmount() => rng.Next(1, 100_000) / (rng.Next(2) == 0 ? 100m : 3m); // some > 2 decimals

            List<SplitDetailDto> RandomSplits(decimal amount)
            {
                var sharing = users.Where(_ => rng.Next(3) > 0).DefaultIfEmpty(_b).ToArray();
                return NaiveEqual(Helper.Normalize(amount), sharing);
            }

            for (var step = 0; step < 300; step++)
            {
                var ids = _context.Expenses.Select(e => e.ExpenseId).ToList();
                var caller = users[rng.Next(3)];
                switch (rng.Next(4))
                {
                    case 0 when ids.Count > 0:
                        var amount = RandomAmount();
                        Assert.That(await Expenses(caller).UpdateExpense(new UpdateExpenseDto
                        {
                            ExpenseId = ids[rng.Next(ids.Count)], GroupId = _group.GroupId, PaidByUserId = caller,
                            Amount = amount, Name = "Edited", SplitDetails = RandomSplits(amount)
                        }), Is.TypeOf<OkObjectResult>());
                        break;
                    case 1 when ids.Count > 0:
                        Assert.That(await Expenses(caller).DeleteExpense(ids[rng.Next(ids.Count)]), Is.TypeOf<OkObjectResult>());
                        break;
                    case 2:
                        var debtor = users.FirstOrDefault(u => Balance(u) < 0);
                        var creditor = users.FirstOrDefault(u => Balance(u) > 0);
                        if (debtor == 0 || creditor == 0)
                            break;
                        var max = Math.Min(-Balance(debtor), Balance(creditor));
                        var pay = rng.Next(2) == 0 ? max : Math.Max(0.01m, Helper.Normalize(max / 3));
                        Assert.That(await Settle(debtor).SettleUp(new SettleUpDTO
                        {
                            GroupId = _group.GroupId, PaidByUserId = debtor, PaidToUserId = creditor, Amount = pay
                        }), Is.TypeOf<OkObjectResult>());
                        break;
                    default:
                        var added = RandomAmount();
                        await AddAsync(added, caller, RandomSplits(added));
                        break;
                }

                AssertBalancesConsistent();
            }
        }

        // ---------- #200: repairing splits saved by the API before #186 ----------

        /// <summary>
        /// Writes an expense the way the API did before #186: shares stored as sent (allowed to miss the amount by
        /// ±0.01), payer credited the full amount, every share debited, so the group no longer sums to zero.
        /// </summary>
        private async Task<int> AddLegacyAsync(int groupId, decimal amount, int paidBy, params (int user, decimal owed)[] shares)
        {
            var expense = new Expense
            {
                Name = "Legacy", Amount = amount, GroupId = groupId, PaidByUserId = paidBy, UpdatedByUserId = paidBy,
                SplitPer = "[]", CreatedAt = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified)
            };
            _context.Expenses.Add(expense);
            await _context.SaveChangesAsync();

            _context.ExpenseSplits.AddRange(shares.Select(s => new ExpenseSplit { ExpenseId = expense.ExpenseId, UserId = s.user, OwedAmount = s.owed }));
            _context.ExpensePayers.Add(new ExpensePayer { ExpenseId = expense.ExpenseId, UserId = paidBy, PaidAmount = amount });

            var changes = shares.Select(s => (s.user, change: -s.owed)).Append((paidBy, amount))
                .GroupBy(c => c.Item1, c => c.Item2);
            foreach (var (user, change) in changes.Select(g => (g.Key, g.Sum())))
            {
                var balance = _context.GroupBalances.SingleOrDefault(b => b.GroupId == groupId && b.UserId == user);
                if (balance == null)
                    _context.GroupBalances.Add(balance = new GroupBalance { GroupId = groupId, UserId = user });
                balance.NetBalance += change;
            }
            await _context.SaveChangesAsync();
            _context.ChangeTracker.Clear();
            return expense.ExpenseId;
        }

        private Task<int> RepairAsync() => _context.RepairSplitRemainders(NullLogger.Instance);

        private decimal GroupSum(int groupId) =>
            _context.GroupBalances.AsNoTracking().Where(b => b.GroupId == groupId).Sum(b => b.NetBalance);

        private Dictionary<int, decimal> Shares(int expenseId) =>
            _context.ExpenseSplits.AsNoTracking().Where(s => s.ExpenseId == expenseId).ToDictionary(s => s.UserId, s => s.OwedAmount);

        private GroupController Groups(int caller)
        {
            var controller = new GroupController(_context, new Mock<ILogger<GroupController>>().Object, new Mock<IMessageProducer>().Object);
            TestHelper.SetCaller(controller, caller);
            return controller;
        }

        [Test]
        public async Task Repair_LegacyThirds_GroupSumsToZero()
        {
            var id = await AddLegacyAsync(_group.GroupId, 100m, _a, (_a, 33.33m), (_b, 33.33m), (_c, 33.33m));
            Assert.That(GroupSum(_group.GroupId), Is.EqualTo(0.01m), "precondition: the reported drift");

            Assert.That(await RepairAsync(), Is.EqualTo(1));

            // The paisa goes where AllocateSplits puts it today: largest share, then lowest user id
            Assert.That(Shares(id), Is.EqualTo(new Dictionary<int, decimal> { [_a] = 33.34m, [_b] = 33.33m, [_c] = 33.33m }));
            Assert.That(new[] { Balance(_a), Balance(_b), Balance(_c) }, Is.EqualTo(new[] { 66.66m, -33.33m, -33.33m }));
            Assert.That(JsonSerializer.Deserialize<List<SplitDetailDto>>(_context.Expenses.AsNoTracking().Single(e => e.ExpenseId == id).SplitPer)!
                .Select(s => (s.UserId, s.Amount)), Is.EquivalentTo(new[] { (_a, 33.34m), (_b, 33.33m), (_c, 33.33m) }));
            AssertBalancesConsistent();
        }

        [Test]
        public async Task Repair_SplitsAboveAmount_GroupSumsToZero()
        {
            await AddLegacyAsync(_group.GroupId, 200m, _b, (_a, 66.67m), (_b, 66.67m), (_c, 66.67m)); // 200.01
            Assert.That(GroupSum(_group.GroupId), Is.EqualTo(-0.01m));

            Assert.That(await RepairAsync(), Is.EqualTo(1));

            AssertBalancesConsistent();
        }

        [Test]
        public async Task Repair_SecondRun_ChangesNothing()
        {
            await AddLegacyAsync(_group.GroupId, 100m, _a, (_a, 33.33m), (_b, 33.33m), (_c, 33.33m));
            await AddLegacyAsync(_group.GroupId, 10m, _c, (_a, 3.33m), (_b, 3.33m), (_c, 3.33m));
            Assert.That(await RepairAsync(), Is.EqualTo(2));
            var after = new[] { Balance(_a), Balance(_b), Balance(_c) };

            Assert.That(await RepairAsync(), Is.Zero);
            Assert.That(new[] { Balance(_a), Balance(_b), Balance(_c) }, Is.EqualTo(after));
        }

        [Test]
        public async Task Repair_MismatchBeyondRounding_LeftUntouched_OthersStillRepaired()
        {
            var bad = await AddLegacyAsync(_group.GroupId, 100m, _a, (_a, 33m), (_b, 33m), (_c, 33m)); // off by 1.00
            var otherGroup = TestHelper.CreateTestGroup("Other");
            _context.Groups.Add(otherGroup);
            await _context.SaveChangesAsync();
            var good = await AddLegacyAsync(otherGroup.GroupId, 100m, _b, (_a, 33.33m), (_b, 33.33m), (_c, 33.33m));
            var before = new[] { Balance(_a), Balance(_b), Balance(_c) };

            Assert.That(await RepairAsync(), Is.EqualTo(1));

            Assert.That(Shares(bad), Is.EqualTo(new Dictionary<int, decimal> { [_a] = 33m, [_b] = 33m, [_c] = 33m }));
            Assert.That(new[] { Balance(_a), Balance(_b), Balance(_c) }, Is.EqualTo(before));
            Assert.That(Shares(good).Values.Sum(), Is.EqualTo(100m));
            Assert.That(GroupSum(otherGroup.GroupId), Is.Zero);
        }

        [Test]
        public async Task Repair_GroupWithoutDrift_Untouched()
        {
            var clean = await AddAsync(100m, _a, NaiveEqual(100m, _a, _b, _c));
            await AddAsync(298.09m, _b, NaiveEqual(298.09m, _a, _b, _c));
            var otherGroup = TestHelper.CreateTestGroup("Drifted");
            _context.Groups.Add(otherGroup);
            await _context.SaveChangesAsync();
            await AddLegacyAsync(otherGroup.GroupId, 100m, _a, (_a, 33.33m), (_b, 33.33m), (_c, 33.33m));
            var before = new[] { Balance(_a), Balance(_b), Balance(_c) };
            var sharesBefore = Shares(clean);

            Assert.That(await RepairAsync(), Is.EqualTo(1));

            Assert.That(new[] { Balance(_a), Balance(_b), Balance(_c) }, Is.EqualTo(before));
            Assert.That(Shares(clean), Is.EqualTo(sharesBefore));
            AssertBalancesConsistent();
        }

        [Test]
        public async Task Repair_ThenEditAndDelete_StayExact()
        {
            var id = await AddLegacyAsync(_group.GroupId, 100m, _a, (_a, 33.33m), (_b, 33.33m), (_c, 33.33m));
            await RepairAsync();

            var update = await Expenses(_b).UpdateExpense(new UpdateExpenseDto
            {
                ExpenseId = id, GroupId = _group.GroupId, PaidByUserId = _b, Amount = 10m, Name = "Edited",
                SplitDetails = NaiveEqual(10m, _a, _b, _c)
            });
            Assert.That(update, Is.TypeOf<OkObjectResult>());
            AssertBalancesConsistent();

            Assert.That(await Expenses(_c).DeleteExpense(id), Is.TypeOf<OkObjectResult>());
            Assert.That(new[] { Balance(_a), Balance(_b), Balance(_c) }, Is.All.EqualTo(0m));
        }

        [Test]
        public async Task Repair_KeepsBalanceWrittenMeanwhileByAnotherPod()
        {
            await AddLegacyAsync(_group.GroupId, 100m, _a, (_a, 33.33m), (_b, 33.33m), (_c, 33.33m));
            // The repair's context already tracks these rows (as after repairing an earlier expense in this group)
            _ = _context.GroupBalances.Where(b => b.GroupId == _group.GroupId).ToList();

            // A live pod settles B's debt in between
            using var live = new SplitzyContext((DbContextOptions<SplitzyContext>)_context.GetService<IDbContextOptions>());
            var settle = new SettleupController(live);
            TestHelper.SetCaller(settle, _b);
            Assert.That(await settle.SettleUp(new SettleUpDTO
            {
                GroupId = _group.GroupId, PaidByUserId = _b, PaidToUserId = _a, Amount = 33.33m
            }), Is.TypeOf<OkObjectResult>());

            Assert.That(await RepairAsync(), Is.EqualTo(1));

            // 66.67 − 33.33 settled − 0.01 repaired; the settlement must not be lost
            Assert.That(new[] { Balance(_a), Balance(_b), Balance(_c) }, Is.EqualTo(new[] { 33.33m, 0m, -33.33m }));
            AssertBalancesConsistent();
        }

        [Test]
        public async Task Repair_StuckGroup_CanSettleToZeroAndBeDeleted()
        {
            await AddLegacyAsync(_group.GroupId, 100m, _a, (_a, 33.33m), (_b, 33.33m), (_c, 33.33m));
            foreach (var debtor in new[] { _b, _c })
                Assert.That(await Settle(debtor).SettleUp(new SettleUpDTO
                {
                    GroupId = _group.GroupId, PaidByUserId = debtor, PaidToUserId = _a, Amount = 33.33m
                }), Is.TypeOf<OkObjectResult>());

            // Stuck: A is owed 0.01 that nobody owes, so the group can't be deleted
            Assert.That(Balance(_a), Is.EqualTo(0.01m));
            Assert.That(await Groups(_a).DeleteGroup(_group.GroupId), Is.TypeOf<BadRequestObjectResult>());

            await RepairAsync();

            Assert.That(new[] { Balance(_a), Balance(_b), Balance(_c) }, Is.All.EqualTo(0m));
            AssertBalancesConsistent();
            Assert.That(await Groups(_a).DeleteGroup(_group.GroupId), Is.TypeOf<OkObjectResult>());
        }

        // ---------- Settle up ----------

        [Test]
        public async Task Settle_FullDebt_ClearsToZero_ThenGroupCanBeDeleted()
        {
            await AddAsync(298.09m, _a, Splits((_b, 298.09m)));

            var result = await Settle(_b).SettleUp(new SettleUpDTO { GroupId = _group.GroupId, PaidByUserId = _b, PaidToUserId = _a, Amount = 298.09m });

            Assert.That(result, Is.TypeOf<OkObjectResult>());
            Assert.That(Balance(_a), Is.EqualTo(0m));
            Assert.That(Balance(_b), Is.EqualTo(0m));
            AssertBalancesConsistent();

            var groups = new GroupController(_context, new Mock<ILogger<GroupController>>().Object, new Mock<IMessageProducer>().Object);
            TestHelper.SetCaller(groups, _a);
            Assert.That(await groups.DeleteGroup(_group.GroupId), Is.TypeOf<OkObjectResult>());
        }

        [Test]
        public async Task Settle_RoundedDownAmount_LeavesExactRemainder_WhichCanBeSettled()
        {
            await AddAsync(298.09m, _a, Splits((_b, 298.09m)));

            await Settle(_b).SettleUp(new SettleUpDTO { GroupId = _group.GroupId, PaidByUserId = _b, PaidToUserId = _a, Amount = 298m });
            Assert.That(Balance(_b), Is.EqualTo(-0.09m));

            var rest = await Settle(_b).SettleUp(new SettleUpDTO { GroupId = _group.GroupId, PaidByUserId = _b, PaidToUserId = _a, Amount = 0.09m });
            Assert.That(rest, Is.TypeOf<OkObjectResult>());
            Assert.That(Balance(_b), Is.EqualTo(0m));
            AssertBalancesConsistent();
        }

        [Test]
        public async Task Settle_OnePaisaDebt_CanBeSettled()
        {
            await AddAsync(0.01m, _a, Splits((_b, 0.01m)));

            var result = await Settle(_b).SettleUp(new SettleUpDTO { GroupId = _group.GroupId, PaidByUserId = _b, PaidToUserId = _a, Amount = 0.01m });

            Assert.That(result, Is.TypeOf<OkObjectResult>());
            Assert.That(Balance(_b), Is.EqualTo(0m));
        }

        [Test]
        public async Task Settle_AmountIsRoundedHalfUpBeforeMaxCheck()
        {
            await AddAsync(10m, _a, Splits((_b, 10m)));

            // 10.005 → 10.01, one paisa more than owed: rejected (banker's rounding used to make it 10.00)
            var over = await Settle(_b).SettleUp(new SettleUpDTO { GroupId = _group.GroupId, PaidByUserId = _b, PaidToUserId = _a, Amount = 10.005m });
            Assert.That(over, Is.TypeOf<BadRequestObjectResult>());

            // 2.345 → 2.35 (half up), recorded and applied as 2.35
            var ok = await Settle(_b).SettleUp(new SettleUpDTO { GroupId = _group.GroupId, PaidByUserId = _b, PaidToUserId = _a, Amount = 2.345m });
            Assert.That(ok, Is.TypeOf<OkObjectResult>());
            Assert.That(_context.Settlements.Single().Amount, Is.EqualTo(2.35m));
            Assert.That(Balance(_b), Is.EqualTo(-7.65m));
            AssertBalancesConsistent();
        }

        [TestCase(0.004)]
        [TestCase(0)]
        [TestCase(-5)]
        public async Task Settle_AmountBelowOnePaisa_Rejected(decimal amount)
        {
            await AddAsync(10m, _a, Splits((_b, 10m)));

            var result = await Settle(_b).SettleUp(new SettleUpDTO { GroupId = _group.GroupId, PaidByUserId = _b, PaidToUserId = _a, Amount = amount });

            Assert.That((result as BadRequestObjectResult)?.Value, Is.EqualTo("Invalid amount"));
            Assert.That(_context.Settlements.Any(), Is.False);
        }

        [Test]
        public async Task Settle_MoreThanOwed_Rejected()
        {
            await AddAsync(10m, _a, Splits((_b, 10m)));

            var result = await Settle(_b).SettleUp(new SettleUpDTO { GroupId = _group.GroupId, PaidByUserId = _b, PaidToUserId = _a, Amount = 10.01m });

            Assert.That(result, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(Balance(_b), Is.EqualTo(-10m));
        }

        // ---------- Simplifier & dashboard ----------

        [Test]
        public void Simplify_KeepsOnePaisaDebts()
        {
            var result = ExpenseSimplifier.Simplify(new Dictionary<int, decimal> { [1] = 0.01m, [2] = -0.01m });

            Assert.That(result, Has.Count.EqualTo(1));
            Assert.That(result[0].Amount, Is.EqualTo(0.01m));
        }

        [Test]
        public void Simplify_SubPaisaValues_TerminatesWithNoDebt()
        {
            var result = ExpenseSimplifier.Simplify(new Dictionary<int, decimal> { [1] = 0.004m, [2] = -0.004m });
            Assert.That(result, Is.Empty);
        }

        [Test]
        public void Simplify_SettlesEveryoneExactly()
        {
            var balances = new Dictionary<int, decimal> { [1] = 133.34m, [2] = -66.67m, [3] = -66.67m };

            var result = ExpenseSimplifier.Simplify(new Dictionary<int, decimal>(balances));

            Assert.That(result.Where(r => r.ToUser == 1).Sum(r => r.Amount), Is.EqualTo(133.34m));
            Assert.That(result.Single(r => r.FromUser == 2).Amount, Is.EqualTo(66.67m));
        }

        [Test]
        public async Task Dashboard_HeadlineMatchesBreakdown_ToThePaisa()
        {
            await AddAsync(298.09m, _a, NaiveEqual(298.09m, _a, _b, _c));
            await AddAsync(282.11m, _b, NaiveEqual(282.11m, _a, _b, _c));

            var dashboard = new DashboardController(_context, new Mock<IMessageProducer>().Object, new Mock<ILogger<DashboardController>>().Object);

            foreach (var user in new[] { _a, _b, _c })
            {
                TestHelper.SetCaller(dashboard, user);
                var dto = (UserDTO)((OkObjectResult)(await dashboard.GetDashboard()).Result!).Value!;

                Assert.That(dto.TotalBalance, Is.EqualTo(Balance(user)));
                Assert.That(dto.YouAreOwed - dto.YouOwe, Is.EqualTo(dto.TotalBalance), $"user {user}");
                Assert.That(dto.OweTo.Concat(dto.OwedFrom).All(p => p.Amount == Math.Round(p.Amount, 2)), Is.True);
            }
        }

        // ---------- limits (numeric(10,2) holds at most 99,999,999.99) ----------

        private const decimal Max = 99_999_999.99m;

        [TestCase(100_000_000)]
        [TestCase(99_999_999.995)] // rounds up to 100,000,000.00
        [TestCase(1e12)]
        public async Task AddExpense_AmountAboveMax_Rejected(decimal amount)
        {
            var result = await Expenses(_a).AddExpense(new CreateExpenseDto
            {
                GroupId = _group.GroupId, PaidByUserId = _a, Amount = amount, Name = "X",
                SplitDetails = Splits((_b, amount))
            });

            Assert.That((result as BadRequestObjectResult)?.Value, Is.EqualTo("Amount cannot be more than 99,999,999.99"));
            Assert.That(_context.Expenses.Any(), Is.False);
        }

        [Test]
        public async Task Shares_MissingOrFarTooLarge_AreRefused_NotAnError()
        {
            var id = await AddAsync(10m, _a, Splits((_b, 10m)));
            foreach (var (splits, reason) in new[]
            {
                (new List<SplitDetailDto> { null! }, "Split details required"),
                (Splits((_a, decimal.MaxValue), (_b, decimal.MaxValue)), "Split amounts cannot be more than 99,999,999.99")
            })
            {
                var added = await Expenses(_a).AddExpense(new CreateExpenseDto
                {
                    GroupId = _group.GroupId, PaidByUserId = _a, Amount = 10m, Name = "X", SplitDetails = splits
                });
                var updated = await Expenses(_a).UpdateExpense(new UpdateExpenseDto
                {
                    ExpenseId = id, GroupId = _group.GroupId, PaidByUserId = _a, Amount = 10m, Name = "X", SplitDetails = splits
                });

                Assert.That((added as BadRequestObjectResult)?.Value, Is.EqualTo(reason));
                Assert.That((updated as BadRequestObjectResult)?.Value, Is.EqualTo(reason));
            }
            Assert.That(_context.Expenses.Count(), Is.EqualTo(1));
        }

        [Test]
        public async Task AddExpense_MaxAmount_Accepted()
        {
            await AddAsync(Max, _a, NaiveEqual(Max, _a, _b, _c));

            Assert.That(Balance(_b) + Balance(_c), Is.EqualTo(-Balance(_a)));
            AssertBalancesConsistent();
        }

        [Test]
        public async Task AddExpense_BalanceWouldPassMax_Rejected()
        {
            await AddAsync(Max, _a, Splits((_b, Max)));

            var result = await Expenses(_a).AddExpense(new CreateExpenseDto
            {
                GroupId = _group.GroupId, PaidByUserId = _a, Amount = 1m, Name = "X",
                SplitDetails = Splits((_b, 1m))
            });

            Assert.That((result as BadRequestObjectResult)?.Value, Is.EqualTo("This would take a balance past 99,999,999.99"));
            Assert.That(_context.Expenses.Count(), Is.EqualTo(1));
            Assert.That(Balance(_a), Is.EqualTo(Max));
            AssertBalancesConsistent();
        }

        [Test]
        public async Task AddExpense_BalanceComesBackIntoRange_Accepted()
        {
            await AddAsync(Max, _a, Splits((_b, Max)));
            await AddAsync(Max, _b, Splits((_a, Max)));
            await AddAsync(Max, _a, Splits((_b, Max)));

            Assert.That(Balance(_a), Is.EqualTo(Max));
            AssertBalancesConsistent();
        }

        [Test]
        public async Task UpdateExpense_BalanceWouldPassMax_RejectedAndBalancesUntouched()
        {
            await AddAsync(Max, _a, Splits((_b, Max)));
            var id = await AddAsync(10m, _a, Splits((_a, 10m)));

            var result = await Expenses(_a).UpdateExpense(new UpdateExpenseDto
            {
                ExpenseId = id, GroupId = _group.GroupId, PaidByUserId = _a, Amount = 10m, Name = "X",
                SplitDetails = Splits((_b, 10m))
            });

            Assert.That((result as BadRequestObjectResult)?.Value, Is.EqualTo("This would take a balance past 99,999,999.99"));
            Assert.That(Balance(_a), Is.EqualTo(Max));
            AssertBalancesConsistent();
        }

        [Test]
        public async Task DeleteExpense_BalanceWouldPassMax_RejectedAndBalancesUntouched()
        {
            await AddAsync(90_000_000m, _a, Splits((_b, 90_000_000m)));
            var id = await AddAsync(90_000_000m, _b, Splits((_a, 90_000_000m)));
            await AddAsync(90_000_000m, _a, Splits((_b, 90_000_000m)));

            // Undoing B's payment would leave A owed 180,000,000
            var result = await Expenses(_a).DeleteExpense(id);

            Assert.That((result as BadRequestObjectResult)?.Value, Is.EqualTo("This would take a balance past 99,999,999.99"));
            Assert.That(_context.Expenses.Count(), Is.EqualTo(3));
            Assert.That(Balance(_a), Is.EqualTo(90_000_000m));
            AssertBalancesConsistent();
        }

        [Test]
        public async Task Settle_AmountAboveMax_Rejected()
        {
            await AddAsync(Max, _a, Splits((_b, Max)));

            var result = await Settle(_b).SettleUp(new SettleUpDTO
            {
                GroupId = _group.GroupId, PaidByUserId = _b, PaidToUserId = _a, Amount = 1_000_000_000m
            });

            Assert.That(result, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(_context.Settlements.Any(), Is.False);
        }

        // ---------- name, category, actor ----------

        [Test]
        public async Task AddExpense_NameAt255_Accepted_256_Rejected()
        {
            var ok = await Expenses(_a).AddExpense(new CreateExpenseDto
            {
                GroupId = _group.GroupId, PaidByUserId = _a, Amount = 10m, Name = new string('n', 255),
                SplitDetails = Splits((_b, 10m))
            });
            var tooLong = await Expenses(_a).AddExpense(new CreateExpenseDto
            {
                GroupId = _group.GroupId, PaidByUserId = _a, Amount = 10m, Name = new string('n', 256),
                SplitDetails = Splits((_b, 10m))
            });

            Assert.That(ok, Is.TypeOf<OkObjectResult>());
            Assert.That((tooLong as BadRequestObjectResult)?.Value, Is.EqualTo("Name cannot be longer than 255 characters"));
            Assert.That(_context.Expenses.Count(), Is.EqualTo(1));
        }

        [TestCase(-1)]
        [TestCase(12)]
        [TestCase(99)]
        public async Task AddExpense_UnknownCategory_Rejected(int category)
        {
            var result = await Expenses(_a).AddExpense(new CreateExpenseDto
            {
                GroupId = _group.GroupId, PaidByUserId = _a, Amount = 10m, Name = "X",
                Category = (ExpenseCategory)category, SplitDetails = Splits((_b, 10m))
            });

            Assert.That((result as BadRequestObjectResult)?.Value, Is.EqualTo("Invalid category"));
            Assert.That(_context.Expenses.Any(), Is.False);
        }

        [Test]
        public async Task AddExpense_EveryKnownCategory_Accepted()
        {
            foreach (var category in Enum.GetValues<ExpenseCategory>())
            {
                var result = await Expenses(_a).AddExpense(new CreateExpenseDto
                {
                    GroupId = _group.GroupId, PaidByUserId = _a, Amount = 10m, Name = "X",
                    Category = category, SplitDetails = Splits((_b, 10m))
                });
                Assert.That(result, Is.TypeOf<OkObjectResult>(), category.ToString());
            }
        }

        [Test]
        public async Task UpdateExpense_LongNameOrUnknownCategory_RejectedAndUnchanged()
        {
            var id = await AddAsync(10m, _a, Splits((_b, 10m)));

            var longName = await Expenses(_a).UpdateExpense(new UpdateExpenseDto
            {
                ExpenseId = id, GroupId = _group.GroupId, PaidByUserId = _a, Amount = 20m, Name = new string('n', 256),
                SplitDetails = Splits((_b, 20m))
            });
            var badCategory = await Expenses(_a).UpdateExpense(new UpdateExpenseDto
            {
                ExpenseId = id, GroupId = _group.GroupId, PaidByUserId = _a, Amount = 20m, Name = "X",
                Category = (ExpenseCategory)42, SplitDetails = Splits((_b, 20m))
            });

            Assert.That((longName as BadRequestObjectResult)?.Value, Is.EqualTo("Name cannot be longer than 255 characters"));
            Assert.That((badCategory as BadRequestObjectResult)?.Value, Is.EqualTo("Invalid category"));
            Assert.That(_context.Expenses.AsNoTracking().Single().Amount, Is.EqualTo(10m));
            Assert.That(Balance(_a), Is.EqualTo(10m));
        }

        [Test]
        public async Task AddExpense_ForAnotherPayer_RecordsCallerAsActor()
        {
            // B records an expense that A paid
            var result = await Expenses(_b).AddExpense(new CreateExpenseDto
            {
                GroupId = _group.GroupId, PaidByUserId = _a, Amount = 30m, Name = "Taxi",
                SplitDetails = NaiveEqual(30m, _a, _b, _c)
            });

            Assert.That(result, Is.TypeOf<OkObjectResult>());
            var expense = _context.Expenses.AsNoTracking().Single();
            Assert.That(expense.PaidByUserId, Is.EqualTo(_a));
            Assert.That(expense.UpdatedByUserId, Is.EqualTo(_b));
            Assert.That(_context.ActivityLogs.AsNoTracking().Single(l => l.ActionType == "AddExpense").UserId, Is.EqualTo(_b));
        }
    }
}
