using System.Text.Json;
using BlueChat.Application.Features.Meetings;
using BlueChat.Domain;
using BlueChat.Infrastructure.Calls;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Presence;
using BlueChat.Infrastructure.Realtime;
using BlueChat.Media;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BlueChat.Application.Features.Calls;

/// <summary>An audio or video call in a chat (T-130–T-133, docs/00 D34).</summary>
/// <param name="Recording">Being recorded now (spec §6.7): everyone in the call shows the banner, latecomers too.</param>
public sealed record CallDto(Guid Id, Guid ConversationId, bool Video, CallState State, Guid StartedBy, DateTimeOffset StartedAt,
    DateTimeOffset? AnsweredAt, DateTimeOffset? EndedAt, IReadOnlyList<CallParticipantDto> Participants, bool Recording = false, int? Audience = null,
    bool ScreenShare = false, bool DelegatesLocked = false,
    /// <summary>Someone in the call on their own line asked for a tone when a delegate joins (T-534).</summary>
    bool AnnounceDelegates = false,
    /// <summary>Parked (T-535): waiting for someone to pick it up with its code.</summary>
    bool Parked = false,
    /// <summary>A meeting with language interpretation (T-597, T-599): its interpreters, so everyone hears a change at once.</summary>
    IReadOnlyList<BlueChat.Application.Features.Meetings.MeetingInterpreter>? Interpreters = null,
    /// <summary>A one-on-one call: recorded as the calling policy says, not the meeting policy (T-637).</summary>
    bool OneOnOne = false,
    /// <summary>People holding the call whose calling policy turns music on hold off (T-638): those they hold hear silence.</summary>
    IReadOnlyList<Guid>? SilentHold = null,
    /// <summary>"Let people edit their display name" is on in this meeting (T-664): those in it may give themselves a name here.</summary>
    bool NamesEditable = false,
    /// <summary>The organisation limits presenters (T-665): they neither mute nor remove others; nor lower others' hands or turn attendees' mics
    /// and cameras on or off, unless the meeting manages what attendees see.</summary>
    bool PresentersLimited = false,
    /// <summary>The meeting is full (T-722): newcomers join view-only, which its organisers and presenters are told.</summary>
    bool AtCapacity = false,
    /// <summary>The timer on the meeting stage (T-746), for everyone in it.</summary>
    CallTimerDto? Timer = null,
    /// <summary>Recorded under explicit consent (T-768): unmuting, the camera or sharing first asks for consent.</summary>
    bool ConsentRequired = false,
    /// <summary>Transferred to someone's voicemail (T-781): this person leaves the call to leave the message.</summary>
    Guid? VoicemailFrom = null,
    /// <summary>Call context (T-784): this person may read what the one who transferred the call told them (calls/{id}/context).</summary>
    Guid? ContextFor = null,
    /// <summary>"Call merge" (T-786): everyone in this call moves to that one.</summary>
    Guid? MergedInto = null,
    /// <summary>End-to-end encrypted (T-790): the two people agree a key through their <c>E2eeKey</c>s and encrypt every frame.</summary>
    bool EndToEnd = false,
    /// <summary>An end-to-end encrypted meeting (T-791): the group key's generation and who made it.</summary>
    int E2eeEpoch = 0,
    Guid? E2eeLeader = null);

/// <summary>A meeting stage timer (T-746): set for <c>Seconds</c>; running until <c>EndsAt</c>, or paused with <c>RemainingSeconds</c> left.</summary>
public sealed record CallTimerDto(int Seconds, DateTimeOffset? EndsAt, int? RemainingSeconds);

/// <summary><see cref="Guest"/>: an anonymous guest (T-178) — shown with an "Unverified" label.</summary>
public sealed record CallParticipantDto(Guid UserId, CallResponse Response, DateTimeOffset? JoinedAt, CallRole? Role = null, string? DisplayName = null,
    bool Guest = false, bool MicDisabled = false, bool CameraDisabled = false,
    /// <summary>How the person relates to the organisation, for the trust badge (T-329): 1 a guest account, 2 from another organisation.</summary>
    int Trust = 0,
    /// <summary>Someone of another organisation whose message request to someone here looked like impersonation and is unanswered
    /// (T-330): "scam suspected" by their name.</summary>
    bool ScamSuspected = false,
    /// <summary>A guest whose browser looked automated (T-515): "suspected bot" by their name.</summary>
    bool SuspectedBot = false,
    /// <summary>Rung for someone else's one-on-one call (T-528): whose.</summary>
    string? OnBehalfOfName = null,
    /// <summary>A delegate resumed this person's held call (T-541): who; their own leg ends.</summary>
    string? HandedOverToName = null,
    /// <summary>An interpreter's language now (T-598), when they switched from the one in the meeting's options.</summary>
    string? InterpretingInto = null,
    /// <summary>An attendee brought on screen (T-602).</summary>
    bool BroughtOnScreen = false,
    /// <summary>The name shown is one they gave themselves in this meeting (T-664): "(Edited)" by it.</summary>
    bool NameEdited = false,
    /// <summary>Came in view-only after the meeting was full (T-719): not listed in the People panel (T-722).</summary>
    bool ViewOnly = false,
    /// <summary>Whose one-on-one call this person is rung for (T-767): their call group's notification for them.</summary>
    Guid? OnBehalfOf = null,
    /// <summary>Recording consent (T-768): not agreed yet while the meeting is recorded (no mic, camera or sharing); their answer.</summary>
    bool ConsentNeeded = false,
    bool? RecordingConsent = null,
    /// <summary>An end-to-end encrypted call (T-790): this person's public key for it.</summary>
    string? E2eeKey = null,
    /// <summary>An end-to-end encrypted meeting (T-791): the group key wrapped for this person.</summary>
    string? E2eeWrapped = null);

/// <summary>What a browser needs to join: the ticket and the node's signalling WebSocket.</summary>
public sealed record CallTicketDto(Guid CallId, string Ticket, string SignalUrl, string Participant, DateTimeOffset ExpiresAt,
    CallRole? Role = null, CallPermissions Permissions = CallPermissions.Microphone | CallPermissions.Camera | CallPermissions.ScreenShare | CallPermissions.React,
    Guid? MeetingId = null, bool PreventScreenCapture = false, CallWatermarkDto? Watermark = null, CallVideoDto? Video = null,
    bool Elsewhere = false, bool ViewOnly = false, int? MediaBitRateKb = null,
    /// <summary>The meeting has CART captions (T-793): captions come as <c>call.cart</c> events.</summary>
    bool CartCaptions = false,
    /// <summary>The organisers may chat with the lobby (T-802).</summary>
    bool LobbyChat = true);

/// <summary>What a town hall's presenters send (T-670): their camera and screen up to <paramref name="MaxHeight"/> lines, at a higher bitrate
/// where the organiser's events policy allows it.</summary>
public sealed record CallVideoDto(int MaxHeight, bool HighBitrate);

/// <summary>A meeting's watermarks (T-596): on shared content, on video, and the text drawn — the viewer's own email address.</summary>
public sealed record CallWatermarkDto(bool SharedContent, bool Video, string Text,
    /// <summary>How it looks, from the organiser's meeting policy (T-759): opacity in percent and the pattern ("Tiled" or "Centered").</summary>
    int VideoOpacity = BlueChat.Infrastructure.Policies.MeetingPolicySettings.DefaultWatermarkOpacity, string VideoPattern = "Tiled",
    int SharedContentOpacity = BlueChat.Infrastructure.Policies.MeetingPolicySettings.DefaultWatermarkOpacity, string SharedContentPattern = "Tiled");

/// <summary><c>ScreenShare</c> (T-481): started from "Share screen" in the chat, so the others are invited to watch a screen.</summary>
public sealed record StartCall(Guid ConversationId, bool Video, bool ScreenShare = false) : IRequest<CallDto>;

public sealed record GetCall(Guid CallId) : IRequest<CallDto>;

/// <summary>A ticket for the media node; <c>Consent</c>: I agree to the meeting's consent message (T-494);
/// <c>CaptureProtected</c>: the app joining keeps its window out of screen captures (T-592, the BlueChat Windows app).</summary>
/// <param name="Companion">Join as another device of mine, keeping the first one in the call (T-718, "Add this device").</param>
public sealed record GetCallTicket(Guid CallId, bool Consent = false, bool CaptureProtected = false, bool Companion = false) : IRequest<CallTicketDto>;

/// <summary>The consent message of a meeting's call before joining (T-494): required or not, its text and title in my language (T-1045; null:
/// BlueChat's default).</summary>
public sealed record MeetingConsentDto(bool Required, string? Message, string? Title = null);

public sealed record GetMeetingConsent(Guid CallId) : IRequest<MeetingConsentDto>;

public sealed class GetMeetingConsentHandler(CallAccess access, MeetingRooms rooms, BlueChat.Infrastructure.Policies.IPolicyResolver policies)
    : IRequestHandler<GetMeetingConsent, MeetingConsentDto>
{
    public async Task<MeetingConsentDto> Handle(GetMeetingConsent request, CancellationToken ct)
    {
        var call = await access.RequireAsync(request.CallId, ct);
        var meeting = await rooms.ForChatAsync(call.ConversationId, ct);
        if (meeting is null)
        {
            return new MeetingConsentDto(false, null);
        }

        // The organiser's meeting policy decides, as for the meetings they hold.
        var policy = await policies.MeetingAsync(meeting.OrganizerId, ct);
        var (title, message) = policy.RequirePreMeetingConsent ? policy.ConsentFor(System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName) : (null, null);
        return new MeetingConsentDto(policy.RequirePreMeetingConsent, message, title);
    }
}

/// <summary>"Participant consent acknowledgments are recorded in audit logs to support compliance, reporting, and governance processes." (T-1045)</summary>
public static class ConsentAudit
{
    public const string Action = "meeting.consent";

    public static BlueChat.Infrastructure.Audit.AuditEntry Entry(Meeting meeting, Guid callId, Guid? userId, string? guest) =>
        new(Action, AuditResult.Success, meeting.TenantId, userId, guest, Entity: "meeting", EntityId: meeting.Id.ToString("D"),
            NewValueJson: System.Text.Json.JsonSerializer.Serialize(new { callId, guest = guest is not null }));
}

public sealed record DeclineCall(Guid CallId) : IRequest<CallDto>;

/// <summary>I hang up (BUG-197): a call nobody answered yet stops ringing, and a one-on-one call is over for the other person too.</summary>
public sealed record HangUpCall(Guid CallId) : IRequest<CallDto>;

public sealed class StartCallValidator : AbstractValidator<StartCall>
{
    public StartCallValidator() => RuleFor(r => r.ConversationId).NotEmpty();
}

public sealed class GetCallValidator : AbstractValidator<GetCall>
{
    public GetCallValidator() => RuleFor(r => r.CallId).NotEmpty();
}

public sealed class GetCallTicketValidator : AbstractValidator<GetCallTicket>
{
    public GetCallTicketValidator() => RuleFor(r => r.CallId).NotEmpty();
}

public sealed class HangUpCallValidator : AbstractValidator<HangUpCall>
{
    public HangUpCallValidator() => RuleFor(r => r.CallId).NotEmpty();
}

public sealed class DeclineCallValidator : AbstractValidator<DeclineCall>
{
    public DeclineCallValidator() => RuleFor(r => r.CallId).NotEmpty();
}

/// <summary>Reading a call: the caller and the chat's current members.</summary>
public sealed class CallAccess(BlueChatDbContext db, ICurrentUser currentUser, IUserEventPublisher events, TimeProvider clock,
    BlueChat.Infrastructure.Policies.IPolicyResolver policies)
{
    public async Task<Call> RequireAsync(Guid callId, CancellationToken ct)
    {
        var call = await db.Calls.FirstOrDefaultAsync(c => c.Id == callId, ct) ?? throw AppException.NotFound("call_not_found");
        // The chat's members, and people added to this call who are not in the chat (T-134).
        if (!await IsMemberAsync(call.ConversationId, currentUser.UserId, ct)
            && !await db.CallParticipants.AnyAsync(p => p.CallId == call.Id && p.UserId == currentUser.UserId, ct))
        {
            throw AppException.NotFound("call_not_found");
        }

        return call;
    }

    public Task<bool> IsMemberAsync(Guid conversationId, Guid userId, CancellationToken ct) =>
        db.ConversationMembers.AnyAsync(m => m.ConversationId == conversationId && m.UserId == userId && m.LeftAt == null, ct);

    private async Task<IReadOnlyList<Guid>?> SilentHoldAsync(Call call, CancellationToken ct)
    {
        var holding = await db.CallParticipants.AsNoTracking().Where(p => p.CallId == call.Id && p.HeldAt != null && p.Response == CallResponse.Joined)
            .Select(p => p.UserId).ToListAsync(ct);
        var silent = new List<Guid>();
        foreach (var id in holding)
        {
            if ((await policies.CallingAsync(id, ct)).MusicOnHoldEnabledType == BlueChat.Infrastructure.Policies.MusicOnHold.Disabled)
            {
                silent.Add(id);
            }
        }

        return silent.Count == 0 ? null : silent;
    }

    /// <summary>The call as the caller may see it (a town hall's audience gets the short view, BUG-079).</summary>
    public Task<CallDto> DtoAsync(Call call, CancellationToken ct) =>
        currentUser.IsResolved ? DtoForAsync(call, currentUser.UserId, ct) : FullDtoAsync(call, ct);

    private async Task<CallDto> FullDtoAsync(Call call, CancellationToken ct)
    {
        // Names too: the lobby lists people the organiser may not share a chat with yet.
        var participants = await db.CallParticipants.AsNoTracking().Where(p => p.CallId == call.Id)
            .Select(p => new
            {
                p, DisplayName = p.MeetingName ?? p.GuestName ?? db.Users.Where(u => u.Id == p.UserId).Select(u => u.DisplayName).FirstOrDefault(),
                Trust = p.GuestName != null ? 0 : db.Users.Where(u => u.Id == p.UserId).Select(u => u.ExternalTenantId != null ? 2 : u.IsGuest ? 1 : 0).FirstOrDefault(),
                OnBehalfOfName = p.OnBehalfOf == null ? null : db.Users.Where(u => u.Id == p.OnBehalfOf).Select(u => u.DisplayName).FirstOrDefault(),
                HandedOverToName = p.HandedOverTo == null ? null : db.Users.Where(u => u.Id == p.HandedOverTo).Select(u => u.DisplayName).FirstOrDefault(),
            })
            .Where(x => x.DisplayName != null).OrderBy(x => x.p.CreatedAt)
            .Select(x => new CallParticipantDto(x.p.UserId, x.p.Response, x.p.JoinedAt, x.p.Role, x.DisplayName, x.p.GuestName != null,
                x.p.MicDisabled, x.p.CameraDisabled, x.Trust, false, x.p.SuspectedBot, x.OnBehalfOfName, x.HandedOverToName, x.p.InterpretingInto, x.p.BroughtOnScreen,
                x.p.MeetingName != null, x.p.ViewOnly, x.p.OnBehalfOf, x.p.ConsentNeeded, x.p.RecordingConsent, x.p.E2eeKey, x.p.E2eeWrapped)).ToListAsync(ct);
        var outsiders = participants.Where(p => p.Trust == 2).Select(p => p.UserId).ToList();
        if (outsiders.Count > 0)
        {
            var flagged = await ScamSuspectedAsync(outsiders, ct);
            participants = participants.Select(p => flagged.Contains(p.UserId) ? p with { ScamSuspected = true } : p).ToList();
        }

        var recording = await db.Recordings.AsNoTracking().AnyAsync(r => r.CallId == call.Id && r.Status == RecordingStatus.Recording, ct);
        return new CallDto(call.Id, call.ConversationId, call.Video, call.State, call.StartedBy, call.CreatedAt, call.AnsweredAt, call.EndedAt, participants,
            recording, ScreenShare: call.ScreenShare, DelegatesLocked: call.DelegatesLocked, AnnounceDelegates: participants.Any(p => p.OnBehalfOfName != null) && await AnnounceDelegatesAsync(call, ct),
            Parked: call.ParkCode != null, Interpreters: await InterpretersAsync(call, ct), VoicemailFrom: call.VoicemailFor is null ? null : call.VoicemailFrom,
            ContextFor: call.ContextTopic is null || call.State == CallState.Ended ? null : call.ContextFor, MergedInto: call.MergedInto,
            EndToEnd: call.EndToEnd, E2eeEpoch: call.E2eeEpoch, E2eeLeader: call.E2eeLeader,
            OneOnOne: await db.Conversations.AsNoTracking().AnyAsync(c => c.Id == call.ConversationId && c.Type == ConversationType.OneOnOne, ct),
            SilentHold: await SilentHoldAsync(call, ct), NamesEditable: await NamesEditableAsync(call, ct), PresentersLimited: await PresentersLimitedAsync(call, ct),
            AtCapacity: participants.Any(p => p.ViewOnly) || (participants.Count(p => p.Response == CallResponse.Joined && !p.ViewOnly)
                >= GetCallTicketHandler.MainMeetingCapacity - GetCallTicketHandler.ReservedForPresenters
                && await db.Meetings.AsNoTracking().AnyAsync(m => m.ConversationId == call.ConversationId && m.Type != MeetingType.TownHall, ct)),
            Timer: call.TimerSeconds is { } seconds ? new CallTimerDto(seconds, call.TimerEndsAt, call.TimerRemainingSeconds) : null,
            ConsentRequired: call.ConsentRequired);
    }

    private async Task<bool> PresentersLimitedAsync(Call call, CancellationToken ct)
    {
        var meeting = await db.Meetings.AsNoTracking().FirstOrDefaultAsync(m => m.ConversationId == call.ConversationId, ct);
        return meeting is not null && await policies.PresentersLimitedAsync(ct);
    }

    private async Task<bool> NamesEditableAsync(Call call, CancellationToken ct)
    {
        var meeting = await db.Meetings.AsNoTracking().Where(m => m.ConversationId == call.ConversationId).Select(m => new { m.Options, m.OrganizerId })
            .FirstOrDefaultAsync(ct);
        return meeting is not null && BlueChat.Application.Features.Meetings.MeetingOptionsDto.Read(meeting.Options).LetPeopleEditName
            && (await policies.MeetingAsync(meeting.OrganizerId, ct)).ParticipantNameChange;
    }

    private async Task<IReadOnlyList<BlueChat.Application.Features.Meetings.MeetingInterpreter>?> InterpretersAsync(Call call, CancellationToken ct)
    {
        var meeting = await db.Meetings.AsNoTracking().Where(m => m.ConversationId == call.ConversationId).Select(m => new { m.Options, m.OrganizerId })
            .FirstOrDefaultAsync(ct);
        // Also for meetings set up before the organiser's policy turned interpretation off (T-770).
        return meeting is not null && BlueChat.Application.Features.Meetings.MeetingOptionsDto.Read(meeting.Options) is { Interpretation: true } o
            && (await policies.MeetingAsync(meeting.OrganizerId, ct)).LiveInterpretationEnabledType != BlueChat.Infrastructure.Policies.LiveInterpretationMode.Disabled
            ? o.Interpreters : null;
    }

    private async Task<bool> AnnounceDelegatesAsync(Call call, CancellationToken ct)
    {
        // Only calls a delegate may join (T-533): one-on-one and group chats.
        var own = await db.CallParticipants.AsNoTracking().Where(p => p.CallId == call.Id && p.Response == CallResponse.Joined && p.OnBehalfOf == null)
            .Select(p => p.UserId).ToArrayAsync(ct);
        if (own.Length == 0 || !await db.Conversations.AnyAsync(c => c.Id == call.ConversationId
                && (c.Type == ConversationType.OneOnOne || c.Type == ConversationType.Group), ct))
        {
            return false;
        }

        return await db.UserSettings.FromSqlInterpolated(
                $"SELECT * FROM org.user_settings WHERE user_id = ANY({own}) AND (settings ->> 'announceDelegateJoins') = 'true'")
            .AnyAsync(ct);
    }

    /// <summary>
    /// The call as <paramref name="viewer"/> sees it. A town hall's attendees (T-189) see its organisers and presenters, themselves
    /// and how many watch, not the rest of the audience (as in Teams, "others are hidden from view").
    /// </summary>
    /// <summary>
    /// People of another organisation whose message request to someone here looked like impersonation and is unanswered (T-330): "scam
    /// suspected" by their name, and in a meeting they wait apart in the lobby whatever its options say (T-517).
    /// </summary>
    public async Task<HashSet<Guid>> ScamSuspectedAsync(IReadOnlyCollection<Guid> people, CancellationToken ct)
    {
        var outsiders = await db.Users.AsNoTracking().Where(u => people.Contains(u.Id) && u.ExternalTenantId != null).Select(u => u.Id).ToListAsync(ct);
        if (outsiders.Count == 0)
        {
            return [];
        }

        return (await (from member in db.ConversationMembers.AsNoTracking()
                       join chat in db.Conversations.AsNoTracking() on member.ConversationId equals chat.Id
                       where member.ImpersonationSuspected && member.ExternalState == ExternalChatState.Pending && member.LeftAt == null
                           && chat.Type == ConversationType.OneOnOne
                           && (outsiders.Contains(chat.DirectUserOneId!.Value) || outsiders.Contains(chat.DirectUserTwoId!.Value))
                       select chat.DirectUserOneId == member.UserId ? chat.DirectUserTwoId!.Value : chat.DirectUserOneId!.Value).ToListAsync(ct)).ToHashSet();
    }

    public async Task<CallDto> DtoForAsync(Call call, Guid viewer, CancellationToken ct)
    {
        var dto = await FullDtoAsync(call, ct);
        var meeting = await db.Meetings.AsNoTracking().FirstOrDefaultAsync(m => m.ConversationId == call.ConversationId, ct);
        return meeting?.Type == MeetingType.TownHall && IsAudience(meeting, viewer) ? Audience(dto, viewer) : dto;
    }

    private static bool IsAudience(Meeting meeting, Guid userId) =>
        MeetingRooms.RoleOf(meeting, BlueChat.Application.Features.Meetings.MeetingOptionsDto.Read(meeting.Options), userId) == CallRole.Attendee;

    private static CallDto Audience(CallDto dto, Guid? viewer) => dto with
    {
        Participants = dto.Participants.Where(p => p.Role is not CallRole.Attendee and not null || p.UserId == viewer).ToList(),
        Audience = dto.Participants.Count(p => p.Role == CallRole.Attendee && p.Response == CallResponse.Joined),
    };

    private static JsonElement Across(JsonElement payload, Guid hostId, Guid standIn, bool scamSuspected = false)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(payload.GetRawText())!.AsObject();
        node["hostId"] = hostId;
        node["meId"] = standIn;
        if (scamSuspected)
        {
            node["scamSuspected"] = true;
        }

        return JsonSerializer.SerializeToElement(node);
    }

    /// <summary>People at home whose copy of this external chat is a message request flagged as possible impersonation (T-330, D116).</summary>
    private async Task<HashSet<Guid>> SuspectedAtHomeAsync(Guid conversationId, List<Guid> homeUsers, CancellationToken ct)
    {
        var federation = await db.Conversations.AsNoTracking().Where(c => c.Id == conversationId).Select(c => c.FederationId).FirstOrDefaultAsync(ct);
        if (federation is null)
        {
            return [];
        }

        return (await db.ConversationMembers.IgnoreQueryFilters().AsNoTracking()
            .Where(m => homeUsers.Contains(m.UserId) && m.ImpersonationSuspected && m.ExternalState == ExternalChatState.Pending && m.DeletedAt == null
                && db.Conversations.IgnoreQueryFilters().Any(c => c.Id == m.ConversationId && c.FederationId == federation && c.DeletedAt == null))
            .Select(m => m.UserId).ToListAsync(ct)).ToHashSet();
    }

    /// <summary>Tells every device of every member (ringing starts, stops, the call changes): one event type, the call inside.</summary>
    /// <param name="opened">A meeting's room that opens rings nobody, so its type does not say it.</param>
    public async Task PublishAsync(Call call, string type, CancellationToken ct, bool opened = false)
    {
        var dto = await FullDtoAsync(call, ct);
        var members = await db.ConversationMembers.AsNoTracking().Where(m => m.ConversationId == call.ConversationId && m.LeftAt == null)
            .Select(m => m.UserId)
            .Union(db.CallParticipants.AsNoTracking().Where(p => p.CallId == call.Id).Select(p => p.UserId))
            .ToListAsync(ct);
        var caller = await db.Users.AsNoTracking().Where(u => u.Id == call.StartedBy).Select(u => u.DisplayName).FirstOrDefaultAsync(ct);
        // Rung in a chat of several people, the call says which one (T-942); a group nobody named has no name here.
        var chat = type != "call.ringing" ? null : await db.Conversations.AsNoTracking()
            .Where(c => c.Id == call.ConversationId && (c.Type == ConversationType.Group || c.Type == ConversationType.Meeting)).Select(c => new { c.Title }).FirstOrDefaultAsync(ct);
        var payload = JsonSerializer.SerializeToElement(new { call = dto, callerName = caller, groupCall = chat is not null, place = chat?.Title }, ValkeyUserEventPublisher.Json);
        // A town hall's audience gets the short view, one payload for all of them; those waiting or just let in also need their
        // own row (it tells their app to come in).
        var meeting = await db.Meetings.AsNoTracking().FirstOrDefaultAsync(m => m.ConversationId == call.ConversationId, ct);
        var townHall = meeting?.Type == MeetingType.TownHall ? meeting : null;
        var audiencePayload = townHall is null ? payload
            : JsonSerializer.SerializeToElement(new { call = Audience(dto, null), callerName = caller }, ValkeyUserEventPublisher.Json);
        var atTheDoor = townHall is null ? []
            : dto.Participants.Where(p => p.Response is CallResponse.Lobby or CallResponse.Admitted).Select(p => p.UserId).ToHashSet();
        JsonElement PayloadFor(Guid userId) =>
            townHall is null || !IsAudience(townHall, userId) ? payload
            : atTheDoor.Contains(userId) ? JsonSerializer.SerializeToElement(new { call = Audience(dto, userId), callerName = caller }, ValkeyUserEventPublisher.Json)
            : audiencePayload;

        // The call's organisation, not the caller's: an anonymous guest has none (T-178). A stand-in (a person of another organisation, in an
        // external chat or a shared channel) hears of it in their own organisation, told the host and who they are there (T-239, T-073).
        var homes = await SharedChannelGuests.HomesAsync(db, members, ct);
        // Rung at home from a chat whose message request looked like impersonation and is not answered yet: "scam suspected" (T-330).
        var suspected = homes.Count == 0 ? [] : await SuspectedAtHomeAsync(call.ConversationId, homes.Values.Select(h => h.UserId).ToList(), ct);
        await events.PublishManyAsync(members.Select(userId => homes.TryGetValue(userId, out var home)
            ? new UserEvent(Guid.CreateVersion7(), home.TenantId, home.UserId, type,
                Across(PayloadFor(userId), call.TenantId, userId, suspected.Contains(home.UserId)), clock.GetUtcNow())
            : new UserEvent(Guid.CreateVersion7(), call.TenantId, userId, type, PayloadFor(userId), clock.GetUtcNow())).ToList(), ct);

        // A channel meeting's post shows that its room opened: every reader of the channel reloads it (BUG-122; CallEndings tells them it closed).
        if (opened)
        {
            await ChannelPostNotice.PublishAsync(db, events, call.TenantId, call.ConversationId, clock.GetUtcNow(), ct);
        }
    }
}

public sealed class StartCallHandler(BlueChatDbContext db, ICurrentUser currentUser, CallAccess access, MediaNodes nodes, BlueChat.Infrastructure.Push.PushOutbox push,
    MeetingRooms rooms, BlueChat.Infrastructure.Policies.IPolicyResolver policies, BlueChat.Infrastructure.Compliance.InformationBarriers barriers,
    BlueChat.Infrastructure.Activity.ActivityFeed activity, TimeProvider clock, BlueChat.Application.Features.Chat.ExternalChatRelay external,
    Microsoft.Extensions.DependencyInjection.IServiceScopeFactory scopes)
    : IRequestHandler<StartCall, CallDto>
{
    public async Task<CallDto> Handle(StartCall request, CancellationToken ct)
    {
        if (!await access.IsMemberAsync(request.ConversationId, currentUser.UserId, ct))
        {
            throw AppException.NotFound("conversation_not_found");
        }

        // A chat with someone of another organisation (T-239): only while both organisations and both people allow it, not before a
        // message request is accepted, never with someone who blocked the caller.
        await external.RequireAllowedAsync(request.ConversationId, attachments: false, ct);

        // Someone of another organisation starts or joins a call here only in a scheduled meeting they are invited to (T-239).
        if (await db.Users.AnyAsync(u => u.Id == currentUser.UserId && u.ExternalTenantId != null, ct)
            && await rooms.ForChatAsync(request.ConversationId, ct) is null)
        {
            throw AppException.NotFound("conversation_not_found");
        }

        // A call already going on in this chat: join it instead of starting a second one.
        if (await db.Calls.FirstOrDefaultAsync(c => c.ConversationId == request.ConversationId && c.State != CallState.Ended, ct) is { } running)
        {
            return await access.DtoAsync(running, ct);
        }

        if (await rooms.ForChatAsync(request.ConversationId, ct) is { } meeting)
        {
            return await StartMeetingAsync(meeting, request, ct);
        }

        // A channel post's thread is never opened through chat routes (docs/00 D19): only a channel meeting's post has a room.
        if (await db.Conversations.AnyAsync(c => c.Id == request.ConversationId && c.Type == ConversationType.ChannelThread, ct))
        {
            throw AppException.NotFound("conversation_not_found");
        }

        // A chat an information barrier makes read-only has no calls either ("the voice call is blocked").
        var chatMembers = await db.ConversationMembers.AsNoTracking().Where(m => m.ConversationId == request.ConversationId && m.LeftAt == null)
            .Select(m => m.UserId).ToListAsync(ct);
        if (await barriers.AnyBlockedAsync(chatMembers, ct))
        {
            throw AppException.Forbidden("barrier_blocked");
        }

        // Calling policy (docs/00 D56): calling turned off stops the caller here.
        if (!(await policies.CallingAsync(currentUser.UserId, ct)).AllowPrivateCalling)
        {
            throw AppException.Forbidden("calling_disabled");
        }

        var node = await nodes.PickAsync() ?? throw new AppException(503, "media_unavailable");
        var members = await db.ConversationMembers.AsNoTracking()
            .Where(m => m.ConversationId == request.ConversationId && m.LeftAt == null).Select(m => m.UserId).ToListAsync(ct);
        if (members.Count < 2)
        {
            throw AppException.BadRequest("call_nobody");
        }

        // Who is not rung: people with calling off, and with busy-on-busy those already in another call (they see it missed).
        // "Unanswered" (T-233): not rung either, but the caller is not told busy: the call rings on and ends unanswered.
        var inACall = await db.CallParticipants.AsNoTracking()
            .Where(p => members.Contains(p.UserId) && p.Response == CallResponse.Joined && db.Calls.Any(c => c.Id == p.CallId && c.State != CallState.Ended))
            .Select(p => p.UserId).Distinct().ToListAsync(ct);
        var notRung = new HashSet<Guid>();
        var unanswered = new HashSet<Guid>();
        foreach (var userId in members.Where(u => u != currentUser.UserId))
        {
            var theirs = await policies.CallingAsync(userId, ct);
            if (!theirs.AllowPrivateCalling)
            {
                notRung.Add(userId);
                continue;
            }

            if (!inACall.Contains(userId))
            {
                continue;
            }

            var busy = theirs.BusyOnBusy == BlueChat.Infrastructure.Policies.BusyOnBusyMode.UserOverride
                ? await OwnBusyOptionAsync(userId, ct) : theirs.BusyOnBusy;
            if (busy == BlueChat.Infrastructure.Policies.BusyOnBusyMode.Enabled)
            {
                notRung.Add(userId);
            }
            else if (busy == BlueChat.Infrastructure.Policies.BusyOnBusyMode.Unanswered)
            {
                notRung.Add(userId);
                unanswered.Add(userId);
            }
        }

        // A call from here to people of another organisation (T-808): each one's own organisation's calling policy decides,
        // InboundFederatedCallRoutingTreatment Unanswered keeps them from being rung (the call rings on and ends unanswered).
        IReadOnlyDictionary<Guid, (Guid TenantId, Guid UserId)> homes = new Dictionary<Guid, (Guid TenantId, Guid UserId)>();
        if (await db.Conversations.AnyAsync(c => c.Id == request.ConversationId && c.FederationId != null, ct))
        {
            homes = await SharedChannelGuests.HomesAsync(db, members.Where(u => u != currentUser.UserId && !notRung.Contains(u)).ToList(), ct);
            foreach (var (standIn, home) in homes)
            {
                if (await FederatedTreatmentAsync(home.TenantId, home.UserId, ct) == BlueChat.Infrastructure.Policies.FederatedCallTreatment.Unanswered)
                {
                    notRung.Add(standIn);
                    unanswered.Add(standIn);
                }
            }
        }

        if (notRung.Count == members.Count - 1 && unanswered.Count == 0)
        {
            throw AppException.Conflict("call_nobody_available");
        }

        // In Do not disturb (T-891), unless the caller is on their priority access list: not rung.
        var undisturbed = new HashSet<Guid>();
        foreach (var userId in members.Where(u => u != currentUser.UserId && !notRung.Contains(u)))
        {
            var (homeTenant, homeUser) = homes.TryGetValue(userId, out var home) ? home : (currentUser.TenantId, userId);
            if (await DoNotDisturb.HoldsAsync(db, homeTenant, homeUser, currentUser.UserId, clock.GetUtcNow(), ct))
            {
                undisturbed.Add(userId);
            }
        }

        // "Forward to voicemail: All calls are being forwarded to voicemail." (T-763), or in Do not disturb "incoming calls go to voicemail"
        // (T-891; calls forwarded to other people still go to them): the person called is not rung; the call ends at the next sweep and
        // the caller may leave a voicemail.
        var toVoicemail = false;
        if (members.Count == 2 && members.Single(u => u != currentUser.UserId) is var callee && !notRung.Contains(callee)
            && await db.Conversations.AnyAsync(c => c.Id == request.ConversationId && c.Type == ConversationType.OneOnOne, ct)
            && (await ForwardsToVoicemailAsync(callee, ct)
                || (undisturbed.Contains(callee) && await CallHandlingAsync(callee, ct) is not { Forward: true, Targets.Count: > 0 })))
        {
            notRung.Add(callee);
            unanswered.Add(callee);
            toVoicemail = true;
        }

        // In a group call they see it missed; the others are rung.
        if (members.Count > 2)
        {
            notRung.UnionWith(undisturbed);
            unanswered.UnionWith(undisturbed);
        }

        // A one-on-one call also rings, or rings instead, whom the person called set up to take it (T-528).
        (Guid For, bool Forward, List<Guid> Targets, bool InOrder) handled = (Guid.Empty, false, [], false);
        if (members.Count == 2 && members.Single(u => u != currentUser.UserId) is var called && !notRung.Contains(called)
            && await db.Conversations.AnyAsync(c => c.Id == request.ConversationId && c.Type == ConversationType.OneOnOne, ct))
        {
            var (forward, targets, inOrder) = await CallHandlingAsync(called, ct);
            handled = (called, forward && targets.Count > 0, targets, inOrder && targets.Count > 1);
        }

        var now = clock.GetUtcNow();
        var call = new Call { ConversationId = request.ConversationId, Video = request.Video, ScreenShare = request.ScreenShare, StartedBy = currentUser.UserId, NodeId = node.Id };
        // "Ring for this many seconds" (T-762): the person called's own setting, for a one-on-one call.
        if (handled.For != Guid.Empty && await OwnRingSecondsAsync(handled.For, ct) is var ring && ring != BlueChat.Application.Features.Me.UserSettingsDto.DefaultRingSeconds)
        {
            call.RingSeconds = ring;
        }

        if (toVoicemail)
        {
            call.RingSeconds = 0;
        }

        // "Both people on the call must turn on E2EE for the technology to work." (T-790): a one-on-one call rung to the person called alone.
        if (members.Count == 2 && handled.Targets.Count == 0 && !toVoicemail
            && await db.Conversations.AnyAsync(c => c.Id == request.ConversationId && c.Type == ConversationType.OneOnOne, ct))
        {
            call.EndToEnd = true;
            foreach (var person in members)
            {
                var allowed = (await policies.CallingAsync(person, ct)).CallingEndtoEndEncryptionEnabledType
                    == BlueChat.Infrastructure.Policies.EndToEndCallMode.DisabledUserOverride;
                var json = allowed ? await db.UserSettings.AsNoTracking().Where(s => s.UserId == person).Select(s => s.Settings).FirstOrDefaultAsync(ct) : null;
                var own = json is null ? null : System.Text.Json.JsonSerializer.Deserialize<BlueChat.Application.Features.Me.UserSettingsDto>(json,
                    BlueChat.Application.Features.Me.UserSettingsDto.Json);
                call.EndToEnd &= own?.EndToEndEncryptedCalls == true;
            }
        }

        db.Calls.Add(call);
        foreach (var userId in members)
        {
            var forwarded = handled.Forward && userId == handled.For;
            if (userId != currentUser.UserId && !notRung.Contains(userId) && !forwarded)
            {
                // Devices where BlueChat is not open ring through Web Push (T-132); open ones get call.ringing.
                push.Enqueue(currentUser.TenantId, userId, PushKind.Call, currentUser.UserId, null, null, request.ConversationId);
            }

            db.CallParticipants.Add(new CallParticipant
            {
                CallId = call.Id, UserId = userId,
                Response = userId == currentUser.UserId ? CallResponse.Joined : notRung.Contains(userId) || forwarded ? CallResponse.Missed : CallResponse.Pending,
                JoinedAt = userId == currentUser.UserId ? now : null,
            });
        }

        foreach (var userId in unanswered)
        {
            activity.MissedCall(userId, currentUser.UserId, request.ConversationId);
        }

        // Simultaneous ring with a delay (T-764): the others are rung by the sweep once it has passed.
        var delay = handled.Forward || handled.Targets.Count == 0 ? 0 : await OwnAlsoRingDelayAsync(handled.For, ct);
        // "In the order below" (T-765): the first member now (or after the delay), the next ones in turn.
        var ringNow = delay > 0 ? [] : handled.InOrder ? handled.Targets.Take(1).ToList() : handled.Targets;
        var later = handled.Targets.Skip(ringNow.Count).ToList();
        if (later.Count > 0)
        {
            call.AlsoRingUserIds = later;
            call.AlsoRingFor = handled.For;
            call.AlsoRingInOrder = handled.InOrder;
            call.AlsoRingAt = now.AddSeconds(delay > 0 ? delay : BlueChat.Application.Features.Me.UserSettingsDto.InOrderRingSeconds);
        }
        else if (handled.For != Guid.Empty && !toVoicemail && !handled.Forward && await UnansweredToAsync(handled.For, ct) is { Count: > 0 } unansweredTo)
        {
            // "If unanswered" to someone else (T-766): once the person called has rung for their time, the sweep rings them instead.
            var ringFor = await OwnRingSecondsAsync(handled.For, ct);
            call.AlsoRingUserIds = unansweredTo.Where(id => !handled.Targets.Contains(id)).ToList();
            call.AlsoRingFor = handled.For;
            call.AlsoRingUnanswered = true;
            call.AlsoRingAt = now.AddSeconds(ringFor);
            call.RingSeconds = ringFor + BlueChat.Application.Features.Me.UserSettingsDto.UnansweredTargetRingSeconds;
        }

        {
            foreach (var target in ringNow)
            {
                push.Enqueue(currentUser.TenantId, target, PushKind.Call, currentUser.UserId, null, null, request.ConversationId);
                db.CallParticipants.Add(new CallParticipant { CallId = call.Id, UserId = target, OnBehalfOf = handled.For });
            }
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException error) when (IdentityResolver.IsUniqueViolation(error))
        {
            // Two people pressed "call" in the same chat at once (lesson 1): both end up in the one call.
            activity.Discard();
            db.ChangeTracker.Clear();
            var existing = await db.Calls.FirstAsync(c => c.ConversationId == request.ConversationId && c.State != CallState.Ended, ct);
            return await access.DtoAsync(existing, ct);
        }

        await activity.PublishAsync(ct);
        await access.PublishAsync(call, "call.ringing", ct);
        return await access.DtoAsync(call, ct);
    }

    /// <summary>
    /// Whom a one-on-one call to <paramref name="called"/> also rings, and whether instead of them (T-528): their contact, or their call
    /// group's members who turned call group calls on. Only active people of the organisation who may take calls, not the caller, not
    /// anyone an information barrier keeps from the caller. Nobody to ring leaves the call ringing the person called.
    /// </summary>
    private async Task<(bool Forward, List<Guid> Targets, bool InOrder)> CallHandlingAsync(Guid called, CancellationToken ct)
    {
        var json = await db.UserSettings.AsNoTracking().Where(s => s.UserId == called).Select(s => s.Settings).FirstOrDefaultAsync(ct);
        var own = json is null ? null : System.Text.Json.JsonSerializer.Deserialize<BlueChat.Application.Features.Me.UserSettingsDto>(json, BlueChat.Application.Features.Me.UserSettingsDto.Json);
        if (own is null || own.CallHandling is not ("forward" or "alsoRing"))
        {
            return (false, [], false);
        }

        var targets = await RoutedToAsync(called, own, own.CallTarget, own.CallTargetUserId, ct);
        return (own.CallHandling == "forward", targets, own.CallTarget == "callGroup" && own.CallGroupOrder == "inOrder");
    }

    /// <summary>Whom "If unanswered" (T-766) sends a one-on-one call to <paramref name="called"/> once it has rung them: their contact,
    /// call group or delegates, as for forwarding; none for voicemail (or nothing).</summary>
    private async Task<List<Guid>> UnansweredToAsync(Guid called, CancellationToken ct)
    {
        var json = await db.UserSettings.AsNoTracking().Where(s => s.UserId == called).Select(s => s.Settings).FirstOrDefaultAsync(ct);
        var own = json is null ? null : System.Text.Json.JsonSerializer.Deserialize<BlueChat.Application.Features.Me.UserSettingsDto>(json, BlueChat.Application.Features.Me.UserSettingsDto.Json);
        return own is null || own.UnansweredTarget is not ("person" or "callGroup" or "delegates") || own.CallHandling == "forward"
            ? [] : await RoutedToAsync(called, own, own.UnansweredTarget, own.UnansweredTargetUserId, ct);
    }

    private async Task<List<Guid>> RoutedToAsync(Guid called, BlueChat.Application.Features.Me.UserSettingsDto own, string? targetType, Guid? targetUserId,
        CancellationToken ct)
    {
        // The called person's calling policy decides where their calls may be routed (T-636); otherwise the call rings them only.
        var calledPolicy = await policies.CallingAsync(called, ct);
        if (targetType switch
            {
                "callGroup" => !calledPolicy.AllowCallGroups,
                "delegates" => !calledPolicy.AllowDelegation,
                _ => !calledPolicy.AllowCallForwardingToUser,
            })
        {
            return [];
        }

        var wanted = targetType switch
        {
            "callGroup" => own.CallGroup.ToList(),
            "delegates" => own.Delegates.ToList(), // delegates take my calls without opting in (T-529)
            _ => targetUserId is { } person ? [person] : [],
        };
        wanted.RemoveAll(id => id == called || id == currentUser.UserId);
        var people = await db.Users.AsNoTracking().Where(u => wanted.Contains(u.Id) && u.Status == UserStatus.Active && u.ExternalTenantId == null
            && !u.IsGuest && u.BotId == null && u.ApplicationClientId == null).Select(u => u.Id).ToListAsync(ct);
        if (targetType == "callGroup")
        {
            // Call group calls reach only members who turned them on, and did not mute this group (T-767).
            var settings = await db.UserSettings.AsNoTracking().Where(s => people.Contains(s.UserId)).Select(s => new { s.UserId, s.Settings }).ToListAsync(ct);
            people = settings.Where(s => System.Text.Json.JsonSerializer.Deserialize<BlueChat.Application.Features.Me.UserSettingsDto>(s.Settings,
                BlueChat.Application.Features.Me.UserSettingsDto.Json) is { CallGroupCalls: true } member
                && member.CallGroupNotifications.GetValueOrDefault(called) != "mute").Select(s => s.UserId).ToList();
        }

        var blocked = await barriers.BlockedForAsync(currentUser.UserId, ct);
        var targets = new List<Guid>();
        foreach (var target in wanted.Where(people.Contains).Where(id => !blocked.Contains(id)))
        {
            if ((await policies.CallingAsync(target, ct)).AllowPrivateCalling)
            {
                targets.Add(target);
            }
        }

        return targets;
    }

    /// <summary>The person's own busy option (Settings, T-233), when their policy lets them choose.</summary>
    private async Task<int> OwnAlsoRingDelayAsync(Guid userId, CancellationToken ct)
    {
        var json = await db.UserSettings.AsNoTracking().Where(s => s.UserId == userId).Select(s => s.Settings).FirstOrDefaultAsync(ct);
        var own = json is null ? null : System.Text.Json.JsonSerializer.Deserialize<BlueChat.Application.Features.Me.UserSettingsDto>(json, BlueChat.Application.Features.Me.UserSettingsDto.Json);
        return own?.AlsoRingDelaySeconds is > 0 and <= 20 ? own.AlsoRingDelaySeconds : 0;
    }

    /// <summary>The calling policy of someone in their own organisation, read as them in a scope of its own.</summary>
    private async Task<BlueChat.Infrastructure.Policies.FederatedCallTreatment> FederatedTreatmentAsync(Guid tenantId, Guid userId, CancellationToken ct)
    {
        await using var scope = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.CreateAsyncScope(scopes);
        var provider = scope.ServiceProvider;
        if (await Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<JobIdentity>(provider).ActAsAsync(tenantId, userId, ct)
            != ResolveFailure.None)
        {
            return BlueChat.Infrastructure.Policies.FederatedCallTreatment.RegularIncoming;
        }

        return (await Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions
            .GetRequiredService<BlueChat.Infrastructure.Policies.IPolicyResolver>(provider).CallingAsync(userId, ct)).InboundFederatedCallRoutingTreatment;
    }

    private async Task<bool> ForwardsToVoicemailAsync(Guid userId, CancellationToken ct)
    {
        var json = await db.UserSettings.AsNoTracking().Where(s => s.UserId == userId).Select(s => s.Settings).FirstOrDefaultAsync(ct);
        var own = json is null ? null : System.Text.Json.JsonSerializer.Deserialize<BlueChat.Application.Features.Me.UserSettingsDto>(json, BlueChat.Application.Features.Me.UserSettingsDto.Json);
        return own is { CallHandling: "forward", CallTarget: "voicemail" } && await VoicemailRules.AcceptsForwardAsync(db, policies, userId, ct);
    }

    private async Task<int> OwnRingSecondsAsync(Guid userId, CancellationToken ct)
    {
        var json = await db.UserSettings.AsNoTracking().Where(s => s.UserId == userId).Select(s => s.Settings).FirstOrDefaultAsync(ct);
        var own = json is null ? null : System.Text.Json.JsonSerializer.Deserialize<BlueChat.Application.Features.Me.UserSettingsDto>(json, BlueChat.Application.Features.Me.UserSettingsDto.Json);
        return own?.RingSeconds is >= 5 and <= 60 ? own.RingSeconds : BlueChat.Application.Features.Me.UserSettingsDto.DefaultRingSeconds;
    }

    private async Task<BlueChat.Infrastructure.Policies.BusyOnBusyMode> OwnBusyOptionAsync(Guid userId, CancellationToken ct)
    {
        var json = await db.UserSettings.AsNoTracking().Where(s => s.UserId == userId).Select(s => s.Settings).FirstOrDefaultAsync(ct);
        var own = json is null ? null : System.Text.Json.JsonSerializer.Deserialize<BlueChat.Application.Features.Me.UserSettingsDto>(json, BlueChat.Application.Features.Me.UserSettingsDto.Json);
        return Enum.TryParse<BlueChat.Infrastructure.Policies.BusyOnBusyMode>(own?.BusyOnBusy, out var mode) && mode != BlueChat.Infrastructure.Policies.BusyOnBusyMode.UserOverride
            ? mode : BlueChat.Infrastructure.Policies.BusyOnBusyMode.Disabled;
    }

    /// <summary>
    /// A meeting's room opens without ringing anyone (people join from the calendar, the chat or the link): the call is
    /// active at once and its people come in through their tickets, past the lobby where the options say so.
    /// </summary>
    private async Task<CallDto> StartMeetingAsync(Meeting meeting, StartCall request, CancellationToken ct)
    {
        if (meeting.CancelledAt is not null)
        {
            throw AppException.Conflict("meeting_cancelled");
        }

        await BlueChat.Application.Features.Meetings.MeetingExpiry.RequireAsync(db, meeting, clock.GetUtcNow(), ct);
        var node = await nodes.PickAsync() ?? throw new AppException(503, "media_unavailable");
        var now = clock.GetUtcNow();
        var call = new Call
        {
            ConversationId = request.ConversationId, Video = request.Video, StartedBy = currentUser.UserId, NodeId = node.Id,
            State = CallState.Active, AnsweredAt = now,
            // An end-to-end encrypted meeting (T-791), also for one set up before the organiser's policy turned it off: not then.
            // A label that enforces it does so "even if the policy isn't enabled for the meeting organizer" (T-792).
            EndToEnd = MeetingOptionsDto.Read(meeting.Options).EndToEndEncryption && meeting.Type == MeetingType.Scheduled
                && ((await policies.MeetingAsync(meeting.OrganizerId, ct)).MeetingEndToEndEncryption == BlueChat.Infrastructure.Policies.EndToEndCallMode.DisabledUserOverride
                    || await BlueChat.Application.Features.Meetings.MeetingLabelRules.EnforcesEndToEndAsync(db, MeetingOptionsDto.Read(meeting.Options), ct)),
        };
        db.Calls.Add(call);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException error) when (IdentityResolver.IsUniqueViolation(error))
        {
            db.ChangeTracker.Clear();
            var existing = await db.Calls.FirstAsync(c => c.ConversationId == request.ConversationId && c.State != CallState.Ended, ct);
            return await access.DtoAsync(existing, ct);
        }

        // The chat's people see that the meeting has started (a join button), nobody rings.
        await access.PublishAsync(call, "call.changed", ct, opened: true);
        return await access.DtoAsync(call, ct);
    }
}

/// <summary>
/// A meeting's call is its room (spec §9.3). The meeting options (T-148) decide who goes straight in and who waits in the
/// lobby (T-151), each person's role (T-152) and so what their ticket lets them send — the media node enforces the ticket.
/// </summary>
public sealed class MeetingRooms(BlueChatDbContext db, MediaNodes nodes, BlueChat.Infrastructure.Policies.IPolicyResolver policies)
{
    /// <summary>"Manage what attendees see" is on (T-334, T-601).</summary>
    public static bool ManagesAttendeeView(Meeting meeting, MeetingOptionsDto options) =>
        (meeting.Type == MeetingType.TownHall && options.AttendeeView != AttendeeView.Off) || (meeting.Type == MeetingType.Scheduled && options.ManageAttendeeView);

    /// <summary>Presenters here have the organisation's limited rights (T-665): not where the meeting manages what attendees see ("When
    /// Manage what attendees see is enabled, presenters can still lower raised hands, and enable and disable attendees' mics and cameras").</summary>
    public static async Task<bool> LimitsPresentersAsync(BlueChat.Infrastructure.Policies.IPolicyResolver policies, Meeting meeting, MeetingOptionsDto options,
        CancellationToken ct) => !ManagesAttendeeView(meeting, options) && await policies.PresentersLimitedAsync(ct);

    public Task<Meeting?> ForChatAsync(Guid conversationId, CancellationToken ct) =>
        db.Meetings.FirstOrDefaultAsync(m => m.ConversationId == conversationId, ct);

    public static CallRole RoleOf(Meeting meeting, MeetingOptionsDto options, Guid userId) =>
        userId == meeting.OrganizerId ? CallRole.Organizer
        : options.CoOrganizerIds.Contains(userId) ? CallRole.CoOrganizer
        : options.Presenters switch
        {
            // Everyone signed in belongs to the organisation until guests arrive (T-178), so both read as presenters.
            Presenters.Everyone or Presenters.Organization => CallRole.Presenter,
            Presenters.Specific when options.PresenterIds.Contains(userId) => CallRole.Presenter,
            _ => CallRole.Attendee,
        };

    /// <summary>
    /// Attendees cannot share (as in Teams); their mic and camera follow the options. The organiser also moderates. Reactions
    /// follow the option for everyone.
    /// </summary>
    /// <summary>A person's rights in the room: their role's, less a microphone or camera turned off for them (T-164).</summary>
    public static CallPermissions PermissionsFor(CallParticipant participant, MeetingOptionsDto options, bool presentersLimited = false) => OnlySharersTogether(
        (PermissionsOf(participant.Role ?? CallRole.Attendee, options) | ProduceOf(participant, options) | CallPermissions.RealTimeText | CallPermissions.Annotate
            // Two people sharing at once (T-959), unless the organiser turned it off.
            | (options.SimultaneousSharing ? CallPermissions.ShareTogether : CallPermissions.None)
            // The organisation limits presenters (T-665): no lowering others' hands.
            | (presentersLimited && participant.Role == CallRole.Presenter ? CallPermissions.HandsOff : CallPermissions.None)
            // Hidden attendee names (T-507): an attendee's name goes only to organisers and presenters; made a presenter, it shows.
            | (options.HideAttendeeNames && (participant.Role ?? CallRole.Attendee) == CallRole.Attendee ? CallPermissions.Masked : CallPermissions.None)
            // An attendee brought on screen (T-602) speaks and shows their camera.
            | (participant.BroughtOnScreen && (participant.Role ?? CallRole.Attendee) == CallRole.Attendee ? CallPermissions.Microphone | CallPermissions.Camera : CallPermissions.None))
        & ~(participant.MicDisabled ? CallPermissions.Microphone : CallPermissions.None)
        & ~(participant.CameraDisabled ? CallPermissions.Camera : CallPermissions.None)
        // Recorded without their consent yet (T-768): "muted, with their cameras and content-share off".
        & ~(participant.ConsentNeeded ? CallPermissions.Microphone | CallPermissions.Camera | CallPermissions.ScreenShare : CallPermissions.None)
        // Voices only (T-592): nothing to see, nothing to show.
        & ~(participant.AudioOnly ? CallPermissions.Camera | CallPermissions.ScreenShare : CallPermissions.None)
        // The person's own policies (T-232) take away whatever else they would have.
        & ~(CallPermissions)participant.PolicyDenied
        | (participant.AudioOnly ? CallPermissions.AudioOnly : CallPermissions.None)
        // No video or no audio either way (T-671, T-672): kept among what the policies deny, a restriction the ticket carries.
        | ((CallPermissions)participant.PolicyDenied & (CallPermissions.NoVideo | CallPermissions.NoAudio)));

    /// <summary>Sharing beside someone else (T-959) is part of sharing: who may not share a screen does not carry it (BUG-248).</summary>
    public static CallPermissions OnlySharersTogether(CallPermissions permissions) =>
        permissions.HasFlag(CallPermissions.ScreenShare) ? permissions : permissions & ~CallPermissions.ShareTogether;

    /// <summary>What a person's own policies take away in calls and meetings (T-232): the meeting policy's audio, video and screen
    /// sharing, and for a guest the organisation's guest access (docs/00 D64).</summary>
    public static async Task<CallPermissions> PolicyDeniedAsync(BlueChat.Infrastructure.Policies.IPolicyResolver policies, Guid userId, CancellationToken ct)
    {
        var meeting = await policies.MeetingAsync(userId, ct);
        var denied = (meeting.AllowIPAudio ? CallPermissions.None : CallPermissions.Microphone)
            | (meeting.AllowIPVideo ? CallPermissions.None : CallPermissions.Camera)
            | (meeting.IPVideoMode == BlueChat.Infrastructure.Policies.IPMediaMode.Disabled ? CallPermissions.Camera | CallPermissions.NoVideo : CallPermissions.None)
            | (meeting.IPAudioMode == BlueChat.Infrastructure.Policies.IPMediaMode.Disabled ? CallPermissions.Microphone | CallPermissions.NoAudio : CallPermissions.None)
            | (meeting.ScreenSharingMode == BlueChat.Infrastructure.Policies.ScreenSharingMode.Disabled ? CallPermissions.ScreenShare : CallPermissions.None);
        if (await policies.GuestAsync(userId, ct) is { } guest)
        {
            denied |= (guest.AllowVideo ? CallPermissions.None : CallPermissions.Camera)
                | (guest.ScreenSharing == BlueChat.Infrastructure.Policies.ScreenSharingMode.Disabled ? CallPermissions.ScreenShare : CallPermissions.None);
        }

        return denied;
    }

    /// <summary>A town hall's production control (T-334): only town halls keep a choice other than the organisers.</summary>
    private static CallPermissions ProduceOf(CallParticipant participant, MeetingOptionsDto options) => options.AttendeeView == AttendeeView.Off
        ? CallPermissions.None
        : options.ProductionControl switch
    {
        ProductionControl.Presenters when participant.Role == CallRole.Presenter => CallPermissions.Produce,
        ProductionControl.Specific when options.ProducerIds.Contains(participant.UserId) => CallPermissions.Produce,
        _ => CallPermissions.None,
    };

    public static CallPermissions PermissionsOf(CallRole role, MeetingOptionsDto options) => (options.Reactions ? CallPermissions.React : CallPermissions.None)
        // A town hall's attendee chat (T-647): everyone in it, "attendees, organizers, co-organizers, and presenters", writes there.
        | (options.AttendeeChat ? CallPermissions.Comment : CallPermissions.None)
        // "Allow raise hands" off (T-704): attendees keep their hands down.
        | (!options.RaiseHands && role is not (CallRole.Organizer or CallRole.CoOrganizer or CallRole.Presenter) ? CallPermissions.NoHand : CallPermissions.None)
        | role switch
        {
            CallRole.Organizer or CallRole.CoOrganizer => CallPermissions.Microphone | CallPermissions.Camera | CallPermissions.ScreenShare | CallPermissions.Moderate,
            CallRole.Presenter => CallPermissions.Microphone | CallPermissions.Camera | CallPermissions.ScreenShare | CallPermissions.Spotlight,
            _ => (options.AttendeeMic ? CallPermissions.Microphone : CallPermissions.None) | (options.AttendeeCamera ? CallPermissions.Camera : CallPermissions.None),
        };

    /// <summary>
    /// New options while the meeting is on (T-148): everyone in the room gets the role and rights the options give now, and the
    /// node applies them at once (what someone loses stops being forwarded). Returns the room, if one is open.
    /// </summary>
    public async Task<Call?> ApplyOptionsAsync(Meeting meeting, MeetingOptionsDto options, CancellationToken ct)
    {
        var call = await db.Calls.FirstOrDefaultAsync(c => c.ConversationId == meeting.ConversationId && c.State != CallState.Ended, ct);
        if (call is null)
        {
            return null;
        }

        var inRoom = await db.CallParticipants.Where(p => p.CallId == call.Id && p.Response == CallResponse.Joined).ToListAsync(ct);
        foreach (var participant in inRoom.Where(p => !p.RoleSetInMeeting))
        {
            participant.Role = RoleOf(meeting, options, participant.UserId);
        }

        await db.SaveChangesAsync(ct);
        foreach (var participant in inRoom)
        {
            await SendPermissionsAsync(call, participant, options);
        }

        return call;
    }

    public async Task SendPermissionsAsync(Call call, CallParticipant participant, MeetingOptionsDto options)
    {
        var meeting = await db.Meetings.AsNoTracking().FirstOrDefaultAsync(m => m.ConversationId == call.ConversationId);
        var limited = meeting is not null && await LimitsPresentersAsync(policies, meeting, options, CancellationToken.None);
        await nodes.SendToCallAsync(call.NodeId, new NodeCommand(call.Id, NodeAction.Permissions, participant.UserId.ToString("N"),
            PermissionsFor(participant, options, limited)));
    }

    public async Task<bool> BypassesLobbyAsync(Meeting meeting, MeetingOptionsDto options, Guid userId, CancellationToken ct) =>
        Organizers.Includes(meeting, userId) || options.LobbyBypass switch
        {
            LobbyBypass.Everyone or LobbyBypass.Organization => true,
            LobbyBypass.Invited => await db.MeetingInvitees.AnyAsync(i => i.MeetingId == meeting.Id && i.UserId == userId, ct),
            _ => false,
        };
}

public sealed class GetCallHandler(CallAccess access, ICurrentUser currentUser) : IRequestHandler<GetCall, CallDto>
{
    public async Task<CallDto> Handle(GetCall request, CancellationToken ct) =>
        await access.DtoForAsync(await access.RequireAsync(request.CallId, ct), currentUser.UserId, ct);
}

public sealed class GetCallTicketHandler(BlueChatDbContext db, ICurrentUser currentUser, CallAccess access, CallPlacement placement, CallTicketKeys keys,
    MeetingRooms rooms, BlueChat.Infrastructure.Policies.IPolicyResolver policies, TimeProvider clock, IMediator mediator,
    Microsoft.Extensions.Logging.ILogger<GetCallTicketHandler> logger, BlueChat.Infrastructure.Compliance.InformationBarriers barriers,
    BlueChat.Application.Features.Meetings.ExternalMeetingJoins externalJoins, BlueChat.Infrastructure.Calls.MediaNodes nodes, BlueChat.Infrastructure.Audit.AuditWriter audit)
    : IRequestHandler<GetCallTicket, CallTicketDto>
{
    public async Task<CallTicketDto> Handle(GetCallTicket request, CancellationToken ct)
    {
        var call = await access.RequireAsync(request.CallId, ct);
        if (call.State == CallState.Ended)
        {
            throw AppException.Conflict("call_ended");
        }

        var now = clock.GetUtcNow();
        var participant = await db.CallParticipants.FirstOrDefaultAsync(p => p.CallId == call.Id && p.UserId == currentUser.UserId, ct);
        if (participant is null)
        {
            // Joining a group call later (someone added to the chat meanwhile).
            participant = new CallParticipant { CallId = call.Id, UserId = currentUser.UserId };
            db.CallParticipants.Add(participant);
        }

        var permissions = CallPermissions.Microphone | CallPermissions.Camera | CallPermissions.ScreenShare | CallPermissions.React | CallPermissions.RealTimeText
            | CallPermissions.Annotate | CallPermissions.ShareTogether;
        Guid? meetingId = null;
        var preventCapture = false;
        CallWatermarkDto? watermark = null;
        var meeting = await rooms.ForChatAsync(call.ConversationId, ct);
        if (meeting is not null)
        {
            meetingId = meeting.Id;
            // Someone of another organisation whose own policy keeps them out of other organisations' meetings (T-666).
            await externalJoins.RequireAsync(meeting, ct);
            var options = MeetingOptionsDto.Read(meeting.Options);
            // Pre-meeting consent (T-494): asked once per call, before the lobby and the ticket.
            if (participant.ConsentedAt is null && (await policies.MeetingAsync(meeting.OrganizerId, ct)).RequirePreMeetingConsent)
            {
                if (!request.Consent)
                {
                    throw AppException.Forbidden("meeting_consent_required");
                }

                participant.ConsentedAt = now;
                await audit.WriteAsync(ConsentAudit.Entry(meeting, call.Id, currentUser.UserId, null), ct);
            }

            await PastTheDoorAsync(call, meeting, options, participant, ct);
            // A role the organiser set during the meeting stays; otherwise the options decide (BUG-079).
            if (!participant.RoleSetInMeeting || participant.Role is null)
            {
                participant.Role = MeetingRooms.RoleOf(meeting, options, currentUser.UserId);
            }

            // Prevent screen captures (T-592): only for a scheduled meeting; an app that cannot keep captures out hears it only.
            preventCapture = options.PreventScreenCapture && meeting.Type == MeetingType.Scheduled;
            participant.AudioOnly = preventCapture && !request.CaptureProtected;
            if (options.WatermarkSharedContent || options.WatermarkVideo)
            {
                // Everyone sees their own email address (or their name when they have none) over the meeting's video and shared content.
                var self = await db.Users.AsNoTracking().Where(u => u.Id == currentUser.UserId).Select(u => new { u.Email, u.DisplayName }).FirstAsync(ct);
                var look = await policies.MeetingAsync(meeting.OrganizerId, ct);
                watermark = new CallWatermarkDto(options.WatermarkSharedContent, options.WatermarkVideo, self.Email ?? self.DisplayName,
                    look.WatermarkForCameraVideoOpacity, look.WatermarkForCameraVideoPattern.ToString(),
                    look.WatermarkForScreenSharingOpacity, look.WatermarkForScreenSharingPattern.ToString());
            }

            // Joining while it is recorded under explicit consent (T-768): asked before speaking, unless they agreed.
            participant.ConsentNeeded = call.ConsentRequired && participant.RecordingConsent != true;
            participant.PolicyDenied = 0; // worked out anew below: what a policy gives back comes with this ticket, not the next one (BUG-238)
            permissions = MeetingRooms.PermissionsFor(participant, options, await MeetingRooms.LimitsPresentersAsync(policies, meeting, options, ct));
        }
        else if (!(await policies.CallingAsync(currentUser.UserId, ct)).AllowPrivateCalling)
        {
            throw AppException.Forbidden("calling_disabled"); // calling off: no answering either (docs/00 D56)
        }

        // The person's own policies (T-232; a guest's also the guest access, docs/00 D64), kept on the participant so that new
        // meeting options do not give back what they take away.
        var denied = await MeetingRooms.PolicyDeniedAsync(policies, currentUser.UserId, ct);
        // The organiser's meeting policy without reactions (T-614), also for meetings set up before it changed.
        if (meeting is not null && !(await policies.MeetingAsync(meeting.OrganizerId, ct)).AllowMeetingReactions)
        {
            denied |= CallPermissions.React;
        }

        // Real-time text (T-639): "RTT is currently unavailable in Teams webinars and town halls"; otherwise the person's calling policy
        // in one-on-one calls, their meeting policy in meetings and group calls.
        if (meeting?.Type is MeetingType.Webinar or MeetingType.TownHall
            || !(meeting is null && await db.Conversations.AsNoTracking().AnyAsync(c => c.Id == call.ConversationId && c.Type == ConversationType.OneOnOne, ct)
                ? (await policies.CallingAsync(currentUser.UserId, ct)).RealTimeText
                : (await policies.MeetingAsync(currentUser.UserId, ct)).RealTimeText))
        {
            denied |= CallPermissions.RealTimeText;
        }

        // Annotations (T-640): the person's own meeting policy; a town hall's attendees only watch.
        if (!(await policies.MeetingAsync(currentUser.UserId, ct)).AllowAnnotations
            || (meeting?.Type == MeetingType.TownHall && (participant.Role ?? CallRole.Attendee) == CallRole.Attendee))
        {
            denied |= CallPermissions.Annotate;
        }

        // Two people sharing at once (T-959): "Organizations will have tenant-level admin control".
        if (await db.Tenants.AsNoTracking().AnyAsync(t => t.SimultaneousSharingOff, ct))
        {
            denied |= CallPermissions.ShareTogether;
        }

        participant.PolicyDenied = (int)denied;
        permissions = MeetingRooms.OnlySharersTogether(permissions & ~denied | denied & (CallPermissions.NoVideo | CallPermissions.NoAudio));

        // An information barrier keeps apart in calls and meetings as in chats (T-253): not into a room with someone it separates.
        // One join at a time per call, so two people a barrier separates cannot both get in by asking at once (BUG-086).
        await using var joining = await db.Database.BeginTransactionAsync(ct);
        await UserLock.AcquireAsync(db, currentUser.TenantId, call.Id, "call-join", ct);
        var inRoom = await db.CallParticipants.AsNoTracking().Where(p => p.CallId == call.Id && p.Response == CallResponse.Joined && p.UserId != currentUser.UserId)
            .Select(p => p.UserId).ToListAsync(ct);
        if (inRoom.Count > 0 && (await barriers.BlockedForAsync(currentUser.UserId, ct)).Overlaps(inRoom))
        {
            throw AppException.Forbidden("barrier_blocked");
        }

        // A call from a chat (not a meeting) holds at most 20 people (T-332; Learn "Limits and specifications for Microsoft Teams", read
        // 2026-12-13: "Number of people in a video or audio call from chat | 20"); a meeting takes more.
        if (meeting is null && participant.Response != CallResponse.Joined && inRoom.Count >= CallRules.MaxChatCallPeople)
        {
            throw AppException.Conflict("call_full");
        }

        // A meeting with breakout rooms holds at most 1,000 people (T-331): someone new does not get in past that.
        if (meeting is not null && participant.Response != CallResponse.Joined && inRoom.Count >= BlueChat.Application.Features.Meetings.Breakouts.MaxMeetingSize
            && await db.BreakoutRooms.AnyAsync(r => r.MeetingId == meeting.Id, ct))
        {
            throw AppException.Conflict("meeting_full");
        }

        // A full meeting (T-719; Learn "View-only meeting experience", updated 2026-09-03, read 2026-12-16: "Once the main meeting reaches
        // capacity at around 1,000 users, additional attendees join with a view-only experience."; "the main meeting reserves space for up to
        // 50 presenters"; "Organizers are always guaranteed space in the main meeting."). Past it, newcomers watch and listen only, or, with
        // the organiser's StreamingAttendeeMode off, do not get in ("the meeting is limited to the first 1,000 attendees").
        if (meeting is { Type: not MeetingType.TownHall } && participant.Response != CallResponse.Joined && !participant.ViewOnly
            && meeting.OrganizerId != currentUser.UserId)
        {
            var interactive = await db.CallParticipants.CountAsync(p => p.CallId == call.Id && p.Response == CallResponse.Joined && !p.ViewOnly
                && p.UserId != currentUser.UserId, ct);
            var presenter = (participant.Role ?? CallRole.Attendee) != CallRole.Attendee;
            if (interactive >= MainMeetingCapacity - (presenter ? 0 : ReservedForPresenters))
            {
                if (!(await policies.MeetingAsync(meeting.OrganizerId, ct)).StreamingAttendeeMode)
                {
                    throw AppException.Conflict("meeting_full");
                }

                participant.ViewOnly = true;

                // "View-only attendees can't: ... See or participate in the meeting chat." Someone in its chat only through the link (not an
                // invitee) is its audience from now on: neither reading nor writing it, as a town hall's audience (BUG-079).
                if (!await db.MeetingInvitees.AnyAsync(i => i.MeetingId == meeting.Id && i.UserId == currentUser.UserId, ct)
                    && await db.ConversationMembers.FirstOrDefaultAsync(m => m.ConversationId == meeting.ConversationId && m.UserId == currentUser.UserId
                        && m.Role == ConversationMemberRole.Member, ct) is { } chatMember)
                {
                    chatMember.Role = ConversationMemberRole.Audience;
                    chatMember.HistoryToSequence = 0;
                }
            }
        }

        // An end-to-end encrypted meeting (T-791): "A maximum of 200 participants"; no real-time text.
        if (call.EndToEnd)
        {
            permissions &= ~CallPermissions.RealTimeText;
            if (participant.Response != CallResponse.Joined && await db.CallParticipants.CountAsync(p => p.CallId == call.Id && p.Response == CallResponse.Joined, ct)
                >= MeetingOptionsDto.EndToEndMaxPeople)
            {
                throw AppException.Conflict("call_end_to_end_full");
            }
        }

        // "View-only attendees can't: Share their audio or video. ... Raise their hand in the meeting. Send or see reactions."
        if (participant.ViewOnly)
        {
            permissions = permissions & (CallPermissions.NoAudio | CallPermissions.NoVideo) | CallPermissions.NoHand;
        }

        // Coming in changes who is in: announced for everyone, the call's starter too (a town hall's first attendee starts its
        // call by arriving and comes in only when let in, BUG-127). Only someone else's coming in answers a ringing call.
        var comingIn = participant.Response != CallResponse.Joined;
        if (comingIn)
        {
            // Joining a meeting's call gives back its chat muted by the answer (T-550).
            await BlueChat.Infrastructure.Meetings.MeetingChatNotifications.ClearAsync(db, call.ConversationId, [currentUser.UserId], now, ct);
        }

        var answered = comingIn && currentUser.UserId != call.StartedBy;
        participant.Response = CallResponse.Joined;
        participant.JoinedAt ??= now;
        if (answered && call.State == CallState.Ringing)
        {
            call.State = CallState.Active;
            call.AnsweredAt = now;
        }

        // One of those rung for the same person answered (T-528): the others stop ringing, without a missed call.
        if (answered && (participant.OnBehalfOf is not null || await db.CallParticipants.AnyAsync(p => p.CallId == call.Id && p.OnBehalfOf == currentUser.UserId, ct)))
        {
            var forWhom = participant.OnBehalfOf ?? currentUser.UserId;
            foreach (var other in await db.CallParticipants.Where(p => p.CallId == call.Id && p.Id != participant.Id && p.Response == CallResponse.Pending
                && (p.UserId == forWhom || p.OnBehalfOf == forWhom)).ToListAsync(ct))
            {
                other.Response = CallResponse.Declined;
            }
        }

        await db.SaveChangesAsync(ct);
        await joining.CommitAsync(ct);
        if (comingIn)
        {
            // Other devices of this person stop ringing; everyone sees who is in.
            await access.PublishAsync(call, "call.changed", ct);
        }

        // The name given in this meeting (T-664) also after reconnecting.
        var name = participant.MeetingName
            ?? await db.Users.AsNoTracking().Where(u => u.Id == currentUser.UserId).Select(u => u.DisplayName).FirstAsync(ct);
        var expires = now.Add(CallTicket.Lifetime);
        // A town hall's audience may be served by another node relaying from this call's own (docs/00 D62).
        var node = await placement.PlaceAsync(call, meeting, participant.Role, now);
        // A second device (T-718; Microsoft Support "Join a Microsoft Teams meeting on a second device", read 2026-12-16: "You can either
        // transfer the meeting to the second device or keep both devices in the meeting."): its own participant id, the same one each
        // time for this person and call, so reconnecting replaces it instead of adding a third.
        // "Call companion and transfer to another device" "will not be available" in an end-to-end encrypted call (T-790).
        if (request.Companion)
        {
            EndToEndRules.Refuse(call);
        }

        var device = request.Companion ? CompanionId(currentUser.UserId, call.Id) : (Guid?)null;
        var elsewhere = !request.Companion && (await nodes.PeopleAsync(call.Id)).Contains(currentUser.UserId);
        var ticket = await keys.SignAsync(new CallTicketClaims(call.Id, currentUser.TenantId, currentUser.UserId, name, permissions, node.Id,
            now.ToUnixTimeSeconds(), expires.ToUnixTimeSeconds(), Guid.NewGuid().ToString("N"), device));
        await RecordAutomaticallyAsync(call, meeting, participant, ct);
        CallVideoDto? video = null;
        if (meeting is { Type: MeetingType.TownHall })
        {
            var events = await policies.EventsAsync(meeting.OrganizerId, ct);
            video = new CallVideoDto(events.TownhallMaxResolution == BlueChat.Infrastructure.Policies.TownhallResolution.Max1080p ? 1080 : 720,
                events.HighBitrateForTownhall == BlueChat.Infrastructure.Policies.FeatureSwitch.Enabled);
        }

        // My meeting policy's media bit rate (T-756): the most each of my streams may use.
        var bitRate = (await policies.MeetingAsync(currentUser.UserId, ct)).MediaBitRateKb;
        return new CallTicketDto(call.Id, ticket, node.SignalUrl, (device ?? currentUser.UserId).ToString("N"), expires, participant.Role, permissions, meetingId,
            preventCapture, watermark, video, elsewhere, participant.ViewOnly, bitRate,
            meeting is not null && MeetingOptionsDto.Read(meeting.Options).CartCaptions,
            meeting is not null && BlueChat.Application.Features.Calls.LobbyChat.Allowed(await policies.MeetingAsync(meeting.OrganizerId, ct)));
    }

    /// <summary>People with the full meeting experience before newcomers join view-only (T-719), and the room kept for presenters.</summary>
    public const int MainMeetingCapacity = 1000, ReservedForPresenters = 50;

    /// <summary>The participant id of a person's second device in a call (T-718): derived, so it never names another person.</summary>
    private static Guid CompanionId(Guid user, Guid call)
    {
        Span<byte> input = stackalloc byte[33];
        user.TryWriteBytes(input);
        call.TryWriteBytes(input[16..]);
        input[32] = 2;
        Span<byte> hash = stackalloc byte[32];
        System.Security.Cryptography.SHA256.HashData(input, hash);
        hash[6] = (byte)((hash[6] & 0x0F) | 0x80); // version 8 (RFC 9562): custom
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        return new Guid(hash[..16]);
    }

    /// <summary>
    /// "Record automatically" (T-148): the first time someone who may record (those who run the meeting, presenters) comes in,
    /// the recording starts as theirs, under the same policies as pressing Record. A meeting recorded once is not restarted
    /// when someone stopped it. Nothing to record with (no recorder, policy off) leaves the meeting unrecorded, not the person out.
    /// </summary>
    private async Task RecordAutomaticallyAsync(Call call, Meeting? meeting, CallParticipant participant, CancellationToken ct)
    {
        if (meeting is null || !MeetingOptionsDto.Read(meeting.Options).RecordAutomatically || call.EndToEnd
            // "AutoRecording" off in the organiser's meeting policy (T-624), also for meetings set up before.
            || !(await policies.MeetingAsync(meeting.OrganizerId, ct)).AutoRecording
            || participant.Role is not (CallRole.Organizer or CallRole.CoOrganizer or CallRole.Presenter)
            || await db.Recordings.AnyAsync(r => r.CallId == call.Id, ct))
        {
            return;
        }

        try
        {
            await mediator.Send(new SetRecording(call.Id, true), ct);
        }
        catch (AppException error)
        {
            Microsoft.Extensions.Logging.LoggerExtensions.LogInformation(logger, "Automatic recording of call {Call} did not start: {Code}", call.Id, error.Code);
        }
    }

    /// <summary>
    /// The meeting's door: the organiser always enters; someone already in (or let in) comes back; a locked meeting takes
    /// nobody new; whoever the options do not let straight in waits in the lobby (409 call_in_lobby) until let in or turned away.
    /// </summary>
    /// <summary>In the call now, or out of it for less than <see cref="ReconnectWindow"/> (T-721).</summary>
    private async Task<bool> StillInAsync(Guid callId, CancellationToken ct)
    {
        if ((await nodes.PeopleAsync(callId)).Contains(currentUser.UserId))
        {
            return true;
        }

        var since = clock.GetUtcNow() - ReconnectWindow;
        return await db.CallAttendance.AnyAsync(a => a.CallId == callId && a.UserId == currentUser.UserId && (a.LeftAt == null || a.LeftAt >= since), ct);
    }

    /// <summary>How long a dropped connection may come back into a locked meeting (spec 9.3: reconnecting within two minutes).</summary>
    public static readonly TimeSpan ReconnectWindow = TimeSpan.FromMinutes(2);

    private async Task PastTheDoorAsync(Call call, Meeting meeting, MeetingOptionsDto options, CallParticipant participant, CancellationToken ct)
    {
        if (Organizers.Includes(meeting, currentUser.UserId))
        {
            return;
        }

        // Turned away from the lobby or removed from the meeting: not back into this call.
        if (participant.Response == CallResponse.Denied)
        {
            throw AppException.Forbidden("call_denied");
        }

        if (participant.Response == CallResponse.Admitted)
        {
            return;
        }

        // A locked meeting takes nobody new, nor anyone who left (T-721; Microsoft Support "Lock a meeting in Microsoft Teams", read
        // 2026-12-16: "After participants leave the meeting, they cannot join again until the meeting is unlocked."). Someone still in,
        // or whose connection dropped within the last two minutes (spec 9.3, reconnecting), comes back.
        if (options.Locked && !(participant.JoinedAt is not null && await StillInAsync(call.Id, ct)))
        {
            throw AppException.Forbidden("meeting_locked");
        }

        if (participant.JoinedAt is not null)
        {
            return;
        }

        // A town hall's attendees wait until it starts (T-189); its organisers and presenters gather before.
        var waitsForStart = BlueChat.Application.Features.Meetings.TownHalls.WaitsForStart(meeting, options, currentUser.UserId);
        // Someone suspected of posing as someone else waits in the lobby whatever the options say (T-517).
        var suspected = (await access.ScamSuspectedAsync([currentUser.UserId], ct)).Count > 0;
        if (!waitsForStart && !suspected && await rooms.BypassesLobbyAsync(meeting, options, currentUser.UserId, ct))
        {
            return;
        }

        // Nobody waits (T-370): someone already waiting from before the option was set keeps their place.
        if (options.RejectLobby && !waitsForStart && participant.Response != CallResponse.Lobby)
        {
            throw AppException.Forbidden("meeting_lobby_closed");
        }

        if (participant.Response != CallResponse.Lobby)
        {
            participant.Response = CallResponse.Lobby;
            participant.LobbyAt = clock.GetUtcNow(); // the lobby chat from here on (T-711)
            participant.Role = MeetingRooms.RoleOf(meeting, options, currentUser.UserId);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException error) when (IdentityResolver.IsUniqueViolation(error))
            {
                db.ChangeTracker.Clear(); // two devices knocked at once: one row
            }

            // The organiser and presenters see who is waiting.
            await access.PublishAsync(call, "call.changed", ct);
        }

        throw AppException.Conflict("call_in_lobby");
    }
}

/// <summary>Lets people in from a meeting's lobby, or turns them away (T-151); no ids with Admit lets everyone in.</summary>
public sealed record AnswerLobby(Guid CallId, IReadOnlyList<Guid> UserIds, bool Admit) : IRequest<CallDto>;

public sealed class AnswerLobbyValidator : AbstractValidator<AnswerLobby>
{
    public AnswerLobbyValidator()
    {
        RuleFor(r => r.CallId).NotEmpty();
        RuleFor(r => r.UserIds).NotNull().Must((r, ids) => ids is not null && ids.Count <= 1000 && (r.Admit || ids.Count > 0))
            .WithErrorCode("lobby_people_invalid");
    }
}

public sealed class AnswerLobbyHandler(BlueChatDbContext db, ICurrentUser currentUser, CallAccess access, MeetingRooms rooms)
    : IRequestHandler<AnswerLobby, CallDto>
{
    public async Task<CallDto> Handle(AnswerLobby request, CancellationToken ct)
    {
        var call = await access.RequireAsync(request.CallId, ct);
        var meeting = await rooms.ForChatAsync(call.ConversationId, ct) ?? throw AppException.NotFound("meeting_not_found");
        if (call.State == CallState.Ended)
        {
            throw AppException.Conflict("call_ended");
        }

        // The organisers admit, and presenters in the room unless the meeting's options keep it to the organisers (T-368).
        var me = await db.CallParticipants.AsNoTracking().FirstOrDefaultAsync(p => p.CallId == call.Id && p.UserId == currentUser.UserId, ct);
        var presentersAdmit = MeetingOptionsDto.Read(meeting.Options).LobbyAdmitters == LobbyAdmitters.OrganizersAndPresenters;
        if (!Organizers.Includes(meeting, currentUser.UserId) && !(presentersAdmit && me is { Response: CallResponse.Joined, Role: CallRole.Presenter }))
        {
            throw AppException.Forbidden("lobby_admit_forbidden");
        }

        // "Let everyone in" leaves suspected bots waiting (T-515): they are let in only by name, so not by accident.
        var waiting = await db.CallParticipants.Where(p => p.CallId == call.Id && p.Response == CallResponse.Lobby
            && (request.UserIds.Count == 0 ? !p.SuspectedBot || !request.Admit : request.UserIds.Contains(p.UserId))).ToListAsync(ct);
        if (request.UserIds.Count == 0 && request.Admit && waiting.Count > 0)
        {
            // Nor people suspected of posing as someone else (T-517).
            var suspected = await access.ScamSuspectedAsync(waiting.Select(p => p.UserId).ToList(), ct);
            waiting = waiting.Where(p => !suspected.Contains(p.UserId)).ToList();
        }

        foreach (var participant in waiting)
        {
            participant.Response = request.Admit ? CallResponse.Admitted : CallResponse.Denied;
        }

        if (waiting.Count > 0)
        {
            await db.SaveChangesAsync(ct);
            // The people waiting learn the answer from this event (their own row) and ask for a ticket again.
            await access.PublishAsync(call, "call.changed", ct);
        }

        return await access.DtoAsync(call, ct);
    }
}

public sealed class DeclineCallHandler(BlueChatDbContext db, ICurrentUser currentUser, CallAccess access, CallEndings endings)
    : IRequestHandler<DeclineCall, CallDto>
{
    public async Task<CallDto> Handle(DeclineCall request, CancellationToken ct)
    {
        var call = await access.RequireAsync(request.CallId, ct);
        var participant = await db.CallParticipants.FirstOrDefaultAsync(p => p.CallId == call.Id && p.UserId == currentUser.UserId, ct);
        if (participant is { Response: CallResponse.Lobby })
        {
            // Gave up waiting in a meeting's lobby: off the organiser's list; joining again knocks again.
            participant.Response = CallResponse.Declined;
            await db.SaveChangesAsync(ct);
            await access.PublishAsync(call, "call.changed", ct);
            return await access.DtoAsync(call, ct);
        }

        if (call.State != CallState.Ringing || participant is null || participant.Response != CallResponse.Pending)
        {
            return await access.DtoAsync(call, ct);
        }

        participant.Response = CallResponse.Declined;
        await db.SaveChangesAsync(ct);
        // Nobody left to answer: the call ends (1-1: the caller sees it was declined).
        if (!await db.CallParticipants.AnyAsync(p => p.CallId == call.Id && p.Response == CallResponse.Pending, ct))
        {
            await endings.EndAsync(call, CallEndings.Declined, ct);
        }
        else
        {
            await access.PublishAsync(call, "call.changed", ct);
        }

        return await access.DtoAsync(call, ct);
    }
}

public sealed class HangUpCallHandler(BlueChatDbContext db, ICurrentUser currentUser, CallAccess access, CallEndings endings, MediaNodes nodes)
    : IRequestHandler<HangUpCall, CallDto>
{
    public async Task<CallDto> Handle(HangUpCall request, CancellationToken ct)
    {
        var call = await access.RequireAsync(request.CallId, ct);
        if (await EndsAsync(call, ct))
        {
            await nodes.SendToCallAsync(call.NodeId, new NodeCommand(call.Id, NodeAction.End));
            await endings.EndAsync(call, call.State == CallState.Ringing ? CallEndings.Missed : CallEndings.Ended, ct);
        }

        return await access.DtoAsync(call, ct);
    }

    private async Task<bool> EndsAsync(Call call, CancellationToken ct)
    {
        // Meetings go on without whoever leaves; a parked call or one sent to voicemail waits for someone else.
        var chat = await db.Conversations.AsNoTracking().Where(c => c.Id == call.ConversationId).Select(c => (ConversationType?)c.Type).FirstOrDefaultAsync(ct);
        if (call.State == CallState.Ended || call.ParkCode is not null || call.VoicemailFor is not null
            || chat is not (ConversationType.OneOnOne or ConversationType.Group))
        {
            return false;
        }

        if (call.State == CallState.Ringing)
        {
            return call.StartedBy == currentUser.UserId;
        }

        var people = await db.CallParticipants.AsNoTracking().Where(p => p.CallId == call.Id
                && (p.Response == CallResponse.Joined || p.Response == CallResponse.Pending))
            .Select(p => new { p.UserId, p.Response, p.TransferredBy, p.HandedOverTo }).ToListAsync(ct);
        // Those who passed the call on are out of it: they transferred it to someone who answered, or a delegate took it over.
        var gone = people.Where(p => p.Response == CallResponse.Joined && p.TransferredBy is not null).Select(p => p.TransferredBy!.Value)
            .Concat(people.Where(p => p.HandedOverTo is not null).Select(p => p.UserId)).ToHashSet();
        return chat == ConversationType.OneOnOne
            && !gone.Contains(currentUser.UserId)
            && people.Exists(p => p.UserId == currentUser.UserId && p.Response == CallResponse.Joined)
            // Someone being brought in (a transfer, an added person) keeps it going, as do three people or a second device of mine (T-718).
            && people.TrueForAll(p => p.Response == CallResponse.Joined)
            && people.Count(p => p.UserId != currentUser.UserId && !gone.Contains(p.UserId)) <= 1
            && await nodes.OccupancyAsync(call.Id) <= 2;
    }
}

[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<ModerationAction>))]
public enum ModerationAction
{
    Mute,
    Remove,

    /// <summary>"Disable mic" / "Allow mic" and the same for the camera, for one person or several (T-164).</summary>
    DisableMic,
    AllowMic,
    DisableCamera,
    AllowCamera,

    /// <summary>"Bring on screen" / "Take off screen" for attendees (T-602) in a town hall or a meeting that manages what attendees see.</summary>
    BringOnScreen,
    TakeOffScreen,
}

/// <summary>
/// Mutes people in a meeting's room or removes them (T-164, T-165): the organiser or a presenter in the room, never on the
/// organiser. Mute with nobody named mutes everyone in the room but me. Muted people may unmute themselves; removed people
/// cannot come back into this call.
/// </summary>
public sealed record ModerateCall(Guid CallId, ModerationAction Action, IReadOnlyList<Guid> UserIds) : IRequest<CallDto>;

public sealed class ModerateCallValidator : AbstractValidator<ModerateCall>
{
    public ModerateCallValidator()
    {
        RuleFor(r => r.CallId).NotEmpty();
        RuleFor(r => r.Action).IsInEnum();
        RuleFor(r => r.UserIds).NotNull().Must((r, ids) => ids is not null && ids.Count <= 1000 && (r.Action == ModerationAction.Mute || ids.Count > 0))
            .WithErrorCode("moderation_people_invalid");
    }
}

/// <summary>Makes someone in a meeting's room a presenter or an attendee (T-152): the organiser only; it applies at once.</summary>
public sealed record SetCallRole(Guid CallId, Guid UserId, CallRole Role) : IRequest<CallDto>;

public sealed class SetCallRoleValidator : AbstractValidator<SetCallRole>
{
    public SetCallRoleValidator()
    {
        RuleFor(r => r.CallId).NotEmpty();
        RuleFor(r => r.UserId).NotEmpty();
        RuleFor(r => r.Role).Must(role => role is CallRole.Presenter or CallRole.Attendee).WithErrorCode("call_role_invalid");
    }
}

/// <summary>Ends a meeting for everyone (T-165): the organiser only; every connection closes and the call ends.</summary>
public sealed record EndCallForEveryone(Guid CallId) : IRequest<CallDto>;

/// <summary>A meeting's room and who is acting in it, for the moderation handlers.</summary>
public sealed class MeetingModeration(BlueChatDbContext db, ICurrentUser currentUser, CallAccess access, MeetingRooms rooms)
{
    public async Task<(Call Call, Meeting Meeting)> RequireAsync(Guid callId, bool organizerOnly, CancellationToken ct, bool producers = false)
    {
        var call = await access.RequireAsync(callId, ct);
        var meeting = await rooms.ForChatAsync(call.ConversationId, ct) ?? throw AppException.NotFound("meeting_not_found");
        if (call.State == CallState.Ended)
        {
            throw AppException.Conflict("call_ended");
        }

        // A town hall's producers may act where asked (ending it, T-334), never on people's roles.
        if (producers ? Organizers.Produces(meeting, currentUser.UserId) : Organizers.Includes(meeting, currentUser.UserId))
        {
            return (call, meeting);
        }

        var me = await db.CallParticipants.AsNoTracking().FirstOrDefaultAsync(p => p.CallId == call.Id && p.UserId == currentUser.UserId, ct);
        return !organizerOnly && me is { Response: CallResponse.Joined, Role: CallRole.Presenter }
            ? (call, meeting)
            : throw AppException.Forbidden("call_moderation_forbidden");
    }
}

public sealed class ModerateCallHandler(BlueChatDbContext db, ICurrentUser currentUser, CallAccess access, MeetingModeration moderation, MediaNodes nodes,
    MeetingRooms rooms, BlueChat.Infrastructure.Policies.IPolicyResolver policies) : IRequestHandler<ModerateCall, CallDto>
{
    public async Task<CallDto> Handle(ModerateCall request, CancellationToken ct)
    {
        var (call, meeting) = await moderation.RequireAsync(request.CallId, organizerOnly: false, ct);
        var organizing = Organizers.Includes(meeting, currentUser.UserId);
        // The organisation limits presenters (T-665): "Mute other participants", "Remove participants" and attendee mics and cameras are
        // "No"; "Manage what attendees see" stays "Yes", and with it presenters still turn attendees' mics and cameras on and off.
        if (!organizing && request.Action is not (ModerationAction.BringOnScreen or ModerationAction.TakeOffScreen)
            && await policies.PresentersLimitedAsync(ct)
            && (request.Action is ModerationAction.Mute or ModerationAction.Remove || !MeetingRooms.ManagesAttendeeView(meeting, MeetingOptionsDto.Read(meeting.Options))))
        {
            throw AppException.Forbidden("presenter_role_limited");
        }

        var coOrganizers = MeetingOptionsDto.Read(meeting.Options).CoOrganizerIds;
        var targets = await db.CallParticipants.Where(p => p.CallId == call.Id && p.Response == CallResponse.Joined
                && p.UserId != meeting.OrganizerId && p.UserId != currentUser.UserId
                // A presenter does not mute or remove those who run the meeting.
                && (organizing || !coOrganizers.Contains(p.UserId))
                && (request.UserIds.Count == 0 || request.UserIds.Contains(p.UserId)))
            .ToListAsync(ct);
        if (request.Action == ModerationAction.Remove)
        {
            foreach (var target in targets)
            {
                target.Response = CallResponse.Denied;
            }

            await db.SaveChangesAsync(ct);
        }

        // "Bring on screen" for attendees (T-602; Microsoft Support "Manage what attendees see in Microsoft Teams", read 2026-12-15): only where
        // attendees watch what is managed; "Taking an attendee off screen will automatically turn their mic and camera off."
        var onScreen = request.Action is ModerationAction.BringOnScreen or ModerationAction.TakeOffScreen;
        if (onScreen)
        {
            var managed = MeetingOptionsDto.Read(meeting.Options);
            if (!(meeting.Type == MeetingType.TownHall && managed.AttendeeView != AttendeeView.Off)
                && !(meeting.Type == MeetingType.Scheduled && managed.ManageAttendeeView))
            {
                throw AppException.Conflict("meeting_attendee_view_off");
            }

            targets = targets.Where(t => (t.Role ?? CallRole.Attendee) == CallRole.Attendee).ToList();
        }

        if (onScreen || request.Action is ModerationAction.DisableMic or ModerationAction.AllowMic or ModerationAction.DisableCamera or ModerationAction.AllowCamera)
        {
            foreach (var target in targets)
            {
                if (onScreen)
                {
                    target.BroughtOnScreen = request.Action == ModerationAction.BringOnScreen;
                }
                else if (request.Action is ModerationAction.DisableMic or ModerationAction.AllowMic)
                {
                    target.MicDisabled = request.Action == ModerationAction.DisableMic;
                }
                else
                {
                    target.CameraDisabled = request.Action == ModerationAction.DisableCamera;
                }
            }

            await db.SaveChangesAsync(ct);
            var options = MeetingOptionsDto.Read(meeting.Options);
            foreach (var target in targets)
            {
                await rooms.SendPermissionsAsync(call, target, options); // the node stops (or resumes) forwarding at once
            }

            await access.PublishAsync(call, "call.changed", ct);
            return await access.DtoAsync(call, ct);
        }

        foreach (var target in targets)
        {
            await nodes.SendToCallAsync(call.NodeId, new NodeCommand(call.Id, request.Action == ModerationAction.Mute ? NodeAction.Mute : NodeAction.Remove,
                target.UserId.ToString("N")));
        }

        if (request.Action == ModerationAction.Remove && targets.Count > 0)
        {
            await access.PublishAsync(call, "call.changed", ct);
        }

        return await access.DtoAsync(call, ct);
    }
}

public sealed class SetCallRoleHandler(BlueChatDbContext db, CallAccess access, MeetingModeration moderation, MeetingRooms rooms, ICurrentUser currentUser)
    : IRequestHandler<SetCallRole, CallDto>
{
    public async Task<CallDto> Handle(SetCallRole request, CancellationToken ct)
    {
        // Presenters change others between presenter and attendee too (T-724; Microsoft Support "Roles in Microsoft Teams meetings", read
        // 2026-12-16: "Change the roles of other participants" for organizer, co-organizer and presenter; "Select Make a presenter or Make an
        // attendee."); making a co-organizer, and roles in an event (town hall, webinar), stay the organisers'.
        var (call, meeting) = await moderation.RequireAsync(request.CallId, organizerOnly: request.Role is not (CallRole.Presenter or CallRole.Attendee), ct);
        if (meeting.Type is MeetingType.TownHall or MeetingType.Webinar && !Organizers.Includes(meeting, currentUser.UserId))
        {
            throw AppException.Forbidden("call_moderation_forbidden");
        }

        var target = await db.CallParticipants.FirstOrDefaultAsync(p => p.CallId == call.Id && p.UserId == request.UserId
            && (p.Response == CallResponse.Joined || p.Response == CallResponse.Lobby || p.Response == CallResponse.Admitted), ct);
        if (target is null || Organizers.Includes(meeting, request.UserId))
        {
            throw AppException.NotFound("call_participant_not_found");
        }

        target.Role = request.Role;
        target.RoleSetInMeeting = true;
        await db.SaveChangesAsync(ct);
        if (target.Response == CallResponse.Joined)
        {
            await rooms.SendPermissionsAsync(call, target, MeetingOptionsDto.Read(meeting.Options));
        }

        await access.PublishAsync(call, "call.changed", ct);
        return await access.DtoAsync(call, ct);
    }
}

public sealed class EndCallForEveryoneHandler(CallAccess access, MeetingModeration moderation, MediaNodes nodes, CallEndings endings)
    : IRequestHandler<EndCallForEveryone, CallDto>
{
    public async Task<CallDto> Handle(EndCallForEveryone request, CancellationToken ct)
    {
        var (call, _) = await moderation.RequireAsync(request.CallId, organizerOnly: true, ct, producers: true);
        await nodes.SendToCallAsync(call.NodeId, new NodeCommand(call.Id, NodeAction.End));
        await endings.EndAsync(call, CallEndings.Ended, ct);
        return await access.DtoAsync(call, ct);
    }
}

/// <summary>One row of the call history (T-138): the chat, who else was in it, how it went for me.</summary>
public sealed record CallHistoryEntry(Guid CallId, Guid ConversationId, bool Video, bool Outgoing, CallResponse MyResponse, CallState State,
    DateTimeOffset StartedAt, int? DurationSeconds, IReadOnlyList<CallPersonDto> Others,
    /// <summary>Rung for this person's call (T-531): forwarded to me, or as their delegate or call group.</summary>
    CallPersonDto? OnBehalfOf = null,
    /// <summary>Who took my call for me (T-531), when someone rung on my behalf answered it.</summary>
    CallPersonDto? AnsweredBy = null);

public sealed record CallPersonDto(Guid UserId, string DisplayName);

public sealed record GetCallHistory(DateTimeOffset? Before, int Limit) : IRequest<IReadOnlyList<CallHistoryEntry>>;

/// <summary>"Hover over the call you'd like to remove and select More actions > Remove from view."; "removes it from view on all your
/// devices." (T-788; Microsoft Support "View your call history in Microsoft Teams", read 2026-12-20). The call itself stays.</summary>
public sealed record RemoveFromCallHistory(Guid CallId) : IRequest;

public sealed class RemoveFromCallHistoryHandler(BlueChatDbContext db, ICurrentUser currentUser, IUserEventPublisher events, TimeProvider clock)
    : IRequestHandler<RemoveFromCallHistory>
{
    public async Task Handle(RemoveFromCallHistory request, CancellationToken ct)
    {
        var changed = await db.CallParticipants.Where(p => p.CallId == request.CallId && p.UserId == currentUser.UserId)
            .ExecuteUpdateAsync(p => p.SetProperty(x => x.RemovedFromHistory, true), ct);
        if (changed == 0)
        {
            throw AppException.NotFound("call_not_found");
        }

        await events.PublishAsync(new UserEvent(Guid.CreateVersion7(), currentUser.TenantId, currentUser.UserId, "call.history.changed",
            System.Text.Json.JsonSerializer.SerializeToElement(new { callId = request.CallId }, ValkeyUserEventPublisher.Json), clock.GetUtcNow()), ct);
    }
}

public sealed class GetCallHistoryValidator : AbstractValidator<GetCallHistory>
{
    public GetCallHistoryValidator() => RuleFor(r => r.Limit).InclusiveBetween(1, 100);
}

public sealed class GetCallHistoryHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<GetCallHistory, IReadOnlyList<CallHistoryEntry>>
{
    public async Task<IReadOnlyList<CallHistoryEntry>> Handle(GetCallHistory request, CancellationToken ct)
    {
        // Calls I was rung for or took part in, in chats I can still read.
        var mine = await db.CallParticipants.AsNoTracking().Where(p => p.UserId == currentUser.UserId && !p.RemovedFromHistory)
            .Join(db.Calls.AsNoTracking(), p => p.CallId, c => c.Id, (p, c) => new { Call = c, p.Response, p.OnBehalfOf })
            .Where(x => request.Before == null || x.Call.CreatedAt < request.Before)
            // Calls I was rung for on someone's behalf (T-531) are mine too, though the chat is not.
            .Where(x => x.OnBehalfOf != null
                || db.ConversationMembers.Any(m => m.ConversationId == x.Call.ConversationId && m.UserId == currentUser.UserId && m.LeftAt == null))
            .OrderByDescending(x => x.Call.CreatedAt).Take(request.Limit).ToListAsync(ct);
        var callIds = mine.Select(x => x.Call.Id).ToList();
        var others = (await db.CallParticipants.AsNoTracking().Where(p => callIds.Contains(p.CallId) && p.UserId != currentUser.UserId)
                .Join(db.Users.AsNoTracking(), p => p.UserId, u => u.Id, (p, u) => new { p.CallId, u.Id, u.DisplayName, p.OnBehalfOf, p.Response }).ToListAsync(ct))
            .GroupBy(x => x.CallId).ToList();
        var behalf = mine.Where(x => x.OnBehalfOf is not null).Select(x => x.OnBehalfOf!.Value).Distinct().ToList();
        var behalfNames = await db.Users.AsNoTracking().Where(u => behalf.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        // Those rung for me are not "others in the call" unless they answered; one who answered took it for me.
        var people = others.ToDictionary(g => g.Key, g => (IReadOnlyList<CallPersonDto>)g.Where(x => x.OnBehalfOf != currentUser.UserId || x.Response == CallResponse.Joined)
            .Select(x => new CallPersonDto(x.Id, x.DisplayName)).ToList());
        var answeredBy = others.ToDictionary(g => g.Key, g => g.Where(x => x.OnBehalfOf == currentUser.UserId && x.Response == CallResponse.Joined)
            .Select(x => new CallPersonDto(x.Id, x.DisplayName)).FirstOrDefault());
        return mine.Select(x => new CallHistoryEntry(x.Call.Id, x.Call.ConversationId, x.Call.Video, x.Call.StartedBy == currentUser.UserId, x.Response,
            x.Call.State, x.Call.CreatedAt,
            x.Call.AnsweredAt is { } answered && x.Call.EndedAt is { } ended ? (int)(ended - answered).TotalSeconds : null,
            people.GetValueOrDefault(x.Call.Id, []),
            x.OnBehalfOf is { } forWhom && behalfNames.TryGetValue(forWhom, out var name) ? new CallPersonDto(forWhom, name) : null,
            answeredBy.GetValueOrDefault(x.Call.Id))).ToList();
    }
}

/// <summary>Adds someone to a call that is going on (T-134): they ring like the others and may join, even from outside the chat.</summary>
public sealed record InviteToCall(Guid CallId, Guid UserId) : IRequest<CallDto>;

public sealed class InviteToCallValidator : AbstractValidator<InviteToCall>
{
    public InviteToCallValidator()
    {
        RuleFor(r => r.CallId).NotEmpty();
        RuleFor(r => r.UserId).NotEmpty();
    }
}

public sealed class InviteToCallHandler(BlueChatDbContext db, ICurrentUser currentUser, CallAccess access, BlueChat.Infrastructure.Push.PushOutbox push,
    MeetingRooms rooms, BlueChat.Infrastructure.Compliance.InformationBarriers barriers, TimeProvider clock) : IRequestHandler<InviteToCall, CallDto>
{
    public async Task<CallDto> Handle(InviteToCall request, CancellationToken ct)
    {
        var call = await access.RequireAsync(request.CallId, ct);
        // Adding a participant is not available in an end-to-end encrypted call (T-790); in such a meeting it is (T-791).
        if (await rooms.ForChatAsync(call.ConversationId, ct) is null)
        {
            EndToEndRules.Refuse(call);
        }
        if (call.State == CallState.Ended)
        {
            throw AppException.Conflict("call_ended");
        }

        // In a meeting, those who run it and presenters in the room bring people in, as they let them in from the lobby (BUG-079).
        if (await rooms.ForChatAsync(call.ConversationId, ct) is { } meeting && !Organizers.Includes(meeting, currentUser.UserId)
            && !await db.CallParticipants.AnyAsync(p => p.CallId == call.Id && p.UserId == currentUser.UserId && p.Response == CallResponse.Joined
                && p.Role == CallRole.Presenter, ct))
        {
            throw AppException.Forbidden("call_invite_forbidden");
        }

        // Someone in this organisation with an active account (the tenant filter keeps it to this tenant).
        if (!await db.Users.AnyAsync(u => u.Id == request.UserId && u.Status == UserStatus.Active, ct))
        {
            throw AppException.NotFound("user_not_found");
        }

        var row = await db.CallParticipants.FirstOrDefaultAsync(p => p.CallId == call.Id && p.UserId == request.UserId, ct);
        if (row is { Response: CallResponse.Joined })
        {
            return await access.DtoAsync(call, ct);
        }

        // Someone removed from the meeting or turned away comes back only on the word of those running it, and then through
        // the lobby like anyone new (BUG-086).
        var running = await rooms.ForChatAsync(call.ConversationId, ct);
        if (row is { Response: CallResponse.Denied } && running is not null && !Organizers.Includes(running, currentUser.UserId))
        {
            throw AppException.Forbidden("call_invite_forbidden");
        }

        // Not into a room with someone an information barrier separates them from (T-253): no ringing either.
        var inRoom = await db.CallParticipants.AsNoTracking().Where(p => p.CallId == call.Id && p.Response == CallResponse.Joined)
            .Select(p => p.UserId).ToListAsync(ct);
        if ((await barriers.BlockedForAsync(request.UserId, ct)).Overlaps(inRoom))
        {
            throw AppException.Forbidden("barrier_blocked");
        }

        if (row is null)
        {
            db.CallParticipants.Add(new CallParticipant { CallId = call.Id, UserId = request.UserId });
        }

        // Brought into a scheduled meeting's call (T-554; Microsoft Support "Chat in Microsoft Teams meetings", read 2026-12-14): "the people
        // you invite can see the chat from the time you invited them until the meeting ends".
        if (running is not null && await db.Conversations.FirstOrDefaultAsync(c => c.Id == call.ConversationId && c.Type == ConversationType.Meeting, ct) is { } chat)
        {
            var member = await db.ConversationMembers.FirstOrDefaultAsync(m => m.ConversationId == chat.Id && m.UserId == request.UserId, ct);
            if (member is null)
            {
                db.ConversationMembers.Add(new ConversationMember
                {
                    ConversationId = chat.Id, UserId = request.UserId, Role = ConversationMemberRole.Member, JoinedAt = clock.GetUtcNow(),
                    HistoryFromSequence = chat.NextSequence, LastReadSequence = chat.NextSequence - 1, UntilCallEnds = true,
                });
            }
        }

        if (row is not null)
        {
            if (row.Response == CallResponse.Denied)
            {
                row.JoinedAt = null; // through the lobby again
            }

            row.Response = CallResponse.Pending; // rung again after declining or missing it
        }

        push.Enqueue(currentUser.TenantId, request.UserId, PushKind.Call, currentUser.UserId, null, null, call.ConversationId);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException error) when (IdentityResolver.IsUniqueViolation(error))
        {
            // Two people added the same person at once: one row, already ringing.
            db.ChangeTracker.Clear();
        }

        await access.PublishAsync(call, "call.ringing", ct);
        return await access.DtoAsync(call, ct);
    }
}

/// <summary>"Transfer now" (T-779; Microsoft Support "Transfer a call in Microsoft Teams", read 2026-12-20: "When you're in a call, select More
/// actions > Transfer."; "Choose Transfer now."; "Start typing the name of the person you want to transfer the call to."): in a one-on-one
/// call, the person I am talking to is put through to someone else. They ring in the same call, rung for me; I hang up.</summary>
public sealed record TransferCall(Guid CallId, Guid UserId,
    /// <summary>"turn on Ring back if there's no answer" (T-780): unanswered, the call rings me again.</summary>
    bool RingBack = false,
    /// <summary>"Transfer to their work voicemail" (T-781): the other person leaves them a message instead.</summary>
    bool ToVoicemail = false,
    /// <summary>Call context (T-784; Microsoft Support "View call context for transferred calls", read 2026-12-20: "another Teams user who shared
    /// a summary when transferring"): a short topic and a summary for the one it goes to.</summary>
    string? Topic = null,
    string? Summary = null) : IRequest<CallDto>;

public sealed class TransferCallValidator : AbstractValidator<TransferCall>
{
    public const int MaxTopic = 100;
    public const int MaxSummary = 1000;

    public TransferCallValidator()
    {
        RuleFor(request => request.Topic).MaximumLength(MaxTopic);
        RuleFor(request => request.Summary).MaximumLength(MaxSummary);
        RuleFor(request => request.Topic).NotEmpty().When(request => !string.IsNullOrWhiteSpace(request.Summary)).WithErrorCode("call_context_topic_required");
    }
}

/// <summary>"A short call topic appears on the incoming call screen"; "a Context button appears in the call controls" (T-784): for the one the
/// call was transferred to, while the call lasts.</summary>
public sealed record GetCallContext(Guid CallId) : IRequest<CallContextDto>;

public sealed record CallContextDto(string Topic, string? Summary, Guid From, string FromName);

public sealed class GetCallContextHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<GetCallContext, CallContextDto>
{
    public async Task<CallContextDto> Handle(GetCallContext request, CancellationToken ct)
    {
        var call = await db.Calls.AsNoTracking().FirstOrDefaultAsync(c => c.Id == request.CallId && c.ContextFor == currentUser.UserId
            && c.ContextTopic != null && c.State != CallState.Ended, ct) ?? throw AppException.NotFound("call_not_found");
        var from = call.ContextFrom!.Value;
        var name = await db.Users.AsNoTracking().Where(u => u.Id == from).Select(u => u.DisplayName).FirstOrDefaultAsync(ct) ?? "";
        return new CallContextDto(call.ContextTopic!, call.ContextSummary, from, name);
    }
}

public sealed class TransferCallHandler(BlueChatDbContext db, ICurrentUser currentUser, CallAccess access, ISender mediator, TimeProvider clock,
    BlueChat.Infrastructure.Policies.IPolicyResolver policies) : IRequestHandler<TransferCall, CallDto>
{
    public async Task<CallDto> Handle(TransferCall request, CancellationToken ct)
    {
        var call = await access.RequireAsync(request.CallId, ct);
        var oneOnOne = await db.Conversations.AsNoTracking().AnyAsync(c => c.Id == call.ConversationId && c.Type == ConversationType.OneOnOne, ct);
        var people = await db.CallParticipants.AsNoTracking().Where(p => p.CallId == call.Id && p.Response == CallResponse.Joined).Select(p => p.UserId).ToListAsync(ct);
        EndToEndRules.Refuse(call);
        if (call.State != CallState.Active || !oneOnOne || !people.Contains(currentUser.UserId) || people.Count != 2 || people.Contains(request.UserId)
            || !await db.Users.AnyAsync(u => u.Id == request.UserId && !u.IsGuest && u.ExternalTenantId == null && u.BotId == null
                && u.ApplicationClientId == null, ct))
        {
            throw AppException.Forbidden("call_transfer_not_allowed");
        }

        if (request.ToVoicemail)
        {
            // "Transfer to their work voicemail: to send it straight to their voicemail": nobody rings; the other one records.
            if (!await VoicemailRules.AcceptsForwardAsync(db, policies, request.UserId, ct))
            {
                throw AppException.Forbidden("voicemail_unavailable");
            }

            call.VoicemailFrom = people.Single(id => id != currentUser.UserId);
            call.VoicemailFor = request.UserId;
            call.VoicemailAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
            await access.PublishAsync(call, "call.changed", ct);
            return await access.DtoAsync(call, ct);
        }

        await mediator.Send(new InviteToCall(call.Id, request.UserId), ct);
        await db.CallParticipants.Where(p => p.CallId == call.Id && p.UserId == request.UserId)
            .ExecuteUpdateAsync(p => p.SetProperty(x => x.OnBehalfOf, currentUser.UserId).SetProperty(x => x.TransferredBy, currentUser.UserId)
                .SetProperty(x => x.TransferredAt, clock.GetUtcNow()), ct);
        call.RingBackTo = request.RingBack ? currentUser.UserId : null;
        call.TransferredTo = request.RingBack ? request.UserId : null;
        call.TransferredAt = request.RingBack ? clock.GetUtcNow() : null;
        var topic = string.IsNullOrWhiteSpace(request.Topic) ? null : request.Topic.Trim();
        call.ContextFor = topic is null ? null : request.UserId;
        call.ContextFrom = topic is null ? null : currentUser.UserId;
        call.ContextTopic = topic;
        call.ContextSummary = topic is null || string.IsNullOrWhiteSpace(request.Summary) ? null : request.Summary.Trim();
        await db.SaveChangesAsync(ct);
        await access.PublishAsync(call, "call.changed", ct);
        return await access.DtoAsync(call, ct);
    }
}

/// <summary>
/// Suggested transfer targets (T-836; Message Center MC1296872, published 2026-04-30: "they'll see a list of suggested contacts based on
/// their transfer history, displayed as quick-select options beneath the search bar."; "Suggestions are scoped to the user's primary line
/// and do not include transfers made on behalf of delegate or shared lines."): the people I last transferred calls to, newest first.
/// </summary>
public sealed record GetTransferSuggestions : IRequest<IReadOnlyList<CallPersonDto>>;

public sealed class GetTransferSuggestionsHandler(BlueChatDbContext db, ICurrentUser currentUser)
    : IRequestHandler<GetTransferSuggestions, IReadOnlyList<CallPersonDto>>
{
    public const int Max = 5;

    public async Task<IReadOnlyList<CallPersonDto>> Handle(GetTransferSuggestions request, CancellationToken ct)
    {
        var recent = await db.CallParticipants.AsNoTracking().Where(p => p.TransferredBy == currentUser.UserId && p.TransferredAt != null)
            .GroupBy(p => p.UserId).Select(g => new { UserId = g.Key, Last = g.Max(p => p.TransferredAt) })
            .OrderByDescending(x => x.Last).Take(Max * 2).ToListAsync(ct);
        var ids = recent.Select(x => x.UserId).ToList();
        // Still someone a call can go to: active, in the organisation.
        var people = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id) && u.Status == UserStatus.Active && !u.IsGuest
                && u.ExternalTenantId == null && u.BotId == null && u.ApplicationClientId == null)
            .Select(u => new { u.Id, u.DisplayName }).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        return recent.Where(x => people.ContainsKey(x.UserId)).Take(Max).Select(x => new CallPersonDto(x.UserId, people[x.UserId])).ToList();
    }
}

/// <summary>"Call merge" (T-786; Microsoft Support "Merge calls in Microsoft Teams", read 2026-12-20: "When the second call connects, go to
/// the call controls and select More actions > Call merge."): the people of a call I hold are brought into the call I am in; not for meetings
/// ("Events, webinars, and town halls aren't supported") nor shared line calls ("Call merge isn't available for shared line calls").</summary>
public sealed record MergeCalls(Guid CallId, Guid FromCallId) : IRequest<CallDto>;

public sealed class MergeCallsHandler(BlueChatDbContext db, ICurrentUser currentUser, CallAccess access, ISender mediator, MeetingRooms rooms)
    : IRequestHandler<MergeCalls, CallDto>
{
    public async Task<CallDto> Handle(MergeCalls request, CancellationToken ct)
    {
        var into = await access.RequireAsync(request.CallId, ct);
        var from = await access.RequireAsync(request.FromCallId, ct);
        EndToEndRules.Refuse(into);
        EndToEndRules.Refuse(from);
        var mine = await db.CallParticipants.AsNoTracking()
            .Where(p => (p.CallId == into.Id || p.CallId == from.Id) && p.UserId == currentUser.UserId && p.Response == CallResponse.Joined)
            .Select(p => new { p.CallId, p.OnBehalfOf }).ToListAsync(ct);
        if (into.Id == from.Id || into.State != CallState.Active || from.State != CallState.Active || from.MergedInto is not null || mine.Count != 2
            || mine.Any(p => p.OnBehalfOf is not null) || await rooms.ForChatAsync(into.ConversationId, ct) is not null
            || await rooms.ForChatAsync(from.ConversationId, ct) is not null)
        {
            throw AppException.Forbidden("call_merge_not_allowed");
        }

        var others = await db.CallParticipants.AsNoTracking()
            .Where(p => p.CallId == from.Id && p.Response == CallResponse.Joined && p.UserId != currentUser.UserId).Select(p => p.UserId).ToListAsync(ct);
        var already = await db.CallParticipants.AsNoTracking().CountAsync(p => p.CallId == into.Id && p.Response == CallResponse.Joined, ct);
        if (others.Count == 0 || already + others.Count > CallRules.MaxChatCallPeople)
        {
            throw AppException.Forbidden("call_merge_not_allowed");
        }

        foreach (var user in others)
        {
            await mediator.Send(new InviteToCall(into.Id, user), ct);
        }

        from.MergedInto = into.Id;
        await db.SaveChangesAsync(ct);
        await access.PublishAsync(from, "call.changed", ct);
        return await access.DtoAsync(into, ct);
    }
}

/// <summary>End-to-end encrypted calls (T-790): "Recording", "Call transfer", "Call merge", "Call Park", "Adding a participant" "will not be
/// available" (Microsoft Support "Use end-to-end encryption for Microsoft Teams calls", read 2026-12-20).</summary>
public static class EndToEndRules
{
    public static void Refuse(Call call)
    {
        if (call.EndToEnd)
        {
            throw AppException.Forbidden("call_end_to_end");
        }
    }
}

/// <summary>My public key for an end-to-end encrypted call (T-790), for the other person to agree the call's key with.</summary>
public sealed record SetCallKey(Guid CallId, string PublicKey) : IRequest<CallDto>;

public sealed class SetCallKeyValidator : AbstractValidator<SetCallKey>
{
    public SetCallKeyValidator() => RuleFor(r => r.PublicKey).NotEmpty().MaximumLength(256).Matches("^[A-Za-z0-9+/]+={0,2}$");
}

public sealed class SetCallKeyHandler(BlueChatDbContext db, ICurrentUser currentUser, CallAccess access) : IRequestHandler<SetCallKey, CallDto>
{
    public async Task<CallDto> Handle(SetCallKey request, CancellationToken ct)
    {
        var call = await access.RequireAsync(request.CallId, ct);
        var mine = await db.CallParticipants.FirstOrDefaultAsync(p => p.CallId == call.Id && p.UserId == currentUser.UserId, ct);
        if (!call.EndToEnd || call.State == CallState.Ended || mine is null)
        {
            throw AppException.Forbidden("call_end_to_end");
        }

        mine.E2eeKey = request.PublicKey;
        await db.SaveChangesAsync(ct);
        await access.PublishAsync(call, "call.changed", ct);
        return await access.DtoAsync(call, ct);
    }
}

/// <summary>
/// A new group key for an end-to-end encrypted meeting (T-791), from the earliest of those in it: wrapped for each of the others with the key
/// it agrees with them (ECDH). Only a newer generation than the current one is taken; the others' wrapped keys are cleared.
/// </summary>
public sealed record SetGroupKey(Guid CallId, int Epoch, IReadOnlyList<WrappedKey> Keys) : IRequest<CallDto>;

public sealed record WrappedKey(Guid UserId, string Wrapped);

public sealed class SetGroupKeyValidator : AbstractValidator<SetGroupKey>
{
    public SetGroupKeyValidator()
    {
        RuleFor(r => r.Epoch).GreaterThan(0);
        RuleFor(r => r.Keys).NotNull().Must(k => k.Count <= BlueChat.Application.Features.Meetings.MeetingOptionsDto.EndToEndMaxPeople);
        RuleForEach(r => r.Keys).ChildRules(k => k.RuleFor(w => w.Wrapped).NotEmpty().MaximumLength(128).Matches("^[A-Za-z0-9+/]+={0,2}$"));
    }
}

public sealed class SetGroupKeyHandler(BlueChatDbContext db, ICurrentUser currentUser, CallAccess access) : IRequestHandler<SetGroupKey, CallDto>
{
    public async Task<CallDto> Handle(SetGroupKey request, CancellationToken ct)
    {
        var call = await access.RequireAsync(request.CallId, ct);
        var people = await db.CallParticipants.Where(p => p.CallId == call.Id).ToListAsync(ct);
        var mine = people.FirstOrDefault(p => p.UserId == currentUser.UserId);
        if (!call.EndToEnd || call.State == CallState.Ended || mine is not { Response: CallResponse.Joined, E2eeKey: not null })
        {
            throw AppException.Forbidden("call_end_to_end");
        }

        if (request.Epoch <= call.E2eeEpoch)
        {
            throw AppException.Conflict("call_key_outdated");
        }

        var wrapped = request.Keys.GroupBy(k => k.UserId).ToDictionary(g => g.Key, g => g.Last().Wrapped);
        foreach (var person in people)
        {
            person.E2eeWrapped = wrapped.GetValueOrDefault(person.UserId);
        }

        call.E2eeEpoch = request.Epoch;
        call.E2eeLeader = currentUser.UserId;
        await db.SaveChangesAsync(ct);
        await access.PublishAsync(call, "call.changed", ct);
        return await access.DtoAsync(call, ct);
    }
}

/// <summary>Limits of calls.</summary>
public static class CallRules
{
    /// <summary>People in a call from a chat (T-332).</summary>
    public const int MaxChatCallPeople = 20;
}

/// <summary>A delegate joins the call that someone who made them a delegate is in (T-533). Microsoft Support (share-a-phone-line-with-a-
/// delegate, read 2026-12-14): "Anyone with the proper permissions can join an active call, unless a delegator has locked a call";
/// "Joining an in-progress call will make it a conference call". Calls in one-on-one and group chats only, not meetings. The client
/// then takes a ticket as for any call it was rung for.</summary>
public sealed record JoinAsDelegate(Guid CallId) : IRequest<CallDto>;

public sealed class JoinAsDelegateHandler(BlueChatDbContext db, ICurrentUser currentUser, CallAccess access) : IRequestHandler<JoinAsDelegate, CallDto>
{
    public async Task<CallDto> Handle(JoinAsDelegate request, CancellationToken ct)
    {
        var call = await db.Calls.FirstOrDefaultAsync(c => c.Id == request.CallId, ct) ?? throw AppException.NotFound("call_not_found");
        var inCall = await db.CallParticipants.AsNoTracking().Where(p => p.CallId == call.Id && p.Response == CallResponse.Joined && p.HandedOverTo == null
                && p.UserId != currentUser.UserId)
            .Select(p => p.UserId).ToListAsync(ct);
        var mine = currentUser.UserId.ToString();
        var delegators = await db.UserSettings.FromSqlInterpolated($"SELECT * FROM org.user_settings WHERE settings -> 'delegates' ? {mine}")
            .AsNoTracking().Select(s => s.UserId).ToListAsync(ct);
        var forWhom = inCall.FirstOrDefault(delegators.Contains);
        var chat = await db.Conversations.AsNoTracking().Where(c => c.Id == call.ConversationId).Select(c => (ConversationType?)c.Type).FirstOrDefaultAsync(ct);
        if (forWhom == Guid.Empty || chat is not (ConversationType.OneOnOne or ConversationType.Group)
            || !await db.Users.AnyAsync(u => u.Id == forWhom && u.Status == UserStatus.Active, ct))
        {
            throw AppException.NotFound("call_not_found"); // nothing of a delegator's to join: as if there were no call
        }

        if (call.State == CallState.Ended)
        {
            throw AppException.Conflict("call_ended");
        }

        if (call.DelegatesLocked)
        {
            throw AppException.Forbidden("call_locked");
        }

        var participant = await db.CallParticipants.FirstOrDefaultAsync(p => p.CallId == call.Id && p.UserId == currentUser.UserId, ct);
        if (participant is null)
        {
            db.CallParticipants.Add(new CallParticipant { CallId = call.Id, UserId = currentUser.UserId, OnBehalfOf = forWhom });
        }
        else if (participant.Response != CallResponse.Joined)
        {
            participant.Response = CallResponse.Pending;
            participant.OnBehalfOf ??= forWhom;
        }

        await db.SaveChangesAsync(ct);
        return await access.DtoAsync(call, ct);
    }
}

/// <summary>"Lock call" / "Unlock call" (T-533): someone in the call keeps delegates from joining it; "delegates can still see the call,
/// but they cannot participate in it until it is unlocked". Only one who is in the call on their own line, not a delegate.</summary>
public sealed record SetDelegatesLocked(Guid CallId, bool Locked) : IRequest<CallDto>;

public sealed class SetDelegatesLockedHandler(BlueChatDbContext db, ICurrentUser currentUser, CallAccess access) : IRequestHandler<SetDelegatesLocked, CallDto>
{
    public async Task<CallDto> Handle(SetDelegatesLocked request, CancellationToken ct)
    {
        var call = await access.RequireAsync(request.CallId, ct);
        if (call.State == CallState.Ended)
        {
            throw AppException.Conflict("call_ended");
        }

        if (!await db.CallParticipants.AnyAsync(p => p.CallId == call.Id && p.UserId == currentUser.UserId && p.Response == CallResponse.Joined
                && p.OnBehalfOf == null, ct))
        {
            throw AppException.Forbidden("call_lock_not_allowed");
        }

        if (call.DelegatesLocked != request.Locked)
        {
            call.DelegatesLocked = request.Locked;
            await db.SaveChangesAsync(ct);
            await access.PublishAsync(call, "call.changed", ct);
        }

        return await access.DtoAsync(call, ct);
    }
}

/// <summary>
/// An interpreter switches direction (T-598; Microsoft Support "Use language interpretation in Microsoft Teams meetings", read 2026-12-15):
/// interpreters "can switch between interpreting one language into the other" by selecting the language they interpret into. Only one of
/// their two languages, in a meeting with interpretation on; everyone hears the change at once.
/// </summary>
public sealed record SetInterpreting(Guid CallId, string Language) : IRequest<CallDto>;

public sealed class SetInterpretingHandler(BlueChatDbContext db, ICurrentUser currentUser, CallAccess access) : IRequestHandler<SetInterpreting, CallDto>
{
    public async Task<CallDto> Handle(SetInterpreting request, CancellationToken ct)
    {
        var call = await access.RequireAsync(request.CallId, ct);
        if (call.State == CallState.Ended)
        {
            throw AppException.Conflict("call_ended");
        }

        var meeting = await db.Meetings.AsNoTracking().FirstOrDefaultAsync(m => m.ConversationId == call.ConversationId, ct);
        var options = meeting is null ? null : BlueChat.Application.Features.Meetings.MeetingOptionsDto.Read(meeting.Options);
        var mine = options is { Interpretation: true } ? options.Interpreters.Where(i => i.UserId == currentUser.UserId).ToList() : [];
        var me = await db.CallParticipants.FirstOrDefaultAsync(p => p.CallId == call.Id && p.UserId == currentUser.UserId && p.Response == CallResponse.Joined, ct);
        if (me is null || mine.Count == 0)
        {
            throw AppException.Forbidden("call_not_interpreter");
        }

        if (!mine.Any(i => i.From == request.Language || i.To == request.Language))
        {
            throw AppException.BadRequest("call_interpreting_language");
        }

        // Back to the language in the options is stored as none, so a later change of the options applies.
        var into = mine.Any(i => i.To == request.Language) ? null : request.Language;
        if (me.InterpretingInto != into)
        {
            me.InterpretingInto = into;
            await db.SaveChangesAsync(ct);
            await access.PublishAsync(call, "call.changed", ct);
        }

        return await access.DtoAsync(call, ct);
    }
}

/// <summary>
/// "Make an interpreter" and "Make an attendee" in the meeting (T-599; Microsoft Support "Use language interpretation in Microsoft Teams
/// meetings", read 2026-12-15): those who run a meeting scheduled with interpretation turn someone in it into an interpreter with their
/// two languages, or back. People from outside the organisation too ("External or guest interpreters" are designated in the meeting);
/// never the organiser or a co-organiser. <c>From</c> null makes them an attendee again.
/// </summary>
public sealed record SetInterpreter(Guid CallId, Guid UserId, string? From, string? To) : IRequest<CallDto>;

public sealed class SetInterpreterHandler(BlueChatDbContext db, ICurrentUser currentUser, CallAccess access) : IRequestHandler<SetInterpreter, CallDto>
{
    public async Task<CallDto> Handle(SetInterpreter request, CancellationToken ct)
    {
        var call = await access.RequireAsync(request.CallId, ct);
        if (call.State == CallState.Ended)
        {
            throw AppException.Conflict("call_ended");
        }

        var meeting = await db.Meetings.FirstOrDefaultAsync(m => m.ConversationId == call.ConversationId, ct);
        if (meeting is null || !BlueChat.Application.Features.Meetings.Organizers.Includes(meeting, currentUser.UserId))
        {
            throw AppException.Forbidden("meeting_organizer_only");
        }

        var options = BlueChat.Application.Features.Meetings.MeetingOptionsDto.Read(meeting.Options);
        // "Only available in meetings scheduled with language interpretation enabled."
        if (!options.Interpretation)
        {
            throw AppException.Conflict("meeting_interpretation_off");
        }

        if (BlueChat.Application.Features.Meetings.Organizers.Includes(meeting, request.UserId))
        {
            throw AppException.BadRequest("meeting_interpreter_not_attendee");
        }

        var target = await db.CallParticipants.FirstOrDefaultAsync(p => p.CallId == call.Id && p.UserId == request.UserId && p.Response == CallResponse.Joined, ct)
            ?? throw AppException.NotFound("call_participant_not_found");

        var others = options.Interpreters.Where(i => i.UserId != request.UserId).ToList();
        var interpreters = request.From is null ? others
            : [.. others, new BlueChat.Application.Features.Meetings.MeetingInterpreter(request.UserId, request.From, request.To ?? "")];
        if (!BlueChat.Application.Features.Meetings.Interpretation.Valid(interpreters))
        {
            throw AppException.BadRequest("meeting_interpreters_invalid");
        }

        meeting.Options = System.Text.Json.JsonSerializer.Serialize(options with { Interpreters = interpreters },
            BlueChat.Application.Features.Meetings.MeetingOptionsDto.Json);
        target.InterpretingInto = null;
        await db.SaveChangesAsync(ct);
        await access.PublishAsync(call, "call.changed", ct);
        return await access.DtoAsync(call, ct);
    }
}

/// <summary>"Call park" (T-535; Microsoft Support "Park a call in Microsoft Teams", read 2026-12-14): "Teams will give you a unique code
/// you can use to retrieve the call"; whoever has it can "enter the park code, and select Pick up"; "If no one picks up a parked call
/// within 5 minutes, it'll ring again" (here: rings the one who parked it). Calls in one-on-one and group chats, by someone in them.</summary>
public sealed record ParkCall(Guid CallId) : IRequest<ParkedCallDto>;

public sealed record ParkedCallDto(string Code);

public sealed record PickUpParkedCall(string Code) : IRequest<CallDto>;

public sealed class PickUpParkedCallValidator : AbstractValidator<PickUpParkedCall>
{
    public PickUpParkedCallValidator() => RuleFor(r => r.Code).NotEmpty().Matches("^[0-9]{6}$").WithErrorCode("call_park_not_found");
}

public sealed class ParkCallHandler(BlueChatDbContext db, ICurrentUser currentUser, CallAccess access, TimeProvider clock) : IRequestHandler<ParkCall, ParkedCallDto>
{
    public static readonly TimeSpan RingAgainAfter = TimeSpan.FromMinutes(5);

    public async Task<ParkedCallDto> Handle(ParkCall request, CancellationToken ct)
    {
        var call = await access.RequireAsync(request.CallId, ct);
        EndToEndRules.Refuse(call);
        if (call.State == CallState.Ended)
        {
            throw AppException.Conflict("call_ended");
        }

        var chat = await db.Conversations.AsNoTracking().Where(c => c.Id == call.ConversationId).Select(c => (ConversationType?)c.Type).FirstOrDefaultAsync(ct);
        if (call.State != CallState.Active || chat is not (ConversationType.OneOnOne or ConversationType.Group)
            || !await db.CallParticipants.AnyAsync(p => p.CallId == call.Id && p.UserId == currentUser.UserId && p.Response == CallResponse.Joined, ct))
        {
            throw AppException.Forbidden("call_park_not_allowed");
        }

        if (call.ParkCode is null)
        {
            for (var attempt = 0; ; attempt++)
            {
                call.ParkCode = System.Security.Cryptography.RandomNumberGenerator.GetString("0123456789", 6);
                call.ParkedBy = currentUser.UserId;
                call.ParkedAt = clock.GetUtcNow();
                try
                {
                    await db.SaveChangesAsync(ct);
                    break;
                }
                catch (DbUpdateException e) when (IdentityResolver.IsUniqueViolation(e) && attempt < 5)
                {
                    // That code parks another call now: draw again.
                }
            }

            await access.PublishAsync(call, "call.changed", ct);
        }
        else if (call.ParkedBy != currentUser.UserId)
        {
            throw AppException.Forbidden("call_park_not_allowed");
        }

        return new ParkedCallDto(call.ParkCode!);
    }
}

public sealed class PickUpParkedCallHandler(BlueChatDbContext db, ICurrentUser currentUser, CallAccess access) : IRequestHandler<PickUpParkedCall, CallDto>
{
    public async Task<CallDto> Handle(PickUpParkedCall request, CancellationToken ct)
    {
        // People of the organisation only: a guest or someone from another organisation has nothing to pick up.
        var call = await db.Calls.FirstOrDefaultAsync(c => c.ParkCode == request.Code && c.State != CallState.Ended, ct);
        if (call is null || !await db.Users.AnyAsync(u => u.Id == currentUser.UserId && !u.IsGuest && u.ExternalTenantId == null, ct))
        {
            throw AppException.NotFound("call_park_not_found");
        }

        call.ParkCode = null;
        call.ParkedBy = null;
        call.ParkedAt = null;
        var participant = await db.CallParticipants.FirstOrDefaultAsync(p => p.CallId == call.Id && p.UserId == currentUser.UserId, ct);
        if (participant is null)
        {
            db.CallParticipants.Add(new CallParticipant { CallId = call.Id, UserId = currentUser.UserId });
        }
        else
        {
            participant.Response = CallResponse.Pending; // a ticket follows and makes it Joined
        }

        await db.SaveChangesAsync(ct);
        await access.PublishAsync(call, "call.changed", ct);
        return await access.DtoAsync(call, ct);
    }
}

public sealed class ParkedCallRinger(CallAccess access, BlueChatDbContext db, BlueChat.Infrastructure.Push.PushOutbox push)
    : BlueChat.Infrastructure.Calls.IParkedCallRinger
{
    public Task RingAgainAsync(Call call, CancellationToken ct) => access.PublishAsync(call, "call.ringing", ct);

    /// <summary>Simultaneous ring after its delay (T-764): the others join the still-ringing call and are rung, once. A call group "In the
    /// order below" (T-765) rings its next member instead; the one rung before stops ringing.</summary>
    public async Task RingDelayedAsync(Guid callId, CancellationToken ct)
    {
        var call = await db.Calls.SingleAsync(c => c.Id == callId, ct);
        if (call.State != CallState.Ringing || call.AlsoRingAt is null)
        {
            return;
        }

        var participants = await db.CallParticipants.Where(p => p.CallId == call.Id).ToListAsync(ct);
        var already = participants.Select(p => p.UserId).ToHashSet();
        var queue = call.AlsoRingUserIds.Where(id => !already.Contains(id)).ToList();
        var now = call.AlsoRingAt.Value;
        if (call.AlsoRingUnanswered)
        {
            // "If unanswered" (T-766): the person called stops ringing; it is a missed call for them.
            foreach (var called in participants.Where(p => p.UserId == call.AlsoRingFor && p.Response == CallResponse.Pending))
            {
                called.Response = CallResponse.Missed;
            }

            call.AlsoRingUnanswered = false;
        }

        if (call.AlsoRingInOrder)
        {
            foreach (var before in participants.Where(p => p.OnBehalfOf == call.AlsoRingFor && p.Response == CallResponse.Pending))
            {
                before.Response = CallResponse.Missed;
            }
        }

        var ring = call.AlsoRingInOrder ? queue.Take(1).ToList() : queue;
        foreach (var target in ring)
        {
            push.Enqueue(call.TenantId, target, PushKind.Call, call.StartedBy, null, null, call.ConversationId);
            db.CallParticipants.Add(new CallParticipant { CallId = call.Id, UserId = target, OnBehalfOf = call.AlsoRingFor });
        }

        call.AlsoRingUserIds = queue.Skip(ring.Count).ToList();
        call.AlsoRingAt = call.AlsoRingUserIds.Count > 0 ? now.AddSeconds(BlueChat.Application.Features.Me.UserSettingsDto.InOrderRingSeconds) : null;
        await db.SaveChangesAsync(ct);
        await access.PublishAsync(call, "call.changed", ct);

        await access.PublishAsync(call, "call.ringing", ct);
    }
}

/// <summary>A delegate calls someone on behalf of a person who made them a delegate (T-539; Microsoft Support "Share a phone line with a
/// delegate in Microsoft Teams", read 2026-12-14: "you can make and receive calls on someone else's behalf"). The call is the delegator's:
/// placed from their one-on-one chat with the person called, as if they called, so their line shows busy and the history is theirs; the
/// delegate is the one in it.</summary>
public sealed record CallOnBehalf(Guid DelegatorId, Guid UserId, bool Video) : IRequest<CallDto>;

public sealed class CallOnBehalfHandler(BlueChatDbContext db, ICurrentUser currentUser, CallAccess access, IServiceScopeFactory scopes,
    BlueChat.Infrastructure.Policies.IPolicyResolver policies) : IRequestHandler<CallOnBehalf, CallDto>
{
    public async Task<CallDto> Handle(CallOnBehalf request, CancellationToken ct)
    {
        var mine = currentUser.UserId.ToString();
        var isDelegate = await db.UserSettings.FromSqlInterpolated($"SELECT * FROM org.user_settings WHERE settings -> 'delegates' ? {mine}")
            .AsNoTracking().AnyAsync(s => s.UserId == request.DelegatorId, ct);
        if (!isDelegate || !await db.Users.AnyAsync(u => u.Id == request.DelegatorId && u.Status == UserStatus.Active, ct))
        {
            throw AppException.NotFound("user_not_found");
        }

        if (request.UserId == currentUser.UserId || request.UserId == request.DelegatorId
            || !await db.Users.AnyAsync(u => u.Id == request.UserId && u.Status == UserStatus.Active && !u.IsGuest && u.ExternalTenantId == null
                && u.BotId == null && u.ApplicationClientId == null, ct))
        {
            throw AppException.NotFound("user_not_found");
        }

        // My own calling policy too: someone who may not call does not call for others.
        if (!(await policies.CallingAsync(currentUser.UserId, ct)).AllowPrivateCalling)
        {
            throw AppException.Forbidden("calling_disabled");
        }

        Guid callId;
        await using (var scope = scopes.CreateAsyncScope())
        {
            if (await scope.ServiceProvider.GetRequiredService<JobIdentity>().ActAsAsync(currentUser.TenantId, request.DelegatorId, ct) != ResolveFailure.None)
            {
                throw AppException.NotFound("user_not_found");
            }

            var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
            var chat = await mediator.Send(new BlueChat.Application.Features.Chat.GetOrCreateDirectConversation(request.UserId), ct);
            // A call already going on there is theirs to share (T-533), not a new one to place.
            if (await scope.ServiceProvider.GetRequiredService<BlueChatDbContext>().Calls.AnyAsync(c => c.ConversationId == chat.Id && c.State != CallState.Ended, ct))
            {
                throw AppException.Conflict("call_in_progress");
            }

            callId = (await mediator.Send(new StartCall(chat.Id, request.Video), ct)).Id;
        }

        var call = await db.Calls.SingleAsync(c => c.Id == callId, ct);
        db.CallParticipants.Add(new CallParticipant { CallId = call.Id, UserId = currentUser.UserId, OnBehalfOf = request.DelegatorId });
        await db.SaveChangesAsync(ct);
        await access.PublishAsync(call, "call.changed", ct);
        return await access.DtoAsync(call, ct);
    }
}

/// <summary>My own hold (T-541), told to the API besides the media node so a delegate sees the call held and can resume it.</summary>
public sealed record SetMyHold(Guid CallId, bool On) : IRequest;

public sealed class SetMyHoldHandler(BlueChatDbContext db, ICurrentUser currentUser, TimeProvider clock, CallAccess access) : IRequestHandler<SetMyHold>
{
    public async Task Handle(SetMyHold request, CancellationToken ct)
    {
        var mine = await db.CallParticipants.FirstOrDefaultAsync(p => p.CallId == request.CallId && p.UserId == currentUser.UserId
            && p.Response == CallResponse.Joined && db.Calls.Any(c => c.Id == p.CallId && c.State != CallState.Ended), ct)
            ?? throw AppException.NotFound("call_not_found");
        var was = mine.HeldAt;
        mine.HeldAt = request.On ? mine.HeldAt ?? clock.GetUtcNow() : null;
        await db.SaveChangesAsync(ct);
        if ((was is null) == request.On)
        {
            // Those held learn whether to hear music on hold (T-638), delegates that the call is held (T-541).
            await access.PublishAsync(await db.Calls.AsNoTracking().FirstAsync(c => c.Id == request.CallId, ct), "call.changed", ct);
        }
    }
}

/// <summary>A delegate resumes a call a delegator put on hold (T-541; Microsoft Support "Share a phone line with a delegate in Microsoft
/// Teams", read 2026-12-14: delegates "can resume" a held shared call, unless it is locked: "Lock active calls to prevent delegates from
/// joining or resuming the call"). The delegate takes the call over: they come in for the delegator, whose own leg ends.</summary>
public sealed record ResumeForDelegator(Guid CallId) : IRequest<CallDto>;

public sealed class ResumeForDelegatorHandler(BlueChatDbContext db, ICurrentUser currentUser, CallAccess access) : IRequestHandler<ResumeForDelegator, CallDto>
{
    public async Task<CallDto> Handle(ResumeForDelegator request, CancellationToken ct)
    {
        var call = await db.Calls.FirstOrDefaultAsync(c => c.Id == request.CallId && c.State != CallState.Ended, ct)
            ?? throw AppException.NotFound("call_not_found");
        var mine = currentUser.UserId.ToString();
        var delegators = await db.UserSettings.FromSqlInterpolated($"SELECT * FROM org.user_settings WHERE settings -> 'delegates' ? {mine}")
            .AsNoTracking().Select(s => s.UserId).ToListAsync(ct);
        var chat = await db.Conversations.AsNoTracking().Where(c => c.Id == call.ConversationId).Select(c => (ConversationType?)c.Type).FirstOrDefaultAsync(ct);
        var held = chat is ConversationType.OneOnOne or ConversationType.Group
            ? await db.CallParticipants.Where(p => p.CallId == call.Id && p.Response == CallResponse.Joined && p.HandedOverTo == null
                && delegators.Contains(p.UserId)).OrderBy(p => p.HeldAt == null).FirstOrDefaultAsync(ct)
            : null;
        // The other way round (T-546): "Any calls made or received by you or on your behalf can be put on hold or resumed by you or your
        // delegates": a delegator resumes the call a delegate holds for them. A lock keeps delegates out, not the delegator.
        if (held is null && chat is ConversationType.OneOnOne or ConversationType.Group
            && await db.CallParticipants.Where(p => p.CallId == call.Id && p.Response == CallResponse.Joined && p.HandedOverTo == null
                && p.OnBehalfOf == currentUser.UserId && p.HeldAt != null).FirstOrDefaultAsync(ct) is { } heldForMe)
        {
            heldForMe.HandedOverTo = currentUser.UserId;
            heldForMe.HeldAt = null;
            var own = await db.CallParticipants.FirstOrDefaultAsync(p => p.CallId == call.Id && p.UserId == currentUser.UserId, ct);
            if (own is null)
            {
                db.CallParticipants.Add(new CallParticipant { CallId = call.Id, UserId = currentUser.UserId });
            }
            else
            {
                own.Response = CallResponse.Pending;
                own.HandedOverTo = null;
            }

            await db.SaveChangesAsync(ct);
            await access.PublishAsync(call, "call.changed", ct);
            return await access.DtoAsync(call, ct);
        }

        if (held is null || !await db.Users.AnyAsync(u => u.Id == held.UserId && u.Status == UserStatus.Active, ct))
        {
            throw AppException.NotFound("call_not_found");
        }

        if (call.DelegatesLocked)
        {
            throw AppException.Forbidden("call_locked");
        }

        // "Delegators can turn off this permission by de-selecting Pick up held calls" (T-545).
        var mineText = currentUser.UserId.ToString();
        if (await db.UserSettings.FromSqlInterpolated($"SELECT * FROM org.user_settings WHERE settings -> 'delegatesWithoutHeldPickUp' ? {mineText}")
            .AsNoTracking().AnyAsync(s => s.UserId == held.UserId, ct))
        {
            throw AppException.Forbidden("call_pick_up_not_allowed");
        }

        if (held.HeldAt is null)
        {
            throw AppException.Conflict("call_not_held");
        }

        held.HandedOverTo = currentUser.UserId;
        held.HeldAt = null;
        var participant = await db.CallParticipants.FirstOrDefaultAsync(p => p.CallId == call.Id && p.UserId == currentUser.UserId, ct);
        if (participant is null)
        {
            db.CallParticipants.Add(new CallParticipant { CallId = call.Id, UserId = currentUser.UserId, OnBehalfOf = held.UserId });
        }
        else if (participant.Response != CallResponse.Joined)
        {
            participant.Response = CallResponse.Pending;
            participant.OnBehalfOf ??= held.UserId;
        }

        await db.SaveChangesAsync(ct);
        await access.PublishAsync(call, "call.changed", ct);
        return await access.DtoAsync(call, ct);
    }
}

/// <summary>Calls a delegate holds for me (T-546), which I can resume: who holds it and who else is in it.</summary>
public sealed record HeldForMeDto(Guid CallId, Guid DelegateId, string DelegateName, IReadOnlyList<CallPersonDto> Others);

public sealed record GetCallsHeldForMe : IRequest<IReadOnlyList<HeldForMeDto>>;

public sealed class GetCallsHeldForMeHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<GetCallsHeldForMe, IReadOnlyList<HeldForMeDto>>
{
    public async Task<IReadOnlyList<HeldForMeDto>> Handle(GetCallsHeldForMe request, CancellationToken ct)
    {
        var held = await db.CallParticipants.AsNoTracking()
            .Where(p => p.OnBehalfOf == currentUser.UserId && p.HeldAt != null && p.HandedOverTo == null && p.Response == CallResponse.Joined
                && db.Calls.Any(c => c.Id == p.CallId && c.State != CallState.Ended))
            .Join(db.Users.AsNoTracking(), p => p.UserId, u => u.Id, (p, u) => new { p.CallId, p.UserId, u.DisplayName }).ToListAsync(ct);
        var ids = held.Select(h => h.CallId).ToList();
        var others = await db.CallParticipants.AsNoTracking()
            .Where(p => ids.Contains(p.CallId) && p.Response == CallResponse.Joined && p.HandedOverTo == null && p.OnBehalfOf == null && p.UserId != currentUser.UserId)
            .Join(db.Users.AsNoTracking(), p => p.UserId, u => u.Id, (p, u) => new { p.CallId, u.Id, u.DisplayName }).ToListAsync(ct);
        return held.Select(h => new HeldForMeDto(h.CallId, h.UserId, h.DisplayName,
            others.Where(o => o.CallId == h.CallId).Select(o => new CallPersonDto(o.Id, o.DisplayName)).ToList())).ToList();
    }
}

/// <summary>
/// "Edit display name" (T-664; Microsoft Tech Community "Edit your display name in Teams meetings", updated 2025-03-19, read 2026-12-15): in a meeting whose organiser turned on "Let people edit their display name", someone in it
/// enters "the display name you want everyone to see"; "Name changes will remain in place for the duration of the meeting only and do not get
/// applied to participants' original name on their People card", and "Permanent meeting artifacts, such as the attendance report and
/// transcriptions, will not reflect name changes". Empty goes back to their own name. The media node shows the new name at once.
/// </summary>
public sealed record SetMeetingName(Guid CallId, string? Name) : IRequest<CallDto>;

public sealed class SetMeetingNameHandler(BlueChatDbContext db, ICurrentUser currentUser, CallAccess access, MediaNodes nodes,
    BlueChat.Infrastructure.Policies.IPolicyResolver policies) : IRequestHandler<SetMeetingName, CallDto>
{
    /// <summary>As long as a display name may be.</summary>
    public const int MaxName = 100;

    public async Task<CallDto> Handle(SetMeetingName request, CancellationToken ct)
    {
        var call = await access.RequireAsync(request.CallId, ct);
        if (call.State == CallState.Ended)
        {
            throw AppException.Conflict("call_ended");
        }

        var meeting = await db.Meetings.AsNoTracking().FirstOrDefaultAsync(m => m.ConversationId == call.ConversationId, ct);
        if (meeting is null || !BlueChat.Application.Features.Meetings.MeetingOptionsDto.Read(meeting.Options).LetPeopleEditName
            || !(await policies.MeetingAsync(meeting.OrganizerId, ct)).ParticipantNameChange)
        {
            throw AppException.Forbidden("call_rename_off");
        }

        var me = await db.CallParticipants.FirstOrDefaultAsync(p => p.CallId == call.Id && p.UserId == currentUser.UserId && p.Response == CallResponse.Joined, ct)
            ?? throw AppException.Forbidden("call_rename_off");
        var name = request.Name?.Trim() is { Length: > 0 } given ? given : null;
        if (name is { Length: > MaxName } || (name is not null && name.Any(char.IsControl)))
        {
            throw AppException.BadRequest("call_name_invalid");
        }

        var own = await db.Users.AsNoTracking().Where(u => u.Id == currentUser.UserId).Select(u => u.DisplayName).FirstAsync(ct);
        if (name == own)
        {
            name = null;
        }

        if (me.MeetingName != name)
        {
            me.MeetingName = name;
            await db.SaveChangesAsync(ct);
            await nodes.SendToCallAsync(call.NodeId, new NodeCommand(call.Id, NodeAction.Rename, currentUser.UserId.ToString("N"), Name: name ?? own));
            await access.PublishAsync(call, "call.changed", ct);
        }

        return await access.DtoAsync(call, ct);
    }
}

