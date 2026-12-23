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
                var actual = ExpenseSimplifier.Simplify(balances).Select(s => (s.FromUser, s.ToUser, s.Amount));

                Assert.That(actual, Is.EqualTo(expected), $"case {i}");
            }
        }

        [Test]
        public void Simplify_DoesNotChangeItsInput()
        {
            // Read-only by type as well, so the signature cannot go back to one that may change it
            IReadOnlyDictionary<int, decimal> balances = new Dictionary<int, decimal> { [1] = 30m, [2] = -10m, [3] = -20m, [4] = 0m };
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

        /// <summary>A producer on mocked connections; <paramref name="onDeclare"/> runs on every queue declare.</summary>
        private static RabbitMqProducer Producer(Mock<IConnection> connection, Action? onDeclare = null)
        {
            var config = new Mock<ISplitzyConfig>();
            config.Setup(c => c.Messaging).Returns(new MessagingSettings { MainQueue = "main" });
            var channel = new Mock<IChannel>();
            channel.Setup(c => c.QueueDeclareAsync(It.IsAny<string>(), true, false, false,
                    It.IsAny<IDictionary<string, object?>?>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Returns(async () => { await Task.Yield(); onDeclare?.Invoke(); return new QueueDeclareOk("q", 0, 0); });
            connection.Setup(c => c.CreateChannelAsync(It.IsAny<CreateChannelOptions?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(channel.Object);
            var factory = new Mock<IConnectionFactory>();
            factory.Setup(f => f.CreateConnectionAsync(It.IsAny<CancellationToken>())).ReturnsAsync(connection.Object);
            return new RabbitMqProducer(NullLogger<RabbitMqProducer>.Instance, config.Object, factory.Object);
        }

        [Test]
        public async Task Producer_WaitsForTheConfirm_AndDeclaresAMissingQueueAgain()
        {
            var connection = new Mock<IConnection>();
            connection.Setup(c => c.IsOpen).Returns(true);
            var declares = 0;
            var producer = Producer(connection, () => declares++);
            var channel = Mock.Get(await connection.Object.CreateChannelAsync());
            await producer.SendMessageAsync(new { });
            channel.Setup(c => c.BasicPublishAsync("", "main", true, It.IsAny<BasicProperties>(), It.IsAny<ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()))
                .Returns(async () => { await Task.Yield(); throw new RabbitMQ.Client.Exceptions.PublishException(1, true); });

            await Assert.ThrowsAsync<RabbitMQ.Client.Exceptions.PublishException>(() => producer.SendMessageAsync(new { }));
            channel.Reset();
            await producer.SendMessageAsync(new { });

            Assert.That(declares, Is.EqualTo(1), "the reset channel no longer counts");
            channel.Verify(c => c.QueueDeclareAsync("main", true, false, false, null, false, false, It.IsAny<CancellationToken>()), Times.Once);
            connection.Verify(c => c.CreateChannelAsync(It.Is<CreateChannelOptions?>(o =>
                o != null && o.PublisherConfirmationsEnabled && o.PublisherConfirmationTrackingEnabled), It.IsAny<CancellationToken>()), Times.Exactly(3));
        }

        [Test]
        public async Task Producer_DeclaresAgain_AfterAFailedDeclare()
        {
            var connection = new Mock<IConnection>();
            connection.Setup(c => c.IsOpen).Returns(true);
            var declares = 0;
            var producer = Producer(connection, () =>
            {
                if (++declares == 1)
                    throw new InvalidOperationException("declare failed");
            });

            await Assert.ThrowsAsync<InvalidOperationException>(() => producer.SendMessageAsync(new { }));
            await producer.SendMessageAsync(new { });
            await producer.SendMessageAsync(new { });

            Assert.That(declares, Is.EqualTo(2), "failed, declared again, then remembered");
        }

        [Test]
        public async Task Producer_SurvivesTheConnectionBeingReplacedWhileItIsChecked()
        {
            var connection = new Mock<IConnection>();
            var producer = Producer(connection);
            connection.Setup(c => c.IsOpen).Returns(true);
            await producer.SendMessageAsync(new { });

            // Another request finds the connection closed and clears the field right after this one saw it open
            var field = typeof(RabbitMqProducer).GetField("_connection",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            connection.Setup(c => c.IsOpen).Returns(() =>
            {
                field.SetValue(producer, null);
                return true;
            });

            await Assert.DoesNotThrowAsync(() => producer.SendMessageAsync(new { }));
        }

        /// <summary>Creates a group with 20 invitations, queued through <paramref name="send"/>; tried once and waited for by default.</summary>
        private async Task<(ActionResult Result, Mock<ILogger<GroupController>> Log)> InviteTwentyAsync(Func<EmailMessage, Task> send,
            GroupController.NotifyTimes? times = null, Microsoft.Extensions.Hosting.IHostApplicationLifetime? lifetime = null)
        {
            using var db = NewContext();
            var me = TestHelper.CreateTestUser("me@example.com", "Me");
            db.Add(me);
            await db.SaveChangesAsync();

            var producer = new Mock<IMessageProducer>();
            producer.Setup(p => p.SendMessageAsync(It.IsAny<EmailMessage>())).Returns(send);
            var log = new Mock<ILogger<GroupController>>();
            var controller = new GroupController(db, log.Object, producer.Object, null, lifetime,
                times ?? new(TimeSpan.FromMinutes(1), TimeSpan.Zero, TimeSpan.Zero));
            TestHelper.SetCaller(controller, me.UserId);

            var result = await controller.CreateGroup(new GroupDTO.CreateGroupRequest
            {
                GroupName = "Trip",
                UserEmails = Enumerable.Range(0, 20).Select(i => $"p{i}@example.com").ToList()
            });
            return (result, log);
        }

        private static List<string> Problems(Mock<ILogger<GroupController>> log) =>
            log.Invocations.ToList().Where(i => i.Method.Name == nameof(ILogger.Log) && (LogLevel)i.Arguments[0] >= LogLevel.Warning)
                .Select(i => $"{i.Arguments[0]}: {i.Arguments[2]}".Split(" UserIds")[0]).ToList();

        private static readonly GroupController.NotifyTimes Quick =
            new(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(20), TimeSpan.FromSeconds(20));

        private static async Task Until(Func<bool> done)
        {
            for (var i = 0; i < 500 && !done(); i++)
                await Task.Delay(10);
        }

        [Test]
        public async Task CreateGroup_BrokerHangs_AnswersAndQueuesTheRestLater()
        {
            var answers = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var sent = new System.Collections.Concurrent.ConcurrentBag<string>();
            var creating = InviteTwentyAsync(async m =>
            {
                await answers.Task;
                sent.Add(m.ToEmail);
            }, Quick);

            Assert.That(await Task.WhenAny(creating, Task.Delay(TimeSpan.FromSeconds(10))), Is.SameAs(creating), "does not wait for the broker");
            var (result, log) = await creating;
            Assert.That(result, Is.TypeOf<OkObjectResult>());
            Assert.That(sent, Is.Empty);
            answers.SetResult();
            await Until(() => sent.Count == 20);

            Assert.That(sent.Distinct().Count(), Is.EqualTo(20));
            Assert.That(Problems(log), Has.Count.EqualTo(1).And.Some.Contains("still waiting for the broker"));
        }

        [Test]
        public async Task CreateGroup_TriesAgain_OnlyWhatSurelyWasNotSent()
        {
            var tries = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
            var (_, log) = await InviteTwentyAsync(async m =>
            {
                await Task.Yield();
                var n = tries.AddOrUpdate(m.ToEmail, 1, (_, x) => x + 1);
                if (m.ToEmail == "p0@example.com")
                    throw new UnconfirmedMessageException(new OperationCanceledException());
                if (m.ToEmail == "p1@example.com" && n == 1)
                    throw new RabbitMQ.Client.Exceptions.BrokerUnreachableException(new Exception("down"));
            }, Quick with { Answer = TimeSpan.FromSeconds(20) });

            Assert.That(tries, Has.Count.EqualTo(20));
            Assert.That(tries.Where(t => t.Value > 1).Select(t => (t.Key, t.Value)), Is.EqualTo(new[] { ("p1@example.com", 2) }));
            Assert.That(Problems(log), Is.EqualTo(new[] { "Warning: The broker did not confirm 1 group emails; they may still arrive." }));
        }

        [Test]
        public async Task CreateGroup_StopsTryingWhenTheApiStops()
        {
            using var stop = new CancellationTokenSource();
            var lifetime = new Mock<Microsoft.Extensions.Hosting.IHostApplicationLifetime>();
            lifetime.Setup(l => l.ApplicationStopping).Returns(stop.Token);
            var (_, log) = await InviteTwentyAsync(_ => throw new RabbitMQ.Client.Exceptions.BrokerUnreachableException(new Exception("down")),
                Quick with { RetryEvery = TimeSpan.FromMinutes(1) }, lifetime.Object);
            Assert.That(Errors(log), Is.Zero);

            stop.Cancel();
            await Until(() => Errors(log) == 1);

            Assert.That(Problems(log).Last(), Is.EqualTo("Error: Failed to queue 20 group emails."));
        }

        [Test]
        public async Task Producer_TellsNotSentFromUnconfirmed()
        {
            var connection = new Mock<IConnection>();
            connection.Setup(c => c.IsOpen).Returns(true);
            var producer = Producer(connection);
            var channel = Mock.Get(await connection.Object.CreateChannelAsync());
            channel.Setup(c => c.BasicPublishAsync("", "main", true, It.IsAny<BasicProperties>(), It.IsAny<ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()))
                .Returns(async () => { await Task.Yield(); throw new OperationCanceledException(); });
            await Assert.ThrowsAsync<UnconfirmedMessageException>(() => producer.SendMessageAsync(new { }));

            connection.Setup(c => c.CreateChannelAsync(It.IsAny<CreateChannelOptions?>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException());
            await Assert.ThrowsAsync<RabbitMQ.Client.Exceptions.BrokerUnreachableException>(() => producer.SendMessageAsync(new { }));
        }

        private static int Errors(Mock<ILogger<GroupController>> log) =>
            log.Invocations.Count(i => i.Method.Name == nameof(ILogger.Log) && (LogLevel)i.Arguments[0] == LogLevel.Error);

        [Test]
        public async Task CreateGroup_QueuesInvitationsFiveAtATime_AndSurvivesABrokerError()
        {
            int running = 0, peak = 0, sent = 0;
            var gate = new object();
            var fiveRunning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            var (result, log) = await InviteTwentyAsync(async m =>
            {
                lock (gate)
                {
                    peak = Math.Max(peak, ++running);
                    if (running == 5)
                        fiveRunning.TrySetResult();
                }
                // Every send waits until five run at once. The timeout only ends the test if that never happens.
                await Task.WhenAny(fiveRunning.Task, Task.Delay(TimeSpan.FromSeconds(10)));
                fiveRunning.TrySetResult();
                lock (gate)
                {
                    running--;
                    sent++;
                }
                if (m.ToEmail == "p3@example.com")
                    throw new InvalidOperationException("broker error");
            });

            Assert.That(result, Is.TypeOf<OkObjectResult>());
            Assert.That(sent, Is.EqualTo(20), "one failure does not stop the others");
            Assert.That(peak, Is.EqualTo(5));
            Assert.That(Errors(log), Is.EqualTo(1));
        }

        [Test]
        public async Task CreateGroup_BrokerDown_StopsTryingAndLogsOneError()
        {
            var tries = 0;
            var (result, log) = await InviteTwentyAsync(_ =>
            {
                Interlocked.Increment(ref tries);
                throw new RabbitMQ.Client.Exceptions.BrokerUnreachableException(new Exception("down"));
            });

            Assert.That(result, Is.TypeOf<OkObjectResult>(), "the group is saved");
            Assert.That(tries, Is.InRange(1, 5), "only the sends already running are tried");
            Assert.That(Errors(log), Is.EqualTo(1));
            Assert.That(log.Invocations.Single(i => (LogLevel)i.Arguments[0] == LogLevel.Error).Arguments[2].ToString(),
                Does.Contain("20 group emails"));
        }

        [TestCase(403)]
        [TestCase(406)]
        public async Task CreateGroup_BrokerRefuses_IsNotTriedAgain(int code)
        {
            var tries = 0;
            var (_, log) = await InviteTwentyAsync(_ =>
            {
                Interlocked.Increment(ref tries);
                throw new RabbitMQ.Client.Exceptions.OperationInterruptedException(
                    new RabbitMQ.Client.Events.ShutdownEventArgs(RabbitMQ.Client.ShutdownInitiator.Peer, (ushort)code, "refused"));
            }, Quick with { Answer = TimeSpan.FromSeconds(10), RetryFor = TimeSpan.FromSeconds(1) });

            Assert.That(tries, Is.InRange(1, 5), "only the sends already running are tried");
            Assert.That(Problems(log), Is.EqualTo(new[] { "Error: Failed to queue 20 group emails." }));
        }

        [Test]
        public async Task CreateGroup_BrokerDown_IsNotHiddenByALaterErrorOfAnotherSend()
        {
            var sends = 0;
            var brokerDown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var (_, log) = await InviteTwentyAsync(async _ =>
            {
                if (Interlocked.Increment(ref sends) == 2)
                {
                    brokerDown.SetResult();
                    throw new RabbitMQ.Client.Exceptions.BrokerUnreachableException(new Exception("down"));
                }
                await brokerDown.Task;
                await Task.Delay(200);
                throw new TimeoutException();
            });

            var error = log.Invocations.Single(i => (LogLevel)i.Arguments[0] == LogLevel.Error);
            Assert.That(error.Arguments[3], Is.TypeOf<RabbitMQ.Client.Exceptions.BrokerUnreachableException>());
            Assert.That(sends, Is.InRange(2, 5), "only the sends already running are tried");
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
