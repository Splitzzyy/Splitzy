using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using splitzy_dotnet.Controllers;
using splitzy_dotnet.DTO;
using splitzy_dotnet.Models;

namespace spllitzy_dotnet_tests
{
    /// <summary>#187: an expense paid by several people, each with their own amount.</summary>
    [TestFixture]
    public class MultiplePayersTests
    {
        private SplitzyContext _context = null!;
        private ExpenseController _expenses = null!;
        private int _groupId;
        private int[] _u = null!;   // four group members
        private int _outsider;

        [SetUp]
        public async Task Setup()
        {
            _context = TestHelper.CreateTestContext();
            var users = Enumerable.Range(1, 4).Select(i => TestHelper.CreateTestUser($"u{i}@example.com", $"User {i}")).ToList();
            var outsider = TestHelper.CreateTestUser("outsider@example.com", "Outsider");
            var group = TestHelper.CreateTestGroup("Trip");
            _context.Users.AddRange(users);
            _context.Users.Add(outsider);
            _context.Groups.Add(group);
            await _context.SaveChangesAsync();
            _context.GroupMembers.AddRange(users.Select(u => TestHelper.CreateTestGroupMember(group.GroupId, u.UserId)));
            await _context.SaveChangesAsync();

            _groupId = group.GroupId;
            _u = users.Select(u => u.UserId).ToArray();
            _outsider = outsider.UserId;

            _expenses = new ExpenseController(_context);
            TestHelper.SetCaller(_expenses, _u[0]);
        }

        [TearDown]
        public void TearDown() => _context.Dispose();

        private static List<SplitDetailDto> Pay(params (int UserId, decimal Amount)[] payments) =>
            payments.Select(p => new SplitDetailDto { UserId = p.UserId, Amount = p.Amount }).ToList();

        /// <summary>₹1000 split equally between the four members.</summary>
        private CreateExpenseDto Dinner(List<SplitDetailDto>? payments, int? paidBy = null) => new()
        {
            GroupId = _groupId,
            PaidByUserId = paidBy ?? payments?.First().UserId ?? _u[0],
            Amount = 1000,
            Name = "Dinner",
            SplitDetails = _u.Select(id => new SplitDetailDto { UserId = id, Amount = 250 }).ToList(),
            Payments = payments
        };

        private decimal Balance(int userId) =>
            _context.GroupBalances.AsNoTracking().SingleOrDefault(b => b.GroupId == _groupId && b.UserId == userId)?.NetBalance ?? 0;

        private decimal[] Balances() => _u.Select(Balance).ToArray();

        // ---------- add ----------

        [Test]
        public async Task AddExpense_TwoPayers_CreditsEachPayerTheirAmount()
        {
            var result = await _expenses.AddExpense(Dinner(Pay((_u[0], 600), (_u[1], 400))));

            Assert.That(result, Is.TypeOf<OkObjectResult>());
            Assert.That(Balances(), Is.EqualTo(new[] { 350m, 150m, -250m, -250m }));
            Assert.That(_context.ExpensePayers.Select(p => new { p.UserId, p.PaidAmount }).OrderBy(p => p.UserId),
                Is.EqualTo(new[] { new { UserId = _u[0], PaidAmount = 600m }, new { UserId = _u[1], PaidAmount = 400m } }));
            Assert.That(_context.Expenses.Single().PaidByUserId, Is.EqualTo(_u[0]), "paidByUserId stays the primary payer");
        }

        [Test]
        public async Task AddExpense_NoPaymentsField_BehavesLikeSinglePayer()
        {
            // Released apps send no payments: the primary payer paid it all, stored as one payer row
            var result = await _expenses.AddExpense(Dinner(null, _u[2]));

            Assert.That(result, Is.TypeOf<OkObjectResult>());
            Assert.That(Balances(), Is.EqualTo(new[] { -250m, -250m, 750m, -250m }));
            var payer = _context.ExpensePayers.Single();
            Assert.That((payer.UserId, payer.PaidAmount), Is.EqualTo((_u[2], 1000m)));
        }

        [Test]
        public async Task AddExpense_NoPaymentsField_PayerNotMember_Returns400()
        {
            Assert.That(await _expenses.AddExpense(Dinner(null, _outsider)), Is.TypeOf<BadRequestObjectResult>());
            Assert.That(_context.Expenses.Count(), Is.Zero);
        }

        [Test]
        public async Task AddExpense_OddPaise_PaymentsAddUpExactly()
        {
            var dto = Dinner(Pay((_u[0], 50.01m), (_u[1], 50.00m)));
            dto.Amount = 100.01m;
            dto.SplitDetails = [new() { UserId = _u[2], Amount = 100.01m }];

            Assert.That(await _expenses.AddExpense(dto), Is.TypeOf<OkObjectResult>());
            Assert.That(Balances(), Is.EqualTo(new[] { 50.01m, 50.00m, -100.01m, 0m }));
        }

        [Test]
        public async Task AddExpense_PayerNotInSplit_LendsEverythingTheyPaid()
        {
            var dto = Dinner(Pay((_u[0], 700), (_u[3], 300)));
            dto.SplitDetails = [new() { UserId = _u[1], Amount = 500 }, new() { UserId = _u[2], Amount = 500 }];

            Assert.That(await _expenses.AddExpense(dto), Is.TypeOf<OkObjectResult>());
            Assert.That(Balances(), Is.EqualTo(new[] { 700m, -500m, -500m, 300m }));
        }

        // Index into the members (-1 = the outsider), amount
        [TestCase(new[] { 0, 1 }, new[] { 600.0, 300.0 }, 0, TestName = "AddExpense_PaymentsSumMismatch_Returns400_NoWrites")]
        [TestCase(new[] { 0, 0 }, new[] { 600.0, 400.0 }, 0, TestName = "AddExpense_DuplicatePayer_Returns400_NoWrites")]
        [TestCase(new[] { 0, -1 }, new[] { 600.0, 400.0 }, 0, TestName = "AddExpense_PayerNotMember_Returns400_NoWrites")]
        [TestCase(new[] { 0, 1 }, new[] { 1000.0, 0.0 }, 0, TestName = "AddExpense_ZeroPayerAmount_Returns400_NoWrites")]
        [TestCase(new[] { 0, 1 }, new[] { 1100.0, -100.0 }, 0, TestName = "AddExpense_NegativePayerAmount_Returns400_NoWrites")]
        [TestCase(new[] { 0, 1 }, new[] { 600.005, 399.995 }, 0, TestName = "AddExpense_PayerAmountWithMoreThanTwoDecimals_Returns400_NoWrites")]
        [TestCase(new[] { 0, 1 }, new[] { 600.0, 400.0 }, 2, TestName = "AddExpense_PaidByUserIdNotInPayments_Returns400_NoWrites")]
        [TestCase(new int[0], new double[0], 0, TestName = "AddExpense_EmptyPayments_Returns400_NoWrites")]
        [TestCase(new[] { 0, 1 }, new[] { 1200.0, -200.0 }, 0, TestName = "AddExpense_PayerAmountOverTheTotal_Returns400_NoWrites")]
        [TestCase(new[] { 0, 1 }, new[] { 7e28, 7e28 }, 0, TestName = "AddExpense_PaymentsTooLargeToSum_Returns400_NoWrites")]
        public async Task AddExpense_InvalidPayments_Returns400_NoWrites(int[] who, double[] amounts, int paidBy)
        {
            var payments = who.Select((w, i) => new SplitDetailDto { UserId = w < 0 ? _outsider : _u[w], Amount = (decimal)amounts[i] }).ToList();

            var result = await _expenses.AddExpense(Dinner(payments, _u[paidBy]));

            Assert.That(result, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(_context.Expenses.Count(), Is.Zero);
            Assert.That(_context.ExpensePayers.Count(), Is.Zero);
            Assert.That(_context.GroupBalances.Count(), Is.Zero);
        }

        [Test]
        public async Task AddExpense_NullPaymentEntry_Returns400_NoWrites()
        {
            // "payments": [null] in the JSON
            var result = await _expenses.AddExpense(Dinner([null!], _u[0]));

            Assert.That(result, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(_context.Expenses.Count(), Is.Zero);
        }

        // ---------- delete ----------

        private async Task<int> AddDinnerAsync(List<SplitDetailDto>? payments, int? paidBy = null)
        {
            var ok = (OkObjectResult)await _expenses.AddExpense(Dinner(payments, paidBy));
            return (int)ok.Value!.GetType().GetProperty("expenseId")!.GetValue(ok.Value)!;
        }

        [Test]
        public async Task DeleteExpense_MultiPayer_RestoresAllBalancesToZero()
        {
            var id = await AddDinnerAsync(Pay((_u[0], 600), (_u[1], 400)));

            Assert.That(await _expenses.DeleteExpense(id), Is.TypeOf<OkObjectResult>());

            Assert.That(Balances(), Is.All.EqualTo(0m));
            Assert.That(_context.ExpensePayers.Count(), Is.Zero);
        }

        [Test]
        public async Task DeleteExpense_ByNonMember_Returns403_BalancesUnchanged()
        {
            var id = await AddDinnerAsync(Pay((_u[0], 600), (_u[1], 400)));
            TestHelper.SetCaller(_expenses, _outsider);

            Assert.That(await _expenses.DeleteExpense(id), Is.TypeOf<ForbidResult>());
            Assert.That(Balances(), Is.EqualTo(new[] { 350m, 150m, -250m, -250m }));
            Assert.That(_context.ExpensePayers.Count(), Is.EqualTo(2));
        }

        // ---------- update ----------

        private UpdateExpenseDto Edit(int expenseId, List<SplitDetailDto>? payments, int? paidBy = null) => new()
        {
            ExpenseId = expenseId,
            GroupId = _groupId,
            PaidByUserId = paidBy ?? payments?.First().UserId ?? _u[0],
            Amount = 1000,
            Name = "Dinner",
            SplitDetails = _u.Select(id => new SplitDetailDto { UserId = id, Amount = 250 }).ToList(),
            Payments = payments
        };

        [Test]
        public async Task UpdateExpense_SingleToMultiPayer_RebalancesCorrectly()
        {
            var id = await AddDinnerAsync(null, _u[0]);

            Assert.That(await _expenses.UpdateExpense(Edit(id, Pay((_u[2], 300), (_u[3], 700)))), Is.TypeOf<OkObjectResult>());

            Assert.That(Balances(), Is.EqualTo(new[] { -250m, -250m, 50m, 450m }));
            Assert.That(_context.ExpensePayers.Select(p => p.UserId).OrderBy(x => x), Is.EqualTo(new[] { _u[2], _u[3] }));
            Assert.That(_context.Expenses.Single().PaidByUserId, Is.EqualTo(_u[2]));
        }

        [Test]
        public async Task UpdateExpense_MultiToSinglePayer_WithOneEntryPayments_RebalancesCorrectly()
        {
            var id = await AddDinnerAsync(Pay((_u[0], 600), (_u[1], 400)));

            Assert.That(await _expenses.UpdateExpense(Edit(id, Pay((_u[1], 1000)))), Is.TypeOf<OkObjectResult>());

            Assert.That(Balances(), Is.EqualTo(new[] { -250m, 750m, -250m, -250m }));
            Assert.That(_context.ExpensePayers.Single().UserId, Is.EqualTo(_u[1]));
        }

        [Test]
        public async Task UpdateExpense_MultiPayerWithoutPayments_Returns409_NoWrites()
        {
            // An app that doesn't know about payments must not collapse several payers into one
            var id = await AddDinnerAsync(Pay((_u[0], 600), (_u[1], 400)));
            var edit = Edit(id, null, _u[0]);
            edit.Name = "Renamed";

            Assert.That(await _expenses.UpdateExpense(edit), Is.TypeOf<ConflictObjectResult>());

            Assert.That(Balances(), Is.EqualTo(new[] { 350m, 150m, -250m, -250m }));
            Assert.That(_context.ExpensePayers.Count(), Is.EqualTo(2));
            Assert.That(_context.Expenses.AsNoTracking().Single().Name, Is.EqualTo("Dinner"));
        }

        [Test]
        public async Task UpdateExpense_SinglePayerWithoutPayments_StillChangesThePayer()
        {
            var id = await AddDinnerAsync(null, _u[0]);

            Assert.That(await _expenses.UpdateExpense(Edit(id, null, _u[3])), Is.TypeOf<OkObjectResult>());

            Assert.That(Balances(), Is.EqualTo(new[] { -250m, -250m, -250m, 750m }));
            var payer = _context.ExpensePayers.Single();
            Assert.That((payer.UserId, payer.PaidAmount), Is.EqualTo((_u[3], 1000m)));
        }

        [Test]
        public async Task UpdateExpense_InvalidPayments_Returns400_NoWrites()
        {
            var id = await AddDinnerAsync(Pay((_u[0], 600), (_u[1], 400)));

            Assert.That(await _expenses.UpdateExpense(Edit(id, Pay((_u[0], 600), (_u[1], 300)))), Is.TypeOf<BadRequestObjectResult>());
            Assert.That(await _expenses.UpdateExpense(Edit(id, Pay((_u[0], 600), (_outsider, 400)))), Is.TypeOf<BadRequestObjectResult>());

            Assert.That(Balances(), Is.EqualTo(new[] { 350m, 150m, -250m, -250m }));
            Assert.That(_context.ExpensePayers.Count(), Is.EqualTo(2));
        }

        [Test]
        public async Task AddEditDelete_MultiPayer_ConservesBalances()
        {
            // Ported from splitzy-android-app backend-tests (MultiplePaymentsAddEditDeleteConserveBalances)
            var id = await AddDinnerAsync(Pay((_u[0], 300), (_u[1], 700)));
            Assert.That(Balances().Sum(), Is.Zero);

            Assert.That(await _expenses.UpdateExpense(Edit(id, Pay((_u[0], 800), (_u[1], 200)))), Is.TypeOf<OkObjectResult>());
            Assert.That(Balances(), Is.EqualTo(new[] { 550m, -50m, -250m, -250m }));

            Assert.That(await _expenses.DeleteExpense(id), Is.TypeOf<OkObjectResult>());
            Assert.That(Balances(), Is.All.EqualTo(0m));
        }

        // ---------- read ----------

        private ExpenseDetailsResponseDto Details(IActionResult result)
        {
            var value = ((OkObjectResult)result).Value!;
            return (ExpenseDetailsResponseDto)value.GetType().GetProperty("Data")!.GetValue(value)!;
        }

        [Test]
        public async Task GetExpenseDetails_ReturnsPaymentsAndPrimaryPaidBy()
        {
            var id = await AddDinnerAsync(Pay((_u[1], 600), (_u[0], 400)));

            var details = Details(await _expenses.GetExpenseDetails(id));

            Assert.That((details.PaidBy.UserId, details.PaidBy.UserName), Is.EqualTo((_u[1], "User 2")));
            Assert.That(details.Payments.Select(p => (p.UserId, p.UserName, p.Amount)).OrderBy(p => p.UserId),
                Is.EqualTo(new[] { (_u[0], "User 1", 400m), (_u[1], "User 2", 600m) }));
        }

        [Test]
        public async Task GetExpenseDetails_SinglePayer_ReturnsOnePayment()
        {
            var id = await AddDinnerAsync(null, _u[3]);

            var details = Details(await _expenses.GetExpenseDetails(id));

            Assert.That(details.Payments.Select(p => (p.UserId, p.UserName, p.Amount)), Is.EqualTo(new[] { (_u[3], "User 4", 1000m) }));
        }

        [Test]
        public async Task GetExpenseDetails_ByNonMember_Returns403()
        {
            var id = await AddDinnerAsync(Pay((_u[0], 600), (_u[1], 400)));
            TestHelper.SetCaller(_expenses, _outsider);

            Assert.That(await _expenses.GetExpenseDetails(id), Is.TypeOf<ForbidResult>());
        }

        // ---------- capabilities (Android checks this before offering or sending multiple payers) ----------

        [Test]
        public void Capabilities_SaysWhatThisServerSupports()
        {
            var value = ((OkObjectResult)_expenses.Capabilities()).Value!;

            Assert.That(System.Text.Json.JsonSerializer.Serialize(value, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)),
                Is.EqualTo("{\"multiplePayers\":true,\"expenseDateAndNote\":true}"));
        }

        [Test]
        public void Capabilities_IsGetCapabilities_AndRequiresSignIn()
        {
            var method = typeof(ExpenseController).GetMethod(nameof(ExpenseController.Capabilities))!;

            Assert.That(method.GetCustomAttributes(typeof(HttpGetAttribute), false).Cast<HttpGetAttribute>().Single().Template, Is.EqualTo("capabilities"));
            Assert.That(method.GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute), true), Is.Empty);
            Assert.That(typeof(ExpenseController).GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), true), Is.Not.Empty);
        }

        // ---------- group expense list ----------

        private async Task<System.Text.Json.JsonElement> OverviewExpenseAs(int callerId)
        {
            var groups = new GroupController(_context, Moq.Mock.Of<Microsoft.Extensions.Logging.ILogger<GroupController>>(),
                Moq.Mock.Of<splitzy_dotnet.Services.Interfaces.IMessageProducer>());
            TestHelper.SetCaller(groups, callerId);
            var result = (OkObjectResult)await groups.GetGroupOverview(_groupId);
            return System.Text.Json.JsonSerializer.SerializeToElement(result.Value).GetProperty("Expenses").EnumerateArray().Single();
        }

        [TestCase(0, 350, 0)]     // paid 600, owes 250
        [TestCase(1, 0, 150)]     // paid part (100) but less than their 250 share
        [TestCase(2, 0, 250)]     // paid nothing
        public async Task GroupOverview_UsesWhatTheCallerActuallyPaid(int member, decimal youLent, decimal youOwe)
        {
            await AddDinnerAsync(Pay((_u[0], 600), (_u[1], 100), (_u[3], 300)));

            var e = await OverviewExpenseAs(_u[member]);

            Assert.That(e.GetProperty("YouLent").GetDecimal(), Is.EqualTo(youLent));
            Assert.That(e.GetProperty("YouOwe").GetDecimal(), Is.EqualTo(youOwe));
            Assert.That(e.GetProperty("PayerCount").GetInt32(), Is.EqualTo(3));
            Assert.That(e.GetProperty("PaidBy").GetString(), Is.EqualTo("User 1"), "primary payer");
        }

        [Test]
        public async Task GroupOverview_SinglePayer_Unchanged()
        {
            await AddDinnerAsync(null, _u[0]);

            var mine = await OverviewExpenseAs(_u[0]);
            var theirs = await OverviewExpenseAs(_u[1]);

            Assert.That((mine.GetProperty("YouLent").GetDecimal(), mine.GetProperty("YouOwe").GetDecimal()), Is.EqualTo((750m, 0m)));
            Assert.That((theirs.GetProperty("YouLent").GetDecimal(), theirs.GetProperty("YouOwe").GetDecimal()), Is.EqualTo((0m, 250m)));
            Assert.That(mine.GetProperty("PayerCount").GetInt32(), Is.EqualTo(1));
        }

        // ---------- dashboard recent activity ----------

        private async Task<RecentActivityDTO> RecentAs(int callerId)
        {
            var dashboard = new DashboardController(_context, Moq.Mock.Of<splitzy_dotnet.Services.Interfaces.IMessageProducer>(),
                Moq.Mock.Of<Microsoft.Extensions.Logging.ILogger<DashboardController>>());
            TestHelper.SetCaller(dashboard, callerId);
            var items = (List<RecentActivityDTO>)((OkObjectResult)await dashboard.GetRecentActivity()).Value!;
            return items.Single(a => a.Action == "added");
        }

        [TestCase(0, "You", "get_back", 350)]      // primary payer: paid 600, share 250
        [TestCase(1, "User 1", "get_back", 150)]   // paid 400, share 250
        [TestCase(2, "User 1", "owe", 250)]        // paid nothing
        public async Task RecentActivity_ImpactUsesWhatTheCallerPaid(int member, string actor, string type, decimal amount)
        {
            await AddDinnerAsync(Pay((_u[0], 600), (_u[1], 400)));

            var item = await RecentAs(_u[member]);

            Assert.That(item.Actor, Is.EqualTo(actor));
            Assert.That((item.Impact.Type, item.Impact.Amount), Is.EqualTo((type, amount)));
        }

        // ---------- profile total paid ----------

        private async Task<decimal> TotalPaidOf(int userId)
        {
            var users = new UserController(_context, Moq.Mock.Of<Microsoft.Extensions.Logging.ILogger<UserController>>());
            TestHelper.SetCaller(users, userId);
            var result = await users.GetUserGroupSummary();
            return ((UserGroupExpenseDTO)((OkObjectResult)result.Result!).Value!).TotalPaid;
        }

        [Test]
        public async Task TotalPaid_SumsOnlyWhatTheUserPaid()
        {
            await AddDinnerAsync(Pay((_u[0], 600), (_u[1], 400)));
            await AddDinnerAsync(null, _u[1]);

            Assert.That(await TotalPaidOf(_u[0]), Is.EqualTo(600m), "primary payer of the first: only their 600, not 1000");
            Assert.That(await TotalPaidOf(_u[1]), Is.EqualTo(1400m), "400 + the whole second dinner");
            Assert.That(await TotalPaidOf(_u[2]), Is.EqualTo(0m));
        }

        // ---------- expenses without payer rows (written by an API older than #187 after the migration) ----------

        private async Task<int> AddLegacyDinnerAsync(int paidBy)
        {
            var id = await AddDinnerAsync(null, paidBy);
            _context.ExpensePayers.RemoveRange(_context.ExpensePayers.Where(p => p.ExpenseId == id));
            await _context.SaveChangesAsync();
            _context.ChangeTracker.Clear();
            return id;
        }

        [Test]
        public async Task DeleteExpense_WithoutPayerRows_RestoresAllBalancesToZero()
        {
            var id = await AddLegacyDinnerAsync(_u[2]);

            Assert.That(await _expenses.DeleteExpense(id), Is.TypeOf<OkObjectResult>());

            Assert.That(Balances(), Is.All.EqualTo(0m));
        }

        [Test]
        public async Task UpdateExpense_WithoutPayerRows_ReversesThePrimaryPayer()
        {
            var id = await AddLegacyDinnerAsync(_u[2]);

            Assert.That(await _expenses.UpdateExpense(Edit(id, Pay((_u[0], 600), (_u[1], 400)))), Is.TypeOf<OkObjectResult>());

            Assert.That(Balances(), Is.EqualTo(new[] { 350m, 150m, -250m, -250m }));
            Assert.That(_context.ExpensePayers.Count(), Is.EqualTo(2));
        }

        [Test]
        public async Task GetExpenseDetails_WithoutPayerRows_ReturnsThePrimaryPayer()
        {
            var id = await AddLegacyDinnerAsync(_u[2]);

            var details = Details(await _expenses.GetExpenseDetails(id));

            Assert.That(details.Payments.Select(p => (p.UserId, p.UserName, p.Amount)), Is.EqualTo(new[] { (_u[2], "User 3", 1000m) }));
        }

        [Test]
        public async Task BackfillExpensePayers_AddsOnlyMissingRows_AndIsIdempotent()
        {
            var legacy = await AddLegacyDinnerAsync(_u[2]);
            await AddDinnerAsync(Pay((_u[0], 600), (_u[1], 400)));

            Assert.That(splitzy_dotnet.Extensions.Helper.BackfillExpensePayers(_context), Is.EqualTo(1));
            Assert.That(splitzy_dotnet.Extensions.Helper.BackfillExpensePayers(_context), Is.Zero);

            var payer = _context.ExpensePayers.AsNoTracking().Single(p => p.ExpenseId == legacy);
            Assert.That((payer.UserId, payer.PaidAmount), Is.EqualTo((_u[2], 1000m)));
            Assert.That(_context.ExpensePayers.Count(), Is.EqualTo(3));
        }

        [TestCase(0)]
        [TestCase(-50)]
        public async Task BackfillExpensePayers_SkipsNonPositiveLegacyAmounts(decimal amount)
        {
            // Older APIs accepted such amounts; a payer row for them would break the paid_amount > 0 check and,
            // since SaveChanges is all-or-nothing, also stop the other missing rows from being added
            var bad = await AddLegacyDinnerAsync(_u[1]);
            var legacy = await AddLegacyDinnerAsync(_u[2]);
            var row = _context.Expenses.Single(e => e.ExpenseId == bad);
            row.Amount = amount;
            await _context.SaveChangesAsync();

            Assert.That(splitzy_dotnet.Extensions.Helper.BackfillExpensePayers(_context), Is.EqualTo(1));
            Assert.That(_context.ExpensePayers.AsNoTracking().Select(p => p.ExpenseId), Is.EqualTo(new[] { legacy }));
        }

        // ---------- group summary ----------

        [Test]
        public async Task GroupSummary_ReportsPayerCount()
        {
            await AddDinnerAsync(Pay((_u[0], 600), (_u[1], 400)));
            await AddDinnerAsync(null, _u[2]);
            var groups = new GroupController(_context, Moq.Mock.Of<Microsoft.Extensions.Logging.ILogger<GroupController>>(),
                Moq.Mock.Of<splitzy_dotnet.Services.Interfaces.IMessageProducer>());
            TestHelper.SetCaller(groups, _u[0]);

            var summary = (GroupDTO.GroupSummaryDTO)((OkObjectResult)(await groups.GetGroupSummary(_groupId)).Result!).Value!;

            Assert.That(summary.Expenses.Select(e => (e.PaidBy, e.PayerCount)).OrderBy(e => e.PaidBy),
                Is.EqualTo(new[] { ("User 1", 2), ("User 3", 1) }));
        }
    }
}
