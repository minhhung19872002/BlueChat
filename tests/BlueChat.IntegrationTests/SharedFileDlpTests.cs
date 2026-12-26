using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>BUG-343: a file put straight into a Files tab, a new version of a shared file and its new name are judged by DLP (T-254) as a file
/// sent in a post is, with the same way past it: a reason, which is audited.</summary>
[Collection(StackCollection.Name)]
public sealed class SharedFileDlpTests(StackFixture stack)
{
    private async Task<(HttpClient Client, Guid Id)> PersonAsync(string tenant, string name, string[]? roles = null)
    {
        var user = TestUser.New(tenant, name);
        var client = stack.Client(stack.BlueId.Token(roles is null ? user : user with { Roles = roles }), "en");
        return (client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private static async Task<(Guid Team, Guid Channel)> TeamAsync(HttpClient owner, string name)
    {
        var team = await DataAsync(await owner.PostAsJsonAsync("/api/v1/teams", new { name, firstChannelName = "General" }));
        return (team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
    }

    private static async Task<Guid> UploadAsync(HttpClient client, (Guid Team, Guid Channel) place, string name, string text) =>
        (await FileUploadTests.UploadToChannelAsync(client, place.Team, place.Channel, name, Encoding.UTF8.GetBytes(text))).Item1!.Value;

    private static string Tab((Guid Team, Guid Channel) place) => $"/api/v1/teams/{place.Team}/channels/{place.Channel}/files";

    private static Task PolicyAsync(HttpClient officer, string keyword, RetentionLocations locations, bool allowOverride) => DataAsync(officer.PostAsJsonAsync(
        "/api/v1/admin/compliance/dlp", new { name = keyword, types = 0, keywords = new[] { keyword }, locations = (int)locations, allowOverride }));

    private static async Task<JsonElement> DataAsync(Task<HttpResponseMessage> response) => await StackFixture.DataAsync(await response);

    private static async Task RefusedAsync(Task<HttpResponseMessage> sending, string code)
    {
        var response = await sending;
        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
    }

    private static async Task<string> AuditAsync(HttpClient officer, string action) => (await DataAsync(officer.GetAsync($"/api/v1/admin/audit?action={action}"))).GetRawText();

    [Fact]
    public async Task A_file_put_straight_into_a_Files_tab_its_versions_and_its_name_are_judged_as_in_a_post()
    {
        var tenant = "fdlp-" + Guid.NewGuid().ToString("N")[..10];
        var (ann, _) = await PersonAsync(tenant, "Ann");
        var (officer, _) = await PersonAsync(tenant, "Officer", ["Chat.ComplianceReader"]);
        var place = await TeamAsync(ann, "Ops");
        var early = await UploadAsync(ann, place, "early.txt", "Bình Minh, before there was a policy");
        await DataAsync(ann.PostAsJsonAsync(Tab(place), new { fileId = early }));
        await DataAsync(ann.PostAsJsonAsync($"/api/v1/files/{early}/versions", new { fileId = await UploadAsync(ann, place, "early.txt", "nothing") }));
        await PolicyAsync(officer, "Tuyệt mật", RetentionLocations.ChannelMessages, allowOverride: false);
        await PolicyAsync(officer, "Bình Minh", RetentionLocations.ChannelMessages, allowOverride: true);

        // Into the tab: refused outright, or for want of a reason.
        var secret = await UploadAsync(ann, place, "a.txt", "tuyệt mật");
        await RefusedAsync(ann.PostAsJsonAsync(Tab(place), new { fileId = secret, dlpOverrideReason = "I may" }), "file_dlp_blocked");
        var code = await UploadAsync(ann, place, "b.txt", "Bình Minh plan");
        await RefusedAsync(ann.PostAsJsonAsync(Tab(place), new { fileId = code }), "file_dlp_override_needed");
        (await DataAsync(ann.GetAsync(Tab(place)))).EnumerateArray().Select(file => file.GetProperty("name").GetString()).Should().Equal("early.txt");
        await DataAsync(ann.PostAsJsonAsync(Tab(place), new { fileId = code, dlpOverrideReason = "for the tab" }));

        // A new version of a clean file, and an earlier version made current again.
        var clean = await UploadAsync(ann, place, "clean.txt", "clean");
        await DataAsync(ann.PostAsJsonAsync(Tab(place), new { fileId = clean }));
        await RefusedAsync(ann.PostAsJsonAsync($"/api/v1/files/{clean}/versions", new { fileId = secret }), "file_dlp_blocked");
        var next = await UploadAsync(ann, place, "clean.txt", "Bình Minh again");
        await RefusedAsync(ann.PostAsJsonAsync($"/api/v1/files/{clean}/versions", new { fileId = next }), "file_dlp_override_needed");
        (await ann.GetStringAsync($"/api/v1/files/{clean}/content")).Should().Be("clean");
        await DataAsync(ann.PostAsJsonAsync($"/api/v1/files/{clean}/versions", new { fileId = next, dlpOverrideReason = "for the version" }));
        var version = (await DataAsync(ann.GetAsync($"/api/v1/files/{early}/versions")))[1].GetProperty("id").GetGuid();
        await RefusedAsync(ann.PostAsync($"/api/v1/files/{early}/versions/{version}/restore", null), "file_dlp_override_needed");
        await DataAsync(ann.PostAsJsonAsync($"/api/v1/files/{early}/versions/{version}/restore", new { dlpOverrideReason = "for the return" }));

        // A name.
        var named = await UploadAsync(ann, place, "named.txt", "named");
        await DataAsync(ann.PostAsJsonAsync(Tab(place), new { fileId = named }));
        await RefusedAsync(ann.PutAsJsonAsync($"/api/v1/files/{named}/name", new { name = "tuyệt mật.txt" }), "file_dlp_blocked");
        await RefusedAsync(ann.PutAsJsonAsync($"/api/v1/files/{named}/name", new { name = "Bình Minh.txt" }), "file_dlp_override_needed");
        await DataAsync(ann.PutAsJsonAsync($"/api/v1/files/{named}/name", new { name = "Bình Minh.txt", dlpOverrideReason = "for the name" }));

        (await AuditAsync(officer, "dlp.override")).Should().Contain("for the tab").And.Contain("for the version").And.Contain("for the return").And.Contain("for the name");
        (await AuditAsync(officer, "dlp.blocked")).Should().Contain(place.Channel.ToString());
    }

    [Fact]
    public async Task A_move_or_copy_to_another_channel_takes_a_reason_too()
    {
        var tenant = "fdlp-" + Guid.NewGuid().ToString("N")[..10];
        var (ann, _) = await PersonAsync(tenant, "Ann");
        var (officer, _) = await PersonAsync(tenant, "Officer", ["Chat.ComplianceReader"]);
        var from = await TeamAsync(ann, "Ops");
        var to = await TeamAsync(ann, "Sales");
        var file = await UploadAsync(ann, from, "plan.txt", "Bình Minh plan");
        await DataAsync(ann.PostAsJsonAsync(Tab(from), new { fileId = file }));
        await PolicyAsync(officer, "Bình Minh", RetentionLocations.ChannelMessages, allowOverride: true);
        async Task<string?> TransferAsync(bool copy, string? reason)
        {
            var result = await DataAsync(ann.PostAsJsonAsync("/api/v1/files/transfer", new
            {
                teamId = from.Team, channelId = from.Channel, targetTeamId = to.Team, targetChannelId = to.Channel, copy, onClash = 1,
                items = new[] { new { kind = 0, id = file } }, dlpOverrideReason = reason,
            }));
            return result.GetProperty("items")[0].GetProperty("code").GetString();
        }

        (await TransferAsync(copy: true, null)).Should().Be("file_dlp_override_needed");
        (await TransferAsync(copy: true, "Sales asked")).Should().BeNull();
        (await TransferAsync(copy: false, " ")).Should().Be("file_dlp_override_needed");
        (await TransferAsync(copy: false, "Sales has it now")).Should().BeNull();
        (await AuditAsync(officer, "dlp.override")).Should().Contain("Sales asked").And.Contain("Sales has it now").And.Contain(to.Channel.ToString());
    }

    [Fact]
    public async Task A_new_version_or_name_of_a_file_sent_in_a_chat_is_judged_by_the_policies_for_chats()
    {
        var tenant = "fdlp-" + Guid.NewGuid().ToString("N")[..10];
        var (ann, _) = await PersonAsync(tenant, "Ann");
        var (_, bob) = await PersonAsync(tenant, "Bob");
        var (officer, _) = await PersonAsync(tenant, "Officer", ["Chat.ComplianceReader"]);
        await PolicyAsync(officer, "Bình Minh", RetentionLocations.Chats, allowOverride: false);
        await PolicyAsync(officer, "Kênh", RetentionLocations.ChannelMessages, allowOverride: false);
        var chat = (await DataAsync(ann.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob }))).GetProperty("id").GetGuid();
        var file = await FileUploadTests.UploadAsync(ann, chat, "a.txt", "clean"u8.ToArray());
        // Not sent yet: judged when it is.
        await DataAsync(ann.PutAsJsonAsync($"/api/v1/files/{file}/name", new { name = "Bình Minh.txt" }));
        await RefusedAsync(ann.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "see", attachmentIds = new[] { file } }), "dlp_blocked");
        await DataAsync(ann.PutAsJsonAsync($"/api/v1/files/{file}/name", new { name = "Kênh.txt" }));
        await DataAsync(ann.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "see", attachmentIds = new[] { file } }));
        await RefusedAsync(ann.PutAsJsonAsync($"/api/v1/files/{file}/name", new { name = "Bình Minh.txt" }), "file_dlp_blocked");
        var next = await FileUploadTests.UploadAsync(ann, chat, "a.txt", Encoding.UTF8.GetBytes("Bình Minh"));
        await RefusedAsync(ann.PostAsJsonAsync($"/api/v1/files/{file}/versions", new { fileId = next }), "file_dlp_blocked");
    }
}
