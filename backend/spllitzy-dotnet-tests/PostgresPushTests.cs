using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using splitzy_dotnet.Models;
using splitzy_dotnet.Services.Interfaces;
using splitzy_dotnet.Services.Push;

namespace spllitzy_dotnet_tests
{
    /// <summary>#283: deleting and restoring an expense notifies the people on it.</summary>
    public partial class PostgresTests
    {
        /// <summary>The API with push on, and the messages it puts in the push queue.</summary>
        private (WebApplicationFactory<Program> Factory, List<string> Queued) PushApi()
        {
            var queued = new List<string>();
            _producer.Setup(p => p.SendMessageAsync(It.IsAny<PushEvent>(), It.IsAny<string>()))
                .Callback<PushEvent, string>((e, _) => { lock (queued) queued.Add(JsonSerializer.Serialize(e)); })
                .Returns(Task.CompletedTask);
            return (Api().WithWebHostBuilder(host =>
            {
                host.UseSetting("Push:Enabled", "true");
                host.UseSetting("Push:ProjectId", "test");
                host.UseSetting("Push:CredentialsFile", typeof(PostgresTests).Assembly.Location); // must exist, read only when sending
            }), queued);
        }

        /// <summary>What is sent to the phones for a queued message.</summary>
        private async Task<List<IReadOnlyDictionary<string, string>>> SentAsync(string queued, List<string>? commands = null)
        {
            var sender = new FakeFcmSender();
            await using var db = NewContext(commands ?? []);
            var retry = await new PushDispatcher(db, sender, NullLogger<PushDispatcher>.Instance)
                .DispatchAsync(JsonSerializer.Deserialize<PushEvent>(queued)!, CancellationToken.None);
            Assert.That(retry, Is.Empty);
            return [.. sender.Sent.Select(s => s.Data).OrderBy(d => int.Parse(d["userId"]))];
        }

        private async Task AddPhonesAsync(params int[] users)
        {
            await using var db = NewContext();
            db.PushDevices.AddRange(users.Select(u => new PushDevice { InstallationId = Guid.NewGuid(), UserId = u, Token = $"phone-{u}" }));
            await db.SaveChangesAsync();
        }

        [Test]
        public async Task DeletingAndRestoring_NotifiesPayersAndSharers_ButNotWhoDidIt()
        {
            var (group, asha, ben, chen) = await SeedThreeAsync();
            var dev = (await AddUsersAsync(1))[0];
            await ExecuteAsync(_db, $"INSERT INTO group_members (group_id, user_id, joined_at) VALUES ({group}, {dev}, now())");
            await AddPhonesAsync(asha, ben, chen, dev);
            var (factory, queued) = PushApi();
            await using var _ = factory;
            using var client = Client(factory);
            // Asha only paid, Ben and Chen share it, the fourth member has nothing to do with it
            var id = await AddAsync(client, asha, group, "Dinner", 900, asha, (ben, 450), (chen, 450));
            queued.Clear();

            await RemoveAsync(client, ben, id);
            var deleted = await SentAsync(queued.Single());
            Assert.That(deleted.Select(d => d["userId"]), Is.EqualTo(new[] { $"{asha}", $"{chen}" }));
            Assert.That(deleted[0].Where(d => d.Key != "eventId").Select(d => $"{d.Key}={d.Value}"), Is.EqualTo(new[]
            {
                "type=ExpenseUpdated", $"userId={asha}", "title=Goa", "body=Ben deleted Dinner · ₹900.00", $"groupId={group}", $"deletedExpenseId={id}"
            }), "the installed app shows this type, and without expenseId a tap opens the group");

            queued.Clear();
            Assert.That((await RestoreAsync(client, asha, id)).Status, Is.EqualTo(HttpStatusCode.OK));
            var restored = await SentAsync(queued.Single());
            Assert.That(restored.Select(d => d["userId"]), Is.EqualTo(new[] { $"{ben}", $"{chen}" }));
            Assert.That(restored[0].Where(d => d.Key != "eventId").Select(d => $"{d.Key}={d.Value}"), Is.EqualTo(new[]
            {
                "type=ExpenseUpdated", $"userId={ben}", "title=Goa", "body=Asha restored Dinner · ₹900.00", $"groupId={group}", $"expenseId={id}"
            }));
        }

        [Test]
        public async Task DeletedAndRestored_RespectSettingsMutesAndMembership()
        {
            var (group, asha, ben, chen) = await SeedThreeAsync();
            await AddPhonesAsync(asha, ben, chen);
            var (factory, queued) = PushApi();
            await using var _ = factory;
            using var client = Client(factory);
            var id = await AddAsync(client, asha, group, "Dinner", 900, asha, (asha, 300), (ben, 300), (chen, 300));
            queued.Clear();
            await RemoveAsync(client, asha, id);
            await RestoreAsync(client, asha, id);
            Assert.That(queued, Has.Count.EqualTo(2));

            async Task ExpectAsync(params int[] users)
            {
                foreach (var message in queued)
                    Assert.That((await SentAsync(message)).Select(d => d["userId"]), Is.EqualTo(users.Select(u => $"{u}")));
            }
            await ExpectAsync(ben, chen);
            await ExecuteAsync(_db, $"UPDATE group_members SET notifications_muted = true WHERE group_id = {group} AND user_id = {ben}");
            await ExpectAsync(chen);
            await using (var db = NewContext())
            {
                db.NotificationSettings.Add(new NotificationSettings { UserId = chen, Expenses = false });
                await db.SaveChangesAsync();
            }
            await ExpectAsync();
            await ExecuteAsync(_db, $"UPDATE group_members SET notifications_muted = false WHERE user_id = {ben}");
            await ExpectAsync(ben);
            await ExecuteAsync(_db, $"DELETE FROM group_members WHERE user_id = {ben}");
            await ExpectAsync();
        }

        [Test]
        public async Task RefusedOrRepeated_DeletesAndRestores_NotifyNobody()
        {
            var (group, asha, ben, chen) = await SeedThreeAsync();
            var outsider = (await AddUsersAsync(1))[0];
            var (factory, queued) = PushApi();
            await using var _ = factory;
            using var client = Client(factory);
            async Task<HttpStatusCode> SendAsync(int caller, HttpMethod method, string path, string? key = null)
            {
                using var request = new HttpRequestMessage(method, "/api/Expense/" + path);
                request.Headers.Authorization = new("Bearer", AccessToken(caller, DateTime.UtcNow));
                if (key != null)
                    request.Headers.Add("Idempotency-Key", key);
                using var response = await client.SendAsync(request);
                return response.StatusCode;
            }
            var id = await AddAsync(client, asha, group, "Dinner", 900, asha, (asha, 300), (ben, 300), (chen, 300));
            queued.Clear();

            Assert.That(await SendAsync(outsider, HttpMethod.Delete, $"DeleteExpense/{id}"), Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(await SendAsync(asha, HttpMethod.Post, $"{id}/restore"), Is.EqualTo(HttpStatusCode.OK), "restored: false");
            Assert.That(queued, Is.Empty);

            var (delete, restore) = (Guid.NewGuid().ToString(), Guid.NewGuid().ToString());
            for (var i = 0; i < 2; i++)
                Assert.That(await SendAsync(ben, HttpMethod.Delete, $"DeleteExpense/{id}", delete), Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await SendAsync(ben, HttpMethod.Delete, $"DeleteExpense/{id}"), Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(queued, Has.Count.EqualTo(1), "one delete");

            Assert.That(await SendAsync(outsider, HttpMethod.Post, $"{id}/restore"), Is.EqualTo(HttpStatusCode.NotFound));
            await ExecuteAsync(_db, $"DELETE FROM group_members WHERE user_id = {chen}");
            Assert.That(await SendAsync(asha, HttpMethod.Post, $"{id}/restore"), Is.EqualTo(HttpStatusCode.BadRequest), "Chen left");
            Assert.That(queued, Has.Count.EqualTo(1));
            await ExecuteAsync(_db, $"INSERT INTO group_members (group_id, user_id, joined_at) VALUES ({group}, {chen}, now())");
            for (var i = 0; i < 2; i++)
                Assert.That(await SendAsync(asha, HttpMethod.Post, $"{id}/restore", restore), Is.EqualTo(HttpStatusCode.OK));
            Assert.That(queued, Has.Count.EqualTo(2), "one restore");
        }

        [Test]
        public async Task EightDeletesAndEightRestoresAtOnce_NotifyOnceEach_AfterTheCommit()
        {
            var (group, asha, ben, _) = await SeedThreeAsync();
            var (factory, queued) = PushApi();
            await using var __ = factory;
            using var client = Client(factory);
            var id = await AddAsync(client, asha, group, "Dinner", 100, asha, (asha, 30), (ben, 70));
            queued.Clear();
            // Another connection sees only what is committed
            var there = new List<bool>();
            _producer.Setup(p => p.SendMessageAsync(It.IsAny<PushEvent>(), It.IsAny<string>())).Returns(async (PushEvent e, string _) =>
            {
                await using var db = NewContext();
                var exists = db.Expenses.Any(x => x.ExpenseId == id);
                lock (there) there.Add(exists);
            });

            var deletes = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => CallAsync(client, i % 2 == 0 ? asha : ben, HttpMethod.Delete, $"Expense/DeleteExpense/{id}")));
            Assert.That(deletes.Count(d => d.Status == HttpStatusCode.OK), Is.EqualTo(1));
            Assert.That(there, Is.EqualTo(new[] { false }));

            var restores = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => RestoreAsync(client, i % 2 == 0 ? asha : ben, id)));
            Assert.That(restores.Select(r => r.Status), Has.All.EqualTo(HttpStatusCode.OK));
            Assert.That(there, Is.EqualTo(new[] { false, true }));
        }

        [Test]
        public async Task BrokerDown_DeletesAndRestoresAnyway()
        {
            var (group, asha, ben, _) = await SeedThreeAsync();
            var (factory, _) = PushApi();
            await using var __ = factory;
            using var client = Client(factory);
            var id = await AddAsync(client, asha, group, "Dinner", 100, asha, (asha, 30), (ben, 70));
            _producer.Setup(p => p.SendMessageAsync(It.IsAny<PushEvent>(), It.IsAny<string>())).ThrowsAsync(new InvalidOperationException("broker down"));

            await RemoveAsync(client, ben, id);
            Assert.That(await BalancesAsync(group), Is.Null, "all settled");
            var (status, body) = await RestoreAsync(client, ben, id);
            Assert.That((status, (bool)body!["restored"]!), Is.EqualTo((HttpStatusCode.OK, true)));
            Assert.That(await BalancesAsync(group), Is.EqualTo($"{asha}:70.00 {ben}:-70.00"));
            _producer.Verify(p => p.SendMessageAsync(It.IsAny<PushEvent>(), It.IsAny<string>()), Times.Exactly(3), "add, delete, restore");
        }

        [Test]
        public async Task Notifying_NeedsTheSameNumberOfQueries_HoweverManyPeople()
        {
            var people = await AddUsersAsync(50);
            var group = await AddGroupAsync(people[0], [.. people]);
            await AddPhonesAsync([.. people]);
            var (factory, queued) = PushApi();
            await using var _ = factory;
            using var client = Client(factory);
            async Task<int> QueriesAsync(int count)
            {
                var id = await AddAsync(client, people[0], group, "Dinner", count * 2, people[0], [.. people.Take(count).Select(p => (p, 2m))]);
                queued.Clear();
                await RemoveAsync(client, people[0], id);
                var commands = new List<string>();
                Assert.That(await SentAsync(queued.Single(), commands), Has.Count.EqualTo(count - 1));
                return commands.Count;
            }

            Assert.That(await QueriesAsync(2), Is.EqualTo(5), "settings, members, devices, names, group");
            Assert.That(await QueriesAsync(50), Is.EqualTo(5));
        }

        /// <summary>During the rollout, pods of the version before get these messages, and the new ones get theirs.</summary>
        [Test]
        public async Task DeletedAndRestored_AreReadableForTheVersionBefore_AndItsMessagesForThisOne()
        {
            var (group, asha, ben, _) = await SeedThreeAsync();
            await AddPhonesAsync(asha, ben);
            var (factory, queued) = PushApi();
            await using var __ = factory;
            using var client = Client(factory);
            var id = await AddAsync(client, asha, group, "Dinner", 100, asha, (asha, 30), (ben, 70));
            queued.Clear();
            await RemoveAsync(client, asha, id);
            await RestoreAsync(client, asha, id);

            string[] released = ["ExpenseAdded", "ExpenseUpdated", "SettledUp", "AddedToGroup", "Reminder"];
            foreach (var (message, expenseId) in queued.Zip(new int?[] { null, id }))
            {
                var json = System.Text.Json.Nodes.JsonNode.Parse(message)!.AsObject();
                Assert.That(released, Does.Contain((string?)json["Type"]));
                Assert.That((int?)json["ExpenseId"], Is.EqualTo(expenseId), "the version before has only this to open");
                // As the version before writes it
                Assert.That(json.Remove("DeletedExpenseId") && json.Remove("Restored"), Is.True);
                Assert.That((await SentAsync(json.ToJsonString())).Single()["body"], Is.EqualTo("Asha updated Dinner · ₹100.00"));
            }
            Assert.That(queued, Has.Count.EqualTo(2));
        }
    }
}
