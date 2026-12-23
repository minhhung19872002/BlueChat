using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Files;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BlueChat.IntegrationTests;

/// <summary>Regressions for the findings of the independent review of 2026-11-29 (docs/08-so-loi.md).</summary>
[Collection(StackCollection.Name)]
public sealed class ReviewRegressionTests(StackFixture stack)
{
    [Theory]
    [InlineData("run.bat.", "run.bat")]
    [InlineData("tool.ps1 . ", "tool.ps1")]
    public async Task A_trailing_dot_or_space_does_not_get_a_script_past_the_block_list(string name, string stored)
    {
        var (alice, _, chat) = await DirectChatAsync();
        var id = await UploadAsync(alice.Client, chat, name, Encoding.UTF8.GetBytes("echo hi"));
        var info = await StackFixture.DataAsync(await alice.Client.GetAsync($"/api/v1/files/{id}"));
        info.GetProperty("name").GetString().Should().Be(stored);
        info.GetProperty("status").GetInt32().Should().Be((int)FileStatus.Blocked);
    }

    [Fact]
    public async Task A_very_long_extension_is_cut_instead_of_failing()
    {
        var (alice, _, chat) = await DirectChatAsync();
        var response = await CreateRawAsync(alice.Client, chat, "a." + new string('x', 300), 3);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task A_quote_of_a_message_outside_the_readers_history_window_is_not_shown()
    {
        var tenant = "rev-" + Guid.NewGuid().ToString("N")[..10];
        var alice = await PersonAsync(tenant, "Alice");
        var bob = await PersonAsync(tenant, "Bob");
        var carol = await PersonAsync(tenant, "Carol");
        var dave = await PersonAsync(tenant, "Dave");
        var group = (await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync("/api/v1/chats/group",
            new { title = "Window", participantIds = new[] { bob.Id, carol.Id } }))).GetProperty("id").GetGuid();
        var secret = (await SendAsync(alice.Client, group, "before Dave joined", null)).GetProperty("id").GetGuid();
        await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{group}/members",
            new { userIds = new[] { dave.Id }, history = 0 }));
        await SendAsync(bob.Client, group, "answer", secret);

        var forDave = (await StackFixture.DataAsync(await dave.Client.GetAsync($"/api/v1/chats/{group}/messages"))).GetProperty("messages");
        var reply = forDave.EnumerateArray().Single(message => message.GetProperty("bodyText").GetString() == "answer");
        reply.GetProperty("replyTo").ValueKind.Should().Be(JsonValueKind.Null);
        var changes = (await StackFixture.DataAsync(await dave.Client.GetAsync($"/api/v1/chats/{group}/changes?after=0"))).GetProperty("messages");
        changes.EnumerateArray().Single(message => message.GetProperty("bodyText").GetString() == "answer")
            .GetProperty("replyTo").ValueKind.Should().Be(JsonValueKind.Null);

        var forCarol = (await StackFixture.DataAsync(await carol.Client.GetAsync($"/api/v1/chats/{group}/messages"))).GetProperty("messages");
        forCarol.EnumerateArray().Single(message => message.GetProperty("bodyText").GetString() == "answer")
            .GetProperty("replyTo").GetProperty("preview").GetString().Should().Be("before Dave joined");
    }

    [Fact]
    public async Task Cleanup_keeps_a_long_upload_that_is_still_active()
    {
        var (alice, _, chat) = await DirectChatAsync();
        var id = await CreateAsync(alice.Client, chat, "slow.bin", 100);
        await PatchAsync(alice.Client, id, 0, new byte[10]);
        var (scope, db) = stack.Db();
        await using (scope)
        {
            await db.Files.IgnoreQueryFilters().Where(file => file.Id == id)
                .ExecuteUpdateAsync(update => update.SetProperty(file => file.CreatedAt, DateTimeOffset.UtcNow.AddDays(-3)));
        }

        await using (var cleanupScope = stack.Api.Services.CreateAsyncScope())
        {
            await cleanupScope.ServiceProvider.GetRequiredService<FileCleanup>().RunAsync(DateTimeOffset.UtcNow.AddHours(1), CancellationToken.None);
        }

        (await PatchAsync(alice.Client, id, 10, new byte[90])).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Reading_done_while_receipts_were_off_is_not_shown_after_turning_them_on()
    {
        var (alice, bob, chat) = await DirectChatAsync();
        var sent = await SendAsync(alice.Client, chat, "seen?", null);
        await SetReceiptsAsync(bob.Client, false);
        await StackFixture.DataAsync(await bob.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/read", new { sequence = sent.GetProperty("sequence").GetInt64() }));
        await SetReceiptsAsync(bob.Client, true);

        (await StackFixture.DataAsync(await alice.Client.GetAsync($"/api/v1/chats/{chat}/receipts"))).GetProperty("seenUpTo").GetInt64().Should().Be(0);
        (await StackFixture.DataAsync(await alice.Client.GetAsync($"/api/v1/chats/{chat}/messages/{sent.GetProperty("id").GetGuid()}/read-by")))
            .GetArrayLength().Should().Be(0);

        // Reading again with receipts on shows it.
        await StackFixture.DataAsync(await bob.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/read", new { sequence = sent.GetProperty("sequence").GetInt64() }));
        (await StackFixture.DataAsync(await alice.Client.GetAsync($"/api/v1/chats/{chat}/receipts"))).GetProperty("seenUpTo").GetInt64()
            .Should().Be(sent.GetProperty("sequence").GetInt64());
    }

    [Fact]
    public async Task Concurrent_moves_of_one_chat_into_sections_end_in_one_section_without_errors()
    {
        var (alice, _, chat) = await DirectChatAsync();
        var sections = new List<Guid>();
        for (var i = 0; i < 4; i++)
        {
            sections.Add((await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync("/api/v1/chats/sections", new { name = $"S{i}" }))).GetProperty("id").GetGuid());
        }

        var responses = await Task.WhenAll(sections.Select(section => alice.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/section", new { sectionId = section })));
        responses.Should().OnlyContain(response => response.StatusCode == HttpStatusCode.OK);
        var listed = await StackFixture.DataAsync(await alice.Client.GetAsync("/api/v1/chats/sections"));
        listed.EnumerateArray().Sum(section => section.GetProperty("conversationIds").GetArrayLength()).Should().Be(1);
    }

    [Fact]
    public async Task Local_time_offsets_and_nul_characters_are_handled_without_server_errors()
    {
        var (alice, _, chat) = await DirectChatAsync();
        var until = DateTimeOffset.UtcNow.AddHours(3).ToOffset(TimeSpan.FromHours(7));
        (await alice.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/mute", new { until })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await alice.Client.GetAsync($"/api/v1/chats/saved?before={Uri.EscapeDataString(until.ToString("o"))}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await alice.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/draft", new { text = "x", html = "<p>a\u0000b</p>" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Editing_a_rich_scheduled_message_as_plain_text_replaces_the_rich_body()
    {
        var (alice, bob, chat) = await DirectChatAsync();
        var at = DateTimeOffset.UtcNow.AddHours(1);
        var id = (await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/scheduled",
            new { text = "old", html = "<p><strong>old</strong></p>", sendAt = at }))).GetProperty("id").GetGuid();
        await StackFixture.DataAsync(await alice.Client.PutAsJsonAsync($"/api/v1/chats/scheduled/{id}", new { text = "new", sendAt = at }));
        await using (var scope = stack.Api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<BlueChat.Infrastructure.Chat.ScheduledSender>().ProcessDueAsync(at, CancellationToken.None);
        }

        var messages = (await StackFixture.DataAsync(await bob.Client.GetAsync($"/api/v1/chats/{chat}/messages"))).GetProperty("messages");
        messages[0].GetProperty("bodyText").GetString().Should().Be("new");
    }

    [Fact]
    public async Task Rescheduling_with_the_returned_html_keeps_the_formatting()
    {
        var (alice, bob, chat) = await DirectChatAsync();
        var at = DateTimeOffset.UtcNow.AddHours(1);
        await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/scheduled",
            new { text = "bold", html = "<p><strong>bold</strong></p>", sendAt = at }));
        var listed = (await StackFixture.DataAsync(await alice.Client.GetAsync($"/api/v1/chats/{chat}/scheduled")))[0];
        listed.GetProperty("html").GetString().Should().Contain("<strong>");

        var later = at.AddHours(1);
        await StackFixture.DataAsync(await alice.Client.PutAsJsonAsync($"/api/v1/chats/scheduled/{listed.GetProperty("id").GetGuid()}",
            new { text = "bold", sendAt = later, html = listed.GetProperty("html").GetString() }));
        await using (var scope = stack.Api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<BlueChat.Infrastructure.Chat.ScheduledSender>().ProcessDueAsync(later, CancellationToken.None);
        }

        var messages = (await StackFixture.DataAsync(await bob.Client.GetAsync($"/api/v1/chats/{chat}/messages"))).GetProperty("messages");
        messages[0].GetProperty("bodyHtml").GetString().Should().Contain("<strong>bold</strong>");
    }

    [Fact]
    public async Task A_draft_save_that_arrives_after_the_send_does_not_bring_the_draft_back()
    {
        var (alice, _, chat) = await DirectChatAsync();
        const string tab = "tab-1";
        await StackFixture.DataAsync(await alice.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/draft", new { text = "hel", revision = 1, device = tab }));
        await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "hello", draftRevision = 3, draftDevice = tab }));
        // The save of "hello" (revision 2) was still on its way and lands now.
        await StackFixture.DataAsync(await alice.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/draft", new { text = "hello", revision = 2, device = tab }));
        (await StackFixture.DataAsync(await alice.Client.GetAsync("/api/v1/chats/drafts"))).GetArrayLength().Should().Be(0);

        // New typing afterwards is a real draft again.
        await StackFixture.DataAsync(await alice.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/draft", new { text = "next", revision = 4, device = tab }));
        (await StackFixture.DataAsync(await alice.Client.GetAsync("/api/v1/chats/drafts")))[0].GetProperty("text").GetString().Should().Be("next");
    }

    [Fact]
    public async Task Forwarding_into_a_chat_keeps_the_draft_written_there()
    {
        var (alice, bob, chat) = await DirectChatAsync();
        var source = await SendAsync(bob.Client, chat, "forward me", null);
        var self = (await StackFixture.DataAsync(await alice.Client.PostAsync("/api/v1/chats/self", null))).GetProperty("id").GetGuid();
        await StackFixture.DataAsync(await alice.Client.PutAsJsonAsync($"/api/v1/chats/{self}/draft", new { text = "half written", revision = 1, device = "tab" }));
        await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{self}/messages", new
        {
            clientMessageId = Guid.CreateVersion7(), text = "FYI", draftDevice = "tab",
            forward = new[] { new { conversationId = chat, messageId = source.GetProperty("id").GetGuid() } },
        }));
        (await StackFixture.DataAsync(await alice.Client.GetAsync("/api/v1/chats/drafts")))[0].GetProperty("text").GetString().Should().Be("half written");
    }

    [Fact]
    public async Task A_late_save_stays_stale_after_another_tab_wrote_the_draft()
    {
        var (alice, _, chat) = await DirectChatAsync();
        await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "sent from A", draftRevision = 7, draftDevice = "A" }));
        await StackFixture.DataAsync(await alice.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/draft", new { text = "typed on B", revision = 1, device = "B" }));
        // A's save of revision 6 was still in flight.
        await StackFixture.DataAsync(await alice.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/draft", new { text = "sent from A", revision = 6, device = "A" }));
        (await StackFixture.DataAsync(await alice.Client.GetAsync("/api/v1/chats/drafts")))[0].GetProperty("text").GetString().Should().Be("typed on B");
    }

    [Fact]
    public async Task Pins_can_be_reordered_while_one_pinned_chat_is_hidden()
    {
        var tenant = "rev-" + Guid.NewGuid().ToString("N")[..10];
        var alice = await PersonAsync(tenant, "Alice");
        var chats = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            var other = await PersonAsync(tenant, $"P{i}");
            var chat = (await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = other.Id }))).GetProperty("id").GetGuid();
            await StackFixture.DataAsync(await alice.Client.PutAsync($"/api/v1/chats/{chat}/pin", null));
            chats.Add(chat);
        }

        await StackFixture.DataAsync(await alice.Client.PutAsync($"/api/v1/chats/{chats[2]}/hidden", null));
        // The list shows two pins; the client reorders just those.
        await StackFixture.DataAsync(await alice.Client.PutAsJsonAsync("/api/v1/chats/pins", new { conversationIds = new[] { chats[1], chats[0] } }));
        var all = (await StackFixture.DataAsync(await alice.Client.GetAsync("/api/v1/chats?includeHidden=true"))).EnumerateArray()
            .ToDictionary(chat => chat.GetProperty("id").GetGuid(), chat => chat.GetProperty("pinnedOrder").GetInt32());
        all[chats[1]].Should().Be(0);
        all[chats[0]].Should().Be(1);
        all[chats[2]].Should().Be(2);
        (await alice.Client.PutAsJsonAsync("/api/v1/chats/pins", new { conversationIds = new[] { chats[1] } })).StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task The_new_message_event_carries_the_message_in_camel_case()
    {
        var (alice, bob, chat) = await DirectChatAsync();
        await using var valkey = await StackExchange.Redis.ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        var received = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        await valkey.GetSubscriber().SubscribeAsync(BlueChat.Infrastructure.Realtime.ValkeyUserEventPublisher.ChannelFor(bob.Id), (_, value) =>
        {
            var userEvent = JsonSerializer.Deserialize<BlueChat.Infrastructure.Realtime.UserEvent>((byte[])value!,
                BlueChat.Infrastructure.Realtime.ValkeyUserEventPublisher.Json)!;
                if (userEvent.UserId != bob.Id) return; // shard channel: other users' events too (BUG-060)
            if (userEvent.Type == "chat.message.created")
            {
                received.TrySetResult(userEvent.Payload);
            }
        });
        var sent = await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "hello", importance = 2 }));
        var payload = await received.Task.WaitAsync(TimeSpan.FromSeconds(15));
        var message = payload.GetProperty("message");
        message.GetProperty("sequence").GetInt64().Should().Be(sent.GetProperty("sequence").GetInt64());
        message.GetProperty("senderId").GetGuid().Should().Be(alice.Id);
        message.GetProperty("kind").GetInt32().Should().Be(0);
        message.GetProperty("importance").GetInt32().Should().Be(2, "the urgent sound depends on it (BUG-205)");
        payload.GetProperty("inChannel").GetBoolean().Should().BeFalse();
        message.TryGetProperty("sentAt", out _).Should().BeTrue();
        message.TryGetProperty("bodyHtml", out _).Should().BeFalse("the body travels through the change feed");
    }

    [Fact]
    public async Task The_event_of_the_largest_message_stays_far_below_the_gateway_limit()
    {
        var (alice, bob, chat) = await DirectChatAsync();
        await using var valkey = await StackExchange.Redis.ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        var size = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        await valkey.GetSubscriber().SubscribeAsync(BlueChat.Infrastructure.Realtime.ValkeyUserEventPublisher.ChannelFor(bob.Id), (_, value) =>
        {
            var bytes = (byte[])value!;
            var userEvent = JsonSerializer.Deserialize<BlueChat.Infrastructure.Realtime.UserEvent>(bytes, BlueChat.Infrastructure.Realtime.ValkeyUserEventPublisher.Json)!;
            if (userEvent.UserId != bob.Id) return; // shard channel: other users' events too (BUG-060)
            if (userEvent.Type == "chat.message.created")
            {
                size.TrySetResult(bytes.Length);
            }
        });
        // About the longest HTML the server accepts, in Vietnamese with markup that JSON escapes.
        var html = "<p>" + string.Concat(Enumerable.Repeat("<strong><em><u><s>Đặng</s></u></em></strong> ", 2_200)) + "</p>";
        html.Length.Should().BeLessThan(BlueChat.Infrastructure.Chat.MessageContent.MaxHtmlLength);
        await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "long", html }));
        (await size.Task.WaitAsync(TimeSpan.FromSeconds(15))).Should().BeLessThan(4 * 1024);
    }

    [Fact]
    public async Task A_message_cannot_be_changed_outside_the_message_store()
    {
        var (alice, _, chat) = await DirectChatAsync();
        var sent = await SendAsync(alice.Client, chat, "original", null);
        var (scope, db) = stack.Db();
        await using (scope)
        {
            var message = await db.Messages.IgnoreQueryFilters().SingleAsync(item => item.Id == sent.GetProperty("id").GetGuid());
            message.BodyText = "rewritten";
            var saving = () => db.SaveChangesAsync();
            await saving.Should().ThrowAsync<InvalidOperationException>().WithMessage("*IMessageStore*");
        }

        var messages = (await StackFixture.DataAsync(await alice.Client.GetAsync($"/api/v1/chats/{chat}/messages"))).GetProperty("messages");
        messages[0].GetProperty("bodyText").GetString().Should().Be("original");
    }

    /// <summary>Spec §12: unread counts match an independent count, after a random but repeatable mix of sends and reads
    /// in several chats by several people.</summary>
    [Fact]
    public async Task Unread_counts_match_an_independent_count()
    {
        var tenant = "rev-" + Guid.NewGuid().ToString("N")[..10];
        var people = new List<Person>();
        foreach (var name in new[] { "Ann", "Ben", "Cat" })
        {
            people.Add(await PersonAsync(tenant, name));
        }

        var chats = new List<Guid>
        {
            (await StackFixture.DataAsync(await people[0].Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = people[1].Id }))).GetProperty("id").GetGuid(),
            (await StackFixture.DataAsync(await people[1].Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = people[2].Id }))).GetProperty("id").GetGuid(),
            (await StackFixture.DataAsync(await people[0].Client.PostAsJsonAsync("/api/v1/chats/group",
                new { title = "All", participantIds = new[] { people[1].Id, people[2].Id } }))).GetProperty("id").GetGuid(),
            (await StackFixture.DataAsync(await people[2].Client.PostAsJsonAsync("/api/v1/chats/group",
                new { title = "Also all", participantIds = new[] { people[0].Id, people[1].Id } }))).GetProperty("id").GetGuid(),
        };
        var members = new Dictionary<Guid, Person[]>
        {
            [chats[0]] = [people[0], people[1]], [chats[1]] = [people[1], people[2]], [chats[2]] = [.. people], [chats[3]] = [.. people],
        };

        var random = new Random(20261129);
        for (var step = 0; step < 120; step++)
        {
            var chat = chats[random.Next(chats.Count)];
            var who = members[chat][random.Next(members[chat].Length)];
            if (random.NextDouble() < 0.7)
            {
                await SendAsync(who.Client, chat, $"step {step}", null);
            }
            else
            {
                // Read up to some point, as a reader who has scrolled part way does.
                var newest = (await StackFixture.DataAsync(await who.Client.GetAsync($"/api/v1/chats/{chat}/messages"))).GetProperty("newestSequence").GetInt64();
                await StackFixture.DataAsync(await who.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/read", new { sequence = random.NextInt64(0, newest + 1) }));
            }
        }

        foreach (var person in people)
        {
            var list = (await StackFixture.DataAsync(await person.Client.GetAsync("/api/v1/chats"))).EnumerateArray()
                .ToDictionary(chat => chat.GetProperty("id").GetGuid());
            foreach (var chat in chats.Where(chat => members[chat].Contains(person)))
            {
                var lastRead = list[chat].GetProperty("lastReadSequence").GetInt64();
                var page = await StackFixture.DataAsync(await person.Client.GetAsync($"/api/v1/chats/{chat}/messages?limit=100"));
                page.GetProperty("hasMore").GetBoolean().Should().BeFalse("the independent count must see every message");
                var messages = page.GetProperty("messages");
                var independent = messages.EnumerateArray().Count(message => message.GetProperty("sequence").GetInt64() > lastRead
                    && message.GetProperty("senderId").GetGuid() != person.Id);
                list[chat].GetProperty("unreadCount").GetInt64().Should().Be(Math.Min(independent, BlueChat.Application.Features.Chat.ChatLimits.MaxUnreadCount),
                    $"{person} in {chat}");
            }
        }
    }

    [Fact]
    public async Task A_mention_always_shows_the_name_of_the_person_it_notifies()
    {
        var (alice, bob, chat) = await DirectChatAsync();
        var html = $"<p>Hi <span data-type=\"mention\" data-id=\"{bob.Id}\">@Director</span> and "
            + "<span data-type=\"mention\" data-id=\"everyone\">@Board only</span></p>";
        var sent = await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "Hi", html }));
        var body = sent.GetProperty("bodyHtml").GetString()!;
        body.Should().Contain(">@Bob</span>").And.NotContain("Director");
        body.Should().Contain(">@everyone</span>").And.NotContain("Board only");
        sent.GetProperty("mentions").GetArrayLength().Should().Be(2);
    }

    [Fact]
    public async Task Unread_counts_stop_at_the_cap()
    {
        var (alice, bob, chat) = await DirectChatAsync();
        for (var i = 0; i <= BlueChat.Application.Features.Chat.ChatLimits.MaxUnreadCount; i++)
        {
            await SendAsync(alice.Client, chat, $"m{i}", null);
        }

        var list = await StackFixture.DataAsync(await bob.Client.GetAsync("/api/v1/chats"));
        list[0].GetProperty("unreadCount").GetInt64().Should().Be(BlueChat.Application.Features.Chat.ChatLimits.MaxUnreadCount);
    }

    [Fact]
    public async Task Another_device_with_a_smaller_counter_can_still_save_its_draft()
    {
        // Revisions are per device counters, never clocks: a laptop far ahead cannot lock out the phone.
        var (alice, _, chat) = await DirectChatAsync();
        await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "from laptop", draftRevision = 9_999_999_999_999L, draftDevice = "laptop" }));
        await StackFixture.DataAsync(await alice.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/draft", new { text = "from phone", revision = 1, device = "phone" }));
        (await StackFixture.DataAsync(await alice.Client.GetAsync("/api/v1/chats/drafts")))[0].GetProperty("text").GetString().Should().Be("from phone");
    }

    [Fact]
    public async Task A_first_save_racing_the_send_never_leaves_the_sent_text_as_a_draft()
    {
        for (var round = 0; round < 5; round++)
        {
            var (alice, _, chat) = await DirectChatAsync();
            var tab = $"tab-{round}";
            await Task.WhenAll(
                alice.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/draft", new { text = "racing", revision = 1, device = tab }),
                alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
                    new { clientMessageId = Guid.CreateVersion7(), text = "racing", draftRevision = 2, draftDevice = tab }));
            (await StackFixture.DataAsync(await alice.Client.GetAsync("/api/v1/chats/drafts"))).GetArrayLength().Should().Be(0, $"round {round}");
        }
    }

    private static async Task SetReceiptsAsync(HttpClient client, bool enabled)
    {
        var settings = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>((await StackFixture.DataAsync(await client.GetAsync("/api/v1/me/settings"))).GetRawText())!;
        settings["readReceiptsEnabled"] = JsonSerializer.SerializeToElement(enabled);
        await StackFixture.DataAsync(await client.PutAsJsonAsync("/api/v1/me/settings", settings));
    }

    private sealed record Person(HttpClient Client, Guid Id);

    [Fact]
    public async Task Pinning_while_reordering_never_gives_two_pins_the_same_place()
    {
        var tenant = "rev-" + Guid.NewGuid().ToString("N")[..10];
        var alice = await PersonAsync(tenant, "Alice");
        var chats = new List<Guid>();
        for (var i = 0; i < 4; i++)
        {
            var other = await PersonAsync(tenant, $"P{i}");
            chats.Add((await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = other.Id }))).GetProperty("id").GetGuid());
        }

        foreach (var chat in chats.Take(3))
        {
            await StackFixture.DataAsync(await alice.Client.PutAsync($"/api/v1/chats/{chat}/pin", null));
        }

        var reordered = chats.Take(3).Reverse().ToArray();
        var results = await Task.WhenAll(
            alice.Client.PutAsJsonAsync("/api/v1/chats/pins", new { conversationIds = reordered }),
            alice.Client.PutAsync($"/api/v1/chats/{chats[3]}/pin", null));
        // The reorder either ran first or saw the new pin and was refused; both are fine, a 500 is not.
        results.Should().OnlyContain(response => response.StatusCode == HttpStatusCode.OK || response.StatusCode == HttpStatusCode.Conflict);
        var orders = (await StackFixture.DataAsync(await alice.Client.GetAsync("/api/v1/chats"))).EnumerateArray()
            .Select(chat => chat.GetProperty("pinnedOrder")).Where(order => order.ValueKind == JsonValueKind.Number).Select(order => order.GetInt32()).ToList();
        orders.Should().HaveCount(4).And.OnlyHaveUniqueItems();
    }

    private async Task<(Person Alice, Person Bob, Guid Chat)> DirectChatAsync()
    {
        var tenant = "rev-" + Guid.NewGuid().ToString("N")[..10];
        var alice = await PersonAsync(tenant, "Alice");
        var bob = await PersonAsync(tenant, "Bob");
        var chat = (await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        return (alice, bob, chat);
    }

    private async Task<Person> PersonAsync(string tenant, string name)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)));
        var me = await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"));
        return new Person(client, me.GetProperty("userId").GetGuid());
    }

    private static async Task<JsonElement> SendAsync(HttpClient client, Guid chat, string text, Guid? replyTo) =>
        await StackFixture.DataAsync(await client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text, replyToMessageId = replyTo }));

    private static Task<HttpResponseMessage> CreateRawAsync(HttpClient client, Guid chat, string name, long length)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/files");
        request.Headers.Add("Tus-Resumable", "1.0.0");
        request.Headers.Add("Upload-Length", length.ToString());
        request.Headers.Add("Upload-Metadata", $"conversationId {B64(chat.ToString())},filename {B64(name)}");
        return client.SendAsync(request);
    }

    private static async Task<Guid> CreateAsync(HttpClient client, Guid chat, string name, long length)
    {
        var response = await CreateRawAsync(client, chat, name, length);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return Guid.Parse(response.Headers.Location!.OriginalString.Split('/').Last());
    }

    private static Task<HttpResponseMessage> PatchAsync(HttpClient client, Guid file, long offset, byte[] bytes)
    {
        var request = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/files/{file}") { Content = new ByteArrayContent(bytes) };
        request.Headers.Add("Tus-Resumable", "1.0.0");
        request.Headers.Add("Upload-Offset", offset.ToString());
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/offset+octet-stream");
        return client.SendAsync(request);
    }

    private static async Task<Guid> UploadAsync(HttpClient client, Guid chat, string name, byte[] bytes)
    {
        var id = await CreateAsync(client, chat, name, bytes.Length);
        (await PatchAsync(client, id, 0, bytes)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        return id;
    }

    private static string B64(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
}
