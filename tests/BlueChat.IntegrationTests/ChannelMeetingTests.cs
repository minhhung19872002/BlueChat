using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Calls;
using BlueChat.Infrastructure.Realtime;
using BlueChat.Media;
using BlueChat.TestSupport;
using StackExchange.Redis;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>Meet now in a channel (spec §9.2, T-146, T-142): a post announces it, its readers join from the post.</summary>
[Collection(StackCollection.Name)]
public sealed class ChannelMeetingTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(string tenant, string name)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)), "en");
        return new Person(client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private static async Task RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.Should().Be(status);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
    }

    [Fact]
    public async Task A_meeting_started_in_a_channel_is_announced_by_a_post_and_its_readers_join_the_room_from_it()
    {
        var tenant = "chmeet-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var ben = await PersonAsync(tenant, "Ben");
        var outsider = await PersonAsync(tenant, "Out");
        var cy = await PersonAsync(tenant, "Cy");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-channel");

        var team = await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Team", firstChannelName = "General", memberIds = new[] { ben.Id, cy.Id } }));
        var (teamId, channelId) = (team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
        var channel = $"/api/v1/teams/{teamId}/channels/{channelId}";

        // Cy turned "Meet now start notifications" off (T-706).
        await DataAsync(await cy.Client.PutAsJsonAsync("/api/v1/me/settings", new { meetNowStartNotifications = false }));
        var started = await DataAsync(await ann.Client.PostAsJsonAsync($"{channel}/meet-now", new { title = "Daily sync", video = true }));
        var postId = started.GetProperty("postId").GetGuid();
        ((CallState)started.GetProperty("call").GetProperty("state").GetInt32()).Should().Be(CallState.Active, "the room opens at once");
        // Ben hears that Ann started it; the entry opens its post. Cy and Ann don't.
        async Task<List<JsonElement>> StartedAsync(Person person) => (await DataAsync(await person.Client.GetAsync("/api/v1/activity?filter=all")))
            .EnumerateArray().Where(a => a.GetProperty("kind").GetInt32() == (int)ActivityKind.MeetingStarted).ToList();
        var startedEntry = (await StartedAsync(ben)).Should().ContainSingle().Subject;
        (startedEntry.GetProperty("detail").GetString(), startedEntry.GetProperty("actorName").GetString(), startedEntry.GetProperty("conversationId").GetGuid(),
            startedEntry.GetProperty("channelId").GetGuid())
            .Should().Be(("Daily sync", "Ann", postId, channelId));
        (await StartedAsync(cy)).Should().BeEmpty();
        (await StartedAsync(ann)).Should().BeEmpty();

        // The post shows the meeting and that its room is open.
        var post = (await DataAsync(await ben.Client.GetAsync($"{channel}/posts"))).EnumerateArray().Single(p => p.GetProperty("postId").GetGuid() == postId);
        post.GetProperty("meetingId").GetGuid().Should().Be(started.GetProperty("meetingId").GetGuid());
        post.GetProperty("meetingLive").GetBoolean().Should().BeTrue();
        post.GetProperty("post").GetProperty("bodyText").GetString().Should().Be("Daily sync");
        // The channel list shows the channel has a meeting going on (T-326).
        async Task<bool> ListedLiveAsync() => (await DataAsync(await ben.Client.GetAsync("/api/v1/teams"))).EnumerateArray()
            .Single(t => t.GetProperty("id").GetGuid() == teamId).GetProperty("channels").EnumerateArray()
            .Single(c => c.GetProperty("id").GetGuid() == channelId).GetProperty("meetingLive").GetBoolean();
        (await ListedLiveAsync()).Should().BeTrue();
        // The meeting names its channel: its chat is the post's thread, written through the channel (BUG-120).
        var meeting = await DataAsync(await ann.Client.GetAsync($"/api/v1/meetings/{started.GetProperty("meetingId").GetGuid()}"));
        meeting.GetProperty("teamId").GetGuid().Should().Be(teamId);
        meeting.GetProperty("channelId").GetGuid().Should().Be(channelId);

        // Ben reads the channel: joining from the post lets him into the thread and the room (people in the organisation
        // go straight in by default).
        var callId = started.GetProperty("call").GetProperty("id").GetGuid();
        (await ben.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null)).StatusCode.Should().Be(HttpStatusCode.NotFound, "not before joining from the post");
        var joined = await DataAsync(await ben.Client.PostAsync($"{channel}/posts/{postId}/join-meeting", null));
        joined.GetProperty("title").GetString().Should().Be("Daily sync");
        var ticket = await DataAsync(await ben.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        ((CallRole)ticket.GetProperty("role").GetInt32()).Should().Be(CallRole.Presenter);

        // Someone outside the team learns nothing; a plain post's thread never gets a call through the chat route.
        (await outsider.Client.PostAsync($"{channel}/posts/{postId}/join-meeting", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var plain = await DataAsync(await ben.Client.PostAsJsonAsync($"{channel}/posts", new { clientMessageId = Guid.CreateVersion7(), text = "just a post" }));
        await RefusedAsync(await ben.Client.PostAsJsonAsync($"/api/v1/chats/{plain.GetProperty("postId").GetGuid()}/calls", new { video = false }),
            HttpStatusCode.NotFound, "conversation_not_found");
        await RefusedAsync(await ben.Client.PostAsync($"{channel}/posts/{plain.GetProperty("postId").GetGuid()}/join-meeting", null),
            HttpStatusCode.NotFound, "meeting_not_found");

        // The organiser ends it: the post says the room is closed, joining is refused. Cy reads the channel and never joined:
        // his open channel hears the post changed (BUG-122).
        await using var events = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        var told = new TaskCompletionSource<UserEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        await events.GetSubscriber().SubscribeAsync(ValkeyUserEventPublisher.ChannelFor(cy.Id), (_, value) =>
        {
            var userEvent = JsonSerializer.Deserialize<UserEvent>((byte[])value!, ValkeyUserEventPublisher.Json)!;
            if (userEvent.UserId == cy.Id && userEvent.Type == "channel.activity" && userEvent.Payload.GetProperty("postId").GetGuid() == postId)
            {
                told.TrySetResult(userEvent);
            }
        });
        await DataAsync(await ann.Client.PostAsync($"/api/v1/calls/{callId}/end", null));
        await told.Task.WaitAsync(TimeSpan.FromSeconds(10));
        (await DataAsync(await ben.Client.GetAsync($"{channel}/posts"))).EnumerateArray().Single(p => p.GetProperty("postId").GetGuid() == postId)
            .GetProperty("meetingLive").GetBoolean().Should().BeFalse();
        (await ListedLiveAsync()).Should().BeFalse();
        await RefusedAsync(await ben.Client.PostAsync($"{channel}/posts/{postId}/join-meeting", null), HttpStatusCode.Conflict, "call_ended");
        // Over in Ann's calendar too, and nobody shows her as in a meeting for the rest of the guessed hour (BUG-212).
        async Task<List<JsonElement>> CalendarAsync() => (await DataAsync(await ann.Client.GetAsync(
            $"/api/v1/meetings?from={Uri.EscapeDataString(DateTimeOffset.UtcNow.AddHours(-1).ToString("O"))}&to={Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(2).ToString("O"))}")))
            .EnumerateArray().ToList();
        (await CalendarAsync()).Should().ContainSingle().Which.GetProperty("endAt").GetDateTimeOffset().Should().BeOnOrBefore(DateTimeOffset.UtcNow);

        // T-839: the channel's list leaves the call's own updates out of the post and its reply count; the opened post keeps them.
        static IEnumerable<int> Kinds(JsonElement post) => post.GetProperty("replies").EnumerateArray().Select(r => r.GetProperty("kind").GetInt32());
        var listed = (await DataAsync(await ben.Client.GetAsync($"{channel}/posts"))).EnumerateArray().Single(p => p.GetProperty("postId").GetGuid() == postId);
        Kinds(listed).Should().NotContain(kind => kind != (int)MessageKind.Text);
        listed.GetProperty("replyCount").GetInt32().Should().Be(0);
        Kinds(await DataAsync(await ben.Client.GetAsync($"{channel}/posts/{postId}"))).Should().Contain(kind => kind != (int)MessageKind.Text);

        // The team is deleted: its meetings leave the calendar with it (BUG-212).
        (await ann.Client.DeleteAsync($"/api/v1/teams/{teamId}")).IsSuccessStatusCode.Should().BeTrue();
        (await CalendarAsync()).Should().BeEmpty();
    }
    [Fact]
    public async Task A_meeting_scheduled_into_a_channel_posts_there_and_opens_its_room_when_someone_joins_from_the_post()
    {
        var tenant = "chsched-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var ben = await PersonAsync(tenant, "Ben");
        var guest = await PersonAsync(tenant, "Guest");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-channel");

        var team = await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Team", firstChannelName = "General", memberIds = new[] { ben.Id } }));
        var (teamId, channelId) = (team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
        var channel = $"/api/v1/teams/{teamId}/channels/{channelId}";

        // Scheduled for tomorrow into General, with someone outside the team invited too.
        var created = await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Planning", startAt = DateTimeOffset.UtcNow.AddDays(1), endAt = DateTimeOffset.UtcNow.AddDays(1).AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = guest.Id, required = true } }, teamId, channelId,
        }));
        var meeting = created.GetProperty("meeting");
        var postId = meeting.GetProperty("conversationId").GetGuid();
        meeting.GetProperty("channelId").GetGuid().Should().Be(channelId, "its chat is the post's thread (BUG-120)");
        meeting.GetProperty("teamId").GetGuid().Should().Be(teamId);
        var post = (await DataAsync(await ben.Client.GetAsync($"{channel}/posts"))).EnumerateArray().Single(p => p.GetProperty("postId").GetGuid() == postId);
        post.GetProperty("meetingId").GetGuid().Should().Be(meeting.GetProperty("id").GetGuid());
        post.GetProperty("meetingLive").GetBoolean().Should().BeFalse("nobody has joined yet");

        // Ben reads the channel and joins from the post: the room opens; the invitee from outside the team joins it too. Ann's open channel
        // hears that there is a room to join now (BUG-376).
        await using var events = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        var told = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await events.GetSubscriber().SubscribeAsync(ValkeyUserEventPublisher.ChannelFor(ann.Id), (_, value) =>
        {
            var userEvent = JsonSerializer.Deserialize<UserEvent>((byte[])value!, ValkeyUserEventPublisher.Json)!;
            if (userEvent.UserId == ann.Id && userEvent.Type == "channel.activity" && userEvent.Payload.GetProperty("postId").GetGuid() == postId)
            {
                told.TrySetResult();
            }
        });
        var joined = await DataAsync(await ben.Client.PostAsync($"{channel}/posts/{postId}/join-meeting", null));
        var callId = joined.GetProperty("call").GetProperty("id").GetGuid();
        ((CallState)joined.GetProperty("call").GetProperty("state").GetInt32()).Should().Be(CallState.Active);
        await told.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await DataAsync(await ben.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        (await guest.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null)).StatusCode.Should().Be(HttpStatusCode.OK, "invited people are in the meeting's chat");

        // Private channels cannot hold meetings; half a channel is refused.
        var priv = await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels", new { name = "Secret", type = (int)ChannelType.Private }));
        await RefusedAsync(await ann.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Hidden", startAt = DateTimeOffset.UtcNow.AddDays(1), endAt = DateTimeOffset.UtcNow.AddDays(1).AddHours(1), timeZone = "UTC",
            invitees = Array.Empty<object>(), teamId, channelId = priv.GetProperty("id").GetGuid(),
        }), HttpStatusCode.BadRequest, "channel_meeting_private");
        (await ann.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Half", startAt = DateTimeOffset.UtcNow.AddDays(1), endAt = DateTimeOffset.UtcNow.AddDays(1).AddHours(1), timeZone = "UTC",
            invitees = Array.Empty<object>(), teamId,
        })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // The channel calendar (T-547): the channel's meetings for its readers, none of anywhere else; not someone outside the team, not a
        // private channel, not more than 62 days.
        var range = $"from={Uri.EscapeDataString(DateTimeOffset.UtcNow.ToString("O"))}&to={Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(7).ToString("O"))}";
        await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Elsewhere", startAt = DateTimeOffset.UtcNow.AddDays(2), endAt = DateTimeOffset.UtcNow.AddDays(2).AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = ben.Id, required = true } },
        }));
        var calendar = await DataAsync(await ben.Client.GetAsync($"{channel}/meetings?{range}"));
        calendar.EnumerateArray().Select(m => m.GetProperty("title").GetString()).Should().Equal("Planning");
        // Ben puts it in his own calendar (T-548); the guest outside the channel cannot.
        var mine = $"/api/v1/meetings?{range}";
        (await DataAsync(await ben.Client.GetAsync(mine))).EnumerateArray().Any(m => m.GetProperty("title").GetString() == "Planning").Should().BeFalse();
        var meetingId = meeting.GetProperty("id").GetGuid();
        await DataAsync(await ben.Client.PostAsync($"/api/v1/meetings/{meetingId}/add-to-calendar", null));
        (await DataAsync(await ben.Client.GetAsync(mine))).EnumerateArray().Any(m => m.GetProperty("title").GetString() == "Planning").Should().BeTrue();
        await DataAsync(await ben.Client.PostAsync($"/api/v1/meetings/{meetingId}/add-to-calendar", null));
        (await DataAsync(await ben.Client.GetAsync(mine))).EnumerateArray().Count(m => m.GetProperty("title").GetString() == "Planning").Should().Be(1);
        var outsider = await PersonAsync(tenant, "Outsider");
        (await outsider.Client.PostAsync($"/api/v1/meetings/{meetingId}/add-to-calendar", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await guest.Client.GetAsync($"{channel}/meetings?{range}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        await RefusedAsync(await ann.Client.GetAsync($"/api/v1/teams/{teamId}/channels/{priv.GetProperty("id").GetGuid()}/meetings?{range}"),
            HttpStatusCode.NotFound, "channel_calendar_unavailable");
        (await ben.Client.GetAsync($"{channel}/meetings?from={Uri.EscapeDataString(DateTimeOffset.UtcNow.ToString("O"))}&to={Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(90).ToString("O"))}"))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    /// <summary>T-1030: "Meet now" from a post's replies: the room opens in that post, a second person joins it, and it can be opened again once over.</summary>
    [Fact]
    public async Task A_meeting_started_from_a_posts_replies_keeps_to_that_post()
    {
        var tenant = "chrep-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var ben = await PersonAsync(tenant, "Ben");
        var outsider = await PersonAsync(tenant, "Out");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-reply");
        var team = await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Team", firstChannelName = "General", memberIds = new[] { ben.Id } }));
        var channel = $"/api/v1/teams/{team.GetProperty("id").GetGuid()}/channels/{team.GetProperty("channels")[0].GetProperty("id").GetGuid()}";
        async Task<Guid> PostAsync(bool limited) => (await DataAsync(await ann.Client.PostAsJsonAsync($"{channel}/posts",
            new { clientMessageId = Guid.NewGuid(), subject = "Budget", text = "What about it?", repliesLimited = limited }))).GetProperty("postId").GetGuid();
        var post = await PostAsync(limited: false);
        async Task<JsonElement> ShownAsync() => (await DataAsync(await ann.Client.GetAsync($"{channel}/posts"))).EnumerateArray().Single(p => p.GetProperty("postId").GetGuid() == post);

        // Two at once make one meeting with one room.
        var both = await Task.WhenAll(ben.Client.PostAsync($"{channel}/posts/{post}/meet-now", null), ann.Client.PostAsync($"{channel}/posts/{post}/meet-now", null));
        var (first, second) = (await DataAsync(both[0]), await DataAsync(both[1]));
        first.GetProperty("title").GetString().Should().Be("Budget");
        first.GetProperty("postId").GetGuid().Should().Be(post);
        second.GetProperty("meetingId").GetGuid().Should().Be(first.GetProperty("meetingId").GetGuid());
        var call = first.GetProperty("call").GetProperty("id").GetGuid();
        second.GetProperty("call").GetProperty("id").GetGuid().Should().Be(call);
        (await ShownAsync()).GetProperty("meetingLive").GetBoolean().Should().BeTrue();
        (await DataAsync(await ann.Client.GetAsync($"{channel}/posts"))).GetArrayLength().Should().Be(1, "no post of its own");

        // Over, then opened again in the same post.
        var organiser = (await DataAsync(await ann.Client.GetAsync($"/api/v1/meetings/{first.GetProperty("meetingId").GetGuid()}"))).GetProperty("organizerId").GetGuid();
        await DataAsync(await (organiser == ann.Id ? ann : ben).Client.PostAsync($"/api/v1/calls/{call}/end", null));
        (await ShownAsync()).GetProperty("meetingLive").GetBoolean().Should().BeFalse();
        var again = await DataAsync(await ben.Client.PostAsync($"{channel}/posts/{post}/meet-now", null));
        again.GetProperty("meetingId").GetGuid().Should().Be(first.GetProperty("meetingId").GetGuid());
        again.GetProperty("call").GetProperty("id").GetGuid().Should().NotBe(call);
        (await ShownAsync()).GetProperty("meetingLive").GetBoolean().Should().BeTrue();

        await RefusedAsync(await outsider.Client.PostAsync($"{channel}/posts/{post}/meet-now", null), HttpStatusCode.NotFound, "team_not_found");
        await RefusedAsync(await ben.Client.PostAsync($"{channel}/posts/{await PostAsync(limited: true)}/meet-now", null), HttpStatusCode.Forbidden, "post_replies_limited");
    }

    /// <summary>T-1027, "Send personal invites": everyone who reads the channel, besides those invited by name; only for a channel, and only one of mine.</summary>
    [Fact]
    public async Task A_channel_meeting_can_invite_everyone_in_the_channel_in_person()
    {
        var tenant = "chinv-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var ben = await PersonAsync(tenant, "Ben");
        var cy = await PersonAsync(tenant, "Cy");
        var outsider = await PersonAsync(tenant, "Out");
        var team = await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Team", firstChannelName = "General", memberIds = new[] { ben.Id, cy.Id } }));
        var (teamId, channelId) = (team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
        var start = DateTimeOffset.UtcNow.AddDays(1);
        object Body(bool invite, object[] invitees, bool inChannel = true) => new
        {
            title = "Review", startAt = start, endAt = start.AddHours(1), timeZone = "UTC", invitees, inviteChannel = invite,
            teamId = inChannel ? teamId : (Guid?)null, channelId = inChannel ? channelId : (Guid?)null,
        };
        static List<(Guid?, bool)> Invited(JsonElement created) => [.. created.GetProperty("meeting").GetProperty("invitees").EnumerateArray()
            .Select(i => ((Guid?)i.GetProperty("userId").GetGuid(), i.GetProperty("required").GetBoolean()))];

        Invited(await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/meetings", Body(false, [])))).Should().BeEmpty();
        var made = await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/meetings", Body(true, [new { userId = ben.Id, required = true }, new { userId = outsider.Id, required = false }])));
        Invited(made).Should().BeEquivalentTo(new (Guid?, bool)[] { (ben.Id, true), (cy.Id, false), (outsider.Id, false) });

        // On Cy's own calendar, waiting for an answer.
        var span = $"from={Uri.EscapeDataString(start.AddHours(-1).ToString("O"))}&to={Uri.EscapeDataString(start.AddHours(2).ToString("O"))}";
        (await DataAsync(await cy.Client.GetAsync($"/api/v1/meetings?{span}"))).EnumerateArray().Should().ContainSingle()
            .Which.GetProperty("id").GetGuid().Should().Be(made.GetProperty("meeting").GetProperty("id").GetGuid());

        await RefusedAsync(await ann.Client.PostAsJsonAsync("/api/v1/meetings", Body(true, [], inChannel: false)), HttpStatusCode.BadRequest, "validation_failed");
        (await outsider.Client.PostAsJsonAsync("/api/v1/meetings", Body(true, []))).IsSuccessStatusCode.Should().BeFalse("the channel is not one the outsider reads");
    }

    [Fact]
    public async Task A_delegate_schedules_a_channel_meeting_for_the_calendars_owner()
    {
        // T-833 (Message Center MC1509796): "delegates will also be able to schedule channel meetings on behalf of others".
        var tenant = "chdeleg-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var ben = await PersonAsync(tenant, "Ben");
        var cy = await PersonAsync(tenant, "Cy");
        var settings = (await DataAsync(await ann.Client.GetAsync("/api/v1/me/settings"))).Deserialize<Dictionary<string, object?>>()!;
        settings["calendarShares"] = new Dictionary<string, string> { [ben.Id.ToString()] = "delegate" };
        await DataAsync(await ann.Client.PutAsJsonAsync("/api/v1/me/settings", settings));
        var team = await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Team", firstChannelName = "General", memberIds = new[] { ben.Id } }));
        var (teamId, channelId) = (team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
        object Body(Guid team, Guid channel) => new
        {
            title = "Weekly", startAt = DateTimeOffset.UtcNow.AddDays(2), endAt = DateTimeOffset.UtcNow.AddDays(2).AddHours(1), timeZone = "UTC",
            invitees = Array.Empty<object>(), teamId = team, channelId = channel,
        };

        var meeting = (await DataAsync(await ben.Client.PostAsJsonAsync($"/api/v1/calendars/{ann.Id}/meetings", Body(teamId, channelId)))).GetProperty("meeting");
        meeting.GetProperty("organizerId").GetGuid().Should().Be(ann.Id);
        meeting.GetProperty("channelId").GetGuid().Should().Be(channelId);
        (await DataAsync(await ben.Client.GetAsync($"/api/v1/teams/{teamId}/channels/{channelId}/posts"))).EnumerateArray()
            .Should().Contain(p => p.GetProperty("postId").GetGuid() == meeting.GetProperty("conversationId").GetGuid());

        // A channel the owner is not in is refused, though the delegate is in it.
        var other = await DataAsync(await ben.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Ben's", firstChannelName = "General", memberIds = new[] { cy.Id } }));
        (await ben.Client.PostAsJsonAsync($"/api/v1/calendars/{ann.Id}/meetings",
            Body(other.GetProperty("id").GetGuid(), other.GetProperty("channels")[0].GetProperty("id").GetGuid()))).IsSuccessStatusCode.Should().BeFalse();
    }

    [Fact]
    public async Task A_policy_that_blocks_channel_recording_downloads_lets_only_the_channels_owners_save_them()
    {
        // T-669 "ChannelRecordingDownload": "Block" — "channel members will have read access without the ability to download."
        var tenant = "chrec-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var ben = await PersonAsync(tenant, "Ben");
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] }), "en");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-chrec");
        var team = await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Team", firstChannelName = "General", memberIds = new[] { ben.Id } }));
        var channel = $"/api/v1/teams/{team.GetProperty("id").GetGuid()}/channels/{team.GetProperty("channels")[0].GetProperty("id").GetGuid()}";
        var started = await DataAsync(await ann.Client.PostAsJsonAsync($"{channel}/meet-now", new { title = "Sync", video = false }));
        var postId = started.GetProperty("postId").GetGuid();
        await DataAsync(await ben.Client.PostAsync($"{channel}/posts/{postId}/join-meeting", null));
        var tenantId = (await DataAsync(await ann.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var recording = new Recording
        {
            CallId = started.GetProperty("call").GetProperty("id").GetGuid(), ConversationId = postId, StartedBy = ann.Id, RecorderId = "rec-0",
            Status = RecordingStatus.Ready, EndedAt = DateTimeOffset.UtcNow, DurationMs = 1000,
            Manifest = """{"version":1,"durationMs":1000,"streams":[{"id":"a","kind":"audio","file":"audio-a.webm","startMs":0,"durationMs":1000}]}""",
        };
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            db.Recordings.Add(recording);
            await db.SaveChangesAsync();
        }

        await new BlueChat.Infrastructure.Storage.S3ObjectStore(new HttpClient(), stack.Garage.Options, TimeProvider.System).PutAsync(GarageFixture.RecordingsBucket,
            BlueChat.Media.Recording.RecorderProtocol.ObjectKey(tenantId, recording.Id, "audio-a.webm"), new byte[] { 1, 2, 3 }, "video/webm", CancellationToken.None);
        var info = $"/api/v1/recordings/{recording.Id}";
        var save = $"{info}/files/audio-a.webm?download=true";

        // Allowed by default: the members save it too, as a file.
        (await DataAsync(await ben.Client.GetAsync(info))).GetProperty("downloadable").GetBoolean().Should().BeTrue();
        using (var saved = await ben.Client.GetAsync(save))
        {
            saved.StatusCode.Should().Be(HttpStatusCode.OK);
            saved.Content.Headers.ContentDisposition!.DispositionType.Should().Be("attachment");
        }

        await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.Meeting, name = "Global",
            settings = new { channelRecordingDownload = "Block" } }));
        (await DataAsync(await ben.Client.GetAsync(info))).GetProperty("downloadable").GetBoolean().Should().BeFalse();
        await RefusedAsync(await ben.Client.GetAsync(save), HttpStatusCode.Forbidden, "recording_download_blocked");
        // Watching still works.
        (await (await ben.Client.GetAsync($"{info}/files/audio-a.webm")).Content.ReadAsByteArrayAsync()).Should().Equal(1, 2, 3);
        // The team's owner keeps full rights.
        (await DataAsync(await ann.Client.GetAsync(info))).GetProperty("downloadable").GetBoolean().Should().BeTrue();
        (await ann.Client.GetAsync(save)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Everyone_in_the_channel_watches_its_meetings_recordings_and_finds_them_in_the_Files_tab()
    {
        // T-890: who can view a channel meeting's recording, "Team"; it is "on the Files tab for the channel".
        var tenant = "chrl-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var cy = await PersonAsync(tenant, "Cy");
        var outsider = await PersonAsync(tenant, "Out");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-chrl");
        var team = await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Team", firstChannelName = "General", memberIds = new[] { cy.Id } }));
        var (teamId, channelId) = (team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
        var channel = $"/api/v1/teams/{teamId}/channels/{channelId}";
        var started = await DataAsync(await ann.Client.PostAsJsonAsync($"{channel}/meet-now", new { title = "Sync", video = false }));
        var postId = started.GetProperty("postId").GetGuid();
        var tenantId = (await DataAsync(await ann.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var recording = new Recording
        {
            CallId = started.GetProperty("call").GetProperty("id").GetGuid(), ConversationId = postId, StartedBy = ann.Id, RecorderId = "rec-0",
            Status = RecordingStatus.Ready, EndedAt = DateTimeOffset.UtcNow, DurationMs = 1000,
            Manifest = """{"version":1,"durationMs":1000,"streams":[]}""",
        };
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            db.Recordings.Add(recording);
            await db.SaveChangesAsync();
        }

        // Cy never joined the meeting: a reader of the channel all the same.
        (await DataAsync(await cy.Client.GetAsync($"/api/v1/recordings/{recording.Id}"))).GetProperty("id").GetGuid().Should().Be(recording.Id);
        var listed = await DataAsync(await cy.Client.GetAsync($"{channel}/recordings"));
        listed.EnumerateArray().Select(r => r.GetProperty("id").GetGuid()).Should().Equal(recording.Id);
        listed[0].GetProperty("startedByName").GetString().Should().Be("Ann");
        // Outside the team: neither.
        (await outsider.Client.GetAsync($"/api/v1/recordings/{recording.Id}")).IsSuccessStatusCode.Should().BeFalse();
        (await outsider.Client.GetAsync($"{channel}/recordings")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_channel_meeting_that_keeps_its_chat_is_not_forwarded_from()
    {
        // T-980: the meeting's own option (T-148) holds for its post in the channel too; other posts there still go.
        var tenant = "chmeet-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var ben = await PersonAsync(tenant, "Ben");
        var team = await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Team", firstChannelName = "General", memberIds = new[] { ben.Id } }));
        var (teamId, channelId) = (team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
        var meeting = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Board", startAt = DateTimeOffset.UtcNow.AddHours(1), endAt = DateTimeOffset.UtcNow.AddHours(2), timeZone = "UTC", teamId, channelId,
        }))).GetProperty("meeting");
        await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{channelId}/posts",
            new { clientMessageId = Guid.CreateVersion7(), subject = (string?)null, text = "Lunch" }));
        var options = System.Text.Json.Nodes.JsonNode.Parse((await DataAsync(await ann.Client.GetAsync($"/api/v1/meetings/{meeting.GetProperty("id").GetGuid()}/options"))).GetRawText())!;
        options["allowForwarding"] = false;
        await DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting.GetProperty("id").GetGuid()}/options", options));

        var posts = (await DataAsync(await ben.Client.GetAsync($"/api/v1/teams/{teamId}/channels/{channelId}/posts"))).EnumerateArray().ToList();
        var held = posts.Single(post => post.GetProperty("meetingId").ValueKind != JsonValueKind.Null);
        var open = posts.Single(post => post.GetProperty("meetingId").ValueKind == JsonValueKind.Null);
        (held.GetProperty("forwardingOff").GetBoolean(), open.GetProperty("forwardingOff").GetBoolean()).Should().Be((true, false));
        var self = (await DataAsync(await ben.Client.PostAsync("/api/v1/chats/self", null))).GetProperty("id").GetGuid();
        async Task<HttpResponseMessage> ForwardAsync(JsonElement post) => await ben.Client.PostAsJsonAsync($"/api/v1/chats/{self}/messages", new
        {
            clientMessageId = Guid.CreateVersion7(), text = "",
            forward = new[] { new { conversationId = post.GetProperty("postId").GetGuid(), messageId = post.GetProperty("post").GetProperty("id").GetGuid() } },
        });
        await RefusedAsync(await ForwardAsync(held), HttpStatusCode.Forbidden, "meeting_forwarding_off");
        await DataAsync(await ForwardAsync(open));
    }
}
