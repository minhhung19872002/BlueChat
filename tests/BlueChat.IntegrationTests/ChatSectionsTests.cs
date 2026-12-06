using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.TestSupport;

namespace BlueChat.IntegrationTests;

/// <summary>Custom sections of the chat list (T-014).</summary>
[Collection(StackCollection.Name)]
public sealed class ChatSectionsTests(StackFixture stack)
{
    [Fact]
    public async Task Chats_move_between_personal_sections_in_order_and_return_when_a_section_is_deleted()
    {
        var tenant = "sec-" + Guid.NewGuid().ToString("N")[..10];
        var me = await PersonAsync(tenant, "Me");
        var chats = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            var other = await PersonAsync(tenant, $"Other {i}");
            chats.Add((await Data(await me.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = other.Id }))).GetProperty("id").GetGuid());
        }

        var work = (await Data(await me.Client.PostAsJsonAsync("/api/v1/chats/sections", new { name = " Work " }))).GetProperty("id").GetGuid();
        var family = (await Data(await me.Client.PostAsJsonAsync("/api/v1/chats/sections", new { name = "Family" }))).GetProperty("id").GetGuid();
        await Data(await me.Client.PutAsJsonAsync($"/api/v1/chats/{chats[0]}/section", new { sectionId = work }));
        await Data(await me.Client.PutAsJsonAsync($"/api/v1/chats/{chats[1]}/section", new { sectionId = work }));
        var moved = await Data(await me.Client.PutAsJsonAsync($"/api/v1/chats/{chats[0]}/section", new { sectionId = family }));
        Items(moved, work).Should().Equal(chats[1]);
        Items(moved, family).Should().Equal(chats[0]);
        moved[0].GetProperty("name").GetString().Should().Be("Work");

        await Data(await me.Client.PutAsJsonAsync($"/api/v1/chats/{chats[2]}/section", new { sectionId = work }));
        var reordered = await Data(await me.Client.PutAsJsonAsync($"/api/v1/chats/sections/{work}/chats", new { conversationIds = new[] { chats[2], chats[1] } }));
        reordered.GetProperty("conversationIds").EnumerateArray().Select(id => id.GetGuid()).Should().Equal(chats[2], chats[1]);
        var order = await Data(await me.Client.PutAsJsonAsync("/api/v1/chats/sections/order", new { sectionIds = new[] { family, work } }));
        order.EnumerateArray().Select(section => section.GetProperty("id").GetGuid()).Should().Equal(family, work);
        (await me.Client.PutAsJsonAsync("/api/v1/chats/sections/order", new { sectionIds = new[] { work } })).StatusCode.Should().Be(HttpStatusCode.Conflict);

        await Data(await me.Client.DeleteAsync($"/api/v1/chats/sections/{work}"));
        var left = await Data(await me.Client.GetAsync("/api/v1/chats/sections"));
        left.GetArrayLength().Should().Be(1);
        // The chats of the deleted section can go into another section again.
        await Data(await me.Client.PutAsJsonAsync($"/api/v1/chats/{chats[1]}/section", new { sectionId = family }));
        var outOfSection = await Data(await me.Client.PutAsJsonAsync($"/api/v1/chats/{chats[0]}/section", new { sectionId = (Guid?)null }));
        Items(outOfSection, family).Should().Equal(chats[1]);
    }

    [Fact]
    public async Task Sections_are_personal_limited_to_fifty_and_only_hold_the_owners_chats()
    {
        var tenant = "sec-" + Guid.NewGuid().ToString("N")[..10];
        var me = await PersonAsync(tenant, "Me");
        var other = await PersonAsync(tenant, "Other");
        var third = await PersonAsync(tenant, "Third");
        var theirs = (await Data(await other.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = third.Id }))).GetProperty("id").GetGuid();
        var mine = (await Data(await me.Client.PostAsJsonAsync("/api/v1/chats/sections", new { name = "Mine" }))).GetProperty("id").GetGuid();

        (await me.Client.PutAsJsonAsync($"/api/v1/chats/{theirs}/section", new { sectionId = mine })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await other.Client.PutAsJsonAsync($"/api/v1/chats/sections/{mine}", new { name = "Taken" })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Data(await other.Client.GetAsync("/api/v1/chats/sections"))).GetArrayLength().Should().Be(0);

        for (var i = 1; i < 50; i++)
        {
            await Data(await me.Client.PostAsJsonAsync("/api/v1/chats/sections", new { name = $"S{i}" }));
        }

        var full = await me.Client.PostAsJsonAsync("/api/v1/chats/sections", new { name = "One too many" });
        full.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await full.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("sections_full");
    }

    [Fact]
    public async Task A_section_holds_channels_its_owner_reads_next_to_chats()
    {
        var tenant = "sec-" + Guid.NewGuid().ToString("N")[..10];
        var me = await PersonAsync(tenant, "Me");
        var other = await PersonAsync(tenant, "Other");
        var team = await Data(await me.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Ops", firstChannelName = "Chung" }));
        var (teamId, channel) = (team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
        var section = (await Data(await me.Client.PostAsJsonAsync("/api/v1/chats/sections", new { name = "Today" }))).GetProperty("id").GetGuid();

        var moved = await Data(await me.Client.PutAsJsonAsync($"/api/v1/teams/{teamId}/channels/{channel}/section", new { sectionId = section }));
        Items(moved, section).Should().Equal(channel);
        // Someone who does not read the channel cannot file it; the channel's id is not a chat either.
        var theirs = (await Data(await other.Client.PostAsJsonAsync("/api/v1/chats/sections", new { name = "Mine" }))).GetProperty("id").GetGuid();
        (await other.Client.PutAsJsonAsync($"/api/v1/teams/{teamId}/channels/{channel}/section", new { sectionId = theirs })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await me.Client.PutAsJsonAsync($"/api/v1/chats/{channel}/section", new { sectionId = section })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var removed = await Data(await me.Client.PutAsJsonAsync($"/api/v1/teams/{teamId}/channels/{channel}/section", new { sectionId = (Guid?)null }));
        Items(removed, section).Should().BeEmpty();
    }

    private static IEnumerable<Guid> Items(JsonElement sections, Guid sectionId) =>
        sections.EnumerateArray().Single(section => section.GetProperty("id").GetGuid() == sectionId)
            .GetProperty("conversationIds").EnumerateArray().Select(id => id.GetGuid()).ToList();

    private async Task<(HttpClient Client, Guid Id)> PersonAsync(string tenant, string name)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)));
        var me = await Data(await client.GetAsync("/api/v1/me"));
        return (client, me.GetProperty("userId").GetGuid());
    }

    private static Task<JsonElement> Data(HttpResponseMessage response) => StackFixture.DataAsync(response);
}
