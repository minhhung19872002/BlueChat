using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Calls;
using BlueChat.Infrastructure.Realtime;
using BlueChat.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>Cross-tenant shared channels (T-073, docs/00 D92; BlueID contract 4.6 direct connect): the channel stays with its host.</summary>
[Collection(StackCollection.Name)]
public sealed class CrossTenantChannelsTests(StackFixture stack)
{
    private static async Task<string?> CodeAsync(HttpResponseMessage r) =>
        (await r.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("code", out var c) ? c.GetString() : null;

    [Fact]
    public async Task Teams_policies_on_both_sides_decide_who_may_be_invited_into_a_shared_channel_of_another_organisation()
    {
        // T-813: "Invite external users to shared channels" (the host owner's) and "Join external shared channels" (the invited person's).
        var north = "pn-" + Guid.NewGuid().ToString("N")[..10];
        var south = "ps-" + Guid.NewGuid().ToString("N")[..10];
        stack.BlueId.ServeTenant(north, "North");
        stack.BlueId.ServeTenant(south, "South");
        var annUser = TestUser.New(north, "Ann") with { Email = $"ann@{north}.test" };
        var benUser = TestUser.New(south, "Ben") with { Email = $"ben@{south}.test" };
        var ann = stack.Client(stack.BlueId.Token(annUser), "en");
        var ben = stack.Client(stack.BlueId.Token(benUser), "en");
        var annMe = await DataAsync(await ann.GetAsync("/api/v1/me"));
        var benMe = await DataAsync(await ben.GetAsync("/api/v1/me"));
        stack.BlueId.PutExternalPerson(benUser.Email!, south, benUser.Subject, "Ben");
        stack.BlueId.SetExternalAccess(north, south, true);
        stack.BlueId.SetDirectConnect(north, south, true);
        stack.Api.Services.GetRequiredService<BlueChat.Infrastructure.Identity.ExternalAccess>().Forget();
        var team = await DataAsync(await ann.PostAsJsonAsync("/api/v1/teams", new { name = "Partners", firstChannelName = "General" }));
        var teamId = team.GetProperty("id").GetGuid();
        var shared = (await DataAsync(await ann.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels", new { name = "Joint", type = (int)ChannelType.Shared })))
            .GetProperty("id").GetGuid();
        var add = $"/api/v1/teams/{teamId}/channels/{shared}/external-members";
        var share = $"/api/v1/teams/{teamId}/channels/{shared}/external-shares";
        async Task<Policy> PolicyAsync(JsonElement me, string settings)
        {
            var (scope, db) = stack.Db(me.GetProperty("tenantId").GetGuid());
            await using (scope)
            {
                var policy = new Policy { Type = PolicyType.Teams, Name = "Shared channels " + Guid.NewGuid().ToString("N")[..6], Settings = settings };
                db.Policies.Add(policy);
                db.PolicyAssignments.Add(new PolicyAssignment { PolicyId = policy.Id, UserId = me.GetProperty("userId").GetGuid(), Type = PolicyType.Teams });
                await db.SaveChangesAsync();
                return policy;
            }
        }

        async Task SetAsync(JsonElement me, Policy policy, string settings)
        {
            var (scope, db) = stack.Db(me.GetProperty("tenantId").GetGuid());
            await using (scope)
            {
                (await db.Policies.FindAsync(policy.Id))!.Settings = settings;
                await db.SaveChangesAsync();
            }
        }

        // Ben's organisation keeps him out of other organisations' shared channels: neither he nor a team he owns is invited.
        var south_ = await PolicyAsync(benMe, """{"allowUserToParticipateInExternalSharedChannel":false}""");
        var refused = await ann.PostAsJsonAsync(add, new { address = benUser.Email });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "external_channel_join_off"));
        refused = await ann.PostAsJsonAsync(share, new { address = benUser.Email });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "external_channel_join_off"));
        await SetAsync(benMe, south_, "{}");

        // Ann's own policy keeps her from inviting people of other organisations.
        var north_ = await PolicyAsync(annMe, """{"allowChannelSharingToExternalUser":false}""");
        refused = await ann.PostAsJsonAsync(add, new { address = benUser.Email });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "policy_denied"));
        refused = await ann.PostAsJsonAsync(share, new { address = benUser.Email });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "policy_denied"));

        // Both allow it: Ben comes in, and stays when Ann's policy turns it off again ("they will continue to have access").
        await SetAsync(annMe, north_, "{}");
        await DataAsync(await ann.PostAsJsonAsync(add, new { address = benUser.Email }));
        await SetAsync(annMe, north_, """{"allowChannelSharingToExternalUser":false}""");
        (await DataAsync(await ann.GetAsync($"/api/v1/teams/{teamId}/channels/{shared}/members"))).EnumerateArray()
            .Count(m => m.GetProperty("external").GetBoolean()).Should().Be(1);
    }

    [Fact]
    public async Task A_person_of_another_organisation_works_in_the_hosts_shared_channel_while_direct_connect_allows_it()
    {
        var north = "dn-" + Guid.NewGuid().ToString("N")[..10];
        var south = "ds-" + Guid.NewGuid().ToString("N")[..10];
        stack.BlueId.ServeTenant(north, "North");
        stack.BlueId.ServeTenant(south, "South");
        var annUser = TestUser.New(north, "Ann") with { Email = $"ann@{north}.test" };
        var benUser = TestUser.New(south, "Ben") with { Email = $"ben@{south}.test" };
        var ann = stack.Client(stack.BlueId.Token(annUser), "en");
        var ben = stack.Client(stack.BlueId.Token(benUser), "en");
        var northId = (await DataAsync(await ann.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        await DataAsync(await ben.GetAsync("/api/v1/me"));
        stack.BlueId.PutExternalPerson(benUser.Email!, south, benUser.Subject, "Ben");

        var team = await DataAsync(await ann.PostAsJsonAsync("/api/v1/teams", new { name = "Partners", firstChannelName = "General" }));
        var teamId = team.GetProperty("id").GetGuid();
        var general = team.GetProperty("channels")[0].GetProperty("id").GetGuid();
        var shared = (await DataAsync(await ann.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels", new { name = "Joint work", type = (int)ChannelType.Shared })))
            .GetProperty("id").GetGuid();

        // Off until both allow direct connect (external access alone is not enough); only shared channels.
        stack.BlueId.SetExternalAccess(north, south, true);
        var refused = await ann.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{shared}/external-members", new { address = benUser.Email });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "external_access_blocked"));
        stack.BlueId.SetDirectConnect(north, south, true);
        stack.Api.Services.GetRequiredService<BlueChat.Infrastructure.Identity.ExternalAccess>().Forget();
        refused = await ann.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{general}/external-members", new { address = benUser.Email });
        refused.StatusCode.Should().BeOneOf(HttpStatusCode.BadRequest, HttpStatusCode.NotFound);

        var members = await DataAsync(await ann.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{shared}/external-members", new { address = benUser.Email }));
        var benThere = members.EnumerateArray().Single(m => m.GetProperty("external").GetBoolean());
        refused = await ann.PutAsJsonAsync($"/api/v1/teams/{teamId}/channels/{shared}/members/{benThere.GetProperty("userId").GetGuid()}", new { role = 0 });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.BadRequest, "external_member_not_owner"));

        // Ben sees the channel among other organisations' channels and works in it as himself, naming the host.
        var listed = (await DataAsync(await ben.GetAsync("/api/v1/external-channels"))).EnumerateArray().Single();
        (listed.GetProperty("hostId").GetGuid(), listed.GetProperty("channelId").GetGuid(), listed.GetProperty("channelName").GetString())
            .Should().Be((northId, shared, "Joint work"));
        var benHost = stack.Client(stack.BlueId.Token(benUser), "en");
        benHost.DefaultRequestHeaders.Add("X-BlueChat-Host", northId.ToString());
        var posts = $"/api/v1/teams/{teamId}/channels/{shared}/posts";
        // Ben hears of the channel's activity at once, in his own organisation, with the host named.
        var benId = (await DataAsync(await ben.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        var heard = new TaskCompletionSource<UserEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        await valkey.GetSubscriber().SubscribeAsync(ValkeyUserEventPublisher.ChannelFor(benId), (_, value) =>
        {
            var userEvent = JsonSerializer.Deserialize<UserEvent>((byte[])value!, ValkeyUserEventPublisher.Json)!;
            if (userEvent.UserId == benId && userEvent.Type == "channel.external.activity") heard.TrySetResult(userEvent);
        });
        var post = await DataAsync(await ann.PostAsJsonAsync(posts, new { clientMessageId = Guid.NewGuid(), text = "Welcome, partners" }));
        var activity = await heard.Task.WaitAsync(TimeSpan.FromSeconds(5));
        activity.TenantId.Should().Be((await DataAsync(await ben.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid());
        (activity.Payload.GetProperty("hostId").GetGuid(), activity.Payload.GetProperty("channelId").GetGuid()).Should().Be((northId, shared));
        var postId = post.GetProperty("postId").GetGuid();
        // T-954: something new there marks the channel in his list until he visits it; what he writes himself does not.
        async Task<bool> UnreadAsync() => (await DataAsync(await ben.GetAsync("/api/v1/external-channels"))).EnumerateArray().Single().GetProperty("unread").GetBoolean();
        listed.GetProperty("unread").GetBoolean().Should().BeFalse();
        (await UnreadAsync()).Should().BeTrue();
        (await benHost.PostAsync($"/api/v1/activity/channels/{shared}/read", null)).EnsureSuccessStatusCode();
        (await UnreadAsync()).Should().BeFalse();
        (await benHost.GetStringAsync(posts)).Should().Contain("Welcome, partners");
        var thanks = await DataAsync(await benHost.PostAsJsonAsync($"{posts}/{postId}/replies", new { clientMessageId = Guid.NewGuid(), text = "Thanks from South" }));
        (await ann.GetStringAsync(posts)).Should().Contain("Thanks from South");
        (await UnreadAsync()).Should().BeFalse();
        // His own there, as the list says: he edits it, and reacts to Ann's post.
        thanks.GetProperty("senderId").GetGuid().Should().Be(listed.GetProperty("meId").GetGuid());
        (await DataAsync(await benHost.PutAsJsonAsync($"{posts}/{postId}/messages/{thanks.GetProperty("id").GetGuid()}", new { text = "Many thanks from South" })))
            .GetProperty("bodyText").GetString().Should().Be("Many thanks from South");
        (await DataAsync(await benHost.PutAsJsonAsync($"{posts}/{postId}/messages/{post.GetProperty("post").GetProperty("id").GetGuid()}/reactions",
            new { emoji = "👍", present = true }))).GetProperty("reactions").GetArrayLength().Should().Be(1);
        // Ann @mentions him: the entry is his in the host organisation; he hears of it at home and reads and clears it there through the host.
        var mentioned = new TaskCompletionSource<UserEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        await valkey.GetSubscriber().SubscribeAsync(ValkeyUserEventPublisher.ChannelFor(benId), (_, value) =>
        {
            var userEvent = JsonSerializer.Deserialize<UserEvent>((byte[])value!, ValkeyUserEventPublisher.Json)!;
            if (userEvent.UserId == benId && userEvent.Type == "activity.external") mentioned.TrySetResult(userEvent);
        });
        var standInId = listed.GetProperty("meId").GetGuid();
        await DataAsync(await ann.PostAsJsonAsync($"{posts}/{postId}/replies", new
        {
            clientMessageId = Guid.NewGuid(), text = "@Ben see the plan",
            html = $"""<p><span data-type="mention" data-id="{standInId}">@Ben</span> see the plan</p>""",
        }));
        var told = await mentioned.Task.WaitAsync(TimeSpan.FromSeconds(5));
        (told.Payload.GetProperty("hostId").GetGuid(), told.Payload.GetProperty("channelId").GetGuid()).Should().Be((northId, shared));
        var feed = (await DataAsync(await benHost.GetAsync("/api/v1/activity"))).EnumerateArray().ToList();
        feed.Should().ContainSingle(item => item.GetProperty("kind").GetInt32() == (int)ActivityKind.Mention && !item.GetProperty("read").GetBoolean());
        (await benHost.PostAsync($"/api/v1/activity/channels/{shared}/read", null)).EnsureSuccessStatusCode();
        (await DataAsync(await benHost.GetAsync("/api/v1/activity?filter=1"))).GetArrayLength().Should().Be(0);
        (await benHost.GetAsync("/api/v1/activity/badge")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await DataAsync(await benHost.GetAsync($"/api/v1/teams/{teamId}/channels/{shared}/members"))).EnumerateArray()
            .Select(m => m.GetProperty("displayName").GetString()).Should().Contain(["Ann", "Ben"]);
        (await benHost.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{shared}/members", new { userIds = Array.Empty<Guid>() })).StatusCode
            .Should().Be(HttpStatusCode.Forbidden);

        // A meeting in the channel: he joins from its post and gets the room's ticket through the host, as himself (his stand-in).
        await MediaNodes.ReportAsync(valkey.GetDatabase(), new MediaNodeInfo("node-across", "wss://node-across.media.test/media/ws", 0, 300,
            DateTimeOffset.UtcNow), new Dictionary<Guid, int>());
        var meeting = await DataAsync(await ann.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{shared}/meet-now", new { title = "Joint sync", video = true }));
        var callId = meeting.GetProperty("call").GetProperty("id").GetGuid();
        (await DataAsync(await benHost.GetAsync(posts))).EnumerateArray()
            .Single(p => p.GetProperty("postId").GetGuid() == meeting.GetProperty("postId").GetGuid()).GetProperty("meetingLive").GetBoolean().Should().BeTrue();
        await DataAsync(await benHost.PostAsync($"{posts}/{meeting.GetProperty("postId").GetGuid()}/join-meeting", null));
        var ticket = await DataAsync(await benHost.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        ticket.GetProperty("participant").GetString().Should().Be(standInId.ToString("N"));
        (await benHost.PostAsync($"/api/v1/calls/{callId}/end", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await benHost.PostAsJsonAsync($"/api/v1/calls/{callId}/participants", new { userId = Guid.NewGuid() })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Nothing else of the host: not its General channel, not its chats, people or teams.
        (await benHost.GetAsync($"/api/v1/teams/{teamId}/channels/{general}/posts")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await benHost.GetAsync("/api/v1/teams")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await benHost.GetAsync("/api/v1/people?q=Ann")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        // Files of the channel: he attaches his own to a reply and opens Ann's — through the host, and only the channel's.
        var (benFile, _) = await FileUploadTests.UploadToChannelAsync(benHost, teamId, shared, "south.txt", "from South"u8.ToArray());
        benFile.Should().NotBeNull();
        await DataAsync(await benHost.PostAsJsonAsync($"{posts}/{postId}/replies", new { clientMessageId = Guid.NewGuid(), text = "our numbers", attachmentIds = new[] { benFile } }));
        (await ann.GetStringAsync($"/api/v1/files/{benFile}/content")).Should().Be("from South");
        var (annFile, _) = await FileUploadTests.UploadToChannelAsync(ann, teamId, shared, "north.txt", "from North"u8.ToArray());
        await DataAsync(await ann.PostAsJsonAsync($"{posts}/{postId}/replies", new { clientMessageId = Guid.NewGuid(), text = "ours", attachmentIds = new[] { annFile } }));
        (await benHost.GetStringAsync($"/api/v1/files/{annFile}/content")).Should().Be("from North");
        (await DataAsync(await benHost.GetAsync($"/api/v1/teams/{teamId}/channels/{shared}/files"))).EnumerateArray()
            .Select(f => f.GetProperty("name").GetString()).Should().Contain(["south.txt", "north.txt"]);
        (await FileUploadTests.UploadToChannelAsync(benHost, teamId, general, "x.txt", "x"u8.ToArray())).File.Should().BeNull();
        (await benHost.DeleteAsync($"/api/v1/files/{benFile}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        using var toChat = new HttpRequestMessage(HttpMethod.Post, "/api/v1/files");
        toChat.Headers.Add("Tus-Resumable", "1.0.0");
        toChat.Headers.Add("Upload-Length", "1");
        toChat.Headers.Add("Upload-Metadata", $"conversationId {Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(postId.ToString()))},filename {Convert.ToBase64String("x.txt"u8.ToArray())}");
        (await CodeAsync(await benHost.SendAsync(toChat))).Should().Be("upload_invalid");
        (await benHost.GetAsync($"/api/v1/teams/{teamId}/channels/{general}/files")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Ann cannot pose as a guest of her own organisation; the stand-in cannot be added by id elsewhere.
        var self = stack.Client(stack.BlueId.Token(annUser), "en");
        self.DefaultRequestHeaders.Add("X-BlueChat-Host", northId.ToString());
        (await self.GetAsync(posts)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var other = (await DataAsync(await ann.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels", new { name = "Second", type = (int)ChannelType.Shared })))
            .GetProperty("id").GetGuid();
        refused = await ann.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{other}/members", new { userIds = new[] { benThere.GetProperty("userId").GetGuid() } });
        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Direct connect turned off: Ben loses the channel at once (the event drops the kept answers).
        stack.BlueId.SetDirectConnect(north, south, false);
        stack.Api.Services.GetRequiredService<BlueChat.Infrastructure.Identity.ExternalAccess>().Forget();
        (await benHost.GetAsync(posts)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await DataAsync(await ben.GetAsync("/api/v1/external-channels"))).GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task A_team_of_another_organisation_joins_through_its_owner_and_its_people_follow_the_team()
    {
        var north = "tn-" + Guid.NewGuid().ToString("N")[..10];
        var south = "ts-" + Guid.NewGuid().ToString("N")[..10];
        stack.BlueId.ServeTenant(north, "North");
        stack.BlueId.ServeTenant(south, "South");
        var annUser = TestUser.New(north, "Ann") with { Email = $"ann@{north}.test" };
        var sueUser = TestUser.New(south, "Sue") with { Email = $"sue@{south}.test" };
        var ann = stack.Client(stack.BlueId.Token(annUser), "en");
        var sue = stack.Client(stack.BlueId.Token(sueUser), "en");
        var tomToken = stack.BlueId.Token(TestUser.New(south, "Tom"));
        var tom = stack.Client(tomToken, "en");
        var val = stack.Client(stack.BlueId.Token(TestUser.New(south, "Val")), "en");
        var northId = (await DataAsync(await ann.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        await DataAsync(await sue.GetAsync("/api/v1/me"));
        var tomId = (await DataAsync(await tom.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        await DataAsync(await val.GetAsync("/api/v1/me"));
        stack.BlueId.PutExternalPerson(sueUser.Email!, south, sueUser.Subject, "Sue");
        stack.BlueId.SetExternalAccess(north, south, true);
        stack.BlueId.SetDirectConnect(north, south, true);
        stack.Api.Services.GetRequiredService<BlueChat.Infrastructure.Identity.ExternalAccess>().Forget();
        HttpClient Host(HttpClient template, string token)
        {
            var client = stack.Client(token, "en");
            client.DefaultRequestHeaders.Add("X-BlueChat-Host", northId.ToString());
            return client;
        }

        // South: Sue owns "Crew", Tom is in it.
        var crew = (await DataAsync(await sue.PostAsJsonAsync("/api/v1/teams", new { name = "Crew", firstChannelName = "General", memberIds = new[] { tomId } })))
            .GetProperty("id").GetGuid();
        var team = await DataAsync(await ann.PostAsJsonAsync("/api/v1/teams", new { name = "Partners", firstChannelName = "General" }));
        var teamId = team.GetProperty("id").GetGuid();
        var shared = (await DataAsync(await ann.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels", new { name = "Joint", type = (int)ChannelType.Shared })))
            .GetProperty("id").GetGuid();
        var shares = $"/api/v1/teams/{teamId}/channels/{shared}/external-shares";

        // Ann invites Sue's team by Sue's address; again is refused while it waits.
        var invited = (await DataAsync(await ann.PostAsJsonAsync(shares, new { address = sueUser.Email }))).EnumerateArray().Single();
        ((ChannelShareStatus)invited.GetProperty("status").GetInt32(), invited.GetProperty("ownerName").GetString(), invited.GetProperty("organisation").GetString())
            .Should().Be((ChannelShareStatus.Invited, "Sue", (await DataAsync(await sue.GetAsync("/api/v1/me"))).GetProperty("tenantName").GetString()));
        (await CodeAsync(await ann.PostAsJsonAsync(shares, new { address = sueUser.Email }))).Should().Be("external_team_already_invited");
        var shareId = invited.GetProperty("id").GetGuid();

        // At home Sue sees the invite; Tom does not. Through the host she accepts with Crew (a team she owns), not with one she does not own.
        var invite = (await DataAsync(await sue.GetAsync("/api/v1/external-channel-invites"))).EnumerateArray().Single();
        (invite.GetProperty("hostId").GetGuid(), invite.GetProperty("channelName").GetString(), invite.GetProperty("invitedByName").GetString())
            .Should().Be((northId, "Joint", "Ann"));
        (await DataAsync(await tom.GetAsync("/api/v1/external-channel-invites"))).GetArrayLength().Should().Be(0);
        var sueHost = Host(sue, stack.BlueId.Token(sueUser));
        var tomOwn = (await DataAsync(await tom.PostAsJsonAsync("/api/v1/teams", new { name = "Tom's", firstChannelName = "General" }))).GetProperty("id").GetGuid();
        (await CodeAsync(await sueHost.PostAsJsonAsync($"{shares}/{shareId}/accept", new { teamId = tomOwn }))).Should().Be("team_owner_required");
        (await Host(tom, tomToken).PostAsJsonAsync($"{shares}/{shareId}/accept", new { teamId = crew })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await DataAsync(await sueHost.PostAsJsonAsync($"{shares}/{shareId}/accept", new { teamId = crew }));
        (await DataAsync(await tom.GetAsync("/api/v1/external-channels"))).GetArrayLength().Should().Be(0, "not before a channel owner approves");

        // Ann approves: Crew's people are in, as themselves; Val (not in Crew) is not.
        ((ChannelShareStatus)(await DataAsync(await ann.PostAsync($"{shares}/{shareId}/approve", null))).EnumerateArray().Single().GetProperty("status").GetInt32())
            .Should().Be(ChannelShareStatus.Active);
        var listed = (await DataAsync(await tom.GetAsync("/api/v1/external-channels"))).EnumerateArray().Single();
        listed.GetProperty("channelId").GetGuid().Should().Be(shared);
        var tomHost = Host(tom, tomToken);
        var posts = $"/api/v1/teams/{teamId}/channels/{shared}/posts";
        var post = await DataAsync(await tomHost.PostAsJsonAsync(posts, new { clientMessageId = Guid.NewGuid(), text = "Crew here" }));
        post.GetProperty("post").GetProperty("senderId").GetGuid().Should().Be(listed.GetProperty("meId").GetGuid());
        (await ann.GetStringAsync(posts)).Should().Contain("Crew here");
        (await DataAsync(await val.GetAsync("/api/v1/external-channels"))).GetArrayLength().Should().Be(0);

        // Tom leaves Crew: the channel goes with it. The share removed: Sue loses it too.
        await DataAsync(await sue.DeleteAsync($"/api/v1/teams/{crew}/members/{tomId}"));
        (await tomHost.GetAsync(posts)).StatusCode.Should().Be(HttpStatusCode.NotFound, "his stand-in stays, out of the channel");
        (await DataAsync(await tom.GetAsync("/api/v1/external-channels"))).GetArrayLength().Should().Be(0);
        (await DataAsync(await sue.GetAsync("/api/v1/external-channels"))).GetArrayLength().Should().Be(1);
        (await DataAsync(await ann.DeleteAsync($"{shares}/{shareId}"))).GetArrayLength().Should().Be(0);
        (await DataAsync(await sue.GetAsync("/api/v1/external-channels"))).GetArrayLength().Should().Be(0);
        (await sueHost.GetAsync(posts)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
