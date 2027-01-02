using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Npgsql;
using splitzy_dotnet.Controllers;
using splitzy_dotnet.DTO;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Models;

namespace spllitzy_dotnet_tests
{
    /// <summary>#328: what the in-memory provider can't show about currencies: the migration, the lock and the sums in SQL.</summary>
    public partial class PostgresTests
    {
        private static Task<IActionResult> ChangeCurrency(SplitzyContext db, int caller, int group, string currency) =>
            As(new GroupMembershipController(db, NullLogger<GroupMembershipController>.Instance, Mock.Of<ISplitzyConfig>(),
                new ConfigurationBuilder().AddInMemoryCollection([new(Currency.ConfigKey, "USD,EUR")]).Build()), caller)
                .ChangeCurrency(group, new() { Currency = currency });

        private static CreateExpenseDto Tea(int group, int ann, int bob, string? currency) => new()
        {
            GroupId = group, Name = "Tea", Amount = 10, PaidByUserId = ann, Currency = currency,
            SplitDetails = [new() { UserId = ann, Amount = 5 }, new() { UserId = bob, Amount = 5 }]
        };

        [Test]
        public async Task CurrencyMigration_MakesExistingGroupsInr_AndSoDoesAnOlderApi()
        {
            var name = "splitzy_test_" + Guid.NewGuid().ToString("N");
            await ExecuteAsync(_server, $"CREATE DATABASE {name}");
            var connection = new NpgsqlConnectionStringBuilder(_server) { Database = name, Pooling = false }.ConnectionString;
            try
            {
                await using var db = new SplitzyContext(new DbContextOptionsBuilder<SplitzyContext>().UseNpgsql(connection).Options);
                var migrator = db.GetService<IMigrator>();
                await migrator.MigrateAsync("20261231175424_AddSettlementRecorder");
                await ExecuteAsync(connection, "INSERT INTO groups (name) VALUES ('Before')");

                await migrator.MigrateAsync();
                await ExecuteAsync(connection, "INSERT INTO groups (name) VALUES ('By an older API')");

                Assert.That(await db.Groups.Select(g => g.Currency).ToListAsync(), Is.EqualTo(new[] { "INR", "INR" }));
            }
            finally
            {
                await ExecuteAsync(_server, $"DROP DATABASE {name} WITH (FORCE)");
            }
        }

        [TestCase("")]
        [TestCase("US")]
        [TestCase("usd")]
        public async Task Database_RefusesWhatIsNoCurrencyCode(string currency)
        {
            var (group, _, _) = await SeedGroupAsync();
            await using var db = NewContext();

            Assert.That(async () => await db.Groups.Where(g => g.GroupId == group).ExecuteUpdateAsync(s => s.SetProperty(g => g.Currency, currency)),
                Throws.TypeOf<PostgresException>().With.Property("ConstraintName").EqualTo("groups_currency_code"));
        }

        [Test]
        public async Task AddingAnExpense_ThatWaitsWhileTheCurrencyChanges_IsRefused()
        {
            var (group, ann, bob) = await SeedGroupAsync();

            var result = await WhileWaitingForTheGroup(group, $"UPDATE groups SET currency = 'USD' WHERE group_id = {group}",
                db => Expenses(db, ann).AddExpense(Tea(group, ann, bob, "INR")));

            Assert.That(Status(result), Is.EqualTo(409));
            await using var check = NewContext();
            Assert.That(await check.Expenses.AnyAsync(e => e.GroupId == group && e.Name == "Tea"), Is.False);
        }

        [Test]
        public async Task ChangingTheCurrency_ThatWaitsWhileAnExpenseIsAdded_IsRefused()
        {
            var (ann, bob) = ((await AddUsersAsync(1))[0], (await AddUsersAsync(1))[0]);
            var group = await AddGroupAsync(ann, ann, bob);

            var result = await WhileWaitingForTheGroup(group,
                $"INSERT INTO activity_log (group_id, user_id, action_type) VALUES ({group}, {ann}, 'AddExpense')",
                db => ChangeCurrency(db, ann, group, "USD"));

            Assert.That(Status(result), Is.EqualTo(409));
            await using var check = NewContext();
            Assert.That((await check.Groups.SingleAsync(g => g.GroupId == group)).Currency, Is.EqualTo("INR"));
        }

        [Test]
        public async Task AddingAnExpenseAndChangingTheCurrencyAtOnce_OnlyOneHappens()
        {
            var (ann, bob) = ((await AddUsersAsync(1))[0], (await AddUsersAsync(1))[0]);
            for (var round = 0; round < 10; round++)
            {
                var group = await AddGroupAsync(ann, ann, bob);

                var results = await AtOnce(2, (db, i) => i == 0 ? Expenses(db, ann).AddExpense(Tea(group, ann, bob, "INR")) : ChangeCurrency(db, ann, group, "USD"));

                Assert.That(results.Select(Status), Is.EquivalentTo(new[] { 200, 409 }));
                await using var check = NewContext();
                var added = await check.Expenses.AnyAsync(e => e.GroupId == group);
                Assert.That((await check.Groups.SingleAsync(g => g.GroupId == group)).Currency, Is.EqualTo(added ? "INR" : "USD"));
            }
        }

        [Test]
        public async Task HomeFeedSummaryAndSettling_KeepCurrenciesApart()
        {
            var (ann, bob) = ((await AddUsersAsync(1))[0], (await AddUsersAsync(1))[0]);
            var (goa, york) = (await AddGroupAsync(ann, ann, bob), await AddGroupAsync(ann, ann, bob));
            await using var db = NewContext();
            Assert.That(Status(await ChangeCurrency(db, ann, york, "USD")), Is.EqualTo(200));
            await AddExpenseAsync(goa, ann, bob, 1000);
            await AddExpenseAsync(york, ann, bob, 40);

            var home = Json((await Dashboards(db, ann).GetDashboard()).Result!);
            Assert.That(home.GetProperty("totalBalance").GetDecimal(), Is.EqualTo(500m));
            Assert.That(home.GetProperty("currencies").EnumerateArray().Select(c => (c.GetProperty("currency").GetString(), c.GetProperty("totalBalance").GetDecimal())),
                Is.EqualTo(new[] { ("INR", 500m), ("USD", 20m) }));

            var feed = Json(await Dashboards(db, ann).GetRecentActivity()).EnumerateArray().Where(r => r.GetProperty("expenseId").ValueKind != System.Text.Json.JsonValueKind.Null);
            Assert.That(feed.Select(r => (r.GetProperty("groupId").GetInt32(), r.GetProperty("currency").GetString())), Is.EquivalentTo(new[] { (goa, "INR"), (york, "USD") }));

            var summary = Json((await As(new UserController(db, NullLogger<UserController>.Instance), ann).GetUserGroupSummary()).Result!);
            Assert.That(summary.GetProperty("totalPaid").GetDecimal(), Is.EqualTo(1000m));
            Assert.That(summary.GetProperty("totalsPaid").EnumerateArray().Select(t => (t.GetProperty("currency").GetString(), t.GetProperty("amount").GetDecimal())),
                Is.EqualTo(new[] { ("INR", 1000m), ("USD", 40m) }));

            await using var settling = NewContext();
            var settled = await As(new SettleupController(settling), ann).SettlePerson(new() { PaidByUserId = bob, PaidToUserId = ann, Amount = 20, Currency = "USD" });
            Assert.That(Status(settled), Is.EqualTo(200));
            Assert.That((await BalanceAsync(goa, ann), await BalanceAsync(york, ann)), Is.EqualTo((500m, 0m)));
        }
    }
}
