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
    }
}
