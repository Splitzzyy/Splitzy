using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using splitzy_dotnet.Controllers;
using splitzy_dotnet.DTO;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Models;

namespace spllitzy_dotnet_tests
{
    /// <summary>The fields and the endpoint the redesigned web app needs (#255 to #259), and that older clients see no difference.</summary>
    public partial class PostgresTests
    {
        private DashboardController Dashboards(SplitzyContext db, int caller) =>
            As(new DashboardController(db, _producer.Object, NullLogger<DashboardController>.Instance), caller);

        /// <summary>A context that writes down every command it runs.</summary>
        private SplitzyContext NewContext(List<string> commands) => new(new DbContextOptionsBuilder<SplitzyContext>().UseNpgsql(_db)
            .LogTo(commands.Add, [RelationalEventId.CommandExecuted]).Options);

        private static async Task<string> GetAsync(HttpClient client, int caller, string path)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Authorization = new("Bearer", AccessToken(caller, DateTime.UtcNow));
            using var response = await client.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();
            Assert.That(response.IsSuccessStatusCode, Is.True, body);
            return body;
        }

        /// <summary>
        /// The JSON as sent, without the fields added since: what is left must be exactly what older clients got. The lists
        /// that the API returns in no defined order are sorted by user.
        /// </summary>
        private static string Without(string json, params string[] added)
        {
            var root = JsonNode.Parse(json)!;
            Remove(root);
            return root.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

            void Remove(JsonNode? node)
            {
                if (node is JsonArray array)
                    foreach (var item in array)
                        Remove(item);
                if (node is not JsonObject obj)
                    return;
                foreach (var name in added)
                    obj.Remove(name);
                foreach (var list in new[] { "members", "userSummaries", "payments" }.Where(obj.ContainsKey))
                    obj[list] = new JsonArray([.. obj[list]!.AsArray().OrderBy(p => (int)p!.AsObject().First().Value!).Select(p => p!.DeepClone())]);
                foreach (var (_, value) in obj)
                    Remove(value);
            }
        }

        /// <summary>
        /// Ann, Bob and Cara share a dinner (Ann paid) and Bob and Cara a taxi (Bob and Ann paid); Bob paid Ann 10 back.
        /// </summary>
        private async Task<(int Group, int Ann, int Bob, int Cara, int Dinner, int Taxi, int Payment)> SeedTripAsync()
        {
            await using var db = NewContext();
            var tag = Guid.NewGuid().ToString("N");
            var (ann, bob, cara) = (TestHelper.CreateTestUser($"ann-{tag}@x.in", "Ann"), TestHelper.CreateTestUser($"bob-{tag}@x.in", "Bob"),
                TestHelper.CreatePlaceholderUser($"cara-{tag}@x.in"));
            cara.Name = "Cara";
            var group = new Group { Name = "Goa trip", CreatedAt = new DateTime(2026, 1, 1, 10, 0, 0) };
            db.Add(group);
            foreach (var user in new[] { ann, bob, cara }) // one by one, so that ids and rows are in this order
            {
                db.Add(user);
                await db.SaveChangesAsync();
                db.Add(TestHelper.CreateTestGroupMember(group.GroupId, user.UserId));
                db.Add(TestHelper.CreateTestGroupBalance(group.GroupId, user.UserId, user == ann ? 96.66m : user == bob ? -18.33m : -78.33m));
                await db.SaveChangesAsync();
            }
            var dinner = TestHelper.CreateTestExpense(group.GroupId, ann.UserId, 100, "Dinner");
            (dinner.CreatedAt, dinner.Category) = (new DateTime(2026, 1, 2, 20, 30, 0), ExpenseCategory.Food);
            var taxi = TestHelper.CreateTestExpense(group.GroupId, bob.UserId, 90, "Taxi");
            (taxi.CreatedAt, taxi.Category) = (new DateTime(2026, 1, 3, 9, 15, 30, 250), ExpenseCategory.Transportation);
            taxi.Payers.Single().PaidAmount = 50;
            taxi.Payers.Add(new ExpensePayer { UserId = ann.UserId, PaidAmount = 40 });
            var payment = TestHelper.CreateTestSettlement(group.GroupId, bob.UserId, ann.UserId, 10);
            payment.CreatedAt = new DateTime(2026, 1, 4, 12, 0, 0);
            db.AddRange(dinner, taxi, payment);
            await db.SaveChangesAsync();
            foreach (var (expense, user, share) in new[]
                { (dinner, ann, 33.34m), (dinner, bob, 33.33m), (dinner, cara, 33.33m), (taxi, bob, 45m), (taxi, cara, 45m) })
            {
                db.Add(TestHelper.CreateTestExpenseSplit(expense.ExpenseId, user.UserId, share));
                await db.SaveChangesAsync();
            }
            return (group.GroupId, ann.UserId, bob.UserId, cara.UserId, dinner.ExpenseId, taxi.ExpenseId, payment.Id);
        }

        /// <summary>The expected texts are what beta answered before #255 to #257, byte for byte.</summary>
        [Test]
        public async Task OlderClients_GetTheSameFields()
        {
            var (group, ann, bob, cara, dinner, taxi, payment) = await SeedTripAsync();
            var tag = (await UserAsync(ann)).Email["ann-".Length..];
            await using var factory = Api();
            using var client = Client(factory);

            var overview = await GetAsync(client, ann, $"/api/Group/GetGroupOverview/{group}");
            Assert.That(Without(overview, "category", "yourShare", "debts", "canRename", "expenseDate", "recordedByUserId", "recordedByName", "currency", "canChangeCurrency"), Is.EqualTo(
                $$"""{"groupId":{{group}},"name":"Goa trip","createdAt":"2026-01-01T10:00:00","canDelete":true,"canRemoveMembers":false,"groupBalance":96.66,"membersCount":3""" +
                $$""","expenses":[{"expenseId":{{taxi}},"name":"Taxi","amount":90.00,"paidBy":"Bob","payerCount":2,"createdAt":"2026-01-03T09:15:30.25","youOwe":0,"youLent":40.00}""" +
                $$""",{"expenseId":{{dinner}},"name":"Dinner","amount":100.00,"paidBy":"Ann","payerCount":1,"createdAt":"2026-01-02T20:30:00","youOwe":0,"youLent":66.66}]""" +
                $$""","settlements":[{"settlementId":{{payment}},"paidByUserId":{{bob}},"paidByName":"Bob","paidToUserId":{{ann}},"paidToName":"Ann","amount":10.00,"createdAt":"2026-01-04T12:00:00"}]""" +
                ""","balances":{"totalBalance":96.66,"youOwe":0,"youAreOwed":96.66}""" +
                $$""","members":[{"memberId":{{ann}},"memberName":"Ann","memberEmail":"ann-{{tag}}","isRegistered":true},{"memberId":{{bob}},"memberName":"Bob","memberEmail":"bob-{{tag}}","isRegistered":true}""" +
                $$""",{"memberId":{{cara}},"memberName":"Cara","memberEmail":"cara-{{tag}}","isRegistered":false}]""" +
                $$""","userSummaries":[{"userId":{{ann}},"name":"Ann","balance":96.66},{"userId":{{bob}},"name":"Bob","balance":-18.33},{"userId":{{cara}},"name":"Cara","balance":-78.33}]}"""));

            var dashboard = await GetAsync(client, ann, "/api/Dashboard/dashboard");
            Assert.That(Without(dashboard, "groups", "membersCount", "currency", "currencies", "newGroupCurrencies", "newGroupCurrency"), Is.EqualTo(
                $$"""{"userId":{{ann}},"userName":"Ann","totalBalance":96.66,"youOwe":0,"youAreOwed":96.66,"oweTo":[]""" +
                $$""","owedFrom":[{"id":{{cara}},"name":"Cara","amount":78.33},{"id":{{bob}},"name":"Bob","amount":18.33}]""" +
                $$""","groupWiseSummary":[{"groupId":{{group}},"groupName":"Goa trip","netBalance":96.66}]}"""));

            var details = await GetAsync(client, bob, $"/api/Expense/{taxi}");
            Assert.That(Without(details, "groupId", "groupName", "createdAt", "addedBy", "expenseDate", "note", "currency"), Is.EqualTo(
                $$"""{"success":true,"message":"Expense details fetched successfully","data":{"expenseId":{{taxi}},"name":"Taxi","amount":90.00,"category":8,"paidBy":{"userId":{{bob}},"userName":"Bob"}""" +
                $$""","splits":[{"userId":{{bob}},"userName":"Bob","amount":45.00},{"userId":{{cara}},"userName":"Cara","amount":45.00}]""" +
                $$$""","payments":[{"userId":{{{ann}}},"userName":"Ann","amount":40.00},{"userId":{{{bob}}},"userName":"Bob","amount":50.00}]}}"""));
        }

        /// <summary>#280: who gets the extra paisa of an equal split depends on the order, so it must not change by itself.</summary>
        [Test]
        public async Task PeopleOfAGroup_AreSortedById_HoweverTheirRowsAreStored()
        {
            var (group, ann, bob) = await SeedGroupAsync();
            var (cid, dev) = ((await AddUsersAsync(1))[0], (await AddUsersAsync(1))[0]);
            // Joined in another order; Cid has no balance row; Ann's rows are written again, which moves them to the end
            await ExecuteAsync(_db, $@"
                INSERT INTO group_members (group_id, user_id) VALUES ({group}, {dev}), ({group}, {cid});
                INSERT INTO group_balances (group_id, user_id, net_balance) VALUES ({group}, {dev}, 0);
                UPDATE users SET name = 'Ann' WHERE user_id = {ann};
                UPDATE group_balances SET net_balance = 0 WHERE group_id = {group} AND user_id = {ann};
                UPDATE group_members SET user_id = user_id WHERE group_id = {group} AND user_id = {ann}");
            int[] sorted = [ann, bob, cid, dev];
            Assert.That(sorted, Is.Ordered);

            var commands = new List<string>();
            await using var db = NewContext(commands);
            var overview = JsonSerializer.SerializeToElement(((OkObjectResult)await Groups(db, ann).GetGroupOverview(group)).Value);
            int[] Ids(string list, string id) => [.. overview.GetProperty(list).EnumerateArray().Select(p => p.GetProperty(id).GetInt32())];
            Assert.That(Ids("Members", "MemberId"), Is.EqualTo(sorted));
            Assert.That(Ids("UserSummaries", "UserId"), Is.EqualTo(sorted));
            Assert.That(commands, Has.Count.EqualTo(7), "as before: group, membership, members, users, balances, expenses, settlements");

            var names = await db.Users.Where(u => sorted.Contains(u.UserId)).OrderBy(u => u.UserId).Select(u => u.Name).ToListAsync();
            var summary = (GroupDTO.GroupSummaryDTO)((OkObjectResult)(await Groups(db, ann).GetGroupSummary(group)).Result!).Value!;
            Assert.That(summary.Usernames, Is.EqualTo(names));
        }

        /// <summary>#284, through the real API.</summary>
        [Test]
        public async Task RenameGroup_OnlyForThoseWhoMayDeleteIt_WithTheRulesForNewNames()
        {
            var (group, ann, bob) = await SeedGroupAsync();
            var cara = (await AddUsersAsync(1))[0];
            await using var db = NewContext();
            Task SetCreatorAsync(int? creator) => db.Groups.Where(g => g.GroupId == group).ExecuteUpdateAsync(g => g.SetProperty(x => x.CreatedByUserId, creator));
            await SetCreatorAsync(ann);
            await using var factory = Api();
            using var client = Client(factory);

            async Task<(int Status, string Body, bool Replayed)> Rename(int? caller, object body, int? id = null, string? key = null)
            {
                using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/Group/{id ?? group}/name") { Content = JsonContent.Create(body) };
                if (caller is int user)
                    request.Headers.Authorization = new("Bearer", AccessToken(user, DateTime.UtcNow));
                if (key != null)
                    request.Headers.Add("Idempotency-Key", key);
                using var response = await client.SendAsync(request);
                return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(), response.Headers.Contains("Idempotent-Replayed"));
            }
            Task<string> NameAsync() => db.Groups.Where(g => g.GroupId == group).Select(g => g.Name).SingleAsync();
            Task<List<string?>> LogsAsync() => db.ActivityLogs.Where(a => a.GroupId == group).OrderBy(a => a.Id).Select(a => a.Description).ToListAsync();

            // Who
            Assert.That((await Rename(null, new { groupName = "X" })).Status, Is.EqualTo(401));
            var outsider = await Rename(cara, new { groupName = "X" });
            Assert.That(outsider.Status, Is.EqualTo(403));
            Assert.That(await Rename(cara, new { groupName = "X" }, id: int.MaxValue), Is.EqualTo(outsider), "the same for a group that doesn't exist");
            var member = await Rename(bob, new { groupName = "X" });
            Assert.That((member.Status, member.Body.Contains("Only the person who created this group can rename it.")), Is.EqualTo((403, true)));

            // The name, with CreateGroup's messages
            foreach (var (name, message) in new[] { ("", "Group name is required"), ("   ", "Group name is required"), (new string('x', 101), "Group name cannot be longer than 100 characters") })
            {
                var refused = await Rename(ann, new { groupName = name });
                Assert.That((refused.Status, refused.Body.Contains(message)), Is.EqualTo((400, true)), refused.Body);
                var create = (BadRequestObjectResult)await Groups(db, ann).CreateGroup(new GroupDTO.CreateGroupRequest { GroupName = name });
                Assert.That(create.Value, Is.EqualTo(message));
            }
            Assert.That((await Rename(ann, new { })).Status, Is.EqualTo(400));

            // The same name, also with spaces around it
            Assert.That((await Rename(ann, new { groupName = "Trip" })).Status, Is.EqualTo(200));
            Assert.That((await Rename(ann, new { groupName = " Trip " })).Status, Is.EqualTo(200));
            Assert.That((await NameAsync(), (await LogsAsync()).Count), Is.EqualTo(("Trip", 0)));

            // A repeat with the same key does nothing more
            const string html = "<img src=x> \"Goa\"";
            var first = await Rename(ann, new { groupName = $" {html} " }, key: "rename");
            var again = await Rename(ann, new { groupName = $" {html} " }, key: "rename");
            Assert.That((first.Status, first.Replayed, again.Status, again.Replayed), Is.EqualTo((200, false, 200, true)));
            Assert.That(await NameAsync(), Is.EqualTo(html));

            // Two names of 100 characters, and a group without a recorded creator
            await SetCreatorAsync(null);
            var (longName, other) = (new string('a', 100), new string('b', 100));
            Assert.That((await Rename(bob, new { groupName = longName })).Status, Is.EqualTo(200));
            Assert.That((await Rename(bob, new { groupName = other })).Status, Is.EqualTo(200));
            Assert.That(await LogsAsync(), Is.EqualTo(new[] { $"\"Trip\" to \"{html}\"", $"\"{html}\" to \"{longName}\"", $"\"{longName}\" to \"{other}\"" }));

            var feed = JsonNode.Parse(await GetAsync(client, ann, "/api/Dashboard/recent"))!.AsArray()[0]!;
            Assert.That(((string?)feed["actor"], (string?)feed["action"], (string?)feed["expenseName"], (string?)feed["groupName"], (string?)feed["logType"], (int?)feed["expenseId"]),
                Is.EqualTo(("Bob", "renamed", $"\"{longName}\" to \"{other}\"", other, "RenameGroup", (int?)null)));
            Assert.That((string?)feed["impact"]!["type"], Is.EqualTo("info"));
        }

        [Test]
        public async Task RenamingAtOnce_LogsEveryNameThatWasReplaced()
        {
            var (group, ann, _) = await SeedGroupAsync();

            var results = await AtOnce(8, (db, i) => Membership(db, ann).RenameGroup(group, new() { GroupName = $"G{i}" }));

            Assert.That(results.Select(Status), Is.All.EqualTo(200));
            await using var db = NewContext();
            var logs = await db.ActivityLogs.Where(a => a.GroupId == group).OrderBy(a => a.Id).Select(a => a.Description!).ToListAsync();
            var name = "\"Trip\"";
            foreach (var log in logs)
            {
                Assert.That(log, Does.StartWith(name + " to "));
                name = log[(name.Length + " to ".Length)..];
            }
            Assert.That((logs.Count, name), Is.EqualTo((8, $"\"{await db.Groups.Where(g => g.GroupId == group).Select(g => g.Name).SingleAsync()}\"")));
        }

        [TestCase("creator", true)]
        [TestCase("someone else", false)]
        [TestCase("nobody", true)]
        public async Task GroupOverview_TellsWhoCanRename(string createdBy, bool expected)
        {
            var (group, ann, bob) = await SeedGroupAsync();
            await using var db = NewContext();
            int? creator = createdBy == "creator" ? ann : createdBy == "nobody" ? null : bob;
            await db.Groups.Where(g => g.GroupId == group).ExecuteUpdateAsync(g => g.SetProperty(x => x.CreatedByUserId, creator));

            var overview = JsonSerializer.SerializeToElement(((OkObjectResult)await Groups(db, ann).GetGroupOverview(group)).Value);
            Assert.That(overview.TryGetProperty("CanRename", out var can) ? can.GetBoolean() : (bool?)null, Is.EqualTo(expected));
        }

        /// <summary>The expected text is what beta answered before #258, when payments came from their log rows.</summary>
        [Test]
        public async Task OlderClients_GetTheSameFeed()
        {
            var (group, ann, bob, cara, dinner, taxi, payment) = await SeedTripAsync();
            await using var factory = Api();
            using var client = Client(factory);

            async Task<JsonElement> Send(int caller, HttpMethod method, string path, object? body = null)
            {
                using var request = new HttpRequestMessage(method, "/api/" + path) { Content = body == null ? null : JsonContent.Create(body) };
                request.Headers.Authorization = new("Bearer", AccessToken(caller, DateTime.UtcNow));
                using var response = await client.SendAsync(request);
                Assert.That(response.IsSuccessStatusCode, Is.True, await response.Content.ReadAsStringAsync());
                return await response.Content.ReadFromJsonAsync<JsonElement>();
            }
            object Expense(string name, decimal amount, int payer, int? id = null) => new
            {
                expenseId = id ?? 0, groupId = group, name, amount, paidByUserId = payer, category = 5,
                splitDetails = new[] { new { userId = ann, amount = amount / 2 }, new { userId = bob, amount = amount / 2 } }
            };

            var rent = (await Send(ann, HttpMethod.Post, "Expense/AddExpense", Expense("Rent", 8000, ann))).GetProperty("expenseId").GetInt32();
            var snacks = (await Send(bob, HttpMethod.Post, "Expense/AddExpense", Expense("Snacks", 60, bob))).GetProperty("expenseId").GetInt32();
            await Send(bob, HttpMethod.Post, "Settleup/settle-up", new { groupId = group, paidByUserId = bob, paidToUserId = ann, amount = 1500 });
            await Send(bob, HttpMethod.Put, "Expense/UpdateExpense", Expense("Rent (January)", 9000, ann, rent));
            await Send(ann, HttpMethod.Post, "Settleup/settle-up", new { groupId = group, paidByUserId = cara, paidToUserId = ann, amount = 28.5m });
            await Send(ann, HttpMethod.Delete, $"Expense/DeleteExpense/{snacks}");
            await using (var db = NewContext())
            {
                foreach (var (user, action, description) in new[]
                    { (bob, "JoinGroup", "via link"), (ann, "RemoveMember", ActivityLog.RemovedUser(cara)), (bob, "LeaveGroup", "the group") })
                {
                    db.Add(new ActivityLog { GroupId = group, UserId = user, ActionType = action, Description = description });
                    await db.SaveChangesAsync();
                }
            }
            // One minute per log row; an expense or payment has the time of its log. The seeded payment predates the logs.
            await ExecuteAsync(_db, $"""
                UPDATE activity_log a SET created_at = timestamp '2026-02-01 10:00' + n.n * interval '1 minute'
                    FROM (SELECT id, row_number() OVER (ORDER BY id) AS n FROM activity_log WHERE group_id = {group}) n WHERE a.id = n.id;
                UPDATE expenses e SET created_at = a.created_at FROM activity_log a WHERE a.expense_id = e.expense_id AND a.action_type = 'AddExpense' AND e.group_id = {group};
                UPDATE settlements s SET created_at = a.created_at FROM activity_log a
                    WHERE a.group_id = {group} AND s.group_id = {group} AND a.action_type = 'SettleUp' AND a.amount = s.amount;
                DELETE FROM settlements WHERE id = {payment};
                """);

            string Row(string actor, string action, string name, int minute, string impact, string amount, int? expense) =>
                $$"""{"actor":"{{actor}}","action":"{{action}}","expenseName":"{{name}}","groupName":"Goa trip","createdAt":"2026""" +
                $$"""-02-01T10:{{minute:00}}:00","impact":{"type":"{{impact}}","amount":{{amount}}},"groupId":{{group}},"expenseId":{{expense?.ToString() ?? "null"}}}""";
            var feed = await GetAsync(client, ann, "/api/Dashboard/recent");
            Assert.That(Without(feed, "category", "yourShare", "settlementId", "paidToName", "recordedByName", "logId", "logType", "original", "changes", "deletedExpenseId", "deletedGroupId", "restoreUntil", "next", "currency").Replace("},{", "},\n{"), Is.EqualTo("[" + string.Join(",\n",
                Row("Bob", "left", "the group", 9, "info", "0", null),
                Row("You", "removed", "Cara", 8, "info", "0", null),
                Row("Bob", "joined", "via link", 7, "info", "0", null),
                Row("You", "deleted", "Snacks", 6, "info", "60.00", null),
                Row("Cara", "settleup", "Paid 28.5", 5, "info", "28.50", null),
                Row("Bob", "updated", "Rent (January)", 4, "info", "9000.00", rent),
                Row("Bob", "settleup", "Paid 1500", 3, "info", "1500.00", null),
                Row("Bob", "added", "Snacks", 2, "info", "60.00", null),
                Row("You", "added", "Rent (January)", 1, "get_back", "4500.00", rent),
                $$"""{"actor":"Bob","action":"added","expenseName":"Taxi","groupName":"Goa trip","createdAt":"2026-01-03T09:15:30.25","impact":{"type":"get_back","amount":40.00},"groupId":{{group}},"expenseId":{{taxi}}}""") + "]"));
        }

        [Test]
        public async Task GroupOverview_NeedsNoMoreQueries_ForDebtsCategoryAndShare()
        {
            var (group, ann, bob, cara, _, _, _) = await SeedTripAsync();
            var commands = new List<string>();
            await using var db = NewContext(commands);

            var overview = Json(await Groups(db, bob).GetGroupOverview(group));

            Assert.That(commands, Has.Count.EqualTo(7), "group, membership, members, names, balances, expenses, settlements");
            Assert.That(overview.GetProperty("expenses").EnumerateArray().Select(e => (e.GetProperty("category").GetInt32(), e.GetProperty("yourShare").GetDecimal())),
                Is.EqualTo(new[] { (8, 45m), (1, 33.33m) }));
            Assert.That(overview.GetProperty("debts").GetRawText(), Is.EqualTo(
                $$"""[{"fromUserId":{{cara}},"fromName":"Cara","toUserId":{{ann}},"toName":"Ann","amount":78.33},{"fromUserId":{{bob}},"fromName":"Bob","toUserId":{{ann}},"toName":"Ann","amount":18.33}]"""));
        }

        [Test]
        public async Task Dashboard_NeedsNoMoreQueries_ForGroupsAndMemberCounts()
        {
            var (group, ann, bob, cara, _, _, _) = await SeedTripAsync();
            var other = await AddGroupAsync(bob, bob, ann);
            await AddExpenseAsync(other, bob, ann, 25);
            var commands = new List<string>();
            await using var db = NewContext(commands);

            var home = Json((await Dashboards(db, ann).GetDashboard()).Result!);

            Assert.That(commands, Has.Count.EqualTo(4), "user, groups, balances, names");
            Assert.That(home.GetProperty("groupWiseSummary").EnumerateArray().Select(g => (g.GetProperty("groupId").GetInt32(), g.GetProperty("membersCount").GetInt32())),
                Is.EquivalentTo(new[] { (group, 3), (other, 2) }));
            Assert.That(home.GetProperty("oweTo").GetArrayLength(), Is.Zero);
            Assert.That(home.GetProperty("owedFrom").GetRawText(), Is.EqualTo(
                $$"""[{"id":{{cara}},"name":"Cara","amount":78.33,"groups":[{"groupId":{{group}},"groupName":"Goa trip","amount":78.33}]}""" +
                $$""",{"id":{{bob}},"name":"Bob","amount":5.83,"groups":[{"groupId":{{group}},"groupName":"Goa trip","amount":18.33},{"groupId":{{other}},"groupName":"Goa","amount":-12.50}]}]"""));
        }

        [Test]
        public async Task ExpenseDetails_AddedBySomeoneWhoLeftOrDeletedTheirAccount_KeepsTheName_WithOneQueryMore()
        {
            var (cara, dan, eve) = (await AddAccountAsync(), await AddAccountAsync("Dan"), await AddAccountAsync("Eve"));
            var group = await AddGroupAsync(eve.UserId, eve.UserId, dan.UserId, cara.UserId);
            var ids = new List<int>();
            foreach (var adder in new[] { cara, dan })
            {
                await using var db = NewContext();
                var added = await Expenses(db, adder.UserId).AddExpense(new CreateExpenseDto
                {
                    GroupId = group, Name = "Dinner", Amount = 100, PaidByUserId = eve.UserId, SplitDetails = Halves(100, eve.UserId)
                });
                ids.Add(Json(added).GetProperty("expenseId").GetInt32());
            }
            await using (var db = NewContext())
                Assert.That(await Membership(db, dan.UserId).LeaveGroup(group), Is.InstanceOf<OkObjectResult>());
            await using (var db = NewContext())
                Assert.That(Status(await Delete(db, cara.UserId)), Is.EqualTo(200));

            var commands = new List<string>();
            await using var check = NewContext(commands);
            var details = new List<JsonElement>();
            foreach (var id in ids)
                details.Add(Json(await Expenses(check, eve.UserId).GetExpenseDetails(id)).GetProperty("data"));

            Assert.That(commands, Has.Count.EqualTo(2 * 5), "group, membership, expense, names, and who added it");
            Assert.That(details.Select(d => d.GetProperty("addedBy").GetProperty("userName").GetString()), Is.EqualTo(new[] { "Deleted user", "Dan" }));
            Assert.That(details[0].GetProperty("createdAt").GetString(), Does.StartWith($"{DateTime.UtcNow:yyyy-}").And.Not.EndWith("Z"));
        }

        [Test]
        public async Task RecentActivity_NeedsOneQueryMore_ForPayments()
        {
            var (group, ann, bob, cara, _, taxi, payment) = await SeedTripAsync();
            await using (var seed = NewContext())
            {
                seed.Add(new ActivityLog { GroupId = group, UserId = ann, ActionType = "UpdateExpense", Description = "Taxi", ExpenseId = taxi, Amount = 90, CreatedAt = new DateTime(2026, 1, 5) });
                seed.Add(new ActivityLog { GroupId = group, UserId = bob, ActionType = "SettleUp", Description = "Paid 10", Amount = 10, CreatedAt = new DateTime(2026, 1, 4) });
                await seed.SaveChangesAsync();
            }
            var commands = new List<string>();
            await using var db = NewContext(commands);

            var feed = Json(await Dashboards(db, cara).GetRecentActivity(50)).EnumerateArray().Select(r => (
                r.GetProperty("action").GetString(), r.GetProperty("category").GetRawText(), r.GetProperty("yourShare").GetRawText(),
                r.GetProperty("settlementId").GetRawText(), r.GetProperty("paidToName").GetString()));

            Assert.That(feed, Is.EqualTo(new[]
            {
                ("updated", "8", "45.00", "null", null), ("settleup", "null", "null", $"{payment}", "Ann"),
                ("added", "8", "45.00", "null", null), ("added", "1", "33.33", "null", null)
            }));
            Assert.That(commands, Has.Count.EqualTo(4), "groups, expenses, logs, payments");
            Assert.That(string.Join('\n', commands), Does.Not.Contain("password_hash").And.Not.Contain("split_per"));
        }

        // ---------- #259: taking a payment back ----------

        private static SettleupController Settle(SplitzyContext db, int caller) => As(new SettleupController(db), caller);

        private async Task<int> SettleAsync(int group, int from, int to, decimal amount)
        {
            await using var db = NewContext();
            return Json(await Settle(db, from).SettleUp(Settlement(group, from, to, amount))).GetProperty("settlementId").GetInt32();
        }

        /// <summary>
        /// The group's balances add up to 0, and each is what the stored expenses and payments say: paid minus share, plus
        /// payments made, minus payments received. A lost or doubled update breaks the second also when the first holds.
        /// </summary>
        private async Task AssertBalancesMatchTheRowsAsync(int group)
        {
            await using var db = NewContext();
            var balances = await db.GroupBalances.Where(b => b.GroupId == group).ToDictionaryAsync(b => b.UserId, b => b.NetBalance);
            Assert.That(balances.Values.Sum(), Is.Zero);
            var changes = (await db.ExpensePayers.Where(p => p.Expense.GroupId == group).Select(p => new { p.UserId, Amount = p.PaidAmount }).ToListAsync())
                .Concat(await db.ExpenseSplits.Where(s => s.Expense.GroupId == group).Select(s => new { s.UserId, Amount = -s.OwedAmount }).ToListAsync())
                .Concat(await db.Settlements.Where(s => s.GroupId == group).Select(s => new { UserId = s.PaidBy, s.Amount }).ToListAsync())
                .Concat(await db.Settlements.Where(s => s.GroupId == group).Select(s => new { UserId = s.PaidTo, Amount = -s.Amount }).ToListAsync())
                .ToLookup(c => c.UserId, c => c.Amount);
            foreach (var (user, balance) in balances)
                Assert.That(balance, Is.EqualTo(changes[user].Sum()), $"user {user}");
        }

        [Test]
        public async Task UndoingTheSamePaymentAtOnce_TakesItBackOnce()
        {
            var (group, ann, bob) = await SeedGroupAsync();
            await AddExpenseAsync(group, ann, bob, 100);
            var payment = await SettleAsync(group, bob, ann, 30);

            var results = await AtOnce(8, (db, i) => Settle(db, i % 2 == 0 ? ann : bob).UndoSettleUp(payment));

            Assert.That((results.Count(r => r is OkObjectResult), results.Count(r => r is NotFoundObjectResult)), Is.EqualTo((1, 7)));
            Assert.That((await BalanceAsync(group, ann), await BalanceAsync(group, bob)), Is.EqualTo((50m, -50m)));
            await AssertBalancesMatchTheRowsAsync(group);
            await using var check = NewContext();
            Assert.That(await check.ActivityLogs.CountAsync(a => a.GroupId == group && a.ActionType == "UndoSettleUp"), Is.EqualTo(1));
        }

        [Test]
        public async Task UndoWhileOthersWriteInTheGroup_LosesNoUpdate()
        {
            var (group, ann, bob) = await SeedGroupAsync();
            await AddExpenseAsync(group, ann, bob, 5000); // so that Bob always owes enough
            var random = new Random(259);
            for (var round = 0; round < 12; round++)
            {
                var expense = await AddExpenseAsync(group, ann, bob, 100 + round);
                int[] payments = [await SettleAsync(group, bob, ann, 7.35m), await SettleAsync(group, bob, ann, 0.01m), await SettleAsync(group, bob, ann, 20)];

                var calls = new List<Func<SplitzyContext, Task<IActionResult>>>
                {
                    db => Settle(db, ann).UndoSettleUp(payments[0]),
                    db => Settle(db, bob).UndoSettleUp(payments[1]),
                    db => Settle(db, bob).UndoSettleUp(payments[1]),
                    db => Settle(db, bob).SettleUp(Settlement(group, bob, ann, 3.33m)),
                    db => Settle(db, ann).SettleUp(Settlement(group, bob, ann, 1.5m)),
                    db => Expenses(db, bob).AddExpense(new CreateExpenseDto { GroupId = group, Name = "Tea", Amount = 0.05m, PaidByUserId = bob, SplitDetails = Halves(0.05m, ann, bob) }),
                    db => Expenses(db, ann).DeleteExpense(expense)
                };
                var order = calls.ToArray();
                random.Shuffle(order);
                var results = await AtOnce(order.Length, (db, i) => order[i](db));

                Assert.That(results.Select(r => Status(r)), Is.All.AnyOf(200, 400, 404));
                Assert.That(results.Count(r => r is NotFoundObjectResult), Is.EqualTo(1), "the second undo of the same payment");
                await AssertBalancesMatchTheRowsAsync(group);
            }
        }

        [Test]
        public async Task UndoThatWaitsWhileThePayerLeaves_IsRefused()
        {
            var (group, ann, bob) = await SeedGroupAsync();
            await AddExpenseAsync(group, ann, bob, 100);
            var payment = await SettleAsync(group, bob, ann, 50);

            var result = await WhileWaitingForTheGroup(group,
                $"DELETE FROM group_members WHERE group_id = {group} AND user_id = {bob}; DELETE FROM group_balances WHERE group_id = {group} AND user_id = {bob}",
                db => Settle(db, ann).UndoSettleUp(payment));

            Assert.That((result as BadRequestObjectResult)?.Value, Is.EqualTo("Bob is no longer in this group. Add them back to change this payment."));
            await using var check = NewContext();
            Assert.That(await check.Settlements.AnyAsync(s => s.Id == payment), Is.True);
            Assert.That(await check.GroupBalances.Where(b => b.GroupId == group).Select(b => new { b.UserId, b.NetBalance }).SingleAsync(), Is.EqualTo(new { UserId = ann, NetBalance = 0m }));
        }

        [Test]
        public async Task UndoThatWaitsWhileTheCallerIsRemoved_IsRefused()
        {
            var (group, ann, bob) = await SeedGroupAsync();
            await AddExpenseAsync(group, ann, bob, 100);
            var payment = await SettleAsync(group, bob, ann, 50);

            var result = await WhileWaitingForTheGroup(group, $"DELETE FROM group_members WHERE group_id = {group} AND user_id = {bob}",
                db => Settle(db, bob).UndoSettleUp(payment));

            Assert.That(result, Is.InstanceOf<NotFoundObjectResult>());
            Assert.That(await BalanceAsync(group, ann), Is.Zero);
        }

        [Test]
        public async Task UndoAfterTheReceiverDeletedTheirAccount_IsRefused()
        {
            var (cara, dan, eve) = (await AddAccountAsync(), await AddAccountAsync("Dan"), await AddAccountAsync("Eve"));
            var group = await AddGroupAsync(dan.UserId, dan.UserId, cara.UserId, eve.UserId);
            await AddExpenseAsync(group, cara.UserId, dan.UserId, 100);
            var payment = await SettleAsync(group, dan.UserId, cara.UserId, 50);
            await using (var db = NewContext())
                Assert.That(Status(await Delete(db, cara.UserId)), Is.EqualTo(200));

            await using var check = NewContext();
            var result = await Settle(check, eve.UserId).UndoSettleUp(payment);

            Assert.That((result as BadRequestObjectResult)?.Value, Is.EqualTo("Someone in this payment has deleted their account, so it can't be changed."));
            Assert.That(await check.Settlements.AnyAsync(s => s.Id == payment), Is.True);
            Assert.That(await check.GroupBalances.Where(b => b.GroupId == group).OrderBy(b => b.UserId).Select(b => b.NetBalance).ToListAsync(), Is.EqualTo(new[] { 0m, 0m }));
        }

        [Test]
        public async Task SettleAndUndo_ThroughTheRealPipeline_WithIdempotencyKeys()
        {
            var (group, ann, bob) = await SeedGroupAsync();
            await AddExpenseAsync(group, ann, bob, 100);
            await using var factory = Api();
            using var client = Client(factory);
            async Task<(int Status, string Body)> Send(HttpMethod method, string path, int? caller, string? key = null, object? body = null)
            {
                using var request = new HttpRequestMessage(method, "/api/Settleup/" + path) { Content = body == null ? null : JsonContent.Create(body) };
                if (caller is int id)
                    request.Headers.Authorization = new("Bearer", AccessToken(id, DateTime.UtcNow));
                if (key != null)
                    request.Headers.Add(IdempotentAttribute.HeaderName, key);
                using var response = await client.SendAsync(request);
                return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
            }
            var body = new { groupId = group, paidByUserId = bob, paidToUserId = ann, amount = 20 };

            var first = await Send(HttpMethod.Post, "settle-up", bob, "pay", body);
            var again = await Send(HttpMethod.Post, "settle-up", bob, "pay", body);

            var payment = JsonDocument.Parse(first.Body).RootElement.GetProperty("settlementId").GetInt32();
            Assert.That(first, Is.EqualTo((200, $$"""{"success":true,"message":"Settlement successful","amount":20,"settlementId":{{payment}}}""")));
            Assert.That(again, Is.EqualTo(first));
            Assert.That(await BalanceAsync(group, ann), Is.EqualTo(30m), "settled once");

            Assert.That((await Send(HttpMethod.Delete, $"{payment}", null)).Status, Is.EqualTo(401));
            var undo = await Send(HttpMethod.Delete, $"{payment}", ann, "undo");
            Assert.That(undo, Is.EqualTo((200, """{"success":true,"message":"Payment taken back"}""")));
            Assert.That(await Send(HttpMethod.Delete, $"{payment}", ann, "undo"), Is.EqualTo(undo), "a retry gets the same answer");
            Assert.That((await Send(HttpMethod.Delete, $"{payment}", ann, "other")).Status, Is.EqualTo(404));
            Assert.That((await Send(HttpMethod.Delete, $"{payment}", ann)).Status, Is.EqualTo(404));
            Assert.That((await BalanceAsync(group, ann), await BalanceAsync(group, bob)), Is.EqualTo((50m, -50m)));
            Assert.That(await GetAsync(client, bob, "/api/Dashboard/recent"), Does.Contain("\"actor\":\"Ann\",\"action\":\"removed\",\"expenseName\":\"a payment of ₹20.00\""));
        }
    }
}
