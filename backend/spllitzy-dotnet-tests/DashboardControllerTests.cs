using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moq;
using splitzy_dotnet.Controllers;
using splitzy_dotnet.DTO;
using splitzy_dotnet.Models;
using splitzy_dotnet.Services.Interfaces;

namespace spllitzy_dotnet_tests
{
    [TestFixture]
    public class DashboardControllerTests
    {
        private SplitzyContext _context;
        private DashboardController _controller;
        private Mock<IMessageProducer> _mockMessageProducer;

        [SetUp]
        public void Setup()
        {
            _context = TestHelper.CreateTestContext();
            _mockMessageProducer = new Mock<IMessageProducer>();
            _controller = new DashboardController(_context, _mockMessageProducer.Object, new Mock<ILogger<DashboardController>>().Object);
        }

        [TearDown]
        public void TearDown()
        {
            _context?.Dispose();
        }

        [Test]
        public async Task GetDashboard_WithValidUser_ShouldReturn200Ok()
        {
            await TestHelper.SeedTestDataAsync(_context);
            var user = _context.Users.First();
            TestHelper.SetCaller(_controller, user.UserId);

            var result = await _controller.GetDashboard();
            Assert.That(result.Result, Is.TypeOf<OkObjectResult>());
        }

        [Test]
        public async Task GetDashboard_WithNonExistentUser_ShouldReturn404NotFound()
        {
            TestHelper.SetCaller(_controller, 99999);

            var result = await _controller.GetDashboard();
            Assert.That(result.Result, Is.TypeOf<NotFoundObjectResult>());
        }

        // ---------- #203: recent activity carries groupId and expenseId ----------

        private async Task<(int me, int friend, int groupId)> SeedGroupAsync()
        {
            var me = TestHelper.CreateTestUser("me@example.com", "Me");
            var friend = TestHelper.CreateTestUser("friend@example.com", "Friend");
            var group = TestHelper.CreateTestGroup("Flat");
            _context.AddRange(me, friend, group);
            await _context.SaveChangesAsync();
            _context.AddRange(
                TestHelper.CreateTestGroupMember(group.GroupId, me.UserId),
                TestHelper.CreateTestGroupMember(group.GroupId, friend.UserId));
            await _context.SaveChangesAsync();
            TestHelper.SetCaller(_controller, me.UserId);
            return (me.UserId, friend.UserId, group.GroupId);
        }

        private ExpenseController Expenses(int caller)
        {
            var controller = new ExpenseController(_context);
            TestHelper.SetCaller(controller, caller);
            return controller;
        }

        private async Task<int> AddExpenseAsync(int groupId, int paidBy, int other, string name)
        {
            var result = await Expenses(paidBy).AddExpense(new CreateExpenseDto
            {
                GroupId = groupId, PaidByUserId = paidBy, Amount = 100m, Name = name,
                SplitDetails = [new() { UserId = paidBy, Amount = 50m }, new() { UserId = other, Amount = 50m }]
            });
            Assert.That(result, Is.TypeOf<OkObjectResult>());
            return _context.Expenses.Max(e => e.ExpenseId);
        }

        private async Task<List<RecentActivityDTO>> RecentAsync() =>
            (List<RecentActivityDTO>)((OkObjectResult)await _controller.GetRecentActivity()).Value!;

        [Test]
        public async Task RecentActivity_ExpenseRow_HasGroupAndExpenseIds_AndSameFields()
        {
            var (me, friend, groupId) = await SeedGroupAsync();
            var expenseId = await AddExpenseAsync(groupId, friend, me, "Rent");

            var item = (await RecentAsync()).Single(); // its AddExpense log is deduplicated

            Assert.That((item.GroupId, item.ExpenseId), Is.EqualTo(((int?)groupId, (int?)expenseId)));
            Assert.That((item.Actor, item.Action, item.ExpenseName, item.GroupName), Is.EqualTo(("Friend", "added", "Rent", "Flat")));
            Assert.That((item.Impact.Type, item.Impact.Amount), Is.EqualTo(("owe", 50m)));
        }

        [Test]
        public async Task RecentActivity_UpdateLog_HasGroupAndExpenseIds()
        {
            var (me, friend, groupId) = await SeedGroupAsync();
            var expenseId = await AddExpenseAsync(groupId, me, friend, "Rent");
            Assert.That(await Expenses(friend).UpdateExpense(new UpdateExpenseDto
            {
                ExpenseId = expenseId, GroupId = groupId, PaidByUserId = me, Amount = 80m, Name = "Rent (fixed)",
                SplitDetails = [new() { UserId = me, Amount = 40m }, new() { UserId = friend, Amount = 40m }]
            }), Is.TypeOf<OkObjectResult>());

            var item = (await RecentAsync()).Single(a => a.Action == "updated");

            Assert.That((item.GroupId, item.ExpenseId), Is.EqualTo(((int?)groupId, (int?)expenseId)));
            Assert.That((item.Actor, item.ExpenseName, item.GroupName), Is.EqualTo(("Friend", "Rent (fixed)", "Flat")));
            Assert.That((item.Impact.Type, item.Impact.Amount), Is.EqualTo(("info", 80m)));
        }

        [Test]
        public async Task RecentActivity_DeleteLog_HasGroupIdButNoExpenseId()
        {
            var (me, friend, groupId) = await SeedGroupAsync();
            var expenseId = await AddExpenseAsync(groupId, me, friend, "Snacks");
            Assert.That(await Expenses(friend).DeleteExpense(expenseId), Is.TypeOf<OkObjectResult>());

            var item = (await RecentAsync()).Single(a => a.Action == "deleted");

            Assert.That(item.GroupId, Is.EqualTo(groupId));
            Assert.That(item.ExpenseId, Is.Null, "the expense is gone; nothing to open");
            Assert.That((item.Actor, item.ExpenseName, item.GroupName), Is.EqualTo(("Friend", "Snacks", "Flat")));
        }

        [Test]
        public async Task RecentActivity_SettleUpLog_HasGroupIdButNoExpenseId()
        {
            var (me, friend, groupId) = await SeedGroupAsync();
            await AddExpenseAsync(groupId, me, friend, "Rent");
            var settle = new SettleupController(_context);
            TestHelper.SetCaller(settle, friend);
            Assert.That(await settle.SettleUp(new SettleUpDTO { GroupId = groupId, PaidByUserId = friend, PaidToUserId = me, Amount = 50m }),
                Is.TypeOf<OkObjectResult>());

            var item = (await RecentAsync()).Single(a => a.Action == "settleup");

            Assert.That(item.GroupId, Is.EqualTo(groupId));
            Assert.That(item.ExpenseId, Is.Null);
            Assert.That((item.Actor, item.GroupName, item.Impact.Amount), Is.EqualTo(("Friend", "Flat", 50m)));
        }

        // ---------- FEED-2: a deleted expense's "added" entry isn't hidden by a same-named expense ----------

        /// <summary>What Postgres does on delete: activity_log.expense_id is ON DELETE SET NULL.</summary>
        private async Task DeleteExpenseAsSetNullAsync(int caller, int expenseId)
        {
            Assert.That(await Expenses(caller).DeleteExpense(expenseId), Is.TypeOf<OkObjectResult>());
            foreach (var log in _context.ActivityLogs.Where(a => a.ExpenseId == expenseId))
                log.ExpenseId = null;
            await _context.SaveChangesAsync();
        }

        [Test]
        public async Task RecentActivity_DeletedExpense_KeepsItsAddedEntry_WhenAnotherHasTheSameName()
        {
            var (me, friend, groupId) = await SeedGroupAsync();
            var first = await AddExpenseAsync(groupId, me, friend, "Dinner");
            var second = await AddExpenseAsync(groupId, friend, me, "Dinner");
            await DeleteExpenseAsSetNullAsync(friend, first);

            var dinners = (await RecentAsync()).Where(a => a.ExpenseName == "Dinner").ToList();

            Assert.That(dinners.Select(a => (a.Action, a.Actor, a.ExpenseId)), Is.EquivalentTo(new (string, string, int?)[]
            {
                ("added", "Friend", second), // the remaining expense, once (its own log is deduplicated)
                ("added", "You", null),      // the deleted one's history, no longer hidden
                ("deleted", "Friend", null)
            }));
        }

        [Test]
        public async Task RecentActivity_DeletedExpense_SameNameInAnotherGroup_KeepsItsAddedEntry()
        {
            var (me, friend, groupId) = await SeedGroupAsync();
            var other = TestHelper.CreateTestGroup("Trip");
            _context.Groups.Add(other);
            await _context.SaveChangesAsync();
            _context.AddRange(
                TestHelper.CreateTestGroupMember(other.GroupId, me),
                TestHelper.CreateTestGroupMember(other.GroupId, friend));
            await _context.SaveChangesAsync();
            await AddExpenseAsync(groupId, me, friend, "Dinner");
            var deleted = await AddExpenseAsync(other.GroupId, me, friend, "Dinner");
            await DeleteExpenseAsSetNullAsync(friend, deleted);

            var added = (await RecentAsync()).Where(a => a.Action == "added").ToList();

            Assert.That(added.Select(a => a.GroupName), Is.EquivalentTo(new[] { "Flat", "Trip" }));
        }

        // ---------- #256: amounts per group for each person, and member counts ----------

        /// <summary>A group of these two with this balance of the first one; the second has the opposite.</summary>
        private async Task<int> AddGroupAsync(string name, int me, int other, decimal myBalance)
        {
            var group = TestHelper.CreateTestGroup(name);
            _context.Add(group);
            await _context.SaveChangesAsync();
            _context.AddRange(
                TestHelper.CreateTestGroupMember(group.GroupId, me), TestHelper.CreateTestGroupMember(group.GroupId, other),
                TestHelper.CreateTestGroupBalance(group.GroupId, me, myBalance), TestHelper.CreateTestGroupBalance(group.GroupId, other, -myBalance));
            await _context.SaveChangesAsync();
            return group.GroupId;
        }

        private async Task<UserDTO> DashboardAsync() => (UserDTO)((OkObjectResult)(await _controller.GetDashboard()).Result!).Value!;

        private static IEnumerable<(int, string, decimal)> GroupsOf(PersonAmount person) => person.Groups.Select(g => (g.GroupId, g.GroupName, g.Amount));

        // Balances of the caller in Trip and Office; the friend has the opposite
        [TestCase(-20.5, 0, -20.5)] // one group
        [TestCase(30, 12.25, 42.25)] // two in the same direction
        [TestCase(-50, 20, -30)] // opposite directions: the net, with both groups listed
        [TestCase(20, -50, -30)]
        [TestCase(10, -10, 0)] // they cancel out: in neither list
        public async Task Dashboard_ListsWhatEachPersonOwesPerGroup(decimal trip, decimal office, decimal net)
        {
            var (me, friend, flat) = await SeedGroupAsync(); // a third group, with nothing open
            var ids = new[] { await AddGroupAsync("Trip", me, friend, trip), await AddGroupAsync("Office", me, friend, office) };

            var home = await DashboardAsync();

            Assert.That((home.OweTo.Count, home.OwedFrom.Count), Is.EqualTo((net < 0 ? 1 : 0, net > 0 ? 1 : 0)));
            if (net != 0)
            {
                var person = home.OweTo.Concat(home.OwedFrom).Single();
                Assert.That((person.Id, person.Name, person.Amount), Is.EqualTo((friend, "Friend", Math.Abs(net))));
                Assert.That(GroupsOf(person), Is.EqualTo(new[] { (ids[0], "Trip", trip), (ids[1], "Office", office) }.Where(g => g.Item3 != 0)));
                Assert.That(person.Groups.Sum(g => g.Amount), Is.EqualTo(net), "positive: they owe me");
            }
        }

        [Test]
        public async Task Dashboard_CountsMembers_AlsoThoseWhoHaveNotSignedUp_OrHaveNoBalance()
        {
            var (me, friend, flat) = await SeedGroupAsync(); // without balance rows
            var trip = await AddGroupAsync("Trip", me, friend, 0);
            var invited = TestHelper.CreatePlaceholderUser("invited@example.com");
            _context.Add(invited);
            await _context.SaveChangesAsync();
            _context.Add(TestHelper.CreateTestGroupMember(trip, invited.UserId));
            await _context.SaveChangesAsync();

            var home = await DashboardAsync();

            Assert.That(home.GroupWiseSummary.Select(g => (g.GroupId, g.GroupName, g.MembersCount)), Is.EquivalentTo(new[] { (flat, "Flat", 2), (trip, "Trip", 3) }));
        }

        // ---------- #258: who was paid, category, the caller's share and a limit ----------

        private async Task<List<RecentActivityDTO>> RecentAsync(int limit) =>
            (List<RecentActivityDTO>)((OkObjectResult)await _controller.GetRecentActivity(limit)).Value!;

        private async Task SettleAsync(int caller, int groupId, int from, int to, decimal amount)
        {
            var settle = new SettleupController(_context);
            TestHelper.SetCaller(settle, caller);
            Assert.That(await settle.SettleUp(new SettleUpDTO { GroupId = groupId, PaidByUserId = from, PaidToUserId = to, Amount = amount }), Is.TypeOf<OkObjectResult>());
        }

        [Test]
        public async Task RecentActivity_Payments_SayWhoWasPaid()
        {
            var (me, friend, groupId) = await SeedGroupAsync();
            var bob = TestHelper.CreateTestUser("bob@example.com", "Bob");
            _context.Add(bob);
            await _context.SaveChangesAsync();
            _context.Add(TestHelper.CreateTestGroupMember(groupId, bob.UserId));
            await _context.SaveChangesAsync();
            await AddExpenseAsync(groupId, me, friend, "Rent"); // friend owes me 50
            await SettleAsync(friend, groupId, friend, me, 20m);
            await AddExpenseAsync(groupId, bob.UserId, friend, "Taxi"); // friend owes Bob 50
            await SettleAsync(me, groupId, friend, bob.UserId, 12.5m);
            await AddExpenseAsync(groupId, bob.UserId, me, "Dinner");
            await SettleAsync(me, groupId, me, bob.UserId, 10m);

            var payments = (await RecentAsync()).Where(a => a.Action == "settleup").ToList();

            Assert.That(payments.Select(p => (p.Actor, p.PaidToName, p.ExpenseName, p.Impact.Type, p.Impact.Amount)), Is.EqualTo(new[]
            {
                ("You", "Bob", "Paid 10", "info", 10m), ("Friend", "Bob", "Paid 12.5", "info", 12.5m), ("Friend", "You", "Paid 20", "info", 20m)
            }));
            Assert.That(payments.Select(p => p.SettlementId), Is.EqualTo(_context.Settlements.OrderByDescending(s => s.Id).Select(s => (int?)s.Id)));
            Assert.That(payments.Select(p => (p.ExpenseId, p.Category, p.YourShare)), Is.All.EqualTo(((int?)null, (int?)null, (decimal?)null)));
        }

        [Test]
        public async Task RecentActivity_Payments_SayWhoRecordedThem()
        {
            var (me, friend, groupId) = await SeedGroupAsync();
            var bob = TestHelper.CreateTestUser("bob@example.com", "Bob");
            _context.Add(bob);
            await _context.SaveChangesAsync();
            _context.Add(TestHelper.CreateTestGroupMember(groupId, bob.UserId));
            await _context.SaveChangesAsync();
            await AddExpenseAsync(groupId, bob.UserId, friend, "Taxi"); // Friend owes Bob 50
            await SettleAsync(friend, groupId, friend, bob.UserId, 1m); // the payer
            await SettleAsync(bob.UserId, groupId, friend, bob.UserId, 2m); // the receiver
            await SettleAsync(me, groupId, friend, bob.UserId, 3m); // neither
            _context.Add(new Settlement { GroupId = groupId, PaidBy = friend, PaidTo = bob.UserId, Amount = 4m, CreatedAt = new DateTime(2025, 1, 1) }); // from before it was stored
            await _context.SaveChangesAsync();

            async Task<IEnumerable<(decimal, string?)>> RecordersAsync(int caller)
            {
                TestHelper.SetCaller(_controller, caller);
                return (await RecentAsync()).Where(a => a.Action == "settleup").Select(p => (p.Impact.Amount, p.RecordedByName));
            }

            Assert.That(await RecordersAsync(me), Is.EqualTo(new[] { (3m, "You"), (2m, "Bob"), (1m, "Friend"), (4m, null) }));
            Assert.That(await RecordersAsync(bob.UserId), Is.EqualTo(new[] { (3m, "Me"), (2m, "You"), (1m, "Friend"), (4m, null) }));
        }

        [Test]
        public async Task RecentActivity_PaymentsOfOtherGroups_DoNotAppear()
        {
            var (me, friend, groupId) = await SeedGroupAsync();
            var bob = TestHelper.CreateTestUser("bob@example.com", "Bob");
            _context.Add(bob);
            await _context.SaveChangesAsync();
            var other = await AddGroupAsync("Not mine", friend, bob.UserId, -30);
            await SettleAsync(friend, other, friend, bob.UserId, 30);

            Assert.That(await RecentAsync(), Is.Empty);
        }

        [Test]
        public async Task RecentActivity_CategoryAndYourShare_OfTheRowsExpense()
        {
            var (me, friend, groupId) = await SeedGroupAsync();
            async Task<int> Add(string name, ExpenseCategory category, params SplitDetailDto[] splits)
            {
                Assert.That(await Expenses(friend).AddExpense(new CreateExpenseDto
                    { GroupId = groupId, PaidByUserId = friend, Amount = splits.Sum(s => s.Amount), Name = name, Category = category, SplitDetails = [.. splits] }), Is.TypeOf<OkObjectResult>());
                return _context.Expenses.Max(e => e.ExpenseId);
            }
            var shared = await Add("Dinner", ExpenseCategory.Food, new() { UserId = me, Amount = 30 }, new() { UserId = friend, Amount = 70 });
            await Add("Book", ExpenseCategory.Uncategorized, new SplitDetailDto { UserId = friend, Amount = 20 });
            Assert.That(await Expenses(friend).UpdateExpense(new UpdateExpenseDto
            {
                ExpenseId = shared, GroupId = groupId, PaidByUserId = friend, Amount = 100, Name = "Dinner", Category = ExpenseCategory.Travel,
                SplitDetails = [new() { UserId = me, Amount = 40 }, new() { UserId = friend, Amount = 60 }]
            }), Is.TypeOf<OkObjectResult>());

            Assert.That((await RecentAsync()).Select(a => (a.Action, a.ExpenseName, a.Category, a.YourShare)), Is.EqualTo(new (string, string, int?, decimal?)[]
                { ("updated", "Dinner", 2, 40m), ("added", "Book", 0, 0m), ("added", "Dinner", 2, 40m) }));
        }

        [Test]
        public async Task RecentActivity_DeletedExpense_HasNoCategoryOrShare()
        {
            var (me, friend, groupId) = await SeedGroupAsync();
            await DeleteExpenseAsSetNullAsync(friend, await AddExpenseAsync(groupId, me, friend, "Snacks"));

            var rows = await RecentAsync();

            Assert.That(rows.Select(a => a.Action), Is.EqualTo(new[] { "deleted", "added" }));
            Assert.That(rows.Select(a => (a.ExpenseId, a.Category, a.YourShare)), Is.All.EqualTo(((int?)null, (int?)null, (decimal?)null)));
        }

        [Test]
        public async Task RecentActivity_WithoutGroups_IsEmpty()
        {
            var me = TestHelper.CreateTestUser("me@example.com", "Me");
            _context.Add(me);
            await _context.SaveChangesAsync();
            TestHelper.SetCaller(_controller, me.UserId);

            Assert.That(await RecentAsync(50), Is.Empty);
        }

        [Test]
        public async Task RecentActivity_RowsOfTheSameTime_AreNewestFirst_AndLogRowsHaveTheirOwnId()
        {
            var (_, friend, groupId) = await SeedGroupAsync();
            var time = new DateTime(2026, 1, 1);
            for (var i = 0; i < 3; i++)
            {
                var expense = TestHelper.CreateTestExpense(groupId, friend, 1, $"Expense {i}");
                expense.CreatedAt = time;
                _context.Add(expense);
                _context.Add(new ActivityLog { GroupId = groupId, UserId = friend, ActionType = "JoinGroup", Description = $"Log {i}", CreatedAt = time });
                await _context.SaveChangesAsync();
            }

            var feed = await RecentAsync(50);

            Assert.That(feed.Select(a => a.ExpenseName), Is.EqualTo(new[] { "Expense 2", "Expense 1", "Expense 0", "Log 2", "Log 1", "Log 0" }));
            Assert.That(feed.Take(3).Select(a => (a.LogId, a.LogType)), Is.All.EqualTo(((int?)null, (string?)null)));
            Assert.That(feed.Skip(3).Select(a => a.LogId), Is.Unique.And.All.Not.Null);
            Assert.That(feed.Skip(3).Select(a => a.LogType), Is.All.EqualTo("JoinGroup"));
        }

        [TestCase(null, 10)]
        [TestCase(0, 1)]
        [TestCase(-5, 1)]
        [TestCase(1, 1)]
        [TestCase(50, 50)]
        [TestCase(1000, 50)]
        public async Task RecentActivity_HoldsTheNewestRows_UpToTheLimit(int? limit, int rows)
        {
            var (me, friend, groupId) = await SeedGroupAsync();
            var expected = new List<string>();
            var time = new DateTime(2026, 1, 1);
            // Oldest first. Expenses and payments have a log too, which must not take up a row or a place
            for (var i = 0; i < 75; i++)
            {
                time = time.AddMinutes(1);
                var kind = i < 10 ? "JoinGroup" : i % 2 == 0 ? "AddExpense" : "SettleUp";
                var log = new ActivityLog { GroupId = groupId, UserId = friend, ActionType = kind, Description = $"Paid {i}", CreatedAt = time };
                if (kind == "AddExpense")
                {
                    log.Expense = TestHelper.CreateTestExpense(groupId, friend, i, log.Description);
                    log.Expense.CreatedAt = time;
                }
                if (kind == "SettleUp")
                {
                    var payment = TestHelper.CreateTestSettlement(groupId, friend, me, i);
                    payment.CreatedAt = time;
                    _context.Add(payment);
                }
                _context.Add(log);
                await _context.SaveChangesAsync();
                expected.Insert(0, log.Description);
            }

            var feed = limit is int l ? await RecentAsync(l) : await RecentAsync();

            Assert.That(feed.Select(a => a.ExpenseName), Is.EqualTo(expected.Take(rows)));
        }

        [TestCase(1500, "a payment of ₹1,500.00")]
        [TestCase(1234567.5, "a payment of ₹12,34,567.50")]
        public async Task RecentActivity_AfterAnUndo_ShowsTheRemovalInsteadOfThePayment(decimal amount, string text)
        {
            var (me, friend, _) = await SeedGroupAsync();
            var trip = await AddGroupAsync("Trip", me, friend, amount);
            await SettleAsync(friend, trip, friend, me, amount);
            var settle = new SettleupController(_context);
            TestHelper.SetCaller(settle, friend);
            Assert.That(await settle.UndoSettleUp(_context.Settlements.Single().Id), Is.TypeOf<OkObjectResult>());

            var row = (await RecentAsync()).Single();

            Assert.That((row.Actor, row.Action, row.ExpenseName, row.GroupName, row.Impact.Type, row.Impact.Amount), Is.EqualTo(("Friend", "removed", text, "Trip", "info", amount)));
            Assert.That(row.LogType, Is.EqualTo("UndoSettleUp"));
            Assert.That(_context.ActivityLogs.Single(a => a.ActionType == "UndoSettleUp").Description, Is.Null, "the text is made when it is read");
            Assert.That((row.ExpenseId, row.SettlementId, row.PaidToName, row.Category, row.YourShare),
                Is.EqualTo(((int?)null, (int?)null, (string?)null, (int?)null, (decimal?)null)));
        }
    }
}
