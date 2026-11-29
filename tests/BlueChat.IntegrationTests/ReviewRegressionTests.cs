using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Files;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BlueChat.IntegrationTests;

/// <summary>Regressions for the findings of the independent review of 2026-11-29 (docs/08-so-loi.md).</summary>
[Collection(StackCollection.Name)]
public sealed class ReviewRegressionTests(StackFixture stack)
{
    [Theory]
    [InlineData("run.bat.", "run.bat")]
    [InlineData("tool.ps1 . ", "tool.ps1")]
    public async Task A_trailing_dot_or_space_does_not_get_a_script_past_the_block_list(string name, string stored)
    {
        var (alice, _, chat) = await DirectChatAsync();
        var id = await UploadAsync(alice.Client, chat, name, Encoding.UTF8.GetBytes("echo hi"));
        var info = await StackFixture.DataAsync(await alice.Client.GetAsync($"/api/v1/files/{id}"));
        info.GetProperty("name").GetString().Should().Be(stored);
        info.GetProperty("status").GetInt32().Should().Be((int)FileStatus.Blocked);
    }

    [Fact]
    public async Task A_very_long_extension_is_cut_instead_of_failing()
    {
        var (alice, _, chat) = await DirectChatAsync();
        var response = await CreateRawAsync(alice.Client, chat, "a." + new string('x', 300), 3);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task A_quote_of_a_message_outside_the_readers_history_window_is_not_shown()
    {
        var tenant = "rev-" + Guid.NewGuid().ToString("N")[..10];
        var alice = await PersonAsync(tenant, "Alice");
        var bob = await PersonAsync(tenant, "Bob");
        var carol = await PersonAsync(tenant, "Carol");
        var dave = await PersonAsync(tenant, "Dave");
        var group = (await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync("/api/v1/chats/group",
            new { title = "Window", participantIds = new[] { bob.Id, carol.Id } }))).GetProperty("id").GetGuid();
        var secret = (await SendAsync(alice.Client, group, "before Dave joined", null)).GetProperty("id").GetGuid();
        await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{group}/members",
            new { userIds = new[] { dave.Id }, history = 0 }));
        await SendAsync(bob.Client, group, "answer", secret);

        var forDave = (await StackFixture.DataAsync(await dave.Client.GetAsync($"/api/v1/chats/{group}/messages"))).GetProperty("messages");
        var reply = forDave.EnumerateArray().Single(message => message.GetProperty("bodyText").GetString() == "answer");
        reply.GetProperty("replyTo").ValueKind.Should().Be(JsonValueKind.Null);
        var changes = (await StackFixture.DataAsync(await dave.Client.GetAsync($"/api/v1/chats/{group}/changes?after=0"))).GetProperty("messages");
        changes.EnumerateArray().Single(message => message.GetProperty("bodyText").GetString() == "answer")
            .GetProperty("replyTo").ValueKind.Should().Be(JsonValueKind.Null);

        var forCarol = (await StackFixture.DataAsync(await carol.Client.GetAsync($"/api/v1/chats/{group}/messages"))).GetProperty("messages");
        forCarol.EnumerateArray().Single(message => message.GetProperty("bodyText").GetString() == "answer")
            .GetProperty("replyTo").GetProperty("preview").GetString().Should().Be("before Dave joined");
    }

    [Fact]
    public async Task Cleanup_keeps_a_long_upload_that_is_still_active()
    {
        var (alice, _, chat) = await DirectChatAsync();
        var id = await CreateAsync(alice.Client, chat, "slow.bin", 100);
        await PatchAsync(alice.Client, id, 0, new byte[10]);
        var (scope, db) = stack.Db();
        await using (scope)
        {
            await db.Files.IgnoreQueryFilters().Where(file => file.Id == id)
                .ExecuteUpdateAsync(update => update.SetProperty(file => file.CreatedAt, DateTimeOffset.UtcNow.AddDays(-3)));
        }

        await using (var cleanupScope = stack.Api.Services.CreateAsyncScope())
        {
            await cleanupScope.ServiceProvider.GetRequiredService<FileCleanup>().RunAsync(DateTimeOffset.UtcNow.AddHours(1), CancellationToken.None);
        }

        (await PatchAsync(alice.Client, id, 10, new byte[90])).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<(Person Alice, Person Bob, Guid Chat)> DirectChatAsync()
    {
        var tenant = "rev-" + Guid.NewGuid().ToString("N")[..10];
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

    private static async Task<JsonElement> SendAsync(HttpClient client, Guid chat, string text, Guid? replyTo) =>
        await StackFixture.DataAsync(await client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text, replyToMessageId = replyTo }));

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

    private static Task<HttpResponseMessage> PatchAsync(HttpClient client, Guid file, long offset, byte[] bytes)
    {
        var request = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/files/{file}") { Content = new ByteArrayContent(bytes) };
        request.Headers.Add("Tus-Resumable", "1.0.0");
        request.Headers.Add("Upload-Offset", offset.ToString());
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/offset+octet-stream");
        return client.SendAsync(request);
    }

    private static async Task<Guid> UploadAsync(HttpClient client, Guid chat, string name, byte[] bytes)
    {
        var id = await CreateAsync(client, chat, name, bytes.Length);
        (await PatchAsync(client, id, 0, bytes)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        return id;
    }

    private static string B64(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
}
