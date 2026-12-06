using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>The events policy (webinars and town halls) of the organiser (T-234, docs/00 D63).</summary>
[Collection(StackCollection.Name)]
public sealed class EventsPolicyTests(StackFixture stack)
{
    private static async Task<(HttpStatusCode, string?)> RefusedAsync(HttpResponseMessage r) =>
        (r.StatusCode, (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());

    private static object Event(string title, bool isPublic, bool webinar) => webinar
        ? new
        {
            title, startAt = DateTimeOffset.UtcNow.AddDays(2), endAt = DateTimeOffset.UtcNow.AddDays(2).AddHours(1), timeZone = "UTC", presenterIds = Array.Empty<Guid>(),
            settings = new { @public = isPublic, capacity = (int?)null, requireApproval = false, waitlist = false, questions = Array.Empty<object>(), registrationOpen = true },
        }
        : new { title, startAt = DateTimeOffset.UtcNow.AddDays(2), endAt = DateTimeOffset.UtcNow.AddDays(2).AddHours(1), timeZone = "UTC", presenterIds = Array.Empty<Guid>(), @public = isPublic };

    [Fact]
    public async Task The_organisers_policy_decides_who_holds_webinars_and_town_halls_and_whether_everyone_may_come()
    {
        var tenant = "evp-" + Guid.NewGuid().ToString("N")[..10];
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] }), "en");
        var ann = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Ann")), "en");
        var annId = (await DataAsync(await ann.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();

        // Platform values: both allowed, open to everyone.
        var open = await DataAsync(await ann.PostAsJsonAsync("/api/v1/webinars", Event("Open", true, webinar: true)));

        // Ann's policy: no town halls, webinars for the organisation only, no webinar recording.
        var policy = await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies", new
        {
            type = (int)PolicyType.LiveEvents, name = "Internal events",
            settings = new { allowTownhalls = false, eventAccessType = "EveryoneInCompanyExcludingGuests", recordingForWebinar = false },
        }));
        await DataAsync(await admin.PostAsJsonAsync($"/api/v1/admin/policies/{policy.GetProperty("id").GetGuid()}/assignments", new { userIds = new[] { annId } }));

        (await RefusedAsync(await ann.PostAsJsonAsync("/api/v1/townhalls", Event("Big", false, webinar: false)))).Should().Be((HttpStatusCode.Forbidden, "townhalls_disabled"));
        (await RefusedAsync(await ann.PostAsJsonAsync("/api/v1/webinars", Event("Public", true, webinar: true)))).Should().Be((HttpStatusCode.Forbidden, "webinar_public_disabled"));
        await DataAsync(await ann.PostAsJsonAsync("/api/v1/webinars", Event("Internal", false, webinar: true)));

        // The webinar made public before the change no longer shows itself or takes registrations from outside.
        var anon = stack.Client(language: "en");
        var code = open.GetProperty("joinCode").GetString();
        (await anon.GetAsync($"/api/v1/webinars/{code}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await RefusedAsync(await anon.PostAsJsonAsync($"/api/v1/webinars/{code}/register", new { name = "X", email = "x@ext.test" })))
            .Should().Be((HttpStatusCode.Unauthorized, "webinar_sign_in_required"));

        // Settings that still say "public" cannot be saved either.
        (await RefusedAsync(await ann.PutAsJsonAsync($"/api/v1/meetings/{open.GetProperty("id").GetGuid()}/webinar", new
        {
            @public = true, capacity = (int?)null, requireApproval = false, waitlist = false, questions = Array.Empty<object>(), registrationOpen = true,
        }))).Should().Be((HttpStatusCode.Forbidden, "webinar_public_disabled"));
    }
}
