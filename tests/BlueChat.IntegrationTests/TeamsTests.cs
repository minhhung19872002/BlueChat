using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Application.Features.Teams;
using BlueChat.Domain;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BlueChat.IntegrationTests;

/// <summary>Teams, their members and standard channels (Phase 3: T-050, T-053–T-055, T-058, T-059, T-064, T-070, T-074,
/// T-076).</summary>
[Collection(StackCollection.Name)]
public sealed class TeamsTests(StackFixture stack)
{
    [Fact]
    public async Task A_new_team_has_its_creator_as_owner_a_first_channel_and_the_chosen_members()
    {
        var (ann, others) = await PeopleAsync("Ann", "Ben", "Cat");
        var (ben, cat) = (others[0], others[1]);
        var team = await CreateTeamAsync(ann, "Kế hoạch 2027", "Chung", ben.Id);

        team.GetProperty("myRole").GetInt32().Should().Be((int)TeamMemberRole.Owner);
        team.GetProperty("visibility").GetInt32().Should().Be((int)TeamVisibility.Private);
        var channels = team.GetProperty("channels").EnumerateArray().ToList();
        channels.Should().ContainSingle();
        channels[0].GetProperty("name").GetString().Should().Be("Chung");
        channels[0].GetProperty("isGeneral").GetBoolean().Should().BeTrue();

        var id = team.GetProperty("id").GetGuid();
        var benTeams = await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/teams"));
        benTeams.EnumerateArray().Single().GetProperty("myRole").GetInt32().Should().Be((int)TeamMemberRole.Member);
        var members = await StackFixture.DataAsync(await ann.Client.GetAsync($"/api/v1/teams/{id}/members"));
        members.EnumerateArray().Select(member => (member.GetProperty("userId").GetGuid(), member.GetProperty("role").GetInt32()))
            .Should().BeEquivalentTo([(ann.Id, (int)TeamMemberRole.Owner), (ben.Id, (int)TeamMemberRole.Member)]);

        // People outside a private team cannot see it exists.
        await ExpectAsync(await cat.Client.GetAsync($"/api/v1/teams/{id}"), HttpStatusCode.NotFound, "team_not_found");
        await ExpectAsync(await cat.Client.GetAsync($"/api/v1/teams/{id}/members"), HttpStatusCode.NotFound, "team_not_found");
        (await StackFixture.DataAsync(await cat.Client.GetAsync("/api/v1/teams/public"))).EnumerateArray().Should().BeEmpty();
        await ExpectAsync(await cat.Client.PostAsync($"/api/v1/teams/{id}/join", null), HttpStatusCode.NotFound, "team_not_found");
    }

    [Fact]
    public async Task Creating_checks_names_people_org_wide_and_the_teams_policy()
    {
        var (ann, others) = await PeopleAsync("Ann", "Ben");
        var (outsider, _) = await PeopleAsync("Out");
        await ExpectAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "  ", firstChannelName = "General" }), HttpStatusCode.BadRequest, null);
        await ExpectAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "T", firstChannelName = "a/b" }), HttpStatusCode.BadRequest, null);
        await ExpectAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "T", firstChannelName = "General", visibility = (int)TeamVisibility.OrgWide }),
            HttpStatusCode.Forbidden, "org_wide_admin_only");
        // Someone of another organisation is not a person here.
        await ExpectAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "T", firstChannelName = "General", memberIds = new[] { outsider.Id } }),
            HttpStatusCode.NotFound, "user_not_found");

        var (scope, db) = stack.Db(await TenantIdAsync(ann.Id));
        await using (scope)
        {
            db.Policies.Add(new Policy { Type = PolicyType.Teams, Name = "Global", IsDefault = true, Settings = """{"allowCreateTeams":false}""" });
            await db.SaveChangesAsync();
        }

        await ExpectAsync(await others[0].Client.PostAsJsonAsync("/api/v1/teams", new { name = "T", firstChannelName = "General" }), HttpStatusCode.Forbidden, "policy_denied");
    }

    [Fact]
    public async Task Deleted_teams_take_no_place_among_the_teams_a_person_may_own_or_be_in()
    {
        // BUG-363: 250 teams made and deleted once left their owner unable to make another.
        var (ann, others) = await PeopleAsync("Ann", "Ben");
        var ben = others[0];
        var (scope, db) = stack.Db(await TenantIdAsync(ann.Id));
        await using (scope)
        {
            var gone = Enumerable.Range(0, TeamLimits.MaxTeamsPerPerson).Select(i => new Team { Name = $"Gone {i}", DeletedAt = DateTimeOffset.UtcNow }).ToList();
            db.Teams.AddRange(gone);
            db.TeamMembers.AddRange(gone.Take(TeamLimits.MaxOwnedTeams).Select(team => new TeamMember { TeamId = team.Id, UserId = ann.Id, Role = TeamMemberRole.Owner }));
            db.TeamMembers.AddRange(gone.Select(team => new TeamMember { TeamId = team.Id, UserId = ben.Id, Role = TeamMemberRole.Member }));
            await db.SaveChangesAsync();

            await CreateTeamAsync(ann, "After many", "Chung", ben.Id);

            var kept = Enumerable.Range(0, TeamLimits.MaxOwnedTeams - 1).Select(i => new Team { Name = $"Kept {i}" }).ToList();
            db.Teams.AddRange(kept);
            db.TeamMembers.AddRange(kept.Select(team => new TeamMember { TeamId = team.Id, UserId = ann.Id, Role = TeamMemberRole.Owner }));
            await db.SaveChangesAsync();
        }

        await ExpectAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "One too many", firstChannelName = "Chung" }), HttpStatusCode.BadRequest, "teams_owned_full");
    }

    [Fact]
    public async Task Public_teams_are_found_without_accents_and_joined_by_anyone_in_the_organisation()
    {
        var (ann, others) = await PeopleAsync("Ann", "Ben");
        var ben = others[0];
        var open = (await CreateTeamAsync(ann, "Câu lạc bộ Đọc sách", "Chung", visibility: TeamVisibility.Public)).GetProperty("id").GetGuid();
        var closed = (await CreateTeamAsync(ann, "Đọc riêng", "Chung")).GetProperty("id").GetGuid();

        var found = await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/teams/public?q=doc%20sach"));
        found.EnumerateArray().Select(team => team.GetProperty("id").GetGuid()).Should().Equal(open);
        found[0].GetProperty("memberCount").GetInt32().Should().Be(1);

        var joined = await StackFixture.DataAsync(await ben.Client.PostAsync($"/api/v1/teams/{open}/join", null));
        joined.GetProperty("myRole").GetInt32().Should().Be((int)TeamMemberRole.Member);
        await ExpectAsync(await ben.Client.PostAsync($"/api/v1/teams/{open}/join", null), HttpStatusCode.Conflict, "already_team_member");
        (await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/teams/public"))).EnumerateArray().Should().BeEmpty();

        // "Discover private teams" (T-812, Off by default): "users can search for private teams" and "request to join".
        var (scope, db) = stack.Db(await TenantIdAsync(ann.Id));
        await using (scope)
        {
            var policy = new Policy { Type = PolicyType.Teams, Name = "Discover", Settings = """{"enablePrivateTeamDiscovery":true}""" };
            db.Policies.Add(policy);
            db.PolicyAssignments.Add(new PolicyAssignment { PolicyId = policy.Id, UserId = ben.Id, Type = PolicyType.Teams });
            await db.SaveChangesAsync();
        }

        var discovered = (await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/teams/public?q=rieng"))).EnumerateArray().Single();
        (discovered.GetProperty("id").GetGuid(), discovered.GetProperty("private").GetBoolean()).Should().Be((closed, true));
        await ExpectAsync(await ben.Client.PostAsync($"/api/v1/teams/{closed}/join", null), HttpStatusCode.NotFound, "team_not_found");
        (await StackFixture.DataAsync(await ben.Client.PostAsync($"/api/v1/teams/{closed}/link/join", null))).GetProperty("requestedTeamId").GetGuid()
            .Should().Be(closed, "the owners are asked");

        // "Anyone in the org": people of another organisation neither find nor join it.
        var (stranger, _) = await PeopleAsync("Stranger");
        (await StackFixture.DataAsync(await stranger.Client.GetAsync("/api/v1/teams/public"))).EnumerateArray().Should().BeEmpty();
        await ExpectAsync(await stranger.Client.PostAsync($"/api/v1/teams/{open}/join", null), HttpStatusCode.NotFound, "team_not_found");
        await ExpectAsync(await stranger.Client.GetAsync($"/api/v1/teams/{open}"), HttpStatusCode.NotFound, "team_not_found");
    }

    [Fact]
    public async Task Owners_manage_members_and_a_team_always_keeps_an_owner()
    {
        var (ann, others) = await PeopleAsync("Ann", "Ben", "Cat");
        var (ben, cat) = (others[0], others[1]);
        var id = (await CreateTeamAsync(ann, "Vận hành", "Chung", ben.Id)).GetProperty("id").GetGuid();

        await ExpectAsync(await ben.Client.PostAsJsonAsync($"/api/v1/teams/{id}/members", new { userIds = new[] { cat.Id } }), HttpStatusCode.Forbidden, "team_owner_required");
        await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{id}/members", new { userIds = new[] { cat.Id } }));
        await ExpectAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{id}/members", new { userIds = new[] { cat.Id } }), HttpStatusCode.Conflict, "already_team_member");
        await ExpectAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{id}/members", new { userIds = new[] { cat.Id }, role = (int)TeamMemberRole.Guest }),
            HttpStatusCode.BadRequest, null);

        // The only owner can neither leave nor step down.
        await ExpectAsync(await ann.Client.PostAsync($"/api/v1/teams/{id}/leave", null), HttpStatusCode.BadRequest, "team_last_owner");
        await ExpectAsync(await ann.Client.PutAsJsonAsync($"/api/v1/teams/{id}/members/{ann.Id}", new { role = (int)TeamMemberRole.Member }),
            HttpStatusCode.BadRequest, "team_last_owner");
        await ExpectAsync(await ann.Client.DeleteAsync($"/api/v1/teams/{id}/members/{ann.Id}"), HttpStatusCode.BadRequest, "remove_self_invalid");

        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/teams/{id}/members/{ben.Id}", new { role = (int)TeamMemberRole.Owner }));
        await StackFixture.DataAsync(await ann.Client.PostAsync($"/api/v1/teams/{id}/leave", null));
        await ExpectAsync(await ann.Client.GetAsync($"/api/v1/teams/{id}"), HttpStatusCode.NotFound, "team_not_found");

        // A removed member loses the team at once; adding them again works.
        await StackFixture.DataAsync(await ben.Client.DeleteAsync($"/api/v1/teams/{id}/members/{cat.Id}"));
        await ExpectAsync(await cat.Client.GetAsync($"/api/v1/teams/{id}"), HttpStatusCode.NotFound, "team_not_found");
        await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"/api/v1/teams/{id}/members", new { userIds = new[] { cat.Id, ann.Id } }));
        (await StackFixture.DataAsync(await cat.Client.GetAsync($"/api/v1/teams/{id}"))).GetProperty("myRole").GetInt32().Should().Be((int)TeamMemberRole.Member);

        await ExpectAsync(await cat.Client.PutAsJsonAsync($"/api/v1/teams/{id}", new { name = "X" }), HttpStatusCode.Forbidden, "team_owner_required");
        var renamed = await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync($"/api/v1/teams/{id}", new { name = "Vận hành 2", description = "Ca đêm" }));
        renamed.GetProperty("name").GetString().Should().Be("Vận hành 2");
        renamed.GetProperty("description").GetString().Should().Be("Ca đêm");
    }

    [Fact]
    public async Task Channel_names_follow_the_rules_and_stay_unique_ignoring_case()
    {
        var (ann, _) = await PeopleAsync("Ann");
        var id = (await CreateTeamAsync(ann, "Dự án", "Chung")).GetProperty("id").GetGuid();
        foreach (var bad in new[] { "", " ", "a#b", "x/y", "two..dots", "_hidden", ".dot", "end.", "CON", "desktop.ini", "a_vti_b", "tab\u0001", new string('k', 51) })
        {
            (await ann.Client.PostAsJsonAsync($"/api/v1/teams/{id}/channels", new { name = bad })).StatusCode.Should().Be(HttpStatusCode.BadRequest, bad);
        }

        var design = await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{id}/channels", new { name = "Thiết kế 🎨", description = "Bản vẽ" }));
        design.GetProperty("isGeneral").GetBoolean().Should().BeFalse();
        await ExpectAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{id}/channels", new { name = "THIẾT KẾ 🎨" }), HttpStatusCode.Conflict, "channel_name_taken");
        await ExpectAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{id}/channels", new { name = "chung" }), HttpStatusCode.Conflict, "channel_name_taken");

        // Two people creating the same name at the same moment: exactly one wins.
        var racing = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => ann.Client.PostAsJsonAsync($"/api/v1/teams/{id}/channels", new { name = "Đua" })));
        racing.Count(response => response.StatusCode == HttpStatusCode.OK).Should().Be(1);
        racing.Count(response => response.StatusCode == HttpStatusCode.Conflict).Should().Be(5);

        // The first channel can be renamed, not deleted.
        var general = (await StackFixture.DataAsync(await ann.Client.GetAsync($"/api/v1/teams/{id}"))).GetProperty("channels")[0].GetProperty("id").GetGuid();
        (await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/teams/{id}/channels/{general}", new { name = "Sảnh" })))
            .GetProperty("name").GetString().Should().Be("Sảnh");
        await ExpectAsync(await ann.Client.DeleteAsync($"/api/v1/teams/{id}/channels/{general}"), HttpStatusCode.BadRequest, "channel_general_fixed");
    }

    [Fact]
    public async Task A_deleted_channel_keeps_its_name_for_30_days_and_can_be_restored_until_then()
    {
        var (ann, _) = await PeopleAsync("Ann");
        var id = (await CreateTeamAsync(ann, "Kho", "Chung")).GetProperty("id").GetGuid();
        var old = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{id}/channels", new { name = "Lưu trữ" }))).GetProperty("id").GetGuid();
        await StackFixture.DataAsync(await ann.Client.DeleteAsync($"/api/v1/teams/{id}/channels/{old}"));

        (await StackFixture.DataAsync(await ann.Client.GetAsync($"/api/v1/teams/{id}"))).GetProperty("channels").GetArrayLength().Should().Be(1);
        var deleted = await StackFixture.DataAsync(await ann.Client.GetAsync($"/api/v1/teams/{id}/channels/deleted"));
        deleted.EnumerateArray().Single().GetProperty("id").GetGuid().Should().Be(old);
        await ExpectAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{id}/channels", new { name = "lưu trữ" }), HttpStatusCode.Conflict, "channel_name_taken");

        (await StackFixture.DataAsync(await ann.Client.PostAsync($"/api/v1/teams/{id}/channels/{old}/restore", null))).GetProperty("name").GetString().Should().Be("Lưu trữ");
        (await StackFixture.DataAsync(await ann.Client.GetAsync($"/api/v1/teams/{id}"))).GetProperty("channels").GetArrayLength().Should().Be(2);

        // After 30 days the channel is gone for good and its name is free again.
        await StackFixture.DataAsync(await ann.Client.DeleteAsync($"/api/v1/teams/{id}/channels/{old}"));
        var (scope, db) = stack.Db(await TenantIdAsync(ann.Id));
        await using (scope)
        {
            var row = await db.Channels.IgnoreQueryFilters().SingleAsync(channel => channel.Id == old);
            row.DeletedAt = DateTimeOffset.UtcNow.AddDays(-31);
            await db.SaveChangesAsync();
        }

        await ExpectAsync(await ann.Client.PostAsync($"/api/v1/teams/{id}/channels/{old}/restore", null), HttpStatusCode.NotFound, "channel_not_found");
        (await StackFixture.DataAsync(await ann.Client.GetAsync($"/api/v1/teams/{id}/channels/deleted"))).EnumerateArray().Should().BeEmpty();
        await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{id}/channels", new { name = "Lưu trữ" }));
    }

    [Fact]
    public async Task Owners_decide_whether_members_change_channels()
    {
        var (ann, others) = await PeopleAsync("Ann", "Ben");
        var ben = others[0];
        var id = (await CreateTeamAsync(ann, "Bán hàng", "Chung", ben.Id)).GetProperty("id").GetGuid();
        var mine = (await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"/api/v1/teams/{id}/channels", new { name = "Miền Bắc" }))).GetProperty("id").GetGuid();

        await ExpectAsync(await ben.Client.PutAsJsonAsync($"/api/v1/teams/{id}/settings", new { membersCanCreateUpdateChannels = false, membersCanDeleteRestoreChannels = false }),
            HttpStatusCode.Forbidden, "team_owner_required");
        var settings = await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/teams/{id}/settings",
            new { membersCanCreateUpdateChannels = false, membersCanDeleteRestoreChannels = false }));
        settings.GetProperty("settings").GetProperty("membersCanCreateUpdateChannels").GetBoolean().Should().BeFalse();

        await ExpectAsync(await ben.Client.PostAsJsonAsync($"/api/v1/teams/{id}/channels", new { name = "Miền Nam" }), HttpStatusCode.Forbidden, "team_permission_denied");
        await ExpectAsync(await ben.Client.PutAsJsonAsync($"/api/v1/teams/{id}/channels/{mine}", new { name = "Bắc" }), HttpStatusCode.Forbidden, "team_permission_denied");
        await ExpectAsync(await ben.Client.DeleteAsync($"/api/v1/teams/{id}/channels/{mine}"), HttpStatusCode.Forbidden, "team_permission_denied");
        await StackFixture.DataAsync(await ann.Client.DeleteAsync($"/api/v1/teams/{id}/channels/{mine}"));
        await ExpectAsync(await ben.Client.PostAsync($"/api/v1/teams/{id}/channels/{mine}/restore", null), HttpStatusCode.Forbidden, "team_permission_denied");
    }

    [Fact]
    public async Task An_archived_team_is_read_only_except_for_membership_and_can_be_reactivated()
    {
        var (ann, others) = await PeopleAsync("Ann", "Ben", "Cat");
        var (ben, cat) = (others[0], others[1]);
        var team = await CreateTeamAsync(ann, "Dự án cũ", "Chung", ben.Id, TeamVisibility.Public);
        var id = team.GetProperty("id").GetGuid();
        var channel = team.GetProperty("channels")[0].GetProperty("id").GetGuid();
        var post = (await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"/api/v1/teams/{id}/channels/{channel}/posts",
            new { clientMessageId = Guid.CreateVersion7(), text = "trước khi lưu trữ" }))).GetProperty("postId").GetGuid();

        await ExpectAsync(await ben.Client.PostAsync($"/api/v1/teams/{id}/archive", null), HttpStatusCode.Forbidden, "team_owner_required");
        (await StackFixture.DataAsync(await ann.Client.PostAsync($"/api/v1/teams/{id}/archive", null))).GetProperty("archived").GetBoolean().Should().BeTrue();

        // Still readable.
        (await StackFixture.DataAsync(await ben.Client.GetAsync($"/api/v1/teams/{id}/channels/{channel}/posts"))).GetArrayLength().Should().Be(1);
        // Frozen: no posts, replies, reactions, channel or settings changes.
        await ExpectAsync(await ben.Client.PostAsJsonAsync($"/api/v1/teams/{id}/channels/{channel}/posts", new { clientMessageId = Guid.CreateVersion7(), text = "x" }),
            HttpStatusCode.BadRequest, "team_archived");
        await ExpectAsync(await ben.Client.PostAsJsonAsync($"/api/v1/teams/{id}/channels/{channel}/posts/{post}/replies", new { clientMessageId = Guid.CreateVersion7(), text = "x" }),
            HttpStatusCode.BadRequest, "team_archived");
        await ExpectAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{id}/channels", new { name = "Mới" }), HttpStatusCode.BadRequest, "team_archived");
        await ExpectAsync(await ann.Client.PutAsJsonAsync($"/api/v1/teams/{id}", new { name = "Đổi" }), HttpStatusCode.BadRequest, "team_archived");
        await ExpectAsync(await ann.Client.PutAsJsonAsync($"/api/v1/teams/{id}/settings", new { membersCanCreateUpdateChannels = false, membersCanDeleteRestoreChannels = false }),
            HttpStatusCode.BadRequest, "team_archived");
        // Owners still manage people; an archived public team is neither listed nor joinable.
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/teams/{id}/members/{ben.Id}", new { role = (int)TeamMemberRole.Owner }));
        (await StackFixture.DataAsync(await cat.Client.GetAsync("/api/v1/teams/public"))).EnumerateArray().Should().BeEmpty();
        await ExpectAsync(await cat.Client.PostAsync($"/api/v1/teams/{id}/join", null), HttpStatusCode.NotFound, "team_not_found");

        (await StackFixture.DataAsync(await ben.Client.PostAsync($"/api/v1/teams/{id}/unarchive", null))).GetProperty("archived").GetBoolean().Should().BeFalse();
        await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"/api/v1/teams/{id}/channels/{channel}/posts/{post}/replies",
            new { clientMessageId = Guid.CreateVersion7(), text = "đã mở lại" }));
    }

    [Fact]
    public async Task A_deleted_team_disappears_for_everyone_with_its_channels_and_posts()
    {
        var (ann, others) = await PeopleAsync("Ann", "Ben");
        var ben = others[0];
        var team = await CreateTeamAsync(ann, "Sắp xoá", "Chung", ben.Id);
        var id = team.GetProperty("id").GetGuid();
        var channel = team.GetProperty("channels")[0].GetProperty("id").GetGuid();
        await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"/api/v1/teams/{id}/channels/{channel}/posts", new { clientMessageId = Guid.CreateVersion7(), text = "bài" }));

        await ExpectAsync(await ben.Client.DeleteAsync($"/api/v1/teams/{id}"), HttpStatusCode.Forbidden, "team_owner_required");
        await StackFixture.DataAsync(await ann.Client.DeleteAsync($"/api/v1/teams/{id}"));
        foreach (var person in new[] { ann, ben })
        {
            (await StackFixture.DataAsync(await person.Client.GetAsync("/api/v1/teams"))).EnumerateArray().Should().BeEmpty();
            await ExpectAsync(await person.Client.GetAsync($"/api/v1/teams/{id}/channels/{channel}/posts"), HttpStatusCode.NotFound, "team_not_found");
        }
    }

    [Fact]
    public async Task Owners_make_a_team_code_that_people_of_the_organisation_join_with_directly()
    {
        var tenant = "code-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonInAsync(TestUser.New(tenant, "Ann"));
        var ben = await PersonInAsync(TestUser.New(tenant, "Ben"));
        var cat = await PersonInAsync(TestUser.New(tenant, "Cat"));
        var guest = await PersonInAsync(TestUser.New(tenant, "Guest") with { Guest = true });
        var (stranger, _) = await PeopleAsync("Stranger");
        var team = await CreateTeamAsync(ann, "Riêng tư có mã", "Chung", ben.Id);
        var id = team.GetProperty("id").GetGuid();
        team.GetProperty("joinCode").ValueKind.Should().Be(JsonValueKind.Null);

        await ExpectAsync(await ben.Client.PostAsync($"/api/v1/teams/{id}/code", null), HttpStatusCode.Forbidden, "team_owner_required");
        var code = (await StackFixture.DataAsync(await ann.Client.PostAsync($"/api/v1/teams/{id}/code", null))).GetProperty("joinCode").GetString()!;
        code.Should().MatchRegex("^[23456789ABCDEFGHJKMNPQRSTUVWXYZ]{8}$");
        // Only owners see the code.
        (await StackFixture.DataAsync(await ben.Client.GetAsync($"/api/v1/teams/{id}"))).GetProperty("joinCode").ValueKind.Should().Be(JsonValueKind.Null);

        // Typed in lower case with a dash, it still works; a private team's owners approve first (T-056), asking twice asks once.
        var typed = code[..4].ToLowerInvariant() + "-" + code[4..];
        var asked = await StackFixture.DataAsync(await cat.Client.PostAsJsonAsync("/api/v1/teams/join-with-code", new { code = typed }));
        asked.GetProperty("team").ValueKind.Should().Be(JsonValueKind.Null);
        asked.GetProperty("requestedTeamName").GetString().Should().Be("Riêng tư có mã");
        await StackFixture.DataAsync(await cat.Client.PostAsJsonAsync("/api/v1/teams/join-with-code", new { code }));
        (await cat.Client.GetAsync($"/api/v1/teams/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var requests = await StackFixture.DataAsync(await ann.Client.GetAsync($"/api/v1/teams/{id}/requests"));
        requests.EnumerateArray().Should().ContainSingle().Which.GetProperty("requestedBy").GetGuid().Should().Be(cat.Id);
        await StackFixture.DataAsync(await ann.Client.PostAsync($"/api/v1/teams/{id}/requests/{cat.Id}/accept", null));
        (await StackFixture.DataAsync(await cat.Client.GetAsync($"/api/v1/teams/{id}"))).GetProperty("myRole").GetInt32().Should().Be((int)TeamMemberRole.Member);
        await ExpectAsync(await cat.Client.PostAsJsonAsync("/api/v1/teams/join-with-code", new { code }), HttpStatusCode.Conflict, "already_team_member");
        await ExpectAsync(await guest.Client.PostAsJsonAsync("/api/v1/teams/join-with-code", new { code }), HttpStatusCode.Forbidden, "team_code_guest");
        await ExpectAsync(await stranger.Client.PostAsJsonAsync("/api/v1/teams/join-with-code", new { code }), HttpStatusCode.NotFound, "team_code_not_found");
        await ExpectAsync(await stranger.Client.PostAsJsonAsync("/api/v1/teams/join-with-code", new { code = "0OIL1234" }), HttpStatusCode.BadRequest, null);

        // Reset: the old code stops working; removed: no code works.
        var reset = (await StackFixture.DataAsync(await ann.Client.PostAsync($"/api/v1/teams/{id}/code", null))).GetProperty("joinCode").GetString()!;
        reset.Should().NotBe(code);
        await StackFixture.DataAsync(await ann.Client.DeleteAsync($"/api/v1/teams/{id}/members/{cat.Id}"));
        await ExpectAsync(await cat.Client.PostAsJsonAsync("/api/v1/teams/join-with-code", new { code }), HttpStatusCode.NotFound, "team_code_not_found");
        await StackFixture.DataAsync(await ann.Client.DeleteAsync($"/api/v1/teams/{id}/code"));
        await ExpectAsync(await cat.Client.PostAsJsonAsync("/api/v1/teams/join-with-code", new { code = reset }), HttpStatusCode.NotFound, "team_code_not_found");

        // A public team's code joins at once: "No approvals are needed to join public teams."
        var open = (await CreateTeamAsync(ann, "Công khai có mã", "Chung", visibility: TeamVisibility.Public)).GetProperty("id").GetGuid();
        var openCode = (await StackFixture.DataAsync(await ann.Client.PostAsync($"/api/v1/teams/{open}/code", null))).GetProperty("joinCode").GetString()!;
        (await StackFixture.DataAsync(await cat.Client.PostAsJsonAsync("/api/v1/teams/join-with-code", new { code = openCode })))
            .GetProperty("team").GetProperty("myRole").GetInt32().Should().Be((int)TeamMemberRole.Member);
    }

    [Fact]
    public async Task A_link_to_a_team_joins_a_public_one_and_asks_a_private_ones_owners()
    {
        var tenant = "link-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonInAsync(TestUser.New(tenant, "Ann"));
        var cat = await PersonInAsync(TestUser.New(tenant, "Cat"));
        var guest = await PersonInAsync(TestUser.New(tenant, "Guest") with { Guest = true });
        var (stranger, _) = await PeopleAsync("Stranger");
        var closed = (await CreateTeamAsync(ann, "Ban giám đốc", "Chung")).GetProperty("id").GetGuid();
        var open = (await CreateTeamAsync(ann, "Câu lạc bộ", "Chung", visibility: TeamVisibility.Public)).GetProperty("id").GetGuid();

        // The link shows the team's name and kind to anyone of the organisation; nobody outside it.
        var seen = await StackFixture.DataAsync(await cat.Client.GetAsync($"/api/v1/teams/{closed}/link"));
        (seen.GetProperty("name").GetString(), seen.GetProperty("member").GetBoolean(), seen.GetProperty("requested").GetBoolean())
            .Should().Be(("Ban giám đốc", false, false));
        seen.GetProperty("visibility").GetInt32().Should().Be((int)TeamVisibility.Private);
        await ExpectAsync(await stranger.Client.GetAsync($"/api/v1/teams/{closed}/link"), HttpStatusCode.NotFound, "team_not_found");
        (await StackFixture.DataAsync(await ann.Client.GetAsync($"/api/v1/teams/{closed}/link"))).GetProperty("member").GetBoolean().Should().BeTrue();

        // Private: a request the owners approve; it shows as asked until then.
        var asked = await StackFixture.DataAsync(await cat.Client.PostAsync($"/api/v1/teams/{closed}/link/join", null));
        asked.GetProperty("team").ValueKind.Should().Be(JsonValueKind.Null);
        asked.GetProperty("requestedTeamId").GetGuid().Should().Be(closed);
        (await StackFixture.DataAsync(await cat.Client.GetAsync($"/api/v1/teams/{closed}/link"))).GetProperty("requested").GetBoolean().Should().BeTrue();
        (await cat.Client.GetAsync($"/api/v1/teams/{closed}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await StackFixture.DataAsync(await ann.Client.GetAsync($"/api/v1/teams/{closed}/requests"))).EnumerateArray().Should().ContainSingle()
            .Which.GetProperty("userId").GetGuid().Should().Be(cat.Id);

        // Public: in at once. Guests join neither way; an archived team's link works only for its members.
        (await StackFixture.DataAsync(await cat.Client.PostAsync($"/api/v1/teams/{open}/link/join", null)))
            .GetProperty("team").GetProperty("myRole").GetInt32().Should().Be((int)TeamMemberRole.Member);
        await ExpectAsync(await cat.Client.PostAsync($"/api/v1/teams/{open}/link/join", null), HttpStatusCode.Conflict, "already_team_member");
        await ExpectAsync(await guest.Client.PostAsync($"/api/v1/teams/{open}/link/join", null), HttpStatusCode.Forbidden, "team_link_guest");
        await StackFixture.DataAsync(await ann.Client.PostAsync($"/api/v1/teams/{closed}/archive", null));
        await ExpectAsync(await guest.Client.GetAsync($"/api/v1/teams/{closed}/link"), HttpStatusCode.NotFound, "team_not_found");
        await ExpectAsync(await cat.Client.PostAsync($"/api/v1/teams/{closed}/link/join", null), HttpStatusCode.NotFound, "team_not_found");
    }

    [Fact]
    public async Task Members_ask_owners_to_add_people_and_owners_accept_or_deny()
    {
        var (ann, others) = await PeopleAsync("Ann", "Ben", "Cat", "Dan");
        var (ben, cat, dan) = (others[0], others[1], others[2]);
        var id = (await CreateTeamAsync(ann, "Có duyệt", "Chung", ben.Id)).GetProperty("id").GetGuid();

        await ExpectAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{id}/requests", new { userIds = new[] { cat.Id } }), HttpStatusCode.BadRequest, "team_owner_adds_directly");
        var asked = await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"/api/v1/teams/{id}/requests", new { userIds = new[] { cat.Id, dan.Id } }));
        asked.GetArrayLength().Should().Be(2);
        // Asking again changes nothing (nor tells the owner again); a member cannot be asked for.
        (await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"/api/v1/teams/{id}/requests", new { userIds = new[] { cat.Id } }))).GetArrayLength().Should().Be(2);
        // The owner hears of it in the activity feed, once for the request (T-056); the member who asked does not.
        var told = (await StackFixture.DataAsync(await ann.Client.GetAsync("/api/v1/activity"))).EnumerateArray()
            .Where(item => item.GetProperty("kind").GetInt32() == (int)ActivityKind.TeamJoinRequest).ToList();
        told.Should().ContainSingle();
        told[0].GetProperty("actorId").GetGuid().Should().Be(ben.Id);
        told[0].GetProperty("teamId").GetGuid().Should().Be(id);
        await ExpectAsync(await ben.Client.PostAsJsonAsync($"/api/v1/teams/{id}/requests", new { userIds = new[] { ann.Id } }), HttpStatusCode.Conflict, "already_team_member");

        // Asking does not let anyone in.
        await ExpectAsync(await cat.Client.GetAsync($"/api/v1/teams/{id}"), HttpStatusCode.NotFound, "team_not_found");
        await ExpectAsync(await ben.Client.PostAsync($"/api/v1/teams/{id}/requests/{cat.Id}/accept", null), HttpStatusCode.Forbidden, "team_owner_required");
        var pending = await StackFixture.DataAsync(await ann.Client.GetAsync($"/api/v1/teams/{id}/requests"));
        pending.EnumerateArray().Select(item => item.GetProperty("requestedBy").GetGuid()).Should().AllBeEquivalentTo(ben.Id);

        (await StackFixture.DataAsync(await ann.Client.PostAsync($"/api/v1/teams/{id}/requests/{cat.Id}/accept", null))).GetArrayLength().Should().Be(1);
        (await StackFixture.DataAsync(await cat.Client.GetAsync($"/api/v1/teams/{id}"))).GetProperty("myRole").GetInt32().Should().Be((int)TeamMemberRole.Member);
        (await StackFixture.DataAsync(await ann.Client.PostAsync($"/api/v1/teams/{id}/requests/{dan.Id}/deny", null))).GetArrayLength().Should().Be(0);
        await ExpectAsync(await dan.Client.GetAsync($"/api/v1/teams/{id}"), HttpStatusCode.NotFound, "team_not_found");
        await ExpectAsync(await ann.Client.PostAsync($"/api/v1/teams/{id}/requests/{dan.Id}/accept", null), HttpStatusCode.NotFound, "team_request_not_found");
    }

    [Fact]
    public async Task Each_person_hides_pins_and_orders_their_own_teams_and_channels()
    {
        var (ann, others) = await PeopleAsync("Ann", "Ben");
        var ben = others[0];
        var first = await CreateTeamAsync(ann, "Bê", "Chung", ben.Id);
        var second = await CreateTeamAsync(ann, "A trước", "Chung", ben.Id);
        var (t1, t2) = (first.GetProperty("id").GetGuid(), second.GetProperty("id").GetGuid());
        var general = first.GetProperty("channels")[0].GetProperty("id").GetGuid();
        var news = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{t1}/channels", new { name = "Tin" }))).GetProperty("id").GetGuid();
        var talk = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{t2}/channels", new { name = "Bàn" }))).GetProperty("id").GetGuid();

        string Url(Guid team, Guid channel) => $"/api/v1/teams/{team}/channels/{channel}/preference";
        // The first channel may be hidden too (T-594): "Hiding all of the channels in a team will also hide the team".
        (await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync(Url(t1, general), new { hidden = true }))).GetProperty("hidden").GetBoolean().Should().BeTrue();
        (await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync(Url(t1, general), new { hidden = false }))).GetProperty("hidden").GetBoolean().Should().BeFalse();
        (await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync(Url(t1, news), new { hidden = true }))).GetProperty("hidden").GetBoolean().Should().BeTrue();
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync(Url(t2, talk), new { pinned = true }));
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync(Url(t1, general), new { pinned = true }));

        // Default order is by name; Ann's state is hers alone.
        var annTeams = (await StackFixture.DataAsync(await ann.Client.GetAsync("/api/v1/teams"))).EnumerateArray().ToList();
        annTeams.Select(team => team.GetProperty("id").GetGuid()).Should().Equal(t2, t1);
        var annChannels = annTeams.SelectMany(team => team.GetProperty("channels").EnumerateArray()).ToDictionary(channel => channel.GetProperty("id").GetGuid());
        annChannels[news].GetProperty("hidden").GetBoolean().Should().BeTrue();
        annChannels[talk].GetProperty("pinnedOrder").GetInt32().Should().Be(0);
        annChannels[general].GetProperty("pinnedOrder").GetInt32().Should().Be(1);
        var benChannels = (await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/teams"))).EnumerateArray()
            .SelectMany(team => team.GetProperty("channels").EnumerateArray()).ToList();
        benChannels.Should().OnlyContain(channel => !channel.GetProperty("hidden").GetBoolean() && channel.GetProperty("pinnedOrder").ValueKind == JsonValueKind.Null);

        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync("/api/v1/teams/order", new { ids = new[] { t1, t2 } }));
        (await StackFixture.DataAsync(await ann.Client.GetAsync("/api/v1/teams"))).EnumerateArray().Select(team => team.GetProperty("id").GetGuid()).Should().Equal(t1, t2);
        (await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/teams"))).EnumerateArray().Select(team => team.GetProperty("id").GetGuid()).Should().Equal(t2, t1);
        await ExpectAsync(await ann.Client.PutAsJsonAsync("/api/v1/teams/order", new { ids = new[] { t1 } }), HttpStatusCode.BadRequest, "teams_order_invalid");

        // A deleted channel's pin no longer counts in the order.
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync(Url(t1, news), new { hidden = false, pinned = true }));
        await StackFixture.DataAsync(await ann.Client.DeleteAsync($"/api/v1/teams/{t1}/channels/{news}"));
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync("/api/v1/teams/pinned-channels/order", new { ids = new[] { general, talk } }));
        var pins = (await StackFixture.DataAsync(await ann.Client.GetAsync("/api/v1/teams"))).EnumerateArray()
            .SelectMany(team => team.GetProperty("channels").EnumerateArray()).ToDictionary(channel => channel.GetProperty("id").GetGuid(), channel => channel.GetProperty("pinnedOrder"));
        pins[general].GetInt32().Should().Be(0);
        pins[talk].GetInt32().Should().Be(1);
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync(Url(t1, general), new { pinned = false }));
    }

    [Fact]
    public async Task A_team_is_made_from_another_with_the_chosen_parts_and_no_messages()
    {
        var (ann, others) = await PeopleAsync("Ann", "Ben", "Cat");
        var (ben, cat) = (others[0], others[1]);
        var source = await CreateTeamAsync(ann, "Mẫu dự án", "Sảnh", ben.Id, TeamVisibility.Public);
        var id = source.GetProperty("id").GetGuid();
        var general = source.GetProperty("channels")[0].GetProperty("id").GetGuid();
        await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{id}/channels", new { name = "Thiết kế", description = "Bản vẽ" }));
        await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{id}/channels", new { name = "Riêng", type = (int)ChannelType.Private }));
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/teams/{id}/settings", new { membersCanCreateUpdateChannels = false, membersCanDeleteRestoreChannels = false }));
        await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{id}/channels/{general}/posts", new { clientMessageId = Guid.CreateVersion7(), text = "không chép" }));

        await ExpectAsync(await ben.Client.PostAsJsonAsync($"/api/v1/teams/{id}/copy", new { name = "Không được" }), HttpStatusCode.Forbidden, "team_owner_required");
        var copy = await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{id}/copy",
            new { name = "Dự án mới", copyChannels = true, copySettings = true, copyMembers = true }));
        copy.GetProperty("visibility").GetInt32().Should().Be((int)TeamVisibility.Public);
        copy.GetProperty("settings").GetProperty("membersCanCreateUpdateChannels").GetBoolean().Should().BeFalse();
        copy.GetProperty("channels").EnumerateArray().Select(channel => channel.GetProperty("name").GetString()).Should().Equal("Sảnh", "Thiết kế");
        copy.GetProperty("channels")[1].GetProperty("description").GetString().Should().Be("Bản vẽ");
        var copyId = copy.GetProperty("id").GetGuid();
        var copyGeneral = copy.GetProperty("channels")[0].GetProperty("id").GetGuid();
        (await StackFixture.DataAsync(await ben.Client.GetAsync($"/api/v1/teams/{copyId}/channels/{copyGeneral}/posts"))).GetArrayLength().Should().Be(0);
        await ExpectAsync(await cat.Client.GetAsync($"/api/v1/teams/{copyId}"), HttpStatusCode.NotFound, "team_not_found");

        // Without members and channels: only the owner and the first channel.
        var bare = await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{id}/copy",
            new { name = "Trống", visibility = (int)TeamVisibility.Private, copyChannels = false, copySettings = false, copyMembers = false }));
        bare.GetProperty("visibility").GetInt32().Should().Be((int)TeamVisibility.Private);
        bare.GetProperty("channels").GetArrayLength().Should().Be(1);
        bare.GetProperty("settings").GetProperty("membersCanCreateUpdateChannels").GetBoolean().Should().BeTrue();
        await ExpectAsync(await ben.Client.GetAsync($"/api/v1/teams/{bare.GetProperty("id").GetGuid()}"), HttpStatusCode.NotFound, "team_not_found");
    }

    [Fact]
    public async Task Tags_group_team_members_and_follow_the_team_settings_and_limits()
    {
        var (ann, others) = await PeopleAsync("Ann", "Ben", "Cat", "Out");
        var (ben, cat, outsider) = (others[0], others[1], others[2]);
        var id = (await CreateTeamAsync(ann, "Có nhãn", "Chung", ben.Id)).GetProperty("id").GetGuid();
        await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{id}/members", new { userIds = new[] { cat.Id } }));

        // Members manage tags by default.
        var tag = await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"/api/v1/teams/{id}/tags", new { name = "Trực ca", userIds = new[] { ben.Id, cat.Id } }));
        tag.GetProperty("members").GetArrayLength().Should().Be(2);
        var tagId = tag.GetProperty("id").GetGuid();
        await ExpectAsync(await ben.Client.PostAsJsonAsync($"/api/v1/teams/{id}/tags", new { name = "TRỰC CA", userIds = new[] { ben.Id } }), HttpStatusCode.Conflict, "tag_name_taken");
        await ExpectAsync(await ben.Client.PostAsJsonAsync($"/api/v1/teams/{id}/tags", new { name = "Ngoài", userIds = new[] { outsider.Id } }), HttpStatusCode.BadRequest, "tag_members_not_in_team");
        await ExpectAsync(await ben.Client.PostAsJsonAsync($"/api/v1/teams/{id}/tags", new { name = "@lạ", userIds = new[] { ben.Id } }), HttpStatusCode.BadRequest, null);

        (await StackFixture.DataAsync(await cat.Client.PutAsJsonAsync($"/api/v1/teams/{id}/tags/{tagId}", new { name = "Trực đêm", userIds = new[] { cat.Id } })))
            .GetProperty("members").EnumerateArray().Select(member => member.GetProperty("userId").GetGuid()).Should().Equal(cat.Id);

        // Leaving the team drops someone from its tags.
        await StackFixture.DataAsync(await cat.Client.PostAsync($"/api/v1/teams/{id}/leave", null));
        (await StackFixture.DataAsync(await ann.Client.GetAsync($"/api/v1/teams/{id}/tags"))).EnumerateArray().Single().GetProperty("members").GetArrayLength().Should().Be(0);

        // Owners can keep tags to themselves; nobody else sees the team's tags.
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/teams/{id}/settings",
            new { membersCanCreateUpdateChannels = true, membersCanDeleteRestoreChannels = true, membersCanManageTags = false }));
        await ExpectAsync(await ben.Client.DeleteAsync($"/api/v1/teams/{id}/tags/{tagId}"), HttpStatusCode.Forbidden, "team_permission_denied");
        await ExpectAsync(await outsider.Client.GetAsync($"/api/v1/teams/{id}/tags"), HttpStatusCode.NotFound, "team_not_found");
        await StackFixture.DataAsync(await ann.Client.DeleteAsync($"/api/v1/teams/{id}/tags/{tagId}"));
        (await StackFixture.DataAsync(await ben.Client.GetAsync($"/api/v1/teams/{id}/tags"))).GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Owners_set_a_team_image_that_members_see()
    {
        var (ann, others) = await PeopleAsync("Ann", "Ben", "Out");
        var (ben, outsider) = (others[0], others[1]);
        var team = await CreateTeamAsync(ann, "Có ảnh", "Chung", ben.Id);
        var (id, general) = (team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
        byte[] png = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];
        var (image, _) = await FileUploadTests.UploadToChannelAsync(ann.Client, id, general, "logo.png", png);
        var (text, _) = await FileUploadTests.UploadToChannelAsync(ann.Client, id, general, "note.txt", "x"u8.ToArray());

        await ExpectAsync(await ben.Client.PutAsJsonAsync($"/api/v1/teams/{id}/image", new { fileId = image }), HttpStatusCode.Forbidden, "team_owner_required");
        await ExpectAsync(await ann.Client.PutAsJsonAsync($"/api/v1/teams/{id}/image", new { fileId = text }), HttpStatusCode.BadRequest, "team_image_invalid");
        var set = await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/teams/{id}/image", new { fileId = image }));
        set.GetProperty("imageKey").GetString().Should().Be(image!.Value.ToString("N"));

        var shown = await ben.Client.GetAsync($"/api/v1/teams/{id}/image");
        shown.StatusCode.Should().Be(HttpStatusCode.OK);
        (await shown.Content.ReadAsByteArrayAsync()).Should().Equal(png);
        (await outsider.Client.GetAsync($"/api/v1/teams/{id}/image")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // The image file survives the cleanup of unsent uploads.
        await using (var scope = stack.Api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<BlueChat.Infrastructure.Files.FileCleanup>().RunAsync(DateTimeOffset.UtcNow.AddDays(30), CancellationToken.None);
        }

        (await ben.Client.GetAsync($"/api/v1/teams/{id}/image")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/teams/{id}/image", new { fileId = (Guid?)null }))).GetProperty("imageKey").ValueKind.Should().Be(JsonValueKind.Null);
        (await ben.Client.GetAsync($"/api/v1/teams/{id}/image")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // One of BlueChat's own avatars instead of a file ("Select an avatar"); out of range or with a file too is refused.
        (await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/teams/{id}/image", new { avatar = 7 }))).GetProperty("imageKey").GetString()
            .Should().Be("avatar:7");
        (await ann.Client.PutAsJsonAsync($"/api/v1/teams/{id}/image", new { avatar = 13 })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ann.Client.PutAsJsonAsync($"/api/v1/teams/{id}/image", new { avatar = 2, fileId = image })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ben.Client.PutAsJsonAsync($"/api/v1/teams/{id}/image", new { avatar = 2 })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    private async Task<Person> PersonInAsync(TestUser user)
    {
        var client = stack.Client(stack.BlueId.Token(user));
        return new Person(client, (await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    [Fact]
    public async Task A_person_is_in_at_most_a_thousand_teams()
    {
        var (ann, others) = await PeopleAsync("Ann", "Ben");
        var ben = others[0];
        var open = (await CreateTeamAsync(ann, "Mở", "Chung", visibility: TeamVisibility.Public)).GetProperty("id").GetGuid();
        var closed = (await CreateTeamAsync(ann, "Kín", "Chung")).GetProperty("id").GetGuid();

        // Ben is in 1,000 teams already (written straight to the database, T-332).
        var tenantId = await TenantIdAsync(ben.Id);
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            var many = Enumerable.Range(0, TeamLimits.MaxTeamsPerPerson).Select(i => new Team { Name = $"Many {i}" }).ToList();
            db.Teams.AddRange(many);
            db.TeamMembers.AddRange(many.Select(team => new TeamMember { TenantId = tenantId, TeamId = team.Id, UserId = ben.Id, Role = TeamMemberRole.Member }));
            await db.SaveChangesAsync();
        }

        await ExpectAsync(await ben.Client.PostAsync($"/api/v1/teams/{open}/join", null), HttpStatusCode.Conflict, "teams_per_person_full");
        await ExpectAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{closed}/members", new { userIds = new[] { ben.Id } }), HttpStatusCode.Conflict,
            "teams_per_person_full");
        await ExpectAsync(await ben.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Thêm", firstChannelName = "Chung" }), HttpStatusCode.Conflict,
            "teams_per_person_full");
    }

    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<(Person First, List<Person> Others)> PeopleAsync(params string[] names)
    {
        var tenant = "team-" + Guid.NewGuid().ToString("N")[..10];
        var people = new List<Person>();
        foreach (var name in names)
        {
            var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)));
            var me = await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"));
            people.Add(new Person(client, me.GetProperty("userId").GetGuid()));
        }

        return (people[0], people.Skip(1).ToList());
    }

    private static async Task<JsonElement> CreateTeamAsync(Person owner, string name, string firstChannel, Guid? member = null,
        TeamVisibility visibility = TeamVisibility.Private) =>
        await StackFixture.DataAsync(await owner.Client.PostAsJsonAsync("/api/v1/teams", new
        {
            name, firstChannelName = firstChannel, visibility = (int)visibility, memberIds = member is null ? Array.Empty<Guid>() : [member.Value],
        }));

    private static async Task ExpectAsync(HttpResponseMessage response, HttpStatusCode status, string? code)
    {
        response.StatusCode.Should().Be(status);
        if (code is not null)
        {
            (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
        }
    }

    private async Task<Guid> TenantIdAsync(Guid userId)
    {
        var (scope, db) = stack.Db();
        await using (scope)
        {
            return await db.Users.IgnoreQueryFilters().Where(user => user.Id == userId).Select(user => user.TenantId).SingleAsync();
        }
    }
}
