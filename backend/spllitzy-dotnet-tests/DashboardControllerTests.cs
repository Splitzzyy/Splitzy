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
    }
}
