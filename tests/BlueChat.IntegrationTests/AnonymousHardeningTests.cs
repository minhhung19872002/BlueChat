using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Api.Web;
using BlueChat.Infrastructure.Calls;
using BlueChat.Infrastructure.Meetings;
using BlueChat.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>What the review of the endpoints anyone may call changed (BUG-078).</summary>
[Collection(StackCollection.Name)]
public sealed class AnonymousHardeningTests(StackFixture stack)
{
    [Theory]
    [InlineData("/api/v1/hooks/1f2e/very-secret-value", "/api/v1/hooks/1f2e/***")]
    [InlineData("/api/v1/hooks/1f2e", "/api/v1/hooks/1f2e")]
    [InlineData("/api/v1/chats", "/api/v1/chats")]
    public void Request_logs_never_carry_a_webhooks_secret(string path, string logged) => LogRedaction.Path(path).Should().Be(logged);

    [Fact]
    public async Task Wrong_codes_and_passcodes_are_limited_per_address_and_per_meeting()
    {
        var limit = stack.Api.Services.GetRequiredService<GuestJoinLimit>();
        var address = "203.0.113." + Random.Shared.Next(1, 250);
        var meeting = Guid.NewGuid();
        for (var i = 0; i < GuestJoinLimit.PerAddress.Limit; i++)
        {
            (await limit.MayTryAsync(address, meeting)).Should().BeTrue();
            await limit.FailedAsync(address, meeting);
        }

        (await limit.MayTryAsync(address, meeting)).Should().BeFalse("ten wrong tries from one address");
        (await limit.MayTryAsync("198.51.100.7", meeting)).Should().BeTrue("another address still may");
    }

    [Fact]
    public async Task A_registrants_invitation_names_only_them_and_descriptions_are_cleaned()
    {
        var tenant = "anon-" + Guid.NewGuid().ToString("N")[..10];
        var org = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Organiser") with { Email = $"org-{tenant}@acme.test" }), "en");
        var meeting = await DataAsync(await org.PostAsJsonAsync("/api/v1/webinars", new
        {
            title = "Open talk", descriptionHtml = "<p>Hello</p><script>alert(1)</script><img src=x onerror=alert(2)>",
            startAt = DateTimeOffset.UtcNow.AddDays(2), endAt = DateTimeOffset.UtcNow.AddDays(2).AddHours(1), timeZone = "UTC", presenterIds = Array.Empty<Guid>(),
            settings = new { @public = true, capacity = (int?)null, requireApproval = false, waitlist = false, questions = Array.Empty<object>(), registrationOpen = true },
        }));
        var code = meeting.GetProperty("joinCode").GetString();
        var page = await DataAsync(await stack.Client(language: "en").GetAsync($"/api/v1/webinars/{code}"));
        page.GetProperty("descriptionHtml").GetString().Should().Contain("Hello").And.NotContain("script").And.NotContain("onerror");

        var email = $"guest-{Guid.NewGuid():N}@ext.test";
        await DataAsync(await stack.Client(language: "en").PostAsJsonAsync($"/api/v1/webinars/{code}/register", new { name = "Guest", email }));
        using var http = new HttpClient { BaseAddress = stack.MailApi };
        string? raw = null;
        for (var i = 0; i < 75 && raw is null; i++)
        {
            await stack.Api.Services.GetRequiredService<MeetingMails>().RunAsync(CancellationToken.None);
            var search = await http.GetFromJsonAsync<JsonElement>($"/api/v1/search?query={Uri.EscapeDataString("to:" + email)}");
            if (search.GetProperty("messages").EnumerateArray().FirstOrDefault() is { ValueKind: JsonValueKind.Object } found)
            {
                raw = await http.GetStringAsync($"/api/v1/message/{found.GetProperty("ID").GetString()}/raw");
            }
            else
            {
                await Task.Delay(200);
            }
        }

        raw.Should().NotBeNull();
        var at = raw!.IndexOf("Content-Type: text/calendar", StringComparison.Ordinal);
        var body = raw[(raw.IndexOf("\r\n\r\n", at, StringComparison.Ordinal) + 4)..];
        body = body[..body.IndexOf("--", StringComparison.Ordinal)];
        var calendar = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(body.Replace("\r\n", "", StringComparison.Ordinal)));
        calendar.Should().Contain(email).And.NotContain($"org-{tenant}@acme.test", "the organiser's own address stays inside the organisation");
    }
}
