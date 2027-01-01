using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using splitzy_dotnet.Controllers;
using splitzy_dotnet.DTO;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Models;
using splitzy_dotnet.Services;
using splitzy_dotnet.Services.Interfaces;

namespace spllitzy_dotnet_tests
{
    /// <summary>The profile page: reading and renaming the account, changing the password and deleting it.</summary>
    public partial class PostgresTests
    {
        private const string Password = "correct horse";
        private static readonly string Hash = HashingService.HashPassword(Password);

        private static JWTService Jwt => new(Mock.Of<ISplitzyConfig>(c =>
            c.Jwt == new JwtSettings { Key = JwtKey, Issuer = "splitzy", Audience = "splitzy-users", ExpiryMinutes = 60 } &&
            c.OtpJwt == new OtpJwtSettings { Key = new string('b', 40), ExpiryMinutes = 10 } &&
            c.App == new AppSettings { FrontendBaseUrl = "http://localhost:4200" }));

        private static IMemoryCache Cache() => new MemoryCache(new MemoryCacheOptions());

        private static UserController Account(SplitzyContext db, int caller) => As(new UserController(db, NullLogger<UserController>.Instance), caller);

        private AuthController Auth(SplitzyContext db) => As(new AuthController(db, Jwt, NullLogger<AuthController>.Instance, _producer.Object,
            Mock.Of<ISplitzyConfig>(c => c.App == new AppSettings { FrontendBaseUrl = "http://localhost:4200" }), Cache()), 0);

        private static Task<IActionResult> Delete(SplitzyContext db, int caller, string? password = Password, string? confirmEmail = null) =>
            Account(db, caller).DeleteAccount(new DeleteAccountRequest { Password = password, ConfirmEmail = confirmEmail }, Cache());

        private static JsonElement Json(IActionResult result) =>
            JsonSerializer.SerializeToElement(((ObjectResult)result).Value, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        private static string? Message(IActionResult result) => Json(result).GetProperty("message").GetString();

        private async Task<User> AddAccountAsync(string name = "Cara", string? passwordHash = null)
        {
            await using var db = NewContext();
            var user = TestHelper.CreateTestUser($"{name.ToLower()}-{Guid.NewGuid():N}@x.in", name);
            user.PasswordHash = passwordHash ?? Hash;
            user.IsEmailVerified = true;
            db.Add(user);
            await db.SaveChangesAsync();
            return user;
        }

        /// <summary>A group with these members, who joined in this order.</summary>
        private async Task<int> AddGroupAsync(int? creator, params int[] members)
        {
            await using var db = NewContext();
            var group = new Group { Name = "Goa", CreatedByUserId = creator };
            db.Add(group);
            await db.SaveChangesAsync();
            for (var i = 0; i < members.Length; i++)
            {
                db.Add(new GroupMember { GroupId = group.GroupId, UserId = members[i], JoinedAt = new DateTime(2026, 1, 1).AddDays(i) });
                db.Add(new GroupBalance { GroupId = group.GroupId, UserId = members[i] });
            }
            await db.SaveChangesAsync();
            return group.GroupId;
        }

        private async Task<User> UserAsync(int id)
        {
            await using var db = NewContext();
            return await db.Users.AsNoTracking().SingleAsync(u => u.UserId == id);
        }

        private async Task AssertDeletedAsync(int id)
        {
            var user = await UserAsync(id);
            Assert.That((user.Name, user.Email, user.PasswordHash, user.IsRegistered, user.IsEmailVerified),
                Is.EqualTo(("Deleted user", $"deleted-{id}@deleted.invalid", (string?)null, false, false)));
            await using var db = NewContext();
            Assert.That(await db.GroupMembers.AnyAsync(m => m.UserId == id), Is.False);
            Assert.That(await db.GroupBalances.AnyAsync(b => b.UserId == id), Is.False);
            Assert.That(await db.RefreshTokens.AnyAsync(t => t.UserId == id), Is.False);
            Assert.That(await db.PushDevices.AnyAsync(d => d.UserId == id), Is.False);
        }

        /// <summary>What a deletion that commits meanwhile does to the user's row.</summary>
        private static string DeletionOf(int id) =>
            $"UPDATE users SET name = 'Deleted user', email = 'deleted-{id}@deleted.invalid', password_hash = NULL, is_registered = false, is_email_verified = false WHERE user_id = {id}";

        private static string LockOf(int user) => $"SELECT 1 FROM users WHERE user_id = {user} FOR UPDATE";

        [TestCase("user:5", 5)]
        [TestCase("user: 5", null)]
        [TestCase("user:+5", null)]
        [TestCase("user:-1", null)]
        [TestCase("user:0", null)]
        [TestCase("Cara", null)]
        public void RemovedUserId_ReadsOnlyWhatRemovedUserWrites(string description, int? id) =>
            Assert.That(ActivityLog.RemovedUserId(description), Is.EqualTo(id));

        // ---------- profile ----------

        [Test]
        public async Task Profile_IsTheCallersOwn_AndCanBeRenamed()
        {
            var (cara, dan) = (await AddAccountAsync(), await AddAccountAsync("Dan", HashingService.NewNoPassword()));
            await using var db = NewContext();

            var me = Json(await Account(db, cara.UserId).GetProfile());
            Assert.That(me.EnumerateObject().Select(p => p.Name), Is.EqualTo(new[] { "userId", "name", "email", "createdAt", "hasPassword" }));
            Assert.That((me.GetProperty("userId").GetInt32(), me.GetProperty("email").GetString(), me.GetProperty("hasPassword").GetBoolean()),
                Is.EqualTo((cara.UserId, cara.Email, true)));
            Assert.That(Json(await Account(db, dan.UserId).GetProfile()).GetProperty("hasPassword").GetBoolean(), Is.False, "made with Google");

            var renamed = Json(await Account(db, cara.UserId).UpdateProfile(new UpdateProfileRequest { Name = "Cara Mia" }));
            Assert.That((renamed.GetProperty("name").GetString(), renamed.GetProperty("email").GetString()), Is.EqualTo(("Cara Mia", cara.Email)));
            Assert.That(((await UserAsync(cara.UserId)).Name, (await UserAsync(dan.UserId)).Name), Is.EqualTo(("Cara Mia", "Dan")));
        }

        [Test]
        public async Task ProfileEndpoints_ThroughTheRealPipeline()
        {
            await using var factory = Api();
            using var client = Client(factory);
            var cara = await AddAccountAsync();

            Assert.That((await client.GetAsync("/api/User/me")).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That((await client.PutAsJsonAsync("/api/User/me", new { name = "x" })).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That((await client.PostAsJsonAsync("/api/User/change-password", new { newPassword = "12345678" })).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That((await client.PostAsJsonAsync("/api/User/delete-account", new { })).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));

            client.DefaultRequestHeaders.Authorization = new("Bearer", AccessToken(cara.UserId, DateTime.UtcNow));
            foreach (var name in new[] { "", "   ", new string('n', 101) })
                Assert.That((await client.PutAsJsonAsync("/api/User/me", new { name })).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), name);
            foreach (var (path, body, message) in new (string, object, string)[]
            {
                ("me", new { name = " " }, "Name is required."), ("me", new { name = new string('n', 101) }, "Name can have at most 100 characters."),
                ("me", new { name = 5 }, "Invalid request."),
                ("change-password", new { currentPassword = Password, newPassword = "1234567" }, "New password must have at least 8 characters."),
                ("change-password", new { currentPassword = Password }, "New password is required."),
                ("delete-account", new { confirmEmail = new string('e', 151) }, "Email is too long.")
            })
            {
                var refused = path == "me" ? await client.PutAsJsonAsync("/api/User/me", body) : await client.PostAsJsonAsync("/api/User/" + path, body);
                Assert.That((refused.StatusCode, await refused.Content.ReadAsStringAsync()),
                    Is.EqualTo((HttpStatusCode.BadRequest, $$"""{"success":false,"message":"{{message}}","data":null}""")));
            }
            foreach (var name in new[] { "José", "O'Brien", "李雷" })
                Assert.That((await (await client.PutAsJsonAsync("/api/User/me", new { name })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("name").GetString(), Is.EqualTo(name));
            Assert.That((await client.GetFromJsonAsync<JsonElement>("/api/User/me")).GetProperty("createdAt").GetString(), Does.EndWith("Z"));

            var renamed = await client.PutAsJsonAsync("/api/User/me", new { name = new string('n', 100), email = "other@x.in", userId = 1 });
            Assert.That(renamed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await UserAsync(cara.UserId)).Email, Is.EqualTo(cara.Email), "only the name can be changed");
        }

        // ---------- change password ----------

        [TestCase(false, TestName = "ChangePassword_EndsOtherSessions_AndKeepsThisDevice_Web")]
        [TestCase(true, TestName = "ChangePassword_EndsOtherSessions_AndKeepsThisDevice_Mobile")]
        public async Task ChangePassword_EndsOtherSessions_AndKeepsThisDevice(bool mobile)
        {
            await using var factory = Api();
            using var client = Client(factory);
            if (mobile)
                client.DefaultRequestHeaders.Add("X-Platform", "mobile");
            var (cara, dan) = (await AddAccountAsync(), await AddAccountAsync("Dan"));
            await using (var db = NewContext())
            {
                foreach (var user in new[] { cara, dan })
                {
                    db.AddRefreshToken(Jwt, user.UserId);
                    db.Add(new PushDevice { UserId = user.UserId, InstallationId = Guid.NewGuid(), Token = Guid.NewGuid().ToString() });
                }
                await db.SaveChangesAsync();
            }
            var old = AccessToken(cara.UserId, DateTime.UtcNow.AddMinutes(-5));
            Assert.That(await Dashboard(client, old), Is.EqualTo(HttpStatusCode.OK), "and the check is cached");
            client.DefaultRequestHeaders.Authorization = new("Bearer", old);

            var wrong = await client.PostAsJsonAsync("/api/User/change-password", new { currentPassword = "wrong", newPassword = "new password" });
            Assert.That(wrong.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(await client.PostAsJsonAsync("/api/User/change-password", new { currentPassword = Password, newPassword = "1234567" }),
                Has.Property("StatusCode").EqualTo(HttpStatusCode.BadRequest), "too short");
            Assert.That(await Dashboard(client, old), Is.EqualTo(HttpStatusCode.OK), "nothing changed");

            var changed = await client.PostAsJsonAsync("/api/User/change-password", new { currentPassword = Password, newPassword = "new password" });

            Assert.That(changed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            var session = (await changed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
            Assert.That(session.EnumerateObject().Select(p => p.Name), Is.EqualTo(new[] { "id", "token", "refreshToken" }), "like login");
            Assert.That(changed.Headers.GetValues("Set-Cookie").Single(), Does.StartWith("refresh_token=").And.Contain("httponly"));
            var refreshToken = session.GetProperty("refreshToken").GetString();
            Assert.That(refreshToken, mobile ? Is.Not.Null : Is.Null);
            Assert.That(await Dashboard(client, old), Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(await Dashboard(client, session.GetProperty("token").GetString()), Is.EqualTo(HttpStatusCode.OK), "valid at once");
            Assert.That((await client.PostAsJsonAsync("/api/Auth/refresh", mobile ? new { refreshToken } : (object)new { })).StatusCode, Is.EqualTo(HttpStatusCode.OK));

            await using var check = NewContext();
            Assert.That(await check.RefreshTokens.CountAsync(t => t.UserId == cara.UserId && !t.IsRevoked), Is.EqualTo(1), "only this device");
            Assert.That(await check.PushDevices.CountAsync(d => d.UserId == cara.UserId), Is.EqualTo(0));
            Assert.That(await check.RefreshTokens.CountAsync(t => t.UserId == dan.UserId), Is.EqualTo(1), "someone else");
            Assert.That(await check.PushDevices.CountAsync(d => d.UserId == dan.UserId), Is.EqualTo(1), "someone else");
            Assert.That(HashingService.VerifyPassword("new password", (await UserAsync(cara.UserId)).PasswordHash!), Is.True);
        }

        [Test]
        public async Task ARefreshRacingAPasswordChange_LosesWithoutDeletingTheNewCookie()
        {
            await using var factory = Api();
            using var client = Client(factory);
            var cara = await AddAccountAsync();
            string mine, other;
            await using (var db = NewContext())
            {
                (mine, other) = (db.AddRefreshToken(Jwt, cara.UserId), db.AddRefreshToken(Jwt, cara.UserId));
                await db.SaveChangesAsync();
            }
            async Task<HttpResponseMessage> Refresh(string token)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "/api/Auth/refresh") { Content = JsonContent.Create(new { }) };
                request.Headers.Add("Cookie", $"refresh_token={Uri.EscapeDataString(token)}");
                using var bare = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), HandleCookies = false });
                return await bare.SendAsync(request);
            }

            using var change = new HttpRequestMessage(HttpMethod.Post, "/api/User/change-password")
            {
                Content = JsonContent.Create(new { currentPassword = Password, newPassword = "new password" })
            };
            change.Headers.Authorization = new("Bearer", AccessToken(cara.UserId, DateTime.UtcNow));
            change.Headers.Add("Cookie", $"refresh_token={Uri.EscapeDataString(mine)}");
            using (var bare = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), HandleCookies = false }))
                Assert.That((await bare.SendAsync(change)).StatusCode, Is.EqualTo(HttpStatusCode.OK));

            var loser = await Refresh(mine);
            Assert.That((loser.StatusCode, loser.Headers.Contains("Set-Cookie")), Is.EqualTo((HttpStatusCode.Unauthorized, false)));
            var otherDevice = await Refresh(other);
            Assert.That((otherDevice.StatusCode, otherDevice.Headers.Contains("Set-Cookie")), Is.EqualTo((HttpStatusCode.Unauthorized, true)));
            await using var check = NewContext();
            Assert.That(await check.RefreshTokens.CountAsync(t => t.UserId == cara.UserId && !t.IsRevoked), Is.EqualTo(1), "the new session lives");

            // After the grace period the old token is still proof of theft
            await check.RefreshTokens.Where(t => t.UserId == cara.UserId && t.IsRevoked)
                .ExecuteUpdateAsync(t => t.SetProperty(x => x.ExpiresAt, DateTime.UtcNow.AddMinutes(-2)));
            Assert.That((await Refresh(mine)).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(await check.RefreshTokens.AnyAsync(t => t.UserId == cara.UserId), Is.False);
        }

        [Test]
        public async Task ChangePassword_WithoutAPassword_IsRefusedWithAMessage()
        {
            var google = await AddAccountAsync(passwordHash: HashingService.NewNoPassword());
            await using var db = NewContext();
            var result = await Account(db, google.UserId).ChangePassword(
                new ChangePasswordRequest { CurrentPassword = google.PasswordHash, NewPassword = "new password" }, Jwt, Cache());
            Assert.That((Status(result), Message(result)), Is.EqualTo((400, "This account has no password because it was made with Google. Use \"Forgot password\" to set one.")));
            Assert.That((await UserAsync(google.UserId)).PasswordHash, Is.EqualTo(google.PasswordHash));
        }

        [Test]
        public async Task ChangingThePasswordAtOnce_OnlyOneWins()
        {
            var cara = await AddAccountAsync();
            var results = await AtOnce(6, (db, i) => Account(db, cara.UserId).ChangePassword(
                new ChangePasswordRequest { CurrentPassword = Password, NewPassword = $"new password {i}" }, Jwt, Cache()));

            Assert.That((results.Count(r => Status(r) == 200), results.Count(r => Status(r) == 400)), Is.EqualTo((1, 5)));
            await using var check = NewContext();
            Assert.That(await check.RefreshTokens.CountAsync(t => t.UserId == cara.UserId), Is.EqualTo(1));
        }

        [TestCase("/api/User/change-password")]
        [TestCase("/api/User/delete-account")]
        public async Task PasswordGuesses_AreLimitedLikeTheLogin(string path)
        {
            await using var factory = Api();
            using var client = Client(factory);
            var cara = await AddAccountAsync();
            client.DefaultRequestHeaders.Authorization = new("Bearer", AccessToken(cara.UserId, DateTime.UtcNow));

            var answers = new List<HttpStatusCode>();
            for (var i = 0; i < 6; i++)
                answers.Add((await client.PostAsJsonAsync(path, new { currentPassword = "wrong", password = "wrong", newPassword = "new password" })).StatusCode);

            Assert.That(answers.Take(5), Is.All.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(answers[5], Is.EqualTo(HttpStatusCode.TooManyRequests));
        }

        // ---------- delete account ----------

        [Test]
        public async Task DeleteAccount_NeedsThePassword_OrTheEmailWithoutOne()
        {
            var cara = await AddAccountAsync();
            var google = await AddAccountAsync("Dan", HashingService.NewNoPassword());
            await using var db = NewContext();

            Assert.That(Status(await Delete(db, cara.UserId, "wrong")), Is.EqualTo(400));
            Assert.That(Status(await Delete(db, cara.UserId, null, cara.Email)), Is.EqualTo(400), "the email is not enough with a password");
            Assert.That(Status(await Delete(db, google.UserId, google.PasswordHash)), Is.EqualTo(400));
            Assert.That(Message(await Delete(db, google.UserId, null, cara.Email)), Is.EqualTo("Enter the email address of this account to delete it."));
            Assert.That((await UserAsync(cara.UserId)).IsRegistered && (await UserAsync(google.UserId)).IsRegistered, Is.True);

            Assert.That(Status(await Delete(db, google.UserId, null, $" {google.Email.ToUpper()} ")), Is.EqualTo(200));
            await AssertDeletedAsync(google.UserId);
            Assert.That((await UserAsync(cara.UserId)).Name, Is.EqualTo("Cara"), "someone else");
        }

        [Test]
        public async Task DeleteAccount_WithAnOpenBalance_ListsTheGroups_AndChangesNothing()
        {
            var (cara, dan) = (await AddAccountAsync(), await AddAccountAsync("Dan"));
            var open = await AddGroupAsync(cara.UserId, cara.UserId, dan.UserId);
            var settled = await AddGroupAsync(cara.UserId, cara.UserId, dan.UserId);
            var alone = await AddGroupAsync(cara.UserId, cara.UserId);
            await AddExpenseAsync(open, cara.UserId, dan.UserId, 100);

            foreach (var user in new[] { cara, dan }) // is owed, owes
            {
                await using var db = NewContext();
                var result = await Delete(db, user.UserId);
                Assert.That(Status(result), Is.EqualTo(409));
                Assert.That(Json(result).GetRawText(), Is.EqualTo(
                    $$"""{"success":false,"message":"Settle up in all your groups before you delete your account.","groups":[{"groupId":{{open}},"name":"Goa"}]}"""));
            }

            await using var check = NewContext();
            Assert.That(await check.GroupMembers.CountAsync(m => m.UserId == cara.UserId), Is.EqualTo(3));
            Assert.That(await check.Groups.CountAsync(g => (g.GroupId == settled || g.GroupId == alone) && g.CreatedByUserId == cara.UserId), Is.EqualTo(2));
            Assert.That((await UserAsync(cara.UserId)).Email, Is.EqualTo(cara.Email));
        }

        [Test]
        public async Task DeleteAccount_KeepsExpensesSettlementsAndOtherBalances_AsDeletedUser()
        {
            var (cara, dan) = (await AddAccountAsync(), await AddAccountAsync("Dan"));
            var eve = await AddAccountAsync("Eve");
            var group = await AddGroupAsync(dan.UserId, dan.UserId, cara.UserId, eve.UserId);
            var expense = await AddExpenseAsync(group, cara.UserId, dan.UserId, 100);
            await AddExpenseAsync(group, dan.UserId, eve.UserId, 40);
            await using (var db = NewContext())
                Assert.That(await As(new SettleupController(db), dan.UserId).SettleUp(Settlement(group, dan.UserId, cara.UserId, 20)), Is.InstanceOf<OkObjectResult>());
            await using (var db = NewContext())
                Assert.That(await As(new SettleupController(db), eve.UserId).SettleUp(Settlement(group, eve.UserId, cara.UserId, 20)), Is.InstanceOf<OkObjectResult>());
            await using (var db = NewContext()) // Dan 10 left, settled by hand so that others keep an open balance
                await db.GroupBalances.Where(b => b.GroupId == group).ExecuteUpdateAsync(b => b.SetProperty(x => x.NetBalance,
                    x => x.UserId == dan.UserId ? 5 : x.UserId == eve.UserId ? -5 : 0));
            async Task<string> Money()
            {
                await using var db = NewContext();
                return JsonSerializer.Serialize(new
                {
                    E = await db.Expenses.Where(e => e.GroupId == group).OrderBy(e => e.ExpenseId).Select(e => new { e.PaidByUserId, e.Amount, e.SplitPer }).ToListAsync(),
                    P = await db.ExpensePayers.Where(p => p.Expense.GroupId == group).OrderBy(p => p.ExpenseId).Select(p => new { p.UserId, p.PaidAmount }).ToListAsync(),
                    S = await db.ExpenseSplits.Where(s => s.Expense.GroupId == group).OrderBy(s => s.Id).Select(s => new { s.UserId, s.OwedAmount }).ToListAsync(),
                    T = await db.Settlements.Where(s => s.GroupId == group).OrderBy(s => s.Id).Select(s => new { s.PaidBy, s.PaidTo, s.Amount }).ToListAsync(),
                    B = await db.GroupBalances.Where(b => b.GroupId == group && b.UserId != cara.UserId).OrderBy(b => b.UserId).Select(b => new { b.UserId, b.NetBalance }).ToListAsync()
                });
            }
            var before = await Money();

            await using (var db = NewContext())
                Assert.That(Status(await Delete(db, cara.UserId)), Is.EqualTo(200));

            Assert.That(await Money(), Is.EqualTo(before));
            await AssertDeletedAsync(cara.UserId);
            await using var check = NewContext();
            var overview = Json(await Groups(check, dan.UserId).GetGroupOverview(group)).GetRawText();
            Assert.That(overview, Does.Contain("\"paidBy\":\"Deleted user\"").And.Contain("\"paidToName\":\"Deleted user\"").And.Not.Contain("Cara").And.Not.Contain("invalid"));
            Assert.That(Json(await Expenses(check, dan.UserId).GetExpenseDetails(expense)).GetRawText(), Does.Contain("Deleted user"));
            Assert.That(await check.ActivityLogs.AnyAsync(a => a.GroupId == group && a.UserId == cara.UserId && a.ActionType == "LeaveGroup"), Is.True);
            var change = await Expenses(check, dan.UserId).DeleteExpense(expense);
            Assert.That(((ObjectResult)change).Value, Is.EqualTo("Someone in this expense has deleted their account, so it can't be changed."));
        }

        [Test]
        public async Task DeleteAccount_PassesGroupsOn_AndDeletesThoseWithNobodyElse()
        {
            var (cara, dan, eve) = (await AddAccountAsync(), await AddAccountAsync("Dan"), await AddAccountAsync("Eve"));
            User invited;
            await using (var db = NewContext())
            {
                invited = TestHelper.CreatePlaceholderUser($"invited-{Guid.NewGuid():N}@x.in");
                db.Add(invited);
                await db.SaveChangesAsync();
            }
            var passedOn = await AddGroupAsync(cara.UserId, invited.UserId, cara.UserId, eve.UserId, dan.UserId);
            var nobodyRegistered = await AddGroupAsync(cara.UserId, cara.UserId, invited.UserId);
            var alone = await AddGroupAsync(cara.UserId, cara.UserId);
            var others = await AddGroupAsync(dan.UserId, dan.UserId, cara.UserId, eve.UserId);
            var unrelated = await AddGroupAsync(dan.UserId, dan.UserId);

            await using (var db = NewContext())
                Assert.That(Status(await Delete(db, cara.UserId)), Is.EqualTo(200));

            await using var check = NewContext();
            var creators = await check.Groups.ToDictionaryAsync(g => g.GroupId, g => g.CreatedByUserId);
            Assert.That(creators[passedOn], Is.EqualTo(eve.UserId), "the invited person joined first, but has no account");
            Assert.That(creators[nobodyRegistered], Is.Null, "like an older group: any member may delete it");
            Assert.That(creators.ContainsKey(alone), Is.False);
            Assert.That((creators[others], creators[unrelated]), Is.EqualTo((dan.UserId, dan.UserId)));
            await AssertDeletedAsync(cara.UserId);
        }

        [Test]
        public async Task DeleteAccount_RemovesEveryCopyOfTheNameAndEmail()
        {
            await using var factory = Api();
            using var client = Client(factory);
            var ann = await AddAccountAsync("Ann");
            var cara = await AddAccountAsync("Cara \"C\" O'Neil");
            await using (var rename = NewContext()) // plus and quotes are escaped in stored JSON
                await rename.Users.Where(u => u.UserId == cara.UserId).ExecuteUpdateAsync(u => u.SetProperty(x => x.Email, x => "C+" + x.UserId + "@x.in"));
            var email = $"C+{cara.UserId}@x.in"; // capital: written by something other than the app

            async Task<string> SendAs(User user, HttpMethod method, string path, object? body, string? key = null)
            {
                using var request = new HttpRequestMessage(method, path) { Content = body == null ? null : JsonContent.Create(body) };
                request.Headers.Authorization = new("Bearer", AccessToken(user.UserId, DateTime.UtcNow));
                if (key != null)
                    request.Headers.Add("Idempotency-Key", key);
                using var response = await client.SendAsync(request);
                Assert.That(response.IsSuccessStatusCode, Is.True, path);
                return await response.Content.ReadAsStringAsync();
            }

            var create = new { groupName = "Goa", userEmails = new[] { email } };
            var created = await SendAs(ann, HttpMethod.Post, "/api/Group/CreateGroup", create, "create");
            Assert.That(created, Does.Contain("Cara"));
            var group = JsonDocument.Parse(created).RootElement.GetProperty("groupId").GetInt32();
            var left = await AddGroupAsync(ann.UserId, ann.UserId, cara.UserId);
            await SendAs(ann, HttpMethod.Delete, $"/api/Group/{left}/members/{cara.UserId}", null);
            await SendAs(cara, HttpMethod.Put, "/api/User/me", new { name = "Cara Renamed" }, null);
            Assert.That(await SendAs(ann, HttpMethod.Get, "/api/Dashboard/recent", null), Does.Contain("\"action\":\"removed\",\"expenseName\":\"Cara Renamed\""));
            await using (var db = NewContext())
            {
                db.AddRange(
                    new ActivityLog { GroupId = group, UserId = ann.UserId, ActionType = "RemoveMember", Description = "Cara Renamed" }, // an older API
                    new ActivityLog { GroupId = await AddGroupAsync(null, ann.UserId), UserId = ann.UserId, ActionType = "RemoveMember", Description = "Cara Renamed" }, // a namesake
                    new GroupInvite { GroupId = group, Email = email },
                    new GroupInvite { GroupId = group, Email = email.ToLower() },
                    // Older than IdempotentAttribute.Retention, but there until the next cleanup
                    new IdempotencyKey { UserId = ann.UserId, Key = "old", RequestHash = "", ResponseBody = $"{{\"email\":\"{email.Replace("+", "\\u002B")}\"}}", CreatedAt = DateTime.UtcNow.AddHours(-30) },
                    new EmailVerification { UserId = cara.UserId, Token = Guid.NewGuid().ToString(), IsUsed = true, ExpiresAt = DateTime.UtcNow },
                    new NotificationSettings { UserId = cara.UserId },
                    new PushDevice { UserId = cara.UserId, InstallationId = Guid.NewGuid(), Token = Guid.NewGuid().ToString() },
                    new IdempotencyKey { UserId = cara.UserId, Key = "own", RequestHash = "", ResponseBody = email, CreatedAt = DateTime.UtcNow });
                db.AddRefreshToken(Jwt, cara.UserId);
                await db.SaveChangesAsync();
            }

            var access = AccessToken(cara.UserId, DateTime.UtcNow);
            Assert.That(await SendAs(cara, HttpMethod.Post, "/api/User/delete-account", new { password = Password }),
                Is.EqualTo("""{"success":true,"message":"Your account has been deleted."}"""));

            Assert.That(await Dashboard(client, access), Is.EqualTo(HttpStatusCode.Unauthorized), "issued in the same second");
            Assert.That(await Dashboard(client, AccessToken(cara.UserId, DateTime.UtcNow.AddSeconds(30))), Is.EqualTo(HttpStatusCode.Unauthorized), "any token");
            await AssertDeletedAsync(cara.UserId);
            await using var check = NewContext();
            Assert.That(await check.EmailVerifications.AnyAsync(v => v.UserId == cara.UserId), Is.False);
            Assert.That(await check.NotificationSettings.AnyAsync(s => s.UserId == cara.UserId), Is.False);
            Assert.That(await check.IdempotencyKeys.AnyAsync(k => k.UserId == cara.UserId), Is.False);
            Assert.That(await check.GroupInvites.AnyAsync(i => i.GroupId == group), Is.False);
            Assert.That((await check.IdempotencyKeys.SingleAsync(k => k.UserId == ann.UserId && k.Key == "old")).ResponseBody, Does.Not.Contain("x.in"));
            Assert.That(await check.ActivityLogs.CountAsync(a => a.Description == "Cara Renamed"), Is.EqualTo(1), "only the namesake's");
            var replayed = await SendAs(ann, HttpMethod.Post, "/api/Group/CreateGroup", create, "create");
            Assert.That(replayed, Does.Contain($"\"userId\":{cara.UserId},\"name\":\"Deleted user\",\"email\":\"deleted-{cara.UserId}@deleted.invalid\"").And.Contain("\"name\":\"Ann\""));
            Assert.That(replayed, Does.Contain($"\"groupId\":{group},"), "still the stored answer");
            Assert.That(await SendAs(ann, HttpMethod.Get, "/api/Dashboard/recent", null), Does.Contain("\"action\":\"removed\",\"expenseName\":\"Deleted user\""));
        }

        [Test]
        public async Task DeleteAccount_SearchesStoredAnswersBeforeLocking_AndMissesNoneStoredMeanwhile()
        {
            var (ann, bob, cara) = (await AddAccountAsync("Ann"), await AddAccountAsync("Bob"), await AddAccountAsync("Cara"));
            await AddGroupAsync(ann.UserId, ann.UserId, cara.UserId);
            var answer = $"[{{\"userId\":{cara.UserId},\"name\":\"Cara\",\"email\":{JsonSerializer.Serialize(cara.Email)}}}]";
            Task StoreAsync(User user, string? body, int minutesAgo) => ExecuteAsync(_db, "INSERT INTO idempotency_keys (user_id, key, request_hash, response_body, created_at) " +
                $"VALUES ({user.UserId}, 'k', '', '{body}', now() - interval '{minutesAgo} minutes') ON CONFLICT (user_id, key) DO UPDATE SET response_body = excluded.response_body");
            await StoreAsync(ann, answer, 600);
            await StoreAsync(bob, "", 1); // still running when the search looks
            var search = new AfterSearch(() => StoreAsync(bob, answer, 1));

            await using (var db = new SplitzyContext(new DbContextOptionsBuilder<SplitzyContext>().UseNpgsql(_db).AddInterceptors(search).Options))
                Assert.That(Status(await Delete(db, cara.UserId)), Is.EqualTo(200));

            Assert.That(search.LockedBefore, Is.False, "nobody waits for the search");
            await using var check = NewContext();
            var stored = await check.IdempotencyKeys.Where(k => k.UserId == ann.UserId || k.UserId == bob.UserId).Select(k => k.ResponseBody).ToListAsync();
            Assert.That(stored, Has.Count.EqualTo(2).And.All.Contains("Deleted user").And.All.Not.Contains(cara.Email));
        }

        /// <summary>Runs <paramref name="then"/> after the first search of the stored answers, and notes whether rows were locked by then.</summary>
        private sealed class AfterSearch(Func<Task> then) : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
        {
            private bool _locked;
            public bool? LockedBefore { get; private set; }

            private async Task SeeAsync(string sql)
            {
                _locked |= sql.Contains("FOR NO KEY UPDATE") || sql.Contains("FOR UPDATE");
                if (LockedBefore != null || !sql.Contains("strpos"))
                    return;
                LockedBefore = _locked;
                await then();
            }

            public override async ValueTask<System.Data.Common.DbDataReader> ReaderExecutedAsync(System.Data.Common.DbCommand command,
                Microsoft.EntityFrameworkCore.Diagnostics.CommandExecutedEventData eventData, System.Data.Common.DbDataReader result, CancellationToken cancellationToken = default)
            {
                await SeeAsync(command.CommandText);
                return result;
            }

            public override async ValueTask<int> NonQueryExecutedAsync(System.Data.Common.DbCommand command,
                Microsoft.EntityFrameworkCore.Diagnostics.CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
            {
                await SeeAsync(command.CommandText);
                return result;
            }
        }

        [Test]
        public async Task ADeletedAccount_CantBeClaimedOrReached_AndTheEmailStartsAfresh()
        {
            var (cara, dan) = (await AddAccountAsync(), await AddAccountAsync("Dan"));
            var group = await AddGroupAsync(dan.UserId, dan.UserId, cara.UserId);
            var resetLink = Jwt.GeneratePasswordResetToken(cara.UserId, cara.PasswordHash);
            await using (var db = NewContext())
                Assert.That(Status(await Delete(db, cara.UserId)), Is.EqualTo(200));
            var deletedEmail = User.DeletedEmail(cara.UserId);

            await using (var db = NewContext())
            {
                Assert.That(Status(await Auth(db).Signup(new SignupRequestDTO { Name = "Mallory", Email = $" {deletedEmail.ToUpper()}", Password = Password })), Is.EqualTo(400));
                Assert.That(Status(await Auth(db).Login(new LoginRequestDTO { Email = deletedEmail, Password = "" })), Is.EqualTo(401));
                Assert.That(Status(await Auth(db).Login(new LoginRequestDTO { Email = cara.Email, Password = Password })), Is.EqualTo(401));
                await Auth(db).ForgetPassword(new ForgetPasswordRequestUser { Email = deletedEmail });
                await Auth(db).ResendVerification(deletedEmail);
                Assert.That(Status(await Auth(db).ResetPassword(new ResetPasswordRequest { Token = resetLink, NewPassword = "new password" })), Is.EqualTo(401));
                Assert.That(Status(await Groups(db, dan.UserId).AddUsersToGroup(group, new AddUsersToGroupRequest { UserEmails = [deletedEmail] })), Is.EqualTo(400));
                Assert.That(Status(await Groups(db, dan.UserId).CreateGroup(new GroupDTO.CreateGroupRequest { GroupName = "G", UserEmails = [deletedEmail] })), Is.EqualTo(400));
                Assert.That(Status(await Account(db, cara.UserId).GetProfile()), Is.EqualTo(401), "another replica may still accept the token");
                Assert.That(Status(await Account(db, cara.UserId).UpdateProfile(new UpdateProfileRequest { Name = "Back" })), Is.EqualTo(401));
                Assert.That(Status(await Delete(db, cara.UserId)), Is.EqualTo(401));
                Assert.That(await db.Users.AnyAsync(u => u.UserId == cara.UserId && (u.IsRegistered || u.IsEmailVerified)), Is.False, "it no longer counts as somebody's account");
            }
            _producer.Verify(p => p.SendMessageAsync(It.IsAny<EmailMessage>()), Times.Never);
            await AssertDeletedAsync(cara.UserId);

            await using (var db = NewContext())
                Assert.That(Status(await Auth(db).Signup(new SignupRequestDTO { Name = "Cara", Email = cara.Email, Password = Password })), Is.EqualTo(201));
            await using var check = NewContext();
            var again = await check.Users.SingleAsync(u => u.Email == cara.Email);
            Assert.That(again.UserId, Is.Not.EqualTo(cara.UserId));
            Assert.That(await Groups(check, again.UserId).GetGroupOverview(group), Is.InstanceOf<ForbidResult>());

            var google = await AddAccountAsync("Gita", HashingService.NewNoPassword());
            await using (var db = NewContext())
                Assert.That(Status(await Delete(db, google.UserId, null, google.Email)), Is.EqualTo(200));
            Assert.That((await Auth(check).UpsertGoogleUserAsync(google.Email, "Gita")).UserId, Is.Not.EqualTo(google.UserId));
            await AssertDeletedAsync(google.UserId);
        }

        // ---------- deleting while something else happens ----------

        [Test]
        public async Task DeleteAccount_SeesABalance_ThatAnExpenseMakesMeanwhile()
        {
            var (cara, dan) = (await AddAccountAsync(), await AddAccountAsync("Dan"));
            var group = await AddGroupAsync(cara.UserId, cara.UserId, dan.UserId);

            var result = await WhileWaitingForTheGroup(group,
                $"UPDATE group_balances SET net_balance = CASE WHEN user_id = {cara.UserId} THEN -50 ELSE 50 END WHERE group_id = {group}",
                db => Delete(db, cara.UserId));

            Assert.That(Status(result), Is.EqualTo(409));
            Assert.That((await UserAsync(cara.UserId)).Name, Is.EqualTo("Cara"));
        }

        [TestCase(0, 200)]
        [TestCase(-50, 409)]
        public async Task DeleteAccount_SeesAGroup_JoinedMeanwhile(int balance, int status)
        {
            var (cara, dan) = (await AddAccountAsync(), await AddAccountAsync("Dan"));
            var group = await AddGroupAsync(cara.UserId, cara.UserId, dan.UserId);
            var joined = await AddGroupAsync(dan.UserId, dan.UserId);

            var result = await WhileWaitingForTheGroup(group, $"""
                INSERT INTO group_members (group_id, user_id) VALUES ({joined}, {cara.UserId});
                INSERT INTO group_balances (group_id, user_id, net_balance) VALUES ({joined}, {cara.UserId}, {balance})
                """, db => Delete(db, cara.UserId));

            Assert.That(Status(result), Is.EqualTo(status));
            if (status == 200)
                await AssertDeletedAsync(cara.UserId);
            else
                Assert.That(Json(result).GetProperty("groups")[0].GetProperty("groupId").GetInt32(), Is.EqualTo(joined));
        }

        [Test]
        public async Task DeleteAccount_WithAPasswordChangedMeanwhile_IsRefused()
        {
            var cara = await AddAccountAsync();
            var result = await WhileWaitingFor(LockOf(cara.UserId), $"UPDATE users SET password_hash = 'other' WHERE user_id = {cara.UserId}", db => Delete(db, cara.UserId));
            Assert.That((Status(result), Message(result)), Is.EqualTo((400, "Your account was changed in the meantime. Please try again.")));
        }

        [Test]
        public async Task InvitingSomeoneWhoIsDeletingTheirAccount_InvitesTheEmailAfresh()
        {
            var (cara, dan) = (await AddAccountAsync(), await AddAccountAsync("Dan"));
            var group = await AddGroupAsync(dan.UserId, dan.UserId);

            var added = await WhileWaitingFor(LockOf(cara.UserId), DeletionOf(cara.UserId),
                async db => await Groups(db, dan.UserId).AddUsersToGroup(group, new AddUsersToGroupRequest { UserEmails = [cara.Email] }));

            Assert.That(Status(added), Is.EqualTo(200));
            await using var check = NewContext();
            var member = await check.GroupMembers.Include(m => m.User).SingleAsync(m => m.GroupId == group && m.UserId != dan.UserId);
            Assert.That((member.UserId == cara.UserId, member.User.Email, member.User.IsRegistered), Is.EqualTo((false, cara.Email, false)));
        }

        [Test]
        public async Task InvitingAnEmail_ThatKeepsDisappearing_AddsNobody()
        {
            var dan = await AddAccountAsync("Dan");
            var group = await AddGroupAsync(dan.UserId, dan.UserId);
            var id = Guid.NewGuid().ToString("N");
            string[] emails = [$"gone-{id}@x.in", $"other-{id}@x.in"];
            await using var db = new SplitzyContext(new DbContextOptionsBuilder<SplitzyContext>().UseNpgsql(_db)
                .AddInterceptors(new DisappearingUser(NewContext, emails[0])).Options);

            var added = await Groups(db, dan.UserId).AddUsersToGroup(group, new AddUsersToGroupRequest { UserEmails = [.. emails] });
            var created = await Groups(db, dan.UserId).CreateGroup(new GroupDTO.CreateGroupRequest { GroupName = "G", UserEmails = [.. emails] });

            foreach (var result in new[] { added, created })
                Assert.That((Status(result), (result as ObjectResult)?.Value), Is.EqualTo((409, "Someone you are adding is changing their account right now. Please try again.")));
            await using var check = NewContext();
            Assert.That(await check.GroupMembers.CountAsync(m => m.GroupId == group), Is.EqualTo(1));
            Assert.That(await check.Groups.CountAsync(g => g.CreatedByUserId == dan.UserId), Is.EqualTo(1));
            Assert.That(await check.Users.AnyAsync(u => u.Email == emails[1]), Is.False, "nothing is half saved");
        }

        /// <summary>Someone signs up with the email before each insert, and deletes the account before the select after it.</summary>
        private sealed class DisappearingUser(Func<SplitzyContext> context, string email) : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
        {
            public override async ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> NonQueryExecutingAsync(System.Data.Common.DbCommand command,
                Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData, Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result, CancellationToken cancellationToken = default)
            {
                if (command.CommandText.Contains("INSERT INTO users"))
                {
                    await using var db = context();
                    db.Add(TestHelper.CreateTestUser(email, "Gone"));
                    await db.SaveChangesAsync(cancellationToken);
                }
                return result;
            }

            public override async ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(System.Data.Common.DbCommand command,
                Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData, Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader> result, CancellationToken cancellationToken = default)
            {
                if (command.CommandText.Contains("lower(email)"))
                {
                    await using var db = context();
                    await db.Users.Where(u => u.Email == email).ExecuteUpdateAsync(u => u.SetProperty(x => x.Email, x => "gone-" + x.UserId + "@deleted.invalid"), cancellationToken);
                }
                return result;
            }
        }

        [Test]
        public async Task RequestsAlreadyLetIn_CantPutADeletedAccountInAGroup()
        {
            var (cara, dan) = (await AddAccountAsync(), await AddAccountAsync("Dan"));
            var token = await InviteAsync(await AddGroupAsync(dan.UserId, dan.UserId), dan.UserId);
            var joined = await WhileWaitingFor(LockOf(cara.UserId), DeletionOf(cara.UserId),
                db => Membership(db, cara.UserId).JoinGroup(new InviteTokenRequest { Token = token }));
            Assert.That(Status(joined), Is.EqualTo(401));
            await AssertDeletedAsync(cara.UserId);

            var eve = await AddAccountAsync("Eve");
            var created = await WhileWaitingFor(LockOf(eve.UserId), DeletionOf(eve.UserId),
                async db => await Groups(db, eve.UserId).CreateGroup(new GroupDTO.CreateGroupRequest { GroupName = "G" }));
            Assert.That(Status(created), Is.EqualTo(401));
            await AssertDeletedAsync(eve.UserId);
        }

        [TestCase(true, TestName = "LoginDuringADeletion_StartsNoSession")]
        [TestCase(false, TestName = "LoginWithTheOldPassword_DuringAPasswordChange_StartsNoSession")]
        public async Task LoginDuringAnAccountChange_StartsNoSession(bool deletion)
        {
            var cara = await AddAccountAsync();
            var result = await WhileWaitingFor(LockOf(cara.UserId),
                deletion ? DeletionOf(cara.UserId) : $"UPDATE users SET password_hash = 'other' WHERE user_id = {cara.UserId}",
                db => Auth(db).Login(new LoginRequestDTO { Email = cara.Email, Password = Password }));

            Assert.That(Status(result), Is.EqualTo(401));
            await using var check = NewContext();
            Assert.That(await check.RefreshTokens.AnyAsync(t => t.UserId == cara.UserId), Is.False);
        }

        [Test]
        public async Task RefreshDuringADeletion_StartsNoSession()
        {
            var cara = await AddAccountAsync();
            string refreshToken;
            await using (var db = NewContext())
            {
                refreshToken = db.AddRefreshToken(Jwt, cara.UserId);
                await db.SaveChangesAsync();
            }
            var result = await WhileWaitingFor(LockOf(cara.UserId), $"DELETE FROM refresh_tokens WHERE \"UserId\" = {cara.UserId}; {DeletionOf(cara.UserId)}", db =>
            {
                var auth = Auth(db);
                auth.Request.Headers["X-Platform"] = "mobile";
                return auth.Refresh(new MobileRefreshRequest { RefreshToken = refreshToken });
            });

            Assert.That(Status(result), Is.EqualTo(401));
            await AssertDeletedAsync(cara.UserId);
        }

        [Test]
        public async Task GoogleClaimDuringADeletion_MakesANewAccount()
        {
            await using var seed = NewContext();
            var pending = TestHelper.CreatePlaceholderUser($"pending-{Guid.NewGuid():N}@x.in");
            seed.Add(pending);
            await seed.SaveChangesAsync();

            var result = await WhileWaitingFor(LockOf(pending.UserId), DeletionOf(pending.UserId),
                async db => new OkObjectResult((await Auth(db).UpsertGoogleUserAsync(pending.Email, "Gita")).UserId));

            Assert.That(((OkObjectResult)result).Value, Is.Not.EqualTo(pending.UserId));
            await AssertDeletedAsync(pending.UserId);
        }

        [Test]
        public async Task DeletingAccounts_WhileTheirGroupsAreBusy_LeavesNothingHalfDone()
        {
            for (var round = 0; round < 8; round++)
            {
                var (cara, dan, eve) = (await AddAccountAsync(), await AddAccountAsync("Dan"), await AddAccountAsync("Eve"));
                var groups = new[]
                {
                    await AddGroupAsync(cara.UserId, cara.UserId, dan.UserId, eve.UserId),
                    await AddGroupAsync(dan.UserId, dan.UserId, cara.UserId, eve.UserId),
                    await AddGroupAsync(eve.UserId, eve.UserId)
                };
                var token = await InviteAsync(groups[2], eve.UserId);

                var results = await AtOnce(9, async (db, i) => i switch
                {
                    0 or 1 => await Delete(db, cara.UserId),
                    2 => await Delete(db, dan.UserId),
                    3 => await Expenses(db, eve.UserId).AddExpense(new CreateExpenseDto
                    {
                        GroupId = groups[0], Name = "Dinner", Amount = 100, PaidByUserId = eve.UserId, SplitDetails = Halves(100, eve.UserId, cara.UserId)
                    }),
                    4 => await Groups(db, eve.UserId).AddUsersToGroup(groups[2], new AddUsersToGroupRequest { UserEmails = [cara.Email, dan.Email] }),
                    5 => await Membership(db, cara.UserId).JoinGroup(new InviteTokenRequest { Token = token }),
                    6 => await Membership(db, eve.UserId).LeaveGroup(groups[1]),
                    7 => await Auth(db).Login(new LoginRequestDTO { Email = cara.Email, Password = Password }),
                    _ => await Groups(db, dan.UserId).CreateGroup(new GroupDTO.CreateGroupRequest { GroupName = "G", UserEmails = [cara.Email] })
                });

                Assert.That(results.Select(Status), Has.None.EqualTo(500), $"round {round}");
                foreach (var user in new[] { cara, dan })
                {
                    if (!(await UserAsync(user.UserId)).IsRegistered)
                        await AssertDeletedAsync(user.UserId);
                }
                await using var check = NewContext();
                Assert.That(await check.GroupBalances.Where(b => groups.Contains(b.GroupId)).SumAsync(b => b.NetBalance), Is.Zero);
                Assert.That(await check.Groups.AnyAsync(g => g.CreatedByUserId != null && !check.GroupMembers.Any(m => m.GroupId == g.GroupId && m.UserId == g.CreatedByUserId)
                    && groups.Contains(g.GroupId)), Is.False, "a creator who is not a member");
            }
        }
    }
}
