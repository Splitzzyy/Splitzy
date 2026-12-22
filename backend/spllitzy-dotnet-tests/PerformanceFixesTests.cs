using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using RabbitMQ.Client;
using splitzy_dotnet.Controllers;
using splitzy_dotnet.DTO;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Models;
using splitzy_dotnet.Services.Interfaces;

namespace spllitzy_dotnet_tests
{
    /// <summary>#221, #222, #224 and the UpdateExpense guard of #226.</summary>
    [TestFixture]
    public class PerformanceFixesTests
    {
        private string _db = null!;

        [SetUp]
        public void Setup() => _db = Guid.NewGuid().ToString();

        private SplitzyContext NewContext() =>
            new(new DbContextOptionsBuilder<SplitzyContext>()
                .UseInMemoryDatabase(_db)
                .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
                .Options);

        // ---------- #221: read-only queries don't track ----------

        private async Task<(int userId, int expenseId)> SeedExpenseAsync()
        {
            using var db = NewContext();
            var user = TestHelper.CreateTestUser("me@example.com", "Me");
            var group = TestHelper.CreateTestGroup("Trip");
            db.AddRange(user, group);
            await db.SaveChangesAsync();
            var expense = new Expense
            {
                GroupId = group.GroupId, Name = "Dinner", Amount = 10, PaidByUserId = user.UserId, SplitPer = "[]",
                ExpenseSplits = { new ExpenseSplit { UserId = user.UserId, OwedAmount = 10 } },
                Payers = { new ExpensePayer { UserId = user.UserId, PaidAmount = 10 } }
            };
            db.AddRange(expense, new GroupMember { GroupId = group.GroupId, UserId = user.UserId });
            await db.SaveChangesAsync();
            return (user.UserId, expense.ExpenseId);
        }

        [Test]
        public async Task GetExpenseDetails_TracksNothing()
        {
            var (userId, expenseId) = await SeedExpenseAsync();
            using var db = NewContext();
            var controller = new ExpenseController(db);
            TestHelper.SetCaller(controller, userId);

            Assert.That(await controller.GetExpenseDetails(expenseId), Is.TypeOf<OkObjectResult>());
            Assert.That(db.ChangeTracker.Entries(), Is.Empty);
        }

        [Test]
        public async Task GetAllGroupByUser_TracksNothing_AndKeepsGroupNames()
        {
            var (userId, _) = await SeedExpenseAsync();
            using var db = NewContext();
            var controller = new GroupController(db, NullLogger<GroupController>.Instance, Mock.Of<IMessageProducer>());
            TestHelper.SetCaller(controller, userId);

            var result = (OkObjectResult)(await controller.GetAllGroupByUser()).Result!;

            Assert.That(((IEnumerable<UserGroupInfo>)result.Value!).Single().GroupName, Is.EqualTo("Trip"));
            Assert.That(db.ChangeTracker.Entries(), Is.Empty);
        }

        // ---------- #222: same settlements as before, input left alone ----------

        /// <summary>The implementation before #222, kept as the reference.</summary>
        private static List<ExpensesDTO> OldSimplify(Dictionary<int, decimal> netBalances)
        {
            var result = new List<ExpensesDTO>();
            while (true)
            {
                var creditor = netBalances.Where(x => x.Value > 0).OrderByDescending(x => x.Value).FirstOrDefault();
                var debtor = netBalances.Where(x => x.Value < 0).OrderBy(x => x.Value).FirstOrDefault();
                if (creditor.Key == 0 || debtor.Key == 0)
                    break;
                var amount = Helper.Normalize(Math.Min(creditor.Value, -debtor.Value));
                if (amount == 0)
                    break;
                netBalances[creditor.Key] = Helper.Normalize(netBalances[creditor.Key] - amount);
                netBalances[debtor.Key] = Helper.Normalize(netBalances[debtor.Key] + amount);
                result.Add(new ExpensesDTO { FromUser = debtor.Key, ToUser = creditor.Key, Amount = amount });
            }
            return result;
        }

        /// <summary>Balances in random dictionary order. A small range gives many ties; scale 1000 gives sub-paisa values.</summary>
        private static Dictionary<int, decimal> RandomBalances(Random random, int people, int range, decimal scale, bool balanced)
        {
            var values = Enumerable.Range(0, people).Select(_ => random.Next(-range, range + 1) / scale).ToArray();
            if (balanced && people > 0)
                values[0] -= values.Sum();
            var ids = Enumerable.Range(1, people).ToArray();
            random.Shuffle(ids);
            return ids.Zip(values).ToDictionary(p => p.First, p => p.Second);
        }

        [Test]
        public void Simplify_GivesTheSameSettlementsAsBefore_ForRandomBalances()
        {
            var random = new Random(222);
            for (var i = 0; i < 5000; i++)
            {
                var balances = RandomBalances(random, random.Next(0, 30), i % 2 == 0 ? 5 : 100_000,
                    i % 3 == 0 ? 1000m : 100m, balanced: i % 5 != 0);

                var expected = OldSimplify(new(balances)).Select(s => (s.FromUser, s.ToUser, s.Amount));
                var actual = ExpenseSimplifier.Simplify(new(balances)).Select(s => (s.FromUser, s.ToUser, s.Amount));

                Assert.That(actual, Is.EqualTo(expected), $"case {i}");
            }
        }

        [Test]
        public void Simplify_DoesNotChangeItsInput()
        {
            var balances = new Dictionary<int, decimal> { [1] = 30m, [2] = -10m, [3] = -20m, [4] = 0m };
            var before = balances.ToList();

            Assert.That(ExpenseSimplifier.Simplify(balances), Has.Count.EqualTo(2));
            Assert.That(balances, Is.EqualTo(before));
        }

        [Test, Explicit("Benchmark for #222, run by hand")]
        public void Simplify_Benchmark()
        {
            foreach (var people in new[] { 5, 20, 100, 1000 })
            {
                var balances = RandomBalances(new Random(1), people, 100_000, 100m, balanced: true);
                TestContext.Out.WriteLine($"{people} people: old {MicrosPerCall(OldSimplify):F1} us, new {MicrosPerCall(ExpenseSimplifier.Simplify):F1} us");

                double MicrosPerCall(Func<Dictionary<int, decimal>, List<ExpensesDTO>> simplify)
                {
                    for (var i = 0; i < 50; i++) simplify(new(balances)); // warm up
                    var runs = 0;
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    for (; clock.ElapsedMilliseconds < 1000; runs++) simplify(new(balances));
                    return clock.Elapsed.TotalMicroseconds / runs;
                }
            }
        }

        // ---------- #224: queue declared once per connection, invitations queued in parallel ----------

        [Test]
        public async Task Producer_DeclaresEachQueueOncePerConnection()
        {
            var config = new Mock<ISplitzyConfig>();
            config.Setup(c => c.Messaging).Returns(new MessagingSettings { MainQueue = "main" });
            var declared = new List<string>();
            var open = true;

            IConnection NewConnection()
            {
                var channel = new Mock<IChannel>();
                channel.Setup(c => c.QueueDeclareAsync(It.IsAny<string>(), true, false, false,
                        It.IsAny<IDictionary<string, object?>?>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                    .Callback(new InvocationAction(i => declared.Add((string)i.Arguments[0])))
                    .ReturnsAsync(new QueueDeclareOk("q", 0, 0));
                var connection = new Mock<IConnection>();
                connection.Setup(c => c.IsOpen).Returns(() => open);
                connection.Setup(c => c.CreateChannelAsync(It.IsAny<CreateChannelOptions?>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(channel.Object);
                return connection.Object;
            }

            var factory = new Mock<IConnectionFactory>();
            factory.Setup(f => f.CreateConnectionAsync(It.IsAny<CancellationToken>())).ReturnsAsync(NewConnection);
            var producer = new RabbitMqProducer(NullLogger<RabbitMqProducer>.Instance, config.Object, factory.Object);

            for (var i = 0; i < 3; i++) await producer.SendMessageAsync(new { i });
            await producer.SendMessageAsync(new { }, "push");
            Assert.That(declared, Is.EqualTo(new[] { "main", "push" }));

            open = false; // the broker went away: the next message connects again and must declare again
            await producer.SendMessageAsync(new { });
            Assert.That(declared, Is.EqualTo(new[] { "main", "push", "main" }));
        }

        [Test]
        public async Task CreateGroup_QueuesInvitationsInParallel_AndSurvivesABrokerError()
        {
            using var db = NewContext();
            var me = TestHelper.CreateTestUser("me@example.com", "Me");
            db.Add(me);
            await db.SaveChangesAsync();

            int running = 0, peak = 0, sent = 0;
            var producer = new Mock<IMessageProducer>();
            producer.Setup(p => p.SendMessageAsync(It.IsAny<EmailMessage>())).Returns(async (EmailMessage m) =>
            {
                var now = Interlocked.Increment(ref running);
                lock (producer) peak = Math.Max(peak, now);
                await Task.Delay(50);
                Interlocked.Decrement(ref running);
                Interlocked.Increment(ref sent);
                if (m.ToEmail == "p3@example.com")
                    throw new InvalidOperationException("broker error");
            });
            var controller = new GroupController(db, NullLogger<GroupController>.Instance, producer.Object);
            TestHelper.SetCaller(controller, me.UserId);

            var result = await controller.CreateGroup(new GroupDTO.CreateGroupRequest
            {
                GroupName = "Trip",
                UserEmails = Enumerable.Range(0, 20).Select(i => $"p{i}@example.com").ToList()
            });

            Assert.That(result, Is.TypeOf<OkObjectResult>());
            Assert.That(sent, Is.EqualTo(20));
            Assert.That(peak, Is.InRange(2, 5));
        }

        // ---------- #226 ----------

        [Test]
        public async Task UpdateExpense_WithoutABody_Returns400()
        {
            using var db = NewContext();
            var controller = new ExpenseController(db);
            TestHelper.SetCaller(controller, 1);

            Assert.That(await controller.UpdateExpense(null!), Is.TypeOf<BadRequestObjectResult>());
        }
    }
}
