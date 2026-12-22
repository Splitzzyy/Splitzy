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
    public class PostgresTests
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
