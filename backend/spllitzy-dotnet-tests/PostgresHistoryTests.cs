using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using splitzy_dotnet.DTO;
using splitzy_dotnet.Models;

namespace spllitzy_dotnet_tests
{
    /// <summary>#281: the history of an expense, inside the expense and in Activity.</summary>
    public partial class PostgresTests
    {
        private static async Task<(HttpStatusCode Status, JsonNode? Body)> CallAsync(HttpClient client, int caller, HttpMethod method, string path, object? body = null)
        {
            using var request = new HttpRequestMessage(method, "/api/" + path) { Content = body == null ? null : JsonContent.Create(body) };
            request.Headers.Authorization = new("Bearer", AccessToken(caller, DateTime.UtcNow));
            using var response = await client.SendAsync(request);
            var text = await response.Content.ReadAsStringAsync();
            return (response.StatusCode, text.StartsWith('{') || text.StartsWith('[') ? JsonNode.Parse(text) : null);
        }

        private static async Task<JsonNode> HistoryAsync(HttpClient client, int caller, int expense, string query = "")
        {
            var (status, body) = await CallAsync(client, caller, HttpMethod.Get, $"Expense/{expense}/history{query}");
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body?.ToJsonString());
            return body!;
        }

        private static async Task<int> AddAsync(HttpClient client, int caller, int group, string name, decimal amount, int payer, params (int User, decimal Amount)[] shares)
        {
            var (status, body) = await CallAsync(client, caller, HttpMethod.Post, "Expense/AddExpense", Body(0, group, name, amount, payer, 1, shares));
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body?.ToJsonString());
            return (int)body!["expenseId"]!;
        }

        private static async Task EditAsync(HttpClient client, int caller, int expense, int group, string name, decimal amount, int payer, int category, params (int User, decimal Amount)[] shares)
        {
            var (status, body) = await CallAsync(client, caller, HttpMethod.Put, "Expense/UpdateExpense", Body(expense, group, name, amount, payer, category, shares));
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body?.ToJsonString());
        }

        private static object Body(int id, int group, string name, decimal amount, int payer, int category, (int User, decimal Amount)[] shares) => new
        {
            expenseId = id, groupId = group, name, amount, paidByUserId = payer, category,
            splitDetails = shares.Select(s => new { userId = s.User, amount = s.Amount })
        };

        /// <summary>Asha, Ben and Chen, in a group that Asha created.</summary>
        private async Task<(int Group, int Asha, int Ben, int Chen)> SeedThreeAsync()
        {
            var (asha, ben, chen) = ((await AddAccountAsync("Asha")).UserId, (await AddAccountAsync("Ben")).UserId, (await AddAccountAsync("Chen")).UserId);
            return (await AddGroupAsync(asha, asha, ben, chen), asha, ben, chen);
        }

        private async Task<List<string?>> DetailsAsync(int group)
        {
            await using var db = NewContext();
            return await db.Database.SqlQuery<string?>($"SELECT details::text AS \"Value\" FROM activity_log WHERE group_id = {group} ORDER BY id").ToListAsync();
        }

        private static string Compact(JsonNode? node) => node?.ToJsonString() ?? "null";

        // ---------- the migration ----------

        /// <summary>On a database with rows from before; the other tests migrate an empty one.</summary>
        [Test]
        public async Task ExpenseHistoryMigration_KeepsTheLogs_AndLetsAnOlderApiWriteThem()
        {
            var name = _name + "_old";
            await ExecuteAsync(_server, $"CREATE DATABASE {name}");
            var connection = new NpgsqlConnectionStringBuilder(_server) { Database = name, Pooling = false }.ConnectionString;
            try
            {
                await using var db = new SplitzyContext(new DbContextOptionsBuilder<SplitzyContext>().UseNpgsql(connection).Options);
                var migrations = db.Database.GetMigrations().ToList();
                var ours = migrations.Single(m => m.EndsWith("_AddExpenseHistory"));
                var migrator = db.GetService<IMigrator>();
                await migrator.MigrateAsync(migrations[migrations.IndexOf(ours) - 1]);

                const string insert = "INSERT INTO activity_log (group_id, user_id, expense_id, action_type, description, amount, created_at) VALUES ";
                await ExecuteAsync(connection, $"""
                    INSERT INTO users (user_id, name, email, created_at, is_email_verified, is_registered) VALUES (1, 'Asha', 'asha@x.in', now(), true, true);
                    INSERT INTO groups (group_id, name) VALUES (1, 'Trip');
                    INSERT INTO expenses (expense_id, group_id, name, amount, paid_by_user_id, updated_by_userid, split_per, expense_category) VALUES (5, 1, 'Dinner', 10, 1, 1, '[]', 0);
                    {insert} (1, 1, 5, 'AddExpense', 'Dinner', 10, '2026-01-01'), (1, 1, 5, 'UpdateExpense', 'Dinner', 10, '2026-01-02'),
                        (1, 1, NULL, 'DeleteExpense', 'Snacks', 7.5, '2026-01-03'), (1, 1, NULL, 'SettleUp', 'Paid 5', 5, '2026-01-04'), (1, 1, NULL, 'LeaveGroup', 'the group', NULL, NULL);
                    """);
                Task<string> RowsAsync() => db.Database.SqlQueryRaw<string>(
                    "SELECT string_agg(concat_ws('|', id, group_id, user_id, expense_id, action_type, description, amount, created_at), E'\n' ORDER BY id) AS \"Value\" FROM activity_log").SingleAsync();
                Task<long> FileAsync() => db.Database.SqlQueryRaw<long>("SELECT pg_relation_filenode('activity_log')::bigint AS \"Value\"").SingleAsync();
                var (rows, file) = (await RowsAsync(), await FileAsync());

                await migrator.MigrateAsync(ours);
                Assert.That(await RowsAsync(), Is.EqualTo(rows));
                Assert.That(await FileAsync(), Is.EqualTo(file), "the table was written anew");
                Assert.That(await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM activity_log WHERE expense_ref IS NULL AND details IS NULL").SingleAsync(), Is.EqualTo(5));

                await ExecuteAsync(connection, insert + "(1, 1, 5, 'UpdateExpense', 'Dinner', 11, '2026-01-05')"); // an old pod
                rows = await RowsAsync();
                await migrator.MigrateAsync(migrations[migrations.IndexOf(ours) - 1]);
                Assert.That(await RowsAsync(), Is.EqualTo(rows), "going down keeps the logs");
                await migrator.MigrateAsync();
                Assert.That(await RowsAsync(), Is.EqualTo(rows));
            }
            finally
            {
                await ExecuteAsync(_server, $"DROP DATABASE {name} WITH (FORCE)");
            }
        }

        // ---------- inside the expense ----------

        [Test]
        public async Task SplitBetweenThree_EditedToTwo_ShowsBothEvents_InTheExpenseAndInActivity()
        {
            var (group, asha, ben, chen) = await SeedThreeAsync();
            await using var factory = Api();
            using var client = Client(factory);
            var id = await AddAsync(client, asha, group, "Dinner", 900, asha, (chen, 300), (asha, 300), (ben, 300));
            await EditAsync(client, ben, id, group, "Dinner", 900, asha, 1, (asha, 450), (ben, 450));

            var history = await HistoryAsync(client, ben, id);
            string User(int user, string name) => $$"""{"userId":{{user}},"userName":"{{name}}"}""";
            string Share(int user, string name, string amount) => $$"""{"userId":{{user}},"userName":"{{name}}","amount":{{amount}}}""";
            string Change(int user, string name, string from, string to) => $$"""{"userId":{{user}},"userName":"{{name}}","from":{{from}},"to":{{to}}}""";
            var events = history["events"]!.AsArray();
            Assert.That((events.Count, (bool)history["more"]!), Is.EqualTo((2, false)));
            Assert.That(events.Select(e => (string?)e!["createdAt"]), Has.All.Contain("T").And.All.Not.EndWith("Z"));
            foreach (var e in events)
            {
                Assert.That((int)e!["id"]!, Is.Positive);
                e.AsObject().Remove("id");
                e.AsObject().Remove("createdAt");
            }
            Assert.That(Compact(events[0]), Is.EqualTo(
                $$"""{"type":"updated","user":{{User(ben, "Ben")}},"name":"Dinner","amount":900.00,"details":{"category":1,"payers":[{{Share(asha, "Asha", "900.00")}}],"shares":[{{Share(asha, "Asha", "450.00")}},{{Share(ben, "Ben", "450.00")}}]}""" +
                $$""","changes":{"name":null,"amount":null,"category":null,"paidBy":null,"payers":[],"shares":[{{Change(asha, "Asha", "300.00", "450.00")}},{{Change(ben, "Ben", "300.00", "450.00")}},{{Change(chen, "Chen", "300.00", "null")}}],"expenseDate":null,"note":null}""" + "}"));
            Assert.That(Compact(events[1]), Is.EqualTo(
                $$"""{"type":"added","user":{{User(asha, "Asha")}},"name":"Dinner","amount":900.00,"details":{"category":1,"payers":[{{Share(asha, "Asha", "900.00")}}]""" +
                $$""","shares":[{{Share(chen, "Chen", "300.00")}},{{Share(asha, "Asha", "300.00")}},{{Share(ben, "Ben", "300.00")}}]},"changes":null}"""), "the shares in the order they were saved");

            var feed = (await CallAsync(client, chen, HttpMethod.Get, "Dashboard/recent")).Body!.AsArray();
            Assert.That(Compact(feed[0]!["changes"]), Is.EqualTo(
                """{"name":null,"amount":null,"category":null,"payers":false,"shares":true,"added":[],"addedCount":0,"removed":["You"],"removedCount":1,"expenseDate":null,"note":null}"""));
            Assert.That((string?)feed[0]!["original"], Is.Null);
            Assert.That(Compact(feed[1]!["original"]), Is.EqualTo(
                """{"name":"Dinner","amount":900.00,"category":1,"paidBy":"Asha","yourShare":300.00,"impact":{"type":"owe","amount":300.00}}"""));
            Assert.That((Compact(feed[1]!["yourShare"]), Compact(feed[1]!["impact"]!["amount"]), feed[1]!["changes"]), Is.EqualTo(("0", "0", (JsonNode?)null)),
                "as now, for installed apps");
        }

        [Test]
        public async Task EveryChange_IsStoredWithOldAndNewValue_ByIdOnly()
        {
            var (group, asha, ben, chen) = await SeedThreeAsync();
            await using var factory = Api();
            using var client = Client(factory);
            var id = await AddAsync(client, asha, group, "Dinner", 900, asha, (asha, 300), (ben, 600));
            await EditAsync(client, asha, id, group, "Lunch <b>", 1000, ben, 2, (ben, 600), (chen, 400));

            var stored = await DetailsAsync(group);
            Assert.That(string.Concat(stored), Does.Not.Contain("Asha").And.Not.Contain("Ben").And.Not.Contain("@"));
            var details = JsonNode.Parse(stored[1]!)!;
            Assert.That(JsonNode.DeepEquals(details["changes"], JsonNode.Parse($$"""
                {"name":["Dinner","Lunch <b>"],"amount":[900.00,1000.00],"category":[1,2],"paidBy":[{{asha}},{{ben}}],
                 "payers":{"{{asha}}":[900.00,null],"{{ben}}":[null,1000.00]},"shares":{"{{asha}}":[300.00,null],"{{chen}}":[null,400.00]} }
                """)), Is.True, Compact(details["changes"]));

            var change = (await HistoryAsync(client, chen, id))["events"]![0]!["changes"]!;
            Assert.That(Compact(change["name"]), Is.EqualTo("""{"from":"Dinner","to":"Lunch \u003Cb\u003E"}"""));
            Assert.That(Compact(change["amount"]), Is.EqualTo("""{"from":900.00,"to":1000.00}"""));
            Assert.That(Compact(change["category"]), Is.EqualTo("""{"from":1,"to":2}"""));
            Assert.That(((string?)change["paidBy"]!["from"]!["userName"], (string?)change["paidBy"]!["to"]!["userName"]), Is.EqualTo(("Asha", "Ben")));
            Assert.That(change["payers"]!.AsArray().Count, Is.EqualTo(2));

            var feed = (await CallAsync(client, asha, HttpMethod.Get, "Dashboard/recent")).Body![0]!["changes"]!;
            Assert.That(Compact(feed), Is.EqualTo(
                """{"name":{"from":"Dinner","to":"Lunch \u003Cb\u003E"},"amount":{"from":900.00,"to":1000.00},"category":{"from":1,"to":2},"payers":true,"shares":true,"added":["Chen"],"addedCount":1,"removed":["You"],"removedCount":1,"expenseDate":null,"note":null}"""));
        }

        [Test]
        public async Task SavingWithoutAChange_IsLoggedAsNow_AndSaysThatNothingChanged()
        {
            var (group, asha, ben, _) = await SeedThreeAsync();
            await using var factory = Api();
            using var client = Client(factory);
            var id = await AddAsync(client, asha, group, "Dinner", 900.5m, asha, (asha, 450.25m), (ben, 450.25m));
            await EditAsync(client, asha, id, group, "Dinner", 900.50m, asha, 1, (ben, 450.250m), (asha, 450.25m));

            Assert.That(Compact(JsonNode.Parse((await DetailsAsync(group))[1]!)!["changes"]), Is.EqualTo("{}"));
            Assert.That(Compact((await HistoryAsync(client, asha, id))["events"]![0]!["changes"]), Is.EqualTo(
                """{"name":null,"amount":null,"category":null,"paidBy":null,"payers":[],"shares":[],"expenseDate":null,"note":null}"""));
            var row = (await CallAsync(client, asha, HttpMethod.Get, "Dashboard/recent")).Body![0]!;
            Assert.That(((string?)row["action"], Compact(row["changes"])), Is.EqualTo(("updated",
                """{"name":null,"amount":null,"category":null,"payers":false,"shares":false,"added":[],"addedCount":0,"removed":[],"removedCount":0,"expenseDate":null,"note":null}""")));
        }

        [Test]
        public async Task EditsAtOnce_FormAChain()
        {
            var (group, asha, ben, _) = await SeedThreeAsync();
            await using var factory = Api();
            using var client = Client(factory);
            var id = await AddAsync(client, asha, group, "Dinner", 100, asha, (asha, 50), (ben, 50));

            await Task.WhenAll(Enumerable.Range(1, 8).Select(i => EditAsync(client, asha, id, group, "Dinner", 100 + i * 2, asha, 1, (asha, 50 + i), (ben, 50 + i))));

            var amount = 100m;
            foreach (var e in (await HistoryAsync(client, ben, id))["events"]!.AsArray().Reverse().Skip(1))
            {
                Assert.That((decimal)e!["changes"]!["amount"]!["from"]!, Is.EqualTo(amount));
                amount = (decimal)e["changes"]!["amount"]!["to"]!;
                Assert.That((decimal)e["amount"]!, Is.EqualTo(amount));
            }
            await using var db = NewContext();
            Assert.That(await db.Expenses.Where(e => e.ExpenseId == id).Select(e => e.Amount).SingleAsync(), Is.EqualTo(amount));
        }

        [Test]
        public async Task History_ComesInPagesOf20_InTheOrderOfTheLogs_WithOneQueryForNames()
        {
            var (group, asha, ben, chen) = await SeedThreeAsync();
            await using var factory = Api();
            using var client = Client(factory);
            var id = await AddAsync(client, asha, group, "Dinner", 100, asha, (asha, 50), (ben, 50));
            async Task<int> QueriesAsync()
            {
                var commands = new List<string>();
                await using var db = NewContext(commands);
                Assert.That(await Expenses(db, asha).GetExpenseHistory(id), Is.InstanceOf<OkObjectResult>());
                return commands.Count;
            }
            Assert.That(await QueriesAsync(), Is.EqualTo(4), "group, membership, events, names");

            // The same time for all
            await ExecuteAsync(_db, $"INSERT INTO activity_log (group_id, user_id, expense_id, action_type, description, amount, created_at) " +
                $"SELECT {group}, {ben}, {id}, 'UpdateExpense', 'Dinner', n, '2026-01-01' FROM generate_series(1, 44) n");
            Assert.That(await QueriesAsync(), Is.EqualTo(4));

            var pages = new List<JsonNode> { await HistoryAsync(client, chen, id) };
            while ((bool)pages[^1]["more"]!)
                pages.Add(await HistoryAsync(client, chen, id, $"?before={pages[^1]["events"]!.AsArray()[^1]!["id"]}"));
            Assert.That(pages.Select(p => p["events"]!.AsArray().Count), Is.EqualTo(new[] { 20, 20, 5 }));
            var ids = pages.SelectMany(p => p["events"]!.AsArray()).Select(e => (int)e!["id"]!).ToList();
            Assert.That(ids, Is.Ordered.Descending.And.Unique);

            foreach (var nothing in new[] { "0", "-5", "-2147483648", $"{ids[^1]}" })
                Assert.That(Compact(await HistoryAsync(client, chen, id, $"?before={nothing}")), Is.EqualTo("""{"events":[],"more":false}"""), nothing);
            foreach (var nonsense in new[] { "abc", "99999999999", "1.5", "1;DROP" })
                Assert.That((await CallAsync(client, chen, HttpMethod.Get, $"Expense/{id}/history?before={nonsense}")).Status, Is.EqualTo(HttpStatusCode.BadRequest), nonsense);
        }

        [Test]
        public async Task History_IsOnlyForMembers_AndNeverLeadsIntoAnotherGroup()
        {
            var (group, asha, ben, _) = await SeedThreeAsync();
            var (other, dan, eve, _) = await SeedThreeAsync();
            await using var factory = Api();
            using var client = Client(factory);
            var id = await AddAsync(client, asha, group, "Dinner", 100, asha, (asha, 50), (ben, 50));
            await ExecuteAsync(_db, $"INSERT INTO activity_log (group_id, user_id, expense_id, expense_ref, action_type, description, amount) VALUES " +
                $"({other}, {dan}, {id}, {id}, 'UpdateExpense', 'Secret', 1), ({other}, {eve}, NULL, {id}, 'UpdateExpense', 'Secret', 1)");

            Assert.That((await CallAsync(client, dan, HttpMethod.Get, $"Expense/{id}/history")).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await CallAsync(client, dan, HttpMethod.Get, "Expense/2147483647/history")).Status, Is.EqualTo(HttpStatusCode.NotFound));
            using (var anonymous = await client.GetAsync($"/api/Expense/{id}/history"))
                Assert.That(anonymous.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That((await HistoryAsync(client, asha, id))["events"]!.AsArray().Select(e => (string?)e!["name"]), Is.EqualTo(new[] { "Dinner" }));
        }

        /// <summary>From an older or newer version, or damaged: the event stays, without its values.</summary>
        [Test]
        public async Task UnreadableDetails_AreLeftOut()
        {
            var (group, asha, ben, _) = await SeedThreeAsync();
            await using var factory = Api();
            using var client = Client(factory);
            var id = await AddAsync(client, asha, group, "Dinner", 100, asha, (asha, 50), (ben, 50));
            await EditAsync(client, asha, id, group, "Dinner", 200, asha, 1, (asha, 100), (ben, 100));
            var good = (await DetailsAsync(group))[1]!;
            string With(string key, string value)
            {
                var node = JsonNode.Parse(good)!;
                node[key] = JsonNode.Parse(value);
                return Compact(node);
            }

            foreach (var bad in new[]
            {
                "null", "1", "\"x\"", "[]", "{}", With("v", "2"), With("v", "\"1\""), With("shares", "null"), With("shares", "[1]"), With("shares", "{\"x\":1}"), With("payers", "{\"1\":\"a\"}"),
                With("order", "7"), With("name", "null"), With("changes", "5"), With("changes", "{\"name\":[]}"), With("changes", "{\"amount\":[1]}"), With("changes", "{\"category\":[1,2,3]}"),
                With("changes", "{\"paidBy\":[]}"), With("changes", "{\"shares\":{\"1\":null}}"), With("changes", "{\"payers\":{\"1\":[1]}}"), With("changes", "{\"shares\":[]}"), With("changes", "{\"expenseDate\":[null]}"), With("expenseDate", "\"soon\"")
            })
            {
                await ExecuteAsync(_db, $"UPDATE activity_log SET details = '{bad}' WHERE group_id = {group}");
                foreach (var e in (await HistoryAsync(client, ben, id))["events"]!.AsArray())
                    Assert.That(((string?)e!["user"]!["userName"], (string?)e["name"], e["details"], e["changes"]), Is.EqualTo(("Asha", "Dinner", (JsonNode?)null, (JsonNode?)null)), bad);
                var (status, feed) = await CallAsync(client, ben, HttpMethod.Get, "Dashboard/recent");
                Assert.That((status, feed!.AsArray().Count), Is.EqualTo((HttpStatusCode.OK, 2)), bad);
            }
        }

        [Test]
        public async Task LogsOfAnOlderApi_AreInTheHistory_WithWhatIsKnown()
        {
            var (group, asha, ben, _) = await SeedThreeAsync();
            await using var factory = Api();
            using var client = Client(factory);
            var id = await AddAsync(client, asha, group, "New name", 200, asha, (asha, 100), (ben, 100));
            await ExecuteAsync(_db, $"""
                UPDATE activity_log SET expense_ref = NULL, details = NULL, description = 'Old name', amount = 90 WHERE group_id = {group};
                INSERT INTO activity_log (group_id, user_id, expense_id, action_type, description, amount, created_at) VALUES ({group}, {ben}, {id}, 'UpdateExpense', 'New name', 200, now() AT TIME ZONE 'utc');
                """);
            await EditAsync(client, asha, id, group, "New name", 300, asha, 1, (asha, 150), (ben, 150));

            var events = (await HistoryAsync(client, ben, id))["events"]!.AsArray();
            Assert.That(events.Select(e => ((string?)e!["type"], (string?)e["name"], (decimal)e["amount"]!, e["details"] != null, e["changes"] != null)),
                Is.EqualTo(new[] { ("updated", "New name", 300m, true, true), ("updated", "New name", 200m, false, false), ("added", "Old name", 90m, false, false) }));

            var feed = (await CallAsync(client, ben, HttpMethod.Get, "Dashboard/recent")).Body!.AsArray();
            var added = feed.Single(r => (string?)r!["action"] == "added")!;
            Assert.That(Compact(added["original"]), Is.EqualTo("""{"name":"Old name","amount":90.00,"category":null,"paidBy":null,"yourShare":null,"impact":null}"""));
            Assert.That(((string?)added["expenseName"], (decimal)added["yourShare"]!), Is.EqualTo(("New name", 150m)));
            Assert.That(feed.Where(r => (string?)r!["action"] == "updated").Select(r => r!["changes"] != null), Is.EquivalentTo(new[] { true, false }));
        }

        /// <summary>The first edit after the release still knows how the expense was added, if nothing says otherwise.</summary>
        [TestCase("", true)]
        [TestCase("created_at = '2026-12-13 00:00'", true)]
        [TestCase("created_at = '2026-12-12 23:59'", false)]
        [TestCase("created_at = NULL", false)]
        [TestCase("description = 'Other'", false)]
        [TestCase("amount = 100.01", false)]
        [TestCase("edited", false)]
        public async Task FirstEdit_KeepsHowAnOlderExpenseWasAdded_OnlyWhenThatIsCertain(string change, bool expected)
        {
            var (group, asha, ben, _) = await SeedThreeAsync();
            await using var factory = Api();
            using var client = Client(factory);
            var id = await AddAsync(client, asha, group, "Dinner", 100, asha, (asha, 30), (ben, 70));
            await ExecuteAsync(_db, $"UPDATE activity_log SET expense_ref = NULL, details = NULL{(change is "" or "edited" ? "" : ", " + change)} WHERE group_id = {group}");
            if (change == "edited")
                await ExecuteAsync(_db, $"INSERT INTO activity_log (group_id, user_id, expense_id, action_type, description, amount) VALUES ({group}, {ben}, {id}, 'UpdateExpense', 'Dinner', 100)");

            await EditAsync(client, ben, id, group, "Dinner", 100, ben, 1, (asha, 50), (ben, 50));
            await EditAsync(client, ben, id, group, "Dinner", 100, ben, 1, (asha, 60), (ben, 40));

            var added = (await HistoryAsync(client, asha, id))["events"]!.AsArray()[^1]!;
            Assert.That((string?)added["type"], Is.EqualTo("added"));
            Assert.That(added["details"]?["shares"]!.AsArray().Select(s => (decimal)s!["amount"]!), expected ? Is.EqualTo(new[] { 30m, 70m }) : Is.Null);
        }

        /// <summary>Nothing in the database forbids it, and shares were not always checked for it.</summary>
        [Test]
        public async Task TwoSharesOfOnePerson_InAnOldExpense_StillAllowEditingAndDeleting()
        {
            var (group, asha, ben, _) = await SeedThreeAsync();
            await using var factory = Api();
            using var client = Client(factory);
            var ids = new[] { await AddAsync(client, asha, group, "Dinner", 90, asha, (asha, 30), (ben, 60)), await AddAsync(client, asha, group, "Dinner", 90, asha, (asha, 30), (ben, 60)) };
            await ExecuteAsync(_db, $"UPDATE expense_splits SET owed_amount = 30 WHERE user_id = {ben}; INSERT INTO expense_splits (expense_id, user_id, owed_amount) VALUES ({ids[0]}, {ben}, 30), ({ids[1]}, {ben}, 30)");

            await EditAsync(client, asha, ids[0], group, "Dinner", 90, asha, 1, (asha, 45), (ben, 45));
            Assert.That(Compact(JsonNode.Parse((await DetailsAsync(group))[2]!)!["changes"]!["shares"]![$"{ben}"]), Is.EqualTo("[60.00,45.00]"));
            Assert.That((await CallAsync(client, asha, HttpMethod.Delete, $"Expense/DeleteExpense/{ids[1]}")).Status, Is.EqualTo(HttpStatusCode.OK));
        }

        // ---------- Activity ----------

        [Test]
        public async Task Activity_NeedsOneQueryMoreAtMost_HoweverManyRows()
        {
            var (group, asha, ben, chen) = await SeedThreeAsync();
            await using var factory = Api();
            using var client = Client(factory);
            async Task<List<string>> QueriesAsync(int rows)
            {
                var commands = new List<string>();
                await using var db = NewContext(commands);
                Assert.That(((List<RecentActivityDTO>)((OkObjectResult)await Dashboards(db, chen).GetRecentActivity(50)).Value!), Has.Count.EqualTo(rows));
                return commands;
            }

            var first = await AddAsync(client, asha, group, "Dinner", 100, asha, (asha, 50), (ben, 50));
            Assert.That(await QueriesAsync(1), Has.Count.EqualTo(4), "groups, expenses, logs, payments");
            await EditAsync(client, asha, first, group, "Dinner", 100, asha, 1, (asha, 50), (chen, 50));
            Assert.That(await QueriesAsync(2), Has.Count.EqualTo(5), "and names");
            for (var i = 0; i < 24; i++)
            {
                var id = await AddAsync(client, asha, group, "Dinner", 100, asha, (asha, 50), (ben, 50));
                await EditAsync(client, asha, id, group, "Dinner", 100, ben, 1, (asha, 50), (chen, 50));
            }
            var commands = await QueriesAsync(50);
            Assert.That(commands, Has.Count.EqualTo(5));
            Assert.That(string.Join('\n', commands), Does.Not.Contain(".details AS").And.Not.Contain("password_hash"), "the whole details");
            Assert.That(string.Join('\n', commands), Does.Not.Contain("ROW_NUMBER"), "reads the logs of every group");
        }

        [Test]
        public async Task EditOfAHundredShares_StaysSmallInActivity()
        {
            var people = await AddUsersAsync(Group.MaxMembers);
            var group = await AddGroupAsync(people[0], [.. people]);
            await using var factory = Api();
            using var client = Client(factory);
            var id = await AddAsync(client, people[0], group, "Party", 100, people[0], [.. people.Take(50).Select(p => (p, 2m))]);
            await EditAsync(client, people[0], id, group, "Party", 100, people[0], 1, [.. people.Skip(50).Select(p => (p, 2m))]);

            var changes = (await CallAsync(client, people[99], HttpMethod.Get, "Dashboard/recent")).Body![0]!["changes"]!;
            Assert.That(((int)changes["addedCount"]!, changes["added"]!.AsArray().Count, (int)changes["removedCount"]!, changes["removed"]!.AsArray().Count), Is.EqualTo((50, 3, 50, 3)));
            Assert.That((string?)changes["added"]![0], Is.EqualTo("You"), "the reader first");
            Assert.That(Compact(changes), Has.Length.LessThan(400));
            Assert.That((await HistoryAsync(client, people[0], id))["events"]![0]!["changes"]!["shares"]!.AsArray(), Has.Count.EqualTo(100));
        }

        // ---------- deleting ----------

        [Test]
        public async Task DeletingAnExpense_KeepsItsLastState_AndLinksItsOlderLogs()
        {
            var (group, asha, ben, _) = await SeedThreeAsync();
            await using var factory = Api();
            using var client = Client(factory);
            var id = await AddAsync(client, asha, group, "Dinner", 100, asha, (ben, 70), (asha, 30));
            await ExecuteAsync(_db, $"UPDATE activity_log SET expense_ref = NULL, details = NULL WHERE group_id = {group}");
            await EditAsync(client, asha, id, group, "Dinner", 200, asha, 1, (ben, 140), (asha, 60));
            Assert.That((await CallAsync(client, ben, HttpMethod.Delete, $"Expense/DeleteExpense/{id}")).Status, Is.EqualTo(HttpStatusCode.OK));

            await using var db = NewContext();
            var refs = await db.Database.SqlQuery<int?>($"SELECT expense_ref AS \"Value\" FROM activity_log WHERE group_id = {group} AND expense_id IS NULL").ToListAsync();
            Assert.That(refs, Is.EqualTo(new int?[] { id, id, id }));
            var details = JsonNode.Parse((await DetailsAsync(group))[2]!)!;
            Assert.That((details["order"]!.AsArray().Select(o => (int)o!), (decimal)details["amount"]!, details["changes"]), Is.EqualTo((new[] { ben, asha }, 200m, (JsonNode?)null)));
            Assert.That((string?)details["date"], Does.StartWith($"{DateTime.UtcNow:yyyy-}"));
            Assert.That((await HistoryAsync(client, asha, id))["events"]!.AsArray().Select(e => (string?)e!["type"]), Is.EqualTo(new[] { "deleted", "updated", "added" }));
        }

        [Test]
        public async Task History_NamesPeopleWhoLeft_AndHidesDeletedAccounts_AndGoesWithTheGroup()
        {
            var (group, asha, ben, chen) = await SeedThreeAsync();
            await using var factory = Api();
            using var client = Client(factory);
            var id = await AddAsync(client, ben, group, "Dinner", 90, ben, (ben, 30), (chen, 60));
            await EditAsync(client, ben, id, group, "Dinner", 90, asha, 1, (asha, 90));
            Assert.That((await CallAsync(client, chen, HttpMethod.Post, $"Group/{group}/leave")).Status, Is.EqualTo(HttpStatusCode.OK));
            await using (var db = NewContext())
                Assert.That(Status(await Delete(db, ben)), Is.EqualTo(200));

            Assert.That((await CallAsync(client, chen, HttpMethod.Get, $"Expense/{id}/history")).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            var events = (await HistoryAsync(client, asha, id))["events"]!;
            Assert.That(events[1]!["details"]!["shares"]!.AsArray().Select(s => (string?)s!["userName"]), Is.EqualTo(new[] { "Deleted user", "Chen" }));
            Assert.That((string?)events[1]!["user"]!["userName"], Is.EqualTo("Deleted user"));

            Assert.That((await CallAsync(client, asha, HttpMethod.Delete, $"Expense/DeleteExpense/{id}")).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await CallAsync(client, asha, HttpMethod.Delete, $"Group/DeleteGroup/{group}")).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await CallAsync(client, asha, HttpMethod.Get, $"Expense/{id}/history")).Status, Is.EqualTo(HttpStatusCode.NotFound));
        }
    }
}
