using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;

namespace spllitzy_dotnet_tests
{
    /// <summary>#288: GET /api/Dashboard/recent, page by page.</summary>
    public partial class PostgresTests
    {
        private static string Key(JsonNode? row) =>
            (int?)row!["settlementId"] is { } payment ? $"payment {payment}" : (int?)row["logId"] is { } log ? $"log {log}" : $"expense {row["expenseId"]}";

        private static async Task<(List<string> Rows, string? Next)> PageAsync(HttpClient client, int caller, int limit, string? before)
        {
            var (status, body) = await CallAsync(client, caller, HttpMethod.Get, $"Dashboard/recent?limit={limit}" + (before == null ? "" : $"&before={before}"));
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            var rows = body!.AsArray();
            Assert.That(rows.SkipLast(1).Select(row => row!["next"]), Has.All.Null, "only the last row says where to go on");
            Assert.That(rows, Has.Count.LessThanOrEqualTo(limit));
            return ([.. rows.Select(Key)], (string?)rows.LastOrDefault()?["next"]);
        }

        private static async Task<List<string>> AllPagesAsync(HttpClient client, int caller, int limit, string? before = null)
        {
            var all = new List<string>();
            do
            {
                (var rows, before) = await PageAsync(client, caller, limit, before);
                Assert.That(rows, Is.Not.Empty, "there was a next page");
                all.AddRange(rows);
                Assert.That(all, Has.Count.LessThan(1000), "goes on for ever");
            } while (before != null);
            return all;
        }

        /// <summary>The whole feed of these groups, by one query.</summary>
        private async Task<List<string>> FeedAsync(params int[] groups)
        {
            await using var db = NewContext();
            return await db.Database.SqlQuery<string>($"""
                SELECT concat((ARRAY['expense', 'log', 'payment'])[kind], ' ', id) AS "Value" FROM (
                    SELECT 1 AS kind, expense_id AS id, created_at FROM expenses WHERE group_id = ANY({groups})
                    UNION ALL SELECT 2, id, created_at FROM activity_log WHERE group_id = ANY({groups}) AND action_type <> 'SettleUp' AND NOT (action_type = 'AddExpense' AND expense_id IS NOT NULL)
                    UNION ALL SELECT 3, id, created_at FROM settlements WHERE group_id = ANY({groups})) feed
                ORDER BY created_at DESC NULLS LAST, kind, id DESC
                """).ToListAsync();
        }

        /// <summary>Rows of all three kinds at each of these times; NULL is no time.</summary>
        private Task AddFeedAsync(int group, int from, int to, int perTime, params string[] times)
        {
            var at = string.Join(", ", times.Select(time => time == "NULL" ? "(NULL::timestamp)" : $"('{time}'::timestamp)"));
            return ExecuteAsync(_db, $"""
                INSERT INTO expenses (group_id, name, amount, paid_by_user_id, updated_by_userid, split_per, expense_category, created_at)
                    SELECT {group}, 'Dinner', 90, {from}, {from}, '[]', 1, t FROM (VALUES {at}) times(t), generate_series(1, {perTime});
                INSERT INTO activity_log (group_id, user_id, action_type, description, created_at)
                    SELECT {group}, {from}, 'JoinGroup', 'via link', t FROM (VALUES {at}) times(t), generate_series(1, {perTime});
                INSERT INTO settlements (group_id, paid_by, paid_to, amount, created_at)
                    SELECT {group}, {from}, {to}, 5, t FROM (VALUES {at}) times(t), generate_series(1, {perTime});
                """);
        }

        // Neighbours are one microsecond apart
        private static readonly string[] FeedTimes = ["2026-03-04 10:00:00.000002", "2026-03-04 10:00:00.000001", "2026-03-04 10:00:00", "2025-12-31 23:59:59.999999", "NULL"];

        [TestCase(1)]
        [TestCase(2)]
        [TestCase(7)]
        [TestCase(50)]
        public async Task ActivityPages_TogetherAreTheWholeFeed(int limit)
        {
            var (trip, asha, ben, chen) = await SeedThreeAsync();
            var flat = await AddGroupAsync(asha, asha, ben);
            var others = await AddGroupAsync(chen, chen, ben);
            var perTime = limit == 1 ? 2 : 3; // the API allows 60 requests a minute
            await AddFeedAsync(trip, asha, ben, perTime, FeedTimes);
            await AddFeedAsync(flat, ben, asha, perTime - 1, FeedTimes);
            await AddFeedAsync(others, chen, ben, 1, FeedTimes);
            await using var factory = Api();
            using var client = Client(factory);

            var feed = await FeedAsync(trip, flat);
            Assert.That(feed, Has.Count.EqualTo((2 * perTime - 1) * 3 * FeedTimes.Length));
            Assert.That(await AllPagesAsync(client, asha, limit), Is.EqualTo(feed));
        }

        [Test]
        public async Task ActivityPages_SkipAndRepeatNothing_WhenSomethingIsAddedInBetween()
        {
            var (group, asha, ben, _) = await SeedThreeAsync();
            await AddFeedAsync(group, asha, ben, 2, FeedTimes);
            await using var factory = Api();
            using var client = Client(factory);
            var feed = await FeedAsync(group);

            var (rows, next) = await PageAsync(client, asha, 7, null);
            await AddFeedAsync(group, asha, ben, 3, "2026-03-05 10:00:00");
            Assert.That(rows.Concat(await AllPagesAsync(client, asha, 7, next)), Is.EqualTo(feed));
        }

        [Test]
        public async Task ActivityPages_ShowOnlyTheCallersGroups_WithAnyCursor()
        {
            var (group, asha, ben, chen) = await SeedThreeAsync();
            var private_ = await AddGroupAsync(asha, asha);
            await AddFeedAsync(group, asha, ben, 1, FeedTimes);
            await AddFeedAsync(private_, asha, asha, 1, FeedTimes);
            var dan = (await AddAccountAsync("Dan")).UserId;
            await using var factory = Api();
            using var client = Client(factory);

            var (first, next) = await PageAsync(client, asha, 1, null);
            Assert.That(await AllPagesAsync(client, ben, 4, next), Is.EqualTo((await FeedAsync(group, private_)).Skip(1).Intersect(await FeedAsync(group))), "somebody else's cursor");
            Assert.That(await PageAsync(client, dan, 4, next), Is.EqualTo((new List<string>(), (string?)null)), "in no group");

            (_, next) = await PageAsync(client, chen, 2, null);
            await ExecuteAsync(_db, $"DELETE FROM group_members WHERE group_id = {group} AND user_id = {chen}");
            Assert.That(await PageAsync(client, chen, 4, next), Is.EqualTo((new List<string>(), (string?)null)), "left the group in between");
        }

        [Test]
        public async Task ActivityPages_RefuseWhatIsNoCursor_AndDontRepeatIt()
        {
            var (group, asha, ben, _) = await SeedThreeAsync();
            await AddFeedAsync(group, asha, ben, 1, FeedTimes);
            var dan = (await AddAccountAsync("Dan")).UserId;
            await using var factory = Api();
            using var client = Client(factory);
            var good = (await PageAsync(client, asha, 1, null)).Next!;
            var parts = good.Split('-');
            Assert.That(parts, Has.Length.EqualTo(3));

            foreach (var bad in new[]
            {
                "&limit=1", "", "%20", "secret", "0", "--", "1-1", $"{good}-1", $"%20{good}", $"{good}%20", $"{good}%0A", $"%2B{good}", $"-{good}",
                $"{parts[0]}-3-{parts[2]}", $"{parts[0]}--1-{parts[2]}", $"{parts[0]}-0-", $"{parts[0]}-0-0", $"{parts[0]}-0--5", $"{parts[0]}-0-2147483648", $"{parts[0]}-0-1.0", $"{parts[0]}-0-1e3",
                "315537897600000000-0-1", "9223372036854775807-0-1", "9999999999999999999999-0-1", $"{parts[0]}-0-%D9%A1", $"0{good}", $"{parts[0]}-0-01", $"{parts[0]}-00-1", "-1-0-1", $"{good}&before={good}"
            })
                foreach (var caller in new[] { asha, dan })
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, "/api/Dashboard/recent?before=" + bad);
                    request.Headers.Authorization = new("Bearer", AccessToken(caller, DateTime.UtcNow));
                    using var response = await client.SendAsync(request);
                    Assert.That((response.StatusCode, await response.Content.ReadAsStringAsync()), Is.EqualTo((HttpStatusCode.BadRequest, "Invalid cursor")), $"'{bad}'");
                }
        }

        [Test]
        public async Task ActivityPages_NeedTheSameQueries_HoweverFarBack()
        {
            var (group, asha, ben, _) = await SeedThreeAsync();
            await AddFeedAsync(group, asha, ben, 20, FeedTimes);
            await using var factory = Api();
            using var client = Client(factory);
            string? next = null;
            for (var page = 0; page < 20; page++)
                next = (await PageAsync(client, asha, 10, next)).Next;

            async Task<int> Count(string? before)
            {
                var commands = new List<string>();
                await using var db = NewContext(commands);
                await Dashboards(db, asha).GetRecentActivity(10, before);
                return commands.Count;
            }
            Assert.That(await Count(next), Is.EqualTo(await Count(null)));
            Assert.That(await Count(null), Is.EqualTo(4), "groups, expenses, logs and payments");
        }
    }
}
