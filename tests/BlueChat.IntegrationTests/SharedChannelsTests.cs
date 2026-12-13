using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.IntegrationTests;

/// <summary>Shared channels inside the organisation (T-072, docs/00 D20).</summary>
[Collection(StackCollection.Name)]
public sealed class SharedChannelsTests(StackFixture stack)
{
    [Fact]
    public async Task People_from_outside_the_team_join_a_shared_channel_and_see_only_it()
    {
        var (owner, member, guest, other, team, otherTeam) = await SetupAsync();
        await Expect(await member.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels", new { name = "Chung tay", type = (int)ChannelType.Shared }),
            HttpStatusCode.Forbidden, "team_permission_denied");
        var channel = (await StackFixture.DataAsync(await owner.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels",
            new { name = "Chung tay", type = (int)ChannelType.Shared, memberIds = new[] { guest.Id } }))).GetProperty("id").GetGuid();

        // Guest is not in the team: they see the parent team with only this channel and post in it.
        var listed = (await StackFixture.DataAsync(await guest.Client.GetAsync("/api/v1/teams"))).EnumerateArray().Single();
        listed.GetProperty("sharedOnly").GetBoolean().Should().BeTrue();
        listed.GetProperty("channels").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).Should().Equal(channel);
        await StackFixture.DataAsync(await guest.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels/{channel}/posts", new { clientMessageId = Guid.CreateVersion7(), text = "chào" }));
        await Expect(await guest.Client.GetAsync($"/api/v1/teams/{team}"), HttpStatusCode.NotFound, "team_not_found");

        // A team member who is not in the channel does not see it; team owners see its name under Manage team.
        ChannelIds(await StackFixture.DataAsync(await member.Client.GetAsync($"/api/v1/teams/{team}"))).Should().NotContain(channel);
        await Expect(await member.Client.GetAsync($"/api/v1/teams/{team}/channels/{channel}/posts"), HttpStatusCode.NotFound, "channel_not_found");
        (await StackFixture.DataAsync(await owner.Client.GetAsync($"/api/v1/teams/{team}/private-channels"))).EnumerateArray()
            .Select(item => item.GetProperty("id").GetGuid()).Should().Contain(channel);

        // Sharing with a team the channel owner also owns opens it to that team's members at once.
        await StackFixture.DataAsync(await owner.Client.PostAsync($"/api/v1/teams/{team}/channels/{channel}/shares/{otherTeam}", null));
        var viaShare = await other.Client.GetAsync($"/api/v1/teams/{team}/channels/{channel}/posts");
        viaShare.StatusCode.Should().Be(HttpStatusCode.OK, await viaShare.Content.ReadAsStringAsync());
        (await StackFixture.DataAsync(viaShare)).GetArrayLength().Should().Be(1);
        // Members of the receiving team find it in their own team's list, pointing at the team it lives in.
        var otherTeams = (await StackFixture.DataAsync(await other.Client.GetAsync("/api/v1/teams"))).EnumerateArray().ToList();
        otherTeams.Select(item => item.GetProperty("id").GetGuid()).Should().Equal(otherTeam);
        var received = otherTeams[0].GetProperty("channels").EnumerateArray().Single(item => item.GetProperty("id").GetGuid() == channel);
        received.GetProperty("hostTeamId").GetGuid().Should().Be(team);
        // Only the channel's owners or the receiving team's owners stop the sharing.
        await Expect(await other.Client.DeleteAsync($"/api/v1/teams/{team}/channels/{channel}/shares/{otherTeam}"), HttpStatusCode.NotFound, "channel_not_found");
        await StackFixture.DataAsync(await owner.Client.DeleteAsync($"/api/v1/teams/{team}/channels/{channel}/shares/{otherTeam}"));
        await Expect(await other.Client.GetAsync($"/api/v1/teams/{team}/channels/{channel}/posts"), HttpStatusCode.NotFound, "team_not_found");

        // Leaving the channel ends access; the team stays out of reach.
        await StackFixture.DataAsync(await guest.Client.DeleteAsync($"/api/v1/teams/{team}/channels/{channel}/members/{guest.Id}"));
        (await StackFixture.DataAsync(await guest.Client.GetAsync("/api/v1/teams"))).GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Another_owners_team_accepts_within_14_days_then_a_channel_owner_approves()
    {
        var (owner, member, guest, other, team, _) = await SetupAsync();
        // Guest owns a team of their own; Member is in it.
        var guestTeam = (await StackFixture.DataAsync(await guest.Client.PostAsJsonAsync("/api/v1/teams",
            new { name = "Của khách", firstChannelName = "Chung", memberIds = new[] { member.Id } }))).GetProperty("id").GetGuid();
        var channel = (await StackFixture.DataAsync(await owner.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels",
            new { name = "Liên nhóm", type = (int)ChannelType.Shared }))).GetProperty("id").GetGuid();
        string Shares() => $"/api/v1/teams/{team}/channels/{channel}/shares";

        // The channel owner finds the team through its owner, then invites it.
        (await StackFixture.DataAsync(await owner.Client.GetAsync($"/api/v1/teams/{team}/channels/{channel}/share-targets?ownerId={guest.Id}")))
            .EnumerateArray().Select(item => item.GetProperty("teamId").GetGuid()).Should().Equal(guestTeam);
        var invited = (await StackFixture.DataAsync(await owner.Client.PostAsync($"{Shares()}/{guestTeam}", null))).EnumerateArray().Single();
        invited.GetProperty("status").GetInt32().Should().Be((int)ChannelShareStatus.Invited);
        await Expect(await member.Client.GetAsync($"/api/v1/teams/{team}/channels/{channel}/posts"), HttpStatusCode.NotFound, "channel_not_found");

        // Only the invited team's owners see and answer the invite; accepting is not yet access.
        await Expect(await member.Client.GetAsync($"/api/v1/teams/{guestTeam}/channel-invites"), HttpStatusCode.Forbidden, "team_owner_required");
        var invite = (await StackFixture.DataAsync(await guest.Client.GetAsync($"/api/v1/teams/{guestTeam}/channel-invites"))).EnumerateArray().Single();
        invite.GetProperty("channelName").GetString().Should().Be("Liên nhóm");
        invite.GetProperty("invitedByName").GetString().Should().Be("Owner");
        await Expect(await owner.Client.PostAsync($"{Shares()}/{guestTeam}/approve", null), HttpStatusCode.NotFound, "channel_invite_not_found");
        await StackFixture.DataAsync(await guest.Client.PostAsync($"/api/v1/teams/{guestTeam}/channel-invites/{channel}/accept", null));
        await Expect(await member.Client.GetAsync($"/api/v1/teams/{team}/channels/{channel}/posts"), HttpStatusCode.NotFound, "channel_not_found");

        // The channel owner approves: the invited team's members are in.
        (await StackFixture.DataAsync(await owner.Client.PostAsync($"{Shares()}/{guestTeam}/approve", null))).EnumerateArray().Single()
            .GetProperty("status").GetInt32().Should().Be((int)ChannelShareStatus.Active);
        (await StackFixture.DataAsync(await member.Client.GetAsync($"/api/v1/teams/{team}/channels/{channel}/posts"))).GetArrayLength().Should().Be(0);

        // An invite left for more than 14 days is gone, for every step; it can be sent again.
        await StackFixture.DataAsync(await owner.Client.PostAsync($"{Shares()}/{(await OtherOwnedTeamAsync(other))}", null));
        var (scope, db) = stack.Db();
        await using (scope)
        {
            await db.ChannelShares.IgnoreQueryFilters().Where(share => share.ChannelId == channel && share.Status != ChannelShareStatus.Active)
                .ExecuteUpdateAsync(setters => setters.SetProperty(share => share.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
        }

        (await StackFixture.DataAsync(await owner.Client.GetAsync(Shares()))).EnumerateArray().Select(item => item.GetProperty("teamId").GetGuid()).Should().Equal(guestTeam);
        var otherTeam = await OtherOwnedTeamAsync(other);
        await Expect(await other.Client.PostAsync($"/api/v1/teams/{otherTeam}/channel-invites/{channel}/accept", null), HttpStatusCode.NotFound, "channel_invite_not_found");
        (await StackFixture.DataAsync(await owner.Client.PostAsync($"{Shares()}/{otherTeam}", null))).EnumerateArray()
            .Single(item => item.GetProperty("teamId").GetGuid() == otherTeam).GetProperty("status").GetInt32().Should().Be((int)ChannelShareStatus.Invited);

        // Declining ends the invite.
        await StackFixture.DataAsync(await other.Client.PostAsync($"/api/v1/teams/{otherTeam}/channel-invites/{channel}/decline", null));
        (await StackFixture.DataAsync(await other.Client.GetAsync($"/api/v1/teams/{otherTeam}/channel-invites"))).GetArrayLength().Should().Be(0);
    }

    /// <summary>Review findings of 2026-11-30: each of these failed before the fix.</summary>
    [Fact]
    public async Task Access_ends_with_the_team_or_the_share_and_outside_owners_keep_their_tools()
    {
        var (owner, member, guest, other, team, otherTeam) = await SetupAsync();

        // A private channel that is deleted, then restored, does not bring back someone who left the team meanwhile.
        var secret = (await StackFixture.DataAsync(await owner.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels",
            new { name = "Kín cũ", type = (int)ChannelType.Private, memberIds = new[] { member.Id } }))).GetProperty("id").GetGuid();
        await StackFixture.DataAsync(await owner.Client.DeleteAsync($"/api/v1/teams/{team}/channels/{secret}"));
        await StackFixture.DataAsync(await owner.Client.DeleteAsync($"/api/v1/teams/{team}/members/{member.Id}"));
        await StackFixture.DataAsync(await owner.Client.PostAsync($"/api/v1/teams/{team}/channels/{secret}/restore", null));
        (await member.Client.GetAsync($"/api/v1/teams/{team}/channels/{secret}/posts")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await StackFixture.DataAsync(await member.Client.GetAsync("/api/v1/teams"))).GetArrayLength().Should().Be(0);

        // Members of a deleted team stop reading what was shared with it.
        var channel = (await StackFixture.DataAsync(await owner.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels",
            new { name = "Liên kết", type = (int)ChannelType.Shared, memberIds = new[] { guest.Id } }))).GetProperty("id").GetGuid();
        await StackFixture.DataAsync(await owner.Client.PostAsync($"/api/v1/teams/{team}/channels/{channel}/shares/{otherTeam}", null));
        (await other.Client.GetAsync($"/api/v1/teams/{team}/channels/{channel}/posts")).StatusCode.Should().Be(HttpStatusCode.OK);
        await StackFixture.DataAsync(await owner.Client.DeleteAsync($"/api/v1/teams/{otherTeam}"));
        (await other.Client.GetAsync($"/api/v1/teams/{team}/channels/{channel}/posts")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Someone outside the team counts their shared channel among their pins.
        var own = (await StackFixture.DataAsync(await guest.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Của khách", firstChannelName = "Chung" })))
            .GetProperty("channels")[0].GetProperty("id").GetGuid();
        var guestTeam = (await StackFixture.DataAsync(await guest.Client.GetAsync("/api/v1/teams"))).EnumerateArray()
            .Single(item => !item.GetProperty("sharedOnly").GetBoolean()).GetProperty("id").GetGuid();
        await StackFixture.DataAsync(await guest.Client.PutAsJsonAsync($"/api/v1/teams/{team}/channels/{channel}/preference", new { pinned = true }));
        await StackFixture.DataAsync(await guest.Client.PutAsJsonAsync($"/api/v1/teams/{guestTeam}/channels/{own}/preference", new { pinned = true }));
        var pins = (await StackFixture.DataAsync(await guest.Client.GetAsync("/api/v1/teams"))).EnumerateArray()
            .SelectMany(item => item.GetProperty("channels").EnumerateArray()).Where(item => item.GetProperty("pinnedOrder").ValueKind == JsonValueKind.Number)
            .Select(item => item.GetProperty("pinnedOrder").GetInt32()).Order().ToList();
        pins.Should().Equal(0, 1);

        // An owner of the shared channel outside the team deletes it, finds it among deleted channels and restores it.
        await StackFixture.DataAsync(await owner.Client.PutAsJsonAsync($"/api/v1/teams/{team}/channels/{channel}/members/{guest.Id}", new { role = (int)ChannelMemberRole.Owner }));
        await StackFixture.DataAsync(await guest.Client.DeleteAsync($"/api/v1/teams/{team}/channels/{channel}"));
        (await StackFixture.DataAsync(await guest.Client.GetAsync($"/api/v1/teams/{team}/channels/deleted"))).EnumerateArray()
            .Select(item => item.GetProperty("id").GetGuid()).Should().Equal(channel);
        await StackFixture.DataAsync(await guest.Client.PostAsync($"/api/v1/teams/{team}/channels/{channel}/restore", null));
        (await guest.Client.GetAsync($"/api/v1/teams/{team}/channels/{channel}/posts")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task No_channel_route_lets_someone_outside_a_shared_channel_in()
    {
        var (owner, member, guest, _, team, _) = await SetupAsync();
        var channel = (await StackFixture.DataAsync(await owner.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels",
            new { name = "Kín đáo", type = (int)ChannelType.Shared }))).GetProperty("id").GetGuid();
        var post = (await StackFixture.DataAsync(await owner.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels/{channel}/posts",
            new { clientMessageId = Guid.CreateVersion7(), text = "bí mật" }))).GetProperty("postId").GetGuid();
        var routes = typeof(BlueChat.Api.Controllers.TeamsController).GetMethods()
            .SelectMany(method => method.GetCustomAttributes(typeof(Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute), false)
                .Cast<Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute>())
            .SelectMany(attribute => attribute.HttpMethods.Select(verb => (verb, template: attribute.Template ?? "")))
            .Where(route => route.template.Contains("{channelId", StringComparison.Ordinal)).ToList();
        routes.Should().HaveCountGreaterThan(15);
        var opened = new List<string>();
        foreach (var person in new[] { member, guest })
        {
            foreach (var (verb, template) in routes)
            {
                var path = "/api/v1/teams/" + System.Text.RegularExpressions.Regex.Replace(template, @"\{(\w+)(:[^}]*)?\}", match => match.Groups[1].Value switch
                {
                    "teamId" => team.ToString(),
                    "channelId" => channel.ToString(),
                    "postId" => post.ToString(),
                    "userId" => person.Id.ToString(),
                    _ => Guid.NewGuid().ToString(),
                });
                using var request = new HttpRequestMessage(new HttpMethod(verb), path);
                if (verb is "POST" or "PUT")
                {
                    request.Content = JsonContent.Create(new { clientMessageId = Guid.CreateVersion7(), text = "x", name = "x", html = "<p>x</p>", baseVersion = 0, emoji = "👍", present = true });
                }

                var response = await person.Client.SendAsync(request);
                if (response.IsSuccessStatusCode)
                {
                    opened.Add($"{(person == member ? "member" : "outsider")} {verb} {template}");
                }
            }
        }

        opened.Should().BeEmpty();
    }

    [Fact]
    public async Task A_channel_is_shared_with_at_most_fifty_teams_of_this_organisation_and_others_together()
    {
        var (owner, _, _, _, team, otherTeam) = await SetupAsync();
        var channel = (await StackFixture.DataAsync(await owner.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels",
            new { name = "Năm mươi", type = (int)ChannelType.Shared }))).GetProperty("id").GetGuid();
        var tenantId = (await StackFixture.DataAsync(await owner.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();

        // 48 teams here and one invite still open to a team of another organisation; an expired invite does not count (T-332).
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            db.ChannelShares.AddRange(Enumerable.Range(0, 48).Select(_ => new ChannelShare
            {
                TenantId = tenantId, ChannelId = channel, TeamId = team, SharedWithTeamId = Guid.CreateVersion7(), Status = ChannelShareStatus.Active,
            }));
            db.ChannelShares.Add(new ChannelShare
            {
                TenantId = tenantId, ChannelId = channel, TeamId = team, SharedWithTeamId = Guid.CreateVersion7(), Status = ChannelShareStatus.Invited,
                ExpiresAt = DateTimeOffset.UtcNow.AddDays(-1),
            });
            db.ChannelExternalShares.Add(new ChannelExternalShare
            {
                TenantId = tenantId, ChannelId = channel, TeamId = team, PartnerTenantId = Guid.CreateVersion7(), OwnerSubject = "far-owner", OwnerName = "Far",
                Status = ChannelShareStatus.Invited, ExpiresAt = DateTimeOffset.UtcNow.AddDays(3),
            });
            await db.SaveChangesAsync();
        }

        // The 50th team is fine; a 51st is refused.
        await StackFixture.DataAsync(await owner.Client.PostAsync($"/api/v1/teams/{team}/channels/{channel}/shares/{otherTeam}", null));
        var third = await OtherOwnedTeamAsync(owner);
        await Expect(await owner.Client.PostAsync($"/api/v1/teams/{team}/channels/{channel}/shares/{third}", null), HttpStatusCode.Conflict, "channel_shares_full");
        // Sharing again with a team it already has is still fine.
        await StackFixture.DataAsync(await owner.Client.PostAsync($"/api/v1/teams/{team}/channels/{channel}/shares/{otherTeam}", null));
    }

    private sealed record Person(HttpClient Client, Guid Id);

    private readonly Dictionary<Guid, Guid> ownedTeams = [];

    /// <summary>A team that <paramref name="person"/> owns (made once per person).</summary>
    private async Task<Guid> OtherOwnedTeamAsync(Person person)
    {
        if (!ownedTeams.TryGetValue(person.Id, out var id))
        {
            id = (await StackFixture.DataAsync(await person.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Riêng " + person.Id.ToString("N")[..6], firstChannelName = "Chung" })))
                .GetProperty("id").GetGuid();
            ownedTeams[person.Id] = id;
        }

        return id;
    }

    private static IEnumerable<Guid> ChannelIds(JsonElement team) =>
        team.GetProperty("channels").EnumerateArray().Select(channel => channel.GetProperty("id").GetGuid()).ToList();

    /// <summary>Owner owns the team and another team; Member is in the team; Guest is in the organisation only; Other is in the other team.</summary>
    private async Task<(Person Owner, Person Member, Person Guest, Person Other, Guid Team, Guid OtherTeam)> SetupAsync()
    {
        var tenant = "sc-" + Guid.NewGuid().ToString("N")[..10];
        var people = new List<Person>();
        foreach (var name in new[] { "Owner", "Member", "Guest", "Other" })
        {
            var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)));
            people.Add(new Person(client, (await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid()));
        }

        var team = (await StackFixture.DataAsync(await people[0].Client.PostAsJsonAsync("/api/v1/teams",
            new { name = "Mẹ", firstChannelName = "Chung", memberIds = new[] { people[1].Id } }))).GetProperty("id").GetGuid();
        var otherTeam = (await StackFixture.DataAsync(await people[0].Client.PostAsJsonAsync("/api/v1/teams",
            new { name = "Khác", firstChannelName = "Chung", memberIds = new[] { people[3].Id } }))).GetProperty("id").GetGuid();
        return (people[0], people[1], people[2], people[3], team, otherTeam);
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
