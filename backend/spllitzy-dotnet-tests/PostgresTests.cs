using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens;
using Moq;
using Npgsql;
using splitzy_dotnet.Controllers;
using splitzy_dotnet.DTO;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Models;
using splitzy_dotnet.Services;
using splitzy_dotnet.Services.Interfaces;

namespace spllitzy_dotnet_tests
{
    /// <summary>
    /// #229: what the in-memory provider can't show: migrations, row locks, raw SQL, foreign keys, column grants and the
    /// real request pipeline. Needs SPLITZY_TEST_POSTGRES, a superuser's connection string; ignored without it. CI sets
    /// it. Each run uses a database of its own and drops it afterwards.
    /// </summary>
    [TestFixture, Category("Integration")]
    public partial class PostgresTests
    {
        private const string Variable = "SPLITZY_TEST_POSTGRES";
        private readonly string _name = "splitzy_test_" + Guid.NewGuid().ToString("N");
        private string _server = null!;
        private string _db = null!;
        private Mock<IMessageProducer> _producer = null!;

        [OneTimeSetUp]
        public async Task CreateDatabase()
        {
            _server = Environment.GetEnvironmentVariable(Variable) ?? "";
            if (_server.Length == 0)
                Assert.Ignore($"{Variable} is not set");

            await ExecuteAsync(_server, $"CREATE DATABASE {_name}");
            _db = new NpgsqlConnectionStringBuilder(_server) { Database = _name }.ConnectionString;
            await using var db = NewContext();
            await db.Database.MigrateAsync();
        }

        [OneTimeTearDown]
        public async Task DropDatabase()
        {
            if (_db == null)
                return;
            await using (var pooled = new NpgsqlConnection(_db))
                NpgsqlConnection.ClearPool(pooled);
            await ExecuteAsync(_server, $"DROP DATABASE {_name} WITH (FORCE)");
        }

        [SetUp]
        public void SetUp() => _producer = new Mock<IMessageProducer>();

        private SplitzyContext NewContext() => new(new DbContextOptionsBuilder<SplitzyContext>().UseNpgsql(_db).Options);

        private static async Task ExecuteAsync(string connectionString, string sql)
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }

        /// <summary>Runs the call that many times at once, each with a context of its own, like parallel requests.</summary>
        private async Task<IActionResult[]> AtOnce(int count, Func<SplitzyContext, int, Task<IActionResult>> call)
        {
            var contexts = Enumerable.Range(0, count).Select(_ => NewContext()).ToList();
            try
            {
                foreach (var db in contexts)
                    await db.Database.OpenConnectionAsync(); // first, so the race is about the queries, not about connecting
                return await Task.WhenAll(contexts.Select((db, i) => Task.Run(() => call(db, i))));
            }
            finally
            {
                foreach (var db in contexts)
                    await db.DisposeAsync();
            }
        }

        [Test]
        public async Task Signup_SameNewEmailAtOnce_CreatesOneAccount_AndTellsTheOthers()
        {
            var email = $"new-{Guid.NewGuid():N}@x.in";
            var config = Mock.Of<ISplitzyConfig>(c => c.App == new AppSettings { FrontendBaseUrl = "https://splitzy.test" });

            var results = await AtOnce(4, (db, _) => new AuthController(db, Mock.Of<IJWTService>(), NullLogger<AuthController>.Instance,
                    _producer.Object, config, new MemoryCache(new MemoryCacheOptions()))
                .Signup(new SignupRequestDTO { Name = "New", Email = email, Password = "secret123" }));

            Assert.That(results.Count(r => r is CreatedAtActionResult), Is.EqualTo(1));
            Assert.That(results.OfType<BadRequestObjectResult>().Select(r => ((ApiResponse<string>)r.Value!).Message),
                Is.EqualTo(Enumerable.Repeat("Email already exists", 3)));
            await using var check = NewContext();
            Assert.That(await check.Users.CountAsync(u => u.Email == email), Is.EqualTo(1));
        }

        /// <summary>Two registered users in a group, with zero balances.</summary>
        private async Task<(int Group, int Ann, int Bob)> SeedGroupAsync()
        {
            await using var db = NewContext();
            var ann = TestHelper.CreateTestUser($"ann-{Guid.NewGuid():N}@x.in", "Ann");
            var bob = TestHelper.CreateTestUser($"bob-{Guid.NewGuid():N}@x.in", "Bob");
            var group = new Group { Name = "Trip" };
            db.AddRange(ann, bob, group);
            await db.SaveChangesAsync();
            foreach (var user in new[] { ann, bob })
            {
                db.Add(new GroupMember { GroupId = group.GroupId, UserId = user.UserId });
                db.Add(new GroupBalance { GroupId = group.GroupId, UserId = user.UserId, NetBalance = 0 });
            }
            await db.SaveChangesAsync();
            return (group.GroupId, ann.UserId, bob.UserId);
        }

        private static ExpenseController Expenses(SplitzyContext db, int caller) => As(new ExpenseController(db), caller);

        private static T As<T>(T controller, int caller) where T : ControllerBase
        {
            TestHelper.SetCaller(controller, caller);
            return controller;
        }

        private static List<SplitDetailDto> Halves(decimal amount, params int[] users) =>
            [.. users.Select(u => new SplitDetailDto { UserId = u, Amount = amount / users.Length })];

        /// <summary>Ann pays, both share it equally: Bob owes half.</summary>
        private async Task<int> AddExpenseAsync(int group, int ann, int bob, decimal amount)
        {
            await using var db = NewContext();
            var result = await Expenses(db, ann).AddExpense(new CreateExpenseDto
            {
                GroupId = group, Name = "Dinner", Amount = amount, PaidByUserId = ann, SplitDetails = Halves(amount, ann, bob)
            });
            Assert.That(result, Is.InstanceOf<OkObjectResult>());
            return await db.Expenses.Where(e => e.GroupId == group).MaxAsync(e => e.ExpenseId);
        }

        private async Task<decimal> BalanceAsync(int group, int user)
        {
            await using var db = NewContext();
            return await db.GroupBalances.Where(b => b.GroupId == group && b.UserId == user).Select(b => b.NetBalance).SingleAsync();
        }

        // ---------- schema ----------

        [Test]
        public async Task Migrations_BuildAnEmptyDatabase_ThatMatchesTheModel()
        {
            await using var db = NewContext();
            Assert.That(await db.Database.GetPendingMigrationsAsync(), Is.Empty);
            Assert.That(db.Database.HasPendingModelChanges(), Is.False, "a model change without a migration");
        }

        [Test]
        public async Task DeleteExpense_KeepsTheActivityLog_WithoutTheExpense()
        {
            var (group, ann, bob) = await SeedGroupAsync();
            var expense = await AddExpenseAsync(group, ann, bob, 100);

            await using (var db = NewContext())
                Assert.That(await Expenses(db, bob).DeleteExpense(expense), Is.InstanceOf<OkObjectResult>());

            await using var check = NewContext();
            Assert.That(await check.ExpenseSplits.AnyAsync(s => s.ExpenseId == expense), Is.False);
            Assert.That(await check.ExpensePayers.AnyAsync(p => p.ExpenseId == expense), Is.False);
            var log = await check.ActivityLogs.Where(a => a.GroupId == group).OrderBy(a => a.Id).ToListAsync();
            Assert.That(log.Select(a => (a.ActionType, a.ExpenseId)), Is.EqualTo(new[] { ("AddExpense", (int?)null), ("DeleteExpense", null) }));
        }

        [Test]
        public async Task DeleteGroup_RemovesEverythingInIt_ButNotTheUsers()
        {
            var (group, ann, bob) = await SeedGroupAsync();
            await AddExpenseAsync(group, ann, bob, 100);
            await using (var db = NewContext())
                Assert.That(await As(new SettleupController(db), bob).SettleUp(Settlement(group, bob, ann, 50)), Is.InstanceOf<OkObjectResult>());

            await using (var db = NewContext())
                Assert.That(await Groups(db, ann).DeleteGroup(group), Is.InstanceOf<OkObjectResult>());

            await using var check = NewContext();
            Assert.That(await check.Groups.AnyAsync(g => g.GroupId == group), Is.False);
            Assert.That(await check.Expenses.AnyAsync(e => e.GroupId == group), Is.False);
            Assert.That(await check.Settlements.AnyAsync(s => s.GroupId == group), Is.False);
            Assert.That(await check.ActivityLogs.AnyAsync(a => a.GroupId == group), Is.False);
            Assert.That(await check.Users.CountAsync(u => u.UserId == ann || u.UserId == bob), Is.EqualTo(2));
        }

        [Test]
        public async Task DeleteGroup_OnlyByItsCreator_AndAnyMemberOfAnOlderGroup()
        {
            var (_, ann, bob) = await SeedGroupAsync();
            await using var db = NewContext();
            var bobsEmail = await db.Users.Where(u => u.UserId == bob).Select(u => u.Email).SingleAsync();
            await Groups(db, ann).CreateGroup(new GroupDTO.CreateGroupRequest { GroupName = "New", UserEmails = [bobsEmail] });
            var created = await db.Groups.SingleAsync(g => g.CreatedByUserId == ann);

            Assert.That(((ObjectResult)await Groups(db, bob).DeleteGroup(created.GroupId)).StatusCode, Is.EqualTo(403));
            Assert.That(await db.Groups.AnyAsync(g => g.GroupId == created.GroupId), Is.True);
            Assert.That(await Groups(db, ann).DeleteGroup(created.GroupId), Is.InstanceOf<OkObjectResult>());

            // As an API without the column writes it (an old pod during the deploy, or after a rollback)
            await ExecuteAsync(_db, "INSERT INTO groups (name) VALUES ('Older')");
            var older = await db.Groups.SingleAsync(g => g.Name == "Older");
            db.Add(new GroupMember { GroupId = older.GroupId, UserId = bob });
            await db.SaveChangesAsync();
            Assert.That(older.CreatedByUserId, Is.Null);
            Assert.That(await Groups(db, bob).DeleteGroup(older.GroupId), Is.InstanceOf<OkObjectResult>());
        }

        // ---------- locks and races ----------

        private GroupController Groups(SplitzyContext db, int caller) =>
            As(new GroupController(db, NullLogger<GroupController>.Instance, _producer.Object), caller);

        private static SettleUpDTO Settlement(int group, int from, int to, decimal amount) =>
            new() { GroupId = group, PaidByUserId = from, PaidToUserId = to, Amount = amount };

        [Test]
        public async Task InvitingTheSameNewPeopleAtOnce_CreatesEachOnce()
        {
            var (_, ann, _) = await SeedGroupAsync();
            var emails = Enumerable.Range(0, 5).Select(i => $"new{i}-{Guid.NewGuid():N}@x.in").ToList();

            var results = await AtOnce(8, async (db, i) => await Groups(db, ann).CreateGroup(new GroupDTO.CreateGroupRequest
            {
                GroupName = $"G{i}", UserEmails = i % 2 == 0 ? emails : [.. emails.AsEnumerable().Reverse()]
            }));

            Assert.That(results.Select(r => (r as ObjectResult)?.StatusCode), Is.All.InRange(200, 299));
            await using var check = NewContext();
            Assert.That(await check.Users.CountAsync(u => emails.Contains(u.Email)), Is.EqualTo(5));
        }

        [Test]
        public async Task InvitingTheSameNewPersonAtTheSameInstant_NeverFails()
        {
            // The race is between looking for the email and inserting it, so every insert first waits at this gate
            await ExecuteAsync(_db!, """
                CREATE FUNCTION invite_gate() RETURNS trigger LANGUAGE plpgsql AS
                $$ BEGIN PERFORM pg_advisory_xact_lock_shared(236); RETURN NEW; END $$;
                CREATE TRIGGER invite_gate BEFORE INSERT ON users FOR EACH ROW WHEN (NEW.email LIKE 'gate-%') EXECUTE FUNCTION invite_gate();
                """);
            try
            {
                var (_, ann, _) = await SeedGroupAsync();
                await using var gate = NewContext();
                await gate.Database.OpenConnectionAsync();
                for (var round = 0; round < 15; round++)
                {
                    var email = $"gate-{Guid.NewGuid():N}@x.in";
                    await gate.Database.ExecuteSqlRawAsync("SELECT pg_advisory_lock(236)");

                    var requests = AtOnce(8, async (db, i) => await Groups(db, ann).CreateGroup(
                        new GroupDTO.CreateGroupRequest { GroupName = $"G{i}", UserEmails = [email] }));
                    var deadline = DateTime.UtcNow.AddSeconds(20);
                    while (await gate.Database.SqlQueryRaw<int>(
                        "SELECT count(*)::int AS \"Value\" FROM pg_locks WHERE locktype = 'advisory' AND NOT granted").SingleAsync() < 8)
                    {
                        Assert.That(DateTime.UtcNow, Is.LessThan(deadline), "the requests never reached the gate");
                        await Task.Delay(5);
                    }
                    await gate.Database.ExecuteSqlRawAsync("SELECT pg_advisory_unlock(236)");

                    Assert.That((await requests).Select(r => (r as ObjectResult)?.StatusCode), Is.All.EqualTo(200), $"round {round}");
                    Assert.That(await gate.Users.CountAsync(u => u.Email == email), Is.EqualTo(1));
                }
            }
            finally
            {
                await ExecuteAsync(_db!, "DROP TRIGGER invite_gate ON users; DROP FUNCTION invite_gate();");
            }
        }

        [Test]
        public async Task InvitingSomeoneStoredInAnotherCase_AddsThatUser()
        {
            var (group, ann, _) = await SeedGroupAsync();
            var name = Guid.NewGuid().ToString("N");
            await using var db = NewContext();
            var carol = TestHelper.CreateTestUser($"Carol-{name}@X.in", "Carol"); // written by something other than the app
            db.Add(carol);
            await db.SaveChangesAsync();
            string[] emails = [$"carol-{name}@x.in", $"dave-{name}@x.in"];

            var added = await Groups(db, ann).AddUsersToGroup(group, new AddUsersToGroupRequest { UserEmails = [.. emails] });
            await using var other = NewContext();
            var created = await Groups(other, ann).CreateGroup(new GroupDTO.CreateGroupRequest { GroupName = "G", UserEmails = [.. emails] });

            Assert.That((added as ObjectResult)?.StatusCode, Is.EqualTo(200));
            Assert.That((created as ObjectResult)?.StatusCode, Is.EqualTo(200));
            await using var check = NewContext();
            Assert.That(await check.GroupMembers.CountAsync(m => m.UserId == carol.UserId), Is.EqualTo(2));
            Assert.That(await check.Users.CountAsync(u => u.Email.ToLower().Contains(name)), Is.EqualTo(2));
        }

        [Test]
        public async Task SettlingTheSameDebtAtOnce_SettlesItOnce()
        {
            var (group, ann, bob) = await SeedGroupAsync();
            await AddExpenseAsync(group, ann, bob, 100);

            var results = await AtOnce(8, (db, _) => As(new SettleupController(db), bob).SettleUp(Settlement(group, bob, ann, 50)));

            Assert.That(results.Count(r => r is OkObjectResult), Is.EqualTo(1));
            Assert.That(results.Count(r => r is BadRequestObjectResult), Is.EqualTo(7));
            Assert.That((await BalanceAsync(group, ann), await BalanceAsync(group, bob)), Is.EqualTo((0m, 0m)));
        }

        [Test]
        public async Task ChangingAnExpenseAtOnce_LeavesBalancesThatMatchIt()
        {
            var (group, ann, bob) = await SeedGroupAsync();
            var expense = await AddExpenseAsync(group, ann, bob, 100);

            var results = await AtOnce(8, (db, i) => Expenses(db, ann).UpdateExpense(new UpdateExpenseDto
            {
                ExpenseId = expense, GroupId = group, Name = "Dinner", Amount = 200 + 20 * i, PaidByUserId = ann,
                SplitDetails = Halves(200 + 20 * i, ann, bob)
            }));

            Assert.That(results, Is.All.InstanceOf<OkObjectResult>());
            await using var check = NewContext();
            var amount = await check.Expenses.Where(e => e.ExpenseId == expense).Select(e => e.Amount).SingleAsync();
            Assert.That((await BalanceAsync(group, ann), await BalanceAsync(group, bob)), Is.EqualTo((amount / 2, -amount / 2)));
            Assert.That(await check.ExpenseSplits.Where(s => s.ExpenseId == expense).SumAsync(s => s.OwedAmount), Is.EqualTo(amount));
        }

        [TestCase(false, TestName = "RemindingTheSamePersonAtOnce_SendsOneEmail_FirstReminder")]
        [TestCase(true, TestName = "RemindingTheSamePersonAtOnce_SendsOneEmail_CooldownOver")]
        public async Task RemindingTheSamePersonAtOnce_SendsOneEmail(bool remindedBefore)
        {
            var (group, ann, bob) = await SeedGroupAsync();
            await AddExpenseAsync(group, ann, bob, 100);
            if (remindedBefore)
            {
                await using var db = NewContext();
                db.Add(new IdempotencyKey { UserId = ann, Key = $" reminder:{bob}", RequestHash = "", CreatedAt = DateTime.UtcNow.AddHours(-25) });
                await db.SaveChangesAsync();
            }

            var results = await AtOnce(8, (db, _) =>
                As(new DashboardController(db, _producer.Object, NullLogger<DashboardController>.Instance), ann)
                    .SendReminder(new ReminderRequestForPayment { OwedUserId = bob, OwedToUserId = ann, Amount = 50 }));

            Assert.That(results.Count(r => r is OkObjectResult), Is.EqualTo(1));
            _producer.Verify(p => p.SendMessageAsync(It.IsAny<EmailMessage>()), Times.Once);
        }

        // ---------- invite links, joining and leaving (#236) ----------

        private static GroupMembershipController Membership(SplitzyContext db, int caller) =>
            As(new GroupMembershipController(db, NullLogger<GroupMembershipController>.Instance, GroupMembershipTests.Config()), caller);

        private async Task<string> InviteAsync(int group, int member)
        {
            await using var db = NewContext();
            return Token(await Membership(db, member).GetInviteLink(group));
        }

        private static string Token(IActionResult link) =>
            JsonSerializer.SerializeToElement(((OkObjectResult)link).Value).GetProperty("Token").GetString()!;

        private async Task<List<int>> AddUsersAsync(int count)
        {
            await using var db = NewContext();
            var users = Enumerable.Range(0, count).Select(i => TestHelper.CreateTestUser($"u{i}-{Guid.NewGuid():N}@x.in", $"U{i}")).ToList();
            db.AddRange(users);
            await db.SaveChangesAsync();
            return [.. users.Select(u => u.UserId)];
        }

        private static int? Status(IActionResult result) => (result as ObjectResult)?.StatusCode;

        [Test]
        public async Task JoiningAtOnce_NeverGoesPastTheLimit()
        {
            var (group, ann, _) = await SeedGroupAsync();
            var token = await InviteAsync(group, ann);
            var filling = await AddUsersAsync(Group.MaxMembers - 4); // with Ann and Bob: two places left
            await using (var db = NewContext())
            {
                db.AddRange(filling.Select(u => new GroupMember { GroupId = group, UserId = u }));
                await db.SaveChangesAsync();
            }
            var joining = await AddUsersAsync(8);

            var results = await AtOnce(8, (db, i) => Membership(db, joining[i]).JoinGroup(new InviteTokenRequest { Token = token }));

            Assert.That(results.Count(r => r is OkObjectResult), Is.EqualTo(2));
            Assert.That(results.Count(r => Status(r) == 409), Is.EqualTo(6));
            await using var check = NewContext();
            Assert.That(await check.GroupMembers.CountAsync(gm => gm.GroupId == group), Is.EqualTo(Group.MaxMembers));
            Assert.That(await check.GroupInviteLinks.Where(l => l.GroupId == group).Select(l => l.UseCount).SingleAsync(), Is.EqualTo(2));
        }

        [Test]
        public async Task JoiningAtOnce_NeverUsesALinkTooOften()
        {
            var (group, ann, _) = await SeedGroupAsync();
            var token = await InviteAsync(group, ann);
            await using (var db = NewContext())
                await db.GroupInviteLinks.Where(l => l.GroupId == group).ExecuteUpdateAsync(l => l.SetProperty(x => x.MaxUses, 3));
            var joining = await AddUsersAsync(8);

            var results = await AtOnce(8, (db, i) => Membership(db, joining[i]).JoinGroup(new InviteTokenRequest { Token = token }));

            Assert.That((results.Count(r => r is OkObjectResult), results.Count(r => Status(r) == 410)), Is.EqualTo((3, 5)));
        }

        [Test]
        public async Task TheSamePersonJoiningAtOnce_IsAddedOnce()
        {
            var (group, ann, _) = await SeedGroupAsync();
            var token = await InviteAsync(group, ann);
            var cara = (await AddUsersAsync(1))[0];

            var results = await AtOnce(8, (db, _) => Membership(db, cara).JoinGroup(new InviteTokenRequest { Token = token }));

            Assert.That(results, Is.All.InstanceOf<OkObjectResult>());
            await using var check = NewContext();
            Assert.That(await check.GroupMembers.CountAsync(gm => gm.GroupId == group && gm.UserId == cara), Is.EqualTo(1));
            Assert.That(await check.ActivityLogs.CountAsync(a => a.GroupId == group), Is.EqualTo(1));
        }

        [Test]
        public async Task AskingForTheFirstLinkAtOnce_CreatesOne()
        {
            var (group, ann, bob) = await SeedGroupAsync();

            var results = await AtOnce(8, (db, i) => Membership(db, i % 2 == 0 ? ann : bob).GetInviteLink(group));

            Assert.That(results.Select(Token).Distinct().Count(), Is.EqualTo(1));
            await using var check = NewContext();
            Assert.That(await check.GroupInviteLinks.CountAsync(l => l.GroupId == group), Is.EqualTo(1));
        }

        [Test]
        public async Task AskingForAnExpiredLinkAtOnce_GivesEveryoneTheSameNewOne()
        {
            var (group, ann, bob) = await SeedGroupAsync();
            var old = await InviteAsync(group, ann);
            await using (var db = NewContext())
                await db.GroupInviteLinks.Where(l => l.GroupId == group).ExecuteUpdateAsync(l => l.SetProperty(x => x.ExpiresAt, DateTime.UtcNow.AddMinutes(-1)));

            var results = await AtOnce(8, (db, i) => Membership(db, i % 2 == 0 ? ann : bob).GetInviteLink(group));

            Assert.That(results.Select(Token).Distinct().Single(), Is.Not.EqualTo(old).And.EqualTo(await InviteAsync(group, bob)));
            await using var check = NewContext();
            var expires = JsonSerializer.SerializeToElement(((OkObjectResult)await Membership(check, bob).GetInviteLink(group)).Value).GetProperty("ExpiresAt").GetDateTime();
            Assert.That(expires, Is.EqualTo(DateTime.UtcNow.AddDays(7)).Within(TimeSpan.FromMinutes(1)));
            Assert.That(expires.Kind, Is.EqualTo(DateTimeKind.Utc), "clients read it as UTC");
        }

        [Test]
        public async Task ResettingAtOnce_LeavesOneWorkingLink()
        {
            var (group, ann, _) = await SeedGroupAsync();

            var results = await AtOnce(8, (db, _) => Membership(db, ann).ResetInviteLink(group));

            Assert.That(results, Is.All.InstanceOf<OkObjectResult>());
            await using var check = NewContext();
            Assert.That(await check.GroupInviteLinks.CountAsync(l => l.GroupId == group && l.DisabledAt == null), Is.EqualTo(1));
        }

        [Test]
        public async Task JoiningAndLeavingAtOnce_KeepsMembersAndBalancesInStep()
        {
            var (group, ann, bob) = await SeedGroupAsync();
            var token = await InviteAsync(group, ann);

            var results = await AtOnce(12, (db, i) => i % 2 == 0
                ? Membership(db, bob).LeaveGroup(group)
                : Membership(db, bob).JoinGroup(new InviteTokenRequest { Token = token }));

            Assert.That(results.Select(r => Status(r) ?? 200), Is.All.AnyOf(200, 403));
            await using var check = NewContext();
            Assert.That(await check.GroupBalances.Where(b => b.GroupId == group).Select(b => b.UserId).Order().ToListAsync(),
                Is.EqualTo(await check.GroupMembers.Where(gm => gm.GroupId == group).Select(gm => gm.UserId).Order().ToListAsync()));
        }

        /// <summary>
        /// Starts the call while another transaction holds the group's lock, makes the change in that transaction once the
        /// call waits for the lock, commits, and returns the call's answer.
        /// </summary>
        private Task<IActionResult> WhileWaitingForTheGroup(int group, string change, Func<SplitzyContext, Task<IActionResult>> call) =>
            WhileWaitingFor($"SELECT 1 FROM groups WHERE group_id = {group} FOR NO KEY UPDATE", change, call);

        private async Task<IActionResult> WhileWaitingFor(string rowLock, string change, Func<SplitzyContext, Task<IActionResult>> call)
        {
            await using var holder = new NpgsqlConnection(_db);
            await holder.OpenAsync();
            await using var tx = await holder.BeginTransactionAsync();
            await RunAsync(holder, rowLock);

            await using var db = NewContext();
            var running = Task.Run(() => call(db));
            for (var waited = 0; await RunAsync(holder, "SELECT count(*) FROM pg_locks WHERE NOT granted AND pg_backend_pid() = ANY(pg_blocking_pids(pid))") is 0L; waited++)
            {
                if (running.IsCompleted)
                {
                    await running; // its own error, if it failed
                    Assert.Fail("the call finished without waiting for the lock");
                }
                Assert.That(waited, Is.LessThan(200), "the call never waited for the lock");
                await Task.Delay(50);
            }

            await RunAsync(holder, change);
            await tx.CommitAsync();
            return await running;

            static async Task<object?> RunAsync(NpgsqlConnection connection, string sql)
            {
                await using var command = new NpgsqlCommand(sql, connection);
                return await command.ExecuteScalarAsync();
            }
        }

        [Test]
        public async Task Outsiders_AreRefused_WithoutWaitingForTheGroupLock()
        {
            var (group, ann, bob) = await SeedGroupAsync();
            var cara = (await AddUsersAsync(1))[0];
            var expense = TestHelper.CreateTestExpense(group, ann);
            var payment = TestHelper.CreateTestSettlement(group, bob, ann, 50);
            await using (var seed = NewContext())
            {
                seed.AddRange(expense, payment);
                await seed.SaveChangesAsync();
            }
            await using var holder = NewContext();
            await using var tx = await holder.Database.BeginTransactionAsync();
            await holder.LockGroupAsync(group);

            var calls = new Dictionary<string, Func<SplitzyContext, Task<IActionResult>>>
            {
                ["get link"] = db => Membership(db, cara).GetInviteLink(group),
                ["reset link"] = db => Membership(db, cara).ResetInviteLink(group),
                ["disable link"] = db => Membership(db, cara).DisableInviteLink(group),
                ["leave"] = db => Membership(db, cara).LeaveGroup(group),
                ["remove"] = db => Membership(db, cara).RemoveMember(group, bob),
                ["rename"] = db => Membership(db, cara).RenameGroup(group, new() { GroupName = "Mine" }),
                ["add expense"] = db => Expenses(db, cara).AddExpense(new CreateExpenseDto
                {
                    GroupId = group, Name = "Dinner", Amount = 100, PaidByUserId = ann, SplitDetails = Halves(100, ann, bob)
                }),
                ["update expense"] = db => Expenses(db, cara).UpdateExpense(new UpdateExpenseDto
                {
                    ExpenseId = expense.ExpenseId, GroupId = group, Name = "Dinner", Amount = 100, PaidByUserId = ann, SplitDetails = Halves(100, ann, bob)
                }),
                ["delete expense"] = db => Expenses(db, cara).DeleteExpense(expense.ExpenseId),
                ["settle up"] = db => As(new SettleupController(db), cara).SettleUp(Settlement(group, bob, ann, 50)),
                ["undo settle up"] = db => Settle(db, cara).UndoSettleUp(payment.Id),
                ["delete group"] = db => Groups(db, cara).DeleteGroup(group)
            };
            foreach (var (name, call) in calls)
            {
                await using var db = NewContext();
                db.Database.SetCommandTimeout(3); // a call that waits for the lock fails instead of hanging
                IActionResult? result = null;
                await Assert.ThatAsync(async () => result = await call(db), Throws.Nothing, name);
                Assert.That(result is ForbidResult || Status(result!) == 403, Is.True, name);
            }
        }

        [TestCase("login", "{\"email\":\"ann@x.in\"}", "Password")]
        [TestCase("signup", "{\"name\":\"Ann\",\"email\":\"ann@x.in\",\"password\":\"short\"}", "Password")]
        [TestCase("verify", "{\"token\":\"x\",\"newPassword\":\"short\"}", "NewPassword")]
        public async Task InvalidInput_IsRefusedBeforeTheAction(string path, string body, string field)
        {
            await using var factory = Api();
            using var client = Client(factory);

            using var response = await client.PostAsync($"/api/Auth/{path}", new StringContent(body, Encoding.UTF8, "application/json"));
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>();

            Assert.That((int)response.StatusCode, Is.EqualTo(400));
            Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/json"));
            Assert.That(problem.GetProperty("title").GetString(), Is.EqualTo("One or more validation errors occurred."));
            Assert.That(problem.GetProperty("errors").EnumerateObject().Select(e => e.Name), Is.EqualTo(new[] { field }));
        }

        [Test]
        public async Task GroupPage_LooksUpEveryoneWhoLeft_InOneQuery()
        {
            var (group, ann, bob) = await SeedGroupAsync();
            var (cara, dev) = (await AddUsersAsync(2)) is [var c, var d] ? (c, d) : default;
            await using (var seed = NewContext())
            {
                seed.Add(TestHelper.CreateTestExpense(group, cara));
                seed.Add(TestHelper.CreateTestSettlement(group, bob, dev, 10));
                await seed.SaveChangesAsync();
            }
            var nameQueries = 0;
            await using var db = new SplitzyContext(new DbContextOptionsBuilder<SplitzyContext>().UseNpgsql(_db)
                .LogTo(sql => nameQueries += sql.Contains("FROM users") ? 1 : 0, [Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.CommandExecuted]).Options);

            var page = JsonSerializer.SerializeToElement(((OkObjectResult)await Groups(db, ann).GetGroupOverview(group)).Value);

            Assert.That((page.GetProperty("Expenses")[0].GetProperty("PaidBy").GetString(), page.GetProperty("Settlements")[0].GetProperty("PaidToName").GetString()),
                Is.EqualTo(("U0", "U1")));
            Assert.That(nameQueries, Is.EqualTo(2), "members, and everyone else");
        }

        [Test]
        public async Task GroupSummary_LoadsOnlyWhatItShows()
        {
            var (group, ann, bob) = await SeedGroupAsync();
            var gone = (await AddUsersAsync(1))[0];
            await using (var seed = NewContext())
            {
                var shared = TestHelper.CreateTestExpense(group, bob, 90, "Dinner");
                shared.Payers.First().PaidAmount = 50;
                shared.Payers.Add(new ExpensePayer { UserId = ann, PaidAmount = 40 });
                seed.Add(shared);
                await seed.SaveChangesAsync();
                seed.Add(TestHelper.CreateTestExpense(group, gone, 12.5m, "Taxi"));
                var settlement = TestHelper.CreateTestSettlement(group, bob, gone, 10);
                settlement.CreatedAt = new DateTime(2026, 1, 2, 3, 4, 5);
                seed.Add(settlement);
                await seed.SaveChangesAsync();
            }
            var queries = new List<string>();
            await using var db = new SplitzyContext(new DbContextOptionsBuilder<SplitzyContext>().UseNpgsql(_db)
                .LogTo(queries.Add, [Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.CommandExecuted]).Options);

            var summary = ((OkObjectResult)(await Groups(db, ann).GetGroupSummary(group)).Result!).Value;

            Assert.That(JsonSerializer.Serialize(summary), Is.EqualTo(
                $$"""{"GroupId":{{group}},"GroupName":"Trip","TotalMembers":2,"Usernames":["Ann","Bob"]""" +
                ""","Expenses":[{"PaidBy":"Bob","PayerCount":2,"Name":"Dinner","Amount":90.00},{"PaidBy":"U0","PayerCount":1,"Name":"Taxi","Amount":12.50}]""" +
                ""","Settlements":[{"PaidBy":"Bob","PaidTo":"U0","Amount":10.00,"CreatedAt":"2026-01-02T03:04:05"}]}"""));
            Assert.That(queries, Is.Not.Empty);
            Assert.That(string.Join('\n', queries), Does.Not.Contain("password_hash").And.Not.Contain("email").And.Not.Contain("split_per"));
        }

        [Test]
        public async Task GroupSummary_OfAnotherGroup_IsRefusedWithoutReadingIt()
        {
            var (group, _, _) = await SeedGroupAsync();
            var outsider = (await AddUsersAsync(1))[0];
            var queries = new List<string>();
            await using var db = new SplitzyContext(new DbContextOptionsBuilder<SplitzyContext>().UseNpgsql(_db)
                .LogTo(queries.Add, [Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.CommandExecuted]).Options);

            Assert.That((await Groups(db, outsider).GetGroupSummary(group)).Result, Is.TypeOf<ForbidResult>());
            Assert.That(queries, Has.Count.EqualTo(2), "membership, and whether the group exists");
            Assert.That(string.Join('\n', queries), Does.Not.Contain("expenses").And.Not.Contain("settlements"));
        }

        [Test]
        public async Task GroupSummary_IsOneSnapshot()
        {
            var (group, ann, bob) = await SeedGroupAsync();
            var write = new AfterFirstQuery(() => AddExpenseAsync(group, ann, bob, 100));
            await using var db = new SplitzyContext(new DbContextOptionsBuilder<SplitzyContext>().UseNpgsql(_db).AddInterceptors(write).Options);

            var summary = (GroupDTO.GroupSummaryDTO)((OkObjectResult)(await Groups(db, ann).GetGroupSummary(group)).Result!).Value!;

            Assert.That(write.Done, Is.True);
            Assert.That(summary.Expenses, Is.Empty, "added after the first query");
        }

        /// <summary>Runs a write of another request right after the context's first query.</summary>
        private sealed class AfterFirstQuery(Func<Task> write) : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
        {
            public bool Done { get; private set; }

            public override async ValueTask<System.Data.Common.DbDataReader> ReaderExecutedAsync(System.Data.Common.DbCommand command,
                Microsoft.EntityFrameworkCore.Diagnostics.CommandExecutedEventData eventData, System.Data.Common.DbDataReader result, CancellationToken cancellationToken = default)
            {
                if (!Done)
                {
                    Done = true;
                    await write();
                }
                return result;
            }
        }

        [TestCase("use_count = -1", "group_invite_links_use_count_not_negative")]
        [TestCase("max_uses = 0", "group_invite_links_max_uses_positive")]
        public async Task InviteLinks_RejectImpossibleLimits(string change, string constraint)
        {
            var (group, ann, _) = await SeedGroupAsync();
            await InviteAsync(group, ann);
            await Assert.ThatAsync(() => ExecuteAsync(_db, $"UPDATE group_invite_links SET {change} WHERE group_id = {group}"),
                Throws.TypeOf<PostgresException>().With.Property("ConstraintName").EqualTo(constraint));
        }

        [Test]
        public async Task ExpenseThatWaitsWhileItsMemberLeaves_IsRefused()
        {
            var (group, ann, bob) = await SeedGroupAsync();

            var result = await WhileWaitingForTheGroup(group,
                $"DELETE FROM group_members WHERE group_id = {group} AND user_id = {bob}; DELETE FROM group_balances WHERE group_id = {group} AND user_id = {bob}",
                db => Expenses(db, ann).AddExpense(new CreateExpenseDto
                {
                    GroupId = group, Name = "Dinner", Amount = 100, PaidByUserId = ann, SplitDetails = Halves(100, ann, bob)
                }));

            Assert.That((result as BadRequestObjectResult)?.Value, Is.EqualTo("All split users must be group members"));
            await using var check = NewContext();
            Assert.That(await check.Expenses.AnyAsync(e => e.GroupId == group), Is.False);
        }

        [Test]
        public async Task AddingPeopleThatWaitsWhileTheCallerIsRemoved_IsRefused()
        {
            var (group, _, bob) = await SeedGroupAsync();
            var email = $"friend-{Guid.NewGuid():N}@x.in";

            var result = await WhileWaitingForTheGroup(group, $"DELETE FROM group_members WHERE group_id = {group} AND user_id = {bob}",
                db => Groups(db, bob).AddUsersToGroup(group, new AddUsersToGroupRequest { UserEmails = [email] }).ContinueWith(t => (IActionResult)t.Result));

            Assert.That(result, Is.InstanceOf<ForbidResult>());
            await using var check = NewContext();
            Assert.That(await check.Users.AnyAsync(u => u.Email == email), Is.False);
        }

        [Test]
        public async Task LeavingThatWaitsWhileAnExpenseIsAdded_IsRefused()
        {
            var (group, _, bob) = await SeedGroupAsync();

            var result = await WhileWaitingForTheGroup(group,
                $"UPDATE group_balances SET net_balance = -50 WHERE group_id = {group} AND user_id = {bob}",
                db => Membership(db, bob).LeaveGroup(group));

            Assert.That(Status(result), Is.EqualTo(409));
            await using var check = NewContext();
            Assert.That(await check.GroupMembers.AnyAsync(gm => gm.GroupId == group && gm.UserId == bob), Is.True);
        }

        [Test]
        public async Task JoiningThatWaitsWhileTheLinkIsReset_IsRefused()
        {
            var (group, ann, _) = await SeedGroupAsync();
            var token = await InviteAsync(group, ann);
            var cara = (await AddUsersAsync(1))[0];

            var result = await WhileWaitingForTheGroup(group, $"UPDATE group_invite_links SET disabled_at = now() WHERE group_id = {group}",
                db => Membership(db, cara).JoinGroup(new InviteTokenRequest { Token = token }));

            Assert.That(Status(result), Is.EqualTo(404));
        }

        [Test]
        public async Task InviteLinksMigration_AddsATable_AndKeepsTheData()
        {
            var name = _name + "_old";
            await ExecuteAsync(_server, $"CREATE DATABASE {name}");
            var connection = new NpgsqlConnectionStringBuilder(_server) { Database = name, Pooling = false }.ConnectionString;
            try
            {
                await using var db = new SplitzyContext(new DbContextOptionsBuilder<SplitzyContext>().UseNpgsql(connection).Options);
                await db.Database.MigrateAsync("AddGroupCreator");
                await ExecuteAsync(connection, """
                    INSERT INTO users (name, email, is_registered, is_email_verified) VALUES ('Ann', 'ann@x.in', true, true);
                    INSERT INTO groups (name) VALUES ('Older');
                    INSERT INTO group_members (group_id, user_id) SELECT group_id, user_id FROM groups, users;
                    INSERT INTO group_balances (group_id, user_id, net_balance) SELECT group_id, user_id, 12.5 FROM groups, users;
                    """);

                await db.Database.MigrateAsync();

                Assert.That(await db.GroupBalances.Select(b => b.NetBalance).SingleAsync(), Is.EqualTo(12.5m));
                var (group, ann) = (await db.Groups.SingleAsync(), await db.Users.SingleAsync());
                Assert.That(await Membership(db, ann.UserId).GetInviteLink(group.GroupId), Is.InstanceOf<OkObjectResult>());
                Assert.That(await db.GroupInviteLinks.CountAsync(), Is.EqualTo(1));
            }
            finally
            {
                await ExecuteAsync(_server, $"DROP DATABASE {name} WITH (FORCE)");
            }
        }

        [Test]
        public async Task DeletingAGroup_DeletesItsLinks_AndDeletingAUserKeepsThem()
        {
            var (group, ann, _) = await SeedGroupAsync();
            await InviteAsync(group, ann);
            var creator = (await AddUsersAsync(1))[0];
            await using var db = NewContext();
            await db.GroupInviteLinks.Where(l => l.GroupId == group).ExecuteUpdateAsync(l => l.SetProperty(x => x.CreatedByUserId, creator));

            await db.Users.Where(u => u.UserId == creator).ExecuteDeleteAsync();
            Assert.That(await db.GroupInviteLinks.Where(l => l.GroupId == group).Select(l => l.CreatedByUserId).SingleAsync(), Is.Null);

            await Groups(db, ann).DeleteGroup(group);
            Assert.That(await db.GroupInviteLinks.AnyAsync(l => l.GroupId == group), Is.False);
        }

        [Test]
        public async Task MembershipEndpoints_ThroughTheRealPipeline()
        {
            await using var factory = Api();
            using var client = Client(factory);
            var (group, ann, bob) = await SeedGroupAsync();
            await using (var db = NewContext())
                await db.Groups.Where(g => g.GroupId == group).ExecuteUpdateAsync(g => g.SetProperty(x => x.CreatedByUserId, ann));

            async Task<(HttpStatusCode Status, string Body)> Send(HttpMethod method, string path, int? caller, object? body = null)
            {
                using var request = new HttpRequestMessage(method, "/api/Group/" + path) { Content = body == null ? null : JsonContent.Create(body) };
                if (caller is int id)
                    request.Headers.Authorization = new("Bearer", AccessToken(id, DateTime.UtcNow));
                using var response = await client.SendAsync(request);
                return (response.StatusCode, await response.Content.ReadAsStringAsync());
            }

            foreach (var (method, path) in new[]
            {
                (HttpMethod.Post, $"{group}/invite-link"), (HttpMethod.Post, $"{group}/invite-link/reset"), (HttpMethod.Delete, $"{group}/invite-link"),
                (HttpMethod.Post, "join/preview"), (HttpMethod.Post, "join"), (HttpMethod.Post, $"{group}/leave"), (HttpMethod.Delete, $"{group}/members/{bob}")
            })
                Assert.That((await Send(method, path, null, new { token = "x" })).Status, Is.EqualTo(HttpStatusCode.Unauthorized), path);

            var cara = (await AddUsersAsync(1))[0];
            var link = JsonDocument.Parse((await Send(HttpMethod.Post, $"{group}/invite-link", bob)).Body).RootElement;
            var token = link.GetProperty("token").GetString();
            Assert.That(link.GetProperty("url").GetString(), Is.EqualTo($"http://localhost:4200/join/{token}"));
            Assert.That((await Send(HttpMethod.Post, "join", cara, new { })).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await Send(HttpMethod.Post, "join", cara, new { token = "https://splitzy.test/x" })).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await Send(HttpMethod.Post, "join/preview", cara, new { token })).Body, Does.Contain("\"memberCount\":2"));
            Assert.That((await Send(HttpMethod.Post, "join", cara, new { token })).Body, Does.Contain($"\"groupId\":{group}"));

            Assert.That((await Send(HttpMethod.Get, $"GetGroupOverview/{group}", cara)).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await Send(HttpMethod.Delete, $"{group}/members/{cara}", ann)).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await Send(HttpMethod.Get, $"GetGroupOverview/{group}", cara)).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await Send(HttpMethod.Post, $"{group}/leave", bob)).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await Send(HttpMethod.Post, $"{group}/leave", ann)).Body, Does.Contain("LAST_MEMBER"));
        }

        // ---------- the watchdog's database role ----------

        /// <summary>The role gets exactly the GRANTs of the runbook, so a query that needs another column fails here.</summary>
        [Test]
        public async Task Watchdog_ReadsItsRecipients_WithTheGrantsOfTheRunbook_AndNothingElse()
        {
            var role = "wd_" + Guid.NewGuid().ToString("N");
            var grants = System.Text.RegularExpressions.Regex.Matches(await File.ReadAllTextAsync(Runbook()), @"^GRANT [^;]*;", System.Text.RegularExpressions.RegexOptions.Multiline)
                .Select(m => m.Value.Replace("ON DATABASE splitzy ", $"ON DATABASE {_name} ").Replace("TO splitzy_watchdog", $"TO {role}")).ToList();
            Assert.That(grants, Is.Not.Empty, "no GRANT lines found in deploy/k8s/README.md");
            await ExecuteAsync(_db, $"CREATE ROLE {role} LOGIN PASSWORD 'test'; {string.Concat(grants)}");
            var state = Path.Combine(Path.GetTempPath(), role, "watchdog.json");
            try
            {
                var email = $"verified-{Guid.NewGuid():N}@x.in";
                await using (var admin = NewContext())
                {
                    admin.Users.Add(new User { Email = email, Name = "N", IsRegistered = true, IsEmailVerified = true });
                    await admin.SaveChangesAsync();
                }

                var login = new NpgsqlConnectionStringBuilder(_db) { Username = role, Password = "test", Pooling = false }.ConnectionString;
                await using var db = new SplitzyContext(new DbContextOptionsBuilder<SplitzyContext>().UseNpgsql(login).Options);
                var store = new WatchdogStateFile(state, NullLogger.Instance);
                await new WatchdogRunner(_ => Task.FromResult(true), db, Mock.Of<IEmailService>(), store, new WatchdogOptions(), NullLogger.Instance)
                    .RunOnceAsync(DateTime.UtcNow);

                Assert.That(store.Load().Recipients, Does.Contain(email));
                await Assert.ThatAsync(() => ExecuteAsync(login, "SELECT password_hash FROM users"),
                    Throws.TypeOf<PostgresException>().With.Property("SqlState").EqualTo(PostgresErrorCodes.InsufficientPrivilege));
            }
            finally
            {
                await ExecuteAsync(_db, $"DROP OWNED BY {role}; DROP ROLE {role}");
                if (Directory.Exists(Path.GetDirectoryName(state)))
                    Directory.Delete(Path.GetDirectoryName(state)!, true);
            }
        }

        private static string Runbook()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
                if (Path.Combine(dir.FullName, "deploy", "k8s", "README.md") is var file && File.Exists(file))
                    return file;
            throw new FileNotFoundException("deploy/k8s/README.md");
        }

        // ---------- the real pipeline ----------

        private static readonly string JwtKey = new('a', 40);

        private WebApplicationFactory<Program> Api(IMemoryCache? cache = null) =>
            new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
            {
                host.UseEnvironment("Testing");
                host.UseSetting("Postgres:ConnectionString", _db);
                host.UseSetting("App:FrontendBaseUrl", "http://localhost:4200");
                host.UseSetting("Jwt:Key", JwtKey);
                host.UseSetting("OtpJwt:Key", new string('b', 40));
                host.ConfigureTestServices(services =>
                {
                    services.RemoveAll<IHostedService>(); // no RabbitMQ here
                    services.Replace(ServiceDescriptor.Singleton(_producer.Object));
                    if (cache != null)
                        services.Replace(ServiceDescriptor.Singleton(cache));
                });
            });

        private static HttpClient Client(WebApplicationFactory<Program> factory) =>
            factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") }); // Secure cookies

        /// <summary>An access token as JWTService makes them (issuer and audience of appsettings.json), issued at any time.</summary>
        private static string AccessToken(int userId, DateTime issuedAt) =>
            new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken("splitzy", "splitzy-users",
                [
                    new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
                    new Claim("iat", new DateTimeOffset(issuedAt).ToUnixTimeSeconds().ToString(), ClaimValueTypes.Integer64)
                ],
                expires: DateTime.UtcNow.AddMinutes(30),
                signingCredentials: new(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtKey)), SecurityAlgorithms.HmacSha256)));

        private static async Task<HttpStatusCode> Dashboard(HttpClient client, string? token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/Dashboard/dashboard");
            if (token != null)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await client.SendAsync(request);
            return response.StatusCode;
        }

        private async Task RevokeSessionsAsync(int user, DateTime at)
        {
            await using var db = NewContext();
            await db.Users.Where(u => u.UserId == user).ExecuteUpdateAsync(u =>
                u.SetProperty(x => x.SessionsRevokedAt, DateTime.SpecifyKind(at, DateTimeKind.Unspecified)));
        }

#pragma warning disable CS0618 // the cache only takes this clock type
        private sealed class Clock : Microsoft.Extensions.Internal.ISystemClock
        {
            public DateTimeOffset UtcNow { get; set; } = DateTimeOffset.UtcNow;
        }

        [Test]
        public async Task RevokedAccessToken_IsRefusedEverywhere_WithinAMinute()
        {
            var clock = new Clock();
            using var cache = new MemoryCache(new MemoryCacheOptions { Clock = clock });
            await using var factory = Api(cache);
            using var client = Client(factory);
            var (_, ann, bob) = await SeedGroupAsync();
            var old = AccessToken(ann, DateTime.UtcNow.AddMinutes(-5));
            Assert.That(await Dashboard(client, old), Is.EqualTo(HttpStatusCode.OK));

            await RevokeSessionsAsync(ann, DateTime.UtcNow.AddMinutes(-1));
            clock.UtcNow = clock.UtcNow.AddSeconds(61);

            Assert.That(await Dashboard(client, old), Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(await Dashboard(client, AccessToken(ann, DateTime.UtcNow)), Is.EqualTo(HttpStatusCode.OK), "signed in again");
            Assert.That(await Dashboard(client, AccessToken(bob, DateTime.UtcNow.AddMinutes(-5))), Is.EqualTo(HttpStatusCode.OK), "someone else");
        }
#pragma warning restore CS0618

        [TestCase(false, TestName = "SignInAndRefresh_AfterARevocation_Web_Cookie")]
        [TestCase(true, TestName = "SignInAndRefresh_AfterARevocation_Mobile_Body")]
        public async Task SignInAndRefresh_AfterARevocation(bool mobile)
        {
            await using var factory = Api();
            using var client = Client(factory);
            if (mobile)
                client.DefaultRequestHeaders.Add("X-Platform", "mobile");
            var email = $"cara-{Guid.NewGuid():N}@x.in";
            var user = new User
            {
                Email = email, Name = "Cara", PasswordHash = HashingService.HashPassword("correct horse"), IsRegistered = true, IsEmailVerified = true
            };
            await using (var db = NewContext())
            {
                db.Users.Add(user);
                await db.SaveChangesAsync();
            }
            await RevokeSessionsAsync(user.UserId, DateTime.UtcNow.AddMinutes(-1));

            var login = await client.PostAsJsonAsync("/api/Auth/login", new { email, password = "correct horse" });
            var session = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
            Assert.That(await Dashboard(client, session.GetProperty("token").GetString()), Is.EqualTo(HttpStatusCode.OK));

            // The web app sends its old access token along, so a revoked one must not stop the refresh
            client.DefaultRequestHeaders.Authorization = new("Bearer", AccessToken(user.UserId, DateTime.UtcNow.AddMinutes(-5)));
            var refreshToken = session.GetProperty("refreshToken").GetString();
            Assert.That(refreshToken, mobile ? Is.Not.Null : Is.Null);
            var refresh = await client.PostAsJsonAsync("/api/Auth/refresh", mobile ? new { refreshToken } : (object)new { });
            Assert.That(refresh.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            var refreshed = await refresh.Content.ReadFromJsonAsync<JsonElement>();
            Assert.That(await Dashboard(client, refreshed.GetProperty("accessToken").GetString()), Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public async Task ResendVerification_WithoutAnEmail_IsRefused()
        {
            await using var factory = Api();
            using var client = Client(factory);
            Assert.That((await client.PostAsync("/api/Auth/resend-verification", null)).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        }

        [Test]
        public async Task RefreshTokenReuse_EndsTheAccessTokenAtOnce_OnTheSameReplica()
        {
            await using var factory = Api();
            using var client = Client(factory);
            var (_, ann, _) = await SeedGroupAsync();
            var access = AccessToken(ann, DateTime.UtcNow.AddMinutes(-5));
            Assert.That(await Dashboard(client, access), Is.EqualTo(HttpStatusCode.OK), "and the check is cached");

            await AddRotatedTokenAsync(ann, "stolen");
            client.DefaultRequestHeaders.Add("X-Platform", "mobile");
            var reuse = await client.PostAsJsonAsync("/api/Auth/refresh", new { refreshToken = "stolen" });

            Assert.That(reuse.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(await Dashboard(client, access), Is.EqualTo(HttpStatusCode.Unauthorized));
        }

        [Test]
        public async Task PasswordReset_EndsTheAccessTokenAtOnce_OnTheSameReplica()
        {
            await using var factory = Api();
            using var client = Client(factory);
            var (_, ann, _) = await SeedGroupAsync();
            var access = AccessToken(ann, DateTime.UtcNow.AddMinutes(-5));
            Assert.That(await Dashboard(client, access), Is.EqualTo(HttpStatusCode.OK), "and the check is cached");
            string hash, link;
            await using (var db = NewContext())
                hash = (await db.Users.Where(u => u.UserId == ann).Select(u => u.PasswordHash).SingleAsync())!;
            using (var scope = factory.Services.CreateScope())
                link = scope.ServiceProvider.GetRequiredService<IJWTService>().GeneratePasswordResetToken(ann, hash);

            var reset = await client.PostAsJsonAsync("/api/Auth/verify", new { token = link, newPassword = "correct horse" });

            Assert.That(reset.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await Dashboard(client, access), Is.EqualTo(HttpStatusCode.Unauthorized));
        }

        /// <summary>A refresh token that was exchanged an hour ago: presenting it again counts as theft.</summary>
        private async Task AddRotatedTokenAsync(int user, string token)
        {
            await using var db = NewContext();
            db.Add(new RefreshToken
            {
                Id = Guid.NewGuid(), UserId = user, TokenHash = JWTService.HashToken(token), IsRevoked = true,
                CreatedAt = DateTime.UtcNow.AddHours(-2), ExpiresAt = DateTime.UtcNow.AddHours(-1)
            });
            await db.SaveChangesAsync();
        }

        [Test]
        public async Task Api_StartsAndAnswers_ThroughTheRealPipeline()
        {
            await using var factory = Api();
            using var client = Client(factory);
            var (_, ann, _) = await SeedGroupAsync();
            string email;
            await using (var db = NewContext())
                email = await db.Users.Where(u => u.UserId == ann).Select(u => u.Email).SingleAsync();

            Assert.That((await client.GetAsync("/health")).StatusCode, Is.EqualTo(HttpStatusCode.OK));

            var token = AccessToken(ann, DateTime.UtcNow);
            Assert.That(await Dashboard(client, token), Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await Dashboard(client, null), Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(await Dashboard(client, token[..^10] + "AAAAAAAAAA"), Is.EqualTo(HttpStatusCode.Unauthorized), "bad signature");

            // #228: the web app sends a body, installed Android versions the query string. At most 5 calls per minute.
            Assert.That((await client.PostAsJsonAsync("/api/Auth/resend-verification", new { email })).StatusCode, Is.EqualTo(HttpStatusCode.OK));
            _producer.Verify(p => p.SendMessageAsync(It.Is<EmailMessage>(m => m.ToEmail == email)), Times.Once);
            using var noType = new ByteArrayContent([]);
            Assert.That((await client.PostAsync($"/api/Auth/resend-verification?email={email}", noType)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await client.PostAsJsonAsync($"/api/Auth/resend-verification?email={email}", new { })).StatusCode, Is.EqualTo(HttpStatusCode.OK));

            string link;
            await using (var db = NewContext())
                link = await db.EmailVerifications.Where(v => v.UserId == ann).Select(v => v.Token).SingleAsync();
            var posted = await client.PostAsJsonAsync("/api/Auth/verify-email", new { token = link });
            Assert.That(await posted.Content.ReadAsStringAsync(), Does.Contain("\"VERIFIED\""));
            Assert.That(await client.GetStringAsync($"/api/Auth/verify-email?token={link}"), Does.Contain("ALREADY_VERIFIED"));
        }
    }
}
