using BlueChat.Api.Web;
using BlueChat.Application.Features.Calls;
using BlueChat.Domain;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>The organisation's meeting settings (T-804: Set-CsTeamsMeetingConfiguration).</summary>
[ApiController]
[Authorize]
[Route("api/v1/admin/meeting-settings")]
public sealed class AdminMeetingSettingsController(IMediator mediator) : ControllerBase
{
    /// <summary>The whole set: invitation fields left out or null are cleared.</summary>
    public sealed record SettingsBody(bool FeedbackSurveyForAnonymousUsers, string? LogoUrl = null, string? LegalUrl = null, string? HelpUrl = null,
        string? FooterText = null, bool ReportMeeting = true, bool SimultaneousSharing = true);

    [HttpGet]
    [RequirePermission(Permissions.PoliciesView)]
    public async Task<ApiResponse<MeetingSettingsDto>> Get(CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new GetMeetingSettings(), ct));

    [HttpPut]
    [RequirePermission(Permissions.PoliciesEdit)]
    public async Task<ApiResponse<MeetingSettingsDto>> Put(SettingsBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetMeetingSettings(body.FeedbackSurveyForAnonymousUsers, body.LogoUrl, body.LegalUrl, body.HelpUrl, body.FooterText, body.ReportMeeting,
            body.SimultaneousSharing), ct));
}
