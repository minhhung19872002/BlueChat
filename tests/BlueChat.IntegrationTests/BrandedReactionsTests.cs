using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.TestSupport;

namespace BlueChat.IntegrationTests;

/// <summary>Branded meeting reactions (T-341): admins upload them, everyone in the organisation sees them, nobody else does.</summary>
[Collection(StackCollection.Name)]
public sealed class BrandedReactionsTests(StackFixture stack)
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 0, 0, 0, 1, 0, 0, 0, 1, 8, 6, 0, 0, 0];

    [Fact]
    public async Task Admins_upload_branded_reactions_that_everyone_in_the_organisation_sees()
    {
        var tenant = "br-" + Guid.NewGuid().ToString("N")[..10];
        var admin = Client(tenant, "Admin", StackFixture.BootstrapAdmin);
        var ann = Client(tenant, "Ann", null);
        var stranger = Client("br-" + Guid.NewGuid().ToString("N")[..10], "Stranger", null);
        await admin.GetAsync("/api/v1/me");

        (await UploadAsync(ann, "rocket", Png)).StatusCode.Should().Be(HttpStatusCode.Forbidden, "only admins upload them");
        await Expect(await UploadAsync(admin, "Rocket!", Png), HttpStatusCode.BadRequest, "validation_failed");
        await Expect(await UploadAsync(admin, "rocket", "not an image"u8.ToArray()), HttpStatusCode.BadRequest, "branded_reaction_image_invalid");
        var rocket = await StackFixture.DataAsync(await UploadAsync(admin, "rocket", Png));
        var id = rocket.GetProperty("id").GetGuid();
        rocket.GetProperty("key").GetString().Should().Be(id.ToString("N"), "a call carries it by its id");
        await Expect(await UploadAsync(admin, "rocket", Png), HttpStatusCode.Conflict, "branded_reaction_name_taken");
        for (var i = 1; i < 10; i++)
        {
            await StackFixture.DataAsync(await UploadAsync(admin, $"brand-{i}", Png));
        }

        await Expect(await UploadAsync(admin, "one-more", Png), HttpStatusCode.BadRequest, "branded_reactions_full");

        // Everyone in the organisation sees them, in the order they were added, with their images.
        var list = await StackFixture.DataAsync(await ann.GetAsync("/api/v1/meeting-reactions"));
        list.EnumerateArray().Select(item => item.GetProperty("name").GetString()).First().Should().Be("rocket");
        list.GetArrayLength().Should().Be(10);
        var image = await ann.GetAsync($"/api/v1/meeting-reactions/{id}/image");
        (image.StatusCode, image.Content.Headers.ContentType?.MediaType).Should().Be((HttpStatusCode.OK, "image/png"));
        (await StackFixture.DataAsync(await stranger.GetAsync("/api/v1/meeting-reactions"))).GetArrayLength().Should().Be(0);
        (await stranger.GetAsync($"/api/v1/meeting-reactions/{id}/image")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Deleting takes it out of the meeting controls.
        (await ann.DeleteAsync($"/api/v1/admin/meeting-reactions/{id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await StackFixture.DataAsync(await admin.DeleteAsync($"/api/v1/admin/meeting-reactions/{id}"));
        (await StackFixture.DataAsync(await ann.GetAsync("/api/v1/meeting-reactions"))).EnumerateArray()
            .Select(item => item.GetProperty("name").GetString()).Should().NotContain("rocket");
    }

    private HttpClient Client(string tenant, string name, string? email) => stack.Client(stack.BlueId.Token(TestUser.New(tenant, name, email)));

    private static Task<HttpResponseMessage> UploadAsync(HttpClient client, string name, byte[] content)
    {
        var body = new ByteArrayContent(content);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return client.PostAsync($"/api/v1/admin/meeting-reactions?name={Uri.EscapeDataString(name)}", body);
    }

    private static async Task Expect(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.Should().Be(status);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
    }
}
