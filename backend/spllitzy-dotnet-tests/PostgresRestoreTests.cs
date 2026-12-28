using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Models;

namespace spllitzy_dotnet_tests
{
    /// <summary>#282: a deleted expense can be read and restored from the snapshot in its last log.</summary>
    public partial class PostgresTests
    {
        private static Task<(HttpStatusCode Status, JsonNode? Body)> RestoreAsync(HttpClient client, int caller, int expense) =>
            CallAsync(client, caller, HttpMethod.Post, $"Expense/{expense}/restore");

        private static async Task RemoveAsync(HttpClient client, int caller, int expense) =>
            Assert.That((await CallAsync(client, caller, HttpMethod.Delete, $"Expense/DeleteExpense/{expense}")).Status, Is.EqualTo(HttpStatusCode.OK));

        private async Task<string?> TextAsync(FormattableString sql)
        {
            await using var db = NewContext();
            return (await db.Database.SqlQuery<string?>(sql).ToListAsync()).Single();
        }

        private Task<string?> BalancesAsync(int group) =>
            TextAsync($"SELECT string_agg(user_id || ':' || net_balance, ' ' ORDER BY user_id) AS \"Value\" FROM group_balances WHERE group_id = {group} AND net_balance <> 0");

        /// <summary>The rows of an expense; who changed it last is left out, that is the one who restored it.</summary>
        private Task<string?> RowsAsync(int expense) => TextAsync($"""
            SELECT concat_ws('|', group_id, name, amount, paid_by_user_id, split_per, expense_category, created_at, coalesce(expense_date::text, '-'), coalesce(note, '-'),
                (SELECT string_agg(user_id || ':' || owed_amount, ',' ORDER BY id) FROM expense_splits WHERE expense_id = {expense}),
                (SELECT string_agg(user_id || ':' || paid_amount, ',' ORDER BY user_id) FROM expense_payers WHERE expense_id = {expense})) AS "Value"
            FROM expenses WHERE expense_id = {expense}
            """);

        private Task<string?> LogsAsync(int group) =>
            TextAsync($"SELECT string_agg(action_type || ' ' || coalesce(expense_id::text, '-'), ', ' ORDER BY id) AS \"Value\" FROM activity_log WHERE group_id = {group}");

        private static async Task<string[]> FeedAsync(HttpClient client, int caller) =>
            [.. (await CallAsync(client, caller, HttpMethod.Get, "Dashboard/recent")).Body!.AsArray()
                .Select(r => $"{r!["action"]} {Compact(r["expenseId"])} {Compact(r["deletedExpenseId"])}")];

        [Test]
        public async Task DeletedAndRestored_IsExactlyAsItWas()
        {
            var (group, asha, ben, chen) = await SeedThreeAsync();
            await using var factory = Api();
            using var client = Client(factory);
            var uneven = await AddAsync(client, asha, group, "Dinner", 100, asha, (chen, 33.33m), (asha, 33.33m), (ben, 33.34m));
            var several = (int)(await CallAsync(client, ben, HttpMethod.Post, "Expense/AddExpense", new
            {
                groupId = group, name = "Hotel", amount = 1000.01m, paidByUserId = chen, category = 2,
                splitDetails = new[] { new { userId = ben, amount = 400.01m }, new { userId = asha, amount = 600.00m } },
                payments = new[] { new { userId = chen, amount = 700.01m }, new { userId = asha, amount = 300m } }
            })).Body!["expenseId"]!;
            await ExecuteAsync(_db, $"UPDATE expenses SET created_at = '2025-03-04 05:06:07.891234' WHERE group_id = {group}");

            foreach (var id in new[] { uneven, several })
            {
                var (rows, balances, details) = (await RowsAsync(id), await BalancesAsync(group), Compact((await CallAsync(client, asha, HttpMethod.Get, $"Expense/{id}")).Body));
                await RemoveAsync(client, ben, id);
                Assert.That(await BalancesAsync(group), Is.Not.EqualTo(balances));

                var (status, body) = await RestoreAsync(client, chen, id);
                Assert.That((status, Compact(body)), Is.EqualTo((HttpStatusCode.OK, $$"""{"message":"Expense restored","expenseId":{{id}},"restored":true}""")));
                Assert.That(await RowsAsync(id), Is.EqualTo(rows));
                Assert.That(await BalancesAsync(group), Is.EqualTo(balances));
                Assert.That(Compact((await CallAsync(client, asha, HttpMethod.Get, $"Expense/{id}")).Body), Is.EqualTo(details), "also who added it");
                Assert.That(await TextAsync($"SELECT updated_by_userid::text AS \"Value\" FROM expenses WHERE expense_id = {id}"), Is.EqualTo($"{chen}"));

                var last = (await HistoryAsync(client, asha, id))["events"]![0]!;
                Assert.That(((string?)last["type"], (int)last["user"]!["userId"]!, last["details"] != null, last["changes"]), Is.EqualTo(("restored", chen, true, (JsonNode?)null)));
            }

            await using var db = NewContext();
            Assert.That((db.BackfillExpensePayers(), await db.RepairSplitRemainders(NullLogger.Instance)), Is.EqualTo((0, 0)), "nothing to do at the next start");
            Assert.That(await AddAsync(client, asha, group, "Next", 10, asha, (asha, 10)), Is.GreaterThan(several), "ids go on");
        }

        [Test]
        public async Task Restore_KeepsWhatHappenedInBetween()
        {
            var (group, asha, ben, _) = await SeedThreeAsync();
            await using var factory = Api();
            using var client = Client(factory);
            await AddAsync(client, asha, group, "Lunch", 200, asha, (asha, 100), (ben, 100));
            var id = await AddAsync(client, asha, group, "Dinner", 100, asha, (asha, 30), (ben, 70));
            await RemoveAsync(client, asha, id);
            Assert.That((await CallAsync(client, ben, HttpMethod.Post, "Settleup/settle-up", new { groupId = group, paidByUserId = ben, paidToUserId = asha, amount = 40 })).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await BalancesAsync(group), Is.EqualTo($"{asha}:60.00 {ben}:-60.00"));

            Assert.That((await RestoreAsync(client, ben, id)).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await BalancesAsync(group), Is.EqualTo($"{asha}:130.00 {ben}:-130.00"));
        }

        [Test]
        public async Task EightRestoresAtOnce_RestoreOnce()
        {
            var (group, asha, ben, _) = await SeedThreeAsync();
            await using var factory = Api();
            using var client = Client(factory);
            var id = await AddAsync(client, asha, group, "Dinner", 100, asha, (asha, 30), (ben, 70));
            await RemoveAsync(client, asha, id);

            var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => RestoreAsync(client, i % 2 == 0 ? asha : ben, id)));
            Assert.That(answers.Select(a => a.Status), Has.All.EqualTo(HttpStatusCode.OK));
            Assert.That(answers.Count(a => (bool)a.Body!["restored"]!), Is.EqualTo(1));
            Assert.That(await BalancesAsync(group), Is.EqualTo($"{asha}:70.00 {ben}:-70.00"));
            Assert.That(await LogsAsync(group), Is.EqualTo($"AddExpense {id}, DeleteExpense {id}, RestoreExpense {id}"));
        }

        [Test]
        public async Task Activity_ShowsEveryRowOnce_AndOpensADeletedExpenseFromItsDeletion()
        {
            var (group, asha, ben, _) = await SeedThreeAsync();
            await using var factory = Api();
            using var client = Client(factory);
            var id = await AddAsync(client, asha, group, "Dinner", 100, asha, (asha, 50), (ben, 50));
            await EditAsync(client, asha, id, group, "Dinner", 120, asha, 1, (asha, 60), (ben, 60));
            Assert.That(await FeedAsync(client, ben), Is.EqualTo(new[] { $"updated {id} null", $"added {id} null" }));

            await RemoveAsync(client, asha, id);
            Assert.That(await FeedAsync(client, ben), Is.EqualTo(new[] { $"deleted null {id}", "updated null null", "added null null" }));

            await RestoreAsync(client, ben, id);
            Assert.That(await FeedAsync(client, ben), Is.EquivalentTo(new[] { $"restored {id} null", $"deleted {id} null", $"updated {id} null", $"added {id} null" }));
            var restored = (await CallAsync(client, asha, HttpMethod.Get, "Dashboard/recent")).Body![0]!;
            Assert.That(((string?)restored["actor"], (string?)restored["expenseName"], (string?)restored["impact"]!["type"], (decimal)restored["impact"]!["amount"]!, (string?)restored["logType"]),
                Is.EqualTo(("Ben", "Dinner", "info", 120m, "RestoreExpense")));

            await RemoveAsync(client, ben, id);
            Assert.That(await FeedAsync(client, ben), Is.EqualTo(new[] { $"deleted null {id}", "restored null null", $"deleted null {id}", "updated null null", "added null null" }));
        }

        [Test]
        public async Task DeletedExpense_IsReadableForMembersOnly_AndGoneForInstalledApps()
        {
            var (group, asha, ben, chen) = await SeedThreeAsync();
            var (_, dan, _, _) = await SeedThreeAsync();
            await using var factory = Api();
            using var client = Client(factory);
            var id = await AddAsync(client, asha, group, "Dinner", 100, asha, (chen, 30), (ben, 70));
            Assert.That((await CallAsync(client, asha, HttpMethod.Get, $"Expense/{id}/deleted")).Status, Is.EqualTo(HttpStatusCode.NotFound), "not deleted");
            foreach (var (method, path) in new[] { (HttpMethod.Get, "/deleted"), (HttpMethod.Get, "/history"), (HttpMethod.Post, "/restore") })
                Assert.That((await CallAsync(client, dan, method, $"Expense/{id}{path}")).Status, Is.EqualTo((await CallAsync(client, dan, HttpMethod.Get, $"Expense/{id}")).Status).Or.EqualTo(HttpStatusCode.NotFound), path);
            Assert.That((await RestoreAsync(client, dan, id)).Status, Is.EqualTo(HttpStatusCode.Forbidden), "like GET");

            var live = (await CallAsync(client, asha, HttpMethod.Get, $"Expense/{id}")).Body!;
            await RemoveAsync(client, ben, id);

            Assert.That((await CallAsync(client, asha, HttpMethod.Get, $"Expense/{id}")).Status, Is.EqualTo(HttpStatusCode.NotFound));
            var (status, body) = await CallAsync(client, asha, HttpMethod.Get, $"Expense/{id}/deleted");
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), Compact(body));
            var data = body!["data"]!.AsObject();
            Assert.That((Compact(data["deletedBy"]), (string?)data["deletedAt"]), Is.EqualTo(($$"""{"userId":{{ben}},"userName":"Ben"}""", (string?)(await HistoryAsync(client, asha, id))["events"]![0]!["createdAt"])));
            data.Remove("deletedBy");
            data.Remove("deletedAt");
            Assert.That(Compact(data), Is.EqualTo(Compact(live["data"])));
            Assert.That((await HistoryAsync(client, chen, id))["events"]!.AsArray().Select(e => (string?)e!["type"]), Is.EqualTo(new[] { "deleted", "added" }));

            var missing = Compact((await CallAsync(client, dan, HttpMethod.Get, "Expense/2147483647/deleted")).Body);
            foreach (var (method, path) in new[] { (HttpMethod.Get, "/deleted"), (HttpMethod.Get, "/history"), (HttpMethod.Post, "/restore") })
            {
                var answer = await CallAsync(client, dan, method, $"Expense/{id}{path}");
                Assert.That((answer.Status, Compact(answer.Body)), Is.EqualTo((HttpStatusCode.NotFound, missing)), path);
                using var anonymous = await client.SendAsync(new HttpRequestMessage(method, $"/api/Expense/{id}{path}"));
                Assert.That(anonymous.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), path);
            }
            Assert.That(await RowsCountAsync(id), Is.Zero);
        }

        private async Task<int> RowsCountAsync(int expense)
        {
            await using var db = NewContext();
            return await db.Expenses.CountAsync(e => e.ExpenseId == expense);
        }

        /// <summary>The last log must be a deletion with its values: anything else could bring back outdated ones.</summary>
        [TestCase("deleted by the released code")]
        [TestCase("restored, edited, then deleted by the released code")]
        [TestCase("unreadable")]
        public async Task WithoutTheLastState_NothingIsOpenedOrRestored(string how)
        {
            var (group, asha, ben, _) = await SeedThreeAsync();
            await using var factory = Api();
            using var client = Client(factory);
            var id = await AddAsync(client, asha, group, "Dinner", 100, asha, (asha, 50), (ben, 50));
            if (how == "deleted by the released code")
                await ExecuteAsync(_db, $"UPDATE activity_log SET expense_ref = NULL, details = NULL WHERE group_id = {group}");
            else
            {
                await RemoveAsync(client, asha, id);
                if (how == "unreadable")
                    await ExecuteAsync(_db, $"UPDATE activity_log SET details = jsonb_set(details, '{{v}}', '2') WHERE group_id = {group}");
                else
                {
                    await RestoreAsync(client, asha, id);
                    await EditAsync(client, asha, id, group, "Dinner", 300, asha, 1, (asha, 150), (ben, 150));
                }
            }
            if (how != "unreadable") // as the released code writes it
                await ExecuteAsync(_db, $"""
                    DELETE FROM expenses WHERE expense_id = {id};
                    UPDATE group_balances SET net_balance = 0 WHERE group_id = {group};
                    INSERT INTO activity_log (group_id, user_id, action_type, description, amount, created_at) VALUES ({group}, {ben}, 'DeleteExpense', 'Dinner', 100, now() AT TIME ZONE 'utc' + interval '1 minute');
                    """);

            var (logs, balances) = (await LogsAsync(group), await BalancesAsync(group));
            Assert.That((await CallAsync(client, asha, HttpMethod.Get, $"Expense/{id}/deleted")).Status, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That((await RestoreAsync(client, asha, id)).Status, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That((await RowsCountAsync(id), await LogsAsync(group), await BalancesAsync(group)), Is.EqualTo((0, logs, balances)));
            var feed = await FeedAsync(client, asha);
            Assert.That(feed[0], Is.EqualTo("deleted null null"));
            Assert.That(feed, Has.All.EndsWith(" null"), "nor from a row of an earlier deletion");
        }

        [Test]
        public async Task Restore_IsRefused_WhenSomeoneInItIsNoLongerAMember()
        {
            var (group, asha, ben, chen) = await SeedThreeAsync();
            await using var factory = Api();
            using var client = Client(factory);
            var id = await AddAsync(client, asha, group, "Dinner", 90, asha, (asha, 30), (ben, 30), (chen, 30));
            await RemoveAsync(client, asha, id);
            Assert.That((await CallAsync(client, chen, HttpMethod.Post, $"Group/{group}/leave")).Status, Is.EqualTo(HttpStatusCode.OK));

            async Task<string> RefusalAsync()
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/Expense/{id}/restore");
                request.Headers.Authorization = new("Bearer", AccessToken(asha, DateTime.UtcNow));
                using var response = await client.SendAsync(request);
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
                return await response.Content.ReadAsStringAsync();
            }
            Assert.That(await RefusalAsync(), Does.Contain("Chen is no longer in this group. Add them back to change this expense."));
            Assert.That((await RestoreAsync(client, chen, id)).Status, Is.EqualTo(HttpStatusCode.NotFound), "former member");

            await using (var db = NewContext())
                Assert.That(Status(await Delete(db, chen)), Is.EqualTo(200));
            Assert.That(await RefusalAsync(), Does.Contain("deleted their account"));
            var data = (await CallAsync(client, asha, HttpMethod.Get, $"Expense/{id}/deleted")).Body!["data"]!;
            Assert.That(data["splits"]!.AsArray().Select(s => (string?)s!["userName"]), Is.EqualTo(new[] { "Asha", "Ben", "Deleted user" }));
            Assert.That((await RowsCountAsync(id), await BalancesAsync(group)), Is.EqualTo((0, (string?)null)));

            Assert.That((await CallAsync(client, asha, HttpMethod.Delete, $"Group/DeleteGroup/{group}")).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await RestoreAsync(client, asha, id)).Status, Is.EqualTo(HttpStatusCode.NotFound), "with the group");
        }

        /// <summary>What older versions let in: a main payer who isn't among the payers, and an amount of 0, which has no payer rows.</summary>
        [Test]
        public async Task OddOldExpenses_AreRestoredAsTheyWere()
        {
            var (group, asha, ben, chen) = await SeedThreeAsync();
            await using var factory = Api();
            using var client = Client(factory);
            var other = await AddAsync(client, asha, group, "Dinner", 100, asha, (asha, 50), (ben, 50));
            var zero = await AddAsync(client, asha, group, "Free", 10, asha, (asha, 5), (ben, 5));
            await ExecuteAsync(_db, $"""
                UPDATE expenses SET paid_by_user_id = {chen} WHERE expense_id = {other};
                DELETE FROM expense_payers WHERE expense_id = {zero};
                UPDATE expense_splits SET owed_amount = 0 WHERE expense_id = {zero};
                UPDATE expenses SET amount = 0 WHERE expense_id = {zero};
                UPDATE group_balances SET net_balance = sign(net_balance) * 50 WHERE group_id = {group};
                """);
            var balances = await BalancesAsync(group);
            foreach (var id in new[] { other, zero })
            {
                // Saved by an older version in another way: only the values count here
                await ExecuteAsync(_db, $"UPDATE expenses SET split_per = '[]' WHERE expense_id = {id}");
                var rows = await RowsAsync(id);
                await RemoveAsync(client, asha, id);
                Assert.That((await RestoreAsync(client, asha, id)).Status, Is.EqualTo(HttpStatusCode.OK));
                await ExecuteAsync(_db, $"UPDATE expenses SET split_per = '[]' WHERE expense_id = {id}");
                Assert.That(await RowsAsync(id), Is.EqualTo(rows));
            }
            Assert.That(await BalancesAsync(group), Is.EqualTo(balances));
        }

        [Test]
        public async Task Restore_IsRefused_PastTheBalanceLimit_AndChangesNothing()
        {
            var (group, asha, ben, _) = await SeedThreeAsync();
            await using var factory = Api();
            using var client = Client(factory);
            var id = await AddAsync(client, asha, group, "Dinner", 100, asha, (asha, 50), (ben, 50));
            await RemoveAsync(client, asha, id);
            await ExecuteAsync(_db, $"UPDATE group_balances SET net_balance = 99999990 WHERE group_id = {group} AND user_id = {asha}");
            var (logs, balances) = (await LogsAsync(group), await BalancesAsync(group));

            Assert.That((await RestoreAsync(client, asha, id)).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await RowsCountAsync(id), await LogsAsync(group), await BalancesAsync(group)), Is.EqualTo((0, logs, balances)));
        }

        [Test]
        public async Task Restore_WithTheSameKey_IsAnsweredAgain_AndForALiveExpenseChangesNothing()
        {
            var (group, asha, ben, _) = await SeedThreeAsync();
            await using var factory = Api();
            using var client = Client(factory);
            var id = await AddAsync(client, asha, group, "Dinner", 100, asha, (asha, 50), (ben, 50));
            await RemoveAsync(client, asha, id);
            async Task<(string Body, bool Replayed)> WithKeyAsync()
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/Expense/{id}/restore");
                request.Headers.Authorization = new("Bearer", AccessToken(asha, DateTime.UtcNow));
                request.Headers.Add(IdempotentAttribute.HeaderName, "undo-1");
                using var response = await client.SendAsync(request);
                return (await response.Content.ReadAsStringAsync(), response.Headers.Contains(IdempotentAttribute.ReplayedHeaderName));
            }
            var first = await WithKeyAsync();
            Assert.That(first.Replayed, Is.False);
            Assert.That(await WithKeyAsync(), Is.EqualTo((first.Body, true)));

            await EditAsync(client, ben, id, group, "Dinner", 300, asha, 1, (asha, 150), (ben, 150));
            var (logs, rows) = (await LogsAsync(group), await RowsAsync(id));
            var (status, body) = await RestoreAsync(client, asha, id);
            Assert.That((status, (bool)body!["restored"]!), Is.EqualTo((HttpStatusCode.OK, false)));
            Assert.That((await LogsAsync(group), await RowsAsync(id)), Is.EqualTo((logs, rows)), "someone else's later edit stays");
        }

        [Test]
        public async Task DeletedExpense_NeedsTheSameNumberOfQueries_HoweverMuchItHas()
        {
            var people = await AddUsersAsync(50);
            var group = await AddGroupAsync(people[0], [.. people]);
            await using var factory = Api();
            using var client = Client(factory);
            async Task<(int Read, int Restore)> QueriesAsync(int count, int edits)
            {
                (int, decimal)[] shares = [.. people.Take(count).Select(p => (p, 2m))];
                var id = await AddAsync(client, people[0], group, "Dinner", count * 2, people[0], shares);
                for (var i = 0; i < edits; i++)
                    await EditAsync(client, people[0], id, group, "Dinner " + i, count * 2, people[0], 1, shares);
                await RemoveAsync(client, people[0], id);
                var (read, restore) = (new List<string>(), new List<string>());
                await using (var db = NewContext(read))
                    Assert.That(await Expenses(db, people[0]).GetDeletedExpense(id), Is.InstanceOf<OkObjectResult>());
                await using (var db = NewContext(restore))
                    Assert.That(await Expenses(db, people[0]).RestoreExpense(id), Is.InstanceOf<OkObjectResult>());
                // Rows are written in batches, so only the reading ones are counted
                return (read.Count, restore.Count(c => c.Contains("SELECT") && !c.Contains("INSERT") && !c.Contains("UPDATE")));
            }
            var few = await QueriesAsync(2, 0);
            Assert.That(await QueriesAsync(50, 10), Is.EqualTo(few));
            Assert.That(few.Read, Is.LessThanOrEqualTo(4));
        }
    }
}
