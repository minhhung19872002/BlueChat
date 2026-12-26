using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Files;
using BlueChat.Infrastructure.Realtime;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace BlueChat.IntegrationTests;

/// <summary>Channel posts and replies scheduled for later (T-986): sent once, by the rules of the moment they are sent, or their writer is told why not.</summary>
[Collection(StackCollection.Name)]
public sealed class ScheduledPostsTests(StackFixture stack)
{
    private static readonly DateTimeOffset At = DateTimeOffset.UtcNow.AddHours(1);

    [Fact]
    public async Task A_post_and_a_reply_are_seen_by_their_writer_changed_and_sent_at_the_new_time()
    {
        var (ann, ben, _, team, channel) = await TeamAsync();
        var question = (await PostAsync(ann, team, channel, "Ai trực?")).GetProperty("postId").GetGuid();
        var mention = $"""<p>Chào <span data-type="mention" data-id="{ann.Id}">@x</span></p>""";
        var post = await ScheduleAsync(ben, team, channel, new { sendAt = At, subject = "Kế hoạch", text = "Chào @Ann", html = mention });
        var reply = await ScheduleAsync(ben, team, channel, new { sendAt = At, text = "Mình trực", postId = question });

        (await ListAsync(ann)).Should().BeEmpty("only the writer sees them");
        var mine = await ListAsync(ben);
        mine.Select(item => item.GetProperty("id").GetGuid()).Should().BeEquivalentTo([post, reply]);
        mine.Single(item => item.GetProperty("id").GetGuid() == reply).GetProperty("postTitle").GetString().Should().Be("Ai trực?");
        mine.Single(item => item.GetProperty("id").GetGuid() == post).GetProperty("channelName").GetString().Should().Be("Chung");

        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync($"/api/v1/teams/scheduled/{post}", new { sendAt = At.AddHours(1), subject = "Kế hoạch mới", text = "Chào @Ann", html = mention }));
        await SendDueAsync(At);
        (await PostsAsync(ann, team, channel)).Should().ContainSingle("the post waits for its new time").Which.GetProperty("replies")[0].GetProperty("bodyText").GetString().Should().Be("Mình trực");
        await SendDueAsync(At.AddHours(1));
        var sent = (await PostsAsync(ann, team, channel)).Single(item => item.GetProperty("postId").GetGuid() != question);
        sent.GetProperty("subject").GetString().Should().Be("Kế hoạch mới");
        sent.GetProperty("post").GetProperty("senderId").GetGuid().Should().Be(ben.Id);
        sent.GetProperty("post").GetProperty("mentions")[0].GetProperty("userId").GetGuid().Should().Be(ann.Id);
        (await StackFixture.DataAsync(await ann.Client.GetAsync("/api/v1/activity"))).ToString().Should().Contain(sent.GetProperty("postId").GetString(), "a mention sent later tells like any other");
        (await ListAsync(ben)).Should().BeEmpty();
        await Expect(await ben.Client.PostAsJsonAsync($"/api/v1/teams/scheduled/{post}/send", new { }), HttpStatusCode.Conflict, "scheduled_message_not_pending");
    }

    [Fact]
    public async Task Several_servers_a_crash_and_send_now_still_make_one_post()
    {
        var (ann, ben, _, team, channel) = await TeamAsync();
        var id = await ScheduleAsync(ben, team, channel, new { sendAt = At, text = "một lần" });
        var now = Enumerable.Range(0, 3).Select(_ => ben.Client.PostAsJsonAsync($"/api/v1/teams/scheduled/{id}/send", new { })).ToList();
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => SendDueAsync(At)).Cast<Task>().Concat(now));
        foreach (var answer in now)
        {
            (await answer).StatusCode.Should().BeOneOf(HttpStatusCode.OK, HttpStatusCode.Conflict);
        }

        (await PostsAsync(ann, team, channel)).Should().ContainSingle();

        // A server that sent it and stopped before marking it: the next one finds the post, also when the writer has left since.
        await SetPendingAsync(id);
        await SendDueAsync(At);
        await SetPendingAsync(id);
        await StackFixture.DataAsync(await ben.Client.PostAsync($"/api/v1/teams/{team}/leave", null));
        await SendDueAsync(At);
        (await PostsAsync(ann, team, channel)).Should().ContainSingle();
        (await ListAsync(ben)).Should().BeEmpty("it was sent");
    }

    [Fact]
    public async Task Send_now_posts_at_once_and_a_deleted_one_never_goes()
    {
        var (ann, ben, _, team, channel) = await TeamAsync();
        var now = await ScheduleAsync(ben, team, channel, new { sendAt = At, text = "ngay" });
        var never = await ScheduleAsync(ben, team, channel, new { sendAt = At, text = "không gửi" });
        await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"/api/v1/teams/scheduled/{now}/send", new { }));
        (await PostsAsync(ann, team, channel)).Should().ContainSingle();
        await StackFixture.DataAsync(await ben.Client.DeleteAsync($"/api/v1/teams/scheduled/{never}"));
        await SendDueAsync(At);
        (await PostsAsync(ann, team, channel)).Should().ContainSingle();
    }

    [Fact]
    public async Task One_that_may_no_longer_be_sent_tells_its_writer_why_and_can_go_later()
    {
        var (ann, ben, _, team, _) = await TeamAsync();
        var channel = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels", new { name = "Tin" }))).GetProperty("id").GetGuid();
        var question = (await PostAsync(ann, team, channel, "?")).GetProperty("postId").GetGuid();
        string Channel(string what) => $"/api/v1/teams/{team}/channels/{channel}/{what}";
        // Moderation turned on after scheduling.
        var post = await ScheduleAsync(ben, team, channel, new { sendAt = At, text = "bài" });
        var reply = await ScheduleAsync(ben, team, channel, new { sendAt = At, text = "trả lời", postId = question });
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync(Channel("moderation"), new { enabled = true, everyoneExceptGuestsCanPost = false, membersCanReply = false }));
        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        var told = new TaskCompletionSource<UserEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        await valkey.GetSubscriber().SubscribeAsync(ValkeyUserEventPublisher.ChannelFor(ben.Id), (_, value) =>
        {
            var userEvent = JsonSerializer.Deserialize<UserEvent>((byte[])value!, ValkeyUserEventPublisher.Json)!;
            if (userEvent.UserId == ben.Id && userEvent.Type == "chat.scheduled.failed" && userEvent.Payload.GetProperty("id").GetGuid() == post) told.TrySetResult(userEvent);
        });
        await SendDueAsync(At);
        var notice = (await told.Task.WaitAsync(TimeSpan.FromSeconds(5))).Payload;
        notice.GetProperty("channelId").GetGuid().Should().Be(channel);
        notice.GetProperty("teamId").GetGuid().Should().Be(team);
        notice.GetProperty("code").GetString().Should().Be("channel_posts_moderated");
        var failed = (await ListAsync(ben)).ToDictionary(item => item.GetProperty("id").GetGuid());
        failed[reply].GetProperty("failureCode").GetString().Should().Be("channel_replies_moderated");
        failed[post].GetProperty("failureReason").GetString().Should().NotBeNullOrEmpty().And.NotContain("channel_posts_moderated");
        await Expect(await ben.Client.PostAsJsonAsync($"/api/v1/teams/scheduled/{post}/send", new { }), HttpStatusCode.Forbidden, "channel_posts_moderated");

        // Allowed again: another time makes it wait again.
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync(Channel("moderation"), new { enabled = false, everyoneExceptGuestsCanPost = false }));
        var waiting = await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync($"/api/v1/teams/scheduled/{post}", new { sendAt = At, text = "bài" }));
        waiting.GetProperty("status").GetInt32().Should().Be((int)ScheduledMessageStatus.Pending);

        // The channel archived.
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync(Channel("archived"), new { archived = true }));
        await SendDueAsync(At);
        (await ListAsync(ben)).Single(item => item.GetProperty("id").GetGuid() == post).GetProperty("failureCode").GetString().Should().Be("channel_archived");
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync(Channel("archived"), new { archived = false }));

        // The writer left the team: still told, without names they may no longer see, and theirs to delete.
        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync($"/api/v1/teams/scheduled/{post}", new { sendAt = At, text = "bài" }));
        await StackFixture.DataAsync(await ben.Client.PostAsync($"/api/v1/teams/{team}/leave", null));
        await SendDueAsync(At);
        var gone = (await ListAsync(ben)).Single(item => item.GetProperty("id").GetGuid() == post);
        gone.GetProperty("failureCode").GetString().Should().Be("team_not_found");
        gone.GetProperty("failureReason").GetString().Should().NotBeNullOrEmpty();
        gone.GetProperty("channelName").ValueKind.Should().Be(JsonValueKind.Null);
        await StackFixture.DataAsync(await ben.Client.DeleteAsync($"/api/v1/teams/scheduled/{post}"));
        (await PostsAsync(ann, team, channel)).Should().ContainSingle("nothing refused was posted").Which.GetProperty("replyCount").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task Data_loss_prevention_judges_it_when_it_is_sent()
    {
        var tenant = "sched-" + Guid.NewGuid().ToString("N")[..10];
        var (ann, ben, _, team, channel) = await TeamAsync(tenant);
        var officerClient = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Officer") with { Roles = ["Chat.ComplianceReader"] }));
        var id = await ScheduleAsync(ben, team, channel, new { sendAt = At, text = "Dự án Bình Minh" });
        await StackFixture.DataAsync(await officerClient.PostAsJsonAsync("/api/v1/admin/compliance/dlp", new
        {
            name = "Codename", types = 0, keywords = new[] { "Bình Minh" }, locations = (int)RetentionLocations.ChannelMessages, allowOverride = true,
        }));
        await SendDueAsync(At);
        (await ListAsync(ben)).Single().GetProperty("failureCode").GetString().Should().Be("dlp_override_needed");
        (await PostsAsync(ann, team, channel)).Should().BeEmpty();
        // The writer gives the reason and sends it.
        await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"/api/v1/teams/scheduled/{id}/send", new { dlpOverrideReason = "cả nhóm đã biết" }));
        (await PostsAsync(ann, team, channel)).Should().ContainSingle();
    }

    [Fact]
    public async Task Its_files_are_kept_until_it_is_sent_and_an_announcement_keeps_its_banner()
    {
        var (ann, ben, _, team, channel) = await TeamAsync();
        var (plan, _) = await FileUploadTests.UploadToChannelAsync(ben.Client, team, channel, "kế-hoạch.txt", "kế hoạch"u8.ToArray());
        var (anns, _) = await FileUploadTests.UploadToChannelAsync(ann.Client, team, channel, "của-ann.txt", "a"u8.ToArray());
        await Expect(await ben.Client.PostAsJsonAsync($"{Base(team, channel)}/scheduled", new { sendAt = At, text = "x", attachmentIds = new[] { anns!.Value } }),
            HttpStatusCode.BadRequest, "attachments_invalid");
        await ScheduleAsync(ben, team, channel, new { sendAt = At, text = "", subject = "Bảo trì", announcementColor = "teal", attachmentIds = new[] { plan!.Value } });
        (await ListAsync(ben)).Single().GetProperty("files")[0].GetProperty("name").GetString().Should().Be("kế-hoạch.txt");
        await using (var scope = stack.Api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<FileCleanup>().RunAsync(DateTimeOffset.UtcNow.AddDays(8), CancellationToken.None);
        }

        await SendDueAsync(At);
        var post = (await PostsAsync(ann, team, channel)).Single();
        post.GetProperty("announcementColor").GetString().Should().Be("teal");
        post.GetProperty("post").GetProperty("attachments")[0].GetProperty("name").GetString().Should().Be("kế-hoạch.txt");
        (await ann.Client.GetAsync($"/api/v1/files/{plan}/content")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Only_its_writer_reaches_it_and_what_can_never_be_sent_is_refused_at_once()
    {
        var (ann, ben, outsider, team, channel) = await TeamAsync();
        var question = (await PostAsync(ann, team, channel, "?")).GetProperty("postId").GetGuid();
        var id = await ScheduleAsync(ben, team, channel, new { sendAt = At, text = "của Ben" });
        var (stranger, _, _, _, _) = await TeamAsync();
        foreach (var other in new[] { ann, outsider, stranger })
        {
            await Expect(await other.Client.PutAsJsonAsync($"/api/v1/teams/scheduled/{id}", new { sendAt = At, text = "x" }), HttpStatusCode.NotFound, "scheduled_message_not_found");
            await Expect(await other.Client.PostAsJsonAsync($"/api/v1/teams/scheduled/{id}/send", new { }), HttpStatusCode.NotFound, "scheduled_message_not_found");
            await Expect(await other.Client.DeleteAsync($"/api/v1/teams/scheduled/{id}"), HttpStatusCode.NotFound, "scheduled_message_not_found");
        }

        // The chat's routes do not reach it, nor schedule into a post.
        await Expect(await ben.Client.PutAsJsonAsync($"/api/v1/chats/scheduled/{id}", new { sendAt = At, text = "x" }), HttpStatusCode.NotFound, "scheduled_message_not_found");
        await Expect(await ben.Client.DeleteAsync($"/api/v1/chats/scheduled/{id}"), HttpStatusCode.NotFound, "scheduled_message_not_found");
        await Expect(await ben.Client.PostAsJsonAsync($"/api/v1/chats/{question}/scheduled", new { sendAt = At, text = "x" }), HttpStatusCode.NotFound, "conversation_not_found");

        string url = $"{Base(team, channel)}/scheduled";
        await Expect(await outsider.Client.PostAsJsonAsync(url, new { sendAt = At, text = "x" }), HttpStatusCode.NotFound, "team_not_found");
        await Expect(await stranger.Client.PostAsJsonAsync(url, new { sendAt = At, text = "x" }), HttpStatusCode.NotFound, "team_not_found");
        await Expect(await ben.Client.PostAsJsonAsync(url, new { sendAt = At, text = "x", postId = Guid.NewGuid() }), HttpStatusCode.NotFound, "post_not_found");
        await Expect(await ben.Client.PostAsJsonAsync(url, new { sendAt = At, text = "x", postId = question, alsoToChannel = true }), HttpStatusCode.BadRequest, "thread_and_channel_needs_threads");
        foreach (var bad in new object[]
                 {
                     new { sendAt = DateTimeOffset.UtcNow.AddMinutes(-1), text = "x" }, new { sendAt = At, text = " " }, new { sendAt = At, text = "x", announcementColor = "teal" },
                     new { sendAt = At, text = "x", postId = question, subject = "a reply has none" }, new { sendAt = At, text = "x", html = "a\0b" },
                 })
        {
            (await ben.Client.PostAsJsonAsync(url, bad)).StatusCode.Should().Be(HttpStatusCode.BadRequest, bad.ToString());
        }
    }

    [Fact]
    public async Task A_scheduled_thread_and_channel_reply_goes_to_both_once()
    {
        var (ann, ben, _, team, channel) = await TeamAsync();
        var root = (await PostAsync(ann, team, channel, "ai trực?")).GetProperty("postId").GetGuid();
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync(Base(team, channel), new { name = "General", layout = (int)ChannelLayout.Threads }));
        var id = await ScheduleAsync(ben, team, channel, new { sendAt = At, text = "mình", postId = root, alsoToChannel = true });
        await SendDueAsync(At);
        await SetPendingAsync(id);
        await SendDueAsync(At);
        var posts = await PostsAsync(ann, team, channel);
        posts.Should().HaveCount(2);
        posts.Single(post => post.GetProperty("postId").GetGuid() == root).GetProperty("replyCount").GetInt32().Should().Be(1);
    }

    private async Task SetPendingAsync(Guid id)
    {
        var (scope, db) = stack.Db();
        await using (scope)
        {
            await db.ScheduledMessages.IgnoreQueryFilters().Where(item => item.Id == id)
                .ExecuteUpdateAsync(update => update.SetProperty(item => item.Status, ScheduledMessageStatus.Pending));
        }
    }

    private async Task<int> SendDueAsync(DateTimeOffset now)
    {
        await using var scope = stack.Api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ScheduledSender>().ProcessDueAsync(now, CancellationToken.None);
    }

    private sealed record Person(HttpClient Client, Guid Id);

    private static string Base(Guid team, Guid channel) => $"/api/v1/teams/{team}/channels/{channel}";

    private static async Task<Guid> ScheduleAsync(Person person, Guid team, Guid channel, object body) =>
        (await StackFixture.DataAsync(await person.Client.PostAsJsonAsync($"{Base(team, channel)}/scheduled", body))).GetProperty("id").GetGuid();

    private static async Task<List<JsonElement>> ListAsync(Person person) =>
        (await StackFixture.DataAsync(await person.Client.GetAsync("/api/v1/teams/scheduled"))).EnumerateArray().ToList();

    private static async Task<List<JsonElement>> PostsAsync(Person person, Guid team, Guid channel) =>
        (await StackFixture.DataAsync(await person.Client.GetAsync($"{Base(team, channel)}/posts"))).EnumerateArray().ToList();

    private static async Task<JsonElement> PostAsync(Person person, Guid team, Guid channel, string text) =>
        await StackFixture.DataAsync(await person.Client.PostAsJsonAsync($"{Base(team, channel)}/posts", new { clientMessageId = Guid.CreateVersion7(), text }));

    private async Task<(Person Ann, Person Ben, Person Outsider, Guid Team, Guid Channel)> TeamAsync(string? tenant = null)
    {
        tenant ??= "sched-" + Guid.NewGuid().ToString("N")[..10];
        var people = new List<Person>();
        foreach (var name in new[] { "Ann", "Ben", "Out" })
        {
            var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)));
            people.Add(new Person(client, (await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid()));
        }

        var team = await StackFixture.DataAsync(await people[0].Client.PostAsJsonAsync("/api/v1/teams",
            new { name = "Nhóm hẹn", firstChannelName = "Chung", memberIds = new[] { people[1].Id } }));
        return (people[0], people[1], people[2], team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
    }

    private static async Task Expect(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.Should().Be(status, await response.Content.ReadAsStringAsync());
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
    }
}
