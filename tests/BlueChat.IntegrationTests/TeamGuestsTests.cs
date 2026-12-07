using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;

namespace BlueChat.IntegrationTests;

/// <summary>Team owners invite guests by e-mail through BlueID (T-240, docs/00 D85, contract 1.26 4.1).</summary>
[Collection(StackCollection.Name)]
public sealed class TeamGuestsTests(StackFixture stack)
{
    [Fact]
    public async Task An_owner_adds_a_guest_by_e_mail_who_finds_the_team_on_first_sign_in()
    {
        var tid = "guest-" + Guid.NewGuid().ToString("N")[..10];
        var owner = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Owner Oanh")));
        var member = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Member Minh")));
        var memberId = (await StackFixture.DataAsync(await member.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var team = await StackFixture.DataAsync(await owner.PostAsJsonAsync("/api/v1/teams",
            new { name = "Dự án đối tác", firstChannelName = "Chung", memberIds = new[] { memberId } }));
        var id = team.GetProperty("id").GetGuid();

        await ExpectAsync(await member.PostAsJsonAsync($"/api/v1/teams/{id}/guests", new { email = "lan@doitac.vn" }), HttpStatusCode.Forbidden, "team_owner_required");
        await ExpectAsync(await owner.PostAsJsonAsync($"/api/v1/teams/{id}/guests", new { email = "not-an-address" }), HttpStatusCode.BadRequest, null);

        var members = await StackFixture.DataAsync(await owner.PostAsJsonAsync($"/api/v1/teams/{id}/guests", new { email = "Lan@DoiTac.vn", displayName = "Lan (Đối tác)" }));
        var guest = members.EnumerateArray().Single(m => m.GetProperty("role").GetInt32() == (int)TeamMemberRole.Guest);
        guest.GetProperty("displayName").GetString().Should().Be("Lan (Đối tác)");
        var sub = stack.BlueId.Guests[(tid, "lan@doitac.vn")];

        // Once more: BlueID answers "existing", BlueChat says the person is already in.
        await ExpectAsync(await owner.PostAsJsonAsync($"/api/v1/teams/{id}/guests", new { email = "lan@doitac.vn" }), HttpStatusCode.Conflict, "already_team_member");

        // The guest accepts and signs in: the same person, already in the team, as a guest.
        using var lan = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Lan (Đối tác)", "lan@doitac.vn") with { Subject = sub, Guest = true }));
        var me = await StackFixture.DataAsync(await lan.GetAsync("/api/v1/me"));
        me.GetProperty("userId").GetGuid().Should().Be(guest.GetProperty("userId").GetGuid());
        var teams = await StackFixture.DataAsync(await lan.GetAsync("/api/v1/teams"));
        teams.EnumerateArray().Single().GetProperty("myRole").GetInt32().Should().Be((int)TeamMemberRole.Guest);

        // BlueID's policy says no: its code comes through.
        stack.BlueId.RefuseGuestInvitations(tid, "guest_invitations_disabled");
        await ExpectAsync(await owner.PostAsJsonAsync($"/api/v1/teams/{id}/guests", new { email = "binh@doitac.vn" }), HttpStatusCode.Forbidden, "guest_invitations_disabled");
    }

    private static async Task ExpectAsync(HttpResponseMessage response, HttpStatusCode status, string? code)
    {
        response.StatusCode.Should().Be(status);
        if (code is not null)
        {
            (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
        }
    }
}
