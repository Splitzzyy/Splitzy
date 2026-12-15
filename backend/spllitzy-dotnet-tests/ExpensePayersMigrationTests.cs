using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using splitzy_dotnet.Models;

namespace spllitzy_dotnet_tests
{
    /// <summary>#187: the payer table migration is additive and backfills one payer per existing expense.</summary>
    [TestFixture]
    public class ExpensePayersMigrationTests
    {
        private static string Script()
        {
            // PostgreSQL SQL, generated without connecting
            using var db = new SplitzyContext(new DbContextOptionsBuilder<SplitzyContext>()
                .UseNpgsql("Host=localhost;Database=unused;Username=unused;Password=unused").Options);
            var migrations = db.Database.GetMigrations().ToList();
            var payers = migrations.Single(m => m.EndsWith("_AddExpensePayers"));
            var previous = migrations[migrations.IndexOf(payers) - 1];
            return db.GetService<IMigrator>().GenerateScript(previous, payers);
        }

        [Test]
        public void CreatesThePayerTable_WithKeyIndexAndCascadeFromExpenses()
        {
            var sql = Script();

            Assert.That(sql, Does.Contain("CREATE TABLE expense_payers"));
            Assert.That(sql, Does.Contain("CONSTRAINT expense_payers_pkey PRIMARY KEY (expense_id, user_id)"));
            Assert.That(sql, Does.Contain("REFERENCES expenses (expense_id) ON DELETE CASCADE"));
            Assert.That(sql, Does.Contain("CREATE INDEX ix_expense_payers_user_id ON expense_payers (user_id)"));
        }

        [Test]
        public void BackfillsOnePayerPerExistingExpense_AfterCreatingTheTable()
        {
            var sql = Script();

            // Only positive amounts: an older API accepted 0 or less, which would break the CHECK and fail the migration
            var backfill = "INSERT INTO expense_payers (expense_id, user_id, paid_amount) SELECT expense_id, paid_by_user_id, amount FROM expenses WHERE amount > 0;";
            Assert.That(sql, Does.Contain(backfill));
            Assert.That(sql.IndexOf(backfill, StringComparison.Ordinal), Is.GreaterThan(sql.IndexOf("CREATE TABLE expense_payers", StringComparison.Ordinal)));
        }

        [Test]
        public void ChecksThatEveryPaidAmountIsPositive()
        {
            Assert.That(Script(), Does.Contain("CONSTRAINT expense_payers_paid_amount_positive CHECK (paid_amount > 0)"));
        }

        [Test]
        public void IsForwardOnly()
        {
            // Reverting would drop the table and lose every multi-payer split
            Assert.Throws<NotSupportedException>(() => _ = new splitzy_dotnet.Migrations.AddExpensePayers().DownOperations);
        }

        [Test]
        public void IsAdditiveOnly()
        {
            var sql = Script();

            Assert.That(sql, Does.Not.Contain("DROP "));
            Assert.That(sql, Does.Not.Contain("ALTER TABLE expenses"));
            Assert.That(sql, Does.Not.Contain("DELETE FROM"));
        }
    }
}
