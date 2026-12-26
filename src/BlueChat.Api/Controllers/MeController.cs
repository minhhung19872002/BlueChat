using BlueChat.Api.Web;
using BlueChat.Application.Features.Me;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

[ApiController]
[Route("api/v1/me")]
[SelfGuarded("Reads and writes only the caller's own profile and settings.")]
public sealed class MeController(IMediator mediator) : ControllerBase
{
    [HttpGet]
    public async Task<ApiResponse<MeDto>> Get(CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new GetMe(), ct));

    [HttpGet("settings")]
    public async Task<ApiResponse<UserSettingsDto>> GetSettings(CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetMySettings(), ct));

    [HttpPut("settings")]
    public async Task<ApiResponse<UserSettingsDto>> PutSettings(UserSettingsDto settings, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new UpdateMySettings(settings), ct));

    /// <summary>My name pronunciation (T-751): the recording is the request body (at most 512 KB); its type comes from its bytes.</summary>
    [HttpPut("name-pronunciation")]
    [RequestSizeLimit(BlueChat.Application.Features.People.NamePronunciationRules.MaxBytes + 1024)]
    public async Task<ApiResponse<object>> SetNamePronunciation(CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        await Request.Body.CopyToAsync(buffer, ct);
        await mediator.Send(new BlueChat.Application.Features.People.SetNamePronunciation(buffer.ToArray()), ct);
        return ApiResponse.Ok<object>(new { saved = true });
    }

    [HttpDelete("name-pronunciation")]
    public async Task<ApiResponse<object>> DeleteNamePronunciation(CancellationToken ct)
    {
        await mediator.Send(new BlueChat.Application.Features.People.DeleteNamePronunciation(), ct);
        return ApiResponse.Ok<object>(new { deleted = true });
    }

    /// <summary>People of other organisations the caller blocked (T-742: "Settings > Privacy > Edit blocked contacts").</summary>
    [HttpGet("blocked-contacts")]
    public async Task<ApiResponse<IReadOnlyList<BlueChat.Application.Features.Chat.BlockedContactDto>>> BlockedContacts(CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new BlueChat.Application.Features.Chat.GetBlockedContacts(), ct));

    /// <summary>The people whose call group the caller is in (T-767).</summary>
    [HttpGet("call-group-memberships")]
    public async Task<ApiResponse<IReadOnlyList<CallGroupMembershipDto>>> CallGroupMemberships(CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetMyCallGroupMemberships(), ct));

    /// <summary>The people the caller takes calls for as their delegate (T-530).</summary>
    [HttpGet("delegators")]
    public async Task<ApiResponse<IReadOnlyList<DelegatorDto>>> Delegators(CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new GetMyDelegators(), ct));

    /// <summary>A delegator's call and delegate settings, for a delegate they let manage them (T-540).</summary>
    [HttpGet("delegators/{delegatorId:guid}/call-settings")]
    public async Task<ApiResponse<DelegatorCallSettingsDto>> DelegatorCallSettings(Guid delegatorId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetDelegatorCallSettings(delegatorId), ct));

    [HttpPut("delegators/{delegatorId:guid}/call-settings")]
    public async Task<ApiResponse<DelegatorCallSettingsDto>> PutDelegatorCallSettings(Guid delegatorId, DelegatorCallSettingsDto settings, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new UpdateDelegatorCallSettings(delegatorId, settings), ct));

    /// <summary>The Discover feed (T-840): posts by others in my channels, newest activity first; older ones with <c>before</c>.</summary>
    [HttpGet("discover")]
    public async Task<ApiResponse<IReadOnlyList<BlueChat.Application.Features.Teams.DiscoverPostDto>>> Discover([FromQuery] DateTimeOffset? before = null,
        [FromQuery] int limit = 20, CancellationToken ct = default) =>
        ApiResponse.Ok(await mediator.Send(new BlueChat.Application.Features.Teams.GetDiscoverFeed(before, limit), ct));

    /// <summary>Channel posts the caller follows (T-047, the "Followed threads" quick view).</summary>
    [HttpGet("followed-posts")]
    public async Task<ApiResponse<IReadOnlyList<BlueChat.Application.Features.Teams.FollowedPostDto>>> FollowedPosts([FromQuery] int limit = 50, CancellationToken ct = default) =>
        ApiResponse.Ok(await mediator.Send(new BlueChat.Application.Features.Teams.GetFollowedPosts(limit), ct));

    /// <summary>Marks the replies in a followed post as read without opening it (T-972).</summary>
    [HttpPost("followed-posts/{postId:guid}/read")]
    public async Task<ApiResponse<object>> FollowedPostRead(Guid postId, CancellationToken ct)
    {
        await mediator.Send(new BlueChat.Application.Features.Teams.MarkFollowedPost(postId, true), ct);
        return ApiResponse.Ok<object>(new { });
    }

    /// <summary>Marks the newest reply in a followed post as unread (T-972).</summary>
    [HttpPost("followed-posts/{postId:guid}/unread")]
    public async Task<ApiResponse<object>> FollowedPostUnread(Guid postId, CancellationToken ct)
    {
        await mediator.Send(new BlueChat.Application.Features.Teams.MarkFollowedPost(postId, false), ct);
        return ApiResponse.Ok<object>(new { });
    }

    /// <summary>The organisation's custom app tiles from BlueAdmin (P-CHAT-15); an empty list when BlueAdmin has none or does not answer.</summary>
    [HttpGet("organisation-tiles")]
    public async Task<ApiResponse<IReadOnlyList<BlueChat.Infrastructure.Identity.OrganisationTile>>> OrganisationTiles(CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new BlueChat.Application.Features.Apps.GetOrganisationTiles(), ct));

    /// <summary>The organisation's messages for me from BlueAdmin (P-CHAT-18); an empty list when there are none or BlueAdmin does not answer.</summary>
    [HttpGet("organisation-messages")]
    public async Task<ApiResponse<IReadOnlyList<BlueChat.Infrastructure.Identity.OrganisationMessage>>> OrganisationMessages(CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new BlueChat.Application.Features.Apps.GetOrganisationMessages(), ct));

    public sealed record OrganisationMessageEventBody(string Event);

    /// <summary>What I did with an organisation message: SHOWN, CLICKED or DISMISSED (P-CHAT-18).</summary>
    [HttpPost("organisation-messages/{id}/events")]
    public async Task<ApiResponse<bool>> OrganisationMessageEvent(string id, OrganisationMessageEventBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new BlueChat.Application.Features.Apps.ReportOrganisationMessage(id, body.Event), ct));

    [HttpGet("notifying-apps")]
    public async Task<ApiResponse<IReadOnlyList<NotifyingAppDto>>> NotifyingApps(CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetNotifyingApps(), ct));

    public sealed record SpeedDialBody(IReadOnlyList<Guid> UserIds);

    public sealed record ContactGroupsBody(IReadOnlyList<StoredContactGroup> Groups);

    /// <summary>My contact groups (T-489), each with its people's current names.</summary>
    [HttpGet("contact-groups")]
    public async Task<ApiResponse<IReadOnlyList<ContactGroupDto>>> GetContactGroups(CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetContactGroups(), ct));

    /// <summary>Replaces my contact groups (T-489): at most 64, names unique, at most 100 people each.</summary>
    [HttpPut("contact-groups")]
    public async Task<ApiResponse<IReadOnlyList<ContactGroupDto>>> PutContactGroups(ContactGroupsBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetContactGroups(body.Groups ?? []), ct));

    [HttpGet("speed-dial")]
    public async Task<ApiResponse<IReadOnlyList<SpeedDialEntry>>> GetSpeedDial(CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetSpeedDial(), ct));

    [HttpPut("speed-dial")]
    public async Task<ApiResponse<IReadOnlyList<SpeedDialEntry>>> PutSpeedDial(SpeedDialBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetSpeedDial(body.UserIds ?? []), ct));

    /// <summary>Feedback for the organisation's administrators (P-CHAT-14); the sender is kept only when they allow contact.</summary>
    [HttpPost("feedback")]
    public async Task<ApiResponse<SendFeedbackResult>> SendFeedback(SendFeedback body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(body, ct));
}
