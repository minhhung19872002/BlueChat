using BlueChat.Api.Web;
using BlueChat.Application.Features.Meetings;
using BlueChat.Domain;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>Webinars (T-185–T-188, docs/00 D60): organisers create and manage them; anyone with the link (public) registers.</summary>
[ApiController]
[Route("api/v1")]
[SelfGuarded("Organiser routes require the meeting's organiser; the registration page and registering are public by design (private webinars check the session).")]
public sealed class WebinarsController(IMediator mediator) : ControllerBase
{
    public sealed record CreateBody(string Title, string? DescriptionHtml, DateTimeOffset StartAt, DateTimeOffset EndAt, string TimeZone,
        IReadOnlyList<Guid>? PresenterIds, WebinarSettingsDto Settings, bool? Publish = null);

    public sealed record RegisterBody(string? Name, string? Email, Dictionary<string, string>? Answers);

    public sealed record CancelBody(string Token);

    public sealed record AnswerBody(RegistrationStatus Status);

    public sealed record RecordingBody(Guid? RecordingId);

    [HttpPost("webinars")]
    public async Task<ApiResponse<MeetingDto>> Create(CreateBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CreateWebinar(body.Title ?? "", body.DescriptionHtml, body.StartAt, body.EndAt, body.TimeZone ?? "",
            body.PresenterIds ?? [], body.Settings, body.Publish ?? true), ct));

    [HttpGet("meetings/{meetingId:guid}/webinar")]
    public async Task<ApiResponse<WebinarSettingsDto>> Settings(Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetWebinarSettings(meetingId), ct));

    [HttpPut("meetings/{meetingId:guid}/webinar")]
    public async Task<ApiResponse<WebinarSettingsDto>> UpdateSettings(Guid meetingId, WebinarSettingsDto body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new UpdateWebinarSettings(meetingId, body), ct));

    /// <summary>"Publish site" (T-860): the draft's event page and registration open to potential attendees.</summary>
    [HttpPost("meetings/{meetingId:guid}/webinar/publish")]
    public async Task<ApiResponse<WebinarSettingsDto>> Publish(Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new PublishWebinar(meetingId), ct));

    /// <summary>The Events app's Discover tab (T-863): my organisation's published webinars, and its town halls shown there (T-1042), still to come;
    /// <paramref name="past"/>: the past town halls whose recording is published (T-1044).</summary>
    [HttpGet("events/discover")]
    [SelfGuarded("The organisation's own published webinars; the tenant filter scopes the list.")]
    public async Task<ApiResponse<IReadOnlyList<DiscoverableEventDto>>> Discover(CancellationToken ct, [FromQuery] bool past = false) =>
        ApiResponse.Ok(await mediator.Send(new GetDiscoverableEvents(past), ct));

    /// <summary>"Duplicate" (T-861): a new draft webinar like this one.</summary>
    [HttpPost("meetings/{meetingId:guid}/webinar/duplicate")]
    public async Task<ApiResponse<MeetingDto>> Duplicate(Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new DuplicateWebinar(meetingId), ct));

    public sealed record PresenterBody(string Name, string Email);

    public sealed record SitePresentersBody(IReadOnlyList<Guid>? Order, IReadOnlyList<Guid>? Hidden);

    public sealed record PresenterBioBody(string? Title, string? Bio, Guid? PhotoFileId, bool? KeepPhoto);

    /// <summary>A presenter's bio and photo on the event site (T-868).</summary>
    [HttpPut("meetings/{meetingId:guid}/webinar/site-presenters/{presenterId:guid}/bio")]
    public async Task<ApiResponse<IReadOnlyList<SitePresenterDto>>> SetPresenterBio(Guid meetingId, Guid presenterId, PresenterBioBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetPresenterBio(meetingId, presenterId, body.Title, body.Bio, body.PhotoFileId, body.KeepPhoto == true), ct));

    [AllowAnonymous]
    [HttpGet("events/{code}/presenters/{presenterId:guid}/photo")]
    public async Task<IActionResult> PresenterPhoto(string code, Guid presenterId, CancellationToken ct)
    {
        var stored = await mediator.Send(new GetPresenterPhoto(code, presenterId), ct);
        Response.RegisterForDisposeAsync(stored);
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.CacheControl = "public, max-age=300";
        return File(stored.Content, stored.ContentType.StartsWith("image/", StringComparison.Ordinal) ? stored.ContentType : "application/octet-stream");
    }

    /// <summary>Presenters on the event site (T-865): their order and who is hidden from attendees.</summary>
    [HttpGet("meetings/{meetingId:guid}/webinar/site-presenters")]
    public async Task<ApiResponse<IReadOnlyList<SitePresenterDto>>> SitePresenters(Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetSitePresenters(meetingId), ct));

    [HttpPut("meetings/{meetingId:guid}/webinar/site-presenters")]
    public async Task<ApiResponse<IReadOnlyList<SitePresenterDto>>> SaveSitePresenters(Guid meetingId, SitePresentersBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SaveSitePresenters(meetingId, body.Order ?? [], body.Hidden ?? []), ct));

    /// <summary>External presenters (T-864): each with their own link past the lobby.</summary>
    [HttpGet("meetings/{meetingId:guid}/webinar/external-presenters")]
    public async Task<ApiResponse<IReadOnlyList<ExternalPresenterDto>>> ExternalPresenters(Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetExternalPresenters(meetingId), ct));

    [HttpPost("meetings/{meetingId:guid}/webinar/external-presenters")]
    public async Task<ApiResponse<ExternalPresenterDto>> AddExternalPresenter(Guid meetingId, PresenterBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AddExternalPresenter(meetingId, body.Name ?? "", body.Email ?? ""), ct));

    [HttpPost("meetings/{meetingId:guid}/webinar/external-presenters/{presenterId:guid}/link")]
    public async Task<ApiResponse<ExternalPresenterDto>> RenewExternalPresenterLink(Guid meetingId, Guid presenterId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new RenewExternalPresenterLink(meetingId, presenterId), ct));

    [HttpDelete("meetings/{meetingId:guid}/webinar/external-presenters/{presenterId:guid}")]
    public async Task<ApiResponse<object>> RemoveExternalPresenter(Guid meetingId, Guid presenterId, CancellationToken ct)
    {
        await mediator.Send(new RemoveExternalPresenter(meetingId, presenterId), ct);
        return ApiResponse.Ok<object>(new { removed = true });
    }

    [HttpGet("meetings/{meetingId:guid}/webinar/registrations")]
    public async Task<ApiResponse<IReadOnlyList<WebinarRegistrationDto>>> Registrations(Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetWebinarRegistrations(meetingId), ct));

    [HttpPut("meetings/{meetingId:guid}/webinar/registrations/{registrationId:guid}")]
    public async Task<ApiResponse<WebinarRegistrationDto>> Answer(Guid meetingId, Guid registrationId, AnswerBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AnswerWebinarRegistration(meetingId, registrationId, body.Status), ct));

    [HttpGet("meetings/{meetingId:guid}/webinar/registrations/export")]
    public async Task<IActionResult> Export(Guid meetingId, CancellationToken ct) =>
        File(System.Text.Encoding.UTF8.GetBytes(await mediator.Send(new ExportWebinarRegistrations(meetingId), ct)), "text/csv; charset=utf-8", "registrations.csv");

    /// <summary>An event's banner or logo (T-337), for its page and mails: anyone with the code.</summary>
    [AllowAnonymous]
    [HttpGet("events/{code}/{image:regex(^(banner|logo)$)}")]
    public async Task<IActionResult> Image(string code, string image, CancellationToken ct)
    {
        var stored = await mediator.Send(new BlueChat.Application.Features.Meetings.GetEventImage(code,
            image == "banner" ? BlueChat.Application.Features.Meetings.EventImage.Banner : BlueChat.Application.Features.Meetings.EventImage.Logo), ct);
        Response.RegisterForDisposeAsync(stored);
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.CacheControl = "public, max-age=300";
        return File(stored.Content, stored.ContentType.StartsWith("image/", StringComparison.Ordinal) ? stored.ContentType : "application/octet-stream");
    }

    [AllowAnonymous]
    [HttpGet("webinars/{code}")]
    public async Task<ApiResponse<WebinarPageDto>> Page(string code, [FromQuery] bool view, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetWebinarPage(code, view), ct));

    /// <summary>Registration insights (T-870): counts by status, page views, who came.</summary>
    [HttpGet("meetings/{meetingId:guid}/webinar/insights")]
    public async Task<ApiResponse<WebinarInsightsDto>> Insights(Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetWebinarInsights(meetingId), ct));

    [AllowAnonymous]
    [HttpPost("webinars/{code}/register")]
    public async Task<ApiResponse<RegistrationStatus>> Register(string code, RegisterBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new RegisterForWebinar(code, body.Name, body.Email, body.Answers, HttpContext.Connection.RemoteIpAddress?.ToString()), ct));

    /// <summary>Publishes one of the webinar's recordings to its registrants, or takes it back (T-654).</summary>
    [HttpPut("meetings/{meetingId:guid}/webinar/recording")]
    public async Task<ApiResponse<WebinarSettingsDto>> PublishRecording(Guid meetingId, RecordingBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new PublishWebinarRecording(meetingId, body.RecordingId), ct));

    /// <summary>The organiser's wording of the registrant mails (T-655).</summary>
    [HttpGet("meetings/{meetingId:guid}/webinar/mails")]
    public async Task<ApiResponse<IReadOnlyDictionary<string, WebinarMailTemplate>>> Mails(Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetWebinarMails(meetingId), ct));

    [HttpPut("meetings/{meetingId:guid}/webinar/mails")]
    public async Task<ApiResponse<IReadOnlyDictionary<string, WebinarMailTemplate>>> SetMails(Guid meetingId, Dictionary<string, WebinarMailTemplate> body,
        CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new SetWebinarMails(meetingId, body), ct));

    /// <summary>The published recording for a registrant's own link (T-654).</summary>
    [AllowAnonymous]
    [HttpGet("webinars/{code}/recording")]
    public async Task<ApiResponse<BlueChat.Application.Features.Calls.RecordingDto>> Recording(string code, [FromQuery] string? t, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetWebinarRecording(code, t ?? ""), ct));

    [AllowAnonymous]
    [HttpGet("webinars/{code}/recording/files/{file}")]
    public async Task<IActionResult> RecordingFile(string code, string file, [FromQuery] string? t,
        [FromServices] BlueChat.Infrastructure.Storage.IObjectStore store, CancellationToken ct) =>
        await RecordingFiles.ServeAsync(this, store, await mediator.Send(new GetWebinarRecordingFile(code, t ?? "", file), ct), ct);

    [AllowAnonymous]
    [HttpPost("webinars/{code}/cancel")]
    public async Task<ApiResponse<bool>> Cancel(string code, CancelBody body, CancellationToken ct)
    {
        await mediator.Send(new CancelWebinarRegistration(code, body.Token ?? ""), ct);
        return ApiResponse.Ok(true);
    }
}
