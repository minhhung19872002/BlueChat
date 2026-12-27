using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Files;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BlueChat.IntegrationTests;

/// <summary>Posts and replies in standard channels (docs/00 D19, T-077): rights come from the team, never from chat routes.</summary>
[Collection(StackCollection.Name)]
public sealed class ChannelPostsTests(StackFixture stack)
{
    [Fact]
    public async Task Pages_leave_out_and_repeat_no_post_also_with_the_same_moment_and_an_answer_in_between()
    {
        var (ann, ben, _, team, channel) = await TeamAsync();
        var made = new List<Guid>();
        for (var i = 0; i < 7; i++)
        {
            made.Add((await PostAsync(ann, team, channel, null, $"bài {i}")).GetProperty("postId").GetGuid());
        }

        // The first five were active at the very same moment: a page may end in the middle of them.
        var same = DateTimeOffset.UtcNow.AddHours(-1);
        var (scope, db) = stack.Db();
        await using (scope)
        {
            await db.Conversations.IgnoreQueryFilters().Where(post => made.Take(5).Contains(post.Id)).ExecuteUpdateAsync(update => update.SetProperty(post => post.LastMessageAt, same));
        }

        async Task<List<JsonElement>> PageAsync(JsonElement? below) => (await StackFixture.DataAsync(await ben.Client.GetAsync($"{Base(team, channel)}/posts?limit=3"
            + (below is { } last ? $"&before={Uri.EscapeDataString(last.GetProperty("lastActivityAt").GetString()!)}&beforeId={last.GetProperty("postId").GetGuid()}" : "")))).EnumerateArray().ToList();
        var pages = new List<JsonElement>(await PageAsync(null));
        // An answer to one not reached yet moves it to the top; the pages below stay as they were.
        await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"{Base(team, channel)}/posts/{made[0]}/replies", new { clientMessageId = Guid.CreateVersion7(), text = "lên đầu" }));
        while (true)
        {
            var page = await PageAsync(pages[^1]);
            pages.AddRange(page);
            if (page.Count < 3) break;
        }

        pages.Select(post => post.GetProperty("postId").GetGuid()).Should().OnlyHaveUniqueItems().And.BeEquivalentTo(made.Skip(1));
        (await PageAsync(null))[0].GetProperty("postId").GetGuid().Should().Be(made[0]);
    }

    [Fact]
    public async Task Team_members_post_reply_edit_and_react_and_the_newest_activity_comes_first()
    {
        var (ann, ben, _, team, channel) = await TeamAsync();
        var first = await PostAsync(ann, team, channel, "Kế hoạch tuần", "Mở đầu");
        var second = await PostAsync(ben, team, channel, null, "Câu hỏi khác");
        first.GetProperty("subject").GetString().Should().Be("Kế hoạch tuần");
        first.GetProperty("post").GetProperty("bodyText").GetString().Should().Be("Mở đầu");

        var postId = first.GetProperty("postId").GetGuid();
        var reply = await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"{Base(team, channel)}/posts/{postId}/replies",
            new { clientMessageId = Guid.CreateVersion7(), text = "Đồng ý" }));
        await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"{Base(team, channel)}/posts/{postId}/replies",
            new { clientMessageId = Guid.CreateVersion7(), text = "Cảm ơn" }));

        // The post with new replies moves to the top and shows its newest replies.
        var posts = await StackFixture.DataAsync(await ben.Client.GetAsync($"{Base(team, channel)}/posts"));
        posts.EnumerateArray().Select(post => post.GetProperty("postId").GetGuid()).Should().Equal(postId, second.GetProperty("postId").GetGuid());
        posts[0].GetProperty("replyCount").GetInt32().Should().Be(2);
        posts[0].GetProperty("replies").EnumerateArray().Select(item => item.GetProperty("bodyText").GetString()).Should().Equal("Đồng ý", "Cảm ơn");

        var replyId = reply.GetProperty("id").GetGuid();
        await Expect(await ann.Client.PutAsJsonAsync($"{Base(team, channel)}/posts/{postId}/messages/{replyId}", new { text = "sửa" }),
            HttpStatusCode.Forbidden, "message_not_own");
        (await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync($"{Base(team, channel)}/posts/{postId}/messages/{replyId}", new { text = "Đồng ý cả hai" })))
            .GetProperty("bodyText").GetString().Should().Be("Đồng ý cả hai");
        (await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"{Base(team, channel)}/posts/{postId}/messages/{replyId}/reactions", new { emoji = "👍", present = true })))
            .GetProperty("reactions").GetArrayLength().Should().Be(1);
        await StackFixture.DataAsync(await ben.Client.DeleteAsync($"{Base(team, channel)}/posts/{postId}/messages/{replyId}"));

        var thread = await StackFixture.DataAsync(await ann.Client.GetAsync($"{Base(team, channel)}/posts/{postId}"));
        thread.GetProperty("replyCount").GetInt32().Should().Be(1);
        var replies = thread.GetProperty("replies").EnumerateArray().ToList();
        replies.Should().HaveCount(2);
        replies[0].GetProperty("isDeleted").GetBoolean().Should().BeTrue();

        // The team list says when each channel was last active (T-015, "Channels only" by recent activity).
        var listed = (await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/teams"))).EnumerateArray().Single(item => item.GetProperty("id").GetGuid() == team)
            .GetProperty("channels").EnumerateArray().Single(item => item.GetProperty("id").GetGuid() == channel);
        listed.GetProperty("lastActivityAt").GetDateTimeOffset().Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task What_is_written_and_not_sent_in_a_channel_is_kept_for_its_writer_and_lists_where_it_belongs()
    {
        var (ann, ben, outsider, team, channel) = await TeamAsync();
        var postId = (await PostAsync(ann, team, channel, null, "Ai trực kho?")).GetProperty("postId").GetGuid();
        async Task<List<JsonElement>> Drafts(HttpClient client) =>
            (await StackFixture.DataAsync(await client.GetAsync("/api/v1/teams/drafts"))).EnumerateArray().ToList();
        Task<HttpResponseMessage> Save(HttpClient client, object draft) => client.PutAsJsonAsync($"{Base(team, channel)}/draft", draft);

        await StackFixture.DataAsync(await Save(ben.Client, new { text = "Mai em", html = "<p>Mai <b>em</b></p>", postId, revision = 1, device = "tab" }));
        await StackFixture.DataAsync(await Save(ben.Client, new { text = "", subject = "Kế hoạch", revision = 2, device = "tab" }));
        var drafts = await Drafts(ben.Client);
        drafts.Should().HaveCount(2);
        drafts[0].GetProperty("subject").GetString().Should().Be("Kế hoạch");
        drafts[0].GetProperty("postId").ValueKind.Should().Be(JsonValueKind.Null);
        drafts[1].GetProperty("postId").GetGuid().Should().Be(postId);
        drafts[1].GetProperty("postTitle").GetString().Should().Be("Ai trực kho?");
        drafts[1].GetProperty("html").GetString().Should().Be("<p>Mai <b>em</b></p>");
        drafts[1].GetProperty("channelId").GetGuid().Should().Be(channel);
        (await Drafts(ann.Client)).Should().BeEmpty();

        // Sent: emptied, and a save of the same tab that arrives late does not bring it back.
        await StackFixture.DataAsync(await Save(ben.Client, new { text = "", postId, revision = 4, device = "tab" }));
        await StackFixture.DataAsync(await Save(ben.Client, new { text = "Mai em", postId, revision = 3, device = "tab" }));
        (await Drafts(ben.Client)).Should().ContainSingle().Which.GetProperty("postId").ValueKind.Should().Be(JsonValueKind.Null);

        await Expect(await Save(outsider.Client, new { text = "lách" }), HttpStatusCode.NotFound, "team_not_found");
        await Expect(await Save(ben.Client, new { text = "x", postId = Guid.NewGuid() }), HttpStatusCode.NotFound, "post_not_found");
    }

    [Fact]
    public async Task A_channel_draft_keeps_its_files_and_choices_until_it_is_sent()
    {
        var (ann, ben, _, team, channel) = await TeamAsync();
        var (plan, _) = await FileUploadTests.UploadToChannelAsync(ben.Client, team, channel, "kế-hoạch.txt", "kế hoạch"u8.ToArray());
        var (banner, _) = await FileUploadTests.UploadToChannelAsync(ben.Client, team, channel, "bìa.txt", "bìa"u8.ToArray());
        var (loose, _) = await FileUploadTests.UploadToChannelAsync(ben.Client, team, channel, "bỏ.txt", "bỏ"u8.ToArray());
        var (anns, _) = await FileUploadTests.UploadToChannelAsync(ann.Client, team, channel, "của-ann.txt", "a"u8.ToArray());
        var elsewhere = Guid.NewGuid();
        Task<HttpResponseMessage> Save(object draft) => ben.Client.PutAsJsonAsync($"{Base(team, channel)}/draft", draft);
        async Task<List<JsonElement>> Drafts() => (await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/teams/drafts"))).EnumerateArray().ToList();

        // A file alone is a draft; somebody else's upload is not given back.
        await StackFixture.DataAsync(await Save(new { text = "", fileIds = new[] { plan!.Value, anns!.Value }, announcementColor = "blue", bannerFileId = banner!.Value,
            alsoIn = new[] { elsewhere } }));
        var draft = (await Drafts()).Should().ContainSingle().Subject;
        draft.GetProperty("files").EnumerateArray().Select(file => file.GetProperty("name").GetString()).Should().Equal("kế-hoạch.txt");
        draft.GetProperty("banner").GetProperty("id").GetGuid().Should().Be(banner.Value);
        draft.GetProperty("announcementColor").GetString().Should().Be("blue");
        draft.GetProperty("alsoIn")[0].GetGuid().Should().Be(elsewhere);
        (await Save(new { text = "x", announcementColor = "no-such" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // The cleanup of files never sent leaves what waits in a draft and takes the rest.
        async Task CleanAsync()
        {
            await using var scope = stack.Api.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<FileCleanup>().RunAsync(DateTimeOffset.UtcNow.AddDays(8), CancellationToken.None);
        }

        await CleanAsync();
        (await ben.Client.GetAsync($"/api/v1/files/{plan}/content")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await ben.Client.GetAsync($"/api/v1/files/{banner}/content")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await ben.Client.GetAsync($"/api/v1/files/{loose}/content")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Sent from another device, the file is no longer the draft's.
        await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"{Base(team, channel)}/posts",
            new { clientMessageId = Guid.CreateVersion7(), text = "đây", attachmentIds = new[] { plan.Value } }));
        (await Drafts()).Should().BeEmpty();
        // Emptied: the banner nobody waits for goes too.
        await StackFixture.DataAsync(await Save(new { text = "" }));
        await CleanAsync();
        (await ben.Client.GetAsync($"/api/v1/files/{banner}/content")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ben.Client.GetAsync($"/api/v1/files/{plan}/content")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Posts_are_only_reached_through_the_team_and_leaving_ends_access()
    {
        var (ann, ben, outsider, team, channel) = await TeamAsync();
        var post = await PostAsync(ann, team, channel, null, "Chỉ cho nhóm");
        var postId = post.GetProperty("postId").GetGuid();
        await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"{Base(team, channel)}/posts/{postId}/replies", new { clientMessageId = Guid.CreateVersion7(), text = "ok" }));

        // Chat routes never open a channel post, even for people with a member row in it.
        (await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/chats"))).EnumerateArray()
            .Should().NotContain(chat => chat.GetProperty("id").GetGuid() == postId);
        await Expect(await ben.Client.GetAsync($"/api/v1/chats/{postId}/messages"), HttpStatusCode.NotFound, "conversation_not_found");
        await Expect(await ben.Client.PostAsJsonAsync($"/api/v1/chats/{postId}/messages", new { clientMessageId = Guid.CreateVersion7(), text = "lách" }),
            HttpStatusCode.NotFound, "conversation_not_found");

        await Expect(await outsider.Client.GetAsync($"{Base(team, channel)}/posts"), HttpStatusCode.NotFound, "team_not_found");
        await Expect(await outsider.Client.GetAsync($"{Base(team, channel)}/posts/{postId}"), HttpStatusCode.NotFound, "team_not_found");

        await StackFixture.DataAsync(await ann.Client.DeleteAsync($"/api/v1/teams/{team}/members/{ben.Id}"));
        await Expect(await ben.Client.GetAsync($"{Base(team, channel)}/posts/{postId}"), HttpStatusCode.NotFound, "team_not_found");
        await Expect(await ben.Client.PostAsJsonAsync($"{Base(team, channel)}/posts/{postId}/replies", new { clientMessageId = Guid.CreateVersion7(), text = "vẫn còn?" }),
            HttpStatusCode.NotFound, "team_not_found");

        // Added back, they read and write again.
        await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{team}/members", new { userIds = new[] { ben.Id } }));
        await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"{Base(team, channel)}/posts/{postId}/replies", new { clientMessageId = Guid.CreateVersion7(), text = "quay lại" }));

        // A deleted channel takes its posts with it.
        var other = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels", new { name = "Tạm" }))).GetProperty("id").GetGuid();
        await PostAsync(ann, team, other, null, "sắp xoá");
        await StackFixture.DataAsync(await ann.Client.DeleteAsync($"/api/v1/teams/{team}/channels/{other}"));
        await Expect(await ann.Client.GetAsync($"{Base(team, other)}/posts"), HttpStatusCode.NotFound, "channel_not_found");
    }

    [Fact]
    public async Task A_repeated_post_is_made_once_and_a_refused_one_leaves_nothing_behind()
    {
        var (ann, _, _, team, channel) = await TeamAsync();
        var clientId = Guid.CreateVersion7();
        var once = await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"{Base(team, channel)}/posts", new { clientMessageId = clientId, text = "một lần" }));
        var again = await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"{Base(team, channel)}/posts", new { clientMessageId = clientId, text = "một lần" }));
        again.GetProperty("postId").GetGuid().Should().Be(once.GetProperty("postId").GetGuid());

        (await ann.Client.PostAsJsonAsync($"{Base(team, channel)}/posts", new { clientMessageId = Guid.CreateVersion7(), text = "   " }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await Expect(await ann.Client.PostAsJsonAsync($"{Base(team, channel)}/posts", new { clientMessageId = Guid.CreateVersion7(), subject = new string('s', 201), text = "x" }),
            HttpStatusCode.BadRequest, null);
        (await StackFixture.DataAsync(await ann.Client.GetAsync($"{Base(team, channel)}/posts"))).GetArrayLength().Should().Be(1);
    }

    /// <summary>Every chat route that names a conversation refuses a channel post, for every verb, even for someone with a
    /// member row in it.</summary>
    [Fact]
    public async Task No_chat_route_opens_a_channel_post()
    {
        var (ann, ben, _, team, channel) = await TeamAsync();
        var postId = (await PostAsync(ann, team, channel, null, "bài")).GetProperty("postId").GetGuid();
        var messageId = (await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"{Base(team, channel)}/posts/{postId}/replies",
            new { clientMessageId = Guid.CreateVersion7(), text = "trả lời" }))).GetProperty("id").GetGuid();
        var routes = typeof(BlueChat.Api.Controllers.ChatsController).GetMethods()
            .SelectMany(method => method.GetCustomAttributes(typeof(Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute), false)
                .Cast<Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute>())
            .SelectMany(attribute => attribute.HttpMethods.Select(verb => (verb, template: attribute.Template ?? "")))
            .Where(route => route.template.Contains("{conversationId", StringComparison.Ordinal)).ToList();
        routes.Should().HaveCountGreaterThan(20);
        var opened = new List<string>();
        foreach (var (verb, template) in routes)
        {
            var path = "/api/v1/chats/" + System.Text.RegularExpressions.Regex.Replace(template, @"\{(\w+)(:[^}]*)?\}", match => match.Groups[1].Value switch
            {
                "conversationId" => postId.ToString(),
                "messageId" => messageId.ToString(),
                _ => Guid.NewGuid().ToString(),
            });
            using var request = new HttpRequestMessage(new HttpMethod(verb), path);
            if (verb is "POST" or "PUT")
            {
                request.Content = JsonContent.Create(new { clientMessageId = Guid.CreateVersion7(), text = "x", emoji = "👍", present = true, sequence = 1 });
            }

            var response = await ben.Client.SendAsync(request);
            if (response.IsSuccessStatusCode)
            {
                opened.Add($"{verb} {template}");
            }
        }

        opened.Should().BeEmpty();
    }

    [Fact]
    public async Task Moderated_channels_let_only_moderators_start_posts_and_can_close_replies()
    {
        var (ann, ben, _, team, general) = await TeamAsync();
        var channel = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels", new { name = "Thông báo" }))).GetProperty("id").GetGuid();
        var open = await PostAsync(ben, team, channel, null, "trước khi điều tiết");
        string Moderation(Guid id) => $"/api/v1/teams/{team}/channels/{id}/moderation";

        await Expect(await ben.Client.PutAsJsonAsync(Moderation(channel), new { enabled = true, everyoneExceptGuestsCanPost = false }), HttpStatusCode.Forbidden, "team_owner_required");
        await Expect(await ann.Client.PutAsJsonAsync(Moderation(general), new { enabled = true, everyoneExceptGuestsCanPost = false }), HttpStatusCode.BadRequest, "channel_moderation_unavailable");
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync(Moderation(channel), new { enabled = true, everyoneExceptGuestsCanPost = false, membersCanReply = true }));

        await Expect(await ben.Client.PostAsJsonAsync($"{Base(team, channel)}/posts", new { clientMessageId = Guid.CreateVersion7(), text = "không được" }),
            HttpStatusCode.Forbidden, "channel_posts_moderated");
        await PostAsync(ann, team, channel, "Từ chủ nhóm", "chủ nhóm luôn là người điều tiết");
        await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"{Base(team, channel)}/posts/{open.GetProperty("postId").GetGuid()}/replies",
            new { clientMessageId = Guid.CreateVersion7(), text = "trả lời vẫn được" }));
        (await StackFixture.DataAsync(await ben.Client.GetAsync(Moderation(channel)))).GetProperty("youModerate").GetBoolean().Should().BeFalse();

        // Ben made a moderator; replies closed for everyone else.
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync(Moderation(channel),
            new { enabled = true, everyoneExceptGuestsCanPost = false, membersCanReply = false, moderators = new[] { ben.Id } }));
        await PostAsync(ben, team, channel, null, "giờ tôi điều tiết");
        (await StackFixture.DataAsync(await ben.Client.GetAsync(Moderation(channel)))).GetProperty("youModerate").GetBoolean().Should().BeTrue();
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync(Moderation(channel), new { enabled = true, everyoneExceptGuestsCanPost = true, membersCanReply = false }));
        await PostAsync(ben, team, channel, null, "mọi người trừ khách");
        await Expect(await ben.Client.PostAsJsonAsync($"{Base(team, channel)}/posts/{open.GetProperty("postId").GetGuid()}/replies",
            new { clientMessageId = Guid.CreateVersion7(), text = "đã đóng" }), HttpStatusCode.Forbidden, "channel_replies_moderated");
    }

    [Fact]
    public async Task Owners_and_moderators_pin_posts_and_members_too_when_moderation_allows_it()
    {
        // T-736: "Pin" from a post's More options; members pin with Moderation "On" and "Allow members to pin channel messages".
        var (ann, ben, outsider, team, general) = await TeamAsync();
        var channel = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels", new { name = "Tin" }))).GetProperty("id").GetGuid();
        var first = (await PostAsync(ann, team, channel, "Lịch", "lịch tuần")).GetProperty("postId").GetGuid();
        var second = (await PostAsync(ben, team, channel, null, "quy định")).GetProperty("postId").GetGuid();
        string Pin(Guid post) => $"{Base(team, channel)}/posts/{post}/pinned";

        var none = await StackFixture.DataAsync(await ben.Client.GetAsync($"{Base(team, channel)}/pinned"));
        (none.GetProperty("posts").GetArrayLength(), none.GetProperty("youMayPin").GetBoolean()).Should().Be((0, false));
        await Expect(await ben.Client.PutAsJsonAsync(Pin(first), new { pinned = true }), HttpStatusCode.Forbidden, "channel_pin_forbidden");

        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync(Pin(first), new { pinned = true }));
        await Task.Delay(20);
        var pins = await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync(Pin(second), new { pinned = true }));
        pins.GetProperty("posts").EnumerateArray().Select(p => p.GetProperty("postId").GetGuid()).Should().Equal(second, first);
        var top = pins.GetProperty("posts")[1];
        (top.GetProperty("subject").GetString(), top.GetProperty("text").GetString(), top.GetProperty("authorId").GetGuid()).Should().Be(("Lịch", "lịch tuần", ann.Id));
        (await StackFixture.DataAsync(await ben.Client.GetAsync($"{Base(team, channel)}/pinned"))).GetProperty("posts").GetArrayLength().Should().Be(2);
        (await outsider.Client.GetAsync($"{Base(team, channel)}/pinned")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // With moderation on and members allowed, Ben unpins and pins again.
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"{Base(team, channel)}/moderation",
            new { enabled = true, everyoneExceptGuestsCanPost = true, membersCanReply = true, membersCanPin = true }));
        (await StackFixture.DataAsync(await ben.Client.GetAsync($"{Base(team, channel)}/moderation"))).GetProperty("membersCanPin").GetBoolean().Should().BeTrue();
        (await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync(Pin(first), new { pinned = false }))).GetProperty("posts").GetArrayLength().Should().Be(1);
        (await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync(Pin(first), new { pinned = true }))).GetProperty("posts")[0]
            .GetProperty("postId").GetGuid().Should().Be(first);
        // Moderation off again: members no longer pin; a post of another channel is not this channel's.
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"{Base(team, channel)}/moderation", new { enabled = false, everyoneExceptGuestsCanPost = true }));
        await Expect(await ben.Client.PutAsJsonAsync(Pin(second), new { pinned = false }), HttpStatusCode.Forbidden, "channel_pin_forbidden");
        var elsewhere = (await PostAsync(ann, team, general, null, "chung")).GetProperty("postId").GetGuid();
        await Expect(await ann.Client.PutAsJsonAsync(Pin(elsewhere), new { pinned = true }), HttpStatusCode.NotFound, "post_not_found");
    }

    [Fact]
    public async Task Team_owners_recommend_standard_channels_to_members()
    {
        // T-740: "Recommended channels are those recommended by team owners".
        var (ann, ben, outsider, team, _) = await TeamAsync();
        var channel = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels", new { name = "Gợi ý" }))).GetProperty("id").GetGuid();
        (await ben.Client.PutAsJsonAsync($"{Base(team, channel)}/recommended", new { recommended = true })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await outsider.Client.PutAsJsonAsync($"{Base(team, channel)}/recommended", new { recommended = true })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"{Base(team, channel)}/recommended", new { recommended = true })))
            .GetProperty("recommended").GetBoolean().Should().BeTrue();
        var seen = await StackFixture.DataAsync(await ben.Client.GetAsync($"/api/v1/teams/{team}"));
        seen.GetProperty("channels").EnumerateArray().Single(c => c.GetProperty("id").GetGuid() == channel).GetProperty("recommended").GetBoolean().Should().BeTrue();
        (await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"{Base(team, channel)}/recommended", new { recommended = false })))
            .GetProperty("recommended").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task Owners_archive_a_channel_to_read_only_and_restore_it()
    {
        // T-738: "Only team owners ... can archive and restore channels"; "The conversations and files in the channel become read-only".
        var (ann, ben, _, team, general) = await TeamAsync();
        var channel = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels", new { name = "Cũ" }))).GetProperty("id").GetGuid();
        var post = (await PostAsync(ben, team, channel, null, "trước khi lưu trữ")).GetProperty("postId").GetGuid();
        (await ben.Client.PutAsJsonAsync($"{Base(team, channel)}/archived", new { archived = true })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ann.Client.PutAsJsonAsync($"{Base(team, general)}/archived", new { archived = true })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var archived = await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"{Base(team, channel)}/archived", new { archived = true }));
        archived.GetProperty("archived").GetBoolean().Should().BeTrue();

        var listed = await StackFixture.DataAsync(await ben.Client.GetAsync($"/api/v1/teams/{team}"));
        listed.GetProperty("channels").EnumerateArray().Single(c => c.GetProperty("id").GetGuid() == channel).GetProperty("archived").GetBoolean().Should().BeTrue();
        (await ben.Client.GetAsync($"{Base(team, channel)}/posts")).StatusCode.Should().Be(HttpStatusCode.OK);
        var refused = await ben.Client.PostAsJsonAsync($"{Base(team, channel)}/posts", new { clientMessageId = Guid.NewGuid(), text = "mới" });
        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await refused.Content.ReadAsStringAsync()).Should().Contain("channel_archived");
        (await ben.Client.PostAsJsonAsync($"{Base(team, channel)}/posts/{post}/replies", new { clientMessageId = Guid.NewGuid(), text = "trả lời" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await StackFixture.DataAsync(await ann.Client.GetAsync($"{Base(team, channel)}/pinned"))).GetProperty("youMayPin").GetBoolean().Should().BeFalse();

        (await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"{Base(team, channel)}/archived", new { archived = false })))
            .GetProperty("archived").GetBoolean().Should().BeFalse();
        await PostAsync(ben, team, channel, null, "sau khi khôi phục");
    }

    [Fact]
    public async Task Channel_details_show_the_description_people_recent_contributors_three_newest_pins_and_updates()
    {
        // T-737: "a channel description, member list, recent contributors, pinned posts, and updates"; "only the three most recent pinned posts".
        var (ann, ben, outsider, team, _) = await TeamAsync();
        var channel = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels",
            new { name = "Dự án", description = "Việc của dự án A" }))).GetProperty("id").GetGuid();
        var posts = new List<Guid>();
        foreach (var (who, text) in new[] { (ann, "một"), (ann, "hai"), (ann, "ba"), (ben, "bốn") })
        {
            posts.Add((await PostAsync(who, team, channel, null, text)).GetProperty("postId").GetGuid());
            await Task.Delay(15);
        }

        foreach (var post in posts)
        {
            await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"{Base(team, channel)}/posts/{post}/pinned", new { pinned = true }));
            await Task.Delay(15);
        }

        var details = await StackFixture.DataAsync(await ben.Client.GetAsync($"{Base(team, channel)}/details"));
        details.GetProperty("description").GetString().Should().Be("Việc của dự án A");
        (details.GetProperty("memberCount").GetInt32(), details.GetProperty("members").GetArrayLength()).Should().Be((2, 2));
        // Owners first, marked (T-739).
        details.GetProperty("members")[0].GetProperty("userId").GetGuid().Should().Be(ann.Id);
        details.GetProperty("members").EnumerateArray().Select(p => p.GetProperty("owner").GetBoolean()).Should().Equal(true, false);
        details.GetProperty("recentContributors").EnumerateArray().Select(p => p.GetProperty("userId").GetGuid()).Should().Equal(ben.Id, ann.Id);
        details.GetProperty("pinned").EnumerateArray().Select(p => p.GetProperty("text").GetString()).Should().Equal("bốn", "ba", "hai");
        details.GetProperty("pinnedCount").GetInt32().Should().Be(4);
        var updates = details.GetProperty("updates").EnumerateArray().ToList();
        updates.Should().Contain(u => u.GetProperty("kind").GetString() == "channelCreated");
        updates.Where(u => u.GetProperty("kind").GetString() == "memberAdded").Select(u => u.GetProperty("userId").GetGuid()).Should().Contain(ben.Id);
        (await outsider.Client.GetAsync($"{Base(team, channel)}/details")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Owners_decide_whether_members_edit_and_delete_their_channel_messages()
    {
        var (ann, ben, _, team, channel) = await TeamAsync();
        var own = await PostAsync(ann, team, channel, null, "của chủ nhóm");
        var post = await PostAsync(ben, team, channel, null, "của Ben");
        string Message(JsonElement made) => $"{Base(team, channel)}/posts/{made.GetProperty("postId").GetGuid()}/messages/{made.GetProperty("post").GetProperty("id").GetGuid()}";
        string Settings(bool edit, bool delete) => System.Text.Json.JsonSerializer.Serialize(new
        {
            membersCanCreateUpdateChannels = true, membersCanDeleteRestoreChannels = true, membersCanEditMessages = edit, membersCanDeleteMessages = delete,
        });
        async Task SetAsync(bool edit, bool delete) => await StackFixture.DataAsync(await ann.Client.PutAsync($"/api/v1/teams/{team}/settings",
            new StringContent(Settings(edit, delete), System.Text.Encoding.UTF8, "application/json")));

        var settings = (await StackFixture.DataAsync(await ben.Client.GetAsync($"/api/v1/teams/{team}"))).GetProperty("settings");
        (settings.GetProperty("membersCanEditMessages").GetBoolean(), settings.GetProperty("membersCanDeleteMessages").GetBoolean()).Should().Be((true, true));
        await SetAsync(edit: false, delete: false);
        await Expect(await ben.Client.PutAsJsonAsync(Message(post), new { text = "sửa" }), HttpStatusCode.Forbidden, "team_permission_denied");
        await Expect(await ben.Client.DeleteAsync(Message(post)), HttpStatusCode.Forbidden, "team_permission_denied");
        // Owners are not limited by what they set for members.
        (await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync(Message(own), new { text = "chủ nhóm sửa" }))).GetProperty("bodyText").GetString()
            .Should().Be("chủ nhóm sửa");

        await SetAsync(edit: true, delete: false);
        (await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync(Message(post), new { text = "Ben sửa" }))).GetProperty("bodyText").GetString().Should().Be("Ben sửa");
        await Expect(await ben.Client.DeleteAsync(Message(post)), HttpStatusCode.Forbidden, "team_permission_denied");
        await SetAsync(edit: true, delete: true);
        await StackFixture.DataAsync(await ben.Client.DeleteAsync(Message(post)));
    }

    [Fact]
    public async Task An_announcement_has_a_headline_and_a_banner_colour()
    {
        var (ann, ben, _, team, channel) = await TeamAsync();
        var made = await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"{Base(team, channel)}/posts",
            new { clientMessageId = Guid.CreateVersion7(), subject = "Nghỉ lễ", text = "Văn phòng nghỉ từ 1/1.", announcementColor = "teal" }));
        made.GetProperty("announcementColor").GetString().Should().Be("teal");
        var seen = (await StackFixture.DataAsync(await ben.Client.GetAsync($"{Base(team, channel)}/posts"))).EnumerateArray().Single();
        seen.GetProperty("subject").GetString().Should().Be("Nghỉ lễ");
        seen.GetProperty("announcementColor").GetString().Should().Be("teal");

        await Expect(await ann.Client.PostAsJsonAsync($"{Base(team, channel)}/posts",
            new { clientMessageId = Guid.CreateVersion7(), text = "thiếu tiêu đề", announcementColor = "teal" }), HttpStatusCode.BadRequest, null);
        await Expect(await ann.Client.PostAsJsonAsync($"{Base(team, channel)}/posts",
            new { clientMessageId = Guid.CreateVersion7(), subject = "Màu lạ", text = "x", announcementColor = "url(javascript:alert(1))" }), HttpStatusCode.BadRequest, null);

        // T-079 "Upload an image": an image uploaded to the channel becomes the banner; the channel's readers may load it.
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 0, 0, 0, 1, 0, 0, 0, 1, 8, 6, 0, 0, 0];
        var (image, _) = await FileUploadTests.UploadToChannelAsync(ann.Client, team, channel, "banner.png", png);
        var (text, _) = await FileUploadTests.UploadToChannelAsync(ann.Client, team, channel, "notes.txt", "ghi chú"u8.ToArray());
        await Expect(await ann.Client.PostAsJsonAsync($"{Base(team, channel)}/posts", new
        {
            clientMessageId = Guid.CreateVersion7(), subject = "Ảnh", text = "x", announcementColor = "blue", announcementImageId = text,
        }), HttpStatusCode.BadRequest, "announcement_image_invalid");
        await Expect(await ann.Client.PostAsJsonAsync($"{Base(team, channel)}/posts", new
        {
            clientMessageId = Guid.CreateVersion7(), subject = "Ảnh", text = "x", announcementImageId = image,
        }), HttpStatusCode.BadRequest, null);
        (await ben.Client.GetAsync($"/api/v1/files/{image}/content")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var pictured = await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"{Base(team, channel)}/posts", new
        {
            clientMessageId = Guid.CreateVersion7(), subject = "Tiệc cuối năm", text = "Mời cả nhà", announcementColor = "blue", announcementImageId = image,
        }));
        pictured.GetProperty("announcementImageId").GetGuid().Should().Be(image!.Value);
        pictured.GetProperty("post").GetProperty("attachments").GetArrayLength().Should().Be(0);
        (await ben.Client.GetAsync($"/api/v1/files/{image}/content")).StatusCode.Should().Be(HttpStatusCode.OK);
        // Once the announcement is deleted, the image is no longer the channel's to read.
        var root = pictured.GetProperty("post").GetProperty("id").GetGuid();
        await StackFixture.DataAsync(await ann.Client.DeleteAsync($"{Base(team, channel)}/posts/{pictured.GetProperty("postId").GetGuid()}/messages/{root}"));
        (await ben.Client.GetAsync($"/api/v1/files/{image}/content")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_cross_post_lands_in_every_chosen_channel_once_and_only_where_the_author_may_post()
    {
        var (ann, ben, _, team, general) = await TeamAsync();
        var news = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels", new { name = "Tin" }))).GetProperty("id").GetGuid();
        var other = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Nhóm khác", firstChannelName = "Chung" })));
        var (otherTeam, otherGeneral) = (other.GetProperty("id").GetGuid(), other.GetProperty("channels")[0].GetProperty("id").GetGuid());

        var clientId = Guid.CreateVersion7();
        object Body(params (Guid Team, Guid Channel)[] channels) => new
        {
            clientMessageId = clientId, subject = "Chung cho mọi nơi", text = "Họp toàn công ty thứ Sáu",
            channels = channels.Select(channel => new { teamId = channel.Team, channelId = channel.Channel }).ToArray(),
        };
        var posted = await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams/cross-post", Body((team, general), (team, news), (otherTeam, otherGeneral))));
        posted.GetArrayLength().Should().Be(3);
        // Repeating the same request makes nothing new.
        await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams/cross-post", Body((team, general), (team, news), (otherTeam, otherGeneral))));
        foreach (var (t, c) in new[] { (team, general), (team, news), (otherTeam, otherGeneral) })
        {
            var posts = await StackFixture.DataAsync(await ann.Client.GetAsync($"{Base(t, c)}/posts"));
            posts.GetArrayLength().Should().Be(1);
            posts[0].GetProperty("subject").GetString().Should().Be("Chung cho mọi nơi");
        }

        // Ben is not in the other team: nothing is posted anywhere.
        await Expect(await ben.Client.PostAsJsonAsync("/api/v1/teams/cross-post", new
        {
            clientMessageId = Guid.CreateVersion7(), text = "thử",
            channels = new[] { new { teamId = team, channelId = news }, new { teamId = otherTeam, channelId = otherGeneral } },
        }), HttpStatusCode.NotFound, "team_not_found");
        (await StackFixture.DataAsync(await ben.Client.GetAsync($"{Base(team, news)}/posts"))).GetArrayLength().Should().Be(1);
        await Expect(await ann.Client.PostAsJsonAsync("/api/v1/teams/cross-post", new
        {
            clientMessageId = Guid.CreateVersion7(), text = "một kênh", channels = new[] { new { teamId = team, channelId = news } },
        }), HttpStatusCode.BadRequest, null);

        // T-080: editing the post adds and removes channels; the copies stay one cross-post.
        var inGeneral = posted[0].GetProperty("postId").GetGuid();
        posted[0].GetProperty("crossPostId").GetGuid().Should().Be(posted[2].GetProperty("crossPostId").GetGuid());
        var channelsUrl = $"{Base(team, general)}/posts/{inGeneral}/channels";
        object Channels(params (Guid Team, Guid Channel)[] channels) => new { channels = channels.Select(c => new { teamId = c.Team, channelId = c.Channel }).ToArray() };
        (await StackFixture.DataAsync(await ann.Client.GetAsync(channelsUrl))).GetArrayLength().Should().Be(3);
        await Expect(await ben.Client.PutAsJsonAsync(channelsUrl, Channels((team, general))), HttpStatusCode.Forbidden, "message_not_own");
        var third = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels", new { name = "Ba" }))).GetProperty("id").GetGuid();
        var now = await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync(channelsUrl, Channels((team, general), (team, news), (team, third))));
        now.EnumerateArray().Select(c => c.GetProperty("channelId").GetGuid()).Should().BeEquivalentTo([general, news, third]);
        var copy = (await StackFixture.DataAsync(await ann.Client.GetAsync($"{Base(team, third)}/posts"))).EnumerateArray().Single();
        copy.GetProperty("subject").GetString().Should().Be("Chung cho mọi nơi");
        copy.GetProperty("post").GetProperty("bodyText").GetString().Should().Be("Họp toàn công ty thứ Sáu");
        // The other team's post is deleted (it stays as a deleted post) and leaves the cross-post.
        var gone = (await StackFixture.DataAsync(await ann.Client.GetAsync($"{Base(otherTeam, otherGeneral)}/posts"))).EnumerateArray().Single();
        gone.GetProperty("post").GetProperty("isDeleted").GetBoolean().Should().BeTrue();
        (await StackFixture.DataAsync(await ann.Client.GetAsync($"{Base(team, third)}/posts/{copy.GetProperty("postId").GetGuid()}/channels")))
            .GetArrayLength().Should().Be(3);

        // A post on its own becomes a cross-post the same way.
        var alone = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"{Base(team, news)}/posts",
            new { clientMessageId = Guid.CreateVersion7(), subject = (string?)null, text = "riêng" }))).GetProperty("postId").GetGuid();
        (await StackFixture.DataAsync(await ann.Client.GetAsync($"{Base(team, news)}/posts/{alone}/channels"))).GetArrayLength().Should().Be(1);
        (await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"{Base(team, news)}/posts/{alone}/channels", Channels((team, news), (team, general)))))
            .GetArrayLength().Should().Be(2);
        await Expect(await ann.Client.PutAsJsonAsync($"{Base(team, news)}/posts/{alone}/channels", Channels()), HttpStatusCode.BadRequest, null);
    }

    [Fact]
    public async Task A_post_is_important_when_its_writer_says_so_and_never_urgent()
    {
        var (ann, ben, _, team, channel) = await TeamAsync();
        var posts = $"{Base(team, channel)}/posts";
        Task<HttpResponseMessage> Post(object body) => ben.Client.PostAsJsonAsync(posts, body);
        static int Importance(JsonElement post) => post.GetProperty("post").GetProperty("importance").GetInt32();
        var made = await StackFixture.DataAsync(await Post(new { clientMessageId = Guid.CreateVersion7(), text = "Thi thứ Hai", importance = 1 }));
        Importance(made).Should().Be((int)MessageImportance.Important);
        Importance((await StackFixture.DataAsync(await ann.Client.GetAsync(posts))).EnumerateArray().Single()).Should().Be((int)MessageImportance.Important, "every reader sees the mark");
        Importance(await StackFixture.DataAsync(await Post(new { clientMessageId = Guid.CreateVersion7(), text = "Thường" }))).Should().Be((int)MessageImportance.Normal);
        foreach (var level in new[] { 2, 7 })
        {
            await Expect(await Post(new { clientMessageId = Guid.CreateVersion7(), text = "x", importance = level }), HttpStatusCode.BadRequest, null);
        }

        // Editing changes it, or leaves it when it says nothing; only a post has it, and only its writer edits it.
        var (post, root) = (made.GetProperty("postId").GetGuid(), made.GetProperty("post").GetProperty("id").GetGuid());
        Task<HttpResponseMessage> Edit(HttpClient client, Guid message, object body) => client.PutAsJsonAsync($"{posts}/{post}/messages/{message}", body);
        (await StackFixture.DataAsync(await Edit(ben.Client, root, new { text = "Thi thứ Ba" }))).GetProperty("importance").GetInt32().Should().Be(1);
        (await StackFixture.DataAsync(await Edit(ben.Client, root, new { text = "Thi thứ Ba", importance = 0 }))).GetProperty("importance").GetInt32().Should().Be(0);
        await Expect(await Edit(ben.Client, root, new { text = "Thi thứ Ba", importance = 2 }), HttpStatusCode.BadRequest, null);
        (await Edit(ann.Client, root, new { text = "Thi thứ Ba", importance = 1 })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var reply = (await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"{posts}/{post}/replies", new { clientMessageId = Guid.CreateVersion7(), text = "phòng 3" }))).GetProperty("id").GetGuid();
        await Expect(await Edit(ben.Client, reply, new { text = "phòng 4", importance = 1 }), HttpStatusCode.BadRequest, "message_invalid");

        // Kept by a draft, by a post sent later, and by every copy of a post to several channels.
        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync($"{Base(team, channel)}/draft", new { text = "nháp", importance = 1, revision = 1, device = "a" }));
        (await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/teams/drafts"))).EnumerateArray().Single().GetProperty("importance").GetInt32().Should().Be(1);
        var later = await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"{Base(team, channel)}/scheduled", new { sendAt = DateTimeOffset.UtcNow.AddHours(1), text = "Sau", importance = 1 }));
        later.GetProperty("importance").GetInt32().Should().Be(1);
        await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"/api/v1/teams/scheduled/{later.GetProperty("id").GetGuid()}/send", new { }));
        Importance((await StackFixture.DataAsync(await ann.Client.GetAsync(posts))).EnumerateArray().Single(item => item.GetProperty("post").GetProperty("bodyText").GetString() == "Sau"))
            .Should().Be(1);
        var news = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels", new { name = "Tin" }))).GetProperty("id").GetGuid();
        (await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync("/api/v1/teams/cross-post", new
        {
            clientMessageId = Guid.CreateVersion7(), text = "Mọi nơi", importance = 1, channels = new[] { channel, news }.Select(id => new { teamId = team, channelId = id }),
        }))).EnumerateArray().Select(Importance).Should().Equal(1, 1);
    }

    [Fact]
    public async Task An_announcement_goes_to_several_channels_and_each_channels_readers_see_its_banner()
    {
        var (ann, ben, _, team, general) = await TeamAsync();
        // A private channel that Ben does not read.
        var secret = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels", new { name = "Kín", type = (int)ChannelType.Private }))).GetProperty("id").GetGuid();
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 0, 0, 0, 1, 0, 0, 0, 1, 8, 6, 0, 0, 0];
        var (image, _) = await FileUploadTests.UploadToChannelAsync(ann.Client, team, secret, "banner.png", png);
        var (notes, _) = await FileUploadTests.UploadToChannelAsync(ann.Client, team, secret, "notes.txt", "ghi chú"u8.ToArray());
        object Body(Guid client, Guid? banner, string? subject = "Tiệc", string? color = "teal") => new
        {
            clientMessageId = client, subject, text = "Mời cả nhà", announcementColor = color, announcementImageId = banner,
            channels = new[] { secret, general }.Select(id => new { teamId = team, channelId = id }),
        };
        Task<HttpResponseMessage> Send(Person who, object body) => who.Client.PostAsJsonAsync("/api/v1/teams/cross-post", body);
        await Expect(await Send(ann, Body(Guid.CreateVersion7(), notes)), HttpStatusCode.BadRequest, "announcement_image_invalid");
        await Expect(await Send(ann, Body(Guid.CreateVersion7(), null, subject: " ")), HttpStatusCode.BadRequest, null);
        await Expect(await Send(ann, Body(Guid.CreateVersion7(), image, color: null)), HttpStatusCode.BadRequest, null);
        (await StackFixture.DataAsync(await ann.Client.GetAsync($"{Base(team, general)}/posts"))).GetArrayLength().Should().Be(0, "nothing refused was posted");

        var client = Guid.CreateVersion7();
        var posted = (await StackFixture.DataAsync(await Send(ann, Body(client, image)))).EnumerateArray().ToList();
        posted.Should().HaveCount(2).And.OnlyContain(post => post.GetProperty("announcementColor").GetString() == "teal");
        var banners = posted.Select(post => post.GetProperty("announcementImageId").GetGuid()).ToList();
        banners[0].Should().Be(image!.Value);
        banners[1].Should().NotBe(image.Value);
        (await ben.Client.GetAsync($"/api/v1/files/{banners[0]}/content")).StatusCode.Should().Be(HttpStatusCode.NotFound, "it is the private channel's");
        (await (await ben.Client.GetAsync($"/api/v1/files/{banners[1]}/content")).Content.ReadAsByteArrayAsync()).Should().Equal(png);
        // Repeated, it is the same two posts with the same banners.
        (await StackFixture.DataAsync(await Send(ann, Body(client, image)))).EnumerateArray().Select(post => (post.GetProperty("postId").GetGuid(), post.GetProperty("announcementImageId").GetGuid()))
            .Should().Equal(posted.Select(post => (post.GetProperty("postId").GetGuid(), post.GetProperty("announcementImageId").GetGuid())));
        // The image is used: another announcement needs its own.
        await Expect(await Send(ann, Body(Guid.CreateVersion7(), image)), HttpStatusCode.BadRequest, "announcement_image_invalid");

        // A channel added to it afterwards gets the banner too.
        var news = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels", new { name = "Tin" }))).GetProperty("id").GetGuid();
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"{Base(team, secret)}/posts/{posted[0].GetProperty("postId").GetGuid()}/channels",
            new { channels = new[] { secret, general, news }.Select(id => new { teamId = team, channelId = id }) }));
        var added = (await StackFixture.DataAsync(await ben.Client.GetAsync($"{Base(team, news)}/posts"))).EnumerateArray().Single();
        added.GetProperty("announcementColor").GetString().Should().Be("teal");
        (await ben.Client.GetAsync($"/api/v1/files/{added.GetProperty("announcementImageId").GetGuid()}/content")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_file_already_in_BlueChat_is_copied_into_a_channel_post()
    {
        var (ann, ben, outsider, team, channel) = await TeamAsync();
        // Ann's file from a chat with Ben, shared into the channel from "Attach files" (T-338): a copy of hers, sent like an upload.
        var chat = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = ben.Id }))).GetProperty("id").GetGuid();
        var bytes = "bảng giá"u8.ToArray();
        var file = await FileUploadTests.UploadAsync(ann.Client, chat, "giá.txt", bytes);
        var copy = await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"{Base(team, channel)}/files/copy", new { fileId = file }));
        var copyId = copy.GetProperty("id").GetGuid();
        copyId.Should().NotBe(file);
        var post = await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"{Base(team, channel)}/posts",
            new { clientMessageId = Guid.CreateVersion7(), text = "", subject = "Giá", attachmentIds = new[] { copyId } }));
        post.GetProperty("post").GetProperty("attachments")[0].GetProperty("name").GetString().Should().Be("giá.txt");
        (await ben.Client.GetByteArrayAsync($"/api/v1/files/{copyId}/content")).Should().Equal(bytes);
        (await StackFixture.DataAsync(await ben.Client.GetAsync($"{Base(team, channel)}/files"))).EnumerateArray()
            .Should().Contain(item => item.GetProperty("name").GetString() == "giá.txt");

        // T-1011: the post with only a file is forwarded to someone outside the team, the file with it as a copy they can open.
        var direct = (await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = outsider.Id }))).GetProperty("id").GetGuid();
        var there = (await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"/api/v1/chats/{direct}/files/copy", new { fileId = copyId }))).GetProperty("id").GetGuid();
        var sent = await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"/api/v1/chats/{direct}/messages", new { clientMessageId = Guid.CreateVersion7(), text = "",
            forward = new[] { new { conversationId = post.GetProperty("postId").GetGuid(), messageId = post.GetProperty("post").GetProperty("id").GetGuid() } }, attachmentIds = new[] { there } }));
        sent.GetProperty("forwarded")[0].GetProperty("subject").GetString().Should().Be("Giá");
        sent.GetProperty("attachments")[0].GetProperty("name").GetString().Should().Be("giá.txt");
        (await outsider.Client.GetByteArrayAsync($"/api/v1/files/{there}/content")).Should().Equal(bytes);
        (await outsider.Client.GetAsync($"/api/v1/files/{copyId}/content")).StatusCode.Should().Be(HttpStatusCode.NotFound, "the original stays the channel's");

        // Only a file one may read, only into a channel one may post in.
        await Expect(await outsider.Client.PostAsJsonAsync($"{Base(team, channel)}/files/copy", new { fileId = copyId }), HttpStatusCode.NotFound, null);
        var (ownFile, _) = await FileUploadTests.UploadToChannelAsync(ann.Client, team, channel, "riêng.txt", "x"u8.ToArray());
        await Expect(await ben.Client.PostAsJsonAsync($"{Base(team, channel)}/files/copy", new { fileId = ownFile!.Value }), HttpStatusCode.NotFound, null);
    }

    [Fact]
    public async Task Links_shared_in_a_channel_and_in_a_chat_are_listed_newest_first_each_once()
    {
        var (ann, ben, outsider, team, channel) = await TeamAsync();
        // T-345: a link written in the editor and an address typed as text, in a post and in a reply; the same address once.
        var post = await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"{Base(team, channel)}/posts", new { clientMessageId = Guid.CreateVersion7(),
            text = "Xem tài liệu", html = "<p>Xem <a href=\"https://docs.example.test/plan?a=1&amp;b=2\">tài liệu</a></p>", subject = "Tài liệu" }));
        var postId = post.GetProperty("postId").GetGuid();
        await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"{Base(team, channel)}/posts/{postId}/replies",
            new { clientMessageId = Guid.CreateVersion7(), text = "Bản cũ ở https://old.example.test/v1, còn https://docs.example.test/plan?a=1&b=2 thì như trên." }));
        var links = await StackFixture.DataAsync(await ben.Client.GetAsync($"{Base(team, channel)}/links"));
        links.EnumerateArray().Select(link => link.GetProperty("url").GetString()).Should()
            .Equal("https://old.example.test/v1", "https://docs.example.test/plan?a=1&b=2");
        links[0].GetProperty("sentBy").GetGuid().Should().Be(ben.Id);
        links[0].GetProperty("conversationId").GetGuid().Should().Be(postId);
        await Expect(await outsider.Client.GetAsync($"{Base(team, channel)}/links"), HttpStatusCode.NotFound, null);

        var chat = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = ben.Id }))).GetProperty("id").GetGuid();
        await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.CreateVersion7(),
            text = "Trang: http://intranet.example.test/home." }));
        await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.CreateVersion7(), text = "Không có liên kết" }));
        var chatLinks = await StackFixture.DataAsync(await ben.Client.GetAsync($"/api/v1/chats/{chat}/links"));
        chatLinks.EnumerateArray().Select(link => link.GetProperty("url").GetString()).Should().Equal("http://intranet.example.test/home");
        (await outsider.Client.GetAsync($"/api/v1/chats/{chat}/links")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Files_sent_in_a_channel_are_listed_in_its_files_tab_and_readable_by_the_channels_readers_only()
    {
        var (ann, ben, outsider, team, channel) = await TeamAsync();
        var (plan, _) = await FileUploadTests.UploadToChannelAsync(ann.Client, team, channel, "kế-hoạch.txt", "kế hoạch quý"u8.ToArray());
        var post = await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"{Base(team, channel)}/posts",
            new { clientMessageId = Guid.CreateVersion7(), text = "", subject = "Tệp", attachmentIds = new[] { plan!.Value } }));
        post.GetProperty("post").GetProperty("attachments")[0].GetProperty("name").GetString().Should().Be("kế-hoạch.txt");

        // Ben, who never wrote in the post, can read it; someone outside the team cannot, nor upload to the channel.
        (await ben.Client.GetAsync($"/api/v1/files/{plan}/content")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await outsider.Client.GetAsync($"/api/v1/files/{plan}/content")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await FileUploadTests.UploadToChannelAsync(outsider.Client, team, channel, "x.txt", "x"u8.ToArray())).Created.StatusCode.Should().Be(HttpStatusCode.NotFound);

        var (notes, _) = await FileUploadTests.UploadToChannelAsync(ben.Client, team, channel, "ghi-chú.txt", "ghi chú"u8.ToArray());
        await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"{Base(team, channel)}/posts/{post.GetProperty("postId").GetGuid()}/replies",
            new { clientMessageId = Guid.CreateVersion7(), text = "thêm", attachmentIds = new[] { notes!.Value } }));
        var files = await StackFixture.DataAsync(await ann.Client.GetAsync($"{Base(team, channel)}/files"));
        files.EnumerateArray().Select(file => file.GetProperty("name").GetString()).Should().Equal("ghi-chú.txt", "kế-hoạch.txt");
        await Expect(await outsider.Client.GetAsync($"{Base(team, channel)}/files"), HttpStatusCode.NotFound, "team_not_found");

        // A channel upload cannot be sent anywhere else, and someone else's upload cannot be sent at all.
        var (spare, _) = await FileUploadTests.UploadToChannelAsync(ann.Client, team, channel, "dư.txt", "x"u8.ToArray());
        (await ben.Client.PostAsJsonAsync($"{Base(team, channel)}/posts", new { clientMessageId = Guid.CreateVersion7(), text = "lấy tệp", attachmentIds = new[] { spare!.Value } }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var chat = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = ben.Id }))).GetProperty("id").GetGuid();
        (await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.CreateVersion7(), text = "", attachmentIds = new[] { spare.Value } }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_file_put_straight_into_the_files_tab_is_listed_read_by_the_channels_readers_and_kept()
    {
        var (ann, ben, outsider, team, channel) = await TeamAsync();
        var (budget, _) = await FileUploadTests.UploadToChannelAsync(ann.Client, team, channel, "ngân-sách.txt", "ngân sách"u8.ToArray());
        var added = await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"{Base(team, channel)}/files", new { fileId = budget!.Value }));
        added.GetProperty("messageId").ValueKind.Should().Be(JsonValueKind.Null);
        var files = await StackFixture.DataAsync(await ben.Client.GetAsync($"{Base(team, channel)}/files"));
        files.EnumerateArray().Single().GetProperty("name").GetString().Should().Be("ngân-sách.txt");
        (await ben.Client.GetAsync($"/api/v1/files/{budget}/content")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await outsider.Client.GetAsync($"/api/v1/files/{budget}/content")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Only the uploader's own upload, and not one already sent in a post.
        var (benFile, _) = await FileUploadTests.UploadToChannelAsync(ben.Client, team, channel, "b.txt", "b"u8.ToArray());
        await Expect(await ann.Client.PostAsJsonAsync($"{Base(team, channel)}/files", new { fileId = benFile!.Value }), HttpStatusCode.BadRequest, "attachments_invalid");
        await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"{Base(team, channel)}/posts",
            new { clientMessageId = Guid.CreateVersion7(), text = "b", attachmentIds = new[] { benFile.Value } }));
        await Expect(await ben.Client.PostAsJsonAsync($"{Base(team, channel)}/files", new { fileId = benFile.Value }), HttpStatusCode.BadRequest, "attachments_invalid");

        // Not an unsent upload: the cleanup of files never sent keeps it.
        await using (var scope = stack.Api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<FileCleanup>().RunAsync(DateTimeOffset.UtcNow.AddDays(8), CancellationToken.None);
        }

        (await ben.Client.GetAsync($"/api/v1/files/{budget}/content")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Folders_in_the_files_tab_hold_files_nest_and_go_only_when_empty()
    {
        var (ann, ben, outsider, team, channel) = await TeamAsync();
        var folders = $"{Base(team, channel)}/folders";
        var plans = await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync(folders, new { name = " Kế hoạch " }));
        plans.GetProperty("name").GetString().Should().Be("Kế hoạch");
        var plansId = plans.GetProperty("id").GetGuid();
        await Expect(await ben.Client.PostAsJsonAsync(folders, new { name = "kế HOẠCH" }), HttpStatusCode.Conflict, "folder_exists");
        await Expect(await ben.Client.PostAsJsonAsync(folders, new { name = "a/b" }), HttpStatusCode.BadRequest, null);
        await Expect(await ben.Client.PostAsJsonAsync(folders, new { name = "Con", parentId = Guid.NewGuid() }), HttpStatusCode.NotFound, "folder_not_found");
        var q1 = (await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync(folders, new { name = "Quý 1", parentId = plansId }))).GetProperty("id").GetGuid();
        (await outsider.Client.GetAsync(folders)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var all = await StackFixture.DataAsync(await ben.Client.GetAsync(folders));
        all.EnumerateArray().Select(folder => (folder.GetProperty("name").GetString(), folder.GetProperty("parentId").ValueKind == JsonValueKind.Null))
            .Should().BeEquivalentTo([("Kế hoạch", true), ("Quý 1", false)]);

        // A file put into the folder is listed there, not at the top.
        var (budget, _) = await FileUploadTests.UploadToChannelAsync(ann.Client, team, channel, "ngân-sách.txt", "x"u8.ToArray());
        await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"{Base(team, channel)}/files", new { fileId = budget!.Value, folderId = q1 }));
        (await StackFixture.DataAsync(await ben.Client.GetAsync($"{Base(team, channel)}/files?folderId={q1}"))).EnumerateArray().Single()
            .GetProperty("name").GetString().Should().Be("ngân-sách.txt");
        (await StackFixture.DataAsync(await ben.Client.GetAsync($"{Base(team, channel)}/files"))).GetArrayLength().Should().Be(0);
        await Expect(await ben.Client.GetAsync($"{Base(team, channel)}/files?folderId={Guid.NewGuid()}"), HttpStatusCode.NotFound, "folder_not_found");

        // Renamed (still one name per place) and the file moved back to the top and in again.
        var notes = (await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync(folders, new { name = "Ghi chú" }))).GetProperty("id").GetGuid();
        await Expect(await ben.Client.PutAsJsonAsync($"{folders}/{notes}", new { name = "KẾ HOẠCH" }), HttpStatusCode.Conflict, "folder_exists");
        (await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync($"{folders}/{notes}", new { name = "Biên bản" }))).GetProperty("name").GetString().Should().Be("Biên bản");
        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync($"{Base(team, channel)}/files/{budget}/folder", new { folderId = (Guid?)null }));
        (await StackFixture.DataAsync(await ben.Client.GetAsync($"{Base(team, channel)}/files"))).GetArrayLength().Should().Be(1);
        await Expect(await ben.Client.PutAsJsonAsync($"{Base(team, channel)}/files/{budget}/folder", new { folderId = Guid.NewGuid() }), HttpStatusCode.NotFound, "folder_not_found");
        await Expect(await outsider.Client.PutAsJsonAsync($"{Base(team, channel)}/files/{budget}/folder", new { folderId = q1 }), HttpStatusCode.NotFound, "team_not_found");
        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync($"{Base(team, channel)}/files/{budget}/folder", new { folderId = q1 }));
        await StackFixture.DataAsync(await ben.Client.DeleteAsync($"{folders}/{notes}"));

        // Only an empty folder goes.
        await Expect(await ben.Client.DeleteAsync($"{folders}/{plansId}"), HttpStatusCode.Conflict, "folder_not_empty");
        await Expect(await ben.Client.DeleteAsync($"{folders}/{q1}"), HttpStatusCode.Conflict, "folder_not_empty");
        await using (var scope = stack.Api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BlueChat.Infrastructure.Persistence.BlueChatDbContext>();
            await db.Files.IgnoreQueryFilters().Where(file => file.Id == budget.Value)
                .ExecuteUpdateAsync(file => file.SetProperty(x => x.DeletedAt, DateTimeOffset.UtcNow));
        }

        await StackFixture.DataAsync(await ben.Client.DeleteAsync($"{folders}/{q1}"));
        await StackFixture.DataAsync(await ann.Client.DeleteAsync($"{folders}/{plansId}"));
        (await StackFixture.DataAsync(await ben.Client.GetAsync(folders))).GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task A_channel_switches_to_the_threads_layout_and_back()
    {
        var (ann, ben, _, team, _) = await TeamAsync();
        var created = await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels", new { name = "Bàn nhanh" }));
        created.GetProperty("layout").GetInt32().Should().Be((int)BlueChat.Domain.ChannelLayout.Posts);
        var id = created.GetProperty("id").GetGuid();
        (await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/teams/{team}/channels/{id}",
            new { name = "Bàn nhanh", layout = (int)BlueChat.Domain.ChannelLayout.Threads }))).GetProperty("layout").GetInt32().Should().Be((int)BlueChat.Domain.ChannelLayout.Threads);
        var seen = (await StackFixture.DataAsync(await ben.Client.GetAsync($"/api/v1/teams/{team}"))).GetProperty("channels").EnumerateArray()
            .Single(channel => channel.GetProperty("id").GetGuid() == id);
        seen.GetProperty("layout").GetInt32().Should().Be((int)BlueChat.Domain.ChannelLayout.Threads);
        // A rename without a layout keeps it; posting works the same in both layouts.
        (await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/teams/{team}/channels/{id}", new { name = "Bàn" })))
            .GetProperty("layout").GetInt32().Should().Be((int)BlueChat.Domain.ChannelLayout.Threads);
        await PostAsync(ben, team, id, null, "tin đầu luồng");
        (await ann.Client.PutAsJsonAsync($"/api/v1/teams/{team}/channels/{id}", new { name = "Bàn", layout = 9 })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task In_the_threads_layout_a_reply_can_go_to_the_thread_and_the_channel()
    {
        var (ann, ben, _, team, channel) = await TeamAsync();
        var root = await PostAsync(ann, team, channel, null, "ai trực tối nay?");
        var postId = root.GetProperty("postId").GetGuid();
        var reply = new { clientMessageId = Guid.CreateVersion7(), text = "mình trực", alsoToChannel = true };
        (await ben.Client.PostAsJsonAsync($"{Base(team, channel)}/posts/{postId}/replies", reply)).StatusCode
            .Should().Be(HttpStatusCode.BadRequest, "only a threads layout channel has the choice");

        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync(Base(team, channel), new { name = "General", layout = (int)BlueChat.Domain.ChannelLayout.Threads }));
        await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"{Base(team, channel)}/posts/{postId}/replies", reply));
        // A retry (lost answer) makes neither a second reply nor a second channel message.
        await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"{Base(team, channel)}/posts/{postId}/replies", reply));
        await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"{Base(team, channel)}/posts/{postId}/replies",
            new { clientMessageId = Guid.CreateVersion7(), text = "chỉ trong luồng" }));

        var posts = (await StackFixture.DataAsync(await ann.Client.GetAsync($"{Base(team, channel)}/posts?limit=50"))).EnumerateArray().ToList();
        posts.Should().HaveCount(2);
        var copy = posts.Single(p => p.GetProperty("postId").GetGuid() != postId);
        copy.GetProperty("post").GetProperty("bodyText").GetString().Should().Be("mình trực");
        copy.GetProperty("post").GetProperty("senderId").GetGuid().Should().Be(ben.Id);
        copy.GetProperty("repliedInPostId").GetGuid().Should().Be(postId);
        var thread = posts.Single(p => p.GetProperty("postId").GetGuid() == postId);
        thread.GetProperty("replyCount").GetInt32().Should().Be(2);
        thread.GetProperty("repliedInPostId").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Chat_messages_are_forwarded_to_a_channel_as_a_new_post_only_by_people_who_read_them()
    {
        var (ann, ben, outsider, team, channel) = await TeamAsync();
        var chat = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = outsider.Id }))).GetProperty("id").GetGuid();
        var first = (await StackFixture.DataAsync(await outsider.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "số liệu quý" }))).GetProperty("id").GetGuid();
        var second = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "đã xem" }))).GetProperty("id").GetGuid();
        var forward = new[] { new { conversationId = chat, messageId = second }, new { conversationId = chat, messageId = first } };

        var post = await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"{Base(team, channel)}/posts",
            new { clientMessageId = Guid.CreateVersion7(), text = "", forward }));
        var forwarded = post.GetProperty("post").GetProperty("forwarded").EnumerateArray().Select(f => f.GetProperty("bodyText").GetString()).ToList();
        forwarded.Should().Equal("số liệu quý", "đã xem");
        // Ben is in the team but not in the chat: he cannot forward what he never read.
        (await ben.Client.PostAsJsonAsync($"{Base(team, channel)}/posts", new { clientMessageId = Guid.CreateVersion7(), text = "x", forward }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    private static object[] Sources(params (JsonElement Post, JsonElement Message)[] items) =>
        items.Select(item => (object)new { conversationId = item.Post.GetProperty("postId").GetGuid(), messageId = item.Message.GetProperty("id").GetGuid() }).ToArray();

    /// <summary>Where the original of a forwarded message stands (T-980).</summary>
    private static Task<HttpResponseMessage> PlaceAsync(Person person, JsonElement post, JsonElement message) =>
        person.Client.GetAsync($"/api/v1/messages/{post.GetProperty("postId").GetGuid()}/{message.GetProperty("id").GetGuid()}/place");

    private static async Task<HttpResponseMessage> ForwardToChatAsync(Person person, Guid chat, object[] forward, string text = "") =>
        await person.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.CreateVersion7(), text, forward });

    private static async Task<JsonElement> ReplyAsync(Person person, Guid team, Guid channel, JsonElement post, string text) =>
        await StackFixture.DataAsync(await person.Client.PostAsJsonAsync($"{Base(team, channel)}/posts/{post.GetProperty("postId").GetGuid()}/replies",
            new { clientMessageId = Guid.CreateVersion7(), text }));

    private static async Task<Guid> SelfChatAsync(Person person) =>
        (await StackFixture.DataAsync(await person.Client.PostAsync("/api/v1/chats/self", null))).GetProperty("id").GetGuid();

    [Fact]
    public async Task A_post_and_a_reply_are_forwarded_to_a_chat_or_a_channel_without_naming_the_channel()
    {
        var (ann, ben, outsider, team, channel) = await TeamAsync();
        var post = await PostAsync(ann, team, channel, "Kế hoạch", "Bản đầu");
        var reply = await ReplyAsync(ann, team, channel, post, "Đã chốt");
        var chat = (await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = outsider.Id }))).GetProperty("id").GetGuid();

        // Ben only ever read the channel. The copies go in their original order under one note.
        var sent = await StackFixture.DataAsync(await ForwardToChatAsync(ben, chat, Sources((post, reply), (post, post.GetProperty("post"))), "Xem nhé"));
        sent.GetProperty("bodyText").GetString().Should().Be("Xem nhé");
        var page = await StackFixture.DataAsync(await outsider.Client.GetAsync($"/api/v1/chats/{chat}/messages?beforeSequence=999999"));
        var received = page.GetProperty("messages").EnumerateArray().Last();
        var copies = received.GetProperty("forwarded").EnumerateArray().ToList();
        copies.Select(copy => (copy.GetProperty("subject").GetString(), copy.GetProperty("bodyText").GetString(), copy.GetProperty("senderId").GetGuid()))
            .Should().Equal(("Kế hoạch", "Bản đầu", ann.Id), (null, "Đã chốt", ann.Id));
        copies[0].GetProperty("senderName").GetString().Should().NotBeNullOrEmpty();
        // Someone who cannot open the channel learns neither its name nor its team's, nor their ids, and still cannot open the post.
        received.GetRawText().Should().NotContain("Nhóm bài").And.NotContain("Chung").And.NotContain(team.ToString()).And.NotContain(channel.ToString());
        await Expect(await outsider.Client.GetAsync($"{Base(team, channel)}/posts/{post.GetProperty("postId").GetGuid()}"), HttpStatusCode.NotFound, "team_not_found");

        // The time of the copy opens the original for Ben, who reads the channel; for the outsider it does not exist.
        var place = await StackFixture.DataAsync(await PlaceAsync(ben, post, reply));
        (place.GetProperty("teamId").GetGuid(), place.GetProperty("channelId").GetGuid(), place.GetProperty("sequence").GetInt64()).Should().Be((team, channel, 2L));
        await Expect(await PlaceAsync(outsider, post, reply), HttpStatusCode.NotFound, "message_not_found");

        // To a channel: a new post. Forwarding on what one was only sent is not possible.
        var elsewhere = await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Khác", firstChannelName = "Tin", memberIds = Array.Empty<Guid>() }));
        var target = Base(elsewhere.GetProperty("id").GetGuid(), elsewhere.GetProperty("channels")[0].GetProperty("id").GetGuid());
        var made = await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"{target}/posts",
            new { clientMessageId = Guid.CreateVersion7(), text = "", forward = Sources((post, reply)) }));
        made.GetProperty("post").GetProperty("forwarded")[0].GetProperty("bodyText").GetString().Should().Be("Đã chốt");
        await Expect(await ForwardToChatAsync(outsider, chat, Sources((post, reply))), HttpStatusCode.BadRequest, "forward_source_invalid");
        // Five at a time, as from a chat.
        await Expect(await ForwardToChatAsync(ben, chat, Sources(Enumerable.Repeat((post, reply), 6).ToArray())), HttpStatusCode.BadRequest, null);
    }

    [Fact]
    public async Task Only_who_reads_the_channel_now_forwards_from_it()
    {
        var (ann, ben, _, team, channel) = await TeamAsync();
        var post = await PostAsync(ann, team, channel, null, "Trong nhóm");
        var self = await SelfChatAsync(ben);
        // Ben wrote in the post, so a member row of the post is his; it stays behind when he is removed (BUG-279).
        await ReplyAsync(ben, team, channel, post, "Tôi đây");
        await StackFixture.DataAsync(await ForwardToChatAsync(ben, self, Sources((post, post.GetProperty("post")))));
        var hidden = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels",
            new { name = "Kín", type = (int)BlueChat.Domain.ChannelType.Private }))).GetProperty("id").GetGuid();
        var secret = await PostAsync(ann, team, hidden, null, "Lương");
        // In the team but not in its private channel.
        await Expect(await ForwardToChatAsync(ben, self, Sources((secret, secret.GetProperty("post")))), HttpStatusCode.BadRequest, "forward_source_invalid");
        await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels/{hidden}/members", new { userIds = new[] { ben.Id } }));
        await ReplyAsync(ben, team, hidden, secret, "Đã xem");
        await StackFixture.DataAsync(await ForwardToChatAsync(ben, self, Sources((secret, secret.GetProperty("post")))));
        await StackFixture.DataAsync(await ann.Client.DeleteAsync($"/api/v1/teams/{team}/channels/{hidden}/members/{ben.Id}"));
        await Expect(await ForwardToChatAsync(ben, self, Sources((secret, secret.GetProperty("post")))), HttpStatusCode.BadRequest, "forward_source_invalid");

        await Expect(await PlaceAsync(ben, secret, secret.GetProperty("post")), HttpStatusCode.NotFound, "message_not_found");

        await StackFixture.DataAsync(await PlaceAsync(ben, post, post.GetProperty("post")));
        await StackFixture.DataAsync(await ann.Client.DeleteAsync($"/api/v1/teams/{team}/members/{ben.Id}"));
        await Expect(await PlaceAsync(ben, post, post.GetProperty("post")), HttpStatusCode.NotFound, "message_not_found");
        await Expect(await ForwardToChatAsync(ben, self, Sources((post, post.GetProperty("post")))), HttpStatusCode.BadRequest, "forward_source_invalid");
    }

    [Fact]
    public async Task A_shared_channel_is_forwarded_from_by_its_people_outside_the_team_while_they_are_in_it()
    {
        var (ann, _, outsider, team, _) = await TeamAsync();
        var shared = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels",
            new { name = "Chung tay", type = (int)BlueChat.Domain.ChannelType.Shared, memberIds = new[] { outsider.Id } }))).GetProperty("id").GetGuid();
        var post = await PostAsync(ann, team, shared, null, "Cho cả hai");
        var self = await SelfChatAsync(outsider);
        await StackFixture.DataAsync(await ForwardToChatAsync(outsider, self, Sources((post, post.GetProperty("post")))));
        await StackFixture.DataAsync(await ann.Client.DeleteAsync($"/api/v1/teams/{team}/channels/{shared}/members/{outsider.Id}"));
        await Expect(await ForwardToChatAsync(outsider, self, Sources((post, post.GetProperty("post")))), HttpStatusCode.BadRequest, "forward_source_invalid");
    }

    [Fact]
    public async Task A_deleted_post_is_not_forwarded_and_a_copy_never_opens_the_posts_files()
    {
        var (ann, ben, outsider, team, channel) = await TeamAsync();
        var chat = (await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = outsider.Id }))).GetProperty("id").GetGuid();
        var (file, _) = await FileUploadTests.UploadToChannelAsync(ann.Client, team, channel, "luong.txt", "bí mật"u8.ToArray());
        var post = await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"{Base(team, channel)}/posts",
            new { clientMessageId = Guid.CreateVersion7(), text = "Kèm tệp", attachmentIds = new[] { file } }));

        var sent = await StackFixture.DataAsync(await ForwardToChatAsync(ben, chat, Sources((post, post.GetProperty("post")))));
        sent.GetProperty("attachments").GetArrayLength().Should().Be(0);
        sent.GetRawText().Should().NotContain(file.ToString()).And.NotContain("luong.txt");
        (await ben.Client.GetAsync($"/api/v1/files/{file}/content")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await outsider.Client.GetAsync($"/api/v1/files/{file}/content")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        await StackFixture.DataAsync(await ann.Client.DeleteAsync($"{Base(team, channel)}/posts/{post.GetProperty("postId").GetGuid()}/messages/{post.GetProperty("post").GetProperty("id").GetGuid()}"));
        await Expect(await ForwardToChatAsync(ben, chat, Sources((post, post.GetProperty("post")))), HttpStatusCode.BadRequest, "forward_source_invalid");
    }

    [Fact]
    public async Task An_apps_post_is_forwarded_under_the_apps_name()
    {
        var (ann, ben, _, team, channel) = await TeamAsync();
        var post = await PostAsync(ann, team, channel, null, "Máy in hết giấy");
        var tenantId = (await StackFixture.DataAsync(await ann.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            var id = post.GetProperty("post").GetProperty("id").GetGuid();
            await db.Database.ExecuteSqlAsync($"UPDATE chat.messages SET via = 'Trạm in', by_app = true WHERE id = {id}");
        }

        var copy = (await StackFixture.DataAsync(await ForwardToChatAsync(ben, await SelfChatAsync(ben), Sources((post, post.GetProperty("post")))))).GetProperty("forwarded")[0];
        (copy.GetProperty("senderName").GetString(), copy.GetProperty("byApp").GetBoolean()).Should().Be(("Trạm in", true));
    }

    [Fact]
    public async Task The_channel_note_is_shared_sanitised_and_never_silently_overwritten()
    {
        var (ann, ben, outsider, team, channel) = await TeamAsync();
        var url = $"{Base(team, channel)}/note";
        (await StackFixture.DataAsync(await ben.Client.GetAsync(url))).GetProperty("version").GetInt32().Should().Be(0);

        var first = await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync(url,
            new { html = "<h2>Quy ước</h2><p>Họp <strong>thứ Hai</strong></p><script>alert(1)</script><img src=x onerror=alert(1)>", baseVersion = 0 }));
        first.GetProperty("version").GetInt32().Should().Be(1);
        var html = first.GetProperty("html").GetString()!;
        html.Should().Contain("<strong>thứ Hai</strong>").And.NotContain("script").And.NotContain("onerror");

        // Ben saves on top of version 1; Ann's later save from version 1 is refused instead of erasing Ben's change.
        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync(url, new { html = "<p>Ben sửa</p>", baseVersion = 1 }));
        await Expect(await ann.Client.PutAsJsonAsync(url, new { html = "<p>Ann ghi đè</p>", baseVersion = 1 }), HttpStatusCode.Conflict, "note_changed");
        (await StackFixture.DataAsync(await ann.Client.GetAsync(url))).GetProperty("text").GetString().Should().Be("Ben sửa");

        await Expect(await outsider.Client.GetAsync(url), HttpStatusCode.NotFound, "team_not_found");
        // Archived teams are read only.
        await StackFixture.DataAsync(await ann.Client.PostAsync($"/api/v1/teams/{team}/archive", null));
        await Expect(await ben.Client.PutAsJsonAsync(url, new { html = "<p>x</p>", baseVersion = 2 }), HttpStatusCode.BadRequest, "team_archived");
    }

    private sealed record Person(HttpClient Client, Guid Id);

    [Fact]
    public async Task Channel_messages_are_saved_by_their_readers_and_the_saved_view_filters_chats_and_channels()
    {
        var (ann, ben, outsider, team, channel) = await TeamAsync();
        var post = await PostAsync(ann, team, channel, "Kế hoạch", "Đọc kỹ nhé");
        var (postId, root) = (post.GetProperty("postId").GetGuid(), post.GetProperty("post").GetProperty("id").GetGuid());
        var chat = (await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = ann.Id }))).GetProperty("id").GetGuid();
        var said = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "trong chat", importance = 0 }))).GetProperty("id").GetGuid();

        // Ben reads the channel without ever writing in the post: he may save its message; someone outside the team may not.
        await StackFixture.DataAsync(await ben.Client.PutAsync($"{Base(team, channel)}/posts/{postId}/messages/{root}/saved", null));
        await Expect(await outsider.Client.PutAsync($"{Base(team, channel)}/posts/{postId}/messages/{root}/saved", null), HttpStatusCode.NotFound, null);
        (await ben.Client.PutAsync($"/api/v1/chats/{postId}/messages/{root}/saved", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        await StackFixture.DataAsync(await ben.Client.PutAsync($"/api/v1/chats/{chat}/messages/{said}/saved", null));

        var all = (await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/chats/saved"))).EnumerateArray().ToList();
        all.Select(item => item.GetProperty("message").GetProperty("id").GetGuid()).Should().Equal(said, root);
        all[1].GetProperty("teamId").GetGuid().Should().Be(team);
        all[1].GetProperty("channelId").GetGuid().Should().Be(channel);
        (await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/chats/saved?where=Channels"))).EnumerateArray()
            .Select(item => item.GetProperty("message").GetProperty("id").GetGuid()).Should().Equal(root);
        (await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/chats/saved?where=Chats"))).EnumerateArray()
            .Select(item => item.GetProperty("message").GetProperty("id").GetGuid()).Should().Equal(said);

        // Unsaving and saving again; out of the team, the channel's saved message is gone from the list.
        await StackFixture.DataAsync(await ben.Client.DeleteAsync($"{Base(team, channel)}/posts/{postId}/messages/{root}/saved"));
        (await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/chats/saved?where=Channels"))).GetArrayLength().Should().Be(0);
        await StackFixture.DataAsync(await ben.Client.PutAsync($"{Base(team, channel)}/posts/{postId}/messages/{root}/saved", null));
        await StackFixture.DataAsync(await ann.Client.DeleteAsync($"/api/v1/teams/{team}/members/{ben.Id}"));
        (await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/chats/saved?where=Channels"))).GetArrayLength().Should().Be(0);
    }

    private static string Base(Guid team, Guid channel) => $"/api/v1/teams/{team}/channels/{channel}";

    private static async Task<JsonElement> PostAsync(Person person, Guid team, Guid channel, string? subject, string text) =>
        await StackFixture.DataAsync(await person.Client.PostAsJsonAsync($"{Base(team, channel)}/posts",
            new { clientMessageId = Guid.CreateVersion7(), subject, text }));

    [Fact]
    public async Task Team_owners_delete_others_messages_as_the_messaging_policy_allows()
    {
        // T-630: "Owners can delete sent messages" — "delete messages or posts sent by users, excluding their own".
        var (ann, ben, _, team, channel) = await TeamAsync();
        var benPost = await PostAsync(ben, team, channel, null, "Tin của Ben");
        var annPost = await PostAsync(ann, team, channel, null, "Tin của Ann");
        string Message(JsonElement post) => $"{Base(team, channel)}/posts/{post.GetProperty("postId").GetGuid()}/messages/{post.GetProperty("post").GetProperty("id").GetGuid()}";

        // A member deletes no one else's; the owner does, and cannot bring it back.
        await Expect(await ben.Client.DeleteAsync(Message(annPost)), HttpStatusCode.Forbidden, "message_not_own");
        (await StackFixture.DataAsync(await ann.Client.DeleteAsync(Message(benPost)))).GetProperty("isDeleted").GetBoolean().Should().BeTrue();
        await Expect(await ann.Client.PostAsync(Message(benPost) + "/restore", null), HttpStatusCode.Forbidden, "message_not_own");

        // With the policy off, the owner deletes only their own.
        var tenantId = (await StackFixture.DataAsync(await ann.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            var policy = new BlueChat.Domain.Policy { Type = BlueChat.Domain.PolicyType.Messaging, Name = "Own only", Settings = """{"allowOwnerDeleteMessage":false}""" };
            db.Policies.Add(policy);
            db.PolicyAssignments.Add(new BlueChat.Domain.PolicyAssignment { PolicyId = policy.Id, UserId = ann.Id, Type = BlueChat.Domain.PolicyType.Messaging });
            await db.SaveChangesAsync();
        }

        (await StackFixture.DataAsync(await ann.Client.GetAsync("/api/v1/me"))).GetProperty("ownerDeleteMessages").GetBoolean().Should().BeFalse();
        var another = await PostAsync(ben, team, channel, null, "Tin khác của Ben");
        await Expect(await ann.Client.DeleteAsync(Message(another)), HttpStatusCode.Forbidden, "message_not_own");
        await StackFixture.DataAsync(await ann.Client.DeleteAsync(Message(annPost)));
    }

    private async Task<(Person Ann, Person Ben, Person Outsider, Guid Team, Guid Channel)> TeamAsync()
    {
        var tenant = "post-" + Guid.NewGuid().ToString("N")[..10];
        var people = new List<Person>();
        foreach (var name in new[] { "Ann", "Ben", "Out" })
        {
            var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)));
            people.Add(new Person(client, (await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid()));
        }

        var team = await StackFixture.DataAsync(await people[0].Client.PostAsJsonAsync("/api/v1/teams",
            new { name = "Nhóm bài", firstChannelName = "Chung", memberIds = new[] { people[1].Id } }));
        return (people[0], people[1], people[2], team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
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
