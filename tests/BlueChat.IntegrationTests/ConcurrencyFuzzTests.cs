using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.TestSupport;

namespace BlueChat.IntegrationTests;

/// <summary>Many people acting on one message at the same moment: every action ends in a result or a refusal, never a
/// server error, and a client that follows the change feed ends with the same message as one that reads it afresh.</summary>
[Collection(StackCollection.Name)]
public sealed class ConcurrencyFuzzTests(StackFixture stack)
{
    [Fact]
    public async Task Parallel_actions_on_one_message_keep_the_change_feed_consistent()
    {
        var tenant = "cf-" + Guid.NewGuid().ToString("N")[..10];
        var alice = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Alice")));
        var bob = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Bob")));
        await alice.GetAsync("/api/v1/me");
        var bobId = (await StackFixture.DataAsync(await bob.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var chat = (await StackFixture.DataAsync(await alice.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bobId }))).GetProperty("id").GetGuid();
        var message = (await StackFixture.DataAsync(await alice.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "start" }))).GetProperty("id").GetGuid();
        var start = (await StackFixture.DataAsync(await alice.GetAsync($"/api/v1/chats/{chat}/messages"))).GetProperty("changeCursor").GetInt64();

        var random = new Random(20261129);
        string[] emoji = ["👍", "❤️", "😄"];
        var actions = Enumerable.Range(0, 60).Select(index =>
        {
            var client = random.Next(2) == 0 ? alice : bob;
            var kind = random.Next(7);
            var pick = emoji[random.Next(emoji.Length)];
            return (Func<Task<HttpResponseMessage>>)(kind switch
            {
                // Only the sender edits, deletes and restores; Bob's attempts must be refused, not fail.
                0 => () => client.PutAsJsonAsync($"/api/v1/chats/{chat}/messages/{message}", new { text = $"edit {index}" }),
                1 => () => client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages/{message}/reactions", new { emoji = pick }),
                2 => () => client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages/{message}/reactions/remove", new { emoji = pick }),
                3 => () => client.DeleteAsync($"/api/v1/chats/{chat}/messages/{message}"),
                4 => () => client.PostAsync($"/api/v1/chats/{chat}/messages/{message}/restore", null),
                5 => () => client.PutAsJsonAsync($"/api/v1/chats/{chat}/pinned-message", new { messageId = message }),
                _ => () => client.PutAsync($"/api/v1/chats/{chat}/messages/{message}/saved", null),
            });
        }).ToList();
        var responses = await Task.WhenAll(actions.Select(action => Task.Run(action)));
        // Every action really ran (no rate limiting in the way) and none failed on the server.
        responses.Select(response => (int)response.StatusCode).Where(status => status >= 500 || status == 429).Should().BeEmpty();

        // Follow the change feed from before the burst, keeping the newest change of the message, as the web client does.
        JsonElement? fromFeed = null;
        var seen = new HashSet<long>();
        for (var after = start; ;)
        {
            var page = await StackFixture.DataAsync(await bob.GetAsync($"/api/v1/chats/{chat}/changes?after={after}&limit=100"));
            foreach (var change in page.GetProperty("messages").EnumerateArray())
            {
                seen.Add(change.GetProperty("changeSequence").GetInt64()).Should().BeTrue("change numbers are never handed out twice");
                if (change.GetProperty("id").GetGuid() == message)
                {
                    fromFeed = change.Clone();
                }
            }

            after = page.GetProperty("changeCursor").GetInt64();
            if (!page.GetProperty("hasMore").GetBoolean())
            {
                break;
            }
        }

        var fresh = (await StackFixture.DataAsync(await bob.GetAsync($"/api/v1/chats/{chat}/messages"))).GetProperty("messages").EnumerateArray()
            .Single(item => item.GetProperty("id").GetGuid() == message);
        fromFeed.Should().NotBeNull();
        var feed = fromFeed!.Value;
        feed.GetProperty("changeSequence").GetInt64().Should().Be(fresh.GetProperty("changeSequence").GetInt64());
        feed.GetProperty("bodyText").GetString().Should().Be(fresh.GetProperty("bodyText").GetString());
        feed.GetProperty("isDeleted").GetBoolean().Should().Be(fresh.GetProperty("isDeleted").GetBoolean());
        Reactions(feed).Should().Equal(Reactions(fresh));
    }

    private static IEnumerable<string> Reactions(JsonElement message) =>
        message.GetProperty("reactions").EnumerateArray()
            .Select(reaction => $"{reaction.GetProperty("emoji").GetString()}:{reaction.GetProperty("userIds").GetArrayLength()}")
            .Order(StringComparer.Ordinal);
}
