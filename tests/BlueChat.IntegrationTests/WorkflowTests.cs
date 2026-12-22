using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Application.Features.Apps;
using BlueChat.Infrastructure.Persistence;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>Workflows post a message into a chat or channel on a schedule, as their owner (T-911).</summary>
[Collection(StackCollection.Name)]
public sealed class WorkflowTests(StackFixture stack)
{
    private async Task<(HttpClient Client, Guid Id)> PersonAsync(string tenant, string name)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)), "en");
        return (client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private static object Draft(string name = "Standup", string text = "What is on today?", int weekdays = 127, int? dayOfMonth = null, int minuteOfDay = 540,
        string timeZone = "Asia/Ho_Chi_Minh") => new { name, text, weekdays, dayOfMonth, minuteOfDay, timeZone };

    /// <summary>Makes the workflow due at a time in the past and runs what is due; returns how it is then.</summary>
    private async Task<JsonElement> RunAsync(HttpClient owner, Guid id, TimeSpan late)
    {
        await using var scope = stack.Api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BlueChatDbContext>();
        var now = DateTimeOffset.UtcNow;
        await db.Workflows.IgnoreQueryFilters().Where(w => w.Id == id).ExecuteUpdateAsync(w => w.SetProperty(x => x.NextRunAt, now - late));
        await scope.ServiceProvider.GetRequiredService<WorkflowRunner>().RunDueAsync(now, CancellationToken.None);
        return (await DataAsync(await owner.GetAsync("/api/v1/workflows"))).EnumerateArray().Single(w => w.GetProperty("id").GetGuid() == id);
    }

    private static async Task<List<JsonElement>> MessagesAsync(HttpClient client, Guid chat) =>
        (await DataAsync(await client.GetAsync($"/api/v1/chats/{chat}/messages?beforeSequence=999999"))).GetProperty("messages").EnumerateArray()
            .Where(m => m.GetProperty("via").ValueKind == JsonValueKind.String).ToList();

    [Fact]
    public async Task A_workflow_posts_as_its_owner_when_due_and_only_the_owner_manages_it()
    {
        var tenant = "flow-" + Guid.NewGuid().ToString("N")[..10];
        var (ann, annId) = await PersonAsync(tenant, "Ann");
        var (ben, benId) = await PersonAsync(tenant, "Ben");
        var (cy, cyId) = await PersonAsync(tenant, "Cy");
        var chat = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/group", new { title = "Team", participantIds = new[] { benId, cyId } }))).GetProperty("id").GetGuid();

        var made = await DataAsync(await ann.PostAsJsonAsync("/api/v1/workflows", new { conversationId = chat, draft = Draft() }));
        var id = made.GetProperty("id").GetGuid();
        made.GetProperty("nextRunAt").GetDateTimeOffset().Should().BeAfter(DateTimeOffset.UtcNow).And.BeBefore(DateTimeOffset.UtcNow.AddDays(1).AddMinutes(1));
        (await DataAsync(await ben.GetAsync("/api/v1/workflows"))).GetArrayLength().Should().Be(0);
        (await ben.DeleteAsync($"/api/v1/workflows/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var ran = await RunAsync(ann, id, TimeSpan.FromSeconds(5));
        ran.GetProperty("lastRunFailed").GetBoolean().Should().BeFalse();
        ran.GetProperty("nextRunAt").GetDateTimeOffset().Should().BeAfter(DateTimeOffset.UtcNow);
        var posted = (await MessagesAsync(ben, chat)).Single();
        (posted.GetProperty("senderId").GetGuid(), posted.GetProperty("bodyText").GetString(), posted.GetProperty("via").GetString())
            .Should().Be((annId, "What is on today?", "Standup"));

        // Hours late (the service was down): skipped, not sent at the wrong time of day.
        await RunAsync(ann, id, TimeSpan.FromHours(3));
        (await MessagesAsync(ben, chat)).Should().ContainSingle();

        // Edited, then turned off: nothing runs.
        await DataAsync(await ann.PutAsJsonAsync($"/api/v1/workflows/{id}", Draft(text: "New words", weekdays: 0, dayOfMonth: 31)));
        await DataAsync(await ann.PutAsJsonAsync($"/api/v1/workflows/{id}/enabled", new { enabled = false }));
        (await RunAsync(ann, id, TimeSpan.FromSeconds(5))).GetProperty("enabled").GetBoolean().Should().BeFalse();
        (await MessagesAsync(ben, chat)).Should().ContainSingle();
        await DataAsync(await ann.PutAsJsonAsync($"/api/v1/workflows/{id}/enabled", new { enabled = true }));
        await RunAsync(ann, id, TimeSpan.FromSeconds(5));
        (await MessagesAsync(ben, chat)).Should().HaveCount(2).And.Contain(m => m.GetProperty("bodyText").GetString() == "New words");

        // Its owner left the chat: refused three times in a row, then it is off.
        await DataAsync(await ann.PostAsync($"/api/v1/chats/{chat}/leave", null));
        (await RunAsync(ann, id, TimeSpan.FromSeconds(5))).GetProperty("lastRunFailed").GetBoolean().Should().BeTrue();
        (await RunAsync(ann, id, TimeSpan.FromSeconds(5))).GetProperty("enabled").GetBoolean().Should().BeTrue();
        (await RunAsync(ann, id, TimeSpan.FromSeconds(5))).GetProperty("enabled").GetBoolean().Should().BeFalse();
        (await MessagesAsync(ben, chat)).Should().HaveCount(2);

        (await DataAsync(await ann.DeleteAsync($"/api/v1/workflows/{id}"))).GetBoolean().Should().BeTrue();
        (await DataAsync(await ann.GetAsync("/api/v1/workflows"))).GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task A_workflow_posts_in_a_channel_and_bad_ones_are_refused()
    {
        var tenant = "flow-" + Guid.NewGuid().ToString("N")[..10];
        var (ann, _) = await PersonAsync(tenant, "Ann");
        var (ben, _) = await PersonAsync(tenant, "Ben");
        var made = await DataAsync(await ann.PostAsJsonAsync("/api/v1/teams", new { name = "Ops", firstChannelName = "Alerts", memberIds = Array.Empty<Guid>() }));
        var (team, channel) = (made.GetProperty("id").GetGuid(), made.GetProperty("channels")[0].GetProperty("id").GetGuid());
        var id = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/workflows", new { teamId = team, channelId = channel, draft = Draft("Weekly", "Send your report") })))
            .GetProperty("id").GetGuid();
        await RunAsync(ann, id, TimeSpan.FromSeconds(5));
        (await (await ann.GetAsync($"/api/v1/teams/{team}/channels/{channel}/posts")).Content.ReadAsStringAsync()).Should().Contain("Send your report");

        async Task<string> RefusedAsync(HttpClient who, object body) =>
            (await (await who.PostAsJsonAsync("/api/v1/workflows", body)).Content.ReadFromJsonAsync<JsonElement>()).ToString();
        (await RefusedAsync(ann, new { teamId = team, channelId = channel, draft = Draft(weekdays: 0) })).Should().Contain("Choose at least one weekday");
        (await RefusedAsync(ann, new { teamId = team, channelId = channel, draft = Draft(timeZone: "Mars/Base") })).Should().Contain("Choose at least one weekday");
        (await RefusedAsync(ann, new { teamId = team, channelId = channel, draft = Draft(text: " ") })).Should().Contain("Enter a message");
        (await RefusedAsync(ann, new { draft = Draft() })).Should().Contain("Choose one chat or one channel");
        (await ben.PostAsJsonAsync("/api/v1/workflows", new { teamId = team, channelId = channel, draft = Draft() })).IsSuccessStatusCode.Should().BeFalse();
    }

    [Fact]
    public void The_next_run_follows_the_owners_clock()
    {
        static DateTimeOffset At(string text) => DateTimeOffset.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        // Tuesday 2026-12-22, 09:00 in Ho Chi Minh City is 02:00 UTC.
        WorkflowRules.Next(127, null, 540, "Asia/Ho_Chi_Minh", At("2026-12-22T01:00:00Z")).Should().Be(At("2026-12-22T02:00:00Z"));
        WorkflowRules.Next(127, null, 540, "Asia/Ho_Chi_Minh", At("2026-12-22T02:00:00Z")).Should().Be(At("2026-12-23T02:00:00Z"));
        WorkflowRules.Next(0b000_0001, null, 540, "Asia/Ho_Chi_Minh", At("2026-12-22T01:00:00Z")).Should().Be(At("2026-12-28T02:00:00Z"));
        // The 31st is the last day of a shorter month.
        WorkflowRules.Next(0, 31, 540, "Asia/Ho_Chi_Minh", At("2027-02-01T00:00:00Z")).Should().Be(At("2027-02-28T02:00:00Z"));
        // The clock keeps showing 09:00 across summer time; 02:30 does not exist on the night it starts.
        WorkflowRules.Next(127, null, 540, "Europe/Paris", At("2027-03-27T09:00:00Z")).Should().Be(At("2027-03-28T07:00:00Z"));
        WorkflowRules.Next(127, null, 150, "Europe/Paris", At("2027-03-27T09:00:00Z")).Should().Be(At("2027-03-28T01:30:00Z"));
    }
}
