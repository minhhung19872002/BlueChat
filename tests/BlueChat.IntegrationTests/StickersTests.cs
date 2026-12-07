using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.IntegrationTests;

/// <summary>The organisation's sticker library (docs/00 D82): adding, sending one as a message, the policy, deleting.</summary>
[Collection(StackCollection.Name)]
public sealed class StickersTests(StackFixture stack)
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 0, 0, 0, 1, 0, 0, 0, 1, 8, 6, 0, 0, 0];

    [Fact]
    public async Task People_add_stickers_send_them_and_the_adder_or_an_admin_removes_them()
    {
        var tenant = "st-" + Guid.NewGuid().ToString("N")[..10];
        var admin = await PersonAsync(tenant, "Admin", StackFixture.BootstrapAdmin);
        var ann = await PersonAsync(tenant, "Ann", null);
        var ben = await PersonAsync(tenant, "Ben", null);

        var cat = await StackFixture.DataAsync(await UploadAsync(ann, " Mèo vẫy tay ", Png));
        (cat.GetProperty("name").GetString(), cat.GetProperty("canDelete").GetBoolean()).Should().Be(("Mèo vẫy tay", true));
        var key = cat.GetProperty("key").GetString()!;
        var id = cat.GetProperty("id").GetGuid();
        await Expect(await UploadAsync(ben, "Mèo vẫy tay", Png), HttpStatusCode.Conflict, "sticker_name_taken");
        await Expect(await UploadAsync(ben, new string('x', 41), Png), HttpStatusCode.BadRequest, "validation_failed");
        await Expect(await UploadAsync(ben, "chữ", "hello world"u8.ToArray()), HttpStatusCode.BadRequest, "sticker_image_invalid");

        var library = await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/stickers"));
        (library.GetProperty("enabled").GetBoolean(), library.GetProperty("canUpload").GetBoolean()).Should().Be((true, true));
        library.GetProperty("stickers")[0].GetProperty("canDelete").GetBoolean().Should().BeFalse("only the adder or an admin");
        (await ben.Client.GetAsync($"/api/v1/stickers/{id}/image")).Content.Headers.ContentType!.MediaType.Should().Be("image/png");

        // Sent as a message: one sticker kept with its name as text; a second one in the same message stays its name only.
        var chat = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = ben.Id }))).GetProperty("id").GetGuid();
        string Html(string sticker) => $"""<p><span data-type="sticker" data-id="{sticker}">Mèo vẫy tay</span></p>""";
        // Picked from the library and sent at once: what Ann is typing in that chat stays her draft.
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/draft", new { text = "nửa câu" }));
        var sent = await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "Mèo vẫy tay", html = Html(key) + Html(key) }));
        var stored = sent.GetProperty("bodyHtml").GetString()!;
        stored.Should().Contain($"data-id=\"{key}\"");
        stored.Split("data-type=\"sticker\"").Length.Should().Be(2, "one sticker a message");
        (await StackFixture.DataAsync(await ann.Client.GetAsync("/api/v1/chats/drafts")))[0].GetProperty("text").GetString().Should().Be("nửa câu");
        await Expect(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "x", html = Html("sticker:" + Guid.NewGuid()) }), HttpStatusCode.BadRequest, "sticker_invalid");

        // Turned off by the messaging policy: no library, no upload, no sending.
        await SetPolicyAsync(ann.Id, """{"allowStickers":false}""");
        (await StackFixture.DataAsync(await ann.Client.GetAsync("/api/v1/stickers"))).GetProperty("enabled").GetBoolean().Should().BeFalse();
        await Expect(await UploadAsync(ann, "khác", Png), HttpStatusCode.Forbidden, "policy_denied");
        await Expect(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "x", html = Html(key) }), HttpStatusCode.BadRequest, "sticker_invalid");
        await SetPolicyAsync(ann.Id, """{"allowUploadStickers":false}""");
        (await StackFixture.DataAsync(await ann.Client.GetAsync("/api/v1/stickers"))).GetProperty("canUpload").GetBoolean().Should().BeFalse();
        await Expect(await UploadAsync(ann, "khác", Png), HttpStatusCode.Forbidden, "policy_denied");
        await SetPolicyAsync(ann.Id, "{}");

        // Ben did not add it; an admin may. Deleted: gone from the library, the sent message still shows it.
        await Expect(await ben.Client.DeleteAsync($"/api/v1/stickers/{id}"), HttpStatusCode.Forbidden, "policy_denied");
        await StackFixture.DataAsync(await admin.Client.DeleteAsync($"/api/v1/stickers/{id}"));
        (await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/stickers"))).GetProperty("stickers").GetArrayLength().Should().Be(0);
        (await ben.Client.GetAsync($"/api/v1/stickers/{id}/image")).StatusCode.Should().Be(HttpStatusCode.OK);
        await Expect(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "x", html = Html(key) }), HttpStatusCode.BadRequest, "sticker_invalid");

        // Another organisation never sees it.
        var other = await PersonAsync("st-" + Guid.NewGuid().ToString("N")[..10], "Eve", null);
        (await other.Client.GetAsync($"/api/v1/stickers/{id}/image")).StatusCode.Should().Be(HttpStatusCode.NotFound);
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
        return person.Client.PostAsync($"/api/v1/stickers?name={Uri.EscapeDataString(name)}", body);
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
