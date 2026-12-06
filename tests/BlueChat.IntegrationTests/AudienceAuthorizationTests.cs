using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Calls;
using BlueChat.Media;
using BlueChat.TestSupport;
using StackExchange.Redis;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>What the authorization review of the newer meeting features changed (BUG-079).</summary>
[Collection(StackCollection.Name)]
public sealed class AudienceAuthorizationTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(string tenant, string name)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)), "en");
        return new Person(client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private static async Task<(HttpStatusCode, string?)> RefusedAsync(HttpResponseMessage r) =>
        (r.StatusCode, (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());

    private async Task NodeUpAsync(string id)
    {
        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        await MediaNodes.ReportAsync(valkey.GetDatabase(), new MediaNodeInfo(id, $"wss://{id}.media.test/media/ws", 0, 300, DateTimeOffset.UtcNow), new Dictionary<Guid, int>());
    }

    [Fact]
    public async Task A_town_halls_audience_neither_reads_nor_writes_its_chat_nor_sees_each_other()
    {
        var tenant = "aud-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var speaker = await PersonAsync(tenant, "Speaker");
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        var meeting = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/townhalls", new
        {
            title = "All hands", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC", presenterIds = new[] { speaker.Id }, @public = false,
        }));
        var (id, chat, code) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid(), meeting.GetProperty("joinCode").GetString()!);
        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "organisers only", importance = 0 }));
        await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/meetings/by-code/{code}/join", new { }));
        await DataAsync(await bob.Client.PostAsJsonAsync($"/api/v1/meetings/by-code/{code}/join", new { }));

        (await DataAsync(await ann.Client.GetAsync($"/api/v1/chats/{chat}/messages?beforeSequence=999999"))).GetProperty("messages").GetArrayLength().Should().Be(0);
        (await RefusedAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "hi", importance = 0 })))
            .Should().Be((HttpStatusCode.Forbidden, "audience_chat_disabled"));
        var members = (await DataAsync(await ann.Client.GetAsync($"/api/v1/chats/{chat}/members"))).EnumerateArray().Select(m => m.GetProperty("userId").GetGuid()).ToList();
        members.Should().Contain([org.Id, speaker.Id, ann.Id]).And.NotContain(bob.Id);
        (await DataAsync(await ann.Client.GetAsync($"/api/v1/meetings/{id}"))).GetProperty("invitees").EnumerateArray()
            .Select(i => i.GetProperty("userId").GetGuid()).Should().NotContain(speaker.Id, "the audience sees itself among the invitees only");

        // Nobody in the audience pulls others into the event.
        await NodeUpAsync("node-aud");
        var callId = (await DataAsync(await speaker.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }))).GetProperty("id").GetGuid();
        await DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{id}/townhall/start", null));
        await DataAsync(await ann.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        var carol = await PersonAsync(tenant, "Carol");
        (await RefusedAsync(await ann.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/participants", new { userId = carol.Id })))
            .Should().Be((HttpStatusCode.Forbidden, "call_invite_forbidden"));
    }

    [Fact]
    public async Task A_role_the_organiser_sets_in_the_meeting_survives_a_new_ticket()
    {
        var tenant = "aud-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        await NodeUpAsync("node-role");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Review", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = an.Id, required = true } },
        }));
        var chat = created.GetProperty("meeting").GetProperty("conversationId").GetGuid();
        var callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }))).GetProperty("id").GetGuid();
        ((CallRole)(await DataAsync(await an.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).GetProperty("role").GetInt32()).Should().Be(CallRole.Presenter);
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/participants/{an.Id}/role", new { role = (int)CallRole.Attendee }));
        var again = await DataAsync(await an.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        ((CallRole)again.GetProperty("role").GetInt32()).Should().Be(CallRole.Attendee, "a new ticket keeps the role the organiser set");
    }

    [Fact]
    public async Task Cancelling_a_colleagues_webinar_seat_takes_away_the_way_in()
    {
        var tenant = "aud-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var dan = await PersonAsync(tenant, "Dan");
        var meeting = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/webinars", new
        {
            title = "Internal talk", startAt = DateTimeOffset.UtcNow.AddDays(1), endAt = DateTimeOffset.UtcNow.AddDays(1).AddHours(1), timeZone = "UTC",
            presenterIds = Array.Empty<Guid>(),
            settings = new { @public = false, capacity = (int?)null, requireApproval = false, waitlist = false, questions = Array.Empty<object>(), registrationOpen = true },
        }));
        var (id, code) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("joinCode").GetString());
        await DataAsync(await dan.Client.PostAsJsonAsync($"/api/v1/webinars/{code}/register", new { }));
        await DataAsync(await dan.Client.GetAsync($"/api/v1/meetings/{id}"));
        var registration = (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/webinar/registrations"))).EnumerateArray().Single().GetProperty("id").GetGuid();
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/webinar/registrations/{registration}", new { status = (int)RegistrationStatus.Cancelled }));
        (await dan.Client.GetAsync($"/api/v1/meetings/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound, "no longer invited nor in its chat");
    }
}
