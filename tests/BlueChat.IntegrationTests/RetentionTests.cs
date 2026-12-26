using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Compliance;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>Retention policies remove old messages; retention wins over deletion; legal holds stop removal (T-250, T-251, docs/00 D57).</summary>
[Collection(StackCollection.Name)]
public sealed class RetentionTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(string tenant, string name, string[]? roles = null)
    {
        var user = TestUser.New(tenant, name);
        var client = stack.Client(stack.BlueId.Token(roles is null ? user : user with { Roles = roles }), "en");
        return new Person(client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private async Task<int> SweepAsync()
    {
        await using var scope = stack.Api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<RetentionSweep>().RunAsync(DateTimeOffset.UtcNow, CancellationToken.None);
    }

    [Fact]
    public async Task A_policy_on_channel_files_removes_old_files_posted_in_channels()
    {
        var tenant = "retc-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var officer = await PersonAsync(tenant, "Officer", ["Chat.ComplianceReader"]);
        var team = await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Ops", firstChannelName = "Chung" }));
        var (teamId, channel) = (team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
        var (file, _) = await FileUploadTests.UploadToChannelAsync(ann.Client, teamId, channel, "old-plan.txt", "kế hoạch cũ"u8.ToArray());
        await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{channel}/posts",
            new { clientMessageId = Guid.NewGuid(), text = "plan", attachmentIds = new[] { file } }));
        // And one put straight into the channel's Files tab (T-083), with no post.
        var (library, _) = await FileUploadTests.UploadToChannelAsync(ann.Client, teamId, channel, "old-notes.txt", "ghi chú cũ"u8.ToArray());
        await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{channel}/files", new { fileId = library }));
        var tenantId = (await DataAsync(await officer.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            await db.Files.IgnoreQueryFilters().Where(f => f.TenantId == tenantId).ExecuteUpdateAsync(s => s.SetProperty(f => f.CreatedAt, DateTimeOffset.UtcNow.AddDays(-40)));
        }

        await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/retention",
            new { name = "Channel files 30 days", locations = (int)RetentionLocations.ChannelFiles, action = (int)RetentionAction.Delete, days = 30 }));
        (await DataAsync(await officer.Client.GetAsync("/api/v1/admin/compliance/retention/preview"))).GetProperty("channelFiles").GetInt32().Should().Be(2);
        await SweepAsync();
        (await ann.Client.GetAsync($"/api/v1/files/{file}/content")).StatusCode.Should().Be(System.Net.HttpStatusCode.NotFound);
        (await ann.Client.GetAsync($"/api/v1/files/{library}/content")).StatusCode.Should().Be(System.Net.HttpStatusCode.NotFound);
    }

    /// <summary>BUG-342: a policy that names teams reaches the files put straight into their Files tabs too, also where nobody has posted yet.</summary>
    [Fact]
    public async Task A_policy_on_the_files_of_some_teams_removes_those_put_straight_into_the_Files_tab()
    {
        var tenant = "rett-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var officer = await PersonAsync(tenant, "Officer", ["Chat.ComplianceReader"]);
        async Task<(Guid Team, Guid File)> TeamFileAsync(string name)
        {
            var team = await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name, firstChannelName = "General" }));
            var (id, channel) = (team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
            var (file, _) = await FileUploadTests.UploadToChannelAsync(ann.Client, id, channel, name + ".txt", "old"u8.ToArray());
            await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{id}/channels/{channel}/files", new { fileId = file }));
            return (id, file!.Value);
        }

        var named = await TeamFileAsync("Named");
        var kept = await TeamFileAsync("Kept");
        var held = await TeamFileAsync("Held");
        var other = await TeamFileAsync("Other");
        var tenantId = (await DataAsync(await officer.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            await db.Files.IgnoreQueryFilters().Where(f => f.TenantId == tenantId).ExecuteUpdateAsync(s => s.SetProperty(f => f.CreatedAt, DateTimeOffset.UtcNow.AddDays(-40)));
        }

        async Task PolicyAsync(string name, RetentionAction action, int days, params Guid[] teamIds) =>
            await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/retention",
                new { name, locations = (int)RetentionLocations.ChannelFiles, action = (int)action, days, teamIds }));
        await PolicyAsync("Three teams 30 days", RetentionAction.Delete, 30, named.Team, kept.Team, held.Team);
        await PolicyAsync("One of them a year", RetentionAction.Retain, 365, kept.Team);
        await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/holds", new { name = "Case", userIds = Array.Empty<Guid>(), teamIds = new[] { held.Team } }));
        (await DataAsync(await officer.Client.GetAsync("/api/v1/admin/compliance/retention/preview"))).GetProperty("channelFiles").GetInt32().Should().Be(1);
        await SweepAsync();
        async Task<HttpStatusCode> ReadAsync(Guid file) => (await ann.Client.GetAsync($"/api/v1/files/{file}/content")).StatusCode;
        (await ReadAsync(named.File)).Should().Be(HttpStatusCode.NotFound);
        (await ReadAsync(kept.File)).Should().Be(HttpStatusCode.OK, "keeping wins over deleting");
        (await ReadAsync(held.File)).Should().Be(HttpStatusCode.OK, "a legal hold covers it");
        (await ReadAsync(other.File)).Should().Be(HttpStatusCode.OK, "no policy names its team");
    }

    [Fact]
    public async Task A_policy_on_chat_files_removes_old_files_shared_in_chats_and_leaves_messages_and_held_chats()
    {
        var tenant = "retf-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        var cy = await PersonAsync(tenant, "Cy");
        var officer = await PersonAsync(tenant, "Officer", ["Chat.ComplianceReader"]);
        var annBob = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        var annCy = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = cy.Id }))).GetProperty("id").GetGuid();
        async Task<(Guid File, Guid Message)> ShareAsync(Guid chat, string name)
        {
            var file = await FileUploadTests.UploadAsync(ann.Client, chat, name, "quarterly numbers"u8.ToArray());
            var message = await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
                new { clientMessageId = Guid.NewGuid(), text = "the report", attachmentIds = new[] { file } }));
            return (file, message.GetProperty("id").GetGuid());
        }

        var (old, oldMessage) = await ShareAsync(annBob, "old.txt");
        var (held, _) = await ShareAsync(annCy, "held.txt");
        var tenantId = (await DataAsync(await officer.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            await db.Files.IgnoreQueryFilters().Where(f => f.TenantId == tenantId).ExecuteUpdateAsync(s => s.SetProperty(f => f.CreatedAt, DateTimeOffset.UtcNow.AddDays(-40)));
            await db.Messages.IgnoreQueryFilters().Where(m => m.TenantId == tenantId).ExecuteUpdateAsync(s => s.SetProperty(m => m.CreatedAt, DateTimeOffset.UtcNow.AddDays(-40)));
        }

        var (recent, _) = await ShareAsync(annBob, "recent.txt");
        await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/holds", new { name = "Cy", userIds = new[] { cy.Id }, teamIds = Array.Empty<Guid>() }));
        await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/retention",
            new { name = "Chat files 30 days", locations = (int)RetentionLocations.ChatFiles, action = (int)RetentionAction.Delete, days = 30 }));
        var preview = await DataAsync(await officer.Client.GetAsync("/api/v1/admin/compliance/retention/preview"));
        preview.GetProperty("chatFiles").GetInt32().Should().Be(1, "the held chat's file stays");
        preview.GetProperty("chatFilesAfterDays").GetInt32().Should().Be(30);
        preview.GetProperty("chatMessages").GetInt32().Should().Be(0, "messages are a location of their own");
        await SweepAsync();

        (await bob.Client.GetAsync($"/api/v1/files/{old}/content")).StatusCode.Should().Be(System.Net.HttpStatusCode.NotFound);
        (await bob.Client.GetAsync($"/api/v1/files/{recent}/content")).IsSuccessStatusCode.Should().BeTrue();
        (await cy.Client.GetAsync($"/api/v1/files/{held}/content")).IsSuccessStatusCode.Should().BeTrue("a held person's chats keep their files");
        var (check, read) = stack.Db(tenantId);
        await using (check)
        {
            (await read.Messages.IgnoreQueryFilters().SingleAsync(m => m.Id == oldMessage)).PurgedAt.Should().BeNull();
        }
    }

    [Fact]
    public async Task A_removed_messages_poll_and_subject_go_with_it_and_the_kept_ones_stay()
    {
        var tenant = "retp-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        var officer = await PersonAsync(tenant, "Officer", ["Chat.ComplianceReader"]);
        var chat = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        var team = await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Ops", firstChannelName = "Chung" }));
        var (teamId, channel) = (team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
        async Task AskAsync(string question) => await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/polls",
            new { clientMessageId = Guid.CreateVersion7(), question, options = new[] { "Yes", "No" } }));
        async Task PostAsync(string subject) => await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{channel}/posts",
            new { clientMessageId = Guid.NewGuid(), subject, text = "body" }));
        await AskAsync("Old secret?");
        await PostAsync("Old subject");
        var tenantId = (await DataAsync(await officer.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            var poll = await db.Polls.SingleAsync();
            db.PollVotes.Add(new PollVote { TenantId = tenantId, PollId = poll.Id, UserId = bob.Id });
            await db.SaveChangesAsync();
            await db.Messages.IgnoreQueryFilters().Where(m => m.TenantId == tenantId).ExecuteUpdateAsync(s => s.SetProperty(m => m.CreatedAt, DateTimeOffset.UtcNow.AddDays(-40)));
        }

        await AskAsync("New question?");
        await PostAsync("New subject");
        await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/retention", new
        {
            name = "30 days", locations = (int)(RetentionLocations.Chats | RetentionLocations.ChannelMessages), action = (int)RetentionAction.Delete, days = 30,
        }));
        await SweepAsync();
        var (check, read) = stack.Db(tenantId);
        await using (check)
        {
            (await read.Polls.IgnoreQueryFilters().Where(p => p.TenantId == tenantId).Select(p => p.Question).ToListAsync()).Should().Equal("New question?");
            (await read.PollVotes.IgnoreQueryFilters().CountAsync(v => v.TenantId == tenantId)).Should().Be(0);
            (await read.Conversations.IgnoreQueryFilters().Where(c => c.TenantId == tenantId && c.Title != null && c.Type == ConversationType.ChannelThread)
                .Select(c => c.Title).ToListAsync()).Should().Equal("New subject");
        }
    }

    [Fact]
    public async Task A_policy_scoped_to_people_removes_only_their_chats_and_the_organisation_wide_one_the_rest()
    {
        var tenant = "rets-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        var cy = await PersonAsync(tenant, "Cy");
        var officer = await PersonAsync(tenant, "Officer", ["Chat.ComplianceReader"]);
        var annBob = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        var bobCy = (await DataAsync(await bob.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = cy.Id }))).GetProperty("id").GetGuid();
        async Task<Guid> SendAsync(Person who, Guid chat, string text) =>
            (await DataAsync(await who.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text, importance = 0 }))).GetProperty("id").GetGuid();
        var withAnn = await SendAsync(ann, annBob, "old with Ann");
        var withoutAnn = await SendAsync(bob, bobCy, "old without Ann");
        var tenantId = (await DataAsync(await officer.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            await db.Messages.IgnoreQueryFilters().Where(m => m.TenantId == tenantId)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.CreatedAt, DateTimeOffset.UtcNow.AddDays(-40)));
        }

        // Ann's chats go after 30 days; everyone else's after 365: only the chat with Ann loses its message now.
        await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/retention",
            new { name = "Everyone a year", locations = (int)RetentionLocations.Chats, action = (int)RetentionAction.Delete, days = 365 }));
        var scoped = await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/retention",
            new { name = "Ann 30 days", locations = (int)RetentionLocations.Chats, action = (int)RetentionAction.Delete, days = 30, userIds = new[] { ann.Id } }));
        scoped.GetProperty("userIds").EnumerateArray().Select(u => u.GetGuid()).Should().Equal(ann.Id);
        (await DataAsync(await officer.Client.GetAsync("/api/v1/admin/compliance/retention/preview"))).GetProperty("chatMessages").GetInt32().Should().Be(1);
        (await SweepAsync()).Should().BeGreaterThanOrEqualTo(1);

        var (check, read) = stack.Db(tenantId);
        await using (check)
        {
            (await read.Messages.IgnoreQueryFilters().SingleAsync(m => m.Id == withAnn)).PurgedAt.Should().NotBeNull();
            (await read.Messages.IgnoreQueryFilters().SingleAsync(m => m.Id == withoutAnn)).PurgedAt.Should().BeNull("the organisation-wide year has not passed");
        }

        (await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/retention",
            new { name = "Bad", locations = (int)RetentionLocations.Chats, action = (int)RetentionAction.Delete, days = 30, userIds = new[] { Guid.NewGuid() } }))
            .StatusCode.Should().Be(System.Net.HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Old_chat_messages_go_after_the_longest_retain_period_held_peoples_chats_stay_and_channels_are_separate()
    {
        var tenant = "ret-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        var cy = await PersonAsync(tenant, "Cy");
        var officer = await PersonAsync(tenant, "Officer", ["Chat.ComplianceReader"]);
        // Another organisation with a policy of its own: the sweep goes through both (BUG-070).
        var elsewhere = await PersonAsync("ret-" + Guid.NewGuid().ToString("N")[..10], "Officer", ["Chat.ComplianceReader"]);
        await DataAsync(await elsewhere.Client.PostAsJsonAsync("/api/v1/admin/compliance/retention",
            new { name = "Their chats", locations = (int)RetentionLocations.Chats, action = (int)RetentionAction.Delete, days = 365 }));
        var annBob = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        var annCy = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = cy.Id }))).GetProperty("id").GetGuid();
        async Task<Guid> SendAsync(Guid chat, string text) =>
            (await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text, importance = 0 }))).GetProperty("id").GetGuid();
        var old = await SendAsync(annBob, "old secret");
        await DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/chats/{annBob}/messages/{old}", new { text = "old secret, edited" }));
        await SendAsync(annCy, "held words");
        var team = await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "T", firstChannelName = "General", memberIds = new[] { bob.Id } }));
        var channel = $"/api/v1/teams/{team.GetProperty("id").GetGuid()}/channels/{team.GetProperty("channels")[0].GetProperty("id").GetGuid()}";
        await DataAsync(await ann.Client.PostAsJsonAsync($"{channel}/posts", new { clientMessageId = Guid.NewGuid(), text = "channel words" }));
        var recent = await SendAsync(annBob, "recent");

        // Everything but the recent message is 40 days old.
        var tenantId = (await DataAsync(await officer.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            await db.Messages.IgnoreQueryFilters().Where(m => m.TenantId == tenantId && m.Id != recent)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.CreatedAt, DateTimeOffset.UtcNow.AddDays(-40)));
        }

        // Delete chats after 30 days, but another policy retains them 60: nothing goes yet (retention wins).
        var delete = await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/retention",
            new { name = "Chats 30 days", locations = (int)RetentionLocations.Chats, action = (int)RetentionAction.Delete, days = 30 }));
        var retain = await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/retention",
            new { name = "Keep 60", locations = (int)RetentionLocations.Chats, action = (int)RetentionAction.Retain, days = 60 }));
        var preview = await DataAsync(await officer.Client.GetAsync("/api/v1/admin/compliance/retention/preview"));
        (preview.GetProperty("chatsAfterDays").GetInt32(), preview.GetProperty("chatMessages").GetInt32()).Should().Be((60, 0));
        (await SweepAsync()).Should().Be(0);

        // A policy is changed (T-965): turned off it removes nothing, and back on it does again; the list names whom it covers.
        var deleteId = delete.GetProperty("id").GetGuid();
        async Task<int> PreviewedAsync(bool enabled, Guid[] people)
        {
            await DataAsync(await officer.Client.PutAsJsonAsync($"/api/v1/admin/compliance/retention/{deleteId}",
                new { name = delete.GetProperty("name").GetString(), locations = delete.GetProperty("locations").GetInt32(), action = delete.GetProperty("action").GetInt32(),
                    days = delete.GetProperty("days").GetInt32(), enabled, userIds = people }));
            return (await DataAsync(await officer.Client.GetAsync("/api/v1/admin/compliance/retention/preview"))).GetProperty("chatMessages").GetInt32();
        }

        (await PreviewedAsync(false, [cy.Id])).Should().Be(0);
        var changed = (await DataAsync(await officer.Client.GetAsync("/api/v1/admin/compliance/retention"))).EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == deleteId);
        changed.GetProperty("enabled").GetBoolean().Should().BeFalse();
        changed.GetProperty("people")[0].GetProperty("name").GetString().Should().Be("Cy");
        await PreviewedAsync(true, []);

        // The retain policy goes; Cy is on hold: Ann and Bob's old message goes, Ann and Cy's stays, the channel is not covered.
        await DataAsync(await officer.Client.DeleteAsync($"/api/v1/admin/compliance/retention/{retain.GetProperty("id").GetGuid()}"));
        var hold = await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/holds", new { name = "Case 7", userIds = new[] { cy.Id } }));
        // Teams to hold are found by name, private ones too, within the officer's organisation only.
        await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Secret deals", firstChannelName = "General", visibility = 1 }));
        await DataAsync(await elsewhere.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Secret elsewhere", firstChannelName = "General" }));
        (await DataAsync(await officer.Client.GetAsync("/api/v1/admin/compliance/teams?q=secret"))).EnumerateArray()
            .Select(t => t.GetProperty("name").GetString()).Should().Equal("Secret deals");
        (await ann.Client.GetAsync("/api/v1/admin/compliance/teams?q=secret")).StatusCode.Should().Be(System.Net.HttpStatusCode.Forbidden);
        (await DataAsync(await officer.Client.GetAsync("/api/v1/admin/compliance/retention/preview"))).GetProperty("chatMessages").GetInt32().Should().Be(1);
        (await SweepAsync()).Should().Be(1);

        var messages = (await DataAsync(await bob.Client.GetAsync($"/api/v1/chats/{annBob}/messages?beforeSequence=999999"))).GetProperty("messages").EnumerateArray().ToList();
        var gone = messages.Single(m => m.GetProperty("id").GetGuid() == old);
        (gone.GetProperty("purged").GetBoolean(), gone.GetProperty("isDeleted").GetBoolean(), gone.GetProperty("bodyText").GetString()).Should().Be((true, true, ""));
        messages.Single(m => m.GetProperty("id").GetGuid() == recent).GetProperty("bodyText").GetString().Should().Be("recent");
        var restore = await ann.Client.PostAsync($"/api/v1/chats/{annBob}/messages/{old}/restore", null);
        restore.IsSuccessStatusCode.Should().BeFalse("a message removed by retention cannot come back");
        var (scope2, db2) = stack.Db(tenantId);
        await using (scope2)
        {
            (await db2.Messages.IgnoreQueryFilters().SingleAsync(m => m.Id == old)).BodyText.Should().BeEmpty("the words are gone from the database too");
            (await db2.MessageVersions.IgnoreQueryFilters().CountAsync(v => v.MessageId == old)).Should().Be(0, "earlier versions go with it");
        }

        (await DataAsync(await cy.Client.GetAsync($"/api/v1/chats/{annCy}/messages?beforeSequence=999999"))).GetProperty("messages").EnumerateArray()
            .Should().Contain(m => m.GetProperty("bodyText").GetString() == "held words");
        (await DataAsync(await bob.Client.GetAsync($"{channel}/posts"))).EnumerateArray()
            .Should().Contain(p => p.GetProperty("post").GetProperty("bodyText").GetString() == "channel words");

        // The hold is changed (T-963): Bob instead of Cy. Cy's messages stay kept for 30 days (T-964), as those of the whole hold do once released.
        var holdId = hold.GetProperty("id").GetGuid();
        await DataAsync(await officer.Client.PutAsJsonAsync($"/api/v1/admin/compliance/holds/{holdId}", new { name = "Case 7b", userIds = new[] { bob.Id } }));
        var listed = (await DataAsync(await officer.Client.GetAsync("/api/v1/admin/compliance/holds"))).EnumerateArray().ToList();
        listed.Single(h => h.GetProperty("id").GetGuid() == holdId).GetProperty("people")[0].GetProperty("name").GetString().Should().Be("Bob");
        var off = listed.Single(h => h.GetProperty("id").GetGuid() != holdId);
        off.GetProperty("people")[0].GetProperty("name").GetString().Should().Be("Cy");
        (off.GetProperty("keptUntil").GetDateTimeOffset() - off.GetProperty("releasedAt").GetDateTimeOffset()).TotalDays.Should().Be(30);
        (await SweepAsync()).Should().Be(0, "Cy was taken off just now");
        await DataAsync(await officer.Client.PostAsync($"/api/v1/admin/compliance/holds/{holdId}/release", null));
        (await officer.Client.PutAsJsonAsync($"/api/v1/admin/compliance/holds/{holdId}", new { name = "Late", userIds = new[] { bob.Id } })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await SweepAsync()).Should().Be(0, "the hold was released just now");

        // 30 days later the holds no longer protect Ann and Cy's chat.
        var (later, laterDb) = stack.Db(tenantId);
        await using (later)
        {
            await laterDb.LegalHolds.ExecuteUpdateAsync(h => h.SetProperty(x => x.ReleasedAt, DateTimeOffset.UtcNow.AddDays(-31)));
        }

        (await SweepAsync()).Should().Be(1);

        // Ordinary people cannot see or change any of it; every change is audited.
        (await ann.Client.GetAsync("/api/v1/admin/compliance/retention")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var (scope3, db3) = stack.Db(tenantId);
        await using (scope3)
        {
            db3.AuditLogs.Where(a => a.TenantId == tenantId).Select(a => a.Action).ToList().Should()
                .Contain(["retention.create", "retention.update", "retention.delete", "legal_hold.create", "legal_hold.update", "legal_hold.release"]);
        }

        _ = delete;
    }
}
