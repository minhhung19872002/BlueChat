using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;

namespace BlueChat.IntegrationTests;

/// <summary>The activity feed (spec 8.4, docs/00 D24): what lands in it, for whom, and only while it may be read.</summary>
[Collection(StackCollection.Name)]
public sealed class ActivityTests(StackFixture stack)
{
    [Fact]
    public async Task Chat_mentions_and_reactions_reach_their_people_and_the_badge_clears_when_the_feed_is_opened()
    {
        var (ann, ben, cat) = await PeopleAsync();
        var chat = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/group",
            new { title = "Trực ca", participantIds = new[] { ben.Id, cat.Id } }))).GetProperty("id").GetGuid();
        var mention = await SendAsync(ann, chat, $"""<p><span data-type="mention" data-id="{ben.Id}">@Ben</span> xem giúp</p>""");
        await SendAsync(ann, chat, """<p><span data-type="mention" data-id="everyone">@everyone</span> họp nhé</p>""");

        var benFeed = await FeedAsync(ben);
        benFeed.Select(item => item.GetProperty("kind").GetInt32()).Should().Equal((int)ActivityKind.EveryoneMention, (int)ActivityKind.Mention);
        benFeed[1].GetProperty("preview").GetString().Should().Be("@Ben xem giúp");
        benFeed[1].GetProperty("place").GetString().Should().Be("Trực ca");
        benFeed[1].GetProperty("actorName").GetString().Should().Be("Ann");
        (await FeedAsync(cat)).Select(item => item.GetProperty("kind").GetInt32()).Should().Equal((int)ActivityKind.EveryoneMention);
        (await FeedAsync(ann)).Should().BeEmpty();

        // The badge counts what is new since the feed was last opened; reading an item, or all, is separate.
        (await BadgeAsync(ben)).Should().Be(2);
        await StackFixture.DataAsync(await ben.Client.PostAsync("/api/v1/activity/seen", null));
        (await BadgeAsync(ben)).Should().Be(0);
        await StackFixture.DataAsync(await ben.Client.PostAsync($"/api/v1/activity/{benFeed[1].GetProperty("id").GetGuid()}/read", null));
        (await FeedAsync(ben, "unread")).Should().ContainSingle();
        await StackFixture.DataAsync(await ben.Client.PostAsync("/api/v1/activity/read-all", null));
        (await FeedAsync(ben, "unread")).Should().BeEmpty();
        await StackFixture.DataAsync(await ben.Client.PostAsync($"/api/v1/activity/{benFeed[1].GetProperty("id").GetGuid()}/unread", null));
        (await FeedAsync(ben, "unread")).Should().ContainSingle();
        (await ann.Client.PostAsync($"/api/v1/activity/{benFeed[1].GetProperty("id").GetGuid()}/read", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // A reaction tells the author once per person and emoji; an edit tells only whom it newly mentions.
        await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages/{mention}/reactions", new { emoji = "👍" }));
        await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages/{mention}/reactions/remove", new { emoji = "👍" }));
        await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages/{mention}/reactions", new { emoji = "👍" }));
        var reactions = await FeedAsync(ann, "reactions");
        reactions.Should().ContainSingle().Which.GetProperty("detail").GetString().Should().Be("👍");
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/messages/{mention}", new
        {
            text = "x", html = $"""<p><span data-type="mention" data-id="{ben.Id}">@Ben</span> <span data-type="mention" data-id="{cat.Id}">@Cat</span> xem giúp</p>""",
        }));
        (await FeedAsync(ben, "mentions")).Should().HaveCount(2);
        (await FeedAsync(cat, "mentions")).Select(item => item.GetProperty("kind").GetInt32()).Should().Equal((int)ActivityKind.Mention, (int)ActivityKind.EveryoneMention);

        // Entries go with access: a deleted message, or leaving the chat.
        await StackFixture.DataAsync(await ann.Client.DeleteAsync($"/api/v1/chats/{chat}/messages/{mention}"));
        (await FeedAsync(ben)).Select(item => item.GetProperty("kind").GetInt32()).Should().Equal((int)ActivityKind.EveryoneMention);
        await StackFixture.DataAsync(await cat.Client.PostAsync($"/api/v1/chats/{chat}/leave", null));
        (await FeedAsync(cat)).Should().BeEmpty();
    }

    [Fact]
    public async Task Each_kind_of_chat_notification_goes_where_the_person_chose()
    {
        // T-576: Ben turns everyone mentions off; Ann keeps reactions only in the feed.
        var (ann, ben, cat) = await PeopleAsync();
        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync("/api/v1/me/settings", new { chatNotifications = new { teamMentions = "off" } }));
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync("/api/v1/me/settings", new { chatNotifications = new { reactions = "feed" } }));
        var chat = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/group",
            new { title = "Kho", participantIds = new[] { ben.Id, cat.Id } }))).GetProperty("id").GetGuid();
        await SendAsync(ann, chat, """<p><span data-type="mention" data-id="everyone">@everyone</span> kiểm kho</p>""");
        var mine = await SendAsync(ann, chat, $"""<p><span data-type="mention" data-id="{ben.Id}">@Ben</span> nhé</p>""");
        (await FeedAsync(ben)).Select(item => item.GetProperty("kind").GetInt32()).Should().Equal((int)ActivityKind.Mention);
        (await FeedAsync(cat)).Select(item => item.GetProperty("kind").GetInt32()).Should().Equal((int)ActivityKind.EveryoneMention);
        await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages/{mine}/reactions", new { emoji = "👍" }));
        var reaction = (await FeedAsync(ann, "reactions")).Should().ContainSingle().Subject.GetProperty("id").GetGuid();
        var (scope, db) = stack.Db();
        await using (scope)
        {
            (await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AnyAsync(
                Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.IgnoreQueryFilters(db.PushMessages), m => m.ActivityId == reaction))
                .Should().BeFalse("only in the feed: no push");
        }

        (await ben.Client.PutAsJsonAsync("/api/v1/me/settings", new { chatNotifications = new { likes = "off" } })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // T-578: the people Ben is told of when they become available live with his settings, for every device.
        var saved = await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync("/api/v1/me/settings",
            new { availabilityAlerts = new[] { new { userId = ann.Id, name = "Ann" } } }));
        saved.GetProperty("availabilityAlerts")[0].GetProperty("userId").GetGuid().Should().Be(ann.Id);
        (await ben.Client.PutAsJsonAsync("/api/v1/me/settings", new { availabilityAlerts = Enumerable.Range(0, 51).Select(_ => new { userId = Guid.NewGuid(), name = "x" }) }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Teams_and_channels_feed_membership_replies_and_group_mentions()
    {
        var (ann, ben, cat) = await PeopleAsync();
        var team = await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Kho", firstChannelName = "Chung", memberIds = new[] { ben.Id } }));
        var (teamId, channel) = (team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
        await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/members", new { userIds = new[] { cat.Id } }));
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/teams/{teamId}/members/{ben.Id}", new { role = (int)TeamMemberRole.Owner }));
        (await FeedAsync(ben)).Select(item => item.GetProperty("kind").GetInt32()).Should().Equal((int)ActivityKind.MadeTeamOwner, (int)ActivityKind.AddedToTeam);
        (await FeedAsync(cat)).Single().GetProperty("place").GetString().Should().Be("Kho");

        // A reply tells the post's author; @channel reaches its readers, a tag mention is more specific for its people.
        var tag = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/tags", new { name = "Kiểm kê", userIds = new[] { cat.Id } })))
            .GetProperty("id").GetGuid();
        var post = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{channel}/posts", new
        {
            clientMessageId = Guid.CreateVersion7(), text = "x",
            html = $"""<p><span data-type="mention" data-id="channel">@Chung</span> <span data-type="mention" data-id="tag:{tag}">@Kiểm kê</span> đếm hàng</p>""",
        }))).GetProperty("postId").GetGuid();
        (await FeedAsync(ben)).First().GetProperty("kind").GetInt32().Should().Be((int)ActivityKind.ChannelMention);
        var catMention = (await FeedAsync(cat, "tagMentions")).Single();
        catMention.GetProperty("place").GetString().Should().Be("Kho · Chung");
        catMention.GetProperty("postId").GetGuid().Should().Be(post);
        await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{channel}/posts/{post}/replies",
            new { clientMessageId = Guid.CreateVersion7(), text = "đã xong" }));
        var reply = (await FeedAsync(ann, "replies")).Single();
        reply.GetProperty("preview").GetString().Should().Be("đã xong");

        // A reply in one's own post counts like any followed post, as the list of followed posts shows it, until the channel is opened (BUG-210).
        async Task<int> FollowedUnreadAsync(Person who) => (await StackFixture.DataAsync(await who.Client.GetAsync("/api/v1/me/followed-posts")))
            .EnumerateArray().Count(item => item.GetProperty("unread").GetInt32() > 0);
        (await TeamsBadgeAsync(ann)).Should().Be(1);
        (await FollowedUnreadAsync(ann)).Should().Be(1);

        // From the list itself (T-972): read, unread again; nobody marks a post they do not follow.
        async Task<HttpStatusCode> MarkAsync(Person who, string how) => (await who.Client.PostAsync($"/api/v1/me/followed-posts/{post}/{how}", null)).StatusCode;
        (await MarkAsync(ann, "read")).Should().Be(HttpStatusCode.OK);
        (await FollowedUnreadAsync(ann)).Should().Be(0);
        (await TeamsBadgeAsync(ann)).Should().Be(0);
        (await MarkAsync(ann, "unread")).Should().Be(HttpStatusCode.OK);
        (await FollowedUnreadAsync(ann)).Should().Be(1);
        (await TeamsBadgeAsync(ann)).Should().Be(1);
        (await MarkAsync(cat, "unread")).Should().Be(HttpStatusCode.NotFound);
        await StackFixture.DataAsync(await ann.Client.PostAsync($"/api/v1/activity/channels/{channel}/read", null));
        (await TeamsBadgeAsync(ann)).Should().Be(0);
        (await FollowedUnreadAsync(ann)).Should().Be(0);

        // The Teams badge (T-092): a channel with an unread personal or tag mention counts once; @channel does not count.
        await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{channel}/posts", new
        {
            clientMessageId = Guid.CreateVersion7(), text = "x", html = $"""<p><span data-type="mention" data-id="{cat.Id}">@Cat</span> nữa</p>""",
        }));
        (await TeamsBadgeAsync(cat)).Should().Be(1);
        (await TeamsBadgeAsync(ben)).Should().Be(0);
        async Task<JsonElement> LastVisitedAsync(Person who) => (await StackFixture.DataAsync(await who.Client.GetAsync("/api/v1/teams")))
            .EnumerateArray().Single(item => item.GetProperty("id").GetGuid() == teamId).GetProperty("channels")[0].GetProperty("lastVisitedAt");
        (await LastVisitedAsync(cat)).ValueKind.Should().Be(JsonValueKind.Null);
        var before = DateTimeOffset.UtcNow.AddSeconds(-5);
        await StackFixture.DataAsync(await cat.Client.PostAsync($"/api/v1/activity/channels/{channel}/read", null));
        (await TeamsBadgeAsync(cat)).Should().Be(0);
        // Opening the channel is its visit (T-471): later posts are new to the person; nobody else's visit changes.
        (await LastVisitedAsync(cat)).GetDateTimeOffset().Should().BeAfter(before);
        (await LastVisitedAsync(ben)).ValueKind.Should().Be(JsonValueKind.Null);
        (await FeedAsync(cat, "mentions")).Should().OnlyContain(item => item.GetProperty("read").GetBoolean());

        // The list marks a channel with something from others, and with a mention (T-954); one's own post marks nothing.
        async Task<(bool Unread, bool Mentioned)> MarksAsync(Person who)
        {
            var listed = (await StackFixture.DataAsync(await who.Client.GetAsync("/api/v1/teams")))
                .EnumerateArray().Single(item => item.GetProperty("id").GetGuid() == teamId).GetProperty("channels")[0];
            return (listed.GetProperty("unread").GetBoolean(), listed.GetProperty("mentioned").GetBoolean());
        }

        (await MarksAsync(cat)).Should().Be((false, false), "she has just opened it");
        (await MarksAsync(ben)).Should().Be((true, false), "he joined before the posts and never opened it");
        await StackFixture.DataAsync(await cat.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{channel}/posts",
            new { clientMessageId = Guid.CreateVersion7(), text = "của mình" }));
        (await MarksAsync(cat)).Should().Be((false, false));
        await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{channel}/posts/{post}/replies",
            new { clientMessageId = Guid.CreateVersion7(), text = "trả lời thường" }));
        (await MarksAsync(cat)).Should().Be((true, false), "a reply counts in the posts layout");

        // "Mark all as read" in the Teams list (T-319) reads every channel at once.
        await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{channel}/posts", new
        {
            clientMessageId = Guid.CreateVersion7(), text = "x", html = $"""<p><span data-type="mention" data-id="{cat.Id}">@Cat</span> lần nữa</p>""",
        }));
        (await TeamsBadgeAsync(cat)).Should().Be(1);
        (await MarksAsync(cat)).Should().Be((true, true));
        await StackFixture.DataAsync(await cat.Client.PostAsync("/api/v1/activity/channels/read-all", null));
        (await TeamsBadgeAsync(cat)).Should().Be(0);
        (await MarksAsync(cat)).Should().Be((false, false));
        await StackFixture.DataAsync(await ben.Client.PostAsync("/api/v1/activity/channels/read-all", null));
        (await MarksAsync(ben)).Should().Be((false, false), "a channel never opened is read too");

        // Leaving the team takes its entries away.
        await StackFixture.DataAsync(await ann.Client.DeleteAsync($"/api/v1/teams/{teamId}/members/{cat.Id}"));
        (await FeedAsync(cat)).Should().BeEmpty();
    }

    [Fact]
    public async Task People_invited_to_a_meeting_find_it_in_their_feed()
    {
        var (ann, ben, cat) = await PeopleAsync();
        await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Budget review", startAt = DateTimeOffset.UtcNow.AddDays(1), endAt = DateTimeOffset.UtcNow.AddDays(1).AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = ben.Id, required = true }, new { email = "guest@example.test", required = false } },
        }));
        var entry = (await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/activity"))).EnumerateArray()
            .Single(e => e.GetProperty("kind").GetInt32() == (int)BlueChat.Domain.ActivityKind.MeetingInvite);
        (entry.GetProperty("actorId").GetGuid(), entry.GetProperty("detail").GetString()).Should().Be((ann.Id, "Budget review"));
        (await StackFixture.DataAsync(await cat.Client.GetAsync("/api/v1/activity"))).EnumerateArray()
            .Should().NotContain(e => e.GetProperty("kind").GetInt32() == (int)BlueChat.Domain.ActivityKind.MeetingInvite);
        (await StackFixture.DataAsync(await ann.Client.GetAsync("/api/v1/activity"))).EnumerateArray()
            .Should().NotContain(e => e.GetProperty("kind").GetInt32() == (int)BlueChat.Domain.ActivityKind.MeetingInvite, "not for the organiser");
    }

    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<(Person Ann, Person Ben, Person Cat)> PeopleAsync()
    {
        var tenant = "ac-" + Guid.NewGuid().ToString("N")[..10];
        var people = new List<Person>();
        foreach (var name in new[] { "Ann", "Ben", "Cat" })
        {
            var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)));
            people.Add(new Person(client, (await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid()));
        }

        return (people[0], people[1], people[2]);
    }

    private static async Task<Guid> SendAsync(Person author, Guid chat, string html) =>
        (await StackFixture.DataAsync(await author.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "x", html }))).GetProperty("id").GetGuid();

    private static async Task<List<JsonElement>> FeedAsync(Person person, string filter = "all") =>
        (await StackFixture.DataAsync(await person.Client.GetAsync($"/api/v1/activity?filter={filter}"))).EnumerateArray().ToList();

    private static async Task<int> TeamsBadgeAsync(Person person) =>
        (await StackFixture.DataAsync(await person.Client.GetAsync("/api/v1/activity/teams-badge"))).GetProperty("count").GetInt32();

    private static async Task<int> BadgeAsync(Person person) =>
        (await StackFixture.DataAsync(await person.Client.GetAsync("/api/v1/activity/badge"))).GetProperty("count").GetInt32();
}
