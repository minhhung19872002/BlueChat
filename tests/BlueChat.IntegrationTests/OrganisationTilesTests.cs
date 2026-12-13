using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using BlueChat.Infrastructure.Identity;
using BlueChat.TestSupport;
using FluentAssertions;

namespace BlueChat.IntegrationTests;

/// <summary>P-CHAT-15: the organisation's custom tiles from BlueAdmin (its contract 2.5) through a launcher.read token exchange.</summary>
[Collection(StackCollection.Name)]
public sealed class OrganisationTilesTests(StackFixture stack)
{
    private static JsonObject Tile(string id, string name, string url, string? icon = null) =>
        new() { ["id"] = id, ["name"] = name, ["url"] = url, ["description"] = null, ["iconUrl"] = icon };

    [Fact]
    public async Task Members_see_their_organisations_tiles_kept_for_an_hour_guests_see_none()
    {
        var tenant = "tiles-" + Guid.NewGuid().ToString("N")[..10];
        var other = "tiles-" + Guid.NewGuid().ToString("N")[..10];
        stack.BlueId.SetTiles(tenant, [Tile("t1", "Payroll", "https://payroll.example/", "https://payroll.example/icon.png"),
            Tile("t2", "Old intranet", "http://intranet.example/"), Tile("t3", "Wiki", "https://wiki.example/", "http://wiki.example/icon.png")]);
        stack.BlueId.SetTiles(other, [Tile("x", "Elsewhere", "https://elsewhere.example/")]);
        var ann = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Ann")));
        var bob = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Bob")));
        var guest = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Gus") with { Guest = true }));

        async Task<List<JsonElement>> TilesAsync(HttpClient client) =>
            (await StackFixture.DataAsync(await client.GetAsync("/api/v1/me/organisation-tiles"))).EnumerateArray().ToList();

        var reads = stack.BlueId.TileReads;
        var tiles = await TilesAsync(ann);
        // Only https tiles, in BlueAdmin's order; an icon that is not https is dropped, the tile kept.
        tiles.Select(t => t.GetProperty("name").GetString()).Should().Equal("Payroll", "Wiki");
        tiles[0].GetProperty("iconUrl").GetString().Should().Be("https://payroll.example/icon.png");
        tiles[1].GetProperty("iconUrl").ValueKind.Should().Be(JsonValueKind.Null);
        // Kept for the organisation: Bob's list comes without asking BlueAdmin again.
        (await TilesAsync(bob)).Should().HaveCount(2);
        stack.BlueId.TileReads.Should().Be(reads + 1);
        // BlueID gives guests no launcher.read token: no tiles, no error.
        (await TilesAsync(guest)).Should().BeEmpty();
    }

    [Fact]
    public async Task BlueAdmin_not_answering_gives_an_empty_list_not_an_error()
    {
        var tenant = "tiles-" + Guid.NewGuid().ToString("N")[..10];
        stack.BlueId.SetTiles(tenant, [Tile("t1", "Payroll", "https://payroll.example/")]);
        var ann = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Ann")));
        stack.BlueId.AdminDown = true;
        try
        {
            (await StackFixture.DataAsync(await ann.GetAsync("/api/v1/me/organisation-tiles"))).GetArrayLength().Should().Be(0);
        }
        finally
        {
            stack.BlueId.AdminDown = false;
        }
    }

    [Fact]
    public void Reads_items_bare_or_in_the_envelope_and_keeps_at_most_24()
    {
        var many = new JsonArray(Enumerable.Range(0, 30).Select(i => (JsonNode)Tile($"t{i}", $"App {i}", $"https://app{i}.example/")).ToArray());
        OrganisationTiles.Parse(JsonDocument.Parse(new JsonObject { ["items"] = many.DeepClone() }.ToJsonString()).RootElement).Should().HaveCount(24);
        OrganisationTiles.Parse(JsonDocument.Parse(new JsonObject { ["data"] = new JsonObject { ["items"] = many } }.ToJsonString()).RootElement)
            .Should().HaveCount(24);
    }
}
