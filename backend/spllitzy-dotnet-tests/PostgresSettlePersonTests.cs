using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using splitzy_dotnet.Controllers;
using splitzy_dotnet.DTO;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Models;
using System.Net.Http.Json;
using System.Text.Json;

namespace spllitzy_dotnet_tests
{
    /// <summary>#305: settling with a person in all groups, under the locks, foreign keys and transactions of PostgreSQL.</summary>
    public partial class PostgresTests
    {
        /// <summary>Two more groups for Ann and Bob: Bob owes 300 in the first, Ann owes 500 in the second. Net: Ann owes 200.</summary>
        private async Task<(int First, int Second, int Ann, int Bob)> SeedTwoGroupsAsync()
        {
            var (first, ann, bob) = await SeedGroupAsync();
            await using var db = NewContext();
            var group = new Group { Name = "Flat" };
            db.Add(group);
            await db.SaveChangesAsync();
            db.AddRange(new[] { ann, bob }.SelectMany(user => new object[]
            {
                new GroupMember { GroupId = group.GroupId, UserId = user }, new GroupBalance { GroupId = group.GroupId, UserId = user }
            }));
            await db.SaveChangesAsync();
            await AddExpenseAsync(first, ann, bob, 600);
            await AddExpenseAsync(group.GroupId, bob, ann, 1000);
            return (first, group.GroupId, ann, bob);
        }

        private static Task<IActionResult> SettleAll(SplitzyContext db, int caller, int from, int to, decimal amount) =>
            Settle(db, caller).SettlePerson(new SettlePersonDTO { PaidByUserId = from, PaidToUserId = to, Amount = amount });

        [Test]
        public async Task SettlingWithAPersonAtOnce_FromBothSides_RecordsItOnce()
        {
            var (first, second, ann, bob) = await SeedTwoGroupsAsync();

            var results = await AtOnce(8, (db, i) => SettleAll(db, i % 2 == 0 ? ann : bob, ann, bob, 200));

            Assert.That((results.Count(r => r is OkObjectResult), results.Count(r => r is ConflictObjectResult)), Is.EqualTo((1, 7)));
            foreach (var (group, amount) in new[] { (first, 300m), (second, 500m) })
            {
                Assert.That((await BalanceAsync(group, ann), await BalanceAsync(group, bob)), Is.EqualTo((0m, 0m)));
                await AssertBalancesMatchTheRowsAsync(group);
                await using var check = NewContext();
                Assert.That(await check.Settlements.Where(s => s.GroupId == group).Select(s => s.Amount).SingleAsync(), Is.EqualTo(amount));
            }
        }

        [Test]
        public async Task SettlingWithAPersonWhileOthersWrite_NeitherDeadlocksNorLosesAnUpdate()
        {
            var (first, second, ann, bob) = await SeedTwoGroupsAsync();
            var random = new Random(305);
            var settled = 0;
            // Like a client: after a refusal, again with the amount from the answer
            async Task<IActionResult> UntilSettled(int caller, decimal net)
            {
                for (var attempt = 0; ; attempt++)
                {
                    await using var db = NewContext();
                    var result = await SettleAll(db, caller, net < 0 ? caller : ann + bob - caller, net < 0 ? ann + bob - caller : caller, Math.Abs(net));
                    if (result is OkObjectResult)
                        Interlocked.Increment(ref settled);
                    if (result is not ConflictObjectResult || Json(result).GetProperty("balance").GetDecimal() is 0 || attempt == 20)
                        return result;
                    net = Json(result).GetProperty("balance").GetDecimal();
                }
            }
            for (var round = 0; round < 12; round++)
            {
                await AddExpenseAsync(first, ann, bob, 200);
                await AddExpenseAsync(second, bob, ann, 300);
                var single = await SettleAsync(first, bob, ann, 0.5m);

                var calls = new List<Func<SplitzyContext, Task<IActionResult>>>
                {
                    _ => UntilSettled(ann, -1),
                    _ => UntilSettled(bob, 1),
                    db => Settle(db, bob).SettleUp(Settlement(first, bob, ann, 1.5m)),
                    db => Settle(db, ann).UndoSettleUp(single),
                    db => Expenses(db, ann).AddExpense(new CreateExpenseDto { GroupId = first, Name = "Tea", Amount = 10, PaidByUserId = ann, SplitDetails = Halves(10, ann, bob) }),
                    db => Expenses(db, bob).AddExpense(new CreateExpenseDto { GroupId = second, Name = "Tea", Amount = 0.05m, PaidByUserId = bob, SplitDetails = Halves(0.05m, ann, bob) })
                };
                var order = calls.ToArray();
                random.Shuffle(order);
                var results = await AtOnce(order.Length, (db, i) => order[i](db));

                Assert.That(results.Select(r => Status(r)), Is.All.AnyOf(200, 400, 409));
                await AssertBalancesMatchTheRowsAsync(first);
                await AssertBalancesMatchTheRowsAsync(second);
            }
            Assert.That(settled, Is.GreaterThanOrEqualTo(12), "at least one of the two in every round");
        }

        [Test]
        public async Task SettlingCrosswise_InTheSameGroups_NeverDeadlocks()
        {
            // Three people in the same three groups, in each of which another one paid: everyone settles with everyone, from both sides
            var (first, ann, bob) = await SeedGroupAsync();
            var cara = await AddUserAsync();
            await using (var db = NewContext())
            {
                db.AddRange(new GroupMember { GroupId = first, UserId = cara }, new GroupBalance { GroupId = first, UserId = cara });
                await db.SaveChangesAsync();
            }
            int[] people = [ann, bob, cara];
            int[] groups = [first, await AddGroupAsync(ann, people), await AddGroupAsync(bob, people)];
            var pairs = people.SelectMany(a => people.Where(b => b != a).Select(b => (Caller: a, Other: b))).ToArray();
            var settled = 0;
            for (var round = 0; round < 10; round++)
            {
                for (var i = 0; i < 3; i++)
                {
                    await using var db = NewContext();
                    Assert.That(await Expenses(db, people[i]).AddExpense(new CreateExpenseDto
                    {
                        GroupId = groups[i], Name = "Dinner", Amount = 90 * (i + 1), PaidByUserId = people[i], SplitDetails = Halves(90 * (i + 1), people)
                    }), Is.InstanceOf<OkObjectResult>());
                }

                // Each asks for the current net first, by offering 0.01, like someone whose page is outdated
                var nets = await AtOnce(pairs.Length, (db, i) => SettleAll(db, pairs[i].Caller, pairs[i].Caller, pairs[i].Other, 0.01m));
                var results = await AtOnce(pairs.Length, (db, i) =>
                {
                    var net = Json(nets[i]).GetProperty("balance").GetDecimal();
                    var (from, to) = net < 0 ? (pairs[i].Caller, pairs[i].Other) : (pairs[i].Other, pairs[i].Caller);
                    return SettleAll(db, pairs[i].Caller, from, to, Math.Max(Math.Abs(net), 0.01m));
                });

                Assert.That(results.Select(r => Status(r)), Is.All.AnyOf(200, 409));
                settled += results.Count(r => r is OkObjectResult);
                foreach (var group in groups)
                    await AssertBalancesMatchTheRowsAsync(group);
            }
            Assert.That(settled, Is.GreaterThanOrEqualTo(10), "at least one in every round");
        }

        [TestCase(1)]
        [TestCase(12)]
        public async Task SettlePersonAndUndo_HoldTheLocksForTheSameNumberOfQueries_HoweverManyGroups(int count)
        {
            var (first, ann, bob) = await SeedGroupAsync();
            int[] groups = [first, .. await Task.WhenAll(Enumerable.Range(1, count - 1).Select(_ => AddGroupAsync(ann, ann, bob)))];
            foreach (var group in groups)
                await AddExpenseAsync(group, ann, bob, 20);
            async Task<(List<string> Commands, IActionResult Result)> Run(Func<SplitzyContext, Task<IActionResult>> call)
            {
                var commands = new List<string>();
                await using var db = NewContext(commands);
                var result = await call(db);
                Assert.That(result, Is.InstanceOf<OkObjectResult>());
                return (commands, result);
            }

            var paid = await Run(db => SettleAll(db, bob, bob, ann, 10 * count));
            var ids = Json(paid.Result).GetProperty("settlementIds").EnumerateArray().Select(id => id.GetInt32()).ToList();
            var undone = await Run(db => Settle(db, bob).UndoSettlePerson(new UndoSettlePersonDTO { SettlementIds = ids }));

            Assert.That(ids, Has.Count.EqualTo(count));
            Assert.That(paid.Commands, Has.Count.EqualTo(5), "shared groups, lock, names, balances, save");
            Assert.That(undone.Commands, Has.Count.EqualTo(6), "groups, lock, payments, members, balances, save");
        }

        [Test]
        public async Task SettlingWithAPerson_ThatFailsInOneGroup_ChangesNone()
        {
            var (first, second, ann, bob) = await SeedTwoGroupsAsync();
            await ExecuteAsync(_db, $"""
                CREATE FUNCTION refuse_{second}() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'refused'; END $$;
                CREATE TRIGGER refuse_{second} BEFORE INSERT ON settlements FOR EACH ROW WHEN (NEW.group_id = {second}) EXECUTE FUNCTION refuse_{second}();
                """);
            try
            {
                await using var db = NewContext();
                await Assert.ThrowsAsync<DbUpdateException>(() => SettleAll(db, ann, ann, bob, 200));
            }
            finally
            {
                await ExecuteAsync(_db, $"DROP FUNCTION refuse_{second}() CASCADE");
            }

            Assert.That((await BalanceAsync(first, ann), await BalanceAsync(second, ann)), Is.EqualTo((300m, -500m)));
            await using var check = NewContext();
            Assert.That(await check.Settlements.AnyAsync(s => s.GroupId == first || s.GroupId == second), Is.False);
            Assert.That(await check.ActivityLogs.AnyAsync(a => (a.GroupId == first || a.GroupId == second) && a.ActionType == "SettleUp"), Is.False);
        }

        [Test]
        public async Task SettlingWithAPerson_ThatWaitsWhileTheyPay_IsRefused()
        {
            var (first, second, ann, bob) = await SeedTwoGroupsAsync();

            // The second group is taken, so the first is locked already: what counts is what is read after both locks
            var result = await WhileWaitingForTheGroup(second,
                $"UPDATE group_balances SET net_balance = 0 WHERE group_id = {second}",
                db => SettleAll(db, ann, ann, bob, 200));

            Assert.That(result, Is.TypeOf<ConflictObjectResult>());
            Assert.That(Json(result).GetProperty("balance").GetDecimal(), Is.EqualTo(300m));
            Assert.That(await BalanceAsync(first, ann), Is.EqualTo(300m));
        }

        [Test]
        public async Task SettlingWithAPerson_ThatWaitsWhileTheyLeaveAGroup_IsRefused()
        {
            var (first, second, ann, bob) = await SeedTwoGroupsAsync();

            var result = await WhileWaitingForTheGroup(second,
                $"UPDATE group_balances SET net_balance = 0 WHERE group_id = {second}; DELETE FROM group_members WHERE group_id = {second} AND user_id = {bob}; DELETE FROM group_balances WHERE group_id = {second} AND user_id = {bob}",
                db => SettleAll(db, bob, ann, bob, 200));

            Assert.That(Json(result).GetProperty("groups").EnumerateArray().Select(g => g.GetProperty("groupId").GetInt32()), Is.EqualTo(new[] { first }));
        }

        [Test]
        public async Task SettlingWithAPerson_WhenTheyComeToShareAnotherGroupMeanwhile_LeavesThatGroupOpen()
        {
            var (first, second, ann, bob) = await SeedTwoGroupsAsync();

            var result = await WhileWaitingForTheGroup(second, $"""
                WITH added AS (INSERT INTO groups (name) VALUES ('New {second}') RETURNING group_id),
                     members AS (INSERT INTO group_members (group_id, user_id) SELECT group_id, unnest(ARRAY[{ann}, {bob}]) FROM added)
                INSERT INTO group_balances (group_id, user_id, net_balance) SELECT group_id, unnest(ARRAY[{ann}, {bob}]), unnest(ARRAY[-70, 70]) FROM added
                """, db => SettleAll(db, ann, ann, bob, 200));

            Assert.That(Json(result).GetProperty("settlementIds").GetArrayLength(), Is.EqualTo(2), "what Ann saw and confirmed");
            Assert.That((await BalanceAsync(first, ann), await BalanceAsync(second, ann)), Is.EqualTo((0m, 0m)));
            await using var check = NewContext();
            var added = await check.Groups.Where(g => g.Name == $"New {second}").Select(g => g.GroupId).SingleAsync();
            Assert.That(await BalanceAsync(added, ann), Is.EqualTo(-70m), "still on Home");
        }

        [Test]
        public async Task SettlingWithAStranger_LocksNothing()
        {
            var (_, _, ann, _) = await SeedTwoGroupsAsync();
            var stranger = await AddUserAsync();
            var commands = new List<string>();
            await using var db = NewContext(commands);

            Assert.That(await SettleAll(db, ann, ann, stranger, 10), Is.TypeOf<ConflictObjectResult>());
            Assert.That(commands, Has.Count.EqualTo(1), "shared groups");
        }

        [Test]
        public async Task TakingBackAllPayments_WhileOneOfThemIsTakenBack_IsAllOrNone()
        {
            for (var round = 0; round < 8; round++)
            {
                var (first, second, ann, bob) = await SeedTwoGroupsAsync();
                int[] payments;
                await using (var db = NewContext())
                    payments = [.. Json(await SettleAll(db, ann, ann, bob, 200)).GetProperty("settlementIds").EnumerateArray().Select(id => id.GetInt32())];

                var results = await AtOnce(3, (db, i) => i == 0
                    ? Settle(db, bob).UndoSettleUp(payments[1])
                    : Settle(db, i == 1 ? ann : bob).UndoSettlePerson(new UndoSettlePersonDTO { SettlementIds = [.. payments] }));

                Assert.That((results.Count(r => r is OkObjectResult), results.Count(r => r is NotFoundObjectResult)), Is.EqualTo((1, 2)));
                var all = results[0] is not OkObjectResult;
                Assert.That((await BalanceAsync(first, ann), await BalanceAsync(second, ann)), Is.EqualTo((all ? 300m : 0m, -500m)));
                await AssertBalancesMatchTheRowsAsync(first);
                await AssertBalancesMatchTheRowsAsync(second);
            }
        }

        [Test]
        public async Task SettlePersonAndUndo_ThroughTheRealPipeline_WithIdempotencyKeys()
        {
            var (first, second, ann, bob) = await SeedTwoGroupsAsync();
            await using var factory = Api();
            using var client = Client(factory);
            async Task<(int Status, string Body)> Send(string path, int? caller, string? key, object body)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "/api/Settleup/" + path) { Content = JsonContent.Create(body) };
                if (caller is int id)
                    request.Headers.Authorization = new("Bearer", AccessToken(id, DateTime.UtcNow));
                if (key != null)
                    request.Headers.Add(IdempotentAttribute.HeaderName, key);
                using var response = await client.SendAsync(request);
                return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
            }
            async Task<(decimal, decimal)> Anns() => (await BalanceAsync(first, ann), await BalanceAsync(second, ann));

            Assert.That((await Send("settle-person", null, null, new { paidByUserId = ann, paidToUserId = bob, amount = 200 })).Status, Is.EqualTo(401));
            Assert.That((await Send("settle-person", await AddUserAsync(), null, new { paidByUserId = ann, paidToUserId = bob, amount = 200 })).Status, Is.EqualTo(403));

            // A refusal doesn't use up the key, and says the amount to confirm
            var refused = await Send("settle-person", ann, "pay", new { paidByUserId = ann, paidToUserId = bob, amount = 150 });
            Assert.That(refused, Is.EqualTo((409, $$"""{"success":false,"code":"BALANCE_CHANGED","message":"The balance has changed. Nothing was recorded.","currency":"INR","balance":-200.00,"groups":[{"groupId":{{first}},"groupName":"Trip","amount":300.00},{"groupId":{{second}},"groupName":"Flat","amount":-500.00}]}""")));

            var body = new { paidByUserId = ann, paidToUserId = bob, amount = 200 };
            var paid = await Send("settle-person", ann, "pay", body);
            var again = await Send("settle-person", ann, "pay", body);
            Assert.That(paid.Status, Is.EqualTo(200), paid.Body);
            var ids = JsonDocument.Parse(paid.Body).RootElement.GetProperty("settlementIds").EnumerateArray().Select(id => id.GetInt32()).ToList();
            Assert.That(paid.Body, Is.EqualTo($$"""{"success":true,"message":"Settlement successful","amount":200,"currency":"INR","settlementIds":[{{ids[0]}},{{ids[1]}}]}"""));
            Assert.That(again, Is.EqualTo(paid));
            Assert.That(await Anns(), Is.EqualTo((0m, 0m)));

            // A double tap: two requests with the same key at the same time
            await AddExpenseAsync(first, bob, ann, 80);
            var taps = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Send("settle-person", ann, "tap", new { paidByUserId = ann, paidToUserId = bob, amount = 40 })));
            Assert.That(taps[0].Status, Is.EqualTo(200), taps[0].Body);
            Assert.That(taps[1], Is.EqualTo(taps[0]), "both get the one payment");
            await using (var check = NewContext())
                Assert.That(await check.Settlements.CountAsync(s => s.GroupId == first), Is.EqualTo(2), "this one and the one before");

            foreach (var nothing in new object[] { new { }, new { settlementIds = (int[]?)null }, new { settlementIds = Array.Empty<int>() }, new { settlementIds = Enumerable.Range(1, 501) } })
                Assert.That((await Send("settle-person/undo", ann, null, nothing)).Status, Is.EqualTo(400));
            Assert.That((await Send("settle-person/undo", await AddUserAsync(), null, new { settlementIds = ids })).Status, Is.EqualTo(404), "not a word about payments of others");
            var undo = await Send("settle-person/undo", bob, "undo", new { settlementIds = ids });
            Assert.That(undo, Is.EqualTo((200, """{"success":true,"message":"Payment taken back"}""")));
            Assert.That(await Send("settle-person/undo", bob, "undo", new { settlementIds = ids }), Is.EqualTo(undo), "a retry gets the same answer");
            Assert.That((await Send("settle-person/undo", bob, null, new { settlementIds = ids })).Status, Is.EqualTo(404));
            Assert.That(await Anns(), Is.EqualTo((300m, -500m)));
        }

        private async Task<int> AddUserAsync() => (await AddUsersAsync(1)).Single();
    }
}
