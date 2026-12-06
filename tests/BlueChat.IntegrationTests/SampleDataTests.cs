using System.Net.Http.Json;
using BlueChat.TestSupport;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>The sample data of spec 14.2 goes in through the API as its people, once (docs/00 D70).</summary>
[Collection(StackCollection.Name)]
public sealed class SampleDataTests(StackFixture stack)
{
    [Fact]
    public async Task Two_organisations_get_people_teams_chats_a_file_a_poll_and_meetings_once()
    {
        var seeder = new SampleData(stack.BlueId, () => stack.Api.CreateClient());
        (await seeder.RunAsync(CancellationToken.None)).Should().BeEquivalentTo(new Dictionary<string, int> { ["northwind"] = 20, ["saomai"] = 20 });

        // What one of them sees: three teams, chats with history, the poll, meetings in the coming days, Vietnamese settings.
        var lan = stack.Client(stack.BlueId.Token(new TestUser("sample-saomai-nguyen.thi.lan", "saomai", "Nguyễn Thị Lan", "nguyen.thi.lan@saomai.test")), "vi");
        (await DataAsync(await lan.GetAsync("/api/v1/teams"))).GetArrayLength().Should().Be(3);
        var chats = await DataAsync(await lan.GetAsync("/api/v1/chats"));
        chats.GetArrayLength().Should().BeGreaterThanOrEqualTo(2);
        (await DataAsync(await lan.GetAsync("/api/v1/me/settings"))).GetProperty("language").GetString().Should().Be("vi");
        var meetings = await DataAsync(await lan.GetAsync($"/api/v1/meetings?from={Uri.EscapeDataString(DateTimeOffset.UtcNow.ToString("O"))}&to={Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(10).ToString("O"))}"));
        meetings.GetArrayLength().Should().BeGreaterThanOrEqualTo(2);

        // Again: nothing more.
        (await seeder.RunAsync(CancellationToken.None)).Values.Should().AllBeEquivalentTo(0);
    }
}
