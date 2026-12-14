using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.IntegrationTests;

/// <summary>Channel notification settings and following posts (T-082, docs/00 D27).</summary>
[Collection(StackCollection.Name)]
public sealed class ChannelNotificationsTests(StackFixture stack)
{
    [Fact]
    public async Task New_posts_reach_subscribers_and_replies_reach_followers()
    {
        var (ann, ben, cat, dan, team, channel) = await SetupAsync();
        string Channel() => $"/api/v1/teams/{team}/channels/{channel}";

        // Nobody hears of a new post by default; Ben asks for all new posts, in Activity only (no pop-up).
        var first = await PostAsync(ann, Channel(), "bài một");
        (await FeedAsync(ben)).Should().BeEmpty();
        var settings = await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync($"{Channel()}/preference", new { notifyNewPosts = true, notifyBanner = false }));
        settings.GetProperty("notifications").GetProperty("newPosts").GetBoolean().Should().BeTrue();
        var second = await PostAsync(ann, Channel(), "bài hai");
        (await FeedAsync(ben)).Single().GetProperty("kind").GetInt32().Should().Be((int)ActivityKind.NewPost);
        (await PushesAsync(ben.Id)).Should().Be(0);

        // Replying follows a post; the author follows their own; someone mentioned follows it too.
        await ReplyAsync(cat, Channel(), first, "tôi nhận", null);
        await ReplyAsync(ann, Channel(), first, "x", $"""<p><span data-type="mention" data-id="{dan.Id}">@Dan</span> xem nhé</p>""");
        await ReplyAsync(ben, Channel(), first, "đã xem");
        Kinds(await FeedAsync(cat)).Should().Equal(ActivityKind.ThreadReply, ActivityKind.ThreadReply);
        Kinds(await FeedAsync(dan)).Should().Equal(ActivityKind.ThreadReply, ActivityKind.Mention);
        Kinds(await FeedAsync(ann)).Should().Equal(ActivityKind.Reply, ActivityKind.Reply);

        // Stopping to follow ends it, for the author too.
        await StackFixture.DataAsync(await cat.Client.DeleteAsync($"{Channel()}/posts/{first}/follow"));
        await StackFixture.DataAsync(await ann.Client.DeleteAsync($"{Channel()}/posts/{first}/follow"));
        await ReplyAsync(ben, Channel(), first, "thêm");
        Kinds(await FeedAsync(cat)).Should().HaveCount(2);
        Kinds(await FeedAsync(ann)).Should().HaveCount(2);

        // "Include thread replies": every reply in the channel, for posts one never touched.
        await StackFixture.DataAsync(await dan.Client.PutAsJsonAsync($"{Channel()}/preference", new { includeThreadReplies = true }));
        await ReplyAsync(cat, Channel(), second, "trả lời bài hai");
        Kinds(await FeedAsync(dan)).First().Should().Be(ActivityKind.ThreadReply);
        await StackFixture.DataAsync(await ann.Client.PutAsync($"{Channel()}/posts/{first}/follow", null));
        await ReplyAsync(ben, Channel(), first, "lại theo dõi");
        // Ann also heard of Cat's reply to her second post; following the first again adds this one.
        Kinds(await FeedAsync(ann)).Should().HaveCount(4);

        // T-577: replies to followed threads and posts turned off for Dan, only in the feed for Cat (no push).
        await StackFixture.DataAsync(await dan.Client.PutAsJsonAsync("/api/v1/me/settings", new { chatNotifications = new { followed = "off" } }));
        await StackFixture.DataAsync(await cat.Client.PutAsync($"{Channel()}/posts/{first}/follow", null));
        await StackFixture.DataAsync(await cat.Client.PutAsJsonAsync("/api/v1/me/settings", new { chatNotifications = new { followed = "feed" } }));
        var danBefore = (await FeedAsync(dan)).Count;
        var catPushes = await PushesAsync(cat.Id);
        await ReplyAsync(ben, Channel(), first, "đã tắt");
        (await FeedAsync(dan)).Should().HaveCount(danBefore);
        Kinds(await FeedAsync(cat)).First().Should().Be(ActivityKind.ThreadReply);
        (await PushesAsync(cat.Id)).Should().Be(catPushes);
    }

    [Fact]
    public async Task A_muted_channel_reaches_someone_only_by_name_and_tag_mentions_can_be_turned_off_alone()
    {
        // T-524: "All new messages", "@mentions and replies" or "Mute", and tag mentions on their own.
        var (ann, ben, cat, _, team, channel) = await SetupAsync();
        string Channel() => $"/api/v1/teams/{team}/channels/{channel}";
        var tag = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{team}/tags", new { name = "Trực ca", userIds = new[] { ben.Id, cat.Id } })))
            .GetProperty("id").GetGuid();
        var mine = await PostAsync(ben, Channel(), "bài của Ben");
        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync($"{Channel()}/preference", new { notifyNewPosts = true }));
        var muted = await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync($"{Channel()}/preference", new { muted = true }));
        muted.GetProperty("notifications").GetProperty("muted").GetBoolean().Should().BeTrue();
        muted.GetProperty("notifications").GetProperty("newPosts").GetBoolean().Should().BeFalse("muting turns off all new posts");

        // New posts, replies to his post, channel and tag mentions: nothing. His name: still.
        await PostAsync(ann, Channel(), "bài mới");
        await ReplyAsync(cat, Channel(), mine, "trả lời Ben");
        await ReplyAsync(ann, Channel(), mine, "x", $"""<p><span data-type="mention" data-id="channel">@Chung</span> <span data-type="mention" data-id="tag:{tag}">@Trực ca</span></p>""");
        (await FeedAsync(ben)).Should().BeEmpty();
        await ReplyAsync(ann, Channel(), mine, "x", $"""<p><span data-type="mention" data-id="{ben.Id}">@Ben</span> xem</p>""");
        Kinds(await FeedAsync(ben)).Should().Equal(ActivityKind.Mention);

        // Cat keeps the channel but turns tag mentions off: the tag no longer reaches her, a channel mention does.
        await StackFixture.DataAsync(await cat.Client.PutAsJsonAsync($"{Channel()}/preference", new { notifyTagMentions = false }));
        // (She follows the post, having replied: replies still reach her as such.)
        var tagged = Kinds(await FeedAsync(cat)).Count(kind => kind == ActivityKind.TagMention);
        await ReplyAsync(ann, Channel(), mine, "x", $"""<p><span data-type="mention" data-id="tag:{tag}">@Trực ca</span></p>""");
        Kinds(await FeedAsync(cat)).Count(kind => kind == ActivityKind.TagMention).Should().Be(tagged);
        Kinds(await FeedAsync(cat)).First().Should().Be(ActivityKind.ThreadReply);
        await ReplyAsync(ann, Channel(), mine, "x", """<p><span data-type="mention" data-id="channel">@Chung</span></p>""");
        Kinds(await FeedAsync(cat)).First().Should().Be(ActivityKind.ChannelMention);

        // Asking for all new messages again unmutes.
        var back = await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync($"{Channel()}/preference", new { notifyNewPosts = true }));
        back.GetProperty("notifications").GetProperty("muted").GetBoolean().Should().BeFalse();
        await PostAsync(cat, Channel(), "bài sau");
        Kinds(await FeedAsync(ben)).First().Should().Be(ActivityKind.NewPost);
    }

    /// <summary>Review 2026-11-30: an author who left a private channel heard (by push, with the text) of replies to their post.</summary>
    [Fact]
    public async Task Someone_who_no_longer_reads_a_channel_hears_nothing_of_it()
    {
        var (ann, ben, _, _, team, _) = await SetupAsync();
        var secret = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels",
            new { name = "Kín", type = (int)ChannelType.Private, memberIds = new[] { ben.Id } }))).GetProperty("id").GetGuid();
        var channel = $"/api/v1/teams/{team}/channels/{secret}";
        var post = await PostAsync(ben, channel, "bài của Ben");
        await StackFixture.DataAsync(await ann.Client.DeleteAsync($"{channel}/members/{ben.Id}"));
        await ReplyAsync(ann, channel, post, "bí mật sau khi Ben rời");
        var (scope, db) = stack.Db();
        await using (scope)
        {
            (await db.ActivityItems.IgnoreQueryFilters().CountAsync(item => item.UserId == ben.Id && item.ChannelId == secret)).Should().Be(0);
            (await db.PushMessages.IgnoreQueryFilters().CountAsync(item => item.UserId == ben.Id
                && db.ActivityItems.IgnoreQueryFilters().Any(activity => activity.Id == item.ActivityId && activity.ChannelId == secret))).Should().Be(0);
        }
    }

    private sealed record Person(HttpClient Client, Guid Id);

    private static List<ActivityKind> Kinds(List<JsonElement> feed) => feed.Select(item => (ActivityKind)item.GetProperty("kind").GetInt32()).ToList();

    private async Task<int> PushesAsync(Guid userId)
    {
        var (scope, db) = stack.Db();
        await using (scope)
        {
            // Pushes for new-post entries only (being added to the team pushed too).
            return await db.PushMessages.IgnoreQueryFilters().CountAsync(item => item.UserId == userId
                && db.ActivityItems.IgnoreQueryFilters().Any(activity => activity.Id == item.ActivityId && activity.Kind == ActivityKind.NewPost));
        }
    }

    private static async Task<Guid> PostAsync(Person author, string channel, string text) =>
        (await StackFixture.DataAsync(await author.Client.PostAsJsonAsync($"{channel}/posts", new { clientMessageId = Guid.CreateVersion7(), text })))
            .GetProperty("postId").GetGuid();

    private static async Task ReplyAsync(Person author, string channel, Guid post, string text, string? html = null) =>
        await StackFixture.DataAsync(await author.Client.PostAsJsonAsync($"{channel}/posts/{post}/replies", new { clientMessageId = Guid.CreateVersion7(), text, html }));

    private static async Task<List<JsonElement>> FeedAsync(Person person) =>
        (await StackFixture.DataAsync(await person.Client.GetAsync("/api/v1/activity"))).EnumerateArray()
            .Where(item => item.GetProperty("kind").GetInt32() != (int)ActivityKind.AddedToTeam).ToList();

    private async Task<(Person Ann, Person Ben, Person Cat, Person Dan, Guid Team, Guid Channel)> SetupAsync()
    {
        var tenant = "cn-" + Guid.NewGuid().ToString("N")[..10];
        var people = new List<Person>();
        foreach (var name in new[] { "Ann", "Ben", "Cat", "Dan" })
        {
            var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)));
            people.Add(new Person(client, (await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid()));
        }

        var team = await StackFixture.DataAsync(await people[0].Client.PostAsJsonAsync("/api/v1/teams",
            new { name = "Kho", firstChannelName = "Chung", memberIds = people.Skip(1).Select(person => person.Id).ToArray() }));
        return (people[0], people[1], people[2], people[3], team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
    }
}
