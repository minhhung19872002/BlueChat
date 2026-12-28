using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;

namespace BlueChat.IntegrationTests;

/// <summary>Private channels (T-071) as Microsoft Learn describes them (learn.microsoft.com/en-us/microsoftteams/private-channels).</summary>
[Collection(StackCollection.Name)]
public sealed class PrivateChannelsTests(StackFixture stack)
{
    [Fact]
    public async Task Only_its_people_see_and_use_a_private_channel_and_team_owners_find_it_under_manage()
    {
        var (owner, ann, ben, _, team) = await TeamAsync();
        var secret = await CreatePrivateAsync(ann, team, "Kín", owner.Id);
        secret.GetProperty("type").GetInt32().Should().Be((int)ChannelType.Private);
        secret.GetProperty("myChannelRole").GetInt32().Should().Be((int)ChannelMemberRole.Owner);
        var id = secret.GetProperty("id").GetGuid();

        // Ben is in the team but not in the channel: it does not exist for him.
        ChannelIds(await StackFixture.DataAsync(await ben.Client.GetAsync($"/api/v1/teams/{team}"))).Should().NotContain(id);
        ChannelIds(await StackFixture.DataAsync(await ann.Client.GetAsync($"/api/v1/teams/{team}"))).Should().Contain(id);
        await Expect(await ben.Client.GetAsync($"/api/v1/teams/{team}/channels/{id}/posts"), HttpStatusCode.NotFound, "channel_not_found");
        await Expect(await ben.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels/{id}/posts", new { clientMessageId = Guid.CreateVersion7(), text = "lọt?" }),
            HttpStatusCode.NotFound, "channel_not_found");
        await Expect(await ben.Client.PutAsJsonAsync($"/api/v1/teams/{team}/channels/{id}/preference", new { pinned = true }), HttpStatusCode.NotFound, "channel_not_found");
        await Expect(await ben.Client.GetAsync($"/api/v1/teams/{team}/channels/{id}/members"), HttpStatusCode.NotFound, "channel_not_found");

        var post = await StackFixture.DataAsync(await owner.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels/{id}/posts",
            new { clientMessageId = Guid.CreateVersion7(), text = "chỉ người trong kênh" }));
        post.GetProperty("post").GetProperty("bodyText").GetString().Should().Be("chỉ người trong kênh");

        // Team owners see it under Manage team; members of the team do not get that list.
        var listed = await StackFixture.DataAsync(await owner.Client.GetAsync($"/api/v1/teams/{team}/private-channels"));
        listed.EnumerateArray().Single().GetProperty("memberCount").GetInt32().Should().Be(2);
        await Expect(await ben.Client.GetAsync($"/api/v1/teams/{team}/private-channels"), HttpStatusCode.Forbidden, "team_owner_required");
    }

    [Fact]
    public async Task Channel_owners_manage_its_people_who_must_be_in_the_team_and_it_always_keeps_an_owner()
    {
        var (owner, ann, ben, outsider, team) = await TeamAsync();
        var id = (await CreatePrivateAsync(ann, team, "Nhóm nhỏ", ben.Id)).GetProperty("id").GetGuid();
        string Members() => $"/api/v1/teams/{team}/channels/{id}/members";

        await Expect(await ann.Client.PostAsJsonAsync(Members(), new { userIds = new[] { outsider.Id } }), HttpStatusCode.BadRequest, "channel_members_not_in_team");
        await Expect(await ben.Client.PostAsJsonAsync(Members(), new { userIds = new[] { owner.Id } }), HttpStatusCode.Forbidden, "channel_owner_required");
        // Not even the team owner edits a private channel they are not in.
        await Expect(await owner.Client.PutAsJsonAsync($"/api/v1/teams/{team}/channels/{id}", new { name = "Đổi" }), HttpStatusCode.NotFound, "channel_not_found");
        await Expect(await ben.Client.PutAsJsonAsync($"/api/v1/teams/{team}/channels/{id}", new { name = "Đổi" }), HttpStatusCode.Forbidden, "channel_owner_required");
        (await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/teams/{team}/channels/{id}", new { name = "Nhóm nhỏ 2" })))
            .GetProperty("name").GetString().Should().Be("Nhóm nhỏ 2");

        await Expect(await ann.Client.DeleteAsync($"{Members()}/{ann.Id}"), HttpStatusCode.BadRequest, "channel_last_owner");
        await Expect(await ann.Client.PostAsync($"/api/v1/teams/{team}/leave", null), HttpStatusCode.BadRequest, "channel_last_owner");
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"{Members()}/{ben.Id}", new { role = (int)ChannelMemberRole.Owner }));
        await StackFixture.DataAsync(await ann.Client.DeleteAsync($"{Members()}/{ann.Id}"));
        await Expect(await ann.Client.GetAsync($"/api/v1/teams/{team}/channels/{id}/posts"), HttpStatusCode.NotFound, "channel_not_found");

        // Leaving the team takes someone out of every private channel; coming back does not put them in again.
        await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync(Members(), new { userIds = new[] { ann.Id } }));
        await StackFixture.DataAsync(await owner.Client.DeleteAsync($"/api/v1/teams/{team}/members/{ann.Id}"));
        await StackFixture.DataAsync(await owner.Client.PostAsJsonAsync($"/api/v1/teams/{team}/members", new { userIds = new[] { ann.Id } }));
        await Expect(await ann.Client.GetAsync($"/api/v1/teams/{team}/channels/{id}/posts"), HttpStatusCode.NotFound, "channel_not_found");
    }

    [Fact]
    public async Task People_given_a_tag_and_new_members_of_the_team_come_into_the_channels_whose_owners_asked_for_it()
    {
        var (owner, ann, ben, outsider, team) = await TeamAsync();
        var id = (await CreatePrivateAsync(ann, team, "Trực ca", null)).GetProperty("id").GetGuid();
        var channel = $"/api/v1/teams/{team}/channels/{id}";
        var tags = $"/api/v1/teams/{team}/tags";
        async Task<List<Guid>> InsideAsync() => (await StackFixture.DataAsync(await ann.Client.GetAsync($"{channel}/members"))).EnumerateArray()
            .Select(m => m.GetProperty("userId").GetGuid()).ToList();
        var tag = (await StackFixture.DataAsync(await owner.Client.PostAsJsonAsync(tags, new { name = "Trực", userIds = new[] { ben.Id } }))).GetProperty("id").GetGuid();

        // Only the channel's owners; only tags of the team. Whoever has the tag now comes in at once.
        await Expect(await ben.Client.PutAsJsonAsync($"{channel}/auto-add", new { newMembers = true, tagIds = new[] { tag } }), HttpStatusCode.NotFound, "channel_not_found");
        await Expect(await ann.Client.PutAsJsonAsync($"{channel}/auto-add", new { newMembers = false, tagIds = new[] { Guid.NewGuid() } }), HttpStatusCode.NotFound, "tag_not_found");
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"{channel}/auto-add", new { newMembers = false, tagIds = new[] { tag } }));
        (await InsideAsync()).Should().BeEquivalentTo([ann.Id, ben.Id]);
        await Expect(await ben.Client.GetAsync($"{channel}/auto-add"), HttpStatusCode.Forbidden, "channel_owner_required");

        // Taken out, Ben stays out while he keeps the tag; losing it takes nobody out either.
        await StackFixture.DataAsync(await ann.Client.DeleteAsync($"{channel}/members/{ben.Id}"));
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"{channel}/auto-add", new { newMembers = false, tagIds = new[] { tag } }));
        (await InsideAsync()).Should().Equal(ann.Id);

        // Whoever manages the team's tags cannot open the channel with one: the team owner is not an owner of the channel.
        await Expect(await owner.Client.PutAsJsonAsync($"{tags}/{tag}", new { name = "Trực", userIds = new[] { ben.Id, owner.Id } }), HttpStatusCode.Forbidden, "tag_opens_channel");
        await StackFixture.DataAsync(await owner.Client.PutAsJsonAsync($"/api/v1/teams/{team}/members/{ann.Id}", new { role = (int)TeamMemberRole.Owner }));
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"{tags}/{tag}", new { name = "Trực đêm", userIds = new[] { ann.Id } }));
        (await InsideAsync()).Should().Equal(ann.Id);
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"{tags}/{tag}", new { name = "Trực đêm", userIds = new[] { ben.Id } }));
        (await InsideAsync()).Should().BeEquivalentTo([ann.Id, ben.Id]);

        // New members of the team, once the owner asks for it; not those who were in the team before.
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"{channel}/auto-add", new { newMembers = true, tagIds = Array.Empty<Guid>() }));
        (await InsideAsync()).Should().BeEquivalentTo([ann.Id, ben.Id]);
        await StackFixture.DataAsync(await owner.Client.PostAsJsonAsync($"/api/v1/teams/{team}/members", new { userIds = new[] { outsider.Id } }));
        (await InsideAsync()).Should().BeEquivalentTo([ann.Id, ben.Id, outsider.Id]);
        await StackFixture.DataAsync(await outsider.Client.GetAsync($"{channel}/posts"));

        // A tag deleted since is not in the rule any more.
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"{channel}/auto-add", new { newMembers = false, tagIds = new[] { tag } }));
        await StackFixture.DataAsync(await ann.Client.DeleteAsync($"{tags}/{tag}"));
        var left = await StackFixture.DataAsync(await ann.Client.GetAsync($"{channel}/auto-add"));
        left.GetProperty("tagIds").GetArrayLength().Should().Be(0);
        left.GetProperty("newMembers").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task Team_owners_delete_a_private_channel_they_are_not_in_and_can_stop_members_creating_them()
    {
        var (owner, ann, ben, _, team) = await TeamAsync();
        var id = (await CreatePrivateAsync(ann, team, "Xoá được", null)).GetProperty("id").GetGuid();
        await Expect(await ben.Client.DeleteAsync($"/api/v1/teams/{team}/channels/{id}"), HttpStatusCode.NotFound, "channel_not_found");
        (await StackFixture.DataAsync(await ben.Client.GetAsync($"/api/v1/teams/{team}/channels/deleted"))).EnumerateArray().Should().BeEmpty();
        await StackFixture.DataAsync(await owner.Client.DeleteAsync($"/api/v1/teams/{team}/channels/{id}"));
        (await StackFixture.DataAsync(await ann.Client.GetAsync($"/api/v1/teams/{team}/channels/deleted"))).EnumerateArray().Should().ContainSingle();
        (await StackFixture.DataAsync(await ben.Client.GetAsync($"/api/v1/teams/{team}/channels/deleted"))).EnumerateArray().Should().BeEmpty();
        await StackFixture.DataAsync(await ann.Client.PostAsync($"/api/v1/teams/{team}/channels/{id}/restore", null));

        await StackFixture.DataAsync(await owner.Client.PutAsJsonAsync($"/api/v1/teams/{team}/settings",
            new { membersCanCreateUpdateChannels = true, membersCanDeleteRestoreChannels = true, membersCanCreatePrivateChannels = false }));
        await Expect(await ben.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels", new { name = "Không được", type = (int)ChannelType.Private }),
            HttpStatusCode.Forbidden, "team_permission_denied");
        // Standard channels are still allowed, and they take no people of their own.
        await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels", new { name = "Vẫn được" }));
        await Expect(await ben.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels", new { name = "Lạ", memberIds = new[] { ann.Id } }), HttpStatusCode.BadRequest, null);
    }

    private sealed record Person(HttpClient Client, Guid Id);

    private static IEnumerable<Guid> ChannelIds(JsonElement team) =>
        team.GetProperty("channels").EnumerateArray().Select(channel => channel.GetProperty("id").GetGuid()).ToList();

    private static async Task<JsonElement> CreatePrivateAsync(Person creator, Guid team, string name, Guid? member) =>
        await StackFixture.DataAsync(await creator.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels",
            new { name, type = (int)ChannelType.Private, memberIds = member is null ? Array.Empty<Guid>() : [member.Value] }));

    private async Task<(Person Owner, Person Ann, Person Ben, Person Outsider, Guid Team)> TeamAsync()
    {
        var tenant = "pc-" + Guid.NewGuid().ToString("N")[..10];
        var people = new List<Person>();
        foreach (var name in new[] { "Owner", "Ann", "Ben", "Out" })
        {
            var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)));
            people.Add(new Person(client, (await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid()));
        }

        var team = await StackFixture.DataAsync(await people[0].Client.PostAsJsonAsync("/api/v1/teams",
            new { name = "Có kênh riêng", firstChannelName = "Chung", memberIds = new[] { people[1].Id, people[2].Id } }));
        return (people[0], people[1], people[2], people[3], team.GetProperty("id").GetGuid());
    }

    private static async Task Expect(HttpResponseMessage response, HttpStatusCode status, string? code)
    {
        response.StatusCode.Should().Be(status);
        if (code is not null)
        {
            (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
        }
    }
}
