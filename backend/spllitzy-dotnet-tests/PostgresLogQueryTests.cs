using System.Data.Common;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using splitzy_dotnet.Models;

namespace spllitzy_dotnet_tests
{
    /// <summary>What the queries on activity_log cost (#281, #282): the index on expense_ref, and details read only where they are needed.</summary>
    public partial class PostgresTests
    {
        /// <summary>Runs every query a second time, to see its plan and what it returns.</summary>
        private sealed class QueryWatch(string connection) : DbCommandInterceptor
        {
            public List<(string Sql, string Plan, List<Dictionary<string, object>> Rows)> Queries { get; } = [];

            public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData data, DbDataReader result, CancellationToken token = default)
            {
                if (!command.CommandText.StartsWith("SELECT"))
                    return result;
                await using var again = new NpgsqlConnection(connection);
                await again.OpenAsync(token);
                async Task<List<Dictionary<string, object>>> RowsAsync(string sql)
                {
                    await using var copy = new NpgsqlCommand(sql, again);
                    foreach (NpgsqlParameter parameter in command.Parameters)
                        copy.Parameters.Add(parameter.Clone());
                    await using var reader = await copy.ExecuteReaderAsync(token);
                    var rows = new List<Dictionary<string, object>>();
                    while (await reader.ReadAsync(token))
                        rows.Add(Enumerable.Range(0, reader.FieldCount).DistinctBy(reader.GetName).ToDictionary(reader.GetName, reader.GetValue));
                    return rows;
                }
                var plan = string.Join('\n', (await RowsAsync("EXPLAIN " + command.CommandText)).Select(r => r.Values.Single()));
                Queries.Add((command.CommandText, plan, await RowsAsync(command.CommandText)));
                return result;
            }

            public IEnumerable<string> LogPlans => Queries.Where(q => q.Sql.Contains("FROM activity_log")).Select(q => q.Plan);
        }

        private async Task<QueryWatch> WatchAsync(Func<SplitzyContext, Task<IActionResult>> run)
        {
            var watch = new QueryWatch(_db);
            await using var db = new SplitzyContext(new DbContextOptionsBuilder<SplitzyContext>().UseNpgsql(_db).AddInterceptors(watch).Options);
            Assert.That(await run(db), Is.InstanceOf<OkObjectResult>().Or.InstanceOf<NotFoundObjectResult>());
            return watch;
        }

        [Test]
        public async Task ExpenseRefIndexMigration_KeepsTheLogs_UpAndDown()
        {
            var name = _name + "_ref";
            await ExecuteAsync(_server, $"CREATE DATABASE {name}");
            var connection = new NpgsqlConnectionStringBuilder(_server) { Database = name, Pooling = false }.ConnectionString;
            try
            {
                await using var db = new SplitzyContext(new DbContextOptionsBuilder<SplitzyContext>().UseNpgsql(connection).Options);
                var migrations = db.Database.GetMigrations().ToList();
                var ours = migrations.Single(m => m.EndsWith("_AddExpenseRefIndex"));
                var before = migrations[migrations.IndexOf(ours) - 1];
                var migrator = db.GetService<IMigrator>();
                await migrator.MigrateAsync(before);
                await ExecuteAsync(connection, """
                    INSERT INTO users (user_id, name, email, created_at, is_email_verified, is_registered) VALUES (1, 'Asha', 'asha@x.in', now(), true, true);
                    INSERT INTO groups (group_id, name) VALUES (1, 'Trip');
                    INSERT INTO activity_log (group_id, user_id, expense_ref, details, action_type, description, amount, created_at)
                        VALUES (1, 1, 5, '{"v": 1}', 'DeleteExpense', 'Dinner', 10, '2026-01-01'), (1, 1, NULL, NULL, 'SettleUp', 'Paid 5', 5, '2026-01-02');
                    """);
                Task<string> RowsAsync() => db.Database.SqlQueryRaw<string>("SELECT string_agg(a::text, E'\n' ORDER BY id) AS \"Value\" FROM activity_log a").SingleAsync();
                Task<string?> IndexAsync() => db.Database.SqlQueryRaw<string?>("SELECT indexdef AS \"Value\" FROM pg_indexes WHERE indexname = 'IX_activity_log_expense_ref'").SingleOrDefaultAsync();
                var rows = await RowsAsync();

                for (var i = 0; i < 2; i++)
                {
                    await migrator.MigrateAsync(ours);
                    Assert.That(await IndexAsync(), Does.EndWith("USING btree (expense_ref) WHERE (expense_ref IS NOT NULL)"));
                    Assert.That(await RowsAsync(), Is.EqualTo(rows));
                    await migrator.MigrateAsync(before);
                    Assert.That((await IndexAsync(), await RowsAsync()), Is.EqualTo(((string?)null, rows)));
                }
            }
            finally
            {
                await ExecuteAsync(_server, $"DROP DATABASE {name} WITH (FORCE)");
            }
        }

        [Test]
        public async Task LogsOfAnExpense_AreFoundByTheIndex_NotByReadingTheGroup()
        {
            var (group, asha, ben, _) = await SeedThreeAsync();
            await using var factory = Api();
            using var client = Client(factory);
            var live = await AddAsync(client, asha, group, "Lunch", 100, asha, (asha, 50), (ben, 50));
            var deleted = await AddAsync(client, asha, group, "Dinner", 100, asha, (asha, 50), (ben, 50));
            await RemoveAsync(client, asha, deleted);
            // One large group among many small ones: the planner knows the size of a group only when the query names it
            await ExecuteAsync(_db, $"INSERT INTO groups (name) SELECT 'Small' FROM generate_series(1, 3000); " +
                $"INSERT INTO activity_log (group_id, user_id, expense_ref, action_type, amount, created_at) " +
                $"SELECT {group}, {ben}, 1000000 + n, 'UpdateExpense', 1, now() FROM generate_series(1, 20000) n; " +
                $"INSERT INTO activity_log (group_id, user_id, action_type, amount, created_at) SELECT group_id, {ben}, 'SettleUp', 1, now() FROM groups; " +
                $"INSERT INTO group_members (group_id, user_id, joined_at) SELECT group_id, {ben}, now() FROM groups WHERE name = 'Small'; " +
                "ANALYZE activity_log; ANALYZE groups; ANALYZE group_members");

            // The newest logs come from the groups; what belongs to an expense doesn't
            var feed = string.Join('\n', (await WatchAsync(db => Dashboards(db, asha).GetRecentActivity(50))).Queries.Select(q => q.Plan));
            Assert.That(feed.Split("IX_activity_log_group_id"), Has.Length.LessThanOrEqualTo(2), feed);
            Assert.That(feed, Does.Contain("IX_activity_log_expense_ref").And.Contain("IX_activity_log_expense_id"));

            foreach (var (what, run) in new (string, Func<SplitzyContext, Task<IActionResult>>)[]
            {
                ("history", db => Expenses(db, asha).GetExpenseHistory(live)),
                ("history of a deleted one", db => Expenses(db, asha).GetExpenseHistory(deleted)),
                ("deleted", db => Expenses(db, asha).GetDeletedExpense(deleted)),
                ("unknown", db => Expenses(db, asha).GetDeletedExpense(999999)),
                ("restore", db => Expenses(db, asha).RestoreExpense(deleted))
            })
            {
                var plans = (await WatchAsync(run)).LogPlans.ToList();
                Assert.That(plans, Is.Not.Empty, what);
                Assert.That(plans, Has.All.Contain("IX_activity_log_expense_ref").And.All.Not.Contain("IX_activity_log_group_id"), what);
            }
        }

        [TestCase("[1]", true)]
        [TestCase("[1, 1]", false, Description = "would insert the share twice")]
        [TestCase("[2]", false)]
        [TestCase("[]", false)]
        public void Snapshot_NeedsEachPersonOfTheSharesOnceInItsOrder(string order, bool readable)
        {
            var json = $$"""{"v": 1, "name": "Dinner", "amount": 5, "category": 1, "paidBy": 1, "payers": {"1": 10}, "shares": {"1": 7}, "order": {{order}}}""";
            Assert.That(ExpenseSnapshot.Read(json) != null, Is.EqualTo(readable), "amounts that don't add up are no reason");
        }

        [Test]
        public async Task DeleteAndRestore_DontLoadTheLogs_AndTheDeletedExpenseReadsTwo()
        {
            var (group, asha, ben, _) = await SeedThreeAsync();
            await using var factory = Api();
            using var client = Client(factory);
            var id = await AddAsync(client, asha, group, "Dinner", 100, asha, (asha, 50), (ben, 50));
            for (var i = 0; i < 5; i++)
                await EditAsync(client, ben, id, group, "Dinner " + i, 100, asha, 1, (asha, 50), (ben, 50));
            await ExecuteAsync(_db, $"UPDATE activity_log SET expense_ref = NULL WHERE group_id = {group}"); // from before #281
            static int LogsRead(QueryWatch watch) => watch.Queries.Where(q => q.Sql.Contains("FROM activity_log")).Sum(q => q.Rows.Count);

            Assert.That(LogsRead(await WatchAsync(db => Expenses(db, ben).DeleteExpense(id))), Is.Zero, "delete");
            Assert.That(await TextAsync($"SELECT count(*)::text AS \"Value\" FROM activity_log WHERE expense_ref = {id} AND expense_id IS NULL"), Is.EqualTo("7"));

            // Read again after the query, when the expense is deleted for good
            var read = await WatchAsync(db => Expenses(db, asha).GetDeletedExpense(id));
            Assert.That(LogsRead(read), Is.EqualTo(2), "the deletion, and who added it");

            // The group, and the state to restore
            var restored = await WatchAsync(db => Expenses(db, asha).RestoreExpense(id));
            Assert.That(LogsRead(restored), Is.EqualTo(2), "restore");
            Assert.That(await TextAsync($"SELECT count(*)::text AS \"Value\" FROM activity_log WHERE expense_ref = {id} AND expense_id = {id}"), Is.EqualTo("8"));
        }

        [Test]
        public async Task Activity_ReadsDetails_OnlyOfWhatWasEdited()
        {
            var (group, asha, ben, _) = await SeedThreeAsync();
            await using var factory = Api();
            using var client = Client(factory);
            var plain = await AddAsync(client, asha, group, "Lunch", 100, asha, (asha, 50), (ben, 50));
            var edited = await AddAsync(client, asha, group, "Dinner", 100, asha, (asha, 50), (ben, 50));
            await EditAsync(client, ben, edited, group, "Dinner", 200, asha, 1, (asha, 100), (ben, 100));
            await RemoveAsync(client, asha, await AddAsync(client, asha, group, "Snacks", 10, asha, (ben, 10)));

            var queries = (await WatchAsync(db => Dashboards(db, asha).GetRecentActivity(50))).Queries;
            var expenses = queries.Single(q => q.Rows.Any(r => r.ContainsKey("PaidBy"))).Rows;
            Assert.That(expenses.Where(r => r["Version"] is string).Select(r => r["expense_id"]), Is.EqualTo(new object[] { edited }));
            Assert.That(expenses.Select(r => r["expense_id"]), Does.Contain(plain));
            var logs = queries.Single(q => q.Rows.Any(r => r.ContainsKey("Changes"))).Rows;
            Assert.That(logs.Where(r => r["Version"] is string).Select(r => r["ActionType"]).Distinct(), Is.EqualTo(new object[] { "UpdateExpense" }));
        }
    }
}
