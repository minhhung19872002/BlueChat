using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Realtime;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace BlueChat.IntegrationTests;

/// <summary>"Follow all new posts" of a channel (T-981, docs/00 D143): followed without a row per member and without activity entries.</summary>
[Collection(StackCollection.Name)]
public sealed class FollowNewPostsTests(StackFixture stack)
{
    [Fact]
    public async Task New_posts_of_the_channel_are_followed_from_then_on_without_activity_entries()
    {
        var (ann, ben, cat, team, general) = await SetupAsync();
        var channel = Path(team, general);
        var before = await PostAsync(ann, channel, "trước khi bật");
        var on = await SetAsync(ben, channel, new { followNewPosts = true });
        on.GetProperty("followNewPosts").GetBoolean().Should().BeTrue();
        on.GetProperty("newPosts").GetBoolean().Should().BeFalse("nothing else changes");
        (await FollowedAsync(ben)).Should().BeEmpty("only posts from then on");

        // The new post is followed; the reply shows as unread, with no activity entry, no push and no row per member.
        var post = await PostAsync(ann, channel, "bài mới");
        await ReplyAsync(ann, channel, before, "bài cũ");
        await ReplyAsync(cat, channel, post, "một");
        await ReplyAsync(ann, channel, post, "hai");
        var listed = (await FollowedAsync(ben)).Should().ContainSingle().Subject;
        Id(listed).Should().Be(post);
        Unread(listed).Should().Be(2);
        listed.GetProperty("byChannel").GetBoolean().Should().BeTrue();
        listed.GetProperty("hasReplies").GetBoolean().Should().BeTrue();
        (await FollowingAsync(ben, channel, post)).Should().BeTrue();
        (await FollowingAsync(ben, channel, before)).Should().BeFalse();
        (await BadgeAsync(ben)).Should().Be(1, "the Teams badge counts what the list shows as unread");
        (await FeedAsync(ben)).Should().BeEmpty();
        await DbAsync(async db =>
        {
            (await db.PostFollows.IgnoreQueryFilters().CountAsync(row => row.UserId == ben.Id)).Should().Be(0);
            (await db.ActivityItems.IgnoreQueryFilters().CountAsync(row => row.UserId == ben.Id && row.ChannelId == general)).Should().Be(0);
        });
        var discovered = (await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/me/discover"))).EnumerateArray()
            .ToDictionary(Id, item => item.GetProperty("following").GetBoolean());
        discovered[post].Should().BeTrue();
        discovered[before].Should().BeFalse();

        // Nobody else is touched: Cat hears of replies because she replied, and does not follow the channel's next post.
        var next = await PostAsync(ann, channel, "bài nữa");
        (await FollowedAsync(cat)).Select(Id).Should().NotContain(next);

        // Marked read, unread (the newest reply) and read again by opening the channel.
        await MarkAsync(ben, post, "read", HttpStatusCode.OK);
        (await UnreadOfAsync(ben, post)).Should().Be(0);
        (await BadgeAsync(ben)).Should().Be(0);
        await ReplyAsync(cat, channel, post, "ba");
        (await UnreadOfAsync(ben, post)).Should().Be(1);
        await VisitAsync(ben, general);
        (await UnreadOfAsync(ben, post)).Should().Be(0, "a later visit counts over an older mark");
        await MarkAsync(ben, post, "unread", HttpStatusCode.OK);
        (await UnreadOfAsync(ben, post)).Should().Be(1);
        (await BadgeAsync(ben)).Should().Be(1);
        await VisitAsync(ben, general);
        (await BadgeAsync(ben)).Should().Be(0);
        await MarkAsync(ben, before, "read", HttpStatusCode.NotFound);

        // His own reply makes it a follow of his own, as for everyone: from then on replies are in Activity.
        await ReplyAsync(ben, channel, post, "tôi");
        (await FeedAsync(ben)).Should().BeEmpty();
        await ReplyAsync(ann, channel, post, "bốn");
        (await FeedAsync(ben)).Should().ContainSingle().Which.GetProperty("kind").GetInt32().Should().Be((int)ActivityKind.ThreadReply);
        (await UnreadOfAsync(ben, post)).Should().Be(1);
        (await BadgeAsync(ben)).Should().Be(1, "counted once");
    }

    [Fact]
    public async Task Unfollowing_a_post_wins_and_turning_it_off_or_muting_ends_it()
    {
        var (ann, ben, _, team, general) = await SetupAsync();
        var channel = Path(team, general);
        await SetAsync(ben, channel, new { followNewPosts = true });
        var first = await PostAsync(ann, channel, "một");
        var second = await PostAsync(ann, channel, "hai");
        await StackFixture.DataAsync(await ben.Client.DeleteAsync($"{channel}/posts/{first}/follow"));
        await ReplyAsync(ann, channel, first, "trả lời");
        (await FollowedAsync(ben)).Select(Id).Should().Equal(second);
        (await FollowingAsync(ben, channel, first)).Should().BeFalse();
        (await BadgeAsync(ben)).Should().Be(0);

        // Asked again while on: still from the first moment. Muted: nothing from the channel; unmuted: back.
        await SetAsync(ben, channel, new { followNewPosts = true });
        (await FollowedAsync(ben)).Select(Id).Should().Equal(second);
        (await SetAsync(ben, channel, new { muted = true })).GetProperty("followNewPosts").GetBoolean().Should().BeTrue("kept for when it is unmuted");
        (await FollowedAsync(ben)).Should().BeEmpty();
        (await SetAsync(ben, channel, new { muted = false })).GetProperty("followNewPosts").GetBoolean().Should().BeTrue();
        (await FollowedAsync(ben)).Select(Id).Should().Equal(second);

        // Followed by hand stays when the setting goes; the rest leaves, and turning it on again starts from then.
        var third = await PostAsync(ann, channel, "ba");
        await StackFixture.DataAsync(await ben.Client.PutAsync($"{channel}/posts/{third}/follow", null));
        (await FollowedAsync(ben)).Select(Id).Should().Equal(third, second);
        (await SetAsync(ben, channel, new { followNewPosts = false })).GetProperty("followNewPosts").GetBoolean().Should().BeFalse();
        await PostAsync(ann, channel, "bốn");
        (await FollowedAsync(ben)).Select(Id).Should().Equal(third);
        await SetAsync(ben, channel, new { followNewPosts = true });
        (await FollowedAsync(ben)).Select(Id).Should().Equal(third);

        // A deleted post leaves the view.
        var fifth = await PostAsync(ann, channel, "năm");
        (await FollowedAsync(ben)).Select(Id).Should().Equal(fifth, third);
        await ReplyAsync(ann, channel, fifth, "sáu");
        (await BadgeAsync(ben)).Should().Be(1);
        await DbAsync(db => db.Messages.IgnoreQueryFilters().Where(message => message.ConversationId == fifth && message.Sequence == 1)
            .ExecuteUpdateAsync(set => set.SetProperty(message => message.DeletedAt, DateTimeOffset.UtcNow)));
        (await FollowedAsync(ben)).Select(Id).Should().Equal(third);
        (await BadgeAsync(ben)).Should().Be(0);
    }

    [Fact]
    public async Task Losing_a_private_channel_hides_its_posts()
    {
        var (ann, ben, _, team, _) = await SetupAsync();
        var secret = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels",
            new { name = "Kín", type = (int)ChannelType.Private, memberIds = new[] { ben.Id } }))).GetProperty("id").GetGuid();
        var channel = Path(team, secret);
        await SetAsync(ben, channel, new { followNewPosts = true });
        var post = await PostAsync(ann, channel, "kín");
        await ReplyAsync(ann, channel, post, "trả lời");
        (await FollowedAsync(ben)).Select(Id).Should().Equal(post);
        (await BadgeAsync(ben)).Should().Be(1);

        await StackFixture.DataAsync(await ann.Client.DeleteAsync($"{channel}/members/{ben.Id}"));
        await ReplyAsync(ann, channel, post, "sau khi Ben rời");
        (await FollowedAsync(ben)).Should().BeEmpty();
        (await BadgeAsync(ben)).Should().Be(0);
        await MarkAsync(ben, post, "unread", HttpStatusCode.NotFound);
    }

    /// <summary>Forwarding (T-980) goes by who reads the channel now: following through the channel neither gives nor takes the right. And a
    /// post that only carries a forwarded message has no words of its own, so the list shows the copy's.</summary>
    [Fact]
    public async Task Followed_posts_are_forwarded_while_the_channel_is_readable_and_a_forwarded_one_shows_what_it_carries()
    {
        var (ann, ben, _, team, general) = await SetupAsync();
        var secret = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels",
            new { name = "Kín", type = (int)ChannelType.Private, memberIds = new[] { ben.Id } }))).GetProperty("id").GetGuid();
        await SetAsync(ben, Path(team, secret), new { followNewPosts = true });
        await SetAsync(ben, Path(team, general), new { followNewPosts = true });
        var post = await PostAsync(ann, Path(team, secret), "số liệu quý");
        (await FollowedAsync(ben)).Select(Id).Should().Equal(post);
        var message = (await StackFixture.DataAsync(await ben.Client.GetAsync($"{Path(team, secret)}/posts/{post}"))).GetProperty("post").GetProperty("id").GetGuid();
        async Task<HttpResponseMessage> ForwardAsync() => await ben.Client.PostAsJsonAsync($"{Path(team, general)}/posts",
            new { clientMessageId = Guid.CreateVersion7(), text = "", forward = new[] { new { conversationId = post, messageId = message } } });
        var forwarded = Id(await StackFixture.DataAsync(await ForwardAsync()));
        (await FollowedAsync(ben)).Single(item => Id(item) == forwarded).GetProperty("text").GetString().Should().Be("số liệu quý");

        await StackFixture.DataAsync(await ann.Client.DeleteAsync($"{Path(team, secret)}/members/{ben.Id}"));
        var refused = await ForwardAsync();
        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("forward_source_invalid");
    }

    /// <summary>The followed list has no activity entry to refresh it, so the channel's own notice says whom it concerns; and the marks go
    /// with the organisation.</summary>
    [Fact]
    public async Task Only_those_with_the_setting_are_told_to_look_again_and_the_marks_are_purged_with_the_tenant()
    {
        var (ann, ben, cat, team, general) = await SetupAsync();
        var channel = Path(team, general);
        await SetAsync(ben, channel, new { followNewPosts = true });
        var post = await PostAsync(ann, channel, "bài");
        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        var told = new Dictionary<Guid, TaskCompletionSource<bool>> { [ben.Id] = new(TaskCreationOptions.RunContinuationsAsynchronously), [cat.Id] = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        foreach (var person in told.Keys)
        {
            await valkey.GetSubscriber().SubscribeAsync(ValkeyUserEventPublisher.ChannelFor(person), (_, value) =>
            {
                var heard = JsonSerializer.Deserialize<UserEvent>((byte[])value!, ValkeyUserEventPublisher.Json)!;
                if (heard.UserId == person && heard.Type == "channel.activity" && heard.Payload.GetProperty("postId").GetGuid() == post)
                {
                    told[person].TrySetResult(heard.Payload.TryGetProperty("followed", out var followed) && followed.GetBoolean());
                }
            });
        }

        await ReplyAsync(ann, channel, post, "trả lời");
        (await told[ben.Id].Task.WaitAsync(TimeSpan.FromSeconds(10))).Should().BeTrue();
        (await told[cat.Id].Task.WaitAsync(TimeSpan.FromSeconds(10))).Should().BeFalse();

        await MarkAsync(ben, post, "read", HttpStatusCode.OK);
        var tenant = Guid.Empty;
        await DbAsync(async db =>
        {
            tenant = (await db.PostReadMarks.IgnoreQueryFilters().SingleAsync(mark => mark.UserId == ben.Id && mark.PostId == post)).TenantId;
            await db.Tenants.IgnoreQueryFilters().Where(item => item.Id == tenant).ExecuteUpdateAsync(set => set.SetProperty(item => item.Status, TenantStatus.Deleting));
        });
        await using (var scope = stack.Api.Services.CreateAsyncScope())
        {
            while (await scope.ServiceProvider.GetRequiredService<TenantPurge>().PurgeNextAsync(CancellationToken.None))
            {
            }
        }

        await DbAsync(async db => (await db.PostReadMarks.IgnoreQueryFilters().CountAsync(mark => mark.TenantId == tenant)
            + await db.ChannelPreferences.IgnoreQueryFilters().CountAsync(item => item.TenantId == tenant)).Should().Be(0));
    }

    private sealed record Person(HttpClient Client, Guid Id);

    private static string Path(Guid team, Guid channel) => $"/api/v1/teams/{team}/channels/{channel}";

    private static Guid Id(JsonElement post) => post.GetProperty("postId").GetGuid();

    private static int Unread(JsonElement post) => post.GetProperty("unread").GetInt32();

    private static async Task<JsonElement> SetAsync(Person person, string channel, object change) =>
        (await StackFixture.DataAsync(await person.Client.PutAsJsonAsync($"{channel}/preference", change))).GetProperty("notifications");

    private static async Task<Guid> PostAsync(Person author, string channel, string text) =>
        Id(await StackFixture.DataAsync(await author.Client.PostAsJsonAsync($"{channel}/posts", new { clientMessageId = Guid.CreateVersion7(), text })));

    private static async Task ReplyAsync(Person author, string channel, Guid post, string text) =>
        await StackFixture.DataAsync(await author.Client.PostAsJsonAsync($"{channel}/posts/{post}/replies", new { clientMessageId = Guid.CreateVersion7(), text }));

    private static async Task<List<JsonElement>> FollowedAsync(Person person) =>
        (await StackFixture.DataAsync(await person.Client.GetAsync("/api/v1/me/followed-posts"))).EnumerateArray().ToList();

    private static async Task<int> UnreadOfAsync(Person person, Guid post) => Unread((await FollowedAsync(person)).Single(item => Id(item) == post));

    private static async Task<bool> FollowingAsync(Person person, string channel, Guid post) =>
        (await StackFixture.DataAsync(await person.Client.GetAsync($"{channel}/posts/{post}"))).GetProperty("following").GetBoolean();

    private static async Task<int> BadgeAsync(Person person) =>
        (await StackFixture.DataAsync(await person.Client.GetAsync("/api/v1/activity/teams-badge"))).GetProperty("count").GetInt32();

    private static async Task MarkAsync(Person person, Guid post, string how, HttpStatusCode expected) =>
        (await person.Client.PostAsync($"/api/v1/me/followed-posts/{post}/{how}", null)).StatusCode.Should().Be(expected);

    private static async Task VisitAsync(Person person, Guid channel) =>
        await StackFixture.DataAsync(await person.Client.PostAsync($"/api/v1/activity/channels/{channel}/read", null));

    private static async Task<List<JsonElement>> FeedAsync(Person person) =>
        (await StackFixture.DataAsync(await person.Client.GetAsync("/api/v1/activity"))).EnumerateArray()
            .Where(item => item.GetProperty("kind").GetInt32() != (int)ActivityKind.AddedToTeam).ToList();

    private async Task DbAsync(Func<BlueChat.Infrastructure.Persistence.BlueChatDbContext, Task> use)
    {
        var (scope, db) = stack.Db();
        await using (scope)
        {
            await use(db);
        }
    }

    private async Task<(Person Ann, Person Ben, Person Cat, Guid Team, Guid Channel)> SetupAsync()
    {
        var tenant = "fn-" + Guid.NewGuid().ToString("N")[..10];
        var people = new List<Person>();
        foreach (var name in new[] { "Ann", "Ben", "Cat" })
        {
            var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)));
            people.Add(new Person(client, (await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid()));
        }

        var team = await StackFixture.DataAsync(await people[0].Client.PostAsJsonAsync("/api/v1/teams",
            new { name = "Kho", firstChannelName = "Chung", memberIds = people.Skip(1).Select(person => person.Id).ToArray() }));
        return (people[0], people[1], people[2], team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
    }
}
