using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using splitzy_dotnet.Controllers;
using splitzy_dotnet.DTO;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Models;
using splitzy_dotnet.Services.Interfaces;
using splitzy_dotnet.Services.Push;
using System.Text.Json;

namespace spllitzy_dotnet_tests
{
    /// <summary>#305: one payment that settles everything with a person, in all groups. Ann (1), Bob (2) and Cara (3).</summary>
    [TestFixture]
    public class SettlePersonTests
    {
        private const int Ann = 1, Bob = 2, Cara = 3;
        private SplitzyContext _context = null!;
        private RecordingPushNotifier _push = null!;

        [SetUp]
        public async Task Setup()
        {
            _context = TestHelper.CreateTestContext();
            _push = new RecordingPushNotifier();
            foreach (var (id, name) in new[] { (Ann, "Ann"), (Bob, "Bob"), (Cara, "Cara") })
            {
                var user = TestHelper.CreateTestUser($"{name}@x.in", name);
                user.UserId = id;
                _context.Add(user);
            }
            await _context.SaveChangesAsync();
        }

        [TearDown]
        public void TearDown() => _context.Dispose();

        /// <summary>A group with these balances. Someone without one isn't in it.</summary>
        private async Task<int> AddGroupAsync(string name, decimal? ann, decimal? bob, decimal? cara = null)
        {
            var group = TestHelper.CreateTestGroup(name);
            _context.Add(group);
            await _context.SaveChangesAsync();
            foreach (var (user, balance) in new[] { (Ann, ann), (Bob, bob), (Cara, cara) })
                if (balance is decimal value)
                    _context.AddRange(TestHelper.CreateTestGroupMember(group.GroupId, user), TestHelper.CreateTestGroupBalance(group.GroupId, user, value));
            await _context.SaveChangesAsync();
            return group.GroupId;
        }

        private T As<T>(T controller, int caller) where T : ControllerBase
        {
            TestHelper.SetCaller(controller, caller);
            return controller;
        }

        private Task<IActionResult> SettleAsync(int caller, int from, int to, decimal amount)
        {
            _context.ChangeTracker.Clear(); // like a request, which starts with nothing loaded
            return As(new SettleupController(_context, _push), caller).SettlePerson(new SettlePersonDTO { PaidByUserId = from, PaidToUserId = to, Amount = amount });
        }

        private Task<IActionResult> UndoAsync(int caller, params int[] payments) =>
            As(new SettleupController(_context, _push), caller).UndoSettlePerson(new UndoSettlePersonDTO { SettlementIds = [.. payments] });

        private static JsonElement Json(IActionResult result) =>
            JsonSerializer.SerializeToElement(((ObjectResult)result).Value, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        private static int[] Payments(IActionResult result)
        {
            Assert.That(result, Is.TypeOf<OkObjectResult>(), (result as ObjectResult)?.Value?.ToString());
            return [.. Json(result).GetProperty("settlementIds").EnumerateArray().Select(id => id.GetInt32())];
        }

        /// <summary>What Home shows the caller for each person: below 0 when the caller owes.</summary>
        private async Task<Dictionary<int, decimal>> HomeAsync(int caller)
        {
            var home = As(new DashboardController(_context, Mock.Of<IMessageProducer>(), NullLogger<DashboardController>.Instance), caller);
            var data = (UserDTO)((OkObjectResult)(await home.GetDashboard()).Result!).Value!;
            return data.OweTo.ToDictionary(p => p.Id, p => -p.Amount).Concat(data.OwedFrom.ToDictionary(p => p.Id, p => p.Amount)).ToDictionary();
        }

        /// <summary>Every stored balance, after checking that each group adds up to 0.</summary>
        private async Task<List<(int, int, decimal)>> BalancesAsync()
        {
            var rows = await _context.GroupBalances.AsNoTracking().OrderBy(b => b.GroupId).ThenBy(b => b.UserId).ToListAsync();
            Assert.That(rows.GroupBy(b => b.GroupId).Select(g => g.Sum(b => b.NetBalance)), Is.All.Zero);
            return [.. rows.Select(b => (b.GroupId, b.UserId, b.NetBalance))];
        }

        /// <summary>The call was refused and left everything as it was.</summary>
        private async Task AssertNothingChangedAsync(List<(int, int, decimal)> before, int payments = 0)
        {
            _context.ChangeTracker.Clear();
            Assert.That(await BalancesAsync(), Is.EqualTo(before));
            Assert.That(await _context.Settlements.CountAsync(), Is.EqualTo(payments));
            Assert.That(await _context.ActivityLogs.CountAsync(), Is.EqualTo(payments));
            Assert.That(_push.Events, Has.Count.EqualTo(payments == 0 ? 0 : 1));
        }

        [TestCase(-500, 200, -300, Ann)] // the example of #305
        [TestCase(-500, 200, -300, Bob)] // recorded by the one who got the money
        [TestCase(500, -200, 300, Ann)]
        [TestCase(-500, -200.55, -700.55, Ann)]
        [TestCase(0.01, 33.33, 33.34, Ann)]
        public async Task SettlesEveryGroupInItsOwnDirection(decimal annInFlat, decimal annInGoa, decimal net, int caller)
        {
            var flat = await AddGroupAsync("Flat", annInFlat, -annInFlat);
            var goa = await AddGroupAsync("Goa", annInGoa, -annInGoa);
            var even = await AddGroupAsync("Even", 0, 0);
            Assert.That((await HomeAsync(Ann))[Bob], Is.EqualTo(net));
            var (from, to) = net < 0 ? (Ann, Bob) : (Bob, Ann);

            var result = await SettleAsync(caller, from, to, Math.Abs(net));

            var ids = Payments(result);
            Assert.That(Json(result).GetProperty("amount").GetDecimal(), Is.EqualTo(Math.Abs(net)));
            Assert.That(await HomeAsync(Ann), Is.Empty);
            Assert.That(_context.Settlements.Select(s => s.RecordedBy), Is.All.EqualTo(caller));
            Assert.That((await BalancesAsync()).Select(b => b.Item3), Is.All.Zero);
            (int, int, int, decimal) Expected(int group, decimal ann) => ann < 0 ? (group, Ann, Bob, -ann) : (group, Bob, Ann, ann);
            var payments = await _context.Settlements.OrderBy(s => s.GroupId).ToListAsync();
            Assert.That(payments.Select(s => (s.GroupId, s.PaidBy, s.PaidTo, s.Amount)), Is.EqualTo(new[] { Expected(flat, annInFlat), Expected(goa, annInGoa) }));
            Assert.That(payments.Select(s => s.Id), Is.EquivalentTo(ids));
            Assert.That((await _context.ActivityLogs.OrderBy(a => a.GroupId).ToListAsync()).Select(a => (a.GroupId, a.UserId, a.ActionType, a.Amount)),
                Is.EqualTo(payments.Select(s => (s.GroupId, s.PaidBy, "SettleUp", (decimal?)s.Amount))));

            // One notification with the net, for the other person, that no single group's mute stops
            var push = _push.Events.Single();
            Assert.That((push.Type, push.ActorUserId, push.PaidByUserId, push.PaidToUserId, push.Amount, push.GroupId),
                Is.EqualTo((PushEventType.SettledUp, caller, (int?)from, (int?)to, (decimal?)Math.Abs(net), (int?)null)));
            Assert.That(push.RecipientUserIds, Is.EqualTo(new[] { caller == Ann ? Bob : Ann }));
        }

        [Test]
        public async Task LeavesOtherPeopleAndGroupsAlone()
        {
            var trip = await AddGroupAsync("Trip", -100, 60, 40); // Ann owes Bob 60 and Cara 40
            var flat = await AddGroupAsync("Flat", 10, -10);
            var others = await AddGroupAsync("Bob and Cara", null, 25, -25);

            Payments(await SettleAsync(Ann, Ann, Bob, 50));

            Assert.That(await BalancesAsync(), Is.EqualTo(new[]
            {
                (trip, Ann, -40m), (trip, Bob, 0m), (trip, Cara, 40m), (flat, Ann, 0m), (flat, Bob, 0m), (others, Bob, 25m), (others, Cara, -25m)
            }));
            Assert.That(await HomeAsync(Ann), Is.EqualTo(new Dictionary<int, decimal> { [Cara] = -40 }));
        }

        [Test]
        public async Task RefusesWhoeverIsNeitherOfTheTwo_TheSamePersonTwice_AndNoAmount()
        {
            await AddGroupAsync("Flat", -500, 500, 0);
            await AddGroupAsync("Goa", 200, -200, 0);
            var before = await BalancesAsync();

            Assert.That(await SettleAsync(Cara, Ann, Bob, 300), Is.TypeOf<ForbidResult>(), "in both groups, but not one of them");
            Assert.That((await SettleAsync(Ann, Ann, Ann, 300) as BadRequestObjectResult)?.Value, Is.EqualTo("Cannot settle with yourself"));
            foreach (var amount in new[] { 0, -300, 0.004m })
                Assert.That((await SettleAsync(Ann, Ann, Bob, amount) as BadRequestObjectResult)?.Value, Is.EqualTo("Invalid amount"));
            await AssertNothingChangedAsync(before);
        }

        [TestCase(Ann, Ann, Bob, 299.99)]
        [TestCase(Ann, Ann, Bob, 500)] // one group's debt isn't the net
        [TestCase(Ann, Bob, Ann, 300)] // the other direction
        [TestCase(Bob, Bob, Ann, 300)]
        public async Task AnotherAmountOrDirection_IsRefused_WithTheCurrentOnes(int caller, int from, int to, decimal amount)
        {
            var flat = await AddGroupAsync("Flat", -500, 500);
            var goa = await AddGroupAsync("Goa", 200, -200);
            var before = await BalancesAsync();

            var result = await SettleAsync(caller, from, to, amount);

            Assert.That(result, Is.TypeOf<ConflictObjectResult>());
            var sign = caller == Ann ? 1 : -1; // as the caller sees it on Home
            Assert.That(Json(result).GetRawText(), Is.EqualTo(
                $$"""{"success":false,"code":"BALANCE_CHANGED","message":"The balance has changed. Nothing was recorded.","currency":"INR","balance":{{-300 * sign}},"groups":[{"groupId":{{flat}},"groupName":"Flat","amount":{{-500 * sign}}},{"groupId":{{goa}},"groupName":"Goa","amount":{{200 * sign}}}]}"""));
            await AssertNothingChangedAsync(before);
        }

        [Test]
        public async Task HugeAmounts_AreRefused_WithoutAnError()
        {
            var flat = await AddGroupAsync("Flat", -500, 500);
            var before = await BalancesAsync();
            foreach (var amount in new[] { decimal.MaxValue, 79228162514264337593543950.335m })
            {
                Assert.That(await SettleAsync(Ann, Ann, Bob, amount), Is.TypeOf<ConflictObjectResult>());
                Assert.That(await As(new SettleupController(_context, _push), Ann).SettleUp(new SettleUpDTO
                {
                    GroupId = flat, PaidByUserId = Ann, PaidToUserId = Bob, Amount = amount
                }), Is.TypeOf<BadRequestObjectResult>());
            }
            await AssertNothingChangedAsync(before);
        }

        [TestCase(Cara)] // in none of Ann's groups: she must not learn that Cara and Bob share one
        [TestCase(999)] // nobody
        public async Task SomeoneWithoutASharedGroup_IsOwedNothing(int person)
        {
            await AddGroupAsync("Flat", -500, 500);
            await AddGroupAsync("Bob and Cara", null, -70, 70);
            var before = await BalancesAsync();

            var refused = Json(await SettleAsync(Ann, Ann, person, 70));

            Assert.That((refused.GetProperty("balance").GetDecimal(), refused.GetProperty("groups").GetArrayLength()), Is.EqualTo((0m, 0)));
            await AssertNothingChangedAsync(before);
        }

        // ---------- taking it back ----------

        /// <summary>Ann paid Bob the net of two groups. Returns the groups, the payments and the balances before.</summary>
        private async Task<(int Flat, int Goa, int[] Payments, List<(int, int, decimal)> Before)> SeedPaidAsync()
        {
            var flat = await AddGroupAsync("Flat", -500, 450, 50);
            var goa = await AddGroupAsync("Goa", 200, -200);
            var before = await BalancesAsync();
            return (flat, goa, Payments(await SettleAsync(Ann, Ann, Bob, 250)), before);
        }

        [TestCase(Ann)]
        [TestCase(Bob)]
        public async Task Undo_PutsEveryBalanceBack(int caller)
        {
            var (flat, goa, payments, before) = await SeedPaidAsync();

            Assert.That(await UndoAsync(caller, [.. payments, payments[0]]), Is.TypeOf<OkObjectResult>(), "an id twice counts once");

            Assert.That(await BalancesAsync(), Is.EqualTo(before));
            Assert.That(await _context.Settlements.AnyAsync(), Is.False);
            var logs = await _context.ActivityLogs.Where(a => a.ActionType == "UndoSettleUp").OrderBy(a => a.GroupId).ToListAsync();
            Assert.That(logs.Select(a => (a.GroupId, a.UserId, a.Amount)), Is.EqualTo(new[] { (flat, caller, (decimal?)450), (goa, caller, (decimal?)200) }));
            Assert.That(await UndoAsync(caller, payments), Is.TypeOf<NotFoundObjectResult>(), "a second time");
        }

        [Test]
        public async Task Undo_DoesNotTellAnOutsiderWhichPaymentsExist()
        {
            var (_, _, payments, _) = await SeedPaidAsync();
            var paid = await BalancesAsync();
            var controller = As(new SettleupController(_context), Cara); // only in the first group

            object?[] answers = [.. new[] { await UndoAsync(Cara, payments[1]), await UndoAsync(Cara, 999), await UndoAsync(Cara, payments[0], payments[1]),
                await UndoAsync(Cara, payments[0], 999), await controller.UndoSettleUp(payments[1]), await controller.UndoSettleUp(999) }
                .Select(r => (r as NotFoundObjectResult)?.Value)];

            Assert.That(answers, Is.All.EqualTo("Payment not found"));
            await AssertNothingChangedAsync(paid, 2);
        }

        [Test]
        public async Task Undo_RefusesPaymentsOfDifferentPeople()
        {
            await AddGroupAsync("Trip", -100, 60, 40);
            await AddGroupAsync("Goa", 20, -20);
            var bobs = Payments(await SettleAsync(Ann, Ann, Bob, 40));
            var caras = Payments(await SettleAsync(Ann, Ann, Cara, 40));
            var paid = await BalancesAsync();

            var result = await UndoAsync(Ann, [.. bobs, .. caras]);

            Assert.That((result as BadRequestObjectResult)?.Value, Is.EqualTo("These payments are not between the same two people"));
            Assert.That(await BalancesAsync(), Is.EqualTo(paid));
            Assert.That(await _context.Settlements.CountAsync(), Is.EqualTo(3));
            Assert.That(await UndoAsync(Ann, bobs), Is.TypeOf<OkObjectResult>(), "Ann paid Bob in one group and got money in the other");
        }

        [Test]
        public async Task Undo_TakesBackAllOrNone()
        {
            var (_, goa, payments, _) = await SeedPaidAsync();
            var paid = await BalancesAsync();

            Assert.That(await UndoAsync(Ann, payments[0], 999), Is.TypeOf<NotFoundObjectResult>(), "one of them is gone");
            await AssertNothingChangedAsync(paid, 2);

            Assert.That((await UndoAsync(Cara, payments) as NotFoundObjectResult)?.Value, Is.EqualTo("Payment not found"), "Cara is only in the first group");
            await AssertNothingChangedAsync(paid, 2);

            // Past the limit in the second group, after the first one went well
            foreach (var balance in _context.GroupBalances.Where(b => b.GroupId == goa))
                balance.NetBalance = balance.UserId == Ann ? Helper.MaxAmount : -Helper.MaxAmount;
            await _context.SaveChangesAsync();
            var full = await BalancesAsync();
            Assert.That((await UndoAsync(Ann, payments) as BadRequestObjectResult)?.Value, Is.EqualTo(Helper.BalanceLimitError));
            await AssertNothingChangedAsync(full, 2);

            // Bob left the second group
            _context.RemoveRange(_context.GroupMembers.Where(m => m.GroupId == goa && m.UserId == Bob));
            await _context.SaveChangesAsync();
            Assert.That((await UndoAsync(Ann, payments) as BadRequestObjectResult)?.Value,
                Is.EqualTo("Bob is no longer in this group. Add them back to change this payment."));
            await AssertNothingChangedAsync(full, 2);
        }
    }
}
