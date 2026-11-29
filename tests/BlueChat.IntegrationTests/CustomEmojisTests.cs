using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.IntegrationTests;

/// <summary>The organisation's custom emojis (T-062): the library, reactions with them, and who may add or delete them.</summary>
[Collection(StackCollection.Name)]
public sealed class CustomEmojisTests(StackFixture stack)
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 0, 0, 0, 1, 0, 0, 0, 1, 8, 6, 0, 0, 0];

    [Fact]
    public async Task People_add_emojis_react_with_them_and_admins_delete_them()
    {
        var tenant = "ce-" + Guid.NewGuid().ToString("N")[..10];
        var admin = await PersonAsync(tenant, "Admin", StackFixture.BootstrapAdmin);
        var ann = await PersonAsync(tenant, "Ann", null);
        var ben = await PersonAsync(tenant, "Ben", null);

        var party = await StackFixture.DataAsync(await UploadAsync(ann, "party-cat", Png));
        party.GetProperty("canDelete").GetBoolean().Should().BeFalse();
        var key = party.GetProperty("key").GetString()!;
        await Expect(await UploadAsync(ben, "party-cat", Png), HttpStatusCode.Conflict, "custom_emoji_name_taken");
        await Expect(await UploadAsync(ben, "Party Cat", Png), HttpStatusCode.BadRequest, "validation_failed");
        await Expect(await UploadAsync(ben, "notimage", "hello world"u8.ToArray()), HttpStatusCode.BadRequest, "custom_emoji_image_invalid");
        await Expect(await UploadAsync(ben, "huge", [.. Png, .. new byte[300 * 1024]]), HttpStatusCode.BadRequest, null);

        // Everyone in the organisation sees it; the image is served to them, typed from its bytes.
        var library = await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/emojis"));
        library.GetProperty("enabled").GetBoolean().Should().BeTrue();
        library.GetProperty("canUpload").GetBoolean().Should().BeTrue();
        library.GetProperty("emojis").EnumerateArray().Select(item => item.GetProperty("name").GetString()).Should().Equal("party-cat");
        var image = await ben.Client.GetAsync($"/api/v1/emojis/{party.GetProperty("id").GetGuid()}/image");
        image.Content.Headers.ContentType!.MediaType.Should().Be("image/png");

        // Reactions in a chat and in a channel take it; other text is not a reaction.
        var chat = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = ben.Id }))).GetProperty("id").GetGuid();
        var message = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "xin chào" }))).GetProperty("id").GetGuid();
        var reacted = await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages/{message}/reactions", new { emoji = key }));
        reacted.GetProperty("reactions")[0].GetProperty("emoji").GetString().Should().Be(key);
        await Expect(await ben.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages/{message}/reactions", new { emoji = "custom:" + Guid.NewGuid() }),
            HttpStatusCode.BadRequest, "emoji_invalid");
        var team = await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Vui", firstChannelName = "Chung", memberIds = new[] { ben.Id } }));
        var (teamId, channel) = (team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
        var post = await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{channel}/posts", new { clientMessageId = Guid.CreateVersion7(), text = "bài" }));
        var reactions = $"/api/v1/teams/{teamId}/channels/{channel}/posts/{post.GetProperty("postId").GetGuid()}/messages/{post.GetProperty("post").GetProperty("id").GetGuid()}/reactions";
        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync(reactions, new { emoji = key, present = true }));
        await Expect(await ben.Client.PutAsJsonAsync(reactions, new { emoji = "not an emoji", present = true }), HttpStatusCode.BadRequest, "validation_failed");

        // Deleting is for admins by default; it leaves the picker, old reactions still show it and can be taken away.
        await Expect(await ann.Client.DeleteAsync($"/api/v1/emojis/{party.GetProperty("id").GetGuid()}"), HttpStatusCode.Forbidden, "policy_denied");
        (await StackFixture.DataAsync(await admin.Client.GetAsync("/api/v1/emojis"))).GetProperty("emojis")[0].GetProperty("canDelete").GetBoolean().Should().BeTrue();
        await StackFixture.DataAsync(await admin.Client.DeleteAsync($"/api/v1/emojis/{party.GetProperty("id").GetGuid()}"));
        (await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/emojis"))).GetProperty("emojis").GetArrayLength().Should().Be(0);
        (await ben.Client.GetAsync($"/api/v1/emojis/{party.GetProperty("id").GetGuid()}/image")).StatusCode.Should().Be(HttpStatusCode.OK);
        await Expect(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages/{message}/reactions", new { emoji = key }), HttpStatusCode.BadRequest, "emoji_invalid");
        (await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages/{message}/reactions/remove", new { emoji = key })))
            .GetProperty("reactions").GetArrayLength().Should().Be(0);
        await StackFixture.DataAsync(await UploadAsync(ben, "party-cat", Png));

        // Another organisation sees none of it.
        var stranger = await PersonAsync("ce-" + Guid.NewGuid().ToString("N")[..10], "Stranger", null);
        (await StackFixture.DataAsync(await stranger.Client.GetAsync("/api/v1/emojis"))).GetProperty("emojis").GetArrayLength().Should().Be(0);
        (await stranger.Client.GetAsync($"/api/v1/emojis/{party.GetProperty("id").GetGuid()}/image")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_messaging_policy_turns_custom_emojis_or_uploading_off()
    {
        var tenant = "ce-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann", null);
        await StackFixture.DataAsync(await UploadAsync(ann, "wave", Png));
        await SetPolicyAsync(ann.Id, """{"allowUploadCustomEmojis":false}""");
        (await StackFixture.DataAsync(await ann.Client.GetAsync("/api/v1/emojis"))).GetProperty("canUpload").GetBoolean().Should().BeFalse();
        await Expect(await UploadAsync(ann, "smile", Png), HttpStatusCode.Forbidden, "policy_denied");
        await SetPolicyAsync(ann.Id, """{"allowCustomEmojis":false}""");
        var library = await StackFixture.DataAsync(await ann.Client.GetAsync("/api/v1/emojis"));
        library.GetProperty("enabled").GetBoolean().Should().BeFalse();
        library.GetProperty("emojis").GetArrayLength().Should().Be(0);
    }

    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(string tenant, string name, string? email)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name, email)));
        return new Person(client, (await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private static Task<HttpResponseMessage> UploadAsync(Person person, string name, byte[] content)
    {
        var body = new ByteArrayContent(content);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return person.Client.PostAsync($"/api/v1/emojis?name={Uri.EscapeDataString(name)}", body);
    }

    private async Task SetPolicyAsync(Guid userId, string settings)
    {
        Guid tenantId;
        var (lookup, read) = stack.Db();
        await using (lookup)
        {
            tenantId = await read.Users.IgnoreQueryFilters().Where(user => user.Id == userId).Select(user => user.TenantId).SingleAsync();
        }

        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            var policy = await db.Policies.FirstOrDefaultAsync(item => item.Type == PolicyType.Messaging && item.IsDefault);
            if (policy is null)
            {
                db.Policies.Add(new Policy { Type = PolicyType.Messaging, Name = "Global", IsDefault = true, Settings = settings });
            }
            else
            {
                policy.Settings = settings;
            }

            await db.SaveChangesAsync();
        }
    }

    private static async Task Expect(HttpResponseMessage response, HttpStatusCode status, string? code)
    {
        response.StatusCode.Should().Be(status, await response.Content.ReadAsStringAsync());
        if (code is not null)
        {
            (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
        }
    }
}
