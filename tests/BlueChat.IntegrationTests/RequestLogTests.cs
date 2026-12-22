using System.Net;
using System.Text.Json;
using BlueChat.TestSupport;

namespace BlueChat.IntegrationTests;

/// <summary>The request log says what the caller got (BUG-159): a refusal is neither a 500 nor an error with a stack.</summary>
[Collection(StackCollection.Name)]
public sealed class RequestLogTests(StackFixture stack)
{
    [Fact]
    public async Task A_refused_request_is_logged_with_its_own_status_and_no_exception()
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New("log-" + Guid.NewGuid().ToString("N")[..10], "Reader")));
        var missing = Guid.NewGuid();
        (await client.GetAsync($"/api/v1/meetings/{missing}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var folder = Path.Combine(Path.GetTempPath(), "bluechat-tests-logs");
        List<JsonElement> entries = [];
        for (var attempt = 0; attempt < 50 && entries.Count == 0; attempt++)
        {
            await Task.Delay(100);
            foreach (var file in new DirectoryInfo(folder).GetFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc).Take(3))
            {
                using var reader = new StreamReader(new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                while (await reader.ReadLineAsync() is { } line)
                {
                    if (line.Contains(missing.ToString(), StringComparison.Ordinal) && line.Contains("RequestLoggingMiddleware\"", StringComparison.Ordinal))
                    {
                        entries.Add(JsonDocument.Parse(line).RootElement);
                    }
                }
            }
        }

        var entry = entries.Should().ContainSingle().Subject;
        entry.GetProperty("StatusCode").GetInt32().Should().Be(404);
        entry.TryGetProperty("@x", out _).Should().BeFalse("nothing went wrong");
    }
}
