using System.Net.Http.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>A recap lists the latest times the meeting met, and more on asking ("Load more meetings", T-880).</summary>
[Collection(StackCollection.Name)]
public sealed class RecapOccurrencesTests(StackFixture stack)
{
    [Fact]
    public async Task The_recap_lists_the_latest_fifty_times_it_met_and_more_on_asking()
    {
        var tenant = "rocc-" + Guid.NewGuid().ToString("N")[..10];
        var org = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Org")), "en");
        var me = await DataAsync(await org.GetAsync("/api/v1/me"));
        var created = await DataAsync(await org.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Daily", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddMinutes(15), timeZone = "UTC", invitees = Array.Empty<object>(),
        }));
        var meetingId = created.GetProperty("meeting").GetProperty("id").GetGuid();
        var conversationId = created.GetProperty("meeting").GetProperty("conversationId").GetGuid();
        var (scope, db) = stack.Db(me.GetProperty("tenantId").GetGuid());
        await using (scope)
        {
            for (var i = 0; i < 52; i++)
            {
                db.Calls.Add(new Call { ConversationId = conversationId, StartedBy = me.GetProperty("userId").GetGuid(), NodeId = "node-0", State = CallState.Ended });
            }

            await db.SaveChangesAsync();
        }

        var recap = await DataAsync(await org.GetAsync($"/api/v1/meetings/{meetingId}/recap"));
        recap.GetProperty("rooms").GetArrayLength().Should().Be(50);
        recap.GetProperty("moreRooms").GetBoolean().Should().BeTrue();
        var all = await DataAsync(await org.GetAsync($"/api/v1/meetings/{meetingId}/recap?rooms=100"));
        all.GetProperty("rooms").GetArrayLength().Should().Be(52);
        all.GetProperty("moreRooms").GetBoolean().Should().BeFalse();
    }
}
