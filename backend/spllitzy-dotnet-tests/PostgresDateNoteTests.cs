using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using splitzy_dotnet.Models;

namespace spllitzy_dotnet_tests
{
    /// <summary>#286: the day and the note of an expense.</summary>
    public partial class PostgresTests
    {
        private static Task<(HttpStatusCode Status, JsonNode? Body)> SendExpenseAsync(HttpClient client, int caller, int group, int id, string fields, string name = "Dinner")
        {
            var body = JsonNode.Parse($$"""
                {"expenseId":{{id}},"groupId":{{group}},"name":"{{name}}","amount":100.00,"paidByUserId":{{caller}},"category":1,"splitDetails":[{"userId":{{caller}},"amount":100.00}]{{fields}}}
                """);
            return CallAsync(client, caller, id == 0 ? HttpMethod.Post : HttpMethod.Put, id == 0 ? "Expense/AddExpense" : "Expense/UpdateExpense", body);
        }

        private static async Task<int> AddWithAsync(HttpClient client, int caller, int group, string fields, string name = "Dinner")
        {
            var (status, body) = await SendExpenseAsync(client, caller, group, 0, fields, name);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), Compact(body));
            return (int)body!["expenseId"]!;
        }

        private static async Task EditWithAsync(HttpClient client, int caller, int group, int id, string fields)
        {
            var (status, body) = await SendExpenseAsync(client, caller, group, id, fields);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), Compact(body));
        }

        /// <summary>What the details say, then what is stored.</summary>
        private async Task<string> DayAndNoteAsync(HttpClient client, int caller, int id)
        {
            var data = (await CallAsync(client, caller, HttpMethod.Get, $"Expense/{id}")).Body!["data"]!;
            return $"{data["expenseDate"]} {Compact(data["note"])} / " + await StoredDayAndNoteAsync(id);
        }

        private Task<string?> StoredDayAndNoteAsync(int id) =>
            TextAsync($"SELECT concat(coalesce(expense_date::text, 'null'), ' ', coalesce('\"' || note || '\"', 'null')) AS \"Value\" FROM expenses WHERE expense_id = {id}");

        private Task EnteredAtAsync(int id, string createdAt) =>
            ExecuteAsync(_db, $"UPDATE expenses SET created_at = '{createdAt}' WHERE expense_id = {id}");

        [Test]
        public async Task ExpenseDateMigration_KeepsTheRows_AndLetsAnOlderApiWriteThem()
        {
            var name = _name + "_day";
            await ExecuteAsync(_server, $"CREATE DATABASE {name}");
            var connection = new NpgsqlConnectionStringBuilder(_server) { Database = name, Pooling = false }.ConnectionString;
            try
            {
                await using var db = new SplitzyContext(new DbContextOptionsBuilder<SplitzyContext>().UseNpgsql(connection).Options);
                var migrations = db.Database.GetMigrations().ToList();
                var ours = migrations.Single(m => m.EndsWith("_AddExpenseDateAndNote"));
                var migrator = db.GetService<IMigrator>();
                await migrator.MigrateAsync(migrations[migrations.IndexOf(ours) - 1]);

                const string insert = "INSERT INTO expenses (expense_id, group_id, name, amount, paid_by_user_id, updated_by_userid, split_per, expense_category, created_at) VALUES ";
                await ExecuteAsync(connection, $"""
                    INSERT INTO users (user_id, name, email, created_at, is_email_verified, is_registered) VALUES (1, 'Asha', 'asha@x.in', now(), true, true);
                    INSERT INTO groups (group_id, name) VALUES (1, 'Trip');
                    {insert} (5, 1, 'Dinner', 10, 1, 1, '[]', 0, '2026-01-01'), (6, 1, 'Taxi', 7.5, 1, 1, '[]', 2, NULL);
                    """);
                Task<string> RowsAsync() => db.Database.SqlQueryRaw<string>(
                    "SELECT string_agg(concat_ws('|', expense_id, group_id, name, amount, created_at), ' ' ORDER BY expense_id) AS \"Value\" FROM expenses").SingleAsync();
                Task<long> FileAsync() => db.Database.SqlQueryRaw<long>("SELECT pg_relation_filenode('expenses')::bigint AS \"Value\"").SingleAsync();
                var (rows, file) = (await RowsAsync(), await FileAsync());

                await migrator.MigrateAsync(ours);
                Assert.That((await RowsAsync(), await FileAsync()), Is.EqualTo((rows, file)), "same rows, and the table wasn't written anew");
                await ExecuteAsync(connection, insert + "(7, 1, 'Tea', 1, 1, 1, '[]', 0, now())"); // an old pod
                Assert.That(await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM expenses WHERE expense_date IS NULL AND note IS NULL").SingleAsync(), Is.EqualTo(3));
            }
            finally
            {
                await ExecuteAsync(_server, $"DROP DATABASE {name} WITH (FORCE)");
            }
        }

        [Test]
        public async Task SettlementRecorderMigration_KeepsThePayments_AndLetsAnOlderApiWriteThem()
        {
            var name = _name + "_recorder";
            await ExecuteAsync(_server, $"CREATE DATABASE {name}");
            var connection = new NpgsqlConnectionStringBuilder(_server) { Database = name, Pooling = false }.ConnectionString;
            try
            {
                await using var db = new SplitzyContext(new DbContextOptionsBuilder<SplitzyContext>().UseNpgsql(connection).Options);
                var migrations = db.Database.GetMigrations().ToList();
                var ours = migrations.Single(m => m.EndsWith("_AddSettlementRecorder"));
                var migrator = db.GetService<IMigrator>();
                await migrator.MigrateAsync(migrations[migrations.IndexOf(ours) - 1]);

                const string insert = "INSERT INTO settlements (id, group_id, paid_by, paid_to, amount, created_at) VALUES ";
                await ExecuteAsync(connection, $"""
                    INSERT INTO users (user_id, name, email, created_at, is_email_verified, is_registered)
                        VALUES (1, 'Asha', 'asha@x.in', now(), true, true), (2, 'Ben', 'ben@x.in', now(), true, true);
                    INSERT INTO groups (group_id, name) VALUES (1, 'Trip');
                    {insert} (5, 1, 1, 2, 10, '2026-01-01');
                    """);

                await migrator.MigrateAsync(ours);
                await ExecuteAsync(connection, insert + "(6, 1, 2, 1, 7.5, now())"); // an old pod
                Assert.That(await db.Settlements.OrderBy(s => s.Id).Select(s => new { s.Id, s.PaidBy, s.Amount, s.RecordedBy }).ToListAsync(),
                    Is.EqualTo(new[] { new { Id = 5, PaidBy = 1, Amount = 10m, RecordedBy = (int?)null }, new { Id = 6, PaidBy = 2, Amount = 7.5m, RecordedBy = (int?)null } }));
            }
            finally
            {
                await ExecuteAsync(_server, $"DROP DATABASE {name} WITH (FORCE)");
            }
        }

        [Test]
        public async Task DateAndNote_AreKeptUnlessSent_AndTheNoteCanBeCleared()
        {
            var (group, asha, _, _) = await SeedThreeAsync();
            await using var factory = Api();
            using var client = Client(factory);

            var plain = await AddWithAsync(client, asha, group, "");
            await EnteredAtAsync(plain, "2026-03-04 18:29:59.999");
            Assert.That(await DayAndNoteAsync(client, asha, plain), Is.EqualTo("2026-03-04 null / null null"));
            await EnteredAtAsync(plain, "2026-03-04 18:30:00");
            Assert.That(await DayAndNoteAsync(client, asha, plain), Is.EqualTo("2026-03-05 null / null null"), "midnight in India");
            await EditWithAsync(client, asha, group, plain, ",\"expenseDate\":null,\"note\":\"  \"");
            Assert.That(await StoredDayAndNoteAsync(plain), Is.EqualTo("null null"));

            var id = await AddWithAsync(client, asha, group, ",\"expenseDate\":\"2024-02-29\",\"note\":\"  Table 4\\nask Ben <b>  \"");
            Assert.That(await StoredDayAndNoteAsync(id), Is.EqualTo("2024-02-29 \"Table 4\nask Ben <b>\""));
            var data = (await CallAsync(client, asha, HttpMethod.Get, $"Expense/{id}")).Body!["data"]!;
            Assert.That(((string?)data["expenseDate"], (string?)data["note"]), Is.EqualTo(("2024-02-29", "Table 4\nask Ben <b>")));

            foreach (var kept in new[] { "", ",\"expenseDate\":null,\"note\":null" })
            {
                await EditWithAsync(client, asha, group, id, kept);
                Assert.That(await StoredDayAndNoteAsync(id), Is.EqualTo("2024-02-29 \"Table 4\nask Ben <b>\""), $"after '{kept}'");
            }
            await EditWithAsync(client, asha, group, id, ",\"expenseDate\":\"2000-01-01\"");
            Assert.That(await StoredDayAndNoteAsync(id), Does.StartWith("2000-01-01 \"Table"));
            await EditWithAsync(client, asha, group, id, ",\"note\":\"\"");
            Assert.That(await DayAndNoteAsync(client, asha, id), Is.EqualTo("2000-01-01 null / 2000-01-01 null"));
        }

        [Test]
        public async Task BadDatesAndNotes_AreRefused_AndNothingIsStored()
        {
            var (group, asha, _, _) = await SeedThreeAsync();
            var (_, dan, _, _) = await SeedThreeAsync();
            await using var factory = Api();
            using var client = Client(factory);
            var firstToday = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(14)); // where the day starts first
            var id = await AddWithAsync(client, asha, group, $",\"expenseDate\":\"{firstToday:yyyy-MM-dd}\",\"note\":\" {new string('é', 500)} \"");
            var (row, balances, logs) = (await RowsAsync(id), await BalancesAsync(group), await LogsAsync(group));

            foreach (var bad in new[]
            {
                "\"expenseDate\":\"1999-12-31\"", $"\"expenseDate\":\"{firstToday.AddDays(2):yyyy-MM-dd}\"", "\"expenseDate\":\"0001-01-01\"", "\"expenseDate\":\"2026-02-30\"",
                "\"expenseDate\":\"2026-01-02T00:00:00Z\"", "\"expenseDate\":\"\"", "\"expenseDate\":20260102", $"\"note\":\"{new string('x', 501)}\"", "\"note\":\"a\\u0000b\"", "\"note\":5"
            })
                foreach (var target in new[] { 0, id })
                    Assert.That((await SendExpenseAsync(client, asha, group, target, "," + bad)).Status, Is.EqualTo(HttpStatusCode.BadRequest), $"{target} {bad}");

            foreach (var target in new[] { 0, id })
                Assert.That((await SendExpenseAsync(client, dan, group, target, ",\"note\":\"mine\"")).Status, Is.EqualTo(HttpStatusCode.Forbidden), "not a member");
            Assert.That((await RowsAsync(id), await BalancesAsync(group), await LogsAsync(group)), Is.EqualTo((row, balances, logs)));
        }

        [Test]
        public async Task AnEditOfOnlyTheDateOrNote_IsInTheHistory_AndTheNotesTextIsNot()
        {
            var (group, asha, ben, _) = await SeedThreeAsync();
            await using var factory = Api();
            using var client = Client(factory);
            var id = await AddWithAsync(client, asha, group, "");
            await EnteredAtAsync(id, "2026-03-04 20:00:00"); // the 5th in India

            foreach (var (fields, date, note) in new[]
            {
                (",\"expenseDate\":\"2026-03-05\"", "null", "null"), // what it was already
                (",\"expenseDate\":\"2026-02-28\"", """{"from":"2026-03-05","to":"2026-02-28"}""", "null"),
                (",\"note\":\"first secret\"", "null", "\"added\""),
                (",\"note\":\"second secret\"", "null", "\"changed\""),
                (",\"note\":\" second secret \"", "null", "null"),
                (",\"note\":\"\"", "null", "\"removed\""),
                (",\"expenseDate\":\"2026-03-01\",\"note\":\"third secret\"", """{"from":"2026-02-28","to":"2026-03-01"}""", "\"added\"")
            })
            {
                await EditWithAsync(client, asha, group, id, fields);
                foreach (var changes in new[]
                {
                    (await HistoryAsync(client, ben, id))["events"]![0]!["changes"]!,
                    (await CallAsync(client, ben, HttpMethod.Get, "Dashboard/recent")).Body![0]!["changes"]!
                })
                {
                    Assert.That((Compact(changes["expenseDate"]), Compact(changes["note"])), Is.EqualTo((date, note)), fields);
                    Assert.That((changes["name"], changes["amount"]), Is.EqualTo(((JsonNode?)null, (JsonNode?)null)));
                }
            }

            // A note that somebody removed is gone. Only a deletion keeps the last one, for restoring
            Assert.That(string.Concat(await DetailsAsync(group)), Does.Not.Contain("secret"));
            await RemoveAsync(client, asha, id);
            Assert.That(string.Concat(await DetailsAsync(group)), Does.Contain("third secret").And.Not.Contain("first").And.Not.Contain("second"));
            Assert.That(Compact(await HistoryAsync(client, ben, id)), Does.Not.Contain("secret"));
        }

        [Test]
        public async Task DateAndNote_SurviveDeletingAndRestoring_AlsoWhenTheyAreMissing()
        {
            var (group, asha, ben, _) = await SeedThreeAsync();
            await using var factory = Api();
            using var client = Client(factory);
            var full = await AddWithAsync(client, asha, group, ",\"expenseDate\":\"2025-12-31\",\"note\":\"Room 12\\nfloor 3\"");
            var plain = await AddWithAsync(client, asha, group, "");
            await EnteredAtAsync(plain, "2026-03-04 20:00:00");

            foreach (var (id, day, note) in new[] { (full, "2025-12-31", "\"Room 12\\nfloor 3\""), (plain, "2026-03-05", "null") })
            {
                var row = await RowsAsync(id);
                await RemoveAsync(client, ben, id);
                var deleted = (await CallAsync(client, ben, HttpMethod.Get, $"Expense/{id}/deleted")).Body!["data"]!;
                Assert.That(((string?)deleted["expenseDate"], Compact(deleted["note"])), Is.EqualTo((day, note)));
                Assert.That((await RestoreAsync(client, ben, id)).Status, Is.EqualTo(HttpStatusCode.OK));
                Assert.That(await RowsAsync(id), Is.EqualTo(row));
                Assert.That(string.Concat(await DetailsAsync(group)), Does.Not.Contain("Room 12"), "only needed until it is restored");
                Assert.That((await HistoryAsync(client, ben, id))["events"]!.AsArray().Select(e => e!["details"]), Has.All.Not.Null);
            }
            Assert.That(await StoredDayAndNoteAsync(plain), Is.EqualTo("null null"));

            // As the release before this one stored a deletion
            await RemoveAsync(client, ben, full);
            await ExecuteAsync(_db, $"UPDATE activity_log SET details = details - 'expenseDate' - 'note' WHERE expense_ref = {full}");
            Assert.That((await CallAsync(client, ben, HttpMethod.Get, $"Expense/{full}/deleted")).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await RestoreAsync(client, ben, full)).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await StoredDayAndNoteAsync(full), Is.EqualTo("null null"));
        }

        [Test]
        public async Task GroupOverview_HasWhatIsWithoutADayOrTimeLast_OnEveryPage()
        {
            var (group, asha, ben, _) = await SeedThreeAsync();
            await using var factory = Api();
            using var client = Client(factory);
            foreach (var (name, createdAt, day) in new[]
            {
                ("nothing 1", "NULL", null), ("nothing 2", "NULL", null), ("day only", "NULL", "2026-03-06"),
                ("day and time", "'2026-03-01 08:00:00'", "2026-03-06"), ("time only", "'2026-03-02 08:00:00'", (string?)null)
            })
            {
                var id = await AddWithAsync(client, asha, group, day == null ? "" : $",\"expenseDate\":\"{day}\"", name);
                await ExecuteAsync(_db, $"UPDATE expenses SET created_at = {createdAt} WHERE expense_id = {id}");
            }
            await ExecuteAsync(_db, $"INSERT INTO settlements (group_id, paid_by, paid_to, amount, created_at) VALUES ({group}, {ben}, {asha}, 1, NULL), ({group}, {ben}, {asha}, 2, '2026-03-01')");

            async Task<string[]> Page(string list, string field, string query) =>
                [.. (await CallAsync(client, ben, HttpMethod.Get, $"Group/GetGroupOverview/{group}{query}")).Body![list]!.AsArray().Select(row => row![field]!.ToString())];
            foreach (var (list, field, expected) in new[]
            {
                ("expenses", "name", new[] { "day and time", "day only", "time only", "nothing 2", "nothing 1" }),
                ("settlements", "amount", new[] { "2.00", "1.00" })
            })
            {
                Assert.That(await Page(list, field, ""), Is.EqualTo(expected));
                var pages = new List<string>();
                for (var offset = 0; offset < expected.Length; offset++)
                    pages.AddRange(await Page(list, field, $"?limit=1&offset={offset}"));
                Assert.That(pages, Is.EqualTo(expected), "page by page");
            }
        }

        [Test]
        public void ChangesWithAnUnknownWordForTheNote_AreNotRead()
        {
            foreach (var (word, read) in new[] { ("null", true), ("\"added\"", true), ("\"changed\"", true), ("\"removed\"", true), ("\"Added\"", false), ("\"my secret\"", false), ("\"\"", false) })
                Assert.That(ExpenseSnapshot.ReadChanges($$"""{"note":{{word}}}""") != null, Is.EqualTo(read), word);
        }

        [Test]
        public async Task NoNoteIsLeftInTheLog_AfterDeletingAndRestoringTwice()
        {
            var (group, asha, _, _) = await SeedThreeAsync();
            await using var factory = Api();
            using var client = Client(factory);
            var id = await AddWithAsync(client, asha, group, ",\"note\":\"text A\"");
            foreach (var next in new[] { "text B", "" })
            {
                await RemoveAsync(client, asha, id);
                Assert.That((await RestoreAsync(client, asha, id)).Status, Is.EqualTo(HttpStatusCode.OK));
                if (next != "") await EditWithAsync(client, asha, group, id, $",\"note\":\"{next}\"");
            }
            Assert.That(await StoredDayAndNoteAsync(id), Is.EqualTo("null \"text B\""));
            Assert.That(await TextAsync($"SELECT string_agg(to_jsonb(l)::text, ' ') AS \"Value\" FROM activity_log l"), Does.Contain("RestoreExpense").And.Not.Contain("text A").And.Not.Contain("text B"));
        }

        [Test]
        public async Task GroupOverview_IsOrderedByDay_ThenByWhenItWasEntered_OnEveryPage()
        {
            var (group, asha, ben, _) = await SeedThreeAsync();
            await using var factory = Api();
            using var client = Client(factory);
            async Task<int> Entered(string name, string createdAt, string? day)
            {
                var id = await AddWithAsync(client, asha, group, day == null ? "" : $",\"expenseDate\":\"{day}\",\"note\":\"hidden\"", name);
                await EnteredAtAsync(id, createdAt);
                return id;
            }
            await Entered("before midnight", "2026-03-04 18:29:59", null); // the 4th
            await Entered("at midnight", "2026-03-04 18:30:00", null); // the 5th
            await Entered("backdated", "2026-03-10 08:00:00", "2026-03-04");
            await Entered("long ago", "2026-03-11 08:00:00", "2019-01-01");
            await Entered("same time 1", "2026-03-06 08:00:00", null);
            await Entered("same time 2", "2026-03-06 08:00:00", "2026-03-06");
            await Entered("last", "2026-03-09 08:00:00", null);

            async Task<string[]> Page(string query)
            {
                var expenses = (await CallAsync(client, ben, HttpMethod.Get, $"Group/GetGroupOverview/{group}{query}")).Body!["expenses"]!.AsArray();
                Assert.That(expenses.Select(e => e!["note"]), Has.All.Null);
                return [.. expenses.Select(e => $"{e!["expenseDate"]} {e["name"]}")];
            }
            var all = await Page("");
            Assert.That(all, Is.EqualTo(new[]
            {
                "2026-03-09 last", "2026-03-06 same time 2", "2026-03-06 same time 1", "2026-03-05 at midnight",
                "2026-03-04 backdated", "2026-03-04 before midnight", "2019-01-01 long ago"
            }));
            Assert.That((await Page("?limit=3")).Concat(await Page("?limit=3&offset=3")).Concat(await Page("?limit=3&offset=6")), Is.EqualTo(all));
        }
    }
}
