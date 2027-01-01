using System.ComponentModel.DataAnnotations;
using NUnit.Framework.Constraints;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using splitzy_dotnet.Controllers;
using splitzy_dotnet.DTO;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Models;
using splitzy_dotnet.Services;
using splitzy_dotnet.Services.Interfaces;

namespace spllitzy_dotnet_tests
{
    /// <summary>#236: invite links, joining, leaving and removing members. Races and foreign keys: PostgresTests.</summary>
    [TestFixture]
    public class GroupMembershipTests
    {
        private sealed class ListLogger : ILogger<GroupMembershipController>
        {
            public List<string> Lines { get; } = [];
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> format) =>
                Lines.Add(format(state, error));
        }

        private SplitzyContext _db = null!;
        private ListLogger _log = null!;
        private User _ann = null!, _bob = null!, _cara = null!;
        private Group _trip = null!;

        /// <summary>Ann created Trip, Bob is in it, Cara is not.</summary>
        [SetUp]
        public async Task SetUp()
        {
            _db = TestHelper.CreateTestContext();
            _log = new ListLogger();
            _ann = TestHelper.CreateTestUser("ann@x.in", "Ann Kumar");
            _bob = TestHelper.CreateTestUser("bob@x.in", "Bob");
            _cara = TestHelper.CreateTestUser("cara@x.in", "Cara");
            _db.AddRange(_ann, _bob, _cara);
            await _db.SaveChangesAsync();
            _trip = new Group { Name = "Trip", CreatedByUserId = _ann.UserId };
            _db.Add(_trip);
            await _db.SaveChangesAsync();
            foreach (var user in new[] { _ann, _bob })
            {
                _db.Add(TestHelper.CreateTestGroupMember(_trip.GroupId, user.UserId));
                _db.Add(TestHelper.CreateTestGroupBalance(_trip.GroupId, user.UserId));
            }
            await _db.SaveChangesAsync();
        }

        [TearDown]
        public void TearDown() => _db.Dispose();

        public static ISplitzyConfig Config(string jwtKey = "0123456789012345678901234567890123456789", string? inviteKey = null) =>
            Mock.Of<ISplitzyConfig>(c => c.Jwt == new JwtSettings { Key = jwtKey } &&
                                         c.InviteLinks == new InviteLinkSettings { Key = inviteKey } &&
                                         c.App == new AppSettings { FrontendBaseUrl = "https://splitzy.test/" });

        private T As<T>(T controller, User caller) where T : ControllerBase
        {
            TestHelper.SetCaller(controller, caller.UserId);
            return controller;
        }

        private GroupMembershipController Membership(User caller, ISplitzyConfig? config = null) =>
            As(new GroupMembershipController(_db, _log, config ?? Config()), caller);

        private GroupController Groups(User caller) =>
            As(new GroupController(_db, NullLogger<GroupController>.Instance, Mock.Of<IMessageProducer>()), caller);

        private static (int Status, JsonElement Body) Read(IActionResult result)
        {
            var answer = (ObjectResult)result;
            return (answer.StatusCode ?? 200, JsonSerializer.SerializeToElement(answer.Value));
        }

        private static (int, string?) StatusAndCode(IActionResult result)
        {
            var (status, body) = Read(result);
            return (status, body.TryGetProperty("Code", out var code) ? code.GetString() : null);
        }

        private async Task<string> LinkAsync(User caller) =>
            Read(await Membership(caller).GetInviteLink(_trip.GroupId)).Body.GetProperty("Token").GetString()!;

        private Task<IActionResult> Join(User caller, string token) => Membership(caller).JoinGroup(new InviteTokenRequest { Token = token });

        private Task<IActionResult> Preview(User caller, string token) => Membership(caller).PreviewInvite(new InviteTokenRequest { Token = token });

        private Task<bool> IsMemberAsync(User user) => _db.GroupMembers.AnyAsync(gm => gm.GroupId == _trip.GroupId && gm.UserId == user.UserId);

        private async Task SetBalanceAsync(User user, decimal balance)
        {
            (await _db.GroupBalances.SingleAsync(b => b.GroupId == _trip.GroupId && b.UserId == user.UserId)).NetBalance = balance;
            await _db.SaveChangesAsync();
        }

        private async Task ForgetCreatorAsync()
        {
            _trip.CreatedByUserId = null;
            await _db.SaveChangesAsync();
        }

        // ---------- the link ----------

        [Test]
        public async Task InviteLink_IsTheSameForEveryMember_AndOnlyItsHashIsStored()
        {
            var (_, body) = Read(await Membership(_ann).GetInviteLink(_trip.GroupId));
            var token = body.GetProperty("Token").GetString()!;

            Assert.That(token, Does.Match("^[A-Za-z0-9_-]{22}$"), "128 bits, URL-safe");
            Assert.That(body.GetProperty("Url").GetString(), Is.EqualTo($"https://splitzy.test/join/{token}"));
            Assert.That(await LinkAsync(_bob), Is.EqualTo(token));
            var stored = await _db.GroupInviteLinks.SingleAsync();
            Assert.That(stored.TokenHash, Is.EqualTo(JWTService.HashToken(token)));
            Assert.That(JsonSerializer.Serialize(new { stored.LinkId, stored.TokenHash }), Does.Not.Contain(token));
        }

        [Test]
        public async Task InviteLink_NeedsTheServersKey_AndIsReplacedWhenTheKeyChanges_KeepingItsLimits()
        {
            var old = await LinkAsync(_ann);
            var link = await _db.GroupInviteLinks.SingleAsync();
            var expires = DateTime.UtcNow.AddDays(1);
            (link.ExpiresAt, link.MaxUses, link.UseCount) = (expires, 5, 3);
            await _db.SaveChangesAsync();
            var changed = Config(new string('x', 40));

            Assert.That(Read(await Membership(_cara, changed).PreviewInvite(new InviteTokenRequest { Token = old })).Status, Is.EqualTo(200),
                "a shared link works until a member asks for the link again");
            var token = Read(await Membership(_bob, changed).GetInviteLink(_trip.GroupId)).Body.GetProperty("Token").GetString()!;

            Assert.That(token, Is.Not.EqualTo(old));
            Assert.That((link.ExpiresAt, link.MaxUses, link.UseCount), Is.EqualTo(((DateTime?)expires, (int?)5, 3)));
            Assert.That(_log.Lines.Single(), Does.Contain("replaced").And.Not.Contain(token).And.Not.Contain(old));
            Assert.That(StatusAndCode(await Join(_cara, old)), Is.EqualTo((404, "LINK_INVALID")));
            Assert.That(StatusAndCode(await Join(_cara, token)), Is.EqualTo((200, (string?)null)));
        }

        [Test]
        public async Task InviteLink_WithItsOwnKey_SurvivesAChangeOfTheJwtKey()
        {
            async Task<string?> TokenWith(ISplitzyConfig config) =>
                Read(await Membership(_ann, config).GetInviteLink(_trip.GroupId)).Body.GetProperty("Token").GetString();
            var key = new string('i', 40);

            var token = await TokenWith(Config(new string('a', 40), key));

            Assert.That(await TokenWith(Config(new string('b', 40), key)), Is.EqualTo(token));
            Assert.That(await TokenWith(Config(new string('b', 40), new string('j', 40))), Is.Not.EqualTo(token));
        }

        [Test] // Development skips the check of the keys at startup
        public async Task InviteLink_WithABlankKey_UsesTheJwtKey()
        {
            var token = await LinkAsync(_ann);
            Assert.That(Read(await Membership(_ann, Config(inviteKey: "  ")).GetInviteLink(_trip.GroupId)).Body.GetProperty("Token").GetString(), Is.EqualTo(token));
        }

        [Test]
        public async Task ResettingOften_KeepsOneRow_AndStartsAfresh()
        {
            await LinkAsync(_ann);
            var link = await _db.GroupInviteLinks.SingleAsync();
            (link.ExpiresAt, link.MaxUses, link.UseCount) = (DateTime.UtcNow.AddDays(-1), 1, 1);
            await _db.SaveChangesAsync();

            for (var i = 0; i < 5; i++)
                await Membership(_ann).ResetInviteLink(_trip.GroupId);

            link = await _db.GroupInviteLinks.SingleAsync();
            Assert.That((link.MaxUses, link.UseCount), Is.EqualTo(((int?)null, 0)));
            Assert.That(link.ExpiresAt, InSevenDays);
        }

        private static Constraint InSevenDays => Is.EqualTo(DateTime.UtcNow.AddDays(7)).Within(TimeSpan.FromMinutes(1));

        private async Task<GroupInviteLink> SetExpiryAsync(DateTime? expires)
        {
            var link = await _db.GroupInviteLinks.SingleAsync();
            link.ExpiresAt = expires;
            await _db.SaveChangesAsync();
            return link;
        }

        [Test]
        public async Task NewLink_WorksForSevenDays_AndAskingAgainDoesNotExtendIt()
        {
            var body = Read(await Membership(_ann).GetInviteLink(_trip.GroupId)).Body;
            Assert.That(body.GetProperty("ExpiresAt").GetDateTime(), InSevenDays);

            var soon = DateTime.UtcNow.AddMinutes(5);
            await SetExpiryAsync(soon);
            var again = Read(await Membership(_bob).GetInviteLink(_trip.GroupId)).Body;

            Assert.That(again.GetProperty("ExpiresAt").GetDateTime(), Is.EqualTo(soon));
            Assert.That(again.GetProperty("Token").GetString(), Is.EqualTo(body.GetProperty("Token").GetString()));
        }

        [TestCase(false)]
        [TestCase(true, Description = "the key has changed too")]
        public async Task ExpiredLink_IsReplacedForAnyMember(bool keyChanged)
        {
            var old = await LinkAsync(_ann);
            var link = await SetExpiryAsync(DateTime.UtcNow.AddSeconds(-1));
            link.UseCount = 3;
            await _db.SaveChangesAsync();
            Assert.That(StatusAndCode(await Join(_cara, old)), Is.EqualTo((410, "LINK_EXPIRED")));

            var config = keyChanged ? Config(new string('x', 40)) : Config();
            var body = Read(await Membership(_bob, config).GetInviteLink(_trip.GroupId)).Body;
            var fresh = body.GetProperty("Token").GetString()!;

            Assert.That(fresh, Is.Not.EqualTo(old));
            Assert.That(body.GetProperty("ExpiresAt").GetDateTime(), InSevenDays);
            Assert.That((link.UseCount, link.CreatedByUserId), Is.EqualTo((0, (int?)_bob.UserId)));
            Assert.That(StatusAndCode(await Join(_cara, old)), Is.EqualTo((404, "LINK_INVALID")));
            Assert.That(StatusAndCode(await Membership(_cara, config).JoinGroup(new InviteTokenRequest { Token = fresh })), Is.EqualTo((200, (string?)null)));
        }

        [Test]
        public async Task DisabledLink_StaysOff_AfterItsExpiry()
        {
            var old = await LinkAsync(_ann);
            var off = Read(await Membership(_ann).DisableInviteLink(_trip.GroupId)).Body;
            Assert.That(off.GetProperty("ExpiresAt").ValueKind, Is.EqualTo(JsonValueKind.Null));
            await SetExpiryAsync(DateTime.UtcNow.AddDays(-1));

            foreach (var member in new[] { _bob, _ann })
                Assert.That(Read(await Membership(member).GetInviteLink(_trip.GroupId)).Body.GetProperty("Enabled").GetBoolean(), Is.False);
            Assert.That(StatusAndCode(await Join(_cara, old)), Is.EqualTo((404, "LINK_INVALID")));

            var reset = Read(await Membership(_ann).ResetInviteLink(_trip.GroupId)).Body;
            Assert.That(reset.GetProperty("ExpiresAt").GetDateTime(), InSevenDays);
        }

        [Test]
        public async Task LinkWithoutAnExpiry_Works_AndGetsOneWhenNextAskedFor()
        {
            var token = await LinkAsync(_ann);
            await SetExpiryAsync(null);
            Assert.That(StatusAndCode(await Preview(_cara, token)), Is.EqualTo((200, (string?)null)));

            var body = Read(await Membership(_bob).GetInviteLink(_trip.GroupId)).Body;

            Assert.That(body.GetProperty("Token").GetString(), Is.EqualTo(token));
            Assert.That(body.GetProperty("ExpiresAt").GetDateTime(), InSevenDays);
            Assert.That(StatusAndCode(await Join(_cara, token)), Is.EqualTo((200, (string?)null)));
        }

        [TestCase("abcdefghijklmnopqrs_-1", true)]
        [TestCase("abcdefghijklmnopqrs_-", false)]
        [TestCase("abcdefghijklmnopqrs_-12", false)]
        [TestCase("abcdefghijklmnopqrs_-1\n", false)]
        [TestCase("abcdefghijklmnopqrs/+1", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void Token_MustHaveTheFormatTheServerIssues(string? token, bool valid)
        {
            var request = new InviteTokenRequest { Token = token! };
            Assert.That(Validator.TryValidateObject(request, new ValidationContext(request), null, validateAllProperties: true), Is.EqualTo(valid));
        }

        [Test]
        public async Task ResetLink_ReplacesTheOldOne()
        {
            var old = await LinkAsync(_bob);

            var fresh = Read(await Membership(_ann).ResetInviteLink(_trip.GroupId)).Body.GetProperty("Token").GetString()!;

            Assert.That(fresh, Is.Not.EqualTo(old));
            Assert.That(StatusAndCode(await Join(_cara, old)), Is.EqualTo((404, "LINK_INVALID")));
            Assert.That(StatusAndCode(await Join(_cara, fresh)), Is.EqualTo((200, (string?)null)));
        }

        [Test]
        public async Task DisabledLink_StaysOff_UntilTheCreatorResetsIt()
        {
            var old = await LinkAsync(_bob);

            Assert.That(StatusAndCode(await Membership(_ann).DisableInviteLink(_trip.GroupId)), Is.EqualTo((200, (string?)null)));

            Assert.That(StatusAndCode(await Join(_cara, old)), Is.EqualTo((404, "LINK_INVALID")));
            var asked = Read(await Membership(_bob).GetInviteLink(_trip.GroupId)).Body;
            Assert.That(asked.GetProperty("Enabled").GetBoolean(), Is.False);
            Assert.That(asked.GetProperty("Url").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(asked.GetProperty("CanManage").GetBoolean(), Is.False);
            Assert.That(Read(await Membership(_ann).ResetInviteLink(_trip.GroupId)).Body.GetProperty("Enabled").GetBoolean(), Is.True);
        }

        [Test]
        public async Task DisablingBeforeAnyLinkExists_KeepsMembersFromCreatingOne()
        {
            await Membership(_ann).DisableInviteLink(_trip.GroupId);
            Assert.That(Read(await Membership(_bob).GetInviteLink(_trip.GroupId)).Body.GetProperty("Enabled").GetBoolean(), Is.False);
        }

        [Test]
        public async Task ResetAndDisable_OnlyByTheCreator_OrAnyMemberOfAnOlderGroup()
        {
            Assert.That(StatusAndCode(await Membership(_bob).ResetInviteLink(_trip.GroupId)), Is.EqualTo((403, "NOT_ALLOWED")));
            Assert.That(StatusAndCode(await Membership(_bob).DisableInviteLink(_trip.GroupId)), Is.EqualTo((403, "NOT_ALLOWED")));

            await ForgetCreatorAsync();

            Assert.That(StatusAndCode(await Membership(_bob).ResetInviteLink(_trip.GroupId)), Is.EqualTo((200, (string?)null)));
            Assert.That(StatusAndCode(await Membership(_bob).DisableInviteLink(_trip.GroupId)), Is.EqualTo((200, (string?)null)));
        }

        [Test]
        public async Task Outsiders_GetTheSameAnswer_WhetherOrNotTheGroupExists()
        {
            foreach (var group in new[] { _trip.GroupId, 99999 })
            {
                var answers = new[]
                {
                    await Membership(_cara).GetInviteLink(group), await Membership(_cara).ResetInviteLink(group),
                    await Membership(_cara).DisableInviteLink(group), await Membership(_cara).LeaveGroup(group),
                    await Membership(_cara).RemoveMember(group, _bob.UserId)
                };
                Assert.That(answers.Select(a => Read(a)).Select(a => (a.Status, a.Body.GetProperty("Message").GetString())),
                    Is.All.EqualTo((403, "You are not in this group.")));
            }
            Assert.That(await _db.GroupInviteLinks.AnyAsync(), Is.False);
        }

        // ---------- preview and join ----------

        [Test]
        public async Task Preview_ShowsNameCreatorAndCount_AndNothingElse()
        {
            var token = await LinkAsync(_ann);

            var (status, body) = Read(await Preview(_cara, token));

            Assert.That(status, Is.EqualTo(200));
            Assert.That(body.GetRawText(), Is.EqualTo(
                """{"GroupName":"Trip","Currency":"INR","CreatorFirstName":"Ann","MemberCount":2,"AlreadyMember":false,"GroupId":null}"""));

            await ForgetCreatorAsync();
            Assert.That(Read(await Preview(_cara, token)).Body.GetProperty("CreatorFirstName").ValueKind, Is.EqualTo(JsonValueKind.Null));
            var member = Read(await Preview(_bob, token)).Body;
            Assert.That((member.GetProperty("AlreadyMember").GetBoolean(), member.GetProperty("GroupId").GetInt32()), Is.EqualTo((true, _trip.GroupId)));
        }

        [Test]
        public async Task Join_AddsAMemberWithAZeroBalance_AndShowsInTheFeed()
        {
            var (status, body) = Read(await Join(_cara, await LinkAsync(_bob)));

            Assert.That((status, body.GetProperty("GroupId").GetInt32(), body.GetProperty("AlreadyMember").GetBoolean()), Is.EqualTo((200, _trip.GroupId, false)));
            Assert.That(await IsMemberAsync(_cara), Is.True);
            Assert.That((await _db.GroupBalances.SingleAsync(b => b.UserId == _cara.UserId)).NetBalance, Is.Zero);
            Assert.That((await _db.GroupInviteLinks.SingleAsync()).UseCount, Is.EqualTo(1));

            var feed = (OkObjectResult)await As(new DashboardController(_db, Mock.Of<IMessageProducer>(), NullLogger<DashboardController>.Instance), _ann).GetRecentActivity();
            var row = ((List<RecentActivityDTO>)feed.Value!).Single();
            Assert.That((row.Actor, row.Action, row.ExpenseName, row.GroupName), Is.EqualTo(("Cara", "joined", "via link", "Trip")));
        }

        [Test]
        public async Task JoiningAgain_OrAfterBeingAddedByEmail_ChangesNothing()
        {
            var token = await LinkAsync(_ann);
            var placeholder = TestHelper.CreatePlaceholderUser("dev@x.in");
            _db.Add(placeholder);
            await _db.SaveChangesAsync();
            await Groups(_ann).AddUsersToGroup(_trip.GroupId, new AddUsersToGroupRequest { UserEmails = ["dev@x.in"] });
            await Join(_cara, token);

            // Signing up claims the placeholder's row, so this is the same user id
            foreach (var user in new[] { _cara, placeholder })
            {
                Assert.That(Read(await Join(user, token)).Body.GetProperty("AlreadyMember").GetBoolean(), Is.True);
                Assert.That(await _db.GroupMembers.CountAsync(gm => gm.UserId == user.UserId), Is.EqualTo(1));
            }
            Assert.That((await _db.GroupInviteLinks.SingleAsync()).UseCount, Is.EqualTo(1));
            Assert.That(await _db.ActivityLogs.CountAsync(), Is.EqualTo(1));
        }

        [TestCase("unknown", 404, "LINK_INVALID")]
        [TestCase("expired", 410, "LINK_EXPIRED")]
        [TestCase("used up", 410, "LINK_USED_UP")]
        [TestCase("full", 409, "GROUP_FULL")]
        public async Task LinkThatDoesNotWork_IsRefused_InPreviewAndJoin(string problem, int status, string code)
        {
            var token = await LinkAsync(_ann);
            var link = await _db.GroupInviteLinks.SingleAsync();
            if (problem == "unknown") token = "AAAAAAAAAAAAAAAAAAAAAA";
            if (problem == "expired") link.ExpiresAt = DateTime.UtcNow.AddMinutes(-1);
            if (problem == "used up") (link.MaxUses, link.UseCount) = (1, 1);
            if (problem == "full") await FillAsync(Group.MaxMembers);
            await _db.SaveChangesAsync();

            Assert.That(StatusAndCode(await Preview(_cara, token)), Is.EqualTo((status, code)));
            Assert.That(StatusAndCode(await Join(_cara, token)), Is.EqualTo((status, code)));
            Assert.That(await IsMemberAsync(_cara), Is.False);
        }

        private async Task FillAsync(int size)
        {
            var others = Enumerable.Range(0, size - 2).Select(i => TestHelper.CreateTestUser($"u{i}@x.in", $"U{i}")).ToList();
            _db.AddRange(others);
            await _db.SaveChangesAsync();
            _db.AddRange(others.Select(u => TestHelper.CreateTestGroupMember(_trip.GroupId, u.UserId)));
            await _db.SaveChangesAsync();
        }

        [Test]
        public async Task AddingByEmail_RespectsTheSameLimit()
        {
            await FillAsync(Group.MaxMembers - 1);

            var two = await Groups(_ann).AddUsersToGroup(_trip.GroupId, new AddUsersToGroupRequest { UserEmails = ["cara@x.in", "new@x.in"] });
            Assert.That((two as BadRequestObjectResult)?.Value, Is.EqualTo("A group can have at most 100 members."));
            Assert.That(_db.ChangeTracker.Entries<User>().Any(e => e.State == EntityState.Added), Is.False, "refused before new@x.in becomes a user");

            var one = await Groups(_ann).AddUsersToGroup(_trip.GroupId, new AddUsersToGroupRequest { UserEmails = ["cara@x.in"] });
            Assert.That(one, Is.InstanceOf<OkObjectResult>());

            var again = await Groups(_ann).AddUsersToGroup(_trip.GroupId, new AddUsersToGroupRequest { UserEmails = ["cara@x.in"] });
            Assert.That((again as BadRequestObjectResult)?.Value, Is.EqualTo("All provided users are already members of this group."), "also when full");
        }

        [Test]
        public async Task Logs_HaveIdsOnly_NoTokensOrEmails()
        {
            var token = await LinkAsync(_ann);
            await Join(_cara, token);
            await Membership(_cara).LeaveGroup(_trip.GroupId);
            await Membership(_ann).RemoveMember(_trip.GroupId, _bob.UserId);
            var fresh = Read(await Membership(_ann).ResetInviteLink(_trip.GroupId)).Body.GetProperty("Token").GetString()!;
            await Membership(_ann).DisableInviteLink(_trip.GroupId);

            Assert.That(_log.Lines, Has.Count.EqualTo(5));
            Assert.That(string.Join("\n", _log.Lines), Does.Not.Contain(token).And.Not.Contain(fresh).And.Not.Contain("@").And.Not.Contain("Bob"));
        }

        // ---------- leaving and removing ----------

        [TestCase(-50.5, "You owe ₹50.50 in this group. Settle up first.")]
        [TestCase(20, "You are owed ₹20.00 in this group. Settle up first.")]
        public async Task Leave_IsRefused_WithTheAmount_UntilSettled(decimal balance, string message)
        {
            await SetBalanceAsync(_bob, balance);

            var (status, body) = Read(await Membership(_bob).LeaveGroup(_trip.GroupId));

            Assert.That((status, body.GetProperty("Code").GetString(), body.GetProperty("Message").GetString(), body.GetProperty("Amount").GetDecimal()),
                Is.EqualTo((409, "BALANCE_NOT_SETTLED", message, balance)));
            Assert.That(await IsMemberAsync(_bob), Is.True);

            await SetBalanceAsync(_bob, 0);
            Assert.That(StatusAndCode(await Membership(_bob).LeaveGroup(_trip.GroupId)), Is.EqualTo((200, (string?)null)));
            Assert.That(await IsMemberAsync(_bob), Is.False);
            Assert.That(await _db.GroupBalances.AnyAsync(b => b.UserId == _bob.UserId), Is.False);
            Assert.That((await _db.ActivityLogs.SingleAsync()).ActionType, Is.EqualTo("LeaveGroup"));
        }

        [Test]
        public async Task Remove_IsRefused_WithTheAmount_UntilSettled()
        {
            await SetBalanceAsync(_bob, -50);
            var (status, body) = Read(await Membership(_ann).RemoveMember(_trip.GroupId, _bob.UserId));
            Assert.That((status, body.GetProperty("Message").GetString()), Is.EqualTo((409, "Bob owes ₹50.00 in this group. Settle up first.")));

            await SetBalanceAsync(_bob, 0);
            Assert.That(StatusAndCode(await Membership(_ann).RemoveMember(_trip.GroupId, _bob.UserId)), Is.EqualTo((200, (string?)null)));
            Assert.That(await IsMemberAsync(_bob), Is.False);
            var log = await _db.ActivityLogs.SingleAsync();
            Assert.That((log.ActionType, log.UserId, log.Description), Is.EqualTo(("RemoveMember", _ann.UserId, $"user:{_bob.UserId}")), "by id: the feed shows the current name");
            Assert.That(StatusAndCode(await Membership(_ann).RemoveMember(_trip.GroupId, _bob.UserId)), Is.EqualTo((404, "MEMBER_NOT_FOUND")));
        }

        [Test]
        public async Task Remove_OnlyByTheCreator_AndByNobodyInAnOlderGroup()
        {
            Assert.That(StatusAndCode(await Membership(_bob).RemoveMember(_trip.GroupId, _ann.UserId)), Is.EqualTo((403, "NOT_ALLOWED")));

            await ForgetCreatorAsync();

            Assert.That(StatusAndCode(await Membership(_ann).RemoveMember(_trip.GroupId, _bob.UserId)), Is.EqualTo((403, "NOT_ALLOWED")));
            Assert.That(StatusAndCode(await Membership(_ann).LeaveGroup(_trip.GroupId)), Is.EqualTo((200, (string?)null)), "anyone may leave it");
            Assert.That(StatusAndCode(await Membership(_bob).LeaveGroup(_trip.GroupId)), Is.EqualTo((409, "LAST_MEMBER")));
        }

        [Test]
        public async Task Creator_CannotLeaveOrRemoveThemself()
        {
            Assert.That(StatusAndCode(await Membership(_ann).LeaveGroup(_trip.GroupId)), Is.EqualTo((409, "CREATOR_CANNOT_LEAVE")));
            Assert.That(StatusAndCode(await Membership(_ann).RemoveMember(_trip.GroupId, _ann.UserId)), Is.EqualTo((409, "CREATOR_CANNOT_LEAVE")));
            await Membership(_bob).LeaveGroup(_trip.GroupId);
            Assert.That(StatusAndCode(await Membership(_ann).LeaveGroup(_trip.GroupId)), Is.EqualTo((409, "LAST_MEMBER")));
        }

        // ---------- a group someone has left ----------

        /// <summary>Bob pays 100 for both, Ann pays him back and he leaves. Returns the expense.</summary>
        private async Task<int> BobPaysSettlesAndLeavesAsync()
        {
            await As(new ExpenseController(_db), _bob).AddExpense(new CreateExpenseDto
            {
                GroupId = _trip.GroupId, Name = "Hotel", Amount = 100, PaidByUserId = _bob.UserId, SplitDetails = Halves()
            });
            await As(new SettleupController(_db), _ann).SettleUp(new SettleUpDTO
            {
                GroupId = _trip.GroupId, PaidByUserId = _ann.UserId, PaidToUserId = _bob.UserId, Amount = 50
            });
            Assert.That(StatusAndCode(await Membership(_bob).LeaveGroup(_trip.GroupId)), Is.EqualTo((200, (string?)null)));
            return await _db.Expenses.Select(e => e.ExpenseId).SingleAsync();
        }

        private List<SplitDetailDto> Halves() =>
            [new() { UserId = _ann.UserId, Amount = 50 }, new() { UserId = _bob.UserId, Amount = 50 }];

        [Test]
        public async Task GroupPage_StillNamesSomeoneWhoLeft()
        {
            await BobPaysSettlesAndLeavesAsync();

            var (status, body) = Read(await Groups(_ann).GetGroupOverview(_trip.GroupId));

            Assert.That(status, Is.EqualTo(200));
            Assert.That(body.GetProperty("Expenses")[0].GetProperty("PaidBy").GetString(), Is.EqualTo("Bob"));
            Assert.That(body.GetProperty("Settlements")[0].GetProperty("PaidToName").GetString(), Is.EqualTo("Bob"));
            Assert.That(body.GetProperty("Members").GetArrayLength(), Is.EqualTo(1));
            Assert.That(body.GetProperty("UserSummaries").GetArrayLength(), Is.EqualTo(1));
            Assert.That(body.GetProperty("CanRemoveMembers").GetBoolean(), Is.True);
            var summary = (GroupDTO.GroupSummaryDTO)((OkObjectResult)(await Groups(_ann).GetGroupSummary(_trip.GroupId)).Result!).Value!;
            Assert.That(summary.Settlements.Single().PaidTo, Is.EqualTo("Bob"));
        }

        [Test]
        public async Task GroupPage_NamesWhoRecordedAPayment_AlsoAfterTheyLeft()
        {
            await BobPaysSettlesAndLeavesAsync();
            var payment = await _db.Settlements.SingleAsync();
            Assert.That(payment.RecordedBy, Is.EqualTo(_ann.UserId));
            async Task<(int?, string?)> RecorderAsync()
            {
                var row = Read(await Groups(_ann).GetGroupOverview(_trip.GroupId)).Body.GetProperty("Settlements")[0];
                return (row.GetProperty("RecordedByUserId").Deserialize<int?>(), row.GetProperty("RecordedByName").GetString());
            }
            Assert.That(await RecorderAsync(), Is.EqualTo((_ann.UserId, "Ann Kumar")));

            var dan = TestHelper.CreateTestUser("dan@example.com", "Dan"); // neither a member nor in the payment
            _db.Add(dan);
            await _db.SaveChangesAsync();
            payment.RecordedBy = dan.UserId;
            await _db.SaveChangesAsync();
            Assert.That(await RecorderAsync(), Is.EqualTo((dan.UserId, "Dan")));

            payment.RecordedBy = null; // from before it was stored
            await _db.SaveChangesAsync();
            Assert.That(await RecorderAsync(), Is.EqualTo(((int?)null, (string?)null)));
        }

        [Test]
        public async Task ExpenseOfSomeoneWhoLeft_CannotChange_UntilTheyAreBack()
        {
            const string refusal = "Bob is no longer in this group. Add them back to change this expense.";
            var expense = await BobPaysSettlesAndLeavesAsync();
            var update = new UpdateExpenseDto
            {
                ExpenseId = expense, GroupId = _trip.GroupId, Name = "Hotel", Amount = 40, PaidByUserId = _ann.UserId,
                SplitDetails = [new() { UserId = _ann.UserId, Amount = 40 }]
            };

            Assert.That((await As(new ExpenseController(_db), _ann).UpdateExpense(update) as BadRequestObjectResult)?.Value, Is.EqualTo(refusal));
            Assert.That((await As(new ExpenseController(_db), _ann).DeleteExpense(expense) as BadRequestObjectResult)?.Value, Is.EqualTo(refusal));
            Assert.That(await _db.GroupBalances.AnyAsync(b => b.UserId == _bob.UserId), Is.False);

            await Join(_bob, await LinkAsync(_ann));
            Assert.That(await As(new ExpenseController(_db), _ann).DeleteExpense(expense), Is.InstanceOf<OkObjectResult>());
        }

        [Test]
        public async Task RemovedMember_LosesAccessAtOnce()
        {
            var expense = await BobPaysSettlesAndLeavesAsync();

            Assert.That(await Groups(_bob).GetGroupOverview(_trip.GroupId), Is.InstanceOf<ForbidResult>());
            Assert.That((await Groups(_bob).GetGroupSummary(_trip.GroupId)).Result, Is.InstanceOf<ForbidResult>());
            Assert.That(await Groups(_bob).AddUsersToGroup(_trip.GroupId, new AddUsersToGroupRequest { UserEmails = ["cara@x.in"] }), Is.InstanceOf<ForbidResult>());
            Assert.That(await Groups(_bob).DeleteGroup(_trip.GroupId), Is.InstanceOf<ForbidResult>());
            Assert.That(await As(new ExpenseController(_db), _bob).GetExpenseDetails(expense), Is.InstanceOf<ForbidResult>());
            Assert.That(await As(new ExpenseController(_db), _bob).DeleteExpense(expense), Is.InstanceOf<ForbidResult>());
            Assert.That(StatusAndCode(await Membership(_bob).GetInviteLink(_trip.GroupId)), Is.EqualTo((403, "NOT_ALLOWED")));
        }
    }
}
