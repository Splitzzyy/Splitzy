using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moq;
using splitzy_dotnet.Controllers;
using splitzy_dotnet.DTO;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Models;
using splitzy_dotnet.Services.Interfaces;
using System.Text.Json;

namespace spllitzy_dotnet_tests
{
    [TestFixture]
    public class GroupControllerTests
    {
        private SplitzyContext _context;
        private GroupController _controller;
        private Mock<ILogger<GroupController>> _mockLogger;
        private Mock<IMessageProducer> _mockMessageProducer;

        [SetUp]
        public void Setup()
        {
            _context = TestHelper.CreateTestContext();
            _mockLogger = new Mock<ILogger<GroupController>>();
            _mockMessageProducer = new Mock<IMessageProducer>();
            _mockMessageProducer.Setup(x => x.SendMessageAsync(It.IsAny<EmailMessage>())).Returns(Task.CompletedTask);

            _controller = new GroupController(_context, _mockLogger.Object, _mockMessageProducer.Object);
        }

        [TearDown]
        public void TearDown()
        {
            _context?.Dispose();
        }

        [Test]
        public async Task GetGroupSummary_WithValidGroupId_ShouldReturn200Ok()
        {
            await TestHelper.SeedTestDataAsync(_context);
            var group = _context.Groups.First();
            TestHelper.SetCaller(_controller, _context.Users.First().UserId);

            var result = await _controller.GetGroupSummary(group.GroupId);
            Assert.That(result.Result, Is.TypeOf<OkObjectResult>());
        }

        [Test]
        public async Task GetGroupSummary_WithInvalidGroupId_ShouldReturn404()
        {
            TestHelper.SetCaller(_controller, 1);

            var result = await _controller.GetGroupSummary(99999);
            Assert.That(result.Result, Is.TypeOf<NotFoundObjectResult>());
        }

        [Test]
        public async Task CreateGroup_EmailDifferentCase_AddsExistingUserAsMember()
        {
            await TestHelper.SeedTestDataAsync(_context);
            var creator = _context.Users.First(u => u.Email == "user1@example.com");
            var invited = _context.Users.First(u => u.Email == "user2@example.com");
            TestHelper.SetCaller(_controller, creator.UserId);

            var result = await _controller.CreateGroup(new GroupDTO.CreateGroupRequest
            {
                GroupName = "Trip",
                UserEmails = [" User2@Example.COM "]
            });

            Assert.That(result, Is.TypeOf<OkObjectResult>());
            var group = _context.Groups.Single(g => g.Name == "Trip");
            Assert.That(_context.GroupMembers.Any(gm => gm.GroupId == group.GroupId && gm.UserId == invited.UserId), Is.True);
            Assert.That(_context.Users.Count(u => u.Email == "user2@example.com"), Is.EqualTo(1));
        }

        [Test]
        public async Task AddUsersToGroup_EmailDifferentCase_AddsMember()
        {
            var creator = TestHelper.CreateTestUser("owner@example.com", "Owner");
            var friend = TestHelper.CreateTestUser("friend@example.com", "Friend");
            var group = TestHelper.CreateTestGroup();
            _context.AddRange(creator, friend, group);
            await _context.SaveChangesAsync();
            _context.GroupMembers.Add(TestHelper.CreateTestGroupMember(group.GroupId, creator.UserId));
            await _context.SaveChangesAsync();
            TestHelper.SetCaller(_controller, creator.UserId);

            var result = await _controller.AddUsersToGroup(group.GroupId, new AddUsersToGroupRequest
            {
                UserEmails = ["FRIEND@example.com"]
            });

            Assert.That(result, Is.TypeOf<OkObjectResult>());
            Assert.That(_context.GroupMembers.Any(gm => gm.GroupId == group.GroupId && gm.UserId == friend.UserId), Is.True);
        }

        [Test]
        public async Task CreatingChangingAndDeletingAGroup_IsLoggedWithIdsOnly()
        {
            var creator = TestHelper.CreateTestUser("ann@example.com", "Ann");
            _context.Users.Add(creator);
            await _context.SaveChangesAsync();
            TestHelper.SetCaller(_controller, creator.UserId);

            await _controller.CreateGroup(new GroupDTO.CreateGroupRequest { GroupName = "Secret trip", UserEmails = ["bob@example.com"] });
            var group = _context.Groups.Single().GroupId;
            var bob = _context.Users.Single(u => u.Email == "bob@example.com").UserId;
            await _controller.AddUsersToGroup(group, new AddUsersToGroupRequest { UserEmails = ["cara@example.com"] });
            var cara = _context.Users.Single(u => u.Email == "cara@example.com").UserId;
            await _controller.DeleteGroup(group);

            var lines = _mockLogger.Invocations.Where(i => (LogLevel)i.Arguments[0] == LogLevel.Information).Select(i => i.Arguments[2].ToString());
            Assert.That(lines, Is.EqualTo(new[]
            {
                $"Group {group} created by {creator.UserId} with users {bob}",
                $"Users added to group {group} by {creator.UserId}: {cara}",
                $"Group {group} deleted by {creator.UserId}"
            }));
            Assert.That(_context.ActivityLogs.Select(a => a.ActionType), Is.EqualTo(new[] { "DeleteGroup" }), "only the deletion is in the activity feed");
        }

        [Test]
        public async Task CreateGroup_UnknownEmail_CreatesPlaceholderMember()
        {
            await TestHelper.SeedTestDataAsync(_context);
            var creator = _context.Users.First();
            TestHelper.SetCaller(_controller, creator.UserId);

            var result = await _controller.CreateGroup(new GroupDTO.CreateGroupRequest
            {
                GroupName = "Trip",
                UserEmails = ["Newbie@Example.com"]
            });

            Assert.That(result, Is.TypeOf<OkObjectResult>());
            var placeholder = _context.Users.Single(u => u.Email == "newbie@example.com");
            Assert.That(placeholder.IsRegistered, Is.False);
            Assert.That(placeholder.IsEmailVerified, Is.False);
            Assert.That(placeholder.PasswordHash, Is.Null);
            Assert.That(placeholder.Name, Is.EqualTo("newbie"));
            var group = _context.Groups.Single(g => g.Name == "Trip");
            Assert.That(_context.GroupMembers.Count(gm => gm.GroupId == group.GroupId), Is.EqualTo(2));
            Assert.That(_context.GroupInvites.Count(), Is.EqualTo(0));
            _mockMessageProducer.Verify(x => x.SendMessageAsync(It.Is<EmailMessage>(m =>
                m.ToEmail == "newbie@example.com" && m.TemplateType == "GroupInvitation")), Times.Once);
        }

        [TestCase("", "Group name is required")]
        [TestCase("   ", "Group name is required")]
        [TestCase(null, "Group name is required")]
        public async Task CreateGroup_BlankName_Returns400(string? name, string message)
        {
            await TestHelper.SeedTestDataAsync(_context);
            TestHelper.SetCaller(_controller, _context.Users.First().UserId);
            var groupsBefore = _context.Groups.Count();

            var result = await _controller.CreateGroup(new GroupDTO.CreateGroupRequest { GroupName = name! });

            Assert.That((result as BadRequestObjectResult)?.Value, Is.EqualTo(message));
            Assert.That(_context.Groups.Count(), Is.EqualTo(groupsBefore));
        }

        [Test]
        public async Task CreateGroup_NameAt100_Accepted_101_Returns400()
        {
            await TestHelper.SeedTestDataAsync(_context);
            TestHelper.SetCaller(_controller, _context.Users.First().UserId);

            var ok = await _controller.CreateGroup(new GroupDTO.CreateGroupRequest { GroupName = new string('g', 100) });
            var tooLong = await _controller.CreateGroup(new GroupDTO.CreateGroupRequest { GroupName = new string('g', 101) });

            Assert.That(ok, Is.TypeOf<OkObjectResult>());
            Assert.That((tooLong as BadRequestObjectResult)?.Value, Is.EqualTo("Group name cannot be longer than 100 characters"));
            Assert.That(_context.Groups.Count(g => g.Name.Length > 100), Is.EqualTo(0));
        }

        [Test]
        public async Task CreateGroup_LongLocalPart_TruncatesPlaceholderNameTo100()
        {
            await TestHelper.SeedTestDataAsync(_context);
            TestHelper.SetCaller(_controller, _context.Users.First().UserId);
            var email = new string('a', 120) + "@example.com";

            var result = await _controller.CreateGroup(new GroupDTO.CreateGroupRequest
            {
                GroupName = "Trip",
                UserEmails = [email]
            });

            Assert.That(result, Is.TypeOf<OkObjectResult>());
            Assert.That(_context.Users.Single(u => u.Email == email).Name, Is.EqualTo(new string('a', 100)));
        }

        [Test]
        public async Task CreateGroup_InvalidEmail_Returns400()
        {
            await TestHelper.SeedTestDataAsync(_context);
            TestHelper.SetCaller(_controller, _context.Users.First().UserId);

            var result = await _controller.CreateGroup(new GroupDTO.CreateGroupRequest
            {
                GroupName = "Trip",
                UserEmails = ["not-an-email"]
            });

            Assert.That(result, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(_context.Groups.Any(g => g.Name == "Trip"), Is.False);
        }

        [Test]
        public async Task GetGroupOverview_PlaceholderMember_HasIsRegisteredFalse()
        {
            await TestHelper.SeedTestDataAsync(_context);
            var group = _context.Groups.First();
            var placeholder = TestHelper.CreatePlaceholderUser("pending@example.com");
            _context.Users.Add(placeholder);
            await _context.SaveChangesAsync();
            _context.GroupMembers.Add(TestHelper.CreateTestGroupMember(group.GroupId, placeholder.UserId));
            await _context.SaveChangesAsync();
            TestHelper.SetCaller(_controller, _context.Users.First().UserId);

            var result = await _controller.GetGroupOverview(group.GroupId) as OkObjectResult;

            var members = JsonSerializer.SerializeToElement(result!.Value).GetProperty("Members").EnumerateArray().ToList();
            Assert.That(members.Single(m => m.GetProperty("MemberEmail").GetString() == "pending@example.com")
                .GetProperty("IsRegistered").GetBoolean(), Is.False);
            Assert.That(members.Count(m => m.GetProperty("IsRegistered").GetBoolean()), Is.EqualTo(3));
        }

        private async Task<(Group group, User owner)> SeedOwnedGroupAsync()
        {
            var owner = TestHelper.CreateTestUser("owner@example.com", "Owner");
            var group = TestHelper.CreateTestGroup();
            _context.AddRange(owner, group);
            await _context.SaveChangesAsync();
            _context.GroupMembers.Add(TestHelper.CreateTestGroupMember(group.GroupId, owner.UserId));
            await _context.SaveChangesAsync();
            TestHelper.SetCaller(_controller, owner.UserId);
            return (group, owner);
        }

        [Test]
        public async Task AddUsersToGroup_UnknownEmail_CreatesPlaceholderMember_Returns200()
        {
            var (group, _) = await SeedOwnedGroupAsync();

            var result = await _controller.AddUsersToGroup(group.GroupId, new AddUsersToGroupRequest
            {
                UserEmails = ["newbie@example.com"]
            }) as OkObjectResult;

            Assert.That(result, Is.Not.Null);
            var placeholder = _context.Users.Single(u => u.Email == "newbie@example.com");
            Assert.That(placeholder.IsRegistered, Is.False);
            Assert.That(_context.GroupMembers.Any(gm => gm.GroupId == group.GroupId && gm.UserId == placeholder.UserId), Is.True);
            Assert.That(_context.GroupBalances.Any(b => b.GroupId == group.GroupId && b.UserId == placeholder.UserId), Is.True);
            var invited = JsonSerializer.SerializeToElement(result!.Value).GetProperty("InvitedEmails")
                .EnumerateArray().Select(e => e.GetString()).ToList();
            Assert.That(invited, Is.EqualTo(new[] { "newbie@example.com" }));
            _mockMessageProducer.Verify(x => x.SendMessageAsync(It.Is<EmailMessage>(m => m.TemplateType == "GroupInvitation")), Times.Once);
        }

        [Test]
        public async Task AddUsersToGroup_ExistingPlaceholderFromOtherGroup_ReusesUser()
        {
            var (group, _) = await SeedOwnedGroupAsync();
            _context.Users.Add(TestHelper.CreatePlaceholderUser("pending@example.com"));
            await _context.SaveChangesAsync();

            var result = await _controller.AddUsersToGroup(group.GroupId, new AddUsersToGroupRequest
            {
                UserEmails = ["pending@example.com"]
            });

            Assert.That(result, Is.TypeOf<OkObjectResult>());
            Assert.That(_context.Users.Count(u => u.Email == "pending@example.com"), Is.EqualTo(1));
        }

        [Test]
        public async Task AddUsersToGroup_PlaceholderAlreadyMember_Returns400()
        {
            var (group, _) = await SeedOwnedGroupAsync();
            var placeholder = TestHelper.CreatePlaceholderUser("pending@example.com");
            _context.Users.Add(placeholder);
            await _context.SaveChangesAsync();
            _context.GroupMembers.Add(TestHelper.CreateTestGroupMember(group.GroupId, placeholder.UserId));
            await _context.SaveChangesAsync();

            var result = await _controller.AddUsersToGroup(group.GroupId, new AddUsersToGroupRequest
            {
                UserEmails = ["pending@example.com"]
            });

            Assert.That(result, Is.TypeOf<BadRequestObjectResult>());
        }

        [Test]
        public void NormalizeEmail_TrimsAndLowercases()
        {
            Assert.That(Helper.NormalizeEmail("  Foo@X.Com "), Is.EqualTo("foo@x.com"));
        }

        [Test]
        public async Task GetGroupSummary_CallerNotMember_Returns403()
        {
            await TestHelper.SeedTestDataAsync(_context);
            var outsider = TestHelper.CreateTestUser("outsider@example.com", "Outsider");
            _context.Users.Add(outsider);
            await _context.SaveChangesAsync();
            TestHelper.SetCaller(_controller, outsider.UserId);

            var result = await _controller.GetGroupSummary(_context.Groups.First().GroupId);
            Assert.That(result.Result, Is.TypeOf<ForbidResult>());
        }

        // #232: new groups remember their creator, who alone may delete them; older groups have none (null)
        [TestCase("creator", 200)]
        [TestCase("someone else", 403)]
        [TestCase("nobody", 200)]
        public async Task DeleteGroup_OnlyByTheCreator_WhenKnown(string createdBy, int status)
        {
            var (me, other) = (TestHelper.CreateTestUser("me@example.com"), TestHelper.CreateTestUser("other@example.com"));
            _context.AddRange(me, other);
            await _context.SaveChangesAsync();
            TestHelper.SetCaller(_controller, other.UserId);
            await _controller.CreateGroup(new GroupDTO.CreateGroupRequest { GroupName = "Trip", UserEmails = ["me@example.com"] });
            var group = _context.Groups.Single();
            Assert.That(group.CreatedByUserId, Is.EqualTo(other.UserId));
            if (createdBy != "someone else")
                group.CreatedByUserId = createdBy == "creator" ? me.UserId : null;
            await _context.SaveChangesAsync();
            TestHelper.SetCaller(_controller, me.UserId);

            var overview = JsonSerializer.SerializeToElement(((OkObjectResult)await _controller.GetGroupOverview(group.GroupId)).Value);
            var result = (ObjectResult)await _controller.DeleteGroup(group.GroupId);

            Assert.That(result.StatusCode, Is.EqualTo(status));
            Assert.That(overview.GetProperty("CanDelete").GetBoolean(), Is.EqualTo(status == 200), "what the clients go by");
            Assert.That(_context.Groups.Any(), Is.EqualTo(status == 403));
            if (status == 403)
                Assert.That(((ApiResponse<object>)result.Value!).Message, Does.Contain("created this group"));
        }

        [Test]
        public async Task DeleteGroup_CallerNotMember_Returns403()
        {
            await TestHelper.SeedTestDataAsync(_context);
            var outsider = TestHelper.CreateTestUser("outsider@example.com", "Outsider");
            _context.Users.Add(outsider);
            await _context.SaveChangesAsync();
            TestHelper.SetCaller(_controller, outsider.UserId);

            var result = await _controller.DeleteGroup(_context.Groups.First().GroupId);

            Assert.That(result, Is.TypeOf<ForbidResult>());
            Assert.That(_context.Groups.Count(), Is.EqualTo(1));
        }

        // ---------- #255: who pays whom, category and the caller's share ----------

        /// <summary>A group of this many people; the first one is the caller. Returns their ids in that order.</summary>
        private async Task<(int Group, int[] People)> SeedGroupOfAsync(int count)
        {
            var group = TestHelper.CreateTestGroup("Trip");
            var users = Enumerable.Range(0, count).Select(i => TestHelper.CreateTestUser($"p{i}@example.com", $"P{i}")).ToList();
            _context.Add(group);
            _context.AddRange(users);
            await _context.SaveChangesAsync();
            _context.AddRange(users.Select(u => TestHelper.CreateTestGroupMember(group.GroupId, u.UserId)));
            await _context.SaveChangesAsync();
            TestHelper.SetCaller(_controller, users[0].UserId);
            return (group.GroupId, [.. users.Select(u => u.UserId)]);
        }

        private async Task AddExpenseAsync(int group, (int User, decimal Paid)[] payers, params (int User, decimal Share)[] shares)
        {
            var expenses = new ExpenseController(_context);
            TestHelper.SetCaller(expenses, payers[0].User);
            Assert.That(await expenses.AddExpense(new CreateExpenseDto
            {
                GroupId = group, Name = "Dinner", Amount = payers.Sum(p => p.Paid), PaidByUserId = payers[0].User, Category = ExpenseCategory.Food,
                Payments = [.. payers.Select(p => new SplitDetailDto { UserId = p.User, Amount = p.Paid })],
                SplitDetails = [.. shares.Select(s => new SplitDetailDto { UserId = s.User, Amount = s.Share })]
            }), Is.TypeOf<OkObjectResult>());
        }

        private async Task<JsonElement> OverviewAsync(int group, int? limit = null) =>
            JsonSerializer.SerializeToElement(((OkObjectResult)await _controller.GetGroupOverview(group, limit)).Value);

        [TestCase(2)]
        [TestCase(4)]
        public async Task GroupOverview_Debts_SettleTheGroupToThePaisa(int count)
        {
            var (group, people) = await SeedGroupOfAsync(count);
            foreach (var payer in people)
                await AddExpenseAsync(group, [(payer, 100m)], [.. people.Take(3).Select(p => (p, 100m / Math.Min(count, 3)))]);

            var overview = await OverviewAsync(group);

            var left = overview.GetProperty("UserSummaries").EnumerateArray()
                .ToDictionary(u => u.GetProperty("UserId").GetInt32(), u => (Name: u.GetProperty("Name").GetString(), Balance: u.GetProperty("Balance").GetDecimal()));
            var debts = overview.GetProperty("Debts").EnumerateArray().ToList();
            Assert.That(debts, count == 2 ? Is.Empty : Is.Not.Empty);
            foreach (var debt in debts)
            {
                var (from, to, amount) = (debt.GetProperty("FromUserId").GetInt32(), debt.GetProperty("ToUserId").GetInt32(), debt.GetProperty("Amount").GetDecimal());
                Assert.That(amount, Is.GreaterThan(0));
                Assert.That((debt.GetProperty("FromName").GetString(), debt.GetProperty("ToName").GetString()), Is.EqualTo((left[from].Name, left[to].Name)));
                left[from] = (left[from].Name, left[from].Balance + amount);
                left[to] = (left[to].Name, left[to].Balance - amount);
            }
            Assert.That(left.Values.Select(l => l.Balance), Is.All.EqualTo(0m));
        }

        [Test]
        public async Task GroupOverview_Debts_AreTheDashboards_ForEveryMember_AlsoWithEqualAmounts()
        {
            var (group, people) = await SeedGroupOfAsync(4);
            // Two owe the same and two get the same, stored in another order than the members
            foreach (var (person, balance) in people.Zip([-20m, 20m, -20m, 20m]).Reverse())
            {
                _context.Add(TestHelper.CreateTestGroupBalance(group, person, balance));
                await _context.SaveChangesAsync();
            }

            var debts = (await OverviewAsync(group)).GetProperty("Debts").EnumerateArray()
                .Select(d => (From: d.GetProperty("FromUserId").GetInt32(), To: d.GetProperty("ToUserId").GetInt32(), Amount: d.GetProperty("Amount").GetDecimal())).ToList();

            Assert.That(debts, Is.EqualTo(new[] { (people[0], people[1], 20m), (people[2], people[3], 20m) }));
            var dashboard = new DashboardController(_context, _mockMessageProducer.Object, new Mock<ILogger<DashboardController>>().Object);
            foreach (var person in people)
            {
                TestHelper.SetCaller(dashboard, person);
                var home = (UserDTO)((OkObjectResult)(await dashboard.GetDashboard()).Result!).Value!;
                Assert.That(home.OweTo.Select(p => (person, p.Id, p.Amount)), Is.EqualTo(debts.Where(d => d.From == person)));
                Assert.That(home.OwedFrom.Select(p => (p.Id, person, p.Amount)), Is.EqualTo(debts.Where(d => d.To == person)));
            }
        }

        [Test]
        public async Task GroupOverview_YourShareAndCategory()
        {
            var (group, people) = await SeedGroupOfAsync(3);
            var (me, bob, cara) = (people[0], people[1], people[2]);
            await AddExpenseAsync(group, [(bob, 60m), (me, 40m)], (me, 70m), (bob, 30m)); // paid part
            await AddExpenseAsync(group, [(bob, 100m)], (me, 33.34m), (bob, 33.33m), (cara, 33.33m)); // paid nothing
            await AddExpenseAsync(group, [(bob, 50m)], (bob, 25m), (cara, 25m)); // not part of it
            await AddExpenseAsync(group, [(me, 10m)], (bob, 5m), (cara, 5m)); // paid, but no share

            var expenses = (await OverviewAsync(group)).GetProperty("Expenses").EnumerateArray().OrderBy(e => e.GetProperty("ExpenseId").GetInt32()).ToList();

            decimal[] Values(string field) => [.. expenses.Select(e => e.GetProperty(field).GetDecimal())];
            Assert.That(Values("YourShare"), Is.EqualTo(new[] { 70m, 33.34m, 0m, 0m }));
            Assert.That(Values("YouOwe"), Is.EqualTo(new[] { 30m, 33.34m, 0m, 0m }), "unchanged: share minus paid");
            Assert.That(Values("YouLent"), Is.EqualTo(new[] { 0m, 0m, 0m, 10m }));
            Assert.That(expenses.Select(e => e.GetProperty("Category").GetInt32()), Is.All.EqualTo(1));
        }

        [Test]
        public async Task GroupOverview_Debts_DoNotDependOnThePage()
        {
            var (group, people) = await SeedGroupOfAsync(3);
            foreach (var payer in people.Take(2))
                await AddExpenseAsync(group, [(payer, 100m)], (people[2], 100m));

            var (all, page) = (await OverviewAsync(group), await OverviewAsync(group, limit: 1));

            Assert.That(page.GetProperty("Expenses").GetArrayLength(), Is.EqualTo(1));
            Assert.That(page.GetProperty("Debts").GetArrayLength(), Is.EqualTo(2));
            Assert.That(page.GetProperty("Debts").GetRawText(), Is.EqualTo(all.GetProperty("Debts").GetRawText()));
        }
    }
}
