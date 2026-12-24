using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BlueChat.Infrastructure.Files;
using BlueChat.Infrastructure.Persistence;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BlueChat.IntegrationTests;

/// <summary>The Files screen (spec 8.7, T-123): recent, shared by me, in teams — only files of messages one may read.</summary>
[Collection(StackCollection.Name)]
public sealed class FilesOverviewTests(StackFixture stack)
{
    [Fact]
    public async Task Each_view_lists_readable_files_newest_first()
    {
        var tenant = "fo-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var ben = await PersonAsync(tenant, "Ben");
        var outsider = await PersonAsync(tenant, "Out");
        var chat = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = ben.Id }))).GetProperty("id").GetGuid();
        var chatFile = await FileUploadTests.UploadAsync(ann.Client, chat, "hop-dong.pdf", Encoding.ASCII.GetBytes("%PDF-1.4\n%%EOF"));
        var carrying = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "hợp đồng", attachmentIds = new[] { chatFile } }))).GetProperty("id").GetGuid();
        var cursor = (await StackFixture.DataAsync(await ben.Client.GetAsync($"/api/v1/chats/{chat}/messages"))).GetProperty("changeCursor").GetInt64();

        var team = await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Pháp chế", firstChannelName = "Chung", memberIds = new[] { ann.Id } }));
        var (teamId, channel) = (team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
        var (channelFile, _) = await FileUploadTests.UploadToChannelAsync(ben.Client, teamId, channel, "quy-dinh.txt", Encoding.UTF8.GetBytes("quy định"));
        await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{channel}/posts",
            new { clientMessageId = Guid.CreateVersion7(), text = "quy định mới", attachmentIds = new[] { channelFile!.Value } }));

        (await ViewAsync(ann, "recent")).Select(Name).Should().Equal("quy-dinh.txt", "hop-dong.pdf");
        (await ViewAsync(ann, "sharedByMe")).Select(Name).Should().Equal("hop-dong.pdf");
        (await ViewAsync(ben, "sharedByMe")).Select(Name).Should().Equal("quy-dinh.txt");
        var inTeams = (await ViewAsync(ann, "inTeams")).Single();
        inTeams.GetProperty("place").GetString().Should().Be("Pháp chế · Chung");
        (await ViewAsync(outsider, "recent")).Should().BeEmpty();
        // T-362: what others sent me in chats, not what I sent or what a channel holds.
        (await ViewAsync(ben, "sharedWithMe")).Select(Name).Should().Equal("hop-dong.pdf");
        // Who shared it, so the Files screen can narrow to one person (T-362).
        var shared = (await ViewAsync(ben, "sharedWithMe")).Single();
        shared.GetProperty("senderId").GetGuid().Should().Be(ann.Id);
        shared.GetProperty("senderName").GetString().Should().Be("Ann");
        // A one-on-one chat goes by the other person, for each of them (BUG-208).
        shared.GetProperty("place").GetString().Should().Be("Ann");
        (await ViewAsync(ann, "sharedByMe")).Single().GetProperty("place").GetString().Should().Be("Ben");
        (await ViewAsync(ann, "sharedWithMe")).Should().BeEmpty();

        // T-122: only the uploader renames (never into a program) or deletes; the file then leaves its messages.
        (await ben.Client.PutAsJsonAsync($"/api/v1/files/{chatFile}/name", new { name = "cua-toi.pdf" })).StatusCode.Should().Be(System.Net.HttpStatusCode.NotFound);
        (await ann.Client.PutAsJsonAsync($"/api/v1/files/{chatFile}/name", new { name = "hop-dong.exe" })).StatusCode.Should().Be(System.Net.HttpStatusCode.BadRequest);
        (await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/files/{chatFile}/name", new { name = "hop-dong-da-ky.pdf" })))
            .GetProperty("name").GetString().Should().Be("hop-dong-da-ky.pdf");
        (await ViewAsync(ben, "recent")).Select(Name).Should().Contain("hop-dong-da-ky.pdf");
        // A chat already open learns of it: the message comes back through the change feed with the new name, unedited.
        var renamed = await StackFixture.DataAsync(await ben.Client.GetAsync($"/api/v1/chats/{chat}/changes?after={cursor}"));
        var again = renamed.GetProperty("messages").EnumerateArray().Single();
        again.GetProperty("id").GetGuid().Should().Be(carrying);
        again.GetProperty("attachments")[0].GetProperty("name").GetString().Should().Be("hop-dong-da-ky.pdf");
        again.GetProperty("editedAt").ValueKind.Should().Be(JsonValueKind.Null);
        cursor = renamed.GetProperty("changeCursor").GetInt64();
        await StackFixture.DataAsync(await ann.Client.DeleteAsync($"/api/v1/files/{chatFile}"));
        (await ViewAsync(ben, "recent")).Select(Name).Should().Equal("quy-dinh.txt");
        var deleted = (await StackFixture.DataAsync(await ben.Client.GetAsync($"/api/v1/chats/{chat}/changes?after={cursor}"))).GetProperty("messages")
            .EnumerateArray().Single();
        deleted.GetProperty("attachments").GetArrayLength().Should().Be(0);
        (await ben.Client.GetAsync($"/api/v1/files/{chatFile}/content")).StatusCode.Should().Be(System.Net.HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_new_version_replaces_the_content_everywhere_and_an_earlier_one_can_be_read_and_restored()
    {
        var tenant = "fv-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var ben = await PersonAsync(tenant, "Ben");
        var chat = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = ben.Id }))).GetProperty("id").GetGuid();
        var report = await FileUploadTests.UploadAsync(ann.Client, chat, "bao-cao.txt", Encoding.UTF8.GetBytes("bản nháp"));
        await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "báo cáo", attachmentIds = new[] { report } }));
        var cursor = (await StackFixture.DataAsync(await ben.Client.GetAsync($"/api/v1/chats/{chat}/messages"))).GetProperty("changeCursor").GetInt64();

        // The same address serves every version, so a browser must ask again each time (BUG-110): it may keep the bytes, and
        // gets "not modified" while the version stays.
        var draft = await ben.Client.GetAsync($"/api/v1/files/{report}/content");
        draft.Headers.CacheControl!.NoCache.Should().BeTrue();
        draft.Headers.CacheControl.MaxAge.Should().BeNull();
        var draftTag = draft.Headers.ETag!;
        using (var again = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/files/{report}/content"))
        {
            again.Headers.IfNoneMatch.Add(draftTag);
            (await ben.Client.SendAsync(again)).StatusCode.Should().Be(HttpStatusCode.NotModified);
        }

        // Only the uploader replaces a chat file, with an upload of their own into the same chat that was never sent.
        var bens = await FileUploadTests.UploadAsync(ben.Client, chat, "bao-cao.txt", Encoding.UTF8.GetBytes("của Ben"));
        (await ben.Client.PostAsJsonAsync($"/api/v1/files/{report}/versions", new { fileId = bens })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ann.Client.PostAsJsonAsync($"/api/v1/files/{report}/versions", new { fileId = bens })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var second = await FileUploadTests.UploadAsync(ann.Client, chat, "ban-moi.txt", Encoding.UTF8.GetBytes("bản chính thức"));
        var replaced = await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/files/{report}/versions", new { fileId = second }));
        replaced.GetProperty("version").GetInt32().Should().Be(2);
        replaced.GetProperty("name").GetString().Should().Be("bao-cao.txt");

        // The message shows the new content at once, unedited; Ben reads the new bytes through the same file.
        var changed = (await StackFixture.DataAsync(await ben.Client.GetAsync($"/api/v1/chats/{chat}/changes?after={cursor}"))).GetProperty("messages")
            .EnumerateArray().Single();
        changed.GetProperty("attachments")[0].GetProperty("size").GetInt64().Should().Be(Encoding.UTF8.GetByteCount("bản chính thức"));
        (await ben.Client.GetStringAsync($"/api/v1/files/{report}/content")).Should().Be("bản chính thức");
        using (var stale = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/files/{report}/content"))
        {
            stale.Headers.IfNoneMatch.Add(draftTag);
            var fresh = await ben.Client.SendAsync(stale);
            fresh.StatusCode.Should().Be(HttpStatusCode.OK, "the version kept by the browser is no longer the current one");
            (await fresh.Content.ReadAsStringAsync()).Should().Be("bản chính thức");
        }

        var versions = (await StackFixture.DataAsync(await ben.Client.GetAsync($"/api/v1/files/{report}/versions"))).EnumerateArray().ToList();
        versions.Select(v => v.GetProperty("version").GetInt32()).Should().Equal(2, 1);
        versions[0].GetProperty("current").GetBoolean().Should().BeTrue();
        var first = versions[1].GetProperty("id").GetGuid();
        (await ben.Client.GetStringAsync($"/api/v1/files/{first}/content")).Should().Be("bản nháp");

        // The upload now keeps the earlier version: it cannot be sent, renamed or deleted on its own.
        (await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "lại", attachmentIds = new[] { second } })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ann.Client.DeleteAsync($"/api/v1/files/{second}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Restoring makes the earlier content the newest version; the content it replaces stays in the list.
        (await ben.Client.PostAsync($"/api/v1/files/{report}/versions/{first}/restore", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await StackFixture.DataAsync(await ann.Client.PostAsync($"/api/v1/files/{report}/versions/{first}/restore", null)))
            .GetProperty("version").GetInt32().Should().Be(3);
        (await ben.Client.GetStringAsync($"/api/v1/files/{report}/content")).Should().Be("bản nháp");
        versions = (await StackFixture.DataAsync(await ben.Client.GetAsync($"/api/v1/files/{report}/versions"))).EnumerateArray().ToList();
        versions.Select(v => v.GetProperty("version").GetInt32()).Should().Equal(3, 2);
        (await ben.Client.GetStringAsync($"/api/v1/files/{versions[1].GetProperty("id").GetGuid()}/content")).Should().Be("bản chính thức");
        versions[0].GetProperty("by").GetGuid().Should().Be(ann.Id);

        // A file in a channel's Files tab is shared: any member of the channel adds a version.
        var team = await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Kế toán", firstChannelName = "Chung", memberIds = new[] { ben.Id } }));
        var (teamId, channel) = (team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
        var (sheet, _) = await FileUploadTests.UploadToChannelAsync(ann.Client, teamId, channel, "so-lieu.csv", Encoding.UTF8.GetBytes("a,1"));
        await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{channel}/files", new { fileId = sheet!.Value }));
        var (bensSheet, _) = await FileUploadTests.UploadToChannelAsync(ben.Client, teamId, channel, "so-lieu.csv", Encoding.UTF8.GetBytes("a,2"));
        (await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"/api/v1/files/{sheet.Value}/versions", new { fileId = bensSheet!.Value })))
            .GetProperty("version").GetInt32().Should().Be(2);
        (await ann.Client.GetStringAsync($"/api/v1/files/{sheet.Value}/content")).Should().Be("a,2");
        var library = (await StackFixture.DataAsync(await ann.Client.GetAsync($"/api/v1/teams/{teamId}/channels/{channel}/files"))).EnumerateArray().ToList();
        library.Should().ContainSingle(f => f.GetProperty("name").GetString() == "so-lieu.csv");

        // Earlier versions are not unsent uploads: the cleanup keeps them while the file lives and removes them once it is deleted.
        await using (var scope = stack.Api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<FileCleanup>().RunAsync(DateTimeOffset.UtcNow.AddDays(8), CancellationToken.None);
        }

        (await ben.Client.GetStringAsync($"/api/v1/files/{versions[1].GetProperty("id").GetGuid()}/content")).Should().Be("bản chính thức");
        await StackFixture.DataAsync(await ann.Client.DeleteAsync($"/api/v1/files/{report}"));
        await using (var scope = stack.Api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<FileCleanup>().RunAsync(DateTimeOffset.UtcNow, CancellationToken.None);
            var db = scope.ServiceProvider.GetRequiredService<BlueChatDbContext>();
            (await db.Files.IgnoreQueryFilters().Where(f => f.VersionOf == report).Select(f => f.DeletedAt).ToListAsync())
                .Should().ContainSingle().Which.Should().NotBeNull();
        }
    }

    private sealed record Person(HttpClient Client, Guid Id);

    private static string? Name(JsonElement file) => file.GetProperty("name").GetString();

    [Fact]
    public async Task Files_I_opened_come_last_opened_first_and_only_files_I_may_read_count()
    {
        // T-708: "Select from the list of recently opened files" when attaching.
        var tenant = "ro-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var ben = await PersonAsync(tenant, "Ben");
        var outsider = await PersonAsync(tenant, "Out");
        var chat = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = ben.Id }))).GetProperty("id").GetGuid();
        var plan = await FileUploadTests.UploadAsync(ann.Client, chat, "plan.pdf", Encoding.ASCII.GetBytes("%PDF-1.4\n%%EOF"));
        var budget = await FileUploadTests.UploadAsync(ann.Client, chat, "budget.pdf", Encoding.ASCII.GetBytes("%PDF-1.4\n%%EOF"));
        var unopened = await FileUploadTests.UploadAsync(ann.Client, chat, "other.pdf", Encoding.ASCII.GetBytes("%PDF-1.4\n%%EOF"));
        await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "files", attachmentIds = new[] { plan, budget, unopened } }));

        (await ViewAsync(ben, "recentlyOpened")).Should().BeEmpty();
        (await ben.Client.PostAsync($"/api/v1/files/{budget}/opened", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await Task.Delay(20);
        (await ben.Client.PostAsync($"/api/v1/files/{plan}/opened", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await ViewAsync(ben, "recentlyOpened")).Select(Name).Should().Equal("plan.pdf", "budget.pdf");
        await Task.Delay(20);
        (await ben.Client.PostAsync($"/api/v1/files/{budget}/opened", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await ViewAsync(ben, "recentlyOpened")).Select(Name).Should().Equal("budget.pdf", "plan.pdf");
        (await ViewAsync(ann, "recentlyOpened")).Should().BeEmpty("each person's own");
        (await outsider.Client.PostAsync($"/api/v1/files/{plan}/opened", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Favorites_list_the_files_I_marked_last_marked_first_and_only_files_I_may_read()
    {
        // T-735: "Favorites" "shows files you've marked as your favorite files."
        var tenant = "fav-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var ben = await PersonAsync(tenant, "Ben");
        var outsider = await PersonAsync(tenant, "Out");
        var chat = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = ben.Id }))).GetProperty("id").GetGuid();
        var plan = await FileUploadTests.UploadAsync(ann.Client, chat, "plan.pdf", Encoding.ASCII.GetBytes("%PDF-1.4\n%%EOF"));
        var budget = await FileUploadTests.UploadAsync(ann.Client, chat, "budget.pdf", Encoding.ASCII.GetBytes("%PDF-1.4\n%%EOF"));
        await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "files", attachmentIds = new[] { plan, budget } }));

        (await ViewAsync(ben, "favorites")).Should().BeEmpty();
        (await ben.Client.PutAsJsonAsync($"/api/v1/files/{plan}/favorite", new { favorite = true })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await Task.Delay(20);
        (await ben.Client.PutAsJsonAsync($"/api/v1/files/{budget}/favorite", new { favorite = true })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await ben.Client.PutAsJsonAsync($"/api/v1/files/{budget}/favorite", new { favorite = true })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await ViewAsync(ben, "favorites")).Select(Name).Should().Equal("budget.pdf", "plan.pdf");
        // Every view says which are mine.
        (await ViewAsync(ben, "recent")).Should().OnlyContain(f => f.GetProperty("favorite").GetBoolean());
        (await ViewAsync(ann, "recent")).Should().OnlyContain(f => !f.GetProperty("favorite").GetBoolean(), "each person's own");

        // Taken off, and marked again.
        (await ben.Client.PutAsJsonAsync($"/api/v1/files/{plan}/favorite", new { favorite = false })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await ViewAsync(ben, "favorites")).Select(Name).Should().Equal("budget.pdf");
        (await ben.Client.PutAsJsonAsync($"/api/v1/files/{plan}/favorite", new { favorite = true })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await ViewAsync(ben, "favorites")).Select(Name).Should().Equal("plan.pdf", "budget.pdf");
        (await outsider.Client.PutAsJsonAsync($"/api/v1/files/{plan}/favorite", new { favorite = true })).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_uploader_describes_an_image_with_alt_text_before_and_after_sending()
    {
        // T-707: "Enter alt text up to 240 characters, then select Save."; editable after sending; only images, only the uploader.
        var tenant = "alt-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var ben = await PersonAsync(tenant, "Ben");
        var chat = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = ben.Id }))).GetProperty("id").GetGuid();
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 0, 0, 0, 1, 0, 0, 0, 1, 8, 6, 0, 0, 0];
        var image = await FileUploadTests.UploadAsync(ann.Client, chat, "chart.png", png);
        var pdf = await FileUploadTests.UploadAsync(ann.Client, chat, "notes.pdf", Encoding.ASCII.GetBytes("%PDF-1.4\n%%EOF"));

        (await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/files/{image}/alt-text", new { altText = " Sales by month " })))
            .GetProperty("altText").GetString().Should().Be("Sales by month");
        (await ann.Client.PutAsJsonAsync($"/api/v1/files/{image}/alt-text", new { altText = new string('a', 241) })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var notImage = await ann.Client.PutAsJsonAsync($"/api/v1/files/{pdf}/alt-text", new { altText = "x" });
        notImage.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await notImage.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("alt_text_images_only");
        (await ben.Client.PutAsJsonAsync($"/api/v1/files/{image}/alt-text", new { altText = "mine" })).StatusCode.Should().Be(HttpStatusCode.NotFound);

        await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "", attachmentIds = new[] { image } }));
        var page = await StackFixture.DataAsync(await ben.Client.GetAsync($"/api/v1/chats/{chat}/messages"));
        page.GetProperty("messages").EnumerateArray().Last().GetProperty("attachments")[0].GetProperty("altText").GetString().Should().Be("Sales by month");

        // After sending: the open chat gets the message again with the new description; empty removes it.
        var cursor = page.GetProperty("changeCursor").GetInt64();
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/files/{image}/alt-text", new { altText = "Sales by month, 2026" }));
        (await StackFixture.DataAsync(await ben.Client.GetAsync($"/api/v1/chats/{chat}/changes?after={cursor}"))).GetProperty("messages")[0]
            .GetProperty("attachments")[0].GetProperty("altText").GetString().Should().Be("Sales by month, 2026");
        (await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/files/{image}/alt-text", new { altText = "" })))
            .GetProperty("altText").ValueKind.Should().Be(JsonValueKind.Null);
    }

    private async Task<Person> PersonAsync(string tenant, string name)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)));
        return new Person(client, (await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private static async Task<List<JsonElement>> ViewAsync(Person person, string view) =>
        (await StackFixture.DataAsync(await person.Client.GetAsync($"/api/v1/files/overview?view={view}"))).EnumerateArray().ToList();
}
