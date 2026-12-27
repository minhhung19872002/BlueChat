using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Application.Features.Files;
using BlueChat.Domain;
using BlueChat.Infrastructure.Compliance;
using BlueChat.Infrastructure.Files;
using BlueChat.Infrastructure.Identity;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>T-988 (docs/00 D150): moving and copying files and folders of a channel's Files tab within the channel, to another channel and to
/// another team.</summary>
[Collection(StackCollection.Name)]
public sealed class FileTransferTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id, Guid Tenant);

    private sealed record Place(Guid Team, Guid Channel)
    {
        public string Path => $"/api/v1/teams/{Team}/channels/{Channel}";
    }

    private static string NewTenant() => "move-" + Guid.NewGuid().ToString("N")[..10];

    private async Task<Person> PersonAsync(string tenant, string name, string[]? roles = null, bool guest = false)
    {
        var user = TestUser.New(tenant, name) with { Guest = guest };
        var client = stack.Client(stack.BlueId.Token(roles is null ? user : user with { Roles = roles }), "en");
        var me = await DataAsync(await client.GetAsync("/api/v1/me"));
        return new Person(client, me.GetProperty("userId").GetGuid(), me.GetProperty("tenantId").GetGuid());
    }

    private static async Task<Place> TeamAsync(Person owner, string name, params Guid[] members)
    {
        var team = await DataAsync(await owner.Client.PostAsJsonAsync("/api/v1/teams", new { name, firstChannelName = "General", memberIds = members }));
        return new Place(team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
    }

    private static async Task<Place> ChannelAsync(Person owner, Guid team, string name, int type = 0, params Guid[] members) =>
        new(team, (await DataAsync(await owner.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels", new { name, type, memberIds = members }))).GetProperty("id").GetGuid());

    private static async Task<Guid> FileAsync(Person person, Place place, string name, string text = "x", Guid? folder = null)
    {
        var (file, _) = await FileUploadTests.UploadToChannelAsync(person.Client, place.Team, place.Channel, name, System.Text.Encoding.UTF8.GetBytes(text));
        await DataAsync(await person.Client.PostAsJsonAsync($"{place.Path}/files", new { fileId = file, folderId = folder }));
        return file!.Value;
    }

    private static async Task<Guid> FolderAsync(Person person, Place place, string name, Guid? parent = null) =>
        (await DataAsync(await person.Client.PostAsJsonAsync($"{place.Path}/folders", new { name, parentId = parent }))).GetProperty("id").GetGuid();

    private static Task<HttpResponseMessage> SendAsync(Person person, Place from, Place to, bool copy, IEnumerable<TransferItem> items, Guid? folder = null,
        NameClash clash = NameClash.Ask) =>
        person.Client.PostAsJsonAsync("/api/v1/files/transfer", new
        {
            teamId = from.Team, channelId = from.Channel, targetTeamId = to.Team, targetChannelId = to.Channel, targetFolderId = folder, copy, onClash = (int)clash,
            items = items.Select(item => new { kind = (int)item.Kind, id = item.Id, folderId = item.FolderId }),
        });

    private static async Task<JsonElement> TransferAsync(Person person, Place from, Place to, bool copy, IEnumerable<TransferItem> items, Guid? folder = null,
        NameClash clash = NameClash.Ask) => await DataAsync(await SendAsync(person, from, to, copy, items, folder, clash));

    private static TransferItem File(Guid id, Guid? folder = null) => new(TransferKind.File, id, folder);

    private static TransferItem Folder(Guid id) => new(TransferKind.Folder, id);

    private static List<(TransferStatus Status, string? Code)> Outcomes(JsonElement result) => result.GetProperty("items").EnumerateArray()
        .Select(item => ((TransferStatus)item.GetProperty("status").GetInt32(), item.GetProperty("code").GetString())).ToList();

    private static async Task<List<string>> NamesAsync(Person person, Place place, Guid? folder = null) =>
        (await DataAsync(await person.Client.GetAsync($"{place.Path}/files{(folder is null ? "" : $"?folderId={folder}")}"))).EnumerateArray()
        .Select(file => file.GetProperty("name").GetString()!).Order(StringComparer.Ordinal).ToList();

    private static async Task<List<JsonElement>> FoldersAsync(Person person, Place place) =>
        (await DataAsync(await person.Client.GetAsync($"{place.Path}/folders"))).EnumerateArray().ToList();

    private static async Task RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.Should().Be(status);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
    }

    /// <summary>A folder with everything in it, as the web client does it: the folder, its files in batches, then the emptied folders.</summary>
    private static async Task<List<(TransferStatus Status, string? Code)>> WholeAsync(Person person, Place from, Place to, bool copy, Guid folder, NameClash clash = NameClash.Ask)
    {
        var first = await TransferAsync(person, from, to, copy, [Folder(folder)], clash: clash);
        var outcomes = Outcomes(first);
        var next = first.GetProperty("next").EnumerateArray().Select(item => File(item.GetProperty("fileId").GetGuid(), item.GetProperty("folderId").GetGuid())).ToList();
        if (next.Count > 0)
        {
            outcomes.AddRange(Outcomes(await TransferAsync(person, from, to, copy, next, clash: NameClash.KeepBoth)));
        }

        var left = first.GetProperty("leftFolders").EnumerateArray().Select(id => id.GetGuid()).ToList();
        if (left.Count > 0)
        {
            await DataAsync(await person.Client.PostAsJsonAsync("/api/v1/files/transfer/empty-folders", new { teamId = from.Team, channelId = from.Channel, folderIds = left }));
        }

        return outcomes;
    }

    [Fact]
    public async Task Chosen_files_and_folders_come_as_one_zip_with_only_what_the_channel_shows()
    {
        // T-1004.
        var tenant = NewTenant();
        var ann = await PersonAsync(tenant, "Ann");
        var ben = await PersonAsync(tenant, "Ben");
        var out_ = await PersonAsync(tenant, "Outsider");
        var place = await TeamAsync(ann, "Zip team", ben.Id);
        var other = await ChannelAsync(ann, place.Team, "Other");
        var plans = await FolderAsync(ann, place, "Plans");
        var inner = await FolderAsync(ann, place, "Quý 1", plans);
        await FolderAsync(ann, place, "Later", plans);
        await FileAsync(ann, place, "deep.txt", "deep", inner);
        await FileAsync(ann, place, "plan.txt", "plan", plans);
        var top = await FileAsync(ann, place, "top.txt", "first");
        var elsewhere = await FileAsync(ann, other, "secret.txt");
        Task<HttpResponseMessage> ZipAsync(Person who, Guid[] files, Guid[] folders) =>
            who.Client.PostAsJsonAsync("/api/v1/files/zip", new { teamId = place.Team, channelId = place.Channel, fileIds = files, folderIds = folders });

        var answer = await ZipAsync(ben, [top], [plans]);
        answer.StatusCode.Should().Be(HttpStatusCode.OK);
        answer.Content.Headers.ContentType!.MediaType.Should().Be("application/zip");
        answer.Content.Headers.ContentDisposition!.FileNameStar.Should().Be("General.zip");
        using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(await answer.Content.ReadAsByteArrayAsync()));
        zip.Entries.Select(e => e.FullName).Should().BeEquivalentTo("Plans/Quý 1/deep.txt", "Plans/plan.txt", "Plans/Later/", "top.txt");
        using var reader = new StreamReader(zip.GetEntry("Plans/Quý 1/deep.txt")!.Open());
        (await reader.ReadToEndAsync()).Should().Be("deep");
        // One folder gives the ZIP its name.
        (await ZipAsync(ben, [], [plans])).Content.Headers.ContentDisposition!.FileNameStar.Should().Be("Plans.zip");

        (await ZipAsync(out_, [top], [])).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ZipAsync(ben, [elsewhere], [])).StatusCode.Should().Be(HttpStatusCode.NotFound, "a file of another channel is not of this one");
        (await ZipAsync(ben, [], [])).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await DataAsync(await ann.Client.DeleteAsync($"/api/v1/files/{top}"));
        (await ZipAsync(ben, [top], [])).StatusCode.Should().Be(HttpStatusCode.NotFound);
        FilesZipRules.Part("..\\..\\up:\u0001.txt..").Should().Be(".._.._up__.txt");
        FilesZipRules.Part("..").Should().Be("_");
    }

    [Fact]
    public async Task Files_of_a_chat_come_as_one_zip_to_the_people_in_it()
    {
        // T-1004: without a channel; the page names the ZIP after the chat.
        var tenant = NewTenant();
        var ann = await PersonAsync(tenant, "Ann");
        var ben = await PersonAsync(tenant, "Ben");
        var outsider = await PersonAsync(tenant, "Outsider");
        var chat = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = ben.Id }))).GetProperty("id").GetGuid();
        var first = await FileUploadTests.UploadAsync(ann.Client, chat, "plan.txt", "one"u8.ToArray());
        var second = await FileUploadTests.UploadAsync(ann.Client, chat, "plan.txt", "two"u8.ToArray());
        await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "", attachmentIds = new[] { first, second } }));
        static Task<HttpResponseMessage> ZipAsync(Person who, Guid[] files, Guid[]? folders = null) =>
            who.Client.PostAsJsonAsync("/api/v1/files/zip", new { fileIds = files, folderIds = folders });

        var answer = await ZipAsync(ben, [first, second]);
        answer.StatusCode.Should().Be(HttpStatusCode.OK);
        answer.Content.Headers.ContentDisposition!.FileNameStar.Should().BeNull();
        using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(await answer.Content.ReadAsByteArrayAsync()));
        zip.Entries.Should().HaveCount(2);
        zip.Entries.Select(e => e.FullName).Should().OnlyHaveUniqueItems().And.Contain("plan.txt");
        (await ZipAsync(outsider, [first])).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ZipAsync(ben, [first], [Guid.NewGuid()])).StatusCode.Should().Be(HttpStatusCode.BadRequest, "folders are a channel's");
    }

    [Fact]
    public async Task Several_files_and_folders_move_within_a_channel_and_each_says_what_became_of_it()
    {
        var tenant = NewTenant();
        var ann = await PersonAsync(tenant, "Ann");
        var ben = await PersonAsync(tenant, "Ben");
        var here = await TeamAsync(ann, "Ops", ben.Id);
        var plans = await FolderAsync(ann, here, "Plans");
        var inner = await FolderAsync(ann, here, "Inner", plans);
        var notes = await FolderAsync(ann, here, "Notes");
        var a = await FileAsync(ann, here, "a.txt");
        var b = await FileAsync(ann, here, "b.txt");
        var inPlans = await FileAsync(ann, here, "B.TXT", folder: plans);
        var (posted, _) = await FileUploadTests.UploadToChannelAsync(ann.Client, here.Team, here.Channel, "posted.txt", "p"u8.ToArray());
        await DataAsync(await ann.Client.PostAsJsonAsync($"{here.Path}/posts", new { clientMessageId = Guid.NewGuid(), text = "see", attachmentIds = new[] { posted } }));

        // Anyone who may post here organises the files (as T-083); the clash (letter case aside), the posted file and the missing one are told.
        var result = await TransferAsync(ben, here, here, copy: false, [File(a), File(b), File(posted!.Value), File(Guid.NewGuid()), Folder(notes), File(inPlans)], plans);
        Outcomes(result).Should().Equal((TransferStatus.Done, null), (TransferStatus.Conflict, null), (TransferStatus.Failed, "file_in_post"),
            (TransferStatus.Failed, "file_not_found"), (TransferStatus.Done, null), (TransferStatus.Failed, "already_there"));
        result.GetProperty("items")[2].GetProperty("message").GetString().Should().StartWith("This file was sent in a post");
        (await NamesAsync(ben, here, plans)).Should().Equal("B.TXT", "a.txt");
        (await NamesAsync(ben, here)).Should().Equal("b.txt", "posted.txt");

        // Keeping both numbers the one that arrives; nothing is overwritten.
        var kept = await TransferAsync(ben, here, here, copy: false, [File(b)], plans, NameClash.KeepBoth);
        kept.GetProperty("items")[0].GetProperty("savedAs").GetString().Should().Be("b (1).txt");
        (await NamesAsync(ben, here, plans)).Should().Equal("B.TXT", "a.txt", "b (1).txt");

        // A folder goes neither into itself nor into one inside it, moved or copied.
        Outcomes(await TransferAsync(ben, here, here, copy: false, [Folder(plans)], plans)).Should().Equal((TransferStatus.Failed, "folder_into_itself"));
        Outcomes(await TransferAsync(ben, here, here, copy: false, [Folder(plans)], inner)).Should().Equal((TransferStatus.Failed, "folder_into_itself"));
        Outcomes(await TransferAsync(ben, here, here, copy: true, [Folder(plans)], inner)).Should().Equal((TransferStatus.Failed, "folder_into_itself"));
        Outcomes(await TransferAsync(ben, here, here, copy: false, [Folder(notes)], Guid.NewGuid())).Should().Equal((TransferStatus.Failed, "folder_not_found"));
        // Two folders of one name are never in one place.
        await FolderAsync(ann, here, "notes");
        Outcomes(await TransferAsync(ben, here, here, copy: false, [Folder(notes)])).Should().Equal((TransferStatus.Conflict, null));
        Outcomes(await TransferAsync(ben, here, here, copy: false, [Folder(notes)], clash: NameClash.KeepBoth)).Should().Equal((TransferStatus.Done, null));
        (await FoldersAsync(ben, here)).Where(folder => folder.GetProperty("parentId").ValueKind == JsonValueKind.Null).Select(folder => folder.GetProperty("name").GetString())
            .Should().BeEquivalentTo("Plans", "notes", "Notes (1)");
        (await SendAsync(ben, here, here, false, [])).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await SendAsync(ben, here, here, false, Enumerable.Range(0, 101).Select(_ => File(Guid.NewGuid())))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_moved_file_keeps_its_address_and_versions_and_follows_the_new_channels_readers()
    {
        var tenant = NewTenant();
        var ann = await PersonAsync(tenant, "Ann");
        var ben = await PersonAsync(tenant, "Ben");
        var cy = await PersonAsync(tenant, "Cy");
        var from = await TeamAsync(ann, "Ops", ben.Id);
        var to = await TeamAsync(ann, "Sales", cy.Id);
        var file = await FileAsync(ann, from, "plan.txt", "first");
        var (update, _) = await FileUploadTests.UploadToChannelAsync(ann.Client, from.Team, from.Channel, "plan.txt", "second"u8.ToArray());
        await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/files/{file}/versions", new { fileId = update }));
        await ann.Client.PutAsJsonAsync($"/api/v1/files/{file}/favorite", new { favorite = true });

        Outcomes(await TransferAsync(ann, from, to, copy: false, [File(file)])).Should().Equal((TransferStatus.Done, null));
        (await NamesAsync(ann, from)).Should().BeEmpty();
        (await NamesAsync(cy, to)).Should().Equal("plan.txt");
        (await cy.Client.GetStringAsync($"/api/v1/files/{file}/content")).Should().Be("second");
        (await ben.Client.GetAsync($"/api/v1/files/{file}/content")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var versions = (await DataAsync(await cy.Client.GetAsync($"/api/v1/files/{file}/versions"))).EnumerateArray().ToList();
        versions.Should().HaveCount(2);
        var old = versions.Single(version => !version.GetProperty("current").GetBoolean()).GetProperty("id").GetGuid();
        (await cy.Client.GetStringAsync($"/api/v1/files/{old}/content")).Should().Be("first");
        // A version can still be added and brought back in the new place.
        var (third, _) = await FileUploadTests.UploadToChannelAsync(cy.Client, to.Team, to.Channel, "plan.txt", "third"u8.ToArray());
        await DataAsync(await cy.Client.PostAsJsonAsync($"/api/v1/files/{file}/versions", new { fileId = third }));
        await DataAsync(await cy.Client.PostAsync($"/api/v1/files/{file}/versions/{old}/restore", null));
        (await cy.Client.GetStringAsync($"/api/v1/files/{file}/content")).Should().Be("first");

        var (scope, db) = stack.Db(ann.Tenant);
        await using (scope)
        {
            (await db.Files.Where(row => row.Id == file || row.VersionOf == file).Select(row => row.ChannelId).Distinct().ToListAsync()).Should().Equal(to.Channel);
            (await db.AuditLogs.IgnoreQueryFilters().CountAsync(row => row.TenantId == ann.Tenant && row.Action == "files.moved" && row.EntityId == to.Channel.ToString()))
                .Should().Be(1);
        }
    }

    [Fact]
    public async Task A_copy_has_its_own_bytes_and_counts_for_storage_and_the_original_can_go()
    {
        var tenant = NewTenant();
        var ann = await PersonAsync(tenant, "Ann");
        var ben = await PersonAsync(tenant, "Ben");
        var from = await TeamAsync(ann, "Ops", ben.Id);
        var to = await TeamAsync(ann, "Sales", ben.Id);
        async Task<long> StoredAsync()
        {
            var (scope, db) = stack.Db(ann.Tenant);
            await using (scope)
            {
                var blueId = await db.Tenants.IgnoreQueryFilters().Where(row => row.Id == ann.Tenant).Select(row => row.BlueIdTenantId).SingleAsync();
                return (await new BlueChatTenantStatus(db).GetAsync(blueId, CancellationToken.None)).StorageBytes ?? 0;
            }
        }

        var file = await FileAsync(ann, from, "plan.txt", "0123456789");
        var (posted, _) = await FileUploadTests.UploadToChannelAsync(ann.Client, from.Team, from.Channel, "posted.txt", "in a post"u8.ToArray());
        await DataAsync(await ann.Client.PostAsJsonAsync($"{from.Path}/posts", new { clientMessageId = Guid.NewGuid(), text = "see", attachmentIds = new[] { posted } }));
        var before = await StoredAsync();

        // A file of a post can be copied; the post keeps its own.
        Outcomes(await TransferAsync(ben, from, to, copy: true, [File(file), File(posted!.Value)])).Should().Equal((TransferStatus.Done, null), (TransferStatus.Done, null));
        (await StoredAsync()).Should().Be(before + 10 + 9);
        (await NamesAsync(ann, from)).Should().Equal("plan.txt", "posted.txt");
        (await NamesAsync(ann, to)).Should().Equal("plan.txt", "posted.txt");
        await DataAsync(await ann.Client.DeleteAsync($"/api/v1/files/{file}"));
        // The cleanup of files never sent leaves the copies.
        await using (var scope = stack.Api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<FileCleanup>().RunAsync(DateTimeOffset.UtcNow.AddDays(8), CancellationToken.None);
        }

        var copy = (await DataAsync(await ann.Client.GetAsync($"{to.Path}/files"))).EnumerateArray().Single(entry => entry.GetProperty("name").GetString() == "plan.txt")
            .GetProperty("fileId").GetGuid();
        copy.Should().NotBe(file);
        (await ann.Client.GetStringAsync($"/api/v1/files/{copy}/content")).Should().Be("0123456789");
        (await StoredAsync()).Should().Be(before + 9);

        // A second copy asks first, and the refused one leaves nothing behind.
        Outcomes(await TransferAsync(ben, from, to, copy: true, [File(posted.Value)])).Should().Equal((TransferStatus.Conflict, null));
        (await StoredAsync()).Should().Be(before + 9);
    }

    [Fact]
    public async Task A_folder_goes_to_another_team_with_everything_in_it()
    {
        var tenant = NewTenant();
        var ann = await PersonAsync(tenant, "Ann");
        var from = await TeamAsync(ann, "Ops");
        var to = await TeamAsync(ann, "Sales");
        var plans = await FolderAsync(ann, from, "Plans");
        var q1 = await FolderAsync(ann, from, "Q1", plans);
        await FolderAsync(ann, from, "Empty", plans);
        await FileAsync(ann, from, "top.txt", folder: plans);
        await FileAsync(ann, from, "deep.txt", "deep", q1);
        await FileAsync(ann, from, "deep.txt", "twin", q1);

        (await WholeAsync(ann, from, to, copy: true, plans)).Should().OnlyContain(outcome => outcome.Status == TransferStatus.Done);
        (await FoldersAsync(ann, from)).Should().HaveCount(3);
        // Moving now meets the copy's name.
        (await WholeAsync(ann, from, to, copy: false, plans)).Should().Equal((TransferStatus.Conflict, null));
        (await WholeAsync(ann, from, to, copy: false, plans, NameClash.KeepBoth)).Should().OnlyContain(outcome => outcome.Status == TransferStatus.Done);
        (await FoldersAsync(ann, from)).Should().BeEmpty();
        var there = await FoldersAsync(ann, to);
        there.Select(folder => folder.GetProperty("name").GetString()).Should().BeEquivalentTo("Plans", "Q1", "Empty", "Plans (1)", "Q1", "Empty");
        var moved = there.Single(folder => folder.GetProperty("name").GetString() == "Plans (1)").GetProperty("id").GetGuid();
        (await NamesAsync(ann, to, moved)).Should().Equal("top.txt");
        var deep = there.Single(folder => folder.GetProperty("name").GetString() == "Q1" && folder.GetProperty("parentId").GetGuid() == moved).GetProperty("id").GetGuid();
        (await NamesAsync(ann, to, deep)).Should().Equal("deep (1).txt", "deep.txt");
    }

    [Fact]
    public async Task The_server_asks_for_the_rights_in_both_channels()
    {
        var tenant = NewTenant();
        var ann = await PersonAsync(tenant, "Ann");
        var ben = await PersonAsync(tenant, "Ben");
        var gail = await PersonAsync(tenant, "Gail", guest: true);
        var other = await PersonAsync(NewTenant(), "Other");
        var ops = await TeamAsync(ann, "Ops", ben.Id, gail.Id);
        var sales = await TeamAsync(ann, "Sales");
        var secret = await ChannelAsync(ann, ops.Team, "Secret", 1);
        var shared = await ChannelAsync(ann, sales.Team, "Shared", 2, ben.Id);
        var old = await ChannelAsync(ann, ops.Team, "Old");
        var elsewhere = await TeamAsync(other, "Elsewhere");
        var file = await FileAsync(ann, ops, "plan.txt");
        var hidden = await FileAsync(ann, secret, "hidden.txt");
        var kept = await FileAsync(ann, old, "kept.txt");
        var folder = await FolderAsync(ann, secret, "Hidden folder");
        await DataAsync(await ann.Client.PutAsJsonAsync($"{old.Path}/archived", new { archived = true }));

        foreach (var copy in new[] { true, false })
        {
            // Not in the destination's team, not in the private channel (either way), another organisation (either way).
            await RefusedAsync(await SendAsync(ben, ops, sales, copy, [File(file)]), HttpStatusCode.NotFound, "team_not_found");
            await RefusedAsync(await SendAsync(ben, ops, secret, copy, [File(file)]), HttpStatusCode.NotFound, "channel_not_found");
            await RefusedAsync(await SendAsync(ben, secret, ops, copy, [File(hidden)]), HttpStatusCode.NotFound, "channel_not_found");
            await RefusedAsync(await SendAsync(ann, ops, elsewhere, copy, [File(file)]), HttpStatusCode.NotFound, "team_not_found");
            await RefusedAsync(await SendAsync(other, ops, elsewhere, copy, [File(file)]), HttpStatusCode.NotFound, "team_not_found");
            await RefusedAsync(await SendAsync(gail, ops, sales, copy, [File(file)]), HttpStatusCode.NotFound, "team_not_found");
            // Things of a channel one can't read, named as if they were in one that one can; a folder of another channel as the destination.
            Outcomes(await TransferAsync(ben, ops, ops, copy, [File(hidden), Folder(folder)])).Should()
                .Equal((TransferStatus.Failed, "file_not_found"), (TransferStatus.Failed, "folder_not_found"));
            Outcomes(await TransferAsync(ben, ops, ops, copy, [File(file)], folder)).Should().Equal((TransferStatus.Failed, "folder_not_found"));
            // An archived channel takes nothing.
            await RefusedAsync(await SendAsync(ann, ops, old, copy, [File(file)]), HttpStatusCode.BadRequest, "channel_archived");
        }

        // Nothing leaves an archived channel, but it can be read, so copied.
        await RefusedAsync(await SendAsync(ann, old, ops, false, [File(kept)]), HttpStatusCode.BadRequest, "channel_archived");
        Outcomes(await TransferAsync(ann, old, ops, true, [File(kept)])).Should().Equal((TransferStatus.Done, null));

        // Someone who is only in the shared channel puts things there, and a guest works in the team they are in.
        Outcomes(await TransferAsync(ben, ops, shared, true, [File(file)])).Should().Equal((TransferStatus.Done, null));
        var guests = await FolderAsync(gail, ops, "For guests");
        Outcomes(await TransferAsync(gail, ops, ops, false, [File(file)], guests)).Should().Equal((TransferStatus.Done, null));
        await RefusedAsync(await ben.Client.PostAsJsonAsync("/api/v1/files/transfer/empty-folders", new { teamId = secret.Team, channelId = secret.Channel, folderIds = new[] { folder } }),
            HttpStatusCode.NotFound, "channel_not_found");
        // Naming a folder that holds something leaves it.
        (await DataAsync(await ben.Client.PostAsJsonAsync("/api/v1/files/transfer/empty-folders", new { teamId = ops.Team, channelId = ops.Channel, folderIds = new[] { guests, folder } })))
            .GetProperty("removed").GetInt32().Should().Be(0);

        await DataAsync(await ann.Client.PostAsync($"/api/v1/teams/{sales.Team}/archive", null));
        await RefusedAsync(await SendAsync(ann, ops, sales, true, [File(file)]), HttpStatusCode.BadRequest, "team_archived");
    }

    [Fact]
    public async Task A_hold_or_a_teams_retention_keeps_its_files_in_the_team()
    {
        var tenant = NewTenant();
        var ann = await PersonAsync(tenant, "Ann");
        var officer = await PersonAsync(tenant, "Officer", ["Chat.ComplianceReader"]);
        var held = await TeamAsync(ann, "Held");
        var free = await TeamAsync(ann, "Free");
        var second = await ChannelAsync(ann, held.Team, "Second");
        var folder = await FolderAsync(ann, held, "Case");
        var file = await FileAsync(ann, held, "evidence.txt", folder: folder);
        var hold = (await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/holds", new { name = "Case 7", teamIds = new[] { held.Team } })))
            .GetProperty("id").GetGuid();

        // The file of the folder stays, and its folder with it.
        (await WholeAsync(ann, held, free, copy: false, folder)).Should().Equal((TransferStatus.Done, null), (TransferStatus.Failed, "file_kept"));
        (await NamesAsync(ann, held, folder)).Should().Equal("evidence.txt");
        // A copy may leave, and within the team the hold still covers it.
        Outcomes(await TransferAsync(ann, held, free, copy: true, [File(file)])).Should().Equal((TransferStatus.Done, null));
        Outcomes(await TransferAsync(ann, held, second, copy: false, [File(file)])).Should().Equal((TransferStatus.Done, null));

        // Released, the delay hold still keeps it (T-964); after that a retention policy of this team alone does, until its days are over.
        await DataAsync(await officer.Client.PostAsync($"/api/v1/admin/compliance/holds/{hold}/release", null));
        Outcomes(await TransferAsync(ann, second, free, copy: false, [File(file)], clash: NameClash.KeepBoth)).Should().Equal((TransferStatus.Failed, "file_kept"));
        await ChangeAsync(ann.Tenant, db => db.LegalHolds.Where(row => row.Id == hold)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.ReleasedAt, DateTimeOffset.UtcNow - RetentionRules.DelayHold - TimeSpan.FromDays(1))));
        await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/retention", new
        {
            name = "Keep a year", locations = (int)RetentionLocations.ChannelFiles, action = (int)RetentionAction.Retain, days = 365, teamIds = new[] { held.Team },
        }));
        Outcomes(await TransferAsync(ann, second, free, copy: false, [File(file)], clash: NameClash.KeepBoth)).Should().Equal((TransferStatus.Failed, "file_kept"));
        await ChangeAsync(ann.Tenant, db => db.Files.Where(row => row.Id == file).ExecuteUpdateAsync(set => set.SetProperty(row => row.CreatedAt, DateTimeOffset.UtcNow.AddDays(-366))));
        Outcomes(await TransferAsync(ann, second, free, copy: false, [File(file)], clash: NameClash.KeepBoth)).Should().Equal((TransferStatus.Done, null));
        await ChangeAsync(ann.Tenant, async db =>
            // Moving does not start the clock again.
            (await db.Files.Where(row => row.Id == file).Select(row => row.CreatedAt).SingleAsync()).Should().BeBefore(DateTimeOffset.UtcNow.AddDays(-365)));
    }

    [Fact]
    public async Task Labels_barriers_blocked_types_and_dlp_hold_for_a_transfer()
    {
        var tenant = NewTenant();
        var ann = await PersonAsync(tenant, "Ann");
        var ben = await PersonAsync(tenant, "Ben");
        var admin = await PersonAsync(tenant, "Admin", ["Chat.Admin"]);
        var officer = await PersonAsync(tenant, "Officer", ["Chat.ComplianceReader"]);
        var from = await TeamAsync(ann, "Ops");
        var second = await ChannelAsync(ann, from.Team, "Second");
        var to = await TeamAsync(ann, "Sales");
        var plain = await FileAsync(ann, from, "plan.txt");
        var card = await FileAsync(ann, from, "customers.csv", "card,4111 1111 1111 1111");

        await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/dlp",
            new { name = "Cards", types = (int)SensitiveInfoTypes.CreditCard, keywords = Array.Empty<string>(), locations = (int)RetentionLocations.ChannelMessages }));
        foreach (var copy in new[] { true, false })
        {
            Outcomes(await TransferAsync(ann, from, to, copy, [File(card)])).Should().Equal((TransferStatus.Failed, "file_dlp_blocked"));
        }

        await ChangeAsync(ann.Tenant, async db =>
            (await db.AuditLogs.IgnoreQueryFilters().CountAsync(row => row.TenantId == ann.Tenant && row.Action == "dlp.blocked")).Should().Be(2));
        // Within the channel nobody new reads it.
        Outcomes(await TransferAsync(ann, from, from, false, [File(card)], await FolderAsync(ann, from, "Lists"))).Should().Equal((TransferStatus.Done, null));

        // A label that keeps messages from being forwarded keeps files in the team.
        var label = (await DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/admin/team-labels", new { name = "Secret", allowForwarding = false }))).GetProperty("id").GetGuid();
        await ChangeAsync(ann.Tenant, db => db.Teams.Where(team => team.Id == from.Team).ExecuteUpdateAsync(set => set.SetProperty(team => team.LabelId, label)));
        foreach (var copy in new[] { true, false })
        {
            await RefusedAsync(await SendAsync(ann, from, to, copy, [File(plain)]), HttpStatusCode.Forbidden, "team_label_files_stay");
        }

        Outcomes(await TransferAsync(ann, from, second, true, [File(plain)])).Should().Equal((TransferStatus.Done, null));
        await ChangeAsync(ann.Tenant, db => db.Teams.Where(team => team.Id == from.Team).ExecuteUpdateAsync(set => set.SetProperty(team => team.LabelId, (Guid?)null)));

        // Somebody a barrier keeps apart reads the destination.
        var a = (await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/segments", new { name = "A", userIds = new[] { ann.Id } }))).GetProperty("id").GetGuid();
        var b = (await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/segments", new { name = "B", userIds = new[] { ben.Id } }))).GetProperty("id").GetGuid();
        await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/barriers", new { segmentA = a, segmentB = b }));
        await ChangeAsync(ann.Tenant, async db =>
        {
            db.TeamMembers.Add(new TeamMember { TeamId = to.Team, UserId = ben.Id });
            await db.SaveChangesAsync();
        });
        foreach (var copy in new[] { true, false })
        {
            await RefusedAsync(await SendAsync(ann, from, to, copy, [File(plain)]), HttpStatusCode.Forbidden, "barrier_blocked");
        }
    }

    [Fact]
    public async Task Two_people_moving_the_same_files_at_once_lose_nothing()
    {
        var tenant = NewTenant();
        var ann = await PersonAsync(tenant, "Ann");
        var ben = await PersonAsync(tenant, "Ben");
        var here = await TeamAsync(ann, "Ops", ben.Id);
        var there = await TeamAsync(ann, "Sales", ben.Id);
        var left = await FolderAsync(ann, there, "Left");
        var files = new List<Guid>();
        for (var index = 0; index < 8; index++)
        {
            files.Add(await FileAsync(ann, here, "same.txt", $"{index}"));
        }

        var both = await Task.WhenAll(TransferAsync(ann, here, there, false, files.Select(id => File(id)), left, NameClash.KeepBoth),
            TransferAsync(ben, here, there, false, files.AsEnumerable().Reverse().Select(id => File(id)), left, NameClash.KeepBoth));
        both.SelectMany(Outcomes).Count(outcome => outcome.Status == TransferStatus.Done).Should().Be(8);
        both.SelectMany(Outcomes).Where(outcome => outcome.Status != TransferStatus.Done).Should().OnlyContain(outcome => outcome.Code == "file_not_found");
        (await NamesAsync(ann, there, left)).Should().HaveCount(8).And.OnlyHaveUniqueItems();
    }

    /// <summary>BUG-307: a file in an archived channel is read only, also through its own address.</summary>
    [Fact]
    public async Task Files_of_an_archived_channel_or_team_cannot_be_changed()
    {
        var tenant = NewTenant();
        var ann = await PersonAsync(tenant, "Ann");
        var ops = await TeamAsync(ann, "Ops");
        var old = await ChannelAsync(ann, ops.Team, "Old");
        var file = await FileAsync(ann, old, "kept.txt", "first");
        var (update, _) = await FileUploadTests.UploadToChannelAsync(ann.Client, old.Team, old.Channel, "kept.txt", "second"u8.ToArray());
        var (spare, _) = await FileUploadTests.UploadToChannelAsync(ann.Client, old.Team, old.Channel, "kept.txt", "third"u8.ToArray());
        await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/files/{file}/versions", new { fileId = update }));
        var version = (await DataAsync(await ann.Client.GetAsync($"/api/v1/files/{file}/versions")))[1].GetProperty("id").GetGuid();
        async Task AllRefusedAsync(string code)
        {
            await RefusedAsync(await ann.Client.PostAsJsonAsync($"/api/v1/files/{file}/versions", new { fileId = spare }), HttpStatusCode.BadRequest, code);
            await RefusedAsync(await ann.Client.PostAsync($"/api/v1/files/{file}/versions/{version}/restore", null), HttpStatusCode.BadRequest, code);
            await RefusedAsync(await ann.Client.PutAsJsonAsync($"/api/v1/files/{file}/name", new { name = "other.txt" }), HttpStatusCode.BadRequest, code);
            await RefusedAsync(await ann.Client.DeleteAsync($"/api/v1/files/{file}"), HttpStatusCode.BadRequest, code);
        }

        await DataAsync(await ann.Client.PutAsJsonAsync($"{old.Path}/archived", new { archived = true }));
        await AllRefusedAsync("channel_archived");
        await DataAsync(await ann.Client.PutAsJsonAsync($"{old.Path}/archived", new { archived = false }));
        await DataAsync(await ann.Client.PostAsync($"/api/v1/teams/{ops.Team}/archive", null));
        await AllRefusedAsync("team_archived");
        (await ann.Client.GetStringAsync($"/api/v1/files/{file}/content")).Should().Be("second");
    }

    [Fact]
    public void A_number_goes_before_the_extension_and_the_name_stays_within_its_limit()
    {
        FileTransferRules.Numbered("Plan.docx", new HashSet<string> { "plan.docx", "plan (1).docx" }, 255, file: true).Should().Be("Plan (2).docx");
        FileTransferRules.Numbered(".env", new HashSet<string> { ".env" }, 255, file: true).Should().Be(".env (1)");
        FileTransferRules.Numbered("v1.2", new HashSet<string>(), 100, file: false).Should().Be("v1.2 (1)");
        FileTransferRules.Numbered(new string('a', 251) + ".txt", new HashSet<string>(), 255, file: true).Should().HaveLength(255).And.EndWith(" (1).txt");
    }

    private async Task ChangeAsync(Guid tenant, Func<BlueChat.Infrastructure.Persistence.BlueChatDbContext, Task> change)
    {
        var (scope, db) = stack.Db(tenant);
        await using (scope)
        {
            await change(db);
        }
    }
}
