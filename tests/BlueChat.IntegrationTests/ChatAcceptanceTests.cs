using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.TestSupport;

namespace BlueChat.IntegrationTests;

/// <summary>Phase 2 acceptance (spec §14): no message is lost, duplicated or out of order under lost responses and
/// concurrency. Each client sends its messages one after another; a third of the sends "lose" the response and are
/// retried with the same client message id, some retries racing the original.</summary>
[Collection(StackCollection.Name)]
public sealed class ChatAcceptanceTests(StackFixture stack)
{
    private const int Senders = 6;
    private const int MessagesPerSender = 25;

    [Fact]
    public async Task Concurrent_senders_with_lost_responses_produce_one_gapless_ordered_history()
    {
        var tenant = "chat-" + Guid.NewGuid().ToString("N")[..10];
        var people = new List<(HttpClient Client, Guid Id)>();
        for (var i = 0; i < Senders; i++)
        {
            var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, $"Sender {i}")));
            var me = await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"));
            people.Add((client, me.GetProperty("userId").GetGuid()));
        }

        var chat = (await StackFixture.DataAsync(await people[0].Client.PostAsJsonAsync("/api/v1/chats/group",
            new { title = "Load", participantIds = people.Skip(1).Select(person => person.Id).ToArray() }))).GetProperty("id").GetGuid();

        // A reader that pages through history while the senders are still writing, like a client catching up.
        using var reading = new CancellationTokenSource();
        var reader = Task.Run(async () =>
        {
            long after = 0;
            var seen = new List<long>();
            while (!reading.IsCancellationRequested || seen.Count < Senders * MessagesPerSender)
            {
                var page = await StackFixture.DataAsync(await people[^1].Client.GetAsync($"/api/v1/chats/{chat}/messages?afterSequence={after}&limit=7"));
                foreach (var message in page.GetProperty("messages").EnumerateArray())
                {
                    seen.Add(message.GetProperty("sequence").GetInt64());
                }

                after = page.GetProperty("lastSequence").GetInt64();
                if (page.GetProperty("messages").GetArrayLength() == 0)
                {
                    await Task.Delay(20);
                }
            }

            return seen;
        });

        var sent = await Task.WhenAll(people.Select((person, index) => Task.Run(async () =>
        {
            var random = new Random(index);
            var ids = new List<Guid>();
            for (var n = 0; n < MessagesPerSender; n++)
            {
                var id = Guid.CreateVersion7();
                var body = new { clientMessageId = id, text = $"{index}:{n}" };
                var send = person.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", body);
                switch (random.Next(3))
                {
                    case 0:
                        // Response lost after the server stored the message: retry later.
                        await send;
                        (await person.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", body)).EnsureSuccessStatusCode();
                        break;
                    case 1:
                        // Impatient retry racing the original request.
                        var retry = person.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", body);
                        (await send).EnsureSuccessStatusCode();
                        (await retry).EnsureSuccessStatusCode();
                        break;
                    default:
                        (await send).EnsureSuccessStatusCode();
                        break;
                }

                ids.Add(id);
            }

            return ids;
        })));
        reading.Cancel();
        var streamed = await reader.WaitAsync(TimeSpan.FromSeconds(30));

        var history = new List<JsonElement>();
        long cursor = 0;
        while (true)
        {
            var page = await StackFixture.DataAsync(await people[0].Client.GetAsync($"/api/v1/chats/{chat}/messages?afterSequence={cursor}&limit=100"));
            history.AddRange(page.GetProperty("messages").EnumerateArray());
            cursor = page.GetProperty("lastSequence").GetInt64();
            if (!page.GetProperty("hasMore").GetBoolean())
            {
                break;
            }
        }

        // Exactly one message per client message id, sequences 1..N without gaps.
        history.Should().HaveCount(Senders * MessagesPerSender);
        history.Select(message => message.GetProperty("sequence").GetInt64()).Should().Equal(Enumerable.Range(1, Senders * MessagesPerSender).Select(n => (long)n));
        history.Select(message => message.GetProperty("clientMessageId").GetGuid()).Should().BeEquivalentTo(sent.SelectMany(ids => ids));

        // Each sender's messages appear in the order they were sent.
        for (var index = 0; index < Senders; index++)
        {
            history.Where(message => message.GetProperty("senderId").GetGuid() == people[index].Id)
                .Select(message => message.GetProperty("bodyText").GetString())
                .Should().Equal(Enumerable.Range(0, MessagesPerSender).Select(n => $"{index}:{n}"));
        }

        // The reader that caught up while writing saw every sequence once, in order.
        streamed.Should().Equal(Enumerable.Range(1, Senders * MessagesPerSender).Select(n => (long)n));
    }
}
