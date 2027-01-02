using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using splitzy_dotnet.Controllers;
using splitzy_dotnet.DTO;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Models;
using splitzy_dotnet.Services.Interfaces;
using splitzy_dotnet.Services.Push;
using splitzy_dotnet.Templates;
using System.Text.Json;

namespace spllitzy_dotnet_tests
{
    /// <summary>#328: every group has one currency, and amounts in different ones are never added up. Ann (1) and Bob (2).</summary>
    [TestFixture]
    public class CurrencyTests
    {
        private const int Ann = 1, Bob = 2;
        private SplitzyContext _context = null!;
        private RecordingPushNotifier _push = null!;
        private List<EmailMessage> _emails = null!;

        [SetUp]
        public async Task Setup()
        {
            _context = TestHelper.CreateTestContext();
            _push = new RecordingPushNotifier();
            _emails = [];
            foreach (var (id, name) in new[] { (Ann, "Ann"), (Bob, "Bob") })
            {
                var user = TestHelper.CreateTestUser($"{name}@x.in", name);
                user.UserId = id;
                _context.Add(user);
            }
            await _context.SaveChangesAsync();
        }

        [TearDown]
        public void TearDown() => _context.Dispose();

        private static IConfiguration Setting(string? currencies) =>
            new ConfigurationBuilder().AddInMemoryCollection([new(Currency.ConfigKey, currencies)]).Build();

        private static readonly IConfiguration Everything = Setting("USD,EUR,GBP,AED,THB,SGD");

        private static T As<T>(T controller, int caller) where T : ControllerBase
        {
            TestHelper.SetCaller(controller, caller);
            return controller;
        }

        private GroupController Groups(int caller, IConfiguration? setting = null) =>
            As(new GroupController(_context, NullLogger<GroupController>.Instance, Mock.Of<IMessageProducer>(), configuration: setting), caller);

        private GroupMembershipController Membership(int caller, IConfiguration? setting = null) =>
            As(new GroupMembershipController(_context, NullLogger<GroupMembershipController>.Instance, Mock.Of<ISplitzyConfig>(), setting), caller);

        private DashboardController Dashboards(int caller, IConfiguration? setting = null)
        {
            var producer = new Mock<IMessageProducer>();
            producer.Setup(p => p.SendMessageAsync(It.IsAny<EmailMessage>())).Callback<EmailMessage>(_emails.Add).Returns(Task.CompletedTask);
            return As(new DashboardController(_context, producer.Object, NullLogger<DashboardController>.Instance, _push, setting), caller);
        }

        private static JsonElement Json(IActionResult result) =>
            JsonSerializer.SerializeToElement(((ObjectResult)result).Value, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        private static (int?, string?) Refusal(IActionResult result) => (((ObjectResult)result).StatusCode, Json(result).GetProperty("code").GetString());

        private static UserDTO Data(ActionResult<UserDTO> home) => (UserDTO)((OkObjectResult)home.Result!).Value!;

        /// <summary>Ann's balance in the group; Bob has the opposite.</summary>
        private async Task<int> AddGroupAsync(string name, string currency, decimal ann, int day = 1)
        {
            var group = TestHelper.CreateTestGroup(name);
            (group.Currency, group.CreatedByUserId) = (currency, Ann);
            _context.Add(group);
            await _context.SaveChangesAsync();
            foreach (var (user, balance) in new[] { (Ann, ann), (Bob, -ann) })
            {
                var member = TestHelper.CreateTestGroupMember(group.GroupId, user);
                member.JoinedAt = new DateTime(2026, 1, day);
                _context.AddRange(member, TestHelper.CreateTestGroupBalance(group.GroupId, user, balance));
            }
            await _context.SaveChangesAsync();
            return group.GroupId;
        }

        private async Task<decimal> BalanceAsync(int group) =>
            (await _context.GroupBalances.AsNoTracking().SingleAsync(b => b.GroupId == group && b.UserId == Ann)).NetBalance;

        // ---------- Home ----------

        [Test]
        public async Task Home_AddsUpEachCurrencyOnItsOwn_AndTheOldFieldsCountInrOnly()
        {
            var goa = await AddGroupAsync("Goa", "INR", 500);
            var york = await AddGroupAsync("New York", "USD", -136);
            var boston = await AddGroupAsync("Boston", "USD", 50);

            var home = Data(await Dashboards(Ann).GetDashboard());

            Assert.That(home.Currencies.Select(c => (c.Currency, c.TotalBalance, c.YouOwe, c.YouAreOwed)),
                Is.EqualTo(new[] { ("INR", 500m, 0m, 500m), ("USD", -86m, 86m, 0m) }));
            Assert.That((home.TotalBalance, home.YouOwe, home.YouAreOwed), Is.EqualTo((500m, 0m, 500m)));
            Assert.That(home.OweTo, Is.Empty);
            Assert.That(home.OwedFrom.Single().Groups.Select(g => g.GroupId), Is.EqualTo(new[] { goa }));
            Assert.That(home.Currencies[1].OweTo.Single().Groups.Select(g => (g.GroupId, g.Amount)), Is.EqualTo(new[] { (york, -136m), (boston, 50m) }));
            Assert.That(home.GroupWiseSummary.Select(g => (g.GroupId, g.Currency, g.NetBalance)),
                Is.EquivalentTo(new[] { (goa, "INR", 500m), (york, "USD", -136m), (boston, "USD", 50m) }));
        }

        [Test]
        public async Task Home_ListsGroupsWithABalanceFirst_AndSettledOnesLast()
        {
            await AddGroupAsync("Settled", "INR", 0);
            await AddGroupAsync("Owed", "INR", 500);
            await AddGroupAsync("Also settled", "USD", 0);
            await AddGroupAsync("Owes", "USD", -0.01m);

            var home = Data(await Dashboards(Ann).GetDashboard());

            Assert.That(home.GroupWiseSummary.Select(g => g.GroupName), Is.EqualTo(new[] { "Owed", "Owes", "Settled", "Also settled" }));
        }

        [Test]
        public async Task Home_WithoutInrGroups_HasZerosInTheOldFields()
        {
            await AddGroupAsync("New York", "USD", -136);

            var home = Data(await Dashboards(Ann).GetDashboard());

            Assert.That(home.Currencies.Select(c => c.Currency), Is.EqualTo(new[] { "USD" }));
            Assert.That((home.TotalBalance, home.YouOwe, home.OweTo.Count), Is.EqualTo((0m, 0m, 0)));
        }

        [TestCase("USD,EUR", "USD", "USD")]
        [TestCase("USD,EUR", "GBP", "INR")] // not available any more
        [TestCase(null, "USD", "INR")]
        public async Task Home_TellsWhichCurrencyANewGroupStartsWith(string? setting, string latest, string expected)
        {
            await AddGroupAsync("Latest", latest, 0, day: 9);
            await AddGroupAsync("Older", "EUR", 0, day: 2);

            var home = Data(await Dashboards(Ann, Setting(setting)).GetDashboard());

            Assert.That(home.NewGroupCurrency, Is.EqualTo(expected));
            Assert.That(home.NewGroupCurrencies, Is.EqualTo(setting == null ? ["INR"] : new[] { "INR", "USD", "EUR" }));
        }

        [Test]
        public async Task Home_WithoutGroups_StartsWithInr() =>
            Assert.That(Data(await Dashboards(Ann, Everything).GetDashboard()).NewGroupCurrency, Is.EqualTo("INR"));

        // ---------- the setting ----------

        [TestCase(null, "INR")]
        [TestCase("", "INR")]
        [TestCase(" sgd , USD,", "INR,USD,SGD")]
        [TestCase("JPY,USD", "INR,USD")] // JPY has no decimals
        public void Setting_AllowsInrAndTheKnownOnes(string? value, string expected) =>
            Assert.That(string.Join(",", Currency.Allowed(Setting(value))), Is.EqualTo(expected));

        [Test]
        public void Setting_TellsWhatItDoesNotKnow() =>
            Assert.That(Currency.Unknown(Setting("JPY, usd, x")), Is.EqualTo(new[] { "JPY", "X" }));

        // ---------- new groups ----------

        [TestCase(null, null, "INR")]
        [TestCase(null, "INR", "INR")]
        [TestCase(null, "USD", null)] // refused while the setting has only INR
        [TestCase("USD", "USD", "USD")]
        [TestCase("USD", "EUR", null)]
        [TestCase("USD", "usd", null)]
        [TestCase("JPY", "JPY", null)]
        public async Task CreateGroup_TakesAvailableCurrencies(string? setting, string? currency, string? expected)
        {
            var result = await Groups(Ann, Setting(setting)).CreateGroup(new() { GroupName = "Trip", Currency = currency });

            Assert.That(result, expected == null ? Is.TypeOf<BadRequestObjectResult>() : Is.TypeOf<OkObjectResult>());
            Assert.That((await _context.Groups.SingleOrDefaultAsync())?.Currency, Is.EqualTo(expected));
            if (expected != null)
                Assert.That(Json(result).GetProperty("currency").GetString(), Is.EqualTo(expected));
        }

        // ---------- changing it ----------

        private async Task<bool> CanChangeAsync(int group, int caller, IConfiguration? setting = null) =>
            Json(await Groups(caller, setting ?? Everything).GetGroupOverview(group)).GetProperty("canChangeCurrency").GetBoolean();

        [Test]
        public async Task ChangeCurrency_OfAnEmptyGroup_IsLoggedAndShown()
        {
            var group = await AddGroupAsync("London", "GBP", 0);
            Assert.That(await CanChangeAsync(group, Ann), Is.True);

            Assert.That(await Membership(Ann, Everything).ChangeCurrency(group, new() { Currency = "EUR" }), Is.TypeOf<OkObjectResult>());
            Assert.That(await Membership(Ann, Everything).ChangeCurrency(group, new() { Currency = "EUR" }), Is.TypeOf<OkObjectResult>()); // changes nothing

            Assert.That(Json(await Groups(Ann).GetGroupOverview(group)).GetProperty("currency").GetString(), Is.EqualTo("EUR"));
            var row = Json(await Dashboards(Bob).GetRecentActivity()).EnumerateArray().Single();
            Assert.That((row.GetProperty("actor").GetString(), row.GetProperty("action").GetString(), row.GetProperty("expenseName").GetString(), row.GetProperty("logType").GetString()),
                Is.EqualTo(("Ann", "updated", "the currency from GBP to EUR", "ChangeCurrency")));
            Assert.That(await CanChangeAsync(group, Ann), Is.True, "changing it is no expense");
        }

        [Test]
        public async Task ChangeCurrency_IsForThoseWhoMayRename()
        {
            var group = await AddGroupAsync("London", "GBP", 0);

            Assert.That(await CanChangeAsync(group, Bob), Is.False);
            Assert.That(Refusal(await Membership(Bob, Everything).ChangeCurrency(group, new() { Currency = "EUR" })), Is.EqualTo((403, "NOT_ALLOWED")));
            Assert.That(Refusal(await Membership(3, Everything).ChangeCurrency(group, new() { Currency = "EUR" })), Is.EqualTo((403, "NOT_ALLOWED")));
        }

        [Test]
        public async Task ChangeCurrency_TakesAvailableCurrenciesOnly()
        {
            var group = await AddGroupAsync("Flat", "INR", 0);

            Assert.That(await CanChangeAsync(group, Ann, Setting(null)), Is.False, "nothing to choose");
            Assert.That(Refusal(await Membership(Ann).ChangeCurrency(group, new() { Currency = "USD" })), Is.EqualTo((400, "INVALID_CURRENCY")));
            Assert.That(Refusal(await Membership(Ann, Everything).ChangeCurrency(group, new() { Currency = "JPY" })), Is.EqualTo((400, "INVALID_CURRENCY")));
        }

        /// <summary>Also once the expense was deleted or the payment taken back: an expense can be restored.</summary>
        [TestCase("AddExpense")]
        [TestCase("DeleteExpense")]
        [TestCase("SettleUp")]
        [TestCase("UndoSettleUp")]
        public async Task ChangeCurrency_IsRefused_OnceThereWasMoney(string left)
        {
            var group = await AddGroupAsync("London", "GBP", 0);
            _context.Add(new ActivityLog { GroupId = group, UserId = Ann, ActionType = left });
            await _context.SaveChangesAsync();

            Assert.That(await CanChangeAsync(group, Ann), Is.False);
            Assert.That(Refusal(await Membership(Ann, Everything).ChangeCurrency(group, new() { Currency = "EUR" })), Is.EqualTo((409, "CURRENCY_LOCKED")));
            Assert.That((await _context.Groups.AsNoTracking().SingleAsync()).Currency, Is.EqualTo("GBP"));
        }

        [Test]
        public async Task AddAndDeleteAnExpense_ThenChangeCurrency_IsRefused()
        {
            var group = await AddGroupAsync("London", "GBP", 0);
            var expenses = As(new ExpenseController(_context, _push), Ann);
            var added = await expenses.AddExpense(Expense(group, "GBP"));
            await expenses.DeleteExpense(Json(added).GetProperty("expenseId").GetInt32());

            Assert.That(await _context.Expenses.AnyAsync(), Is.False);
            Assert.That(Refusal(await Membership(Ann, Everything).ChangeCurrency(group, new() { Currency = "EUR" })), Is.EqualTo((409, "CURRENCY_LOCKED")));
        }

        // ---------- expenses ----------

        private static CreateExpenseDto Expense(int group, string? currency) => new()
        {
            GroupId = group, Name = "Tea", Amount = 10, PaidByUserId = Ann, Currency = currency,
            SplitDetails = [new() { UserId = Ann, Amount = 5 }, new() { UserId = Bob, Amount = 5 }]
        };

        [TestCase("USD", true)]
        [TestCase(null, true)]
        [TestCase("INR", false)]
        public async Task AddExpense_EnteredInAnotherCurrency_IsRefused(string? entered, bool saved)
        {
            var group = await AddGroupAsync("New York", "USD", 0);

            var result = await As(new ExpenseController(_context, _push), Ann).AddExpense(Expense(group, entered));

            if (!saved)
                Assert.That(Refusal(result), Is.EqualTo((409, "CURRENCY_CHANGED")));
            Assert.That(await _context.Expenses.CountAsync(), Is.EqualTo(saved ? 1 : 0));
        }

        [Test]
        public async Task ExpenseAndActivity_HaveTheCurrencyOfTheirGroup()
        {
            var group = await AddGroupAsync("New York", "USD", 0);
            var expenses = As(new ExpenseController(_context, _push), Ann);
            var id = Json(await expenses.AddExpense(Expense(group, null))).GetProperty("expenseId").GetInt32();
            await As(new SettleupController(_context, _push), Ann).SettleUp(new() { GroupId = group, PaidByUserId = Bob, PaidToUserId = Ann, Amount = 1500m / 300 });
            _context.Add(new ActivityLog { GroupId = group, UserId = Ann, ActionType = "UndoSettleUp", Amount = 123456 });
            await _context.SaveChangesAsync();

            Assert.That(Json(await expenses.GetExpenseDetails(id)).GetProperty("data").GetProperty("currency").GetString(), Is.EqualTo("USD"));
            var rows = Json(await Dashboards(Ann).GetRecentActivity()).EnumerateArray().ToList();
            Assert.That(rows.Select(r => r.GetProperty("currency").GetString()), Is.EqualTo(new[] { "USD", "USD", "USD" }));
            Assert.That(rows.Select(r => r.GetProperty("expenseName").GetString()), Does.Contain("a payment of $123,456.00"));

            await expenses.DeleteExpense(id);
            Assert.That(Json(await expenses.GetDeletedExpense(id)).GetProperty("data").GetProperty("currency").GetString(), Is.EqualTo("USD"));
        }

        // ---------- settling and reminding ----------

        [TestCase(null, 500)]
        [TestCase("INR", 500)]
        [TestCase("USD", 20)]
        public async Task SettlePerson_SettlesOneCurrency_AndUndoTakesBackOnlyThat(string? currency, decimal owed)
        {
            var (goa, york) = (await AddGroupAsync("Goa", "INR", 500), await AddGroupAsync("New York", "USD", 20));
            _context.ChangeTracker.Clear(); // like a request, which starts with nothing loaded
            var settle = As(new SettleupController(_context, _push), Ann);

            var result = await settle.SettlePerson(new() { PaidByUserId = Bob, PaidToUserId = Ann, Amount = owed, Currency = currency });

            var usd = currency == "USD";
            Assert.That(result, Is.TypeOf<OkObjectResult>());
            Assert.That((await BalanceAsync(goa), await BalanceAsync(york)), Is.EqualTo(usd ? (500m, 0m) : (0m, 20m)));
            Assert.That(_push.Events.Single().Currency, Is.EqualTo(currency ?? "INR"));

            await settle.UndoSettlePerson(new() { SettlementIds = [.. Json(result).GetProperty("settlementIds").EnumerateArray().Select(i => i.GetInt32())] });
            Assert.That((await BalanceAsync(goa), await BalanceAsync(york)), Is.EqualTo((500m, 20m)));
        }

        [Test]
        public async Task SettlePerson_WithTheAmountOfAnotherCurrency_TellsTheBalanceInTheAskedOne()
        {
            await AddGroupAsync("Goa", "INR", 500);
            var york = await AddGroupAsync("New York", "USD", 20);

            var settle = As(new SettleupController(_context, _push), Ann);
            var refused = await settle.SettlePerson(new() { PaidByUserId = Bob, PaidToUserId = Ann, Amount = 500, Currency = "USD" });

            Assert.That(Refusal(refused), Is.EqualTo((409, "BALANCE_CHANGED")));
            Assert.That((Json(refused).GetProperty("currency").GetString(), Json(refused).GetProperty("balance").GetDecimal()), Is.EqualTo(("USD", 20m)));
            Assert.That(Json(refused).GetProperty("groups").EnumerateArray().Single().GetProperty("groupId").GetInt32(), Is.EqualTo(york));
            Assert.That(await settle.SettlePerson(new() { PaidByUserId = Bob, PaidToUserId = Ann, Amount = 20, Currency = "JPY" }), Is.TypeOf<BadRequestObjectResult>());
        }

        [TestCase(null, "INR", 500)]
        [TestCase("USD", "USD", 20)]
        public async Task Reminder_IsAboutTheDebtInOneCurrency(string? asked, string currency, decimal owed)
        {
            await AddGroupAsync("Goa", "INR", 500);
            await AddGroupAsync("New York", "USD", 20);

            var result = await Dashboards(Ann).SendReminder(new() { OwedUserId = Bob, OwedToUserId = Ann, Amount = 1, Currency = asked });

            Assert.That(result, Is.TypeOf<OkObjectResult>());
            var payload = JsonSerializer.SerializeToElement(_emails.Single().Payload);
            Assert.That((payload.GetProperty("Currency").GetString(), payload.GetProperty("Amount").GetDecimal()), Is.EqualTo((currency, owed)));
            Assert.That((_push.Events.Single().Currency, _push.Events.Single().Amount), Is.EqualTo((currency, owed)));
        }

        [Test]
        public async Task Reminder_WithoutADebtInTheCurrency_IsNotSent()
        {
            await AddGroupAsync("Goa", "INR", 500);

            Assert.That(await Dashboards(Ann).SendReminder(new() { OwedUserId = Bob, OwedToUserId = Ann, Amount = 1, Currency = "USD" }), Is.TypeOf<BadRequestObjectResult>());
            Assert.That(await Dashboards(Ann).SendReminder(new() { OwedUserId = Bob, OwedToUserId = Ann, Amount = 1, Currency = "JPY" }), Is.TypeOf<BadRequestObjectResult>());
            Assert.That(_emails, Is.Empty);
        }

        // ---------- texts ----------

        [TestCase(null, "₹20.00")]
        [TestCase("INR", "₹20.00")]
        [TestCase("USD", "$20.00")]
        [TestCase("GBP", "£20.00")]
        [TestCase("AED", "AED 20.00")]
        public void Texts_ShowTheCurrency(string? currency, string expected)
        {
            var names = new Dictionary<int, string> { [Ann] = "Ann", [Bob] = "Bob" };
            Assert.That(PushDispatcher.Text(new PushEvent { Type = PushEventType.Reminder, ActorUserId = Ann, Amount = 20 }, Bob, names, null, currency).Body,
                Is.EqualTo($"Ann reminded you that you owe them {expected}"));
            Assert.That(System.Net.WebUtility.HtmlDecode(new ReminderTemplate().Build("Bob", 20, "Ann", currency)), Does.Contain($"<strong>{expected}</strong>"));
        }

        [Test]
        public async Task LeavingWithABalance_TellsItInTheCurrencyOfTheGroup()
        {
            var group = await AddGroupAsync("New York", "USD", 20);
            Assert.That(Json(await Membership(Bob).LeaveGroup(group)).GetProperty("message").GetString(), Is.EqualTo("You owe $20.00 in this group. Settle up first."));
        }

        [Test]
        public async Task Summary_HasATotalPerCurrency()
        {
            var (goa, york) = (await AddGroupAsync("Goa", "INR", 0), await AddGroupAsync("New York", "USD", 0));
            var expenses = As(new ExpenseController(_context, _push), Ann);
            foreach (var group in new[] { york, goa, york })
                await expenses.AddExpense(Expense(group, null));

            var users = As(new UserController(_context, NullLogger<UserController>.Instance), Ann);
            var summary = (UserGroupExpenseDTO)((OkObjectResult)(await users.GetUserGroupSummary()).Result!).Value!;

            Assert.That(summary.TotalPaid, Is.EqualTo(10m));
            Assert.That(summary.TotalsPaid.Select(t => (t.Currency, t.Amount)), Is.EqualTo(new[] { ("INR", 10m), ("USD", 20m) }));
            Assert.That(summary.Groups.Select(g => g.Currency), Is.EquivalentTo(new[] { "INR", "USD" }));
        }
    }
}
