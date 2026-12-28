using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Calls;
using BlueChat.Media;
using BlueChat.Media.Recording;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>
/// Recording a call (spec §6.7, T-174, docs/00 D43) on the API side, with the recorder played by the test: who may record,
/// the banner flag, the start command with a Record ticket for the node's recorder socket, stop, the call's end, and the
/// recorder's "ready" bringing the recording into the call's chat.
/// </summary>
[Collection(StackCollection.Name)]
public sealed class RecordingTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(string tenant, string name, string[]? roles = null)
    {
        var user = TestUser.New(tenant, name);
        var client = stack.Client(stack.BlueId.Token(roles is null ? user : user with { Roles = roles }), "en");
        return new Person(client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private static async Task RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.Should().Be(status);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
    }

    /// <summary>A media node and a recorder that keep saying they are there, as real ones do: what they said lasts 15 s only.</summary>
    private sealed class Alive(IConnectionMultiplexer valkey, Func<MediaNodeInfo> node, Func<RecorderInfo> recorder) : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private Task _loop = Task.CompletedTask;

        public async Task NowAsync()
        {
            await MediaNodes.ReportAsync(valkey.GetDatabase(), node(), new Dictionary<Guid, int>());
            await Recorders.ReportAsync(valkey.GetDatabase(), recorder());
        }

        public async Task StartAsync()
        {
            // The nodes and recorders of the tests before are gone; a call given to one of them would lose it halfway.
            var server = valkey.GetServers()[0];
            foreach (var pattern in new[] { MediaNodes.NodePrefix + "*", RecorderProtocol.KeyFor("*") })
            {
                await foreach (var key in server.KeysAsync(valkey.GetDatabase().Database, pattern))
                {
                    if ((await valkey.GetDatabase().KeyTypeAsync(key)) == RedisType.String)
                    {
                        await valkey.GetDatabase().KeyDeleteAsync(key);
                    }
                }
            }

            await NowAsync();
            _loop = Task.Run(async () =>
            {
                while (!_stop.IsCancellationRequested)
                {
                    await Task.Delay(TimeSpan.FromSeconds(3), _stop.Token);
                    try
                    {
                        await NowAsync();
                    }
                    catch (Exception error) when (error is RedisException or TimeoutException)
                    {
                        // Valkey was slow to answer: said again next time, as real ones do.
                    }
                }
            });
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            await _loop.ContinueWith(_ => { }, TaskScheduler.Default);
            _stop.Dispose();
        }
    }

    private static async Task<Alive> AliveAsync(IConnectionMultiplexer valkey, Func<MediaNodeInfo> node, Func<RecorderInfo> recorder)
    {
        var alive = new Alive(valkey, node, recorder);
        await alive.StartAsync();
        return alive;
    }

    [Fact]
    public async Task A_meeting_set_to_record_automatically_starts_recording_when_its_organiser_comes_in_and_only_once()
    {
        var tenant = "autorec-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var recorderId = "rec-" + Guid.NewGuid().ToString("N")[..6];
        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        await using var alive = await AliveAsync(valkey, () => new MediaNodeInfo("node-autorec", "wss://node-autorec.media.test/media/ws", 0, 300, DateTimeOffset.UtcNow,
            "ws://media-autorec:8080"),
            () => new RecorderInfo(recorderId, 0, 10, DateTimeOffset.UtcNow));
        var commands = new ConcurrentQueue<RecorderCommand>();
        // Other tests' recorders may be live too: whichever is picked, the command is for this call.
        await valkey.GetSubscriber().SubscribeAsync(RedisChannel.Pattern(RecorderProtocol.ControlChannelFor("*")), (_, value) =>
        {
            var command = JsonSerializer.Deserialize<RecorderCommand>(value.ToString(), RecorderProtocol.Json)!;
            if (command.Action == RecorderAction.Start)
            {
                commands.Enqueue(command);
            }
        });

        var meeting = (await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Board", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = an.Id, required = true } },
        }))).GetProperty("meeting");
        var (id, chat) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid());
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", new
        {
            lobbyBypass = "Organization", presenters = "Organizers", presenterIds = Array.Empty<Guid>(), attendeeMic = true, attendeeCamera = true,
            chat = "On", reactions = true, recordAutomatically = true, locked = false, hideAttendeeNames = false, allowForwarding = true,
        }));

        // An (an attendee) comes first: nothing records; the organiser comes in and the recorder is told to start.
        var callId = (await DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }))).GetProperty("id").GetGuid();
        await DataAsync(await an.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        (await DataAsync(await an.Client.GetAsync($"/api/v1/calls/{callId}"))).GetProperty("recording").GetBoolean().Should().BeFalse();
        await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        (await DataAsync(await an.Client.GetAsync($"/api/v1/calls/{callId}"))).GetProperty("recording").GetBoolean().Should().BeTrue();
        for (var i = 0; i < 200 && !commands.Any(c => c.CallId == callId); i++) await Task.Delay(25);
        commands.Should().Contain(c => c.CallId == callId, "a recorder was told to start");

        // Stopped by the organiser, it stays stopped when they come back.
        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/recording", new { on = false }));
        await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        (await DataAsync(await an.Client.GetAsync($"/api/v1/calls/{callId}"))).GetProperty("recording").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task Organisers_delete_a_meetings_recap_content_its_recordings_and_notes_while_the_chat_stays()
    {
        var tenant = "rcd-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Retro", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = an.Id, required = true } },
        }));
        var meeting = created.GetProperty("meeting");
        var (id, chat) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid());
        await DataAsync(await an.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/notes", new { html = "<p>Action items</p>", baseVersion = 0 }));
        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.CreateVersion7(), text = "thanks all" }));

        // A ready recording with its file in the bucket, and one still being made.
        Guid tenantId;
        var (lookup, lookupDb) = stack.Db();
        await using (lookup)
        {
            tenantId = (await lookupDb.Users.IgnoreQueryFilters().SingleAsync(u => u.Id == org.Id)).TenantId;
        }

        var call = new Call { ConversationId = chat, StartedBy = org.Id, NodeId = "node-rcd", EndedAt = DateTimeOffset.UtcNow };
        var ready = new Recording { CallId = call.Id, ConversationId = chat, StartedBy = org.Id, RecorderId = "rec-0", Status = RecordingStatus.Ready, DurationMs = 1000,
            Manifest = """{"version":1,"durationMs":1000,"streams":[{"id":"audio-x","kind":"audio","participant":"x","file":"audio-x.webm","offsetMs":0,"durationMs":1000,"frames":50}]}""" };
        var live = new Recording { CallId = call.Id, ConversationId = chat, StartedBy = org.Id, RecorderId = "rec-1", Status = RecordingStatus.Recording };
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            db.Calls.Add(call);
            db.Recordings.AddRange(ready, live);
            await db.SaveChangesAsync();
        }

        var objects = new BlueChat.Infrastructure.Storage.S3ObjectStore(new HttpClient(), stack.Garage.Options, TimeProvider.System);
        var key = RecorderProtocol.ObjectKey(tenantId, ready.Id, "audio-x.webm");
        await objects.PutAsync(GarageFixture.RecordingsBucket, key, new byte[] { 1, 2, 3 }, "video/webm", CancellationToken.None);

        // Organisers only (T-340); not while a recording is being made.
        (await an.Client.DeleteAsync($"/api/v1/meetings/{id}/recap")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await RefusedAsync(await org.Client.DeleteAsync($"/api/v1/meetings/{id}/recap"), HttpStatusCode.Conflict, "recap_recording_in_progress");
        var (scope2, db2) = stack.Db(tenantId);
        await using (scope2)
        {
            await db2.Recordings.Where(r => r.Id == live.Id).ExecuteUpdateAsync(u => u.SetProperty(r => r.Status, RecordingStatus.Failed));
        }

        (await DataAsync(await org.Client.DeleteAsync($"/api/v1/meetings/{id}/recap"))).GetInt32().Should().Be(3, "two recordings and the notes");

        var recap = await DataAsync(await an.Client.GetAsync($"/api/v1/meetings/{id}/recap"));
        recap.GetProperty("recordings").EnumerateArray().Select(r => (RecordingStatus)r.GetProperty("status").GetInt32())
            .Should().AllBeEquivalentTo(RecordingStatus.Deleted);
        recap.GetProperty("notes").GetProperty("text").GetString().Should().BeEmpty();
        recap.GetProperty("chatMessages").GetInt32().Should().Be(1, "the chat stays");
        (await an.Client.GetAsync($"/api/v1/recordings/{ready.Id}/files/audio-x.webm")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await objects.GetAsync(GarageFixture.RecordingsBucket, key, CancellationToken.None)).Should().BeNull("the file is deleted from the bucket");
        // An editor still open on the old notes is told they changed.
        (await an.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/notes", new { html = "<p>late</p>", baseVersion = 1 })).StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Choosing_audio_only_tells_the_recorder_and_the_recording_says_so()
    {
        var tenant = "reca-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var ben = await PersonAsync(tenant, "Ben");
        var recorderId = "rec-" + Guid.NewGuid().ToString("N")[..6];
        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        await using var alive = await AliveAsync(valkey, () => new MediaNodeInfo("node-0reca", "wss://node-0reca.media.test/media/ws", 0, 300, DateTimeOffset.UtcNow,
            "ws://media-reca:8080"),
            () => new RecorderInfo(recorderId, 0, 10, DateTimeOffset.UtcNow));
        var commands = new ConcurrentQueue<RecorderCommand>();
        // Whichever recorder is picked (other tests' recorders may be live too): this call's start.
        await valkey.GetSubscriber().SubscribeAsync(RedisChannel.Pattern(RecorderProtocol.ControlChannelFor("*")),
            (_, value) => commands.Enqueue(JsonSerializer.Deserialize<RecorderCommand>(value.ToString(), RecorderProtocol.Json)!));
        var chat = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = ben.Id }))).GetProperty("id").GetGuid();
        var callId = (await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        await DataAsync(await ann.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/recording", new { on = true, audioOnly = true }));
        RecorderCommand? start = null;
        for (var i = 0; i < 200 && start is null; i++)
        {
            await Task.Delay(25);
            start = commands.FirstOrDefault(c => c.CallId == callId && c.Action == RecorderAction.Start);
        }

        start.Should().NotBeNull("the recorder was told");
        start!.AudioOnly.Should().BeTrue();
        (await DataAsync(await ann.Client.GetAsync($"/api/v1/recordings/{start.RecordingId}"))).GetProperty("audioOnly").GetBoolean().Should().BeTrue();
        await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/recording", new { on = false }));
    }

    [Fact]
    public async Task Those_allowed_start_and_stop_recording_through_a_recorder_and_the_ready_recording_lands_in_the_chat()
    {
        var tenant = "rec-" + Guid.NewGuid().ToString("N")[..10];
        // The organiser has an address: the expiry mail goes to them (T-886).
        var orgUser = TestUser.New(tenant, "Organiser") with { Email = $"org-{tenant}@acme.test" };
        var orgClient = stack.Client(stack.BlueId.Token(orgUser), "en");
        var org = new Person(orgClient, (await DataAsync(await orgClient.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
        var an = await PersonAsync(tenant, "An");
        var recorderId = "rec-" + Guid.NewGuid().ToString("N")[..6];
        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        await using var alive = await AliveAsync(valkey, () => new MediaNodeInfo("node-0rec", "wss://node-0rec.media.test/media/ws", 0, 300, DateTimeOffset.UtcNow,
            "ws://media-rec:8080"),
            () => new RecorderInfo(recorderId, 0, 10, DateTimeOffset.UtcNow));
        var commands = new ConcurrentQueue<RecorderCommand>();
        await valkey.GetSubscriber().SubscribeAsync(RedisChannel.Literal(RecorderProtocol.ControlChannelFor(recorderId)),
            (_, value) => commands.Enqueue(JsonSerializer.Deserialize<RecorderCommand>(value.ToString(), RecorderProtocol.Json)!));
        async Task<RecorderCommand> NextAsync()
        {
            for (var i = 0; i < 200 && commands.IsEmpty; i++) await Task.Delay(25);
            commands.TryDequeue(out var command).Should().BeTrue("the recorder was told");
            return command!;
        }

        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Review", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = an.Id, required = true } },
        }));
        var meeting = created.GetProperty("meeting");
        var (id, chat) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid());
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", new
        {
            lobbyBypass = "Organization", presenters = "Organizers", presenterIds = Array.Empty<Guid>(), attendeeMic = true, attendeeCamera = true,
            chat = "On", reactions = true, recordAutomatically = false, locked = false, hideAttendeeNames = false, allowForwarding = true,
        }));
        var callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }))).GetProperty("id").GetGuid();
        await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        await DataAsync(await an.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));

        // An attends: no recording; the organiser starts it and everyone's call says "recording".
        await RefusedAsync(await an.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/recording", new { on = true }), HttpStatusCode.Forbidden, "recording_forbidden");
        // A meeting policy without recording stops the organiser too (docs/00 D46); taken away again, recording goes ahead.
        Guid tenantId;
        var (policyScope, policyDb) = stack.Db();
        await using (policyScope)
        {
            tenantId = (await policyDb.Users.IgnoreQueryFilters().SingleAsync(u => u.Id == org.Id)).TenantId;
        }

        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            var off = new Policy { Type = PolicyType.Meeting, Name = "No recording", Settings = """{"allowCloudRecording":false}""" };
            db.Policies.Add(off);
            db.PolicyAssignments.Add(new PolicyAssignment { PolicyId = off.Id, UserId = org.Id, Type = PolicyType.Meeting });
            await db.SaveChangesAsync();
            await RefusedAsync(await org.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/recording", new { on = true }), HttpStatusCode.Forbidden, "recording_disabled");
            await db.PolicyAssignments.Where(a => a.UserId == org.Id).ExecuteDeleteAsync();
        }

        // The meeting carries a sensitivity label (T-612): the recording inherits it as it is when recording starts.
        var label = new MeetingLabel { Name = "Confidential", TenantId = tenantId };
        var (labelScope, labelDb) = stack.Db(tenantId);
        await using (labelScope)
        {
            labelDb.MeetingLabels.Add(label);
            await labelDb.SaveChangesAsync();
        }

        // The meeting's options let nobody record (T-371): the organiser neither; back to the default, they may.
        object Options(string recorders, string recordingAccess = "Everyone", Guid[]? recordingViewerIds = null, Guid? labelId = null) => new
        {
            labelId,
            lobbyBypass = "Organization", presenters = "Organizers", presenterIds = Array.Empty<Guid>(), attendeeMic = true, attendeeCamera = true,
            chat = "On", reactions = true, recordAutomatically = false, locked = false, hideAttendeeNames = false, allowForwarding = true, recorders,
            recordingAccess, recordingViewerIds = recordingViewerIds ?? [],
        };
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", Options("NoOne")));
        await RefusedAsync(await org.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/recording", new { on = true }), HttpStatusCode.Forbidden, "recording_forbidden");
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", Options("Organizers", labelId: label.Id)));

        var started = await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/recording", new { on = true }));
        started.GetProperty("recording").GetBoolean().Should().BeTrue();
        (await DataAsync(await an.Client.GetAsync($"/api/v1/calls/{callId}"))).GetProperty("recording").GetBoolean().Should().BeTrue("latecomers see it too");

        var start = await NextAsync();
        start.Action.Should().Be(RecorderAction.Start);
        start.CallId.Should().Be(callId);
        start.Url.Should().Be("ws://media-rec:8080/media/record", "the recorder reaches the node inside the deployment");
        var claims = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(Pad(start.Ticket!.Split('.')[1])))).RootElement;
        claims.GetProperty("perm").GetInt32().Should().Be((int)CallPermissions.Record, "the recorder's ticket carries only the Record right");
        claims.GetProperty("node").GetString().Should().Be("node-0rec");

        // Pressing again changes nothing; stopping tells the recorder.
        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/recording", new { on = true }));
        commands.Should().BeEmpty();
        // Nobody may start one now, but the organiser still stops the one running (T-371).
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", Options("NoOne")));
        var stopped = await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/recording", new { on = false }));
        stopped.GetProperty("recording").GetBoolean().Should().BeFalse();
        var stop = await NextAsync();
        (stop.Action, stop.RecordingId).Should().Be((RecorderAction.Stop, start.RecordingId));

        // The recorder says the files are in: the recording is ready, with its manifest, and the chat says so.
        var manifest = """{"version":1,"durationMs":61000,"streams":[{"id":"audio-x","kind":"audio","participant":"x","file":"audio-x.webm","offsetMs":0,"durationMs":61000,"frames":3050}]}""";
        await valkey.GetSubscriber().PublishAsync(RedisChannel.Literal(RecorderProtocol.EventsChannel), JsonSerializer.Serialize(
            new RecorderEvent(RecorderProtocol.Version, RecordingOutcome.Ready, start.RecordingId, start.TenantId, 61000, manifest), RecorderProtocol.Json));
        JsonElement recording = default;
        for (var i = 0; i < 200; i++)
        {
            recording = await DataAsync(await an.Client.GetAsync($"/api/v1/recordings/{start.RecordingId}"));
            if ((RecordingStatus)recording.GetProperty("status").GetInt32() == RecordingStatus.Ready) break;
            await Task.Delay(25);
        }

        ((RecordingStatus)recording.GetProperty("status").GetInt32()).Should().Be(RecordingStatus.Ready);
        recording.GetProperty("durationMs").GetInt64().Should().Be(61000);
        recording.GetProperty("label").GetString().Should().Be("Confidential", "the label the meeting had when recording started");
        recording.GetProperty("manifest").GetProperty("streams")[0].GetProperty("file").GetString().Should().Be("audio-x.webm");
        var messages = await DataAsync(await an.Client.GetAsync($"/api/v1/chats/{chat}/messages?limit=20"));
        messages.GetProperty("messages").EnumerateArray()
            .Select(m => m.TryGetProperty("event", out var e) && e.ValueKind == JsonValueKind.Object ? e.GetProperty("type").GetString() : null)
            .Should().Contain(RecordingFinisher.Ready);

        // The meeting's options keep the recording to its organisers (T-372): An, who attended, no longer watches it nor sees it in the
        // recap; named among specific people, An does again.
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", Options("Organizers", "Organizers")));
        await RefusedAsync(await an.Client.GetAsync($"/api/v1/recordings/{start.RecordingId}"), HttpStatusCode.Forbidden, "recording_access_forbidden");
        (await DataAsync(await an.Client.GetAsync($"/api/v1/meetings/{id}/recap"))).GetProperty("recordings").GetArrayLength().Should().Be(0);
        (await DataAsync(await org.Client.GetAsync($"/api/v1/recordings/{start.RecordingId}"))).GetProperty("id").GetGuid().Should().Be(start.RecordingId);
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", Options("Organizers", "Specific", [an.Id])));
        await DataAsync(await an.Client.GetAsync($"/api/v1/recordings/{start.RecordingId}"));
        (await DataAsync(await an.Client.GetAsync($"/api/v1/meetings/{id}/recap"))).GetProperty("recordings").GetArrayLength().Should().Be(1);
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", Options("Organizers")));

        // Its files stream to the people of the call, in byte ranges for seeking; only files the manifest lists.
        var bytes = Enumerable.Range(0, 1000).Select(i => (byte)i).ToArray();
        await new BlueChat.Infrastructure.Storage.S3ObjectStore(new HttpClient(), stack.Garage.Options, TimeProvider.System).PutAsync(GarageFixture.RecordingsBucket, RecorderProtocol.ObjectKey(start.TenantId, start.RecordingId, "audio-x.webm"), bytes,
            "video/webm", CancellationToken.None);
        using (var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/recordings/{start.RecordingId}/files/audio-x.webm"))
        {
            request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(10, 19);
            using var part = await an.Client.SendAsync(request);
            part.StatusCode.Should().Be(HttpStatusCode.PartialContent);
            part.Content.Headers.ContentRange!.ToString().Should().Be("bytes 10-19/1000");
            (await part.Content.ReadAsByteArrayAsync()).Should().Equal(bytes[10..20]);
        }

        (await (await an.Client.GetAsync($"/api/v1/recordings/{start.RecordingId}/files/audio-x.webm")).Content.ReadAsByteArrayAsync()).Should().HaveCount(1000);
        (await an.Client.GetAsync($"/api/v1/recordings/{start.RecordingId}/files/manifest.json")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // The meeting's recap lists it (T-177).
        (await DataAsync(await an.Client.GetAsync($"/api/v1/meetings/{id}/recap"))).GetProperty("recordings").EnumerateArray()
            .Select(r => r.GetProperty("id").GetGuid()).Should().Contain(start.RecordingId);

        // It expires after the policy's 120 days: the files go, the recording says so (docs/00 D46).
        var expiresAt = recording.GetProperty("expiresAt").GetDateTimeOffset();
        expiresAt.Should().BeCloseTo(DateTimeOffset.UtcNow.AddDays(120), TimeSpan.FromMinutes(5));
        var (expiryScope, _) = stack.Db();
        await using (expiryScope)
        {
            var expiry = expiryScope.ServiceProvider.GetRequiredService<RecordingExpiry>();
            (await expiry.RunAsync(expiresAt.AddMinutes(-1), CancellationToken.None)).Should().Be(0, "not yet");
            (await expiry.RunAsync(expiresAt.AddMinutes(1), CancellationToken.None)).Should().BeGreaterThanOrEqualTo(1);
        }

        ((RecordingStatus)(await DataAsync(await an.Client.GetAsync($"/api/v1/recordings/{start.RecordingId}"))).GetProperty("status").GetInt32())
            .Should().Be(RecordingStatus.Expired);
        (await an.Client.GetAsync($"/api/v1/recordings/{start.RecordingId}/files/audio-x.webm")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var bucket = new BlueChat.Infrastructure.Storage.S3ObjectStore(new HttpClient(), stack.Garage.Options, TimeProvider.System);
        var key = RecorderProtocol.ObjectKey(start.TenantId, start.RecordingId, "audio-x.webm");
        // Kept to recover for 90 days (T-886), and the organiser, who owns it, is mailed.
        (await bucket.GetAsync(GarageFixture.RecordingsBucket, key, CancellationToken.None)).Should().NotBeNull("an expired recording can be recovered");
        using (var http = new HttpClient { BaseAddress = stack.MailApi })
        {
            JsonElement found = default;
            for (var i = 0; i < 100; i++)
            {
                found = await http.GetFromJsonAsync<JsonElement>($"/api/v1/search?query={Uri.EscapeDataString("to:" + orgUser.Email)}");
                if (found.GetProperty("messages_count").GetInt32() > 0) break;
                await Task.Delay(100);
            }

            found.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("Subject").GetString()).Should().Contain("Your recording of Review has expired");
        }

        var (staleScope, _) = stack.Db();
        await using (staleScope)
        {
            await staleScope.ServiceProvider.GetRequiredService<RecordingExpiry>()
                .RunAsync(expiresAt.AddDays(RecordingExpiry.ExpiredRecoveryDays + 1), CancellationToken.None);
        }

        (await bucket.GetAsync(GarageFixture.RecordingsBucket, key, CancellationToken.None)).Should().BeNull("after 90 days the file is deleted from the bucket");

        // Recording again (the organisers may, T-371) and ending the call stops it.
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", Options("Organizers")));
        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/recording", new { on = true }));
        var second = await NextAsync();
        await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/end", null));
        var ended = await NextAsync();
        (ended.Action, ended.RecordingId).Should().Be((RecorderAction.Stop, second.RecordingId));
    }

    [Fact]
    public async Task A_recording_that_reached_its_length_limit_is_followed_by_a_new_one_while_the_call_goes_on()
    {
        // T-662: "Four hours or 1.5 GB. When this limit is reached, the recording ends and automatically restarts."
        var tenant = "rl-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var recorderId = "rec-" + Guid.NewGuid().ToString("N")[..6];
        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        IReadOnlyList<Guid>? has = null; // the recordings the recorder says it has
        await using var alive = await AliveAsync(valkey, () => new MediaNodeInfo("node-0rl", "wss://node-0rl.media.test/media/ws", 0, 300, DateTimeOffset.UtcNow,
            "ws://media-rl:8080"),
            () => new RecorderInfo(recorderId, 0, 10, DateTimeOffset.UtcNow, has));
        // Other tests' recorders may be live too: listen to every recorder and keep this call's commands.
        var commands = new ConcurrentQueue<RecorderCommand>();
        var callId = Guid.Empty;
        await valkey.GetSubscriber().SubscribeAsync(RedisChannel.Pattern(RecorderProtocol.ControlChannelFor("*")), (_, value) =>
        {
            var command = JsonSerializer.Deserialize<RecorderCommand>(value.ToString(), RecorderProtocol.Json)!;
            if (command.CallId == callId) commands.Enqueue(command);
        });
        async Task<RecorderCommand> NextAsync()
        {
            for (var i = 0; i < 1200 && commands.IsEmpty; i++) await Task.Delay(25);
            commands.TryDequeue(out var command).Should().BeTrue("the recorder was told");
            return command!;
        }

        var chat = (await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Long day", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(9), timeZone = "UTC", invitees = Array.Empty<object>(),
        }))).GetProperty("meeting").GetProperty("conversationId").GetGuid();
        callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }))).GetProperty("id").GetGuid();
        await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/recording", new { on = true }));
        var first = await NextAsync();

        var manifest = """{"version":1,"durationMs":14400000,"streams":[]}""";
        await valkey.GetSubscriber().PublishAsync(RedisChannel.Literal(RecorderProtocol.EventsChannel), JsonSerializer.Serialize(
            new RecorderEvent(RecorderProtocol.Version, RecordingOutcome.Ready, first.RecordingId, first.TenantId, 14_400_000, manifest, Continues: true),
            RecorderProtocol.Json));
        for (var i = 0; i < 200; i++)
        {
            var status = (RecordingStatus)(await DataAsync(await org.Client.GetAsync($"/api/v1/recordings/{first.RecordingId}"))).GetProperty("status").GetInt32();
            if (status == RecordingStatus.Ready) break;
            await Task.Delay(25);
        }

        ((RecordingStatus)(await DataAsync(await org.Client.GetAsync($"/api/v1/recordings/{first.RecordingId}"))).GetProperty("status").GetInt32())
            .Should().Be(RecordingStatus.Ready);
        var next = await NextAsync();
        (next.Action, next.CallId).Should().Be((RecorderAction.Start, callId));
        next.RecordingId.Should().NotBe(first.RecordingId, "a separate recording takes over");
        (await DataAsync(await org.Client.GetAsync($"/api/v1/calls/{callId}"))).GetProperty("recording").GetBoolean().Should().BeTrue();

        async Task EndedAsync(Guid recording, RecordingStatus expected)
        {
            for (var i = 0; i < 1000; i++)
            {
                if ((RecordingStatus)(await DataAsync(await org.Client.GetAsync($"/api/v1/recordings/{recording}"))).GetProperty("status").GetInt32() == expected) return;
                await Task.Delay(25);
            }

            Assert.Fail($"the recording did not become {expected}");
        }

        // BUG-233: said while no API listened (nothing was announced): dealt with all the same, and only once.
        await valkey.GetDatabase().HashSetAsync(RecorderProtocol.Reports, next.RecordingId.ToString("N"), JsonSerializer.Serialize(
            new RecorderEvent(RecorderProtocol.Version, RecordingOutcome.Ready, next.RecordingId, next.TenantId, 60_000, manifest, Continues: true), RecorderProtocol.Json));
        await EndedAsync(next.RecordingId, RecordingStatus.Ready);
        var third = await NextAsync();
        for (var i = 0; i < 200 && await valkey.GetDatabase().HashExistsAsync(RecorderProtocol.Reports, next.RecordingId.ToString("N")); i++) await Task.Delay(25);
        (await valkey.GetDatabase().HashExistsAsync(RecorderProtocol.Reports, next.RecordingId.ToString("N"))).Should().BeFalse();

        // Its recorder crashed: a recording that is in no recorder's list ends, and another takes over; one that is in a list stays.
        var worker = stack.Api.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<RecordingEventsWorker>().Single();
        var (scope, db) = stack.Db();
        await using (scope)
        {
            await db.Recordings.IgnoreQueryFilters().Where(r => r.Id == third.RecordingId)
                .ExecuteUpdateAsync(r => r.SetProperty(x => x.CreatedAt, DateTimeOffset.UtcNow.AddMinutes(-10)).SetProperty(x => x.RecorderId, recorderId));
            has = [third.RecordingId];
            await alive.NowAsync();
            await worker.EndLostAsync(CancellationToken.None);
            await worker.EndLostAsync(CancellationToken.None);
            (await db.Recordings.IgnoreQueryFilters().Where(r => r.Id == third.RecordingId).Select(r => r.Status).SingleAsync()).Should().Be(RecordingStatus.Recording);
            has = [];
            await alive.NowAsync();
            await worker.EndLostAsync(CancellationToken.None);
            await worker.EndLostAsync(CancellationToken.None);
        }

        await EndedAsync(third.RecordingId, RecordingStatus.Failed);
        (await NextAsync()).Action.Should().Be(RecorderAction.Start);

        // The recorder was only cut off for a while: when it does say the recording is there, it is.
        await Recorders.SayAsync(valkey, new RecorderEvent(RecorderProtocol.Version, RecordingOutcome.Ready, third.RecordingId, third.TenantId, 60_000, manifest));
        await EndedAsync(third.RecordingId, RecordingStatus.Ready);
    }

    [Fact]
    public async Task A_guest_neither_starts_nor_stops_a_recording()
    {
        // T-726: "Guests can't record meetings."; another organisation, guest or anonymous: "No".
        var tenant = "r12-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var gus = await PersonAsync(tenant, "Gus");
        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        await using var alive = await AliveAsync(valkey, () => new MediaNodeInfo("node-r12", "wss://node-r12.media.test/media/ws", 0, 300, DateTimeOffset.UtcNow,
            "ws://media-r12:8080"),
            () => new RecorderInfo("r12-recorder", 0, 10, DateTimeOffset.UtcNow));
        var chat = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = gus.Id }))).GetProperty("id").GetGuid();
        var callId = (await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        await DataAsync(await ann.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        await DataAsync(await gus.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        var (scope, db) = stack.Db();
        await using (scope)
        {
            await db.Users.IgnoreQueryFilters().Where(u => u.Id == gus.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.IsGuest, true));
        }

        await RefusedAsync(await gus.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/recording", new { on = true }), HttpStatusCode.Forbidden, "recording_forbidden");
        await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/recording", new { on = true }));
        await RefusedAsync(await gus.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/recording", new { on = false }), HttpStatusCode.Forbidden, "recording_forbidden");
    }

    [Fact]
    public async Task A_one_on_one_call_is_recorded_as_the_starters_calling_policy_says()
    {
        // T-637: AllowCloudRecordingForCalls and CallRecordingExpirationDays ("Default is 60 days"), not the meeting policy.
        var tenant = "r11-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        var recorderId = "r11-" + Guid.NewGuid().ToString("N")[..6];
        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        await using var alive = await AliveAsync(valkey, () => new MediaNodeInfo("node-r11", "wss://node-r11.media.test/media/ws", 0, 300, DateTimeOffset.UtcNow,
            "ws://media-r11:8080"),
            () => new RecorderInfo(recorderId, 0, 10, DateTimeOffset.UtcNow));
        var chat = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        var call = await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }));
        call.GetProperty("oneOnOne").GetBoolean().Should().BeTrue();
        var callId = call.GetProperty("id").GetGuid();

        Guid tenantId;
        var (lookupScope, lookupDb) = stack.Db();
        await using (lookupScope)
        {
            tenantId = (await lookupDb.Users.IgnoreQueryFilters().SingleAsync(u => u.Id == ann.Id)).TenantId;
        }

        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            var callsOff = new Policy { Type = PolicyType.Calling, Name = "No call recording", Settings = """{"allowCloudRecordingForCalls":false}""" };
            var meetingsOff = new Policy { Type = PolicyType.Meeting, Name = "No meeting recording", Settings = """{"allowCloudRecording":false}""" };
            db.Policies.AddRange(callsOff, meetingsOff);
            db.PolicyAssignments.Add(new PolicyAssignment { PolicyId = callsOff.Id, UserId = ann.Id, Type = PolicyType.Calling });
            db.PolicyAssignments.Add(new PolicyAssignment { PolicyId = meetingsOff.Id, UserId = ann.Id, Type = PolicyType.Meeting });
            await db.SaveChangesAsync();
            (await DataAsync(await ann.Client.GetAsync("/api/v1/me"))).GetProperty("callRecording").GetBoolean().Should().BeFalse();
            await RefusedAsync(await ann.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/recording", new { on = true }), HttpStatusCode.Forbidden, "recording_disabled");

            // The calling policy allows it: the meeting policy does not matter here, and the recording lives 60 days.
            await db.PolicyAssignments.Where(a => a.UserId == ann.Id && a.Type == PolicyType.Calling).ExecuteDeleteAsync();
        }

        (await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/recording", new { on = true }))).GetProperty("recording").GetBoolean().Should().BeTrue();
        var (readScope, readDb) = stack.Db(tenantId);
        await using (readScope)
        {
            var expires = await readDb.Recordings.Where(r => r.CallId == callId).Select(r => r.ExpiresAt).SingleAsync();
            expires.Should().BeCloseTo(DateTimeOffset.UtcNow.AddDays(60), TimeSpan.FromMinutes(5));
        }
    }

    private static string Pad(string base64Url)
    {
        var s = base64Url.Replace('-', '+').Replace('_', '/');
        return s + new string('=', (4 - s.Length % 4) % 4);
    }

    [Fact]
    public async Task Explicit_recording_consent_mutes_everyone_else_until_they_say_yes()
    {
        // T-768: "all other participants are muted, with their cameras and content-share off"; "The user who initiates recording or
        // transcription is considered to have given consent"; "If a participant responds 'No' ... they have a view-only meeting experience."
        var tenant = "rc-" + Guid.NewGuid().ToString("N")[..10];
        var admin = await PersonAsync(tenant, "Admin", ["Chat.Admin"]);
        var org = await PersonAsync(tenant, "Organiser");
        var ann = await PersonAsync(tenant, "Ann");
        await DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.Meeting, name = "Global", settings = new { explicitRecordingConsent = "Enabled" } }));
        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        await using var alive = await AliveAsync(valkey, () => new MediaNodeInfo("node-rc", "wss://node-rc.media.test/media/ws", 0, 300, DateTimeOffset.UtcNow,
            "ws://media-rc:8080"),
            () => new RecorderInfo("rc-recorder", 0, 10, DateTimeOffset.UtcNow));
        var chat = (await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Consent", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = ann.Id, required = true } },
        }))).GetProperty("meeting").GetProperty("conversationId").GetGuid();
        var callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }))).GetProperty("id").GetGuid();
        await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        await DataAsync(await ann.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        JsonElement Of(JsonElement call, Guid id) => call.GetProperty("participants").EnumerateArray().Single(p => p.GetProperty("userId").GetGuid() == id);

        var recorded = await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/recording", new { on = true }));
        recorded.GetProperty("consentRequired").GetBoolean().Should().BeTrue();
        Of(recorded, org.Id).GetProperty("consentNeeded").GetBoolean().Should().BeFalse("the one who started it agreed");
        Of(recorded, ann.Id).GetProperty("consentNeeded").GetBoolean().Should().BeTrue();
        var annTicket = await DataAsync(await ann.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        ((CallPermissions)annTicket.GetProperty("permissions").GetInt32() & (CallPermissions.Microphone | CallPermissions.Camera | CallPermissions.ScreenShare))
            .Should().Be(CallPermissions.None);

        var no = await DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/recording-consent", new { consent = false }));
        (Of(no, ann.Id).GetProperty("consentNeeded").GetBoolean(), Of(no, ann.Id).GetProperty("recordingConsent").GetBoolean()).Should().Be((true, false));
        var yes = await DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/recording-consent", new { consent = true }));
        Of(yes, ann.Id).GetProperty("consentNeeded").GetBoolean().Should().BeFalse();
        annTicket = await DataAsync(await ann.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        ((CallPermissions)annTicket.GetProperty("permissions").GetInt32() & CallPermissions.Microphone).Should().Be(CallPermissions.Microphone);

        var stopped = await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/recording", new { on = false }));
        stopped.GetProperty("consentRequired").GetBoolean().Should().BeFalse();
        await RefusedAsync(await ann.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/recording-consent", new { consent = true }), HttpStatusCode.Conflict,
            "recording_consent_not_needed");

        // T-769: "The consent choice for each participant is included in the attendance report."
        var tenantId = (await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            db.CallAttendance.Add(new CallAttendance { CallId = callId, UserId = ann.Id, JoinedAt = DateTimeOffset.UtcNow.AddMinutes(-5) });
            await db.SaveChangesAsync();
        }

        (await DataAsync(await org.Client.GetAsync($"/api/v1/calls/{callId}/attendance"))).GetProperty("people").EnumerateArray()
            .Single(p => p.GetProperty("userId").GetGuid() == ann.Id).GetProperty("recordingConsent").GetBoolean().Should().BeTrue();
        var csv = await (await org.Client.GetAsync($"/api/v1/calls/{callId}/attendance.csv")).Content.ReadAsStringAsync();
        csv.Should().Contain(",Recording consent\r\n").And.Contain(",Yes\r\n");
    }
    [Fact]
    public async Task A_live_town_hall_is_kept_for_rewinding_by_those_watching_and_goes_when_it_is_restarted_or_over()
    {
        var tenant = "rew-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        await using var alive = await AliveAsync(valkey, () => new MediaNodeInfo("node-rew", "wss://node-rew.media.test/media/ws", 0, 300, DateTimeOffset.UtcNow,
            "ws://media-rew:8080"), () => new RecorderInfo("rec-rew", 0, 10, DateTimeOffset.UtcNow));
        var commands = new ConcurrentQueue<RecorderCommand>();
        await valkey.GetSubscriber().SubscribeAsync(RedisChannel.Pattern(RecorderProtocol.ControlChannelFor("*")),
            (_, value) => commands.Enqueue(JsonSerializer.Deserialize<RecorderCommand>(value.ToString(), RecorderProtocol.Json)!));
        async Task<RecorderCommand> ToldAsync(Func<RecorderCommand, bool> which)
        {
            for (var i = 0; i < 200 && !commands.Any(which); i++) await Task.Delay(25);
            return commands.First(which);
        }

        var meeting = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/townhalls", new
        {
            title = "All hands", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC", presenterIds = Array.Empty<Guid>(),
            @public = true,
        }));
        var (id, chat, code) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid(), meeting.GetProperty("joinCode").GetString()!);
        foreach (var one in new[] { ann, bob })
        {
            await DataAsync(await one.Client.PostAsJsonAsync($"/api/v1/meetings/by-code/{code}/join", new { }));
        }

        var callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }))).GetProperty("id").GetGuid();
        await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        (await DataAsync(await org.Client.GetAsync($"/api/v1/calls/{callId}/rewind"))).GetProperty("available").GetBoolean().Should().BeFalse("it has not started");

        // Started: a recorder gets the audience's view, in parts.
        await DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{id}/townhall/start", null));
        var start = await ToldAsync(c => c.CallId == callId && c.Action == RecorderAction.Start);
        (start.PartSeconds, start.Url).Should().Be((Rewinds.PartSeconds, "ws://media-rew:8080/media/record"));
        var claims = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(Pad(start.Ticket!.Split('.')[1])))).RootElement;
        claims.EnumerateObject().Should().Contain(c => c.Value.ValueKind == JsonValueKind.Number
            && c.Value.GetInt64() == (long)(CallPermissions.Record | CallPermissions.AsAudience));
        (await DataAsync(await org.Client.GetAsync($"/api/v1/calls/{callId}"))).GetProperty("recording").GetBoolean().Should().BeFalse("it is not a recording");

        await DataAsync(await ann.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        var url = $"/api/v1/calls/{callId}/rewind";
        var none = await DataAsync(await ann.Client.GetAsync(url));
        (none.GetProperty("available").GetBoolean(), none.GetProperty("parts").GetArrayLength()).Should().Be((true, 0));

        // What the recorder stores as the event goes on.
        await using var scope = stack.Api.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<BlueChat.Infrastructure.Storage.IObjectStore>();
        var bucket = scope.ServiceProvider.GetRequiredService<BlueChat.Infrastructure.Configuration.BcSettings>().RecordingsBucket;
        async Task KeepAsync(RecorderCommand command)
        {
            string Key(string file) => RecorderProtocol.ObjectKey(command.TenantId, command.RecordingId, file);
            var manifest = new RecordingManifest(1, DateTimeOffset.UtcNow, 20_000, [new RecordedStream("audio-x", "audio", "x", "audio-x.webm", 0, 20_000, 1000)], []);
            await store.PutAsync(bucket, Key("part-0/audio-x.webm"), "voices"u8.ToArray(), "video/webm", default);
            await store.PutAsync(bucket, Key("part-0/manifest.json"), JsonSerializer.SerializeToUtf8Bytes(manifest), "application/json", default);
            await store.PutAsync(bucket, Key(RewindIndex.File), JsonSerializer.SerializeToUtf8Bytes(
                new RewindIndex(1, DateTimeOffset.UtcNow, [new RewindPart(0, 0, 20_000)]), RecorderProtocol.Json), "application/json", default);
        }

        await KeepAsync(start);
        (await DataAsync(await ann.Client.GetAsync(url))).GetProperty("parts")[0].GetProperty("durationMs").GetInt64().Should().Be(20_000);
        (await ann.Client.GetFromJsonAsync<JsonElement>($"{url}/0/manifest.json")).GetProperty("streams")[0].GetProperty("file").GetString().Should().Be("audio-x.webm");
        (await ann.Client.GetStringAsync($"{url}/0/audio-x.webm")).Should().Be("voices");
        (await ann.Client.GetAsync($"{url}/1/manifest.json")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ann.Client.GetAsync($"{url}/0/..%2Findex.json")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Only those who are in it: Bob has not come in yet.
        await RefusedAsync(await bob.Client.GetAsync(url), HttpStatusCode.NotFound, "call_not_found");
        await RefusedAsync(await bob.Client.GetAsync($"{url}/0/audio-x.webm"), HttpStatusCode.NotFound, "call_not_found");

        // Someone without an account watches it too, with their pass.
        var anon = stack.Client(language: "en");
        var pass = (await DataAsync(await anon.PostAsJsonAsync($"/api/v1/guest/meetings/{code}/join", new { name = "Viewer" }))).GetProperty("pass").GetString()!;
        async Task<HttpResponseMessage> GuestAsync(string path, string? with)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/guest/calls/" + callId + path);
            if (with is not null) request.Headers.Add(GuestPasses.Header, with);
            return await anon.SendAsync(request);
        }

        (await DataAsync(await GuestAsync("/rewind", pass))).GetProperty("parts").GetArrayLength().Should().Be(1);
        (await (await GuestAsync("/rewind/0/audio-x.webm", pass)).Content.ReadAsStringAsync()).Should().Be("voices");
        (await GuestAsync("/rewind", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Restarted: what was kept is nobody's any more, and the new start is kept anew.
        await DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{id}/townhall/restart", null));
        await ToldAsync(c => c.RecordingId == start.RecordingId && c.Action == RecorderAction.Stop);
        (await DataAsync(await org.Client.GetAsync(url))).GetProperty("available").GetBoolean().Should().BeFalse();
        (await org.Client.GetAsync($"{url}/0/audio-x.webm")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        await DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{id}/townhall/start", null));
        var again = await ToldAsync(c => c.CallId == callId && c.Action == RecorderAction.Start && c.RecordingId != start.RecordingId);
        (await DataAsync(await org.Client.GetAsync(url))).GetProperty("parts").GetArrayLength().Should().Be(0);

        // Over: told to stop; this recorder went away without deleting anything, so the sweep does.
        await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/end", null));
        await ToldAsync(c => c.RecordingId == again.RecordingId && c.Action == RecorderAction.Stop);
        await RefusedAsync(await org.Client.GetAsync(url), HttpStatusCode.NotFound, "call_not_found");
        var rewinds = scope.ServiceProvider.GetRequiredService<Rewinds>();
        await rewinds.SweepAsync(DateTimeOffset.UtcNow, default);
        (await store.GetAsync(bucket, RecorderProtocol.ObjectKey(start.TenantId, start.RecordingId, RewindIndex.File), default)).Should().NotBeNull("the recorder has a moment to do it");
        await rewinds.SweepAsync(DateTimeOffset.UtcNow + Rewinds.LeftBehindAfter + TimeSpan.FromMinutes(1), default);
        foreach (var file in new[] { RewindIndex.File, "part-0/manifest.json", "part-0/audio-x.webm" })
        {
            (await store.GetAsync(bucket, RecorderProtocol.ObjectKey(start.TenantId, start.RecordingId, file), default)).Should().BeNull();
        }

        var (check, db) = stack.Db();
        await using (check)
        {
            (await db.Rewinds.IgnoreQueryFilters().CountAsync(r => r.CallId == callId)).Should().Be(0);
        }
    }

    [Fact]
    public async Task A_town_hall_whose_organisation_does_not_record_them_is_not_kept_and_one_that_started_without_a_recorder_is_kept_once_there_is_one()
    {
        var tenant = "rwn-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        var busy = true;
        await using var alive = await AliveAsync(valkey, () => new MediaNodeInfo("node-rwn", "wss://node-rwn.media.test/media/ws", 0, 300, DateTimeOffset.UtcNow,
            "ws://media-rwn:8080"), () => new RecorderInfo("rec-rwn", busy ? 10 : 0, 10, DateTimeOffset.UtcNow));
        var meeting = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/townhalls", new
        {
            title = "Quarter", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC", presenterIds = Array.Empty<Guid>(), @public = false,
        }));
        var (id, chat) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid());
        var callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }))).GetProperty("id").GetGuid();
        await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        await DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{id}/townhall/start", null));
        async Task<bool> KeptAsync() => (await DataAsync(await org.Client.GetAsync($"/api/v1/calls/{callId}/rewind"))).GetProperty("available").GetBoolean();
        (await KeptAsync()).Should().BeFalse("no recorder has room; the event goes on all the same");

        // The organisation has them not recorded: not kept either, whoever is free (set first: the server sweeps by itself too).
        var admin = await PersonAsync(tenant, "Admin", ["Chat.Admin"]);
        var policy = (await DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/admin/policies", new
        {
            type = (int)PolicyType.LiveEvents, name = "Not recorded", settings = new { recordingForTownhall = false },
        }))).GetProperty("id").GetGuid();
        await DataAsync(await admin.Client.PostAsJsonAsync($"/api/v1/admin/policies/{policy}/assignments", new { userIds = new[] { org.Id } }));
        busy = false;
        await alive.NowAsync();
        await SweepAsync();
        (await KeptAsync()).Should().BeFalse();

        await DataAsync(await admin.Client.PutAsJsonAsync($"/api/v1/admin/policies/{policy}", new { type = (int)PolicyType.LiveEvents, name = "Recorded", settings = new { recordingForTownhall = true } }));
        await SweepAsync();
        (await KeptAsync()).Should().BeTrue();

        async Task SweepAsync()
        {
            await using var scope = stack.Api.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<Rewinds>().SweepAsync(DateTimeOffset.UtcNow, default);
        }
    }
}
