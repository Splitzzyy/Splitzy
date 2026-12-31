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
            Assert.That(refused, Is.EqualTo((409, $$"""{"success":false,"code":"BALANCE_CHANGED","message":"The balance has changed. Nothing was recorded.","balance":-200.00,"groups":[{"groupId":{{first}},"groupName":"Trip","amount":300.00},{"groupId":{{second}},"groupName":"Flat","amount":-500.00}]}""")));

            var body = new { paidByUserId = ann, paidToUserId = bob, amount = 200 };
            var paid = await Send("settle-person", ann, "pay", body);
            var again = await Send("settle-person", ann, "pay", body);
            Assert.That(paid.Status, Is.EqualTo(200), paid.Body);
            var ids = JsonDocument.Parse(paid.Body).RootElement.GetProperty("settlementIds").EnumerateArray().Select(id => id.GetInt32()).ToList();
            Assert.That(paid.Body, Is.EqualTo($$"""{"success":true,"message":"Settlement successful","amount":200,"settlementIds":[{{ids[0]}},{{ids[1]}}]}"""));
            Assert.That(again, Is.EqualTo(paid));
            Assert.That(await Anns(), Is.EqualTo((0m, 0m)));

            foreach (var nothing in new object[] { new { }, new { settlementIds = (int[]?)null }, new { settlementIds = Array.Empty<int>() }, new { settlementIds = Enumerable.Range(1, 501) } })
                Assert.That((await Send("settle-person/undo", ann, null, nothing)).Status, Is.EqualTo(400));
            Assert.That((await Send("settle-person/undo", await AddUserAsync(), null, new { settlementIds = ids })).Status, Is.EqualTo(403));
            var undo = await Send("settle-person/undo", bob, "undo", new { settlementIds = ids });
            Assert.That(undo, Is.EqualTo((200, """{"success":true,"message":"Payment taken back"}""")));
            Assert.That(await Send("settle-person/undo", bob, "undo", new { settlementIds = ids }), Is.EqualTo(undo), "a retry gets the same answer");
            Assert.That((await Send("settle-person/undo", bob, null, new { settlementIds = ids })).Status, Is.EqualTo(404));
            Assert.That(await Anns(), Is.EqualTo((300m, -500m)));
        }

        private async Task<int> AddUserAsync() => (await AddUsersAsync(1)).Single();
    }
}
