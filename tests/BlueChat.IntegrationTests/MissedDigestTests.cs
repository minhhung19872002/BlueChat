using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Infrastructure.Activity;
using BlueChat.TestSupport;
using Microsoft.Extensions.DependencyInjection;

namespace BlueChat.IntegrationTests;

/// <summary>Missed activity emails (T-097, docs/00 D28) through BlueChat's own SMTP client into Mailpit.</summary>
[Collection(StackCollection.Name)]
public sealed class MissedDigestTests(StackFixture stack)
{
    [Fact]
    public async Task Someone_away_gets_one_email_per_interval_with_what_they_missed()
    {
        var tenant = "md-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann", null);
        var benEmail = $"ben.{Guid.NewGuid():N}@acme.test";
        var ben = await PersonAsync(tenant, "Bến Thành", benEmail);
        var chat = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = ben.Id }))).GetProperty("id").GetGuid();
        await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new
        {
            clientMessageId = Guid.CreateVersion7(), text = "x", html = $"""<p><span data-type="mention" data-id="{ben.Id}">@Ben</span> .dòng bắt đầu bằng dấu chấm</p>""",
        }));

        // Too fresh at first (15 minutes' grace); later it goes, once per hour.
        await RunAsync(DateTimeOffset.UtcNow);
        (await InboxAsync(benEmail)).Should().BeEmpty();
        await RunAsync(DateTimeOffset.UtcNow.AddMinutes(20));
        var mail = (await InboxAsync(benEmail)).Should().ContainSingle().Subject;
        mail.GetProperty("Subject").GetString().Should().Be("New activity in BlueChat: 1");
        var full = await MessageAsync(mail.GetProperty("ID").GetString()!);
        full.GetProperty("Text").GetString().Should().Contain("Ann mentioned you").And.Contain("@Bến Thành .dòng bắt đầu bằng dấu chấm")
            .And.Contain($"https://bluechat.test/chat?c={chat}")
            .And.Contain("Chats with unread messages: 1", "the chat Ben has not read is counted beside the feed (T-097)");
        full.GetProperty("HTML").GetString().Should().Contain("Ann mentioned you");
        full.GetProperty("From").GetProperty("Address").GetString().Should().Be("no-reply@bluechat.test");
        full.GetProperty("To")[0].GetProperty("Name").GetString().Should().BeEmpty();
        await RunAsync(DateTimeOffset.UtcNow.AddMinutes(40));
        (await InboxAsync(benEmail)).Should().ContainSingle();

        // "Off" stops them.
        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync("/api/v1/me/settings", new { missedActivityEmail = "off" }));
        await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new
        {
            clientMessageId = Guid.CreateVersion7(), text = "x", html = $"""<p><span data-type="mention" data-id="{ben.Id}">@Ben</span> lần hai</p>""",
        }));
        await RunAsync(DateTimeOffset.UtcNow.AddHours(2));
        (await InboxAsync(benEmail)).Should().ContainSingle();
        (await ben.Client.PutAsJsonAsync("/api/v1/me/settings", new { missedActivityEmail = "weekly" })).StatusCode.Should().Be(System.Net.HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task In_a_meeting_hiding_attendee_names_the_email_names_another_attendee_only_as_one()
    {
        // T-509 (Microsoft Support "Hide attendee names in Microsoft Teams meetings and webinars", read 2026-12-14).
        var tenant = "md-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann", null);
        var benEmail = $"ben.{Guid.NewGuid():N}@acme.test";
        var ben = await PersonAsync(tenant, "Ben", benEmail);
        var cat = await PersonAsync(tenant, "Catalina", null);
        var meeting = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Forum", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = ben.Id, required = true }, new { userId = cat.Id, required = true } },
        }))).GetProperty("meeting");
        var chat = meeting.GetProperty("conversationId").GetGuid();
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting.GetProperty("id").GetGuid()}/options", new
        {
            lobbyBypass = "Organization", presenters = "Specific", presenterIds = Array.Empty<Guid>(), attendeeMic = true, attendeeCamera = true,
            chat = "On", reactions = true, recordAutomatically = false, locked = false, hideAttendeeNames = true, allowForwarding = true,
        }));
        var fromBen = await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.CreateVersion7(), text = "Hi" }));
        await StackFixture.DataAsync(await cat.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages/{fromBen.GetProperty("id").GetGuid()}/reactions", new { emoji = "👍" }));
        await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new
        {
            clientMessageId = Guid.CreateVersion7(), text = "x",
            html = $"""<p><span data-type="mention" data-id="everyone">@everyone</span> ask <span data-type="mention" data-id="{cat.Id}">@Catalina</span></p>""",
        }));

        await RunAsync(DateTimeOffset.UtcNow.AddMinutes(20));
        // Mailpit indexes a delivered mail for search a moment later when the machine is busy; the meeting's invitation may be there first.
        async Task<List<JsonElement>> DigestsAsync() => (await InboxAsync(benEmail)).Where(m => !m.GetProperty("Subject").GetString()!.StartsWith("Invitation", StringComparison.Ordinal)).ToList();
        for (var i = 0; i < 50 && (await DigestsAsync()).Count == 0; i++) await Task.Delay(200);
        var mail = (await DigestsAsync()).Should().ContainSingle().Subject;
        var text = (await MessageAsync(mail.GetProperty("ID").GetString()!)).GetProperty("Text").GetString();
        text.Should().Contain("@everyone ask @Attendee").And.Contain("Attendee").And.NotContain("Catalina").And.Contain("Ann");
    }

    [Fact]
    public async Task Another_time_proposed_by_someone_invited_by_email_is_named_by_their_address()
    {
        // T-1010: they have no name here, and the entry carries their address.
        var address = $"org.{Guid.NewGuid():N}@acme.test";
        var tenant = "md-" + Guid.NewGuid().ToString("N")[..10];
        var organiser = await PersonAsync(tenant, "Ann", address);
        var ben = await PersonAsync(tenant, "Ben", null);
        // The entry is shown to people of its chat, as a meeting's is.
        var chat = (await StackFixture.DataAsync(await organiser.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = ben.Id }))).GetProperty("id").GetGuid();
        await using (var scope = stack.Api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BlueChat.Infrastructure.Persistence.BlueChatDbContext>();
            var tenantId = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleAsync(
                Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.IgnoreQueryFilters(db.Users).Where(u => u.Id == organiser.Id).Select(u => u.TenantId));
            db.ActivityItems.Add(new BlueChat.Domain.ActivityItem { TenantId = tenantId, UserId = organiser.Id, Kind = BlueChat.Domain.ActivityKind.MeetingResponse,
                ConversationId = chat, Detail = "5|Planning", Preview = "guest@partner.test" });
            await db.SaveChangesAsync();
        }

        await RunAsync(DateTimeOffset.UtcNow.AddMinutes(20));
        var mail = (await InboxAsync(address)).Should().ContainSingle().Subject;
        (await MessageAsync(mail.GetProperty("ID").GetString()!)).GetProperty("Text").GetString().Should().Contain("- guest@partner.test proposed another time for: Planning");
    }

    [Fact]
    public void Every_kind_of_entry_has_words_in_pushes_and_emails()
    {
        // BUG-358: a kind without them showed its key.
        foreach (var language in new[] { "en", "vi" })
        {
            var culture = System.Globalization.CultureInfo.GetCultureInfo(language);
            var keys = Enum.GetValues<BlueChat.Domain.ActivityKind>().Select(kind => ActivityWords.Of(kind, null, "x").Key)
                .Concat(Enumerable.Range(1, ActivityFeed.ProposedAnswer).Select(answer => ActivityWords.Of(BlueChat.Domain.ActivityKind.MeetingResponse, null, $"{answer}|x").Key))
                .Append(ActivityWords.Of(BlueChat.Domain.ActivityKind.Mention, Guid.NewGuid(), "x").Key);
            keys.Should().OnlyContain(key => BlueChat.Infrastructure.Localization.JsonStringLocalizerFactory.Get(key, culture) != key);
        }
    }

    [Fact]
    public void Entries_outside_chats_and_channels_open_where_the_feed_opens_them()
    {
        // BUG-359: a shared recap, a shared recording and a delegation used to open an empty team.
        var id = Guid.NewGuid();
        ActivityPlaces.Path(BlueChat.Domain.ActivityKind.RecapShared, id, null).Should().Be($"/calendar?recap={id}");
        ActivityPlaces.Path(BlueChat.Domain.ActivityKind.RecapAccessRequested, id, null).Should().Be($"/calendar?recap={id}");
        ActivityPlaces.Path(BlueChat.Domain.ActivityKind.RecordingShared, null, id).Should().Be($"/recordings/{id}");
        ActivityPlaces.Path(BlueChat.Domain.ActivityKind.Mention, id, null).Should().Be($"/calendar?notes={id}");
        ActivityPlaces.Path(BlueChat.Domain.ActivityKind.MeetingInvite, id, null).Should().Be("/calendar");
        ActivityPlaces.Path(BlueChat.Domain.ActivityKind.AddedAsDelegate, null, null).Should().Be("/settings");
        ActivityPlaces.Path(BlueChat.Domain.ActivityKind.Mention, null, null).Should().BeNull();
    }

    [Fact]
    public async Task Everyone_waiting_gets_a_turn_page_after_page()
    {
        var tenant = "md-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann", null);
        var addresses = new List<string>();
        var people = new List<Person>();
        for (var index = 0; index < 3; index++)
        {
            var address = $"p{index}.{Guid.NewGuid():N}@acme.test";
            addresses.Add(address);
            people.Add(await PersonAsync(tenant, $"Người {index}", address));
        }

        var group = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/group",
            new { title = "Ca", participantIds = people.Select(person => person.Id).ToArray() }))).GetProperty("id").GetGuid();
        await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{group}/messages", new
        {
            clientMessageId = Guid.CreateVersion7(), text = "x", html = """<p><span data-type="mention" data-id="everyone">@everyone</span> họp</p>""",
        }));

        // One person per page: all three still get their email in one pass.
        var services = stack.Api.Services;
        var digest = new MissedDigest(services.GetRequiredService<IServiceScopeFactory>(), services.GetRequiredService<BlueChat.Infrastructure.Configuration.BcSettings>(),
            services.GetRequiredService<BlueChat.Infrastructure.Presence.PresenceStore>(), TimeProvider.System,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<MissedDigest>.Instance, pageSize: 1);
        await digest.RunAsync(DateTimeOffset.UtcNow.AddMinutes(20), CancellationToken.None);
        foreach (var address in addresses)
        {
            (await InboxAsync(address)).Should().ContainSingle();
        }
    }

    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(string tenant, string name, string? email)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name, email)), "en");
        return new Person(client, (await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private async Task RunAsync(DateTimeOffset now) =>
        await stack.Api.Services.GetRequiredService<MissedDigest>().RunAsync(now, CancellationToken.None);

    private async Task<List<JsonElement>> InboxAsync(string address)
    {
        using var http = new HttpClient { BaseAddress = stack.MailApi };
        var search = await http.GetFromJsonAsync<JsonElement>($"/api/v1/search?query={Uri.EscapeDataString("to:" + address)}");
        return search.GetProperty("messages").EnumerateArray().ToList();
    }

    private async Task<JsonElement> MessageAsync(string id)
    {
        using var http = new HttpClient { BaseAddress = stack.MailApi };
        return await http.GetFromJsonAsync<JsonElement>($"/api/v1/message/{id}");
    }
}
