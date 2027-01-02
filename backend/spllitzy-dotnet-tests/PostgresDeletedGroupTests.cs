using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using splitzy_dotnet.Controllers;
using splitzy_dotnet.Models;
using splitzy_dotnet.Services;

namespace spllitzy_dotnet_tests
{
    /// <summary>Deleting a group hides it for 30 days: everybody sees who did it, and who may delete it can bring it back.</summary>
    public partial class PostgresTests
    {
        /// <summary>Asha's group with an expense, a payment that settles it, and an invite link.</summary>
        private async Task<(int Group, int Asha, int Ben, int Chen, int Expense, string Token)> SeedSettledAsync(HttpClient client)
        {
            var (group, asha, ben, chen) = await SeedThreeAsync();
            var expense = await AddAsync(client, asha, group, "Dinner", 100, asha, (asha, 50), (ben, 50));
            await using var db = NewContext();
            Assert.That(await As(new SettleupController(db), ben).SettleUp(Settlement(group, ben, asha, 50)), Is.InstanceOf<OkObjectResult>());
            return (group, asha, ben, chen, expense, await InviteAsync(group, asha));
        }

        private static async Task DeleteGroupAsync(HttpClient client, int caller, int group) =>
            Assert.That((await CallAsync(client, caller, HttpMethod.Delete, $"Group/DeleteGroup/{group}")).Status, Is.EqualTo(HttpStatusCode.OK));

        private static Task<(HttpStatusCode Status, JsonNode? Body)> RestoreGroupAsync(HttpClient client, int caller, int group) =>
            CallAsync(client, caller, HttpMethod.Post, $"Group/{group}/restore");

        private static async Task<List<JsonNode>> RecentAsync(HttpClient client, int caller) =>
            [.. (await CallAsync(client, caller, HttpMethod.Get, "Dashboard/recent")).Body!.AsArray().Select(row => row!)];

        private Task DeletedDaysAgoAsync(int group, double days) =>
            ExecuteAsync(_db, FormattableString.Invariant($"UPDATE groups SET deleted_at = (now() AT TIME ZONE 'utc') - interval '{days} days' WHERE group_id = {group}"));

        [Test]
        public async Task DeletedGroup_IsGoneForEveryone_AndRestoringBringsEverythingBack()
        {
            await using var factory = Api();
            using var client = Client(factory);
            var (group, asha, ben, chen, expense, token) = await SeedSettledAsync(client);
            async Task<List<string>> SeenAsync(int caller)
            {
                var seen = new List<string>();
                foreach (var path in new[] { "Dashboard/dashboard", $"Group/GetGroupOverview/{group}", $"Expense/{expense}", "User/summary" })
                {
                    var (status, body) = await CallAsync(client, caller, HttpMethod.Get, path);
                    seen.Add($"{path} {(int)status} {body?.ToJsonString()}");
                }
                return seen;
            }
            var (ashasBefore, bensBefore) = (await SeenAsync(asha), await SeenAsync(ben));
            Assert.That(ashasBefore.All(s => s.Contains(" 200 ")), Is.True, string.Join("\n", ashasBefore));

            await DeleteGroupAsync(client, asha, group);

            foreach (var caller in new[] { asha, ben })
            {
                var dashboard = (await CallAsync(client, caller, HttpMethod.Get, "Dashboard/dashboard")).Body!;
                Assert.That(dashboard["groupWiseSummary"]!.AsArray(), Is.Empty);
                var summary = (await CallAsync(client, caller, HttpMethod.Get, "User/summary")).Body!;
                Assert.That((summary["groups"]!.AsArray().Count, (decimal)summary["totalPaid"]!), Is.EqualTo((0, 0m)));
            }

            foreach (var (method, path, body) in new (HttpMethod, string, object?)[]
            {
                (HttpMethod.Get, $"Group/GetGroupOverview/{group}", null),
                (HttpMethod.Get, $"Expense/{expense}", null),
                (HttpMethod.Get, $"Expense/{expense}/history", null),
                (HttpMethod.Delete, $"Expense/DeleteExpense/{expense}", null),
                (HttpMethod.Put, "Expense/UpdateExpense", Body(expense, group, "Lunch", 10, asha, 1, [(asha, 10)])),
                (HttpMethod.Post, "Expense/AddExpense", Body(0, group, "Lunch", 10, asha, 1, [(asha, 10)])),
                (HttpMethod.Post, $"Group/AddUsersToGroup/{group}", new { userEmails = new[] { "new@x.in" } }),
                (HttpMethod.Post, $"Group/{group}/invite-link", null),
                (HttpMethod.Post, $"Group/{group}/invite-link/reset", null),
                (HttpMethod.Post, $"Group/{group}/leave", null),
                (HttpMethod.Delete, $"Group/{group}/members/{chen}", null),
                (HttpMethod.Put, $"Group/{group}/name", new { groupName = "New" }),
                (HttpMethod.Put, $"Group/{group}/currency", new { currency = "INR" }),
                (HttpMethod.Post, "Group/join/preview", new { token }),
                (HttpMethod.Post, "Group/join", new { token }),
                (HttpMethod.Delete, $"Group/DeleteGroup/{group}", null)
            })
                Assert.That((int)(await CallAsync(client, asha, method, path, body)).Status, Is.InRange(400, 404), $"{method} {path}");
            await using (var db = NewContext())
            {
                Assert.That(await As(new SettleupController(db), ben).SettleUp(Settlement(group, asha, ben, 1)), Is.InstanceOf<ForbidResult>());
                var payment = await db.Settlements.Where(s => s.GroupId == group).Select(s => s.Id).SingleAsync();
                Assert.That(Status(await As(new SettleupController(db), ben).UndoSettleUp(payment)), Is.EqualTo(404));
            }

            var (again, restored) = await RestoreGroupAsync(client, asha, group);
            Assert.That((again, (bool)restored!["restored"]!, (string?)restored["groupName"]), Is.EqualTo((HttpStatusCode.OK, true, "Goa")));
            Assert.That(await SeenAsync(asha), Is.EqualTo(ashasBefore));
            Assert.That(await SeenAsync(ben), Is.EqualTo(bensBefore));
            Assert.That((await CallAsync(client, chen, HttpMethod.Post, "Group/join/preview", new { token })).Status, Is.EqualTo(HttpStatusCode.OK), "the same invite link");
            Assert.That((bool)(await RestoreGroupAsync(client, asha, group)).Body!["restored"]!, Is.False, "twice");
        }

        [Test]
        public async Task DeletedGroup_IsOneLineInTheActivityOfItsMembers_AndOnlyWhoMayRestoreItIsTold()
        {
            await using var factory = Api();
            using var client = Client(factory);
            var (group, asha, ben, chen, _, _) = await SeedSettledAsync(client);
            var before = (await RecentAsync(client, ben)).Count;
            await DeleteGroupAsync(client, asha, group);

            static object?[] Line(JsonNode row) =>
                [(string?)row["actor"], (string?)row["action"], (string?)row["logType"], (string?)row["expenseName"], (string?)row["groupName"], (int?)row["groupId"], (int?)row["deletedGroupId"]];
            var ashas = (await RecentAsync(client, asha)).Single();
            var bens = (await RecentAsync(client, ben)).Single();
            // "Asha deleted "Goa"" in installed apps, which can't open it: no group id
            Assert.That(Line(ashas), Is.EqualTo(new object?[] { "You", "deleted", "DeleteGroup", "Goa", "Goa", null, group }));
            Assert.That(Line(bens), Is.EqualTo(new object?[] { "Asha", "deleted", "DeleteGroup", "Goa", "Goa", null, group }));
            Assert.That((DateTime)ashas["restoreUntil"]!, Is.EqualTo(DateTime.UtcNow.AddDays(30)).Within(TimeSpan.FromMinutes(1)));
            Assert.That(bens["restoreUntil"], Is.Null);
            Assert.That(await RecentAsync(client, (await AddAccountAsync("Dan")).UserId), Is.Empty);

            Assert.That((await RestoreGroupAsync(client, ben, group)).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await RestoreGroupAsync(client, (await AddAccountAsync("Dan")).UserId, group)).Status, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That((await RestoreGroupAsync(client, asha, group)).Status, Is.EqualTo(HttpStatusCode.OK));

            var rows = await RecentAsync(client, ben);
            Assert.That(rows, Has.Count.EqualTo(before + 2));
            Assert.That(Line(rows[0]), Is.EqualTo(new object?[] { "Asha", "restored", "RestoreGroup", "Goa", "Goa", group, null }));
            Assert.That(Line(rows[1]), Is.EqualTo(new object?[] { "Asha", "deleted", "DeleteGroup", "Goa", "Goa", group, null }));
            Assert.That((await RecentAsync(client, asha))[1]["restoreUntil"], Is.Null);

            await DeleteGroupAsync(client, asha, group);
            Assert.That(await RecentAsync(client, ben), Has.Count.EqualTo(1), "only the last deletion");
        }

        [Test]
        public async Task DeletedGroup_WithoutAKnownCreator_IsRestoredByAnyMember()
        {
            await using var factory = Api();
            using var client = Client(factory);
            var (asha, ben) = ((await AddAccountAsync("Asha")).UserId, (await AddAccountAsync("Ben")).UserId);
            var group = await AddGroupAsync(null, asha, ben);
            await DeleteGroupAsync(client, asha, group);

            Assert.That((await RecentAsync(client, ben)).Single()["restoreUntil"], Is.Not.Null);
            Assert.That((await RestoreGroupAsync(client, ben, group)).Status, Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public async Task DeletedGroup_After30Days_CannotBeRestored_AndIsErasedByTheCleanup()
        {
            await using var factory = Api();
            using var client = Client(factory);
            var (old, asha, _, _, _, _) = await SeedSettledAsync(client);
            var (recent, other, _, _, _, _) = await SeedSettledAsync(client);
            await DeleteGroupAsync(client, asha, old);
            await DeleteGroupAsync(client, other, recent);
            await DeletedDaysAgoAsync(old, 30.01);
            await DeletedDaysAgoAsync(recent, 29.9);

            Assert.That(await RecentAsync(client, asha), Is.Empty);
            Assert.That((await RestoreGroupAsync(client, asha, old)).Status, Is.EqualTo(HttpStatusCode.NotFound));

            await using (var db = NewContext())
                await new RefreshTokenCleanupService(db, NullLogger<RefreshTokenCleanupService>.Instance).CleanupAsync();

            await using var check = NewContext();
            foreach (var table in new[] { "groups", "group_members", "group_balances", "expenses", "settlements", "activity_log", "group_invite_links" })
            {
                var left = await check.Database.SqlQueryRaw<int>($"SELECT group_id AS \"Value\" FROM {table} WHERE group_id IN ({old}, {recent})").ToListAsync();
                Assert.That(left.Distinct(), Is.EqualTo(new[] { recent }), table);
            }
            Assert.That(await check.Users.CountAsync(u => u.UserId == asha), Is.EqualTo(1));
            Assert.That((await RestoreGroupAsync(client, other, recent)).Status, Is.EqualTo(HttpStatusCode.OK));
        }

        /// <summary>A hidden group must not keep anything of someone who deleted their account, and can still be restored without them.</summary>
        [Test]
        public async Task DeletingAnAccount_AlsoLeavesDeletedGroups()
        {
            await using var factory = Api();
            using var client = Client(factory);
            var (group, asha, ben, _, _, _) = await SeedSettledAsync(client);
            var alone = await AddGroupAsync(asha, asha);
            await ExecuteAsync(_db, $"INSERT INTO activity_log (group_id, user_id, action_type, description) VALUES ({group}, {ben}, 'RemoveMember', 'Asha')");
            await DeleteGroupAsync(client, asha, group);
            await DeleteGroupAsync(client, asha, alone);

            await using (var db = NewContext())
                Assert.That(Status(await Delete(db, asha)), Is.EqualTo(200));

            await using var check = NewContext();
            Assert.That(await check.GroupMembers.IgnoreQueryFilters().AnyAsync(gm => gm.UserId == asha), Is.False);
            Assert.That(await check.GroupBalances.AnyAsync(b => b.UserId == asha), Is.False);
            Assert.That(await check.ActivityLogs.Where(a => a.GroupId == group && a.ActionType == "RemoveMember").Select(a => a.Description).SingleAsync(),
                Is.EqualTo(ActivityLog.RemovedUser(asha)));
            Assert.That(await check.Groups.IgnoreQueryFilters().AnyAsync(g => g.GroupId == alone), Is.False, "nobody else in it");

            var line = (await RecentAsync(client, ben)).Single();
            Assert.That(((string?)line["actor"], line["restoreUntil"] != null), Is.EqualTo((User.DeletedName, true)), "the group is Ben's now");
            Assert.That((await RestoreGroupAsync(client, ben, group)).Status, Is.EqualTo(HttpStatusCode.OK));
        }

        /// <summary>The form was open, or the request already under way, when somebody deleted the group.</summary>
        [Test]
        public async Task WritesThatWaitWhileTheGroupIsDeleted_AreRefused()
        {
            await using var factory = Api();
            using var client = Client(factory);
            var (group, asha, ben, _, expense, token) = await SeedSettledAsync(client);
            var dan = (await AddAccountAsync("Dan")).UserId;

            foreach (var (what, call) in new (string, Func<SplitzyContext, Task<IActionResult>>)[]
            {
                ("add", db => Expenses(db, asha).AddExpense(Tea(group, asha, ben, null))),
                ("delete expense", db => Expenses(db, asha).DeleteExpense(expense)),
                ("settle", db => As(new SettleupController(db), ben).SettleUp(Settlement(group, asha, ben, 1))),
                ("join", db => Membership(db, dan).JoinGroup(new() { Token = token })),
                ("rename", db => Membership(db, asha).RenameGroup(group, new() { GroupName = "New" })),
                ("delete again", db => Groups(db, asha).DeleteGroup(group))
            })
            {
                await ExecuteAsync(_db, $"UPDATE groups SET deleted_at = NULL WHERE group_id = {group}");
                var result = await WhileWaitingForTheGroup(group, $"UPDATE groups SET deleted_at = now() WHERE group_id = {group}", call);
                Assert.That(result is ForbidResult ? 403 : Status(result), Is.InRange(400, 404), what);
            }

            await ExecuteAsync(_db, $"UPDATE groups SET deleted_at = NULL WHERE group_id = {group}");
            await using var check = NewContext();
            Assert.That((await check.Expenses.CountAsync(e => e.GroupId == group), await check.GroupMembers.CountAsync(gm => gm.GroupId == group)), Is.EqualTo((1, 3)));
        }
    }
}
