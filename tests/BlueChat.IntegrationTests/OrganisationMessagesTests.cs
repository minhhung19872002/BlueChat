using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using BlueChat.Infrastructure.Identity;
using BlueChat.TestSupport;
using FluentAssertions;

namespace BlueChat.IntegrationTests;

/// <summary>P-CHAT-18: the organisation's messages from BlueAdmin (its contract 2.6), per person, and what the person did with them.</summary>
[Collection(StackCollection.Name)]
public sealed class OrganisationMessagesTests(StackFixture stack)
{
    private static JsonObject Message(string id, string title, string? url = null, string? endAt = null) => new()
    {
        ["id"] = id, ["title"] = title, ["body"] = "Line one\nline two", ["buttonText"] = url is null ? null : "Open", ["buttonUrl"] = url,
        ["urgent"] = id == "m1", ["startAt"] = "2026-12-01T00:00:00Z", ["endAt"] = endAt ?? "2099-01-01T00:00:00Z",
    };

    private static async Task<List<JsonElement>> ReadAsync(HttpClient client) =>
        (await StackFixture.DataAsync(await client.GetAsync("/api/v1/me/organisation-messages"))).EnumerateArray().ToList();

    [Fact]
    public async Task Each_person_gets_their_own_messages_and_one_they_close_does_not_come_back()
    {
        var tenant = "msgs-" + Guid.NewGuid().ToString("N")[..10];
        var (annUser, bobUser) = (TestUser.New(tenant, "Ann"), TestUser.New(tenant, "Bob"));
        var guestUser = TestUser.New(tenant, "Gus") with { Guest = true };
        stack.BlueId.SetMessages(annUser.Subject, [Message("m1", "Office closed", "https://news.example/"), Message("m2", "Survey", "http://survey.example/"),
            Message("m3", "Over", endAt: "2026-12-02T00:00:00Z")]);
        stack.BlueId.SetMessages(bobUser.Subject, [Message("m4", "For Bob")]);
        stack.BlueId.SetMessages(guestUser.Subject, [Message("m5", "Not for guests")]);
        var ann = stack.Client(stack.BlueId.Token(annUser), "vi");

        var messages = await ReadAsync(ann);
        messages.Select(m => m.GetProperty("title").GetString()).Should().Equal(["Office closed", "Survey"], "one whose time is over is not shown");
        messages[0].GetProperty("buttonUrl").GetString().Should().Be("https://news.example/");
        messages[0].GetProperty("urgent").GetBoolean().Should().BeTrue();
        messages[1].GetProperty("buttonText").ValueKind.Should().Be(JsonValueKind.Null, "its address is not https");
        (await ReadAsync(stack.Client(stack.BlueId.Token(bobUser), "en"))).Select(m => m.GetProperty("title").GetString()).Should().Equal("For Bob");
        (await ReadAsync(stack.Client(stack.BlueId.Token(guestUser), "en"))).Should().BeEmpty();

        Task<HttpResponseMessage> Tell(string what) => ann.PostAsJsonAsync("/api/v1/me/organisation-messages/m1/events", new { @event = what });
        (await Tell("SHOWN")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Tell("DISMISSED")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Tell("OPENED")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ReadAsync(ann)).Select(m => m.GetProperty("title").GetString()).Should().Equal("Survey");
        stack.BlueId.MessageCalls.Where(call => call.StartsWith(annUser.Subject, StringComparison.Ordinal)).Should().Equal(
            [$"{annUser.Subject} GET ?product=CHAT&locale=vi", $"{annUser.Subject} m1 CHAT SHOWN", $"{annUser.Subject} m1 CHAT DISMISSED"], "the list is kept five minutes");
    }

    [Fact]
    public async Task BlueAdmin_not_answering_shows_nothing_and_no_error()
    {
        var user = TestUser.New("msgs-" + Guid.NewGuid().ToString("N")[..10], "Ann");
        stack.BlueId.SetMessages(user.Subject, [Message("m1", "Office closed")]);
        var ann = stack.Client(stack.BlueId.Token(user), "en");
        stack.BlueId.AdminDown = true;
        try
        {
            (await ReadAsync(ann)).Should().BeEmpty();
            (await ann.PostAsJsonAsync("/api/v1/me/organisation-messages/m1/events", new { @event = "SHOWN" })).StatusCode.Should().Be(HttpStatusCode.OK);
        }
        finally
        {
            stack.BlueId.AdminDown = false;
        }
    }

    [Fact]
    public void Reads_at_most_five_and_skips_what_has_no_title()
    {
        var items = new JsonArray(Enumerable.Range(0, 8).Select(i => (JsonNode)Message($"m{i}", i == 0 ? " " : $"Title {i}")).ToArray());
        OrganisationMessages.Parse(JsonDocument.Parse(new JsonObject { ["data"] = new JsonObject { ["items"] = items } }.ToJsonString()).RootElement).Should().HaveCount(4);
    }
}
