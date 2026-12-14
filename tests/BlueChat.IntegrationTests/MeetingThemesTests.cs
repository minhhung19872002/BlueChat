using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using BlueChat.TestSupport;

namespace BlueChat.IntegrationTests;

/// <summary>Meeting themes (T-606): admins make them; a meeting shows the first one by default, another the organiser picks, or none.</summary>
[Collection(StackCollection.Name)]
public sealed class MeetingThemesTests(StackFixture stack)
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 0, 0, 0, 1, 0, 0, 0, 1, 8, 6, 0, 0, 0];

    [Fact]
    public async Task A_meeting_shows_the_organisations_theme_unless_its_organiser_turns_it_off()
    {
        var tenant = "mt-" + Guid.NewGuid().ToString("N")[..10];
        var admin = Client(tenant, "Admin", StackFixture.BootstrapAdmin);
        var (ann, _) = await PersonAsync(tenant, "Ann");
        var (bo, boId) = await PersonAsync(tenant, "Bo");
        var (outsider, _) = await PersonAsync(tenant, "Cy");
        await admin.GetAsync("/api/v1/me");

        // A meeting before the organisation has any theme shows none.
        var meeting = (await StackFixture.DataAsync(await ann.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Launch", startAt = DateTimeOffset.UtcNow.AddHours(1), endAt = DateTimeOffset.UtcNow.AddHours(2), timeZone = "UTC",
            invitees = new[] { new { userId = boId, required = true } },
        }))).GetProperty("meeting");
        var (id, chat) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid());
        (await AppliedAsync(bo, chat)).ValueKind.Should().Be(JsonValueKind.Null);

        (await ann.PostAsJsonAsync("/api/v1/admin/meeting-themes", new { name = "Blue", color = "#1d4ed8" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await Expect(await admin.PostAsJsonAsync("/api/v1/admin/meeting-themes", new { name = "Pale", color = "#fde68a" }), HttpStatusCode.BadRequest, "validation_failed");
        var blue = await StackFixture.DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/meeting-themes", new { name = "Blue", color = "#1D4ED8" }));
        var blueId = blue.GetProperty("id").GetGuid();
        blue.GetProperty("color").GetString().Should().Be("#1d4ed8");
        await Expect(await admin.PostAsJsonAsync("/api/v1/admin/meeting-themes", new { name = "Blue", color = "#14532d" }), HttpStatusCode.Conflict, "meeting_theme_name_taken");
        var green = await StackFixture.DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/meeting-themes", new { name = "Green", color = "#14532d" }));
        var greenId = green.GetProperty("id").GetGuid();

        // Logo and brand image: images only, read by people of the organisation.
        await Expect(await PutImageAsync(admin, blueId, "logo", "not an image"u8.ToArray()), HttpStatusCode.BadRequest, "meeting_theme_image_invalid");
        (await StackFixture.DataAsync(await PutImageAsync(admin, blueId, "logo", Png))).GetProperty("logo").GetBoolean().Should().BeTrue();
        (await StackFixture.DataAsync(await PutImageAsync(admin, blueId, "image", Png))).GetProperty("image").GetBoolean().Should().BeTrue();
        var logo = await bo.GetAsync($"/api/v1/meeting-themes/{blueId}/logo");
        (logo.StatusCode, logo.Content.Headers.ContentType?.MediaType).Should().Be((HttpStatusCode.OK, "image/png"));
        var stranger = Client("mt-" + Guid.NewGuid().ToString("N")[..10], "Stranger", null);
        (await stranger.GetAsync($"/api/v1/meeting-themes/{blueId}/logo")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // By default the first theme; nothing for someone the meeting is not theirs.
        var applied = await AppliedAsync(bo, chat);
        (applied.GetProperty("id").GetGuid(), applied.GetProperty("logo").GetBoolean()).Should().Be((blueId, true));
        (await AppliedAsync(outsider, chat)).ValueKind.Should().Be(JsonValueKind.Null);

        // The organiser applies another, or none.
        var options = JsonNode.Parse((await StackFixture.DataAsync(await ann.GetAsync($"/api/v1/meetings/{id}/options"))).GetRawText())!.AsObject();
        options["theme"]!.GetValue<bool>().Should().BeTrue();
        options["themeId"] = Guid.NewGuid();
        await Expect(await ann.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options), HttpStatusCode.BadRequest, "meeting_theme_not_found");
        options["themeId"] = greenId;
        await StackFixture.DataAsync(await ann.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options));
        (await AppliedAsync(bo, chat)).GetProperty("name").GetString().Should().Be("Green");
        options["theme"] = false;
        await StackFixture.DataAsync(await ann.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options));
        (await AppliedAsync(bo, chat)).ValueKind.Should().Be(JsonValueKind.Null);

        // A deleted theme leaves the meetings that picked it with the first one.
        options["theme"] = true;
        await StackFixture.DataAsync(await ann.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options));
        await StackFixture.DataAsync(await admin.DeleteAsync($"/api/v1/admin/meeting-themes/{greenId}"));
        (await AppliedAsync(bo, chat)).GetProperty("id").GetGuid().Should().Be(blueId);
        (await StackFixture.DataAsync(await bo.GetAsync("/api/v1/meeting-themes"))).GetArrayLength().Should().Be(1);
    }

    private HttpClient Client(string tenant, string name, string? email) => stack.Client(stack.BlueId.Token(TestUser.New(tenant, name, email)));

    private async Task<(HttpClient Client, Guid Id)> PersonAsync(string tenant, string name)
    {
        var client = Client(tenant, name, null);
        var me = await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"));
        return (client, me.GetProperty("userId").GetGuid());
    }

    private static async Task<JsonElement> AppliedAsync(HttpClient client, Guid chat) =>
        await StackFixture.DataAsync(await client.GetAsync($"/api/v1/chats/{chat}/meeting-theme"));

    private static Task<HttpResponseMessage> PutImageAsync(HttpClient client, Guid id, string kind, byte[] content)
    {
        var body = new ByteArrayContent(content);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return client.PutAsync($"/api/v1/admin/meeting-themes/{id}/{kind}", body);
    }

    private static async Task Expect(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.Should().Be(status);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
    }
}
