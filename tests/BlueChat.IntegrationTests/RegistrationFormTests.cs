using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>A webinar's registration form (T-648): standard questions, custom ones as text, choices or yes/no, and the events policy's
/// AllowedQuestionTypesInRegistrationForm.</summary>
[Collection(StackCollection.Name)]
public sealed class RegistrationFormTests(StackFixture stack)
{
    private static async Task<(HttpStatusCode, string?)> RefusedAsync(HttpResponseMessage r) =>
        (r.StatusCode, (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());

    private static object Webinar(object[] questions) => new
    {
        title = "Launch", startAt = DateTimeOffset.UtcNow.AddDays(2), endAt = DateTimeOffset.UtcNow.AddDays(2).AddHours(1), timeZone = "UTC",
        presenterIds = Array.Empty<Guid>(),
        settings = new { @public = true, capacity = (int?)null, requireApproval = false, waitlist = false, questions, registrationOpen = true },
    };

    [Fact]
    public async Task Standard_questions_keep_their_wording_choices_and_yes_no_take_only_their_answers_and_the_policy_limits_the_kinds()
    {
        var tenant = "rf-" + Guid.NewGuid().ToString("N")[..10];
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] }), "en");
        var org = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Organiser")), "en");
        (await DataAsync(await org.GetAsync("/api/v1/me"))).GetProperty("registrationQuestions").GetString().Should().Be("AllQuestions");

        // Malformed: a choice question with one choice, an unknown standard question, the same standard question twice.
        foreach (var bad in new[]
        {
            new object[] { new { id = "size", label = "Team size", required = true, kind = "choice", choices = new[] { "1-10" } } },
            new object[] { new { id = "x", label = "", required = false, preset = "shoeSize" } },
            new object[] { new { id = "a", label = "", required = false, preset = "city" }, new { id = "b", label = "", required = false, preset = "city" } },
        })
        {
            (await RefusedAsync(await org.PostAsJsonAsync("/api/v1/webinars", Webinar(bad)))).Should().Be((HttpStatusCode.BadRequest, "validation_failed"));
        }

        var meeting = await DataAsync(await org.PostAsJsonAsync("/api/v1/webinars", Webinar(
        [
            new { id = "job", label = "Anything", required = true, preset = "jobTitle" },
            new { id = "size", label = "Team size", required = true, kind = "choice", choices = new[] { " 1-10 ", "11-100", "More" } },
            new { id = "news", label = "Send me news", required = false, kind = "yesNo" },
        ])));
        var code = meeting.GetProperty("joinCode").GetString()!;
        var anon = stack.Client(language: "en");
        var questions = (await DataAsync(await anon.GetAsync($"/api/v1/webinars/{code}"))).GetProperty("questions").EnumerateArray().ToList();
        // "Organizers can't edit these preset questions": the label is the standard one.
        (questions[0].GetProperty("preset").GetString(), questions[0].GetProperty("label").GetString()).Should().Be(("jobTitle", "Job title"));
        questions[1].GetProperty("choices").EnumerateArray().Select(c => c.GetString()).Should().Equal("1-10", "11-100", "More");
        questions[2].GetProperty("kind").GetString().Should().Be("yesNo");

        Task<HttpResponseMessage> Register(string email, Dictionary<string, string> answers) =>
            anon.PostAsJsonAsync($"/api/v1/webinars/{code}/register", new { name = "Ann", email, answers });
        (await RefusedAsync(await Register($"a-{tenant}@ext.test", new() { ["job"] = "CTO", ["size"] = "50" }))).Should().Be((HttpStatusCode.BadRequest, "webinar_answers_invalid"));
        (await RefusedAsync(await Register($"a-{tenant}@ext.test", new() { ["job"] = "CTO", ["size"] = "More", ["news"] = "maybe" })))
            .Should().Be((HttpStatusCode.BadRequest, "webinar_answers_invalid"));
        ((RegistrationStatus)(await DataAsync(await Register($"a-{tenant}@ext.test", new() { ["job"] = "CTO", ["size"] = "11-100", ["news"] = "yes" }))).GetInt32())
            .Should().Be(RegistrationStatus.Registered);

        // "Standard and required only": custom questions refused, standard ones still allowed; "Required only": none.
        var policy = (await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies", new
        {
            type = (int)PolicyType.LiveEvents, name = "Standard only", settings = new { allowedQuestionTypesInRegistrationForm = "DefaultAndPredefinedOnly" },
        }))).GetProperty("id").GetGuid();
        (await DataAsync(await org.GetAsync("/api/v1/me"))).GetProperty("registrationQuestions").GetString().Should().Be("DefaultAndPredefinedOnly");
        (await RefusedAsync(await org.PostAsJsonAsync("/api/v1/webinars", Webinar([new { id = "q", label = "Why?", required = false }]))))
            .Should().Be((HttpStatusCode.Forbidden, "webinar_question_type_disabled"));
        await DataAsync(await org.PostAsJsonAsync("/api/v1/webinars", Webinar([new { id = "c", label = "", required = false, preset = "country" }])));
        await DataAsync(await admin.PutAsJsonAsync($"/api/v1/admin/policies/{policy}", new
        {
            type = (int)PolicyType.LiveEvents, name = "Required only", settings = new { allowedQuestionTypesInRegistrationForm = "DefaultOnly" },
        }));
        (await RefusedAsync(await org.PostAsJsonAsync("/api/v1/webinars", Webinar([new { id = "c", label = "", required = false, preset = "country" }]))))
            .Should().Be((HttpStatusCode.Forbidden, "webinar_question_type_disabled"));
        await DataAsync(await org.PostAsJsonAsync("/api/v1/webinars", Webinar([])));
    }

    [Fact]
    public async Task Registrants_read_and_accept_the_legal_terms_the_organiser_wrote()
    {
        // T-661: "You can also include legal terms for potential attendees to view and accept"; "Legal terms" is a standard question.
        var tenant = "lt-" + Guid.NewGuid().ToString("N")[..10];
        var org = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Organiser")), "en");
        // The terms are the organiser's to write; without them the question is malformed.
        (await RefusedAsync(await org.PostAsJsonAsync("/api/v1/webinars", Webinar([new { id = "t", label = "", required = true, preset = "legalTerms" }]))))
            .Should().Be((HttpStatusCode.BadRequest, "validation_failed"));
        (await RefusedAsync(await org.PostAsJsonAsync("/api/v1/webinars", Webinar([new { id = "c", label = "", required = false, preset = "city", terms = "x" }]))))
            .Should().Be((HttpStatusCode.BadRequest, "validation_failed"));
        var meeting = await DataAsync(await org.PostAsJsonAsync("/api/v1/webinars", Webinar(
            [new { id = "t", label = "", required = true, preset = "legalTerms", terms = "  Recordings may be shared.\nNo resale.  " }])));
        var code = meeting.GetProperty("joinCode").GetString()!;
        var anon = stack.Client(language: "en");
        var question = (await DataAsync(await anon.GetAsync($"/api/v1/webinars/{code}"))).GetProperty("questions").EnumerateArray().Single();
        (question.GetProperty("label").GetString(), question.GetProperty("terms").GetString()).Should().Be(("Legal terms", "Recordings may be shared.\nNo resale."));

        Task<HttpResponseMessage> Register(string email, Dictionary<string, string> answers) =>
            anon.PostAsJsonAsync($"/api/v1/webinars/{code}/register", new { name = "Ann", email, answers });
        (await RefusedAsync(await Register($"a-{tenant}@ext.test", []))).Should().Be((HttpStatusCode.BadRequest, "webinar_answers_invalid"));
        (await RefusedAsync(await Register($"a-{tenant}@ext.test", new() { ["t"] = "no" }))).Should().Be((HttpStatusCode.BadRequest, "webinar_answers_invalid"));
        ((RegistrationStatus)(await DataAsync(await Register($"a-{tenant}@ext.test", new() { ["t"] = "yes" }))).GetInt32()).Should().Be(RegistrationStatus.Registered);
    }

    [Fact]
    public async Task Registration_closes_when_the_webinar_ends_or_at_the_end_time_the_organiser_set()
    {
        // T-649: "By default, registration is open until the event ends unless the organizer enables and sets a different registration end time."
        var tenant = "re-" + Guid.NewGuid().ToString("N")[..10];
        var org = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Organiser")), "en");
        var anon = stack.Client(language: "en");
        object Settings(DateTimeOffset? registrationEndsAt) => new
        {
            @public = true, capacity = (int?)null, requireApproval = false, waitlist = false, questions = Array.Empty<object>(), registrationOpen = true, registrationEndsAt,
        };
        object Create(DateTimeOffset start, DateTimeOffset end, DateTimeOffset? registrationEndsAt) => new
        {
            title = "Launch", startAt = start, endAt = end, timeZone = "UTC", presenterIds = Array.Empty<Guid>(), settings = Settings(registrationEndsAt),
        };
        Task<HttpResponseMessage> Register(string code, string email) =>
            anon.PostAsJsonAsync($"/api/v1/webinars/{code}/register", new { name = "Ann", email, answers = new Dictionary<string, string>() });

        // The end time must come before the webinar ends.
        var start = DateTimeOffset.UtcNow.AddDays(2);
        (await RefusedAsync(await org.PostAsJsonAsync("/api/v1/webinars", Create(start, start.AddHours(1), start.AddHours(1)))))
            .Should().Be((HttpStatusCode.BadRequest, "webinar_registration_end_invalid"));

        // An end time already past closes registration; moving it later opens it again.
        var meeting = await DataAsync(await org.PostAsJsonAsync("/api/v1/webinars", Create(start, start.AddHours(1), DateTimeOffset.UtcNow.AddMinutes(-1))));
        var (id, code) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("joinCode").GetString()!);
        (await DataAsync(await anon.GetAsync($"/api/v1/webinars/{code}"))).GetProperty("registrationOpen").GetBoolean().Should().BeFalse();
        (await RefusedAsync(await Register(code, $"a-{tenant}@ext.test"))).Should().Be((HttpStatusCode.Conflict, "webinar_registration_closed"));
        var later = start.AddMinutes(-30);
        (await DataAsync(await org.PutAsJsonAsync($"/api/v1/meetings/{id}/webinar", Settings(later)))).GetProperty("registrationEndsAt").GetDateTimeOffset()
            .Should().Be(later);
        (await DataAsync(await anon.GetAsync($"/api/v1/webinars/{code}"))).GetProperty("registrationOpen").GetBoolean().Should().BeTrue();
        ((RegistrationStatus)(await DataAsync(await Register(code, $"a-{tenant}@ext.test"))).GetInt32()).Should().Be(RegistrationStatus.Registered);

        // Without an end time, a webinar that is over takes no one.
        var past = DateTimeOffset.UtcNow.AddHours(-2);
        var over = (await DataAsync(await org.PostAsJsonAsync("/api/v1/webinars", Create(past, past.AddHours(1), null)))).GetProperty("joinCode").GetString()!;
        (await DataAsync(await anon.GetAsync($"/api/v1/webinars/{over}"))).GetProperty("registrationOpen").GetBoolean().Should().BeFalse();
        (await RefusedAsync(await Register(over, $"b-{tenant}@ext.test"))).Should().Be((HttpStatusCode.Conflict, "webinar_registration_closed"));
    }
    [Fact]
    public async Task Registration_opens_at_the_start_time_the_organiser_set_and_the_page_says_when()
    {
        // T-650: "Limit when potential attendees can register for the webinar by setting registration start and end times."
        var tenant = "rs-" + Guid.NewGuid().ToString("N")[..10];
        var org = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Organiser")), "en");
        var anon = stack.Client(language: "en");
        var start = DateTimeOffset.UtcNow.AddDays(2);
        object Settings(DateTimeOffset? opens, DateTimeOffset? closes) => new
        {
            @public = true, capacity = (int?)null, requireApproval = false, waitlist = false, questions = Array.Empty<object>(), registrationOpen = true,
            registrationStartsAt = opens, registrationEndsAt = closes,
        };
        object Create(DateTimeOffset? opens, DateTimeOffset? closes) => new
        {
            title = "Launch", startAt = start, endAt = start.AddHours(1), timeZone = "UTC", presenterIds = Array.Empty<Guid>(), settings = Settings(opens, closes),
        };

        // Opening must come before closing (and before the webinar ends).
        (await RefusedAsync(await org.PostAsJsonAsync("/api/v1/webinars", Create(start.AddHours(-2), start.AddHours(-3)))))
            .Should().Be((HttpStatusCode.BadRequest, "webinar_registration_end_invalid"));

        var opens = DateTimeOffset.UtcNow.AddDays(1);
        var meeting = await DataAsync(await org.PostAsJsonAsync("/api/v1/webinars", Create(opens, null)));
        var (id, code) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("joinCode").GetString()!);
        var page = await DataAsync(await anon.GetAsync($"/api/v1/webinars/{code}"));
        page.GetProperty("registrationOpen").GetBoolean().Should().BeFalse();
        page.GetProperty("registrationOpensAt").GetDateTimeOffset().Should().BeCloseTo(opens, TimeSpan.FromMilliseconds(1));
        (await RefusedAsync(await anon.PostAsJsonAsync($"/api/v1/webinars/{code}/register",
            new { name = "Ann", email = $"a-{tenant}@ext.test", answers = new Dictionary<string, string>() }))).Should().Be((HttpStatusCode.Conflict, "webinar_registration_closed"));

        // Opened now: people register.
        await DataAsync(await org.PutAsJsonAsync($"/api/v1/meetings/{id}/webinar", Settings(DateTimeOffset.UtcNow.AddMinutes(-1), null)));
        page = await DataAsync(await anon.GetAsync($"/api/v1/webinars/{code}"));
        (page.GetProperty("registrationOpen").GetBoolean(), page.GetProperty("registrationOpensAt").ValueKind).Should().Be((true, JsonValueKind.Null));
    }
}
