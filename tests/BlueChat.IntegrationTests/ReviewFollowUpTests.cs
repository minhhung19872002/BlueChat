using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Calls;
using BlueChat.TestSupport;
using StackExchange.Redis;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>What the review of the newer meeting, Q&amp;A and compliance code changed (BUG-086).</summary>
[Collection(StackCollection.Name)]
public sealed class ReviewFollowUpTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(string tenant, string name, string[]? roles = null)
    {
        var user = TestUser.New(tenant, name);
        var client = stack.Client(stack.BlueId.Token(roles is null ? user : user with { Roles = roles }), "en");
        return new Person(client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private static async Task<(HttpStatusCode, string?)> RefusedAsync(HttpResponseMessage r) =>
        (r.StatusCode, (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());

    private async Task NodeUpAsync()
    {
        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        await MediaNodes.ReportAsync(valkey.GetDatabase(), new MediaNodeInfo("node-follow", "wss://node-follow.media.test/media/ws", 0, 300, DateTimeOffset.UtcNow),
            new Dictionary<Guid, int>());
    }

    private static object Options(Guid[] presenters, bool qaPresentersManage = false) => new
    {
        lobbyBypass = "Organization", presenters = "Specific", presenterIds = presenters, attendeeMic = true, attendeeCamera = true,
        chat = "On", reactions = true, recordAutomatically = false, locked = false, hideAttendeeNames = false, allowForwarding = true,
        qaModerated = true, qaPresentersManage,
    };

    [Fact]
    public async Task A_presenter_cannot_bring_back_someone_removed_and_a_demoted_presenter_no_longer_manages_the_qa()
    {
        var tenant = "fu-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var pat = await PersonAsync(tenant, "Pat");
        var xu = await PersonAsync(tenant, "Xu");
        await NodeUpAsync();
        var meeting = (await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Review", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = pat.Id, required = true }, new { userId = xu.Id, required = true } },
        }))).GetProperty("meeting");
        var (id, chat) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid());
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", Options([pat.Id], qaPresentersManage: true)));
        var callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        foreach (var p in new[] { org, pat, xu })
        {
            await DataAsync(await p.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        }

        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/moderate", new { action = "Remove", userIds = new[] { xu.Id } }));
        (await RefusedAsync(await pat.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/participants", new { userId = xu.Id })))
            .Should().Be((HttpStatusCode.Forbidden, "call_invite_forbidden"));
        (await RefusedAsync(await xu.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).Should().Be((HttpStatusCode.Forbidden, "call_denied"));

        // Pat manages the Q&A as a presenter; made an attendee in the meeting, no longer.
        var question = (await DataAsync(await xu.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/questions", new { text = "Why?" }))).GetProperty("id").GetGuid();
        (await DataAsync(await pat.Client.GetAsync($"/api/v1/meetings/{id}/questions"))).GetArrayLength().Should().Be(1);
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/participants/{pat.Id}/role", new { role = (int)CallRole.Attendee }));
        (await DataAsync(await pat.Client.GetAsync($"/api/v1/meetings/{id}/questions"))).GetArrayLength().Should().Be(0);
        (await RefusedAsync(await pat.Client.PostAsJsonAsync($"/api/v1/meetings/questions/{question}/moderate", new { action = "Publish" })))
            .Should().Be((HttpStatusCode.NotFound, "question_not_found"));
    }

    [Fact]
    public async Task Dlp_checks_a_polls_answers_and_forwarded_messages_and_question_floods_are_bounded()
    {
        var tenant = "fu-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        var officer = await PersonAsync(tenant, "Officer", ["Chat.ComplianceReader"]);
        var chatAB = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        var self = (await DataAsync(await ann.Client.PostAsync("/api/v1/chats/self", null))).GetProperty("id").GetGuid();
        var said = (await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{self}/messages",
            new { clientMessageId = Guid.NewGuid(), text = "card 4111 1111 1111 1111", importance = 0 }))).GetProperty("id").GetGuid();
        await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/dlp", new
        {
            name = "Cards", types = (int)SensitiveInfoTypes.CreditCard, keywords = Array.Empty<string>(), locations = (int)RetentionLocations.Chats,
        }));

        (await RefusedAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chatAB}/polls", new
        {
            clientMessageId = Guid.NewGuid(), question = "Which?", options = new[] { "none", "4111 1111 1111 1111" },
        }))).Should().Be(((HttpStatusCode)422, "dlp_blocked"));
        (await RefusedAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chatAB}/messages", new
        {
            clientMessageId = Guid.NewGuid(), text = "fyi", importance = 0, forward = new[] { new { conversationId = self, messageId = said } },
        }))).Should().Be(((HttpStatusCode)422, "dlp_blocked"));

        // Questions: 50 per person per meeting.
        var meeting = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = new string('M', 250), startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = bob.Id, required = true } },
        }))).GetProperty("meeting").GetProperty("id").GetGuid();
        for (var i = 0; i < 50; i++)
        {
            await DataAsync(await bob.Client.PostAsJsonAsync($"/api/v1/meetings/{meeting}/questions", new { text = $"q{i}" }));
        }

        (await RefusedAsync(await bob.Client.PostAsJsonAsync($"/api/v1/meetings/{meeting}/questions", new { text = "one more" })))
            .Should().Be((HttpStatusCode.Conflict, "questions_full"));

        // A long meeting title with a named breakout room stays within the chat title's length.
        await NodeUpAsync();
        var chat = (await DataAsync(await ann.Client.GetAsync($"/api/v1/meetings/{meeting}"))).GetProperty("conversationId").GetGuid();
        var callId = (await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        await DataAsync(await ann.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        var rooms = await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/meetings/{meeting}/breakouts", new { count = 1, automatic = false }));
        var room = rooms.GetProperty("rooms")[0].GetProperty("id").GetGuid();
        await DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting}/breakouts/rooms/{room}/name", new { name = new string('R', 100) }));
    }
}
