using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BlueChat.Domain;
using BlueChat.Infrastructure.Identity;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace BlueChat.IntegrationTests;

/// <summary>The copy of each organisation's BlueID directory (contract 3.4 and 8.5, docs/00 D83).</summary>
[Collection(StackCollection.Name)]
public sealed class DirectorySyncTests(StackFixture stack)
{
    [Fact]
    public async Task Everyone_in_the_directory_can_be_found_and_messaged_before_they_ever_sign_in()
    {
        var tid = "t-" + Guid.NewGuid().ToString("N")[..10];
        var alice = TestUser.New(tid, "Alice Directory");
        using var aliceClient = stack.Client(stack.BlueId.Token(alice));
        (await aliceClient.GetAsync("/api/v1/me")).StatusCode.Should().Be(HttpStatusCode.OK);

        var bob = Guid.NewGuid().ToString("N");
        var carol = Guid.NewGuid().ToString("N");
        var dave = Guid.NewGuid().ToString("N");
        stack.BlueId.ServeTenant(tid, "Directory Co");
        stack.BlueId.PutDirectoryUser(tid, Person(alice.Subject, "Alice Directory", "alice@dir.test"));
        stack.BlueId.PutDirectoryUser(tid, Person(bob, "Bob Wanderer", "bob@dir.test", department: "Sales"));
        stack.BlueId.PutDirectoryUser(tid, Person(carol, "Carol Wanderer", "carol@dir.test", manager: bob));
        stack.BlueId.PutDirectoryUser(tid, Person(dave, "Dave Wanderer", "dave@dir.test", type: "GUEST"));
        stack.BlueId.PutDirectoryUser(tid, Person(Guid.NewGuid().ToString("N"), "Wanderer Room", "room@dir.test", type: "RESOURCE"));

        await SyncAsync(tid);
        (await SearchAsync(aliceClient, "Wanderer")).Should().Equal("Bob Wanderer", "Carol Wanderer", "Dave Wanderer");
        var tenantId = await TenantIdAsync(tid);
        var (scope, db) = stack.Db();
        await using (scope)
        {
            var people = await db.Users.IgnoreQueryFilters().AsNoTracking().Where(u => u.TenantId == tenantId).ToListAsync();
            var bobRow = people.Single(u => u.BlueIdUserId == bob);
            bobRow.Department.Should().Be("Sales");
            people.Single(u => u.BlueIdUserId == carol).ManagerId.Should().Be(bobRow.Id);
            people.Single(u => u.BlueIdUserId == dave).IsGuest.Should().BeTrue();
            people.Should().NotContain(u => u.DisplayName == "Wanderer Room");
        }

        // Bob has never signed in, yet Alice can start a chat with him; when he signs in he is the same person.
        var bobId = (await SearchIdsAsync(aliceClient, "Bob"))[0];
        (await aliceClient.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bobId })).StatusCode.Should().Be(HttpStatusCode.OK);
        using var bobClient = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Bob Wanderer") with { Subject = bob }));
        (await StackFixture.DataAsync(await bobClient.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid().Should().Be(bobId);

        // Changes reach BlueChat with BlueID's user.* events: a new name, a locked account, a deleted person.
        stack.BlueId.PutDirectoryUser(tid, Person(bob, "Robert Wanderer", "bob@dir.test"));
        stack.BlueId.PutDirectoryUser(tid, Person(carol, "Carol Wanderer", "carol@dir.test", status: "DISABLED"));
        stack.BlueId.RemoveDirectoryUser(tid, dave);
        (await PushAsync(stack.BlueId.SecurityEvent("user.updated", tid, "user", bob, """{"changed":["displayName"]}"""))).StatusCode
            .Should().Be(HttpStatusCode.Accepted);
        (await SearchAsync(aliceClient, "Wanderer")).Should().Equal("Robert Wanderer");

        // A lost delta token means a full round: whoever BlueID no longer has is removed.
        var erin = Guid.NewGuid().ToString("N");
        stack.BlueId.PutDirectoryUser(tid, Person(erin, "Erin Wanderer", "erin@dir.test"));
        await SyncAsync(tid);
        (await SearchAsync(aliceClient, "Wanderer")).Should().Equal("Erin Wanderer", "Robert Wanderer");
        stack.BlueId.RemoveDirectoryUser(tid, erin);
        await using (var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection))
        {
            await valkey.GetDatabase().KeyDeleteAsync($"bc:directory:users:{tenantId:N}");
        }

        await SyncAsync(tid);
        (await SearchAsync(aliceClient, "Wanderer")).Should().Equal("Robert Wanderer");

        // The periodic pass: every tenant BlueID says BlueChat serves (GET /internal/v1/tenants).
        stack.BlueId.PutDirectoryUser(tid, Person(Guid.NewGuid().ToString("N"), "Frank Wanderer", "frank@dir.test"));
        await stack.Api.Services.GetRequiredService<DirectorySyncWorker>().RunAsync(CancellationToken.None);
        (await SearchAsync(aliceClient, "Wanderer")).Should().Equal("Frank Wanderer", "Robert Wanderer");
    }

    [Fact]
    public async Task An_empty_directory_does_not_shut_out_the_people_of_an_organisation()
    {
        // BUG-157: BlueID answers a full round with no one at all (its data lost, or not there yet).
        var tid = "t-" + Guid.NewGuid().ToString("N")[..10];
        using var alice = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Alice Empty")));
        (await alice.GetAsync("/api/v1/me")).StatusCode.Should().Be(HttpStatusCode.OK);
        stack.BlueId.ServeTenant(tid, "Empty Co");
        await SyncAsync(tid);
        var (scope, db) = stack.Db(await TenantIdAsync(tid));
        await using (scope)
        {
            (await db.Users.Select(u => u.Status).SingleAsync()).Should().Be(BlueChat.Domain.UserStatus.Active);
        }
    }

    private static JsonObject Person(string id, string name, string mail, string type = "MEMBER", string status = "ACTIVE", string? department = null,
        string? manager = null) => new()
        {
            ["id"] = id, ["displayName"] = name, ["userPrincipalName"] = mail, ["mail"] = mail, ["accountType"] = type, ["status"] = status,
            ["accountEnabled"] = status == "ACTIVE", ["department"] = department, ["jobTitle"] = null, ["managerId"] = manager,
        };

    private async Task SyncAsync(string tid)
    {
        await using var scope = stack.Api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<DirectorySync>().SyncTenantAsync(tid, CancellationToken.None);
    }

    private async Task<Guid> TenantIdAsync(string tid)
    {
        var (scope, db) = stack.Db();
        await using (scope)
        {
            return await db.Tenants.IgnoreQueryFilters().Where(t => t.BlueIdTenantId == tid).Select(t => t.Id).SingleAsync();
        }
    }

    private static async Task<List<string>> SearchAsync(HttpClient client, string q) =>
        (await StackFixture.DataAsync(await client.GetAsync($"/api/v1/people?q={Uri.EscapeDataString(q)}")))
        .EnumerateArray().Select(p => p.GetProperty("displayName").GetString()!).ToList();

    private static async Task<List<Guid>> SearchIdsAsync(HttpClient client, string q) =>
        (await StackFixture.DataAsync(await client.GetAsync($"/api/v1/people?q={Uri.EscapeDataString(q)}")))
        .EnumerateArray().Select(p => p.GetProperty("userId").GetGuid()).ToList();

    private async Task<HttpResponseMessage> PushAsync(string set)
    {
        using var http = stack.Client();
        using var content = new StringContent(set, Encoding.ASCII);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/secevent+jwt");
        return await http.PostAsync("/blueid/events", content);
    }
}
