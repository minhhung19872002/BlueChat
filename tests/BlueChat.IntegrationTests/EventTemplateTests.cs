using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.TestSupport;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>One's own event templates (T-862): saved from a webinar one organises, everything but the date and time, nobody else's.</summary>
[Collection(StackCollection.Name)]
public sealed class EventTemplateTests(StackFixture stack)
{
    private async Task<(HttpClient Client, Guid Id)> PersonAsync(string tenant, string name)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)), "en");
        return (client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    [Fact]
    public async Task A_webinar_saved_as_a_template_keeps_its_details_and_settings_but_not_its_date()
    {
        var tenant = "evt-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var speaker = await PersonAsync(tenant, "Speaker");
        var other = await PersonAsync(tenant, "Other");
        var start = DateTimeOffset.UtcNow.AddDays(5);
        var meeting = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/webinars", new
        {
            title = "Monthly demo", descriptionHtml = "<p>What shipped</p>", startAt = start, endAt = start.AddMinutes(90), timeZone = "UTC",
            presenterIds = new[] { speaker.Id },
            settings = new { @public = false, capacity = 40, requireApproval = true, waitlist = true, registrationOpen = true,
                registrationEndsAt = start.AddHours(-1), questions = new[] { new { id = "team", label = "Team", required = true } } },
        }));
        var meetingId = meeting.GetProperty("id").GetGuid();

        (await other.Client.PostAsJsonAsync($"/api/v1/meetings/{meetingId}/webinar/template", new { name = "Mine now" })).StatusCode
            .Should().Be(HttpStatusCode.NotFound, "not their webinar");
        var saved = await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/meetings/{meetingId}/webinar/template",
            new { name = " Demo day ", description = "Monthly product demo" }));
        (saved.GetProperty("name").GetString(), saved.GetProperty("title").GetString(), saved.GetProperty("minutes").GetInt32())
            .Should().Be(("Demo day", "Monthly demo", 90));
        saved.GetProperty("presenters").EnumerateArray().Select(p => p.GetProperty("displayName").GetString()).Should().Equal("Speaker");
        var settings = saved.GetProperty("settings");
        (settings.GetProperty("public").GetBoolean(), settings.GetProperty("capacity").GetInt32(), settings.GetProperty("waitlist").GetBoolean(),
            settings.GetProperty("questions").GetArrayLength()).Should().Be((false, 40, true, 1));
        settings.GetProperty("registrationEndsAt").ValueKind.Should().Be(JsonValueKind.Null, "times stay with the webinar");

        // Listed for me only; deleting it takes it away.
        (await DataAsync(await org.Client.GetAsync("/api/v1/me/event-templates"))).GetArrayLength().Should().Be(1);
        (await DataAsync(await other.Client.GetAsync("/api/v1/me/event-templates"))).GetArrayLength().Should().Be(0);
        var id = saved.GetProperty("id").GetGuid();

        // The event saved over it (T-974): the same template with what the event is now; nobody else's, and not a town hall's.
        var replaced = await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/meetings/{meetingId}/webinar/template", new { name = "Demo week", replaceId = id }));
        (replaced.GetProperty("id").GetGuid(), replaced.GetProperty("name").GetString(), replaced.GetProperty("description").ValueKind)
            .Should().Be((id, "Demo week", JsonValueKind.Null));
        (await DataAsync(await org.Client.GetAsync("/api/v1/me/event-templates"))).GetArrayLength().Should().Be(1);
        var hall = (await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/townhalls", new { title = "All hands", startAt = start, endAt = start.AddHours(1), timeZone = "UTC",
            presenterIds = new[] { speaker.Id }, @public = false }))).GetProperty("id").GetGuid();
        (await org.Client.PostAsJsonAsync($"/api/v1/meetings/{hall}/townhall/template", new { name = "x", replaceId = id })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var theirs = (await DataAsync(await other.Client.PostAsJsonAsync("/api/v1/webinars", new { title = "Theirs", startAt = start, endAt = start.AddHours(1), timeZone = "UTC",
            presenterIds = Array.Empty<Guid>(), settings = new { capacity = 10, registrationOpen = true, questions = Array.Empty<object>() } }))).GetProperty("id").GetGuid();
        (await other.Client.PostAsJsonAsync($"/api/v1/meetings/{theirs}/webinar/template", new { name = "x", replaceId = id })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await other.Client.DeleteAsync($"/api/v1/me/event-templates/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        await DataAsync(await org.Client.DeleteAsync($"/api/v1/me/event-templates/{id}"));
        (await DataAsync(await org.Client.GetAsync("/api/v1/me/event-templates"))).GetArrayLength().Should().Be(0);
        (await org.Client.PostAsJsonAsync($"/api/v1/meetings/{meetingId}/webinar/template", new { name = " " })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_town_hall_made_from_its_template_has_the_same_options_and_its_own_presenters()
    {
        // T-920: "Templates carry over all your event settings except for the date and time".
        var tenant = "evt-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var speaker = await PersonAsync(tenant, "Speaker");
        var helper = await PersonAsync(tenant, "Helper");
        var start = DateTimeOffset.UtcNow.AddDays(5);
        object Body(string title, Guid[] presenters, bool open, Guid? templateId = null) => new { title, descriptionHtml = "<p>Numbers</p>", startAt = start, endAt = start.AddMinutes(120),
            timeZone = "UTC", presenterIds = presenters, @public = open, templateId };
        var first = (await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/townhalls", Body("Quarter review", [speaker.Id, helper.Id], true)))).GetProperty("id").GetGuid();
        var options = System.Text.Json.Nodes.JsonNode.Parse((await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{first}/options"))).GetRawText())!.AsObject();
        options["coOrganizerIds"] = new System.Text.Json.Nodes.JsonArray(helper.Id);
        options["reactions"] = false;
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{first}/options", options));

        (await speaker.Client.PostAsJsonAsync($"/api/v1/meetings/{first}/townhall/template", new { name = "Mine" })).IsSuccessStatusCode.Should().BeFalse("they do not organise it");
        var saved = await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/meetings/{first}/townhall/template", new { name = "Quarterly" }));
        (saved.GetProperty("minutes").GetInt32(), saved.GetProperty("townHallPublic").GetBoolean(), saved.GetProperty("settings").ValueKind).Should().Be((120, true, JsonValueKind.Null));
        var id = saved.GetProperty("id").GetGuid();

        (await speaker.Client.PostAsJsonAsync("/api/v1/townhalls", Body("Not theirs", [helper.Id], false, id))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var second = (await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/townhalls", Body("Next quarter", [speaker.Id], false, id)))).GetProperty("id").GetGuid();
        var copied = await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{second}/options"));
        copied.GetProperty("reactions").GetBoolean().Should().BeFalse();
        copied.GetProperty("coOrganizerIds").EnumerateArray().Select(x => x.GetGuid()).Should().Equal(helper.Id);
        copied.GetProperty("presenterIds").EnumerateArray().Select(x => x.GetGuid()).Should().Equal(speaker.Id);
        (copied.GetProperty("lobbyBypass").GetString(), copied.GetProperty("attendeeMic").GetBoolean()).Should().Be(("Organization", false));
    }

    [Fact]
    public async Task A_copy_of_a_town_hall_has_its_options_people_and_external_presenters_on_a_new_day()
    {
        // T-1016: "The new town hall will have the same: Title, Description, Presenters, co-organizers, and attendees, Event theme, ... Meeting options".
        var tenant = "evt-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var speaker = await PersonAsync(tenant, "Speaker");
        var former = await PersonAsync(tenant, "Former speaker");
        var helper = await PersonAsync(tenant, "Helper");
        var guest = await PersonAsync(tenant, "Attendee");
        var start = DateTimeOffset.UtcNow.AddDays(5);
        object Body(DateTimeOffset at, Guid[] presenters, Guid? duplicateOf = null) => new { title = "Results", descriptionHtml = "<p>Numbers</p>", startAt = at,
            endAt = at.AddHours(1), timeZone = "UTC", presenterIds = presenters, @public = true, duplicateOf };
        var first = (await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/townhalls", Body(start, [speaker.Id, former.Id])))).GetProperty("id").GetGuid();
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{first}", new { title = "Results", startAt = start, endAt = start.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = speaker.Id }, new { userId = former.Id }, new { userId = helper.Id }, new { userId = guest.Id, required = false }, new { email = "far@ext.test" } } }));
        var options = System.Text.Json.Nodes.JsonNode.Parse((await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{first}/options"))).GetRawText())!.AsObject();
        options["coOrganizerIds"] = new System.Text.Json.Nodes.JsonArray(helper.Id);
        options["reactions"] = false;
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{first}/options", options));
        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/meetings/{first}/webinar/external-presenters", new { name = "Sam", email = "sam@ext.test" }));

        (await speaker.Client.PostAsJsonAsync("/api/v1/townhalls", Body(start, [], first))).StatusCode.Should().Be(HttpStatusCode.Forbidden, "not theirs to copy");
        // A cancelled one can be copied too; one former presenter is left out.
        await DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{first}/cancel", null));
        var copy = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/townhalls", Body(start.AddDays(30), [speaker.Id], first)));
        var second = copy.GetProperty("id").GetGuid();
        (second == first, copy.GetProperty("cancelled").GetBoolean()).Should().Be((false, false));
        var invited = copy.GetProperty("invitees").EnumerateArray().Select(i => (i.GetProperty("displayName").GetString() ?? i.GetProperty("email").GetString(),
            i.GetProperty("required").GetBoolean())).ToList();
        invited.Should().BeEquivalentTo([("Speaker", true), ("Helper", true), ("Attendee", false), ("far@ext.test", true)]);
        var copied = await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{second}/options"));
        copied.GetProperty("reactions").GetBoolean().Should().BeFalse();
        copied.GetProperty("coOrganizerIds").EnumerateArray().Select(x => x.GetGuid()).Should().Equal(helper.Id);
        copied.GetProperty("presenterIds").EnumerateArray().Select(x => x.GetGuid()).Should().Equal(speaker.Id);
        var external = (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{second}/webinar/external-presenters"))).EnumerateArray().Should().ContainSingle().Subject;
        external.GetProperty("email").GetString().Should().Be("sam@ext.test");
        external.GetProperty("link").GetString().Should().Contain($"/presenter/{copy.GetProperty("joinCode").GetString()}?t=", "their own link to the new one");
    }
}
