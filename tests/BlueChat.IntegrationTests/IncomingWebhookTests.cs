using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BlueChat.TestSupport;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>Incoming webhooks post text and Adaptive Cards into a chat or a channel as their owner (T-210, T-042, docs/00 D48).</summary>
[Collection(StackCollection.Name)]
public sealed class IncomingWebhookTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(string tenant, string name)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)), "en");
        return new Person(client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    /// <summary>The webhook's URL as given, posted to from outside (no session); paced under the 4-a-second limit unless a burst is wanted.</summary>
    private async Task<HttpResponseMessage> PostAsync(string url, string json, bool paced = true)
    {
        if (paced)
        {
            await Task.Delay(300);
        }

        var path = new Uri(url).PathAndQuery;
        return await stack.Client(language: "en").PostAsync(path, new StringContent(json, Encoding.UTF8, "application/json"));
    }

    private static async Task<string> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()!;

    private const string Card = """
        {"type":"message","attachments":[{"contentType":"application/vnd.microsoft.card.adaptive","content":{
          "type":"AdaptiveCard","version":"1.5","$schema":"http://adaptivecards.io/schemas/adaptive-card.json",
          "body":[
            {"type":"TextBlock","text":"Build 42 failed","weight":"bolder","size":"large","onclick":"alert(1)"},
            {"type":"FactSet","facts":[{"title":"Branch","value":"main"}]},
            {"type":"RichTextBlock","inlines":[],"fallback":"drop"},
            {"type":"TextBlock","id":"more","text":"Details","isVisible":false}
          ],
          "actions":[
            {"type":"Action.OpenUrl","title":"Open","url":"https://ci.example.test/42"},
            {"type":"Action.ToggleVisibility","title":"More","targetElements":["more"]}
          ]}}]}
        """;

    [Fact]
    public async Task A_chat_webhook_posts_text_and_checked_cards_as_its_owner_via_its_name()
    {
        var tenant = "hook-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var ben = await PersonAsync(tenant, "Ben");
        var cy = await PersonAsync(tenant, "Cy");
        var chat = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/group", new { title = "Builds", participantIds = new[] { ben.Id, cy.Id } })))
            .GetProperty("id").GetGuid();
        var created = await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/webhooks", new { name = "CI", conversationId = chat }));
        var url = created.GetProperty("url").GetString()!;
        var id = created.GetProperty("id").GetGuid();
        url.Should().Contain($"/api/v1/hooks/{id:N}/");
        (await DataAsync(await ann.Client.GetAsync($"/api/v1/webhooks?conversationId={chat}"))).EnumerateArray().Single().TryGetProperty("url", out var shown)
            .Should().BeTrue();
        shown.ValueKind.Should().Be(JsonValueKind.Null, "the secret URL is shown once");

        (await PostAsync(url, """{"text":"Deploy started"}""")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await PostAsync(url, Card)).StatusCode.Should().Be(HttpStatusCode.OK);
        // The chat list says a card came last (T-359).
        var listed = (await DataAsync(await ben.Client.GetAsync("/api/v1/chats"))).EnumerateArray().Single(item => item.GetProperty("id").GetGuid() == chat);
        listed.GetProperty("lastCard").GetBoolean().Should().BeTrue();

        var messages = (await DataAsync(await ben.Client.GetAsync($"/api/v1/chats/{chat}/messages?beforeSequence=999999"))).GetProperty("messages")
            .EnumerateArray().ToList();
        var text = messages.Single(m => m.GetProperty("bodyText").GetString() == "Deploy started");
        (text.GetProperty("senderId").GetGuid(), text.GetProperty("via").GetString(), text.GetProperty("byApp").GetBoolean()).Should().Be((ann.Id, "CI", false));
        // It stays the owner's (D48): she edits its text like any of her messages (an outgoing webhook's answer is not hers, T-211).
        (await DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/messages/{text.GetProperty("id").GetGuid()}", new { text = "Deploy started (re-run)" })))
            .GetProperty("bodyText").GetString().Should().Be("Deploy started (re-run)");
        var cardMessage = messages.Single(m => m.GetProperty("card").ValueKind == JsonValueKind.Object);
        cardMessage.GetProperty("bodyText").GetString().Should().Contain("Build 42 failed").And.Contain("Branch main");
        var card = cardMessage.GetProperty("card");
        var body = card.GetProperty("body");
        body.GetArrayLength().Should().Be(3, "the unsupported element with fallback drop is dropped");
        body[0].TryGetProperty("onclick", out _).Should().BeFalse("properties outside the subset are not stored");
        body[0].GetProperty("weight").GetString().Should().Be("bolder");
        card.GetProperty("actions")[0].GetProperty("url").GetString().Should().Be("https://ci.example.test/42");

        // Outside the subset: refused with where it went wrong.
        var submit = await PostAsync(url, Card.Replace("\"Action.OpenUrl\"", "\"Action.Submit\""));
        submit.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await submit.Content.ReadAsStringAsync()).Should().Contain("card.actions[0]");
        (await PostAsync(url, Card.Replace("https://ci.example.test/42", "javascript:alert(1)"))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await PostAsync(url, """{"@type":"MessageCard","text":""}""")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await PostAsync(url, "{\"text\":\"" + new string('x', 30_000) + "\"}")).StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);

        // A wrong secret reads like no webhook; turned off it stops; deleted it is gone.
        (await PostAsync(url[..^4] + "abcd", """{"text":"x"}""")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        await DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/webhooks/{id}/enabled", new { enabled = false }));
        (await PostAsync(url, """{"text":"x"}""")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        await DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/webhooks/{id}/enabled", new { enabled = true }));
        (await ben.Client.DeleteAsync($"/api/v1/webhooks/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound, "only its owner manages it");
        (await DataAsync(await ann.Client.DeleteAsync($"/api/v1/webhooks/{id}"))).GetBoolean().Should().BeTrue();
        (await PostAsync(url, """{"text":"x"}""")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_message_card_shows_as_a_card_with_its_sections_facts_and_links()
    {
        // T-731: "Workflows webhooks support Adaptive Card and MessageCard payloads."; no HTTP POST buttons.
        var tenant = "hookmc-" + Guid.NewGuid().ToString("N")[..8];
        var ann = await PersonAsync(tenant, "Ann");
        var ben = await PersonAsync(tenant, "Ben");
        var chat = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = ben.Id }))).GetProperty("id").GetGuid();
        var url = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/webhooks", new { name = "Monitor", conversationId = chat }))).GetProperty("url").GetString()!;
        const string messageCard = """
            {"@type":"MessageCard","@context":"http://schema.org/extensions","summary":"Disk alert","themeColor":"d64545","title":"Disk almost full",
             "text":"Server **db-1** is at 92 %","sections":[{"activityTitle":"Monitoring","activitySubtitle":"just now",
             "facts":[{"name":"Host","value":"db-1"},{"name":"Used","value":"92 %"}]}],
             "potentialAction":[{"@type":"OpenUri","name":"Open dashboard","targets":[{"os":"default","uri":"https://monitor.example.test/db-1"}]},
               {"@type":"HttpPOST","name":"Acknowledge","target":"https://monitor.example.test/ack"}]}
            """;
        (await PostAsync(url, messageCard)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await PostAsync(url, $$"""{"type":"message","attachments":[{"contentType":"application/vnd.microsoft.teams.card.o365connector","content":{{messageCard}}}]}"""))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var cards = (await DataAsync(await ben.Client.GetAsync($"/api/v1/chats/{chat}/messages?beforeSequence=999999"))).GetProperty("messages")
            .EnumerateArray().Where(m => m.GetProperty("card").ValueKind == JsonValueKind.Object).ToList();
        cards.Should().HaveCount(2);
        foreach (var message in cards)
        {
            message.GetProperty("bodyText").GetString().Should().Contain("Disk almost full").And.Contain("Host db-1");
            var card = message.GetProperty("card");
            card.GetProperty("body")[0].GetProperty("text").GetString().Should().Be("Disk almost full");
            card.GetProperty("actions").GetArrayLength().Should().Be(1, "only the link: HttpPOST buttons are not supported");
            card.GetProperty("actions")[0].GetProperty("url").GetString().Should().Be("https://monitor.example.test/db-1");
        }
    }

    [Fact]
    public async Task A_channel_webhook_starts_posts_and_is_throttled_at_four_a_second()
    {
        var tenant = "hook-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var team = await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Ops", firstChannelName = "Alerts", memberIds = Array.Empty<Guid>() }));
        var (teamId, channelId) = (team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
        var url = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/webhooks", new { name = "Pager", teamId, channelId }))).GetProperty("url").GetString()!;

        // Ten at once: even split across a second boundary, each second gets at least five (> 4).
        var statuses = (await Task.WhenAll(Enumerable.Range(0, 10).Select(i => PostAsync(url, $$"""{"text":"alert {{i}}"}""", paced: false))))
            .Select(r => r.StatusCode).ToList();
        statuses.Count(s => s == HttpStatusCode.OK).Should().BeInRange(4, 8);
        statuses.Should().Contain(HttpStatusCode.TooManyRequests);
        var posts = (await DataAsync(await ann.Client.GetAsync($"/api/v1/teams/{teamId}/channels/{channelId}/posts"))).EnumerateArray().ToList();
        posts.Should().Contain(p => p.GetProperty("post").GetProperty("bodyText").GetString()!.StartsWith("alert ", StringComparison.Ordinal)
            && p.GetProperty("post").GetProperty("via").GetString() == "Pager");

        // A moderated channel (T-081): connectors post while its moderators allow them; the person rule does not apply to them.
        var news = (await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels", new { name = "News" }))).GetProperty("id").GetGuid();
        var newsUrl = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/webhooks", new { name = "Feed", teamId, channelId = news }))).GetProperty("url").GetString()!;
        var moderation = $"/api/v1/teams/{teamId}/channels/{news}/moderation";
        (await DataAsync(await ann.Client.PutAsJsonAsync(moderation, new { enabled = true, everyoneExceptGuestsCanPost = false })))
            .GetProperty("connectorsCanPost").GetBoolean().Should().BeTrue();
        await Task.Delay(1100);
        (await PostAsync(newsUrl, """{"text":"moderated news"}""")).StatusCode.Should().Be(HttpStatusCode.OK);
        await DataAsync(await ann.Client.PutAsJsonAsync(moderation, new { enabled = true, everyoneExceptGuestsCanPost = false, connectorsCanPost = false }));
        var refused = await PostAsync(newsUrl, """{"text":"not now"}""");
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "channel_connectors_moderated"));

        // Nobody else's chat or channel: a webhook can only be made where the caller may post.
        var stranger = await PersonAsync(tenant, "Stranger");
        (await stranger.Client.PostAsJsonAsync("/api/v1/webhooks", new { name = "X", teamId, channelId })).IsSuccessStatusCode.Should().BeFalse();
    }
}
