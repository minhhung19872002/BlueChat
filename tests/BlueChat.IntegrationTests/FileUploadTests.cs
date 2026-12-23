using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BlueChat.Infrastructure.Files;
using BlueChat.TestSupport;
using Microsoft.Extensions.DependencyInjection;

namespace BlueChat.IntegrationTests;

/// <summary>Files (T-020, spec §8.7): resumable tus uploads into Garage, byte inspection, attachments, download rights.</summary>
[Collection(StackCollection.Name)]
public sealed class FileUploadTests(StackFixture stack)
{
    [Fact]
    public async Task A_file_uploaded_in_odd_chunks_arrives_whole_and_only_readers_of_its_message_can_download_it()
    {
        var (alice, bob, chat) = await DirectChatAsync();
        var bytes = RandomNumberGenerator.GetBytes(FileUploads.PartSize * 2 + 12345);
        var file = await CreateAsync(alice.Client, chat, "report.bin", bytes.Length);
        for (var offset = 0; offset < bytes.Length; offset += 3 * 1024 * 1024)
        {
            var size = Math.Min(3 * 1024 * 1024, bytes.Length - offset);
            var response = await PatchAsync(alice.Client, file, offset, bytes.AsMemory(offset, size));
            response.StatusCode.Should().Be(HttpStatusCode.NoContent);
            response.Headers.GetValues("Upload-Offset").Single().Should().Be((offset + size).ToString());
        }

        var info = await StackFixture.DataAsync(await alice.Client.GetAsync($"/api/v1/files/{file}"));
        info.GetProperty("status").GetInt32().Should().Be(1, "ready");
        (await alice.Client.GetByteArrayAsync($"/api/v1/files/{file}/content")).Should().Equal(bytes);

        // Bob may not read it until it is sent to him.
        (await bob.Client.GetAsync($"/api/v1/files/{file}/content")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var message = await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "", attachmentIds = new[] { file } }));
        message.GetProperty("attachments")[0].GetProperty("name").GetString().Should().Be("report.bin");
        // A reply to a message that is only a file quotes the file's name (BUG-164).
        var answer = await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "see above", replyToMessageId = message.GetProperty("id").GetGuid() }));
        answer.GetProperty("replyTo").GetProperty("preview").GetString().Should().Be("report.bin");
        (await bob.Client.GetByteArrayAsync($"/api/v1/files/{file}/content")).Should().Equal(bytes);

        var (outsider, _, _) = await DirectChatAsync();
        (await outsider.Client.GetAsync($"/api/v1/files/{file}/content")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "again", attachmentIds = new[] { file } })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task An_image_or_video_keeps_a_small_picture_for_its_readers()
    {
        var (alice, bob, chat) = await DirectChatAsync();
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. RandomNumberGenerator.GetBytes(2000)];
        byte[] small = [.. "RIFF"u8, 1, 0, 0, 0, .. "WEBP"u8, .. RandomNumberGenerator.GetBytes(100)];
        var image = await UploadAsync(alice.Client, chat, "site.png", png);
        static string Path(Guid id) => $"/api/v1/files/{id}/preview";
        Task<HttpResponseMessage> Put(HttpClient client, Guid id, byte[] bytes) => client.PutAsync(Path(id), new ByteArrayContent(bytes));

        // Without one, a light image is its own preview.
        (await alice.Client.GetByteArrayAsync(Path(image))).Should().Equal(png);
        (await Put(bob.Client, image, small)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Put(alice.Client, image, "<svg onload=alert(1)>"u8.ToArray())).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Put(alice.Client, image, [.. small, .. new byte[256 * 1024]])).IsSuccessStatusCode.Should().BeFalse();
        (await Put(alice.Client, image, small)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await Put(alice.Client, image, small)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await bob.Client.GetAsync(Path(image))).StatusCode.Should().Be(HttpStatusCode.NotFound, "it is not sent yet");
        await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.CreateVersion7(), text = "", attachmentIds = new[] { image } }));
        var seen = await bob.Client.GetAsync(Path(image));
        (await seen.Content.ReadAsByteArrayAsync()).Should().Equal(small);
        (seen.Content.Headers.ContentType!.MediaType, seen.Headers.GetValues("X-Content-Type-Options").Single()).Should().Be(("image/webp", "nosniff"));
        (await bob.Client.GetByteArrayAsync($"/api/v1/files/{image}/content")).Should().Equal(png, "the file itself is whole");

        // A copy into a chat carries it; a new version does not show the old picture; a text file has none.
        var copy = (await StackFixture.DataAsync(await bob.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/files/copy", new { fileId = image }))).GetProperty("id").GetGuid();
        (await bob.Client.GetByteArrayAsync(Path(copy))).Should().Equal(small);
        byte[] png2 = [.. png, 7];
        var next = await UploadAsync(alice.Client, chat, "site.png", png2);
        await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/files/{image}/versions", new { fileId = next }));
        (await bob.Client.GetByteArrayAsync(Path(image))).Should().Equal(png2);
        var text = await UploadAsync(alice.Client, chat, "a.txt", "hello"u8.ToArray());
        (await alice.Client.GetAsync(Path(text))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Put(alice.Client, text, small)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task An_upload_resumes_from_the_offset_the_server_reports_and_rejects_a_wrong_offset()
    {
        var (alice, _, chat) = await DirectChatAsync();
        var bytes = RandomNumberGenerator.GetBytes(1_000_000);
        var file = await CreateAsync(alice.Client, chat, "notes.txt", bytes.Length);
        await PatchAsync(alice.Client, file, 0, bytes.AsMemory(0, 400_000));

        using var head = new HttpRequestMessage(HttpMethod.Head, $"/api/v1/files/{file}");
        head.Headers.Add("Tus-Resumable", "1.0.0");
        var offset = long.Parse((await alice.Client.SendAsync(head)).Headers.GetValues("Upload-Offset").Single());
        offset.Should().Be(400_000);

        (await PatchAsync(alice.Client, file, 123, bytes.AsMemory(123, 10))).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await PatchAsync(alice.Client, file, offset, bytes.AsMemory((int)offset))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await alice.Client.GetByteArrayAsync($"/api/v1/files/{file}/content")).Should().Equal(bytes);
    }

    [Fact]
    public async Task Programs_are_blocked_types_come_from_the_bytes_and_only_safe_types_open_inline()
    {
        var (alice, _, chat) = await DirectChatAsync();
        var program = await UploadAsync(alice.Client, chat, "setup.exe", [(byte)'M', (byte)'Z', 0x90, 0, 3, 0]);
        var disguised = await UploadAsync(alice.Client, chat, "holiday.png", [(byte)'M', (byte)'Z', 0x90, 0, 3, 0]);
        foreach (var id in new[] { program, disguised })
        {
            (await StackFixture.DataAsync(await alice.Client.GetAsync($"/api/v1/files/{id}"))).GetProperty("status").GetInt32().Should().Be(2, "blocked");
            (await alice.Client.GetAsync($"/api/v1/files/{id}/content")).StatusCode.Should().Be(HttpStatusCode.Conflict);
        }

        (await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "x", attachmentIds = new[] { program } })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var png = await UploadAsync(alice.Client, chat, "pixel.png", [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        var image = await alice.Client.GetAsync($"/api/v1/files/{png}/content");
        image.Content.Headers.ContentType!.MediaType.Should().Be("image/png");
        image.Content.Headers.ContentDisposition!.DispositionType.Should().Be("inline");

        var page = await UploadAsync(alice.Client, chat, "page.html", Encoding.UTF8.GetBytes("<script>alert(1)</script>"));
        var html = await alice.Client.GetAsync($"/api/v1/files/{page}/content");
        html.Content.Headers.ContentType!.MediaType.Should().Be("application/octet-stream");
        html.Content.Headers.ContentDisposition!.DispositionType.Should().Be("attachment");
        html.Headers.GetValues("X-Content-Type-Options").Single().Should().Be("nosniff");
        html.Headers.GetValues("Content-Security-Policy").Single().Should().Contain("sandbox");
    }

    [Fact]
    public async Task The_organisation_blocks_more_file_types_than_BlueChats_own()
    {
        // T-493: "which file extensions are blocked in Teams"; with or without the dot, any case; BlueChat's own list stays.
        var tenant = "files-" + Guid.NewGuid().ToString("N")[..10];
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] }));
        var alice = await PersonAsync(tenant, "Alice");
        var bob = await PersonAsync(tenant, "Bob");
        var chat = (await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        (await CreateRawAsync(alice.Client, chat, "archive.zip", 4)).StatusCode.Should().Be(HttpStatusCode.Created);

        (await admin.PostAsJsonAsync("/api/v1/admin/policies", new { type = 0, name = "Global", settings = new { blockedFileExtensions = new[] { "zip/../x" } } }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await StackFixture.DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = 0, name = "Global", settings = new { blockedFileExtensions = new[] { ".ZIP", "7z" } } }));
        var refused = await CreateRawAsync(alice.Client, chat, "archive.zip", 4);
        (refused.StatusCode, (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString())
            .Should().Be((HttpStatusCode.BadRequest, "file_type_blocked"));
        (await CreateRawAsync(alice.Client, chat, "backup.7Z", 4)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await CreateRawAsync(alice.Client, chat, "notes.txt", 4)).StatusCode.Should().Be(HttpStatusCode.Created);

        // Each refusal is on the security detections report (T-525), with who sent it; people cannot read the report.
        var report = await StackFixture.DataAsync(await admin.GetAsync("/api/v1/admin/security-detections?kind=0"));
        // A period in another time zone, or as bare days, is read as well (BUG-166).
        var (yesterday, end) = ($"{DateTime.UtcNow.AddDays(-1):yyyy-MM-dd}", $"{DateTime.UtcNow.AddDays(2):yyyy-MM-dd}");
        foreach (var period in new[] { $"from={yesterday}T00:00:00%2B07:00&to={end}T00:00:00%2B07:00", $"from={yesterday}&to={end}" })
        {
            (await StackFixture.DataAsync(await admin.GetAsync($"/api/v1/admin/security-detections?kind=0&{period}"))).GetProperty("items").GetArrayLength()
                .Should().Be(report.GetProperty("items").GetArrayLength());
        }

        (await admin.GetAsync("/api/v1/admin/security-detections?from=soon")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        report.GetProperty("items").EnumerateArray().Select(item => (item.GetProperty("subject").GetString(), item.GetProperty("userName").GetString()))
            .Should().Equal(("backup.7Z", "Alice"), ("archive.zip", "Alice"));
        report.GetProperty("counts").EnumerateArray().Single(count => count.GetProperty("kind").GetInt32() == 0).GetProperty("count").GetInt32().Should().Be(2);
        (await alice.Client.GetAsync("/api/v1/admin/security-detections")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Size_and_count_limits_apply()
    {
        var (alice, _, chat) = await DirectChatAsync();
        var tooBig = await CreateRawAsync(alice.Client, chat, "huge.bin", 101L * 1024 * 1024);
        tooBig.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);

        var ids = new List<Guid>();
        for (var i = 0; i < 11; i++)
        {
            ids.Add(await UploadAsync(alice.Client, chat, $"f{i}.txt", Encoding.UTF8.GetBytes($"file {i}")));
        }

        (await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "", attachmentIds = ids })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var ten = await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "", attachmentIds = ids.Take(10) }));
        ten.GetProperty("attachments").GetArrayLength().Should().Be(10);
    }

    [Fact]
    public async Task The_files_tab_lists_what_was_sent_newest_first_and_photos_only_when_asked()
    {
        var (alice, bob, chat) = await DirectChatAsync();
        var text = await UploadAsync(alice.Client, chat, "notes.txt", Encoding.UTF8.GetBytes("hello"));
        var png = await UploadAsync(alice.Client, chat, "pixel.png", [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        var unsent = await UploadAsync(alice.Client, chat, "draft.txt", Encoding.UTF8.GetBytes("not sent"));
        foreach (var id in new[] { text, png })
        {
            await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
                new { clientMessageId = Guid.CreateVersion7(), text = "", attachmentIds = new[] { id } }));
        }

        var all = await StackFixture.DataAsync(await bob.Client.GetAsync($"/api/v1/chats/{chat}/files"));
        all.EnumerateArray().Select(item => item.GetProperty("fileId").GetGuid()).Should().Equal(png, text);
        all[0].GetProperty("sentBy").GetGuid().Should().Be(alice.Id);
        var photos = await StackFixture.DataAsync(await bob.Client.GetAsync($"/api/v1/chats/{chat}/files?imagesOnly=true"));
        photos.EnumerateArray().Select(item => item.GetProperty("fileId").GetGuid()).Should().Equal(png);
        all.EnumerateArray().Should().NotContain(item => item.GetProperty("fileId").GetGuid() == unsent);
    }

    [Fact]
    public async Task A_group_chat_image_is_set_by_a_member_seen_by_all_and_limited_to_small_images()
    {
        var tenant = "files-" + Guid.NewGuid().ToString("N")[..10];
        var alice = await PersonAsync(tenant, "Alice");
        var bob = await PersonAsync(tenant, "Bob");
        var carol = await PersonAsync(tenant, "Carol");
        var group = (await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync("/api/v1/chats/group",
            new { title = "Pics", participantIds = new[] { bob.Id, carol.Id } }))).GetProperty("id").GetGuid();
        byte[] pngBytes = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
        var png = await UploadAsync(bob.Client, group, "logo.png", pngBytes);
        var text = await UploadAsync(bob.Client, group, "logo.txt", Encoding.UTF8.GetBytes("not an image"));

        (await bob.Client.PutAsJsonAsync($"/api/v1/chats/{group}/image", new { fileId = text })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await alice.Client.PutAsJsonAsync($"/api/v1/chats/{group}/image", new { fileId = png })).StatusCode.Should().Be(HttpStatusCode.BadRequest, "only the uploader may use the file");
        var notice = await StackFixture.DataAsync(await bob.Client.PutAsJsonAsync($"/api/v1/chats/{group}/image", new { fileId = png }));
        notice.GetProperty("event").GetProperty("type").GetString().Should().Be("conversation.imageChanged");
        (await carol.Client.GetByteArrayAsync($"/api/v1/chats/{group}/image")).Should().Equal(pngBytes);
        var listed = await StackFixture.DataAsync(await carol.Client.GetAsync("/api/v1/chats"));
        listed[0].GetProperty("imageVersion").GetString().Should().Be(png.ToString("N"));

        await StackFixture.DataAsync(await alice.Client.PutAsJsonAsync($"/api/v1/chats/{group}/image", new { fileId = (Guid?)null }));
        (await carol.Client.GetAsync($"/api/v1/chats/{group}/image")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var (dm, _, direct) = await DirectChatAsync();
        var dmPng = await UploadAsync(dm.Client, direct, "a.png", pngBytes);
        (await dm.Client.PutAsJsonAsync($"/api/v1/chats/{direct}/image", new { fileId = dmPng })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_messaging_policy_without_group_chat_images_neither_sets_nor_shows_them()
    {
        // T-632: AllowCustomGroupChatAvatars — "enables, disables updating or fetching custom group chat avatars".
        var tenant = "files-" + Guid.NewGuid().ToString("N")[..10];
        var alice = await PersonAsync(tenant, "Alice");
        var bob = await PersonAsync(tenant, "Bob");
        var carol = await PersonAsync(tenant, "Carol");
        var group = (await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync("/api/v1/chats/group",
            new { title = "Pics", participantIds = new[] { bob.Id, carol.Id } }))).GetProperty("id").GetGuid();
        byte[] pngBytes = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 4, 5, 6];
        await StackFixture.DataAsync(await bob.Client.PutAsJsonAsync($"/api/v1/chats/{group}/image",
            new { fileId = await UploadAsync(bob.Client, group, "logo.png", pngBytes) }));
        var tenantId = (await StackFixture.DataAsync(await alice.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            var policy = new BlueChat.Domain.Policy { Type = BlueChat.Domain.PolicyType.Messaging, Name = "Plain chats", Settings = """{"allowCustomGroupChatAvatars":false}""" };
            db.Policies.Add(policy);
            db.PolicyAssignments.Add(new BlueChat.Domain.PolicyAssignment { PolicyId = policy.Id, UserId = alice.Id, Type = BlueChat.Domain.PolicyType.Messaging });
            await db.SaveChangesAsync();
        }

        (await StackFixture.DataAsync(await alice.Client.GetAsync("/api/v1/me"))).GetProperty("groupChatImages").GetBoolean().Should().BeFalse();
        (await alice.Client.GetAsync($"/api/v1/chats/{group}/image")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await bob.Client.GetByteArrayAsync($"/api/v1/chats/{group}/image")).Should().Equal(pngBytes);
        var refused = await alice.Client.PutAsJsonAsync($"/api/v1/chats/{group}/image", new { fileId = (Guid?)null });
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("chat_image_disabled");
    }

    [Fact]
    public async Task Cleanup_removes_abandoned_and_unsent_uploads_but_keeps_sent_files_and_chat_images()
    {
        var tenant = "files-" + Guid.NewGuid().ToString("N")[..10];
        var alice = await PersonAsync(tenant, "Alice");
        var bob = await PersonAsync(tenant, "Bob");
        var carol = await PersonAsync(tenant, "Carol");
        var group = (await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync("/api/v1/chats/group",
            new { title = "Keep", participantIds = new[] { bob.Id, carol.Id } }))).GetProperty("id").GetGuid();
        var abandoned = await CreateAsync(alice.Client, group, "half.bin", 1000);
        await PatchAsync(alice.Client, abandoned, 0, new byte[300]);
        var unsent = await UploadAsync(alice.Client, group, "forgotten.txt", Encoding.UTF8.GetBytes("forgotten"));
        var sent = await UploadAsync(alice.Client, group, "sent.txt", Encoding.UTF8.GetBytes("sent"));
        await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{group}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "", attachmentIds = new[] { sent } }));
        var image = await UploadAsync(alice.Client, group, "logo.png", [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        await StackFixture.DataAsync(await alice.Client.PutAsJsonAsync($"/api/v1/chats/{group}/image", new { fileId = image }));

        await using (var scope = stack.Api.Services.CreateAsyncScope())
        {
            var cleanup = scope.ServiceProvider.GetRequiredService<FileCleanup>();
            (await cleanup.RunAsync(DateTimeOffset.UtcNow.AddHours(2), CancellationToken.None)).Should().Be(0, "nothing is old enough yet");
        }

        await using (var scope = stack.Api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<FileCleanup>().RunAsync(DateTimeOffset.UtcNow.AddDays(8), CancellationToken.None);
        }

        (await alice.Client.GetAsync($"/api/v1/files/{abandoned}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await alice.Client.GetAsync($"/api/v1/files/{unsent}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await bob.Client.GetByteArrayAsync($"/api/v1/files/{sent}/content")).Should().Equal(Encoding.UTF8.GetBytes("sent"));
        (await bob.Client.GetAsync($"/api/v1/chats/{group}/image")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_file_someone_may_read_is_copied_into_another_chat_and_sent_from_there()
    {
        var tenant = "files-" + Guid.NewGuid().ToString("N")[..10];
        var alice = await PersonAsync(tenant, "Alice");
        var bob = await PersonAsync(tenant, "Bob");
        var carol = await PersonAsync(tenant, "Carol");
        var withBob = (await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        var bobCarol = (await StackFixture.DataAsync(await bob.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = carol.Id }))).GetProperty("id").GetGuid();
        var bytes = RandomNumberGenerator.GetBytes(FileUploads.PartSize + 777); // two parts
        var file = await UploadAsync(alice.Client, withBob, "plan.bin", bytes);

        // Not yet sent: Bob cannot read it, so he cannot copy it either.
        (await bob.Client.PostAsJsonAsync($"/api/v1/chats/{bobCarol}/files/copy", new { fileId = file })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{withBob}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "", attachmentIds = new[] { file } }));

        // Bob shares it from "Attach files" in his chat with Carol (T-335): a copy of his, sent like an upload.
        var copy = await StackFixture.DataAsync(await bob.Client.PostAsJsonAsync($"/api/v1/chats/{bobCarol}/files/copy", new { fileId = file }));
        var copyId = copy.GetProperty("id").GetGuid();
        copyId.Should().NotBe(file);
        (copy.GetProperty("name").GetString(), copy.GetProperty("size").GetInt64(), copy.GetProperty("status").GetInt32()).Should().Be(("plan.bin", bytes.Length, 1));
        (await carol.Client.GetAsync($"/api/v1/files/{copyId}/content")).StatusCode.Should().Be(HttpStatusCode.NotFound, "not sent yet");
        await StackFixture.DataAsync(await bob.Client.PostAsJsonAsync($"/api/v1/chats/{bobCarol}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "", attachmentIds = new[] { copyId } }));
        (await carol.Client.GetByteArrayAsync($"/api/v1/files/{copyId}/content")).Should().Equal(bytes);
        (await carol.Client.GetAsync($"/api/v1/files/{file}/content")).StatusCode.Should().Be(HttpStatusCode.NotFound, "the original stays Alice and Bob's");

        // Only into a chat one is in.
        (await carol.Client.PostAsJsonAsync($"/api/v1/chats/{withBob}/files/copy", new { fileId = copyId })).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<(Person Alice, Person Bob, Guid Chat)> DirectChatAsync()
    {
        var tenant = "files-" + Guid.NewGuid().ToString("N")[..10];
        var alice = await PersonAsync(tenant, "Alice");
        var bob = await PersonAsync(tenant, "Bob");
        var chat = (await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        return (alice, bob, chat);
    }

    private async Task<Person> PersonAsync(string tenant, string name)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)));
        var me = await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"));
        return new Person(client, me.GetProperty("userId").GetGuid());
    }

    private static Task<HttpResponseMessage> CreateRawAsync(HttpClient client, Guid chat, string name, long length)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/files");
        request.Headers.Add("Tus-Resumable", "1.0.0");
        request.Headers.Add("Upload-Length", length.ToString());
        request.Headers.Add("Upload-Metadata", $"conversationId {B64(chat.ToString())},filename {B64(name)}");
        return client.SendAsync(request);
    }

    private static async Task<Guid> CreateAsync(HttpClient client, Guid chat, string name, long length)
    {
        var response = await CreateRawAsync(client, chat, name, length);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return Guid.Parse(response.Headers.Location!.OriginalString.Split('/').Last());
    }

    private static async Task<HttpResponseMessage> PatchAsync(HttpClient client, Guid file, long offset, ReadOnlyMemory<byte> bytes)
    {
        var request = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/files/{file}") { Content = new ReadOnlyMemoryContent(bytes) };
        request.Headers.Add("Tus-Resumable", "1.0.0");
        request.Headers.Add("Upload-Offset", offset.ToString());
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/offset+octet-stream");
        return await client.SendAsync(request);
    }

    /// <summary>Uploads a file for a channel post (T-083); returns the response of the create step when it fails.</summary>
    internal static async Task<(Guid? File, HttpResponseMessage Created)> UploadToChannelAsync(HttpClient client, Guid team, Guid channel, string name, byte[] bytes)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/files");
        request.Headers.Add("Tus-Resumable", "1.0.0");
        request.Headers.Add("Upload-Length", bytes.Length.ToString());
        request.Headers.Add("Upload-Metadata", $"teamId {B64(team.ToString())},channelId {B64(channel.ToString())},filename {B64(name)}");
        var created = await client.SendAsync(request);
        if (created.StatusCode != HttpStatusCode.Created)
        {
            return (null, created);
        }

        var id = Guid.Parse(created.Headers.Location!.OriginalString.Split('/').Last());
        (await PatchAsync(client, id, 0, bytes)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        return (id, created);
    }

    internal static async Task<Guid> UploadAsync(HttpClient client, Guid chat, string name, byte[] bytes)
    {
        var id = await CreateAsync(client, chat, name, bytes.Length);
        (await PatchAsync(client, id, 0, bytes)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        return id;
    }

    private static string B64(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
}
