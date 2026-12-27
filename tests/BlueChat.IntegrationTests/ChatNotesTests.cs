using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using BlueChat.Domain;
using BlueChat.Infrastructure.Activity;
using BlueChat.TestSupport;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>A group chat's shared notes (T-1023; Microsoft Support "Use collaborative notes in Microsoft Teams chats", read 2026-12-28).</summary>
[Collection(StackCollection.Name)]
public sealed class ChatNotesTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(TestUser user)
    {
        var client = stack.Client(stack.BlueId.Token(user), "en");
        return new Person(client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private static async Task<Guid> GroupAsync(Person by, params Person[] others) => (await DataAsync(await by.Client.PostAsJsonAsync("/api/v1/chats/group",
        new { title = "Launch", participantIds = others.Select(p => p.Id).ToArray() }))).GetProperty("id").GetGuid();

    private static Task<HttpResponseMessage> SaveAsync(Person person, Guid chat, string html, int baseVersion) =>
        person.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/notes", new { html, baseVersion });

    private static async Task RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string? code = null)
    {
        response.StatusCode.Should().Be(status);
        if (code is not null)
        {
            (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
        }
    }

    [Fact]
    public async Task The_people_of_a_group_chat_write_one_page_together_and_a_guest_only_reads_it()
    {
        var tenant = "cn-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(TestUser.New(tenant, "Ann"));
        var ben = await PersonAsync(TestUser.New(tenant, "Ben"));
        var gail = await PersonAsync(TestUser.New(tenant, "Gail") with { Guest = true });
        var out1 = await PersonAsync(TestUser.New(tenant, "Olga"));
        var chat = await GroupAsync(ann, ben, gail);
        var path = $"/api/v1/chats/{chat}/notes";

        (await DataAsync(await ben.Client.GetAsync(path))).GetProperty("version").GetInt32().Should().Be(0);
        var first = await DataAsync(await SaveAsync(ann, chat, "<p>Plan</p><script>alert(1)</script><ul data-type=\"taskList\"><li data-type=\"taskItem\" data-checked=\"false\"><p>Book</p></li></ul>", 0));
        first.GetProperty("version").GetInt32().Should().Be(1);
        first.GetProperty("html").GetString().Should().Contain("Plan").And.NotContain("script");

        // Ben wrote from the page as it was before: nothing of Ann's is lost.
        await RefusedAsync(await SaveAsync(ben, chat, "<p>Mine</p>", 0), HttpStatusCode.Conflict, "note_changed");
        // A tick applies to the page as it is.
        var item = Regex.Match(first.GetProperty("html").GetString()!, "<li[^>]*data-id=\"([^\"]+)\"").Groups[1].Value;
        var ticked = await DataAsync(await ben.Client.PutAsJsonAsync($"{path}/items/{item}", new { @checked = true }));
        ticked.GetProperty("html").GetString().Should().Contain("data-checked=\"true\"");
        ticked.GetProperty("version").GetInt32().Should().Be(2);
        ticked.GetProperty("updatedBy").GetGuid().Should().Be(ben.Id);
        await RefusedAsync(await ben.Client.PutAsJsonAsync($"{path}/items/{Guid.NewGuid()}", new { @checked = true }), HttpStatusCode.NotFound, "note_item_not_found");

        // "External guests can't edit notes."
        (await DataAsync(await gail.Client.GetAsync(path))).GetProperty("text").GetString().Should().Contain("Plan");
        await RefusedAsync(await SaveAsync(gail, chat, "<p>Guest</p>", 2), HttpStatusCode.Forbidden);
        await RefusedAsync(await gail.Client.PutAsJsonAsync($"{path}/items/{item}", new { @checked = false }), HttpStatusCode.Forbidden);

        // Nor, being a guest, pin a message or change the chat's tabs (BUG-374).
        var message = (await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "Hi", importance = 0 })))
            .GetProperty("id").GetGuid();
        await RefusedAsync(await gail.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/pinned-message", new { messageId = message }), HttpStatusCode.Forbidden);
        await RefusedAsync(await gail.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/tabs", new { name = "Site", url = "https://example.test/" }), HttpStatusCode.Forbidden);
        await DataAsync(await ben.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/pinned-message", new { messageId = message }));

        // Not for others, nor for someone who left; and only group chats have notes.
        await RefusedAsync(await out1.Client.GetAsync(path), HttpStatusCode.NotFound, "conversation_not_found");
        await RefusedAsync(await SaveAsync(out1, chat, "<p>x</p>", 2), HttpStatusCode.NotFound, "conversation_not_found");
        await DataAsync(await ben.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/leave", new { }));
        await RefusedAsync(await ben.Client.GetAsync(path), HttpStatusCode.NotFound, "conversation_not_found");
        var self = (await DataAsync(await ann.Client.PostAsync("/api/v1/chats/self", null))).GetProperty("id").GetGuid();
        await RefusedAsync(await ann.Client.GetAsync($"/api/v1/chats/{self}/notes"), HttpStatusCode.NotFound, "conversation_not_found");
    }

    [Fact]
    public async Task Someone_mentioned_in_the_notes_hears_once_and_is_led_to_them()
    {
        var tenant = "cm-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(TestUser.New(tenant, "Ann"));
        var ben = await PersonAsync(TestUser.New(tenant, "Ben"));
        var chat = await GroupAsync(ann, ben, await PersonAsync(TestUser.New(tenant, "Cat")));
        (await DataAsync(await ann.Client.GetAsync($"/api/v1/chats/{chat}/notes/people"))).EnumerateArray().Select(p => p.GetProperty("displayName").GetString())
            .Should().Equal("Ann", "Ben", "Cat");

        var line = $"<p><span data-type=\"mention\" data-id=\"{ben.Id}\">@x</span> writes the draft</p>";
        await DataAsync(await SaveAsync(ann, chat, line, 0));
        await DataAsync(await SaveAsync(ann, chat, line + "<p>More</p>", 1));
        var entry = (await DataAsync(await ben.Client.GetAsync("/api/v1/activity?filter=Mentions"))).EnumerateArray().Should().ContainSingle().Subject;
        entry.GetProperty("conversationId").GetGuid().Should().Be(chat);
        entry.GetProperty("messageId").ValueKind.Should().Be(JsonValueKind.Null);
        entry.GetProperty("meetingId").ValueKind.Should().Be(JsonValueKind.Null);
        entry.GetProperty("place").GetString().Should().Be("Launch");
        entry.GetProperty("preview").GetString().Should().Be("@Ben writes the draft");
        ActivityPlaces.Chat(ActivityKind.Mention, chat, null).Should().Be($"/chat?c={chat}&notes=1");
        ActivityPlaces.Chat(ActivityKind.Mention, chat, ann.Id).Should().Be($"/chat?c={chat}&m={ann.Id}");
    }
}
