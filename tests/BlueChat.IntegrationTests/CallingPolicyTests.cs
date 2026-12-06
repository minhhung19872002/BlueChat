using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Calls;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>The calling policy: calling off, busy on busy (T-233, docs/00 D56).</summary>
[Collection(StackCollection.Name)]
public sealed class CallingPolicyTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(string tenant, string name, string[]? roles = null)
    {
        var user = TestUser.New(tenant, name);
        var client = stack.Client(stack.BlueId.Token(roles is null ? user : user with { Roles = roles }), "en");
        return new Person(client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage r) => (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString();

    [Fact]
    public async Task Calling_off_stops_starting_and_answering_and_busy_on_busy_answers_a_second_call_busy()
    {
        var tenant = "callpol-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        var cy = await PersonAsync(tenant, "Cy");
        var admin = await PersonAsync(tenant, "Admin", ["Chat.Admin"]);
        await using (var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection))
        {
            await MediaNodes.ReportAsync(valkey.GetDatabase(), new MediaNodeInfo("node-pol", "wss://node-pol.media.test/media/ws", 0, 300, DateTimeOffset.UtcNow),
                new Dictionary<Guid, int>());
        }

        async Task<Guid> Policy(string name, object settings, Guid user)
        {
            var id = (await DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.Calling, name, settings })))
                .GetProperty("id").GetGuid();
            await DataAsync(await admin.Client.PostAsJsonAsync($"/api/v1/admin/policies/{id}/assignments", new { userIds = new[] { user } }));
            return id;
        }

        await DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.Calling, name = "Global", settings = new { } }));
        var annBob = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        var cyBob = (await DataAsync(await cy.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();

        // Bob has busy on busy: while in Ann's call, Cy's call does not ring him and Cy is told nobody can take it.
        await Policy("Busy", new { busyOnBusy = "Enabled" }, bob.Id);
        var first = (await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{annBob}/calls", new { video = false }))).GetProperty("id").GetGuid();
        await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{first}/ticket", null));
        var busy = await cy.Client.PostAsJsonAsync($"/api/v1/chats/{cyBob}/calls", new { video = false });
        (busy.StatusCode, await CodeAsync(busy)).Should().Be((HttpStatusCode.Conflict, "call_nobody_available"));
        // The first call ends (the media node reports its room empty; here set as the sweep would).
        var tenantId = (await DataAsync(await admin.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            await db.Calls.Where(c => c.Id == first).ExecuteUpdateAsync(c => c.SetProperty(x => x.State, CallState.Ended).SetProperty(x => x.EndedAt, DateTimeOffset.UtcNow));
        }

        var second = await DataAsync(await cy.Client.PostAsJsonAsync($"/api/v1/chats/{cyBob}/calls", new { video = false }));
        ((CallResponse)second.GetProperty("participants").EnumerateArray().Single(p => p.GetProperty("userId").GetGuid() == bob.Id).GetProperty("response").GetInt32())
            .Should().Be(CallResponse.Pending, "out of the first call, he is rung again");
        await DataAsync(await cy.Client.PostAsync($"/api/v1/calls/{second.GetProperty("id").GetGuid()}/decline", null));

        // Ann's calling is turned off: she can neither start nor answer a call.
        await Policy("No calls", new { allowPrivateCalling = false }, ann.Id);
        var refused = await ann.Client.PostAsJsonAsync($"/api/v1/chats/{annBob}/calls", new { video = false });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "calling_disabled"));
        var fromBob = await bob.Client.PostAsJsonAsync($"/api/v1/chats/{annBob}/calls", new { video = false });
        (fromBob.StatusCode, await CodeAsync(fromBob)).Should().Be((HttpStatusCode.Conflict, "call_nobody_available"), "Ann cannot be rung");
    }
}
