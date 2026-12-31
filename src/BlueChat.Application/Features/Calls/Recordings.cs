using System.Text.Json;
using BlueChat.Application.Features.Meetings;
using BlueChat.Domain;
using BlueChat.Infrastructure.Calls;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Media;
using BlueChat.Media.Recording;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Calls;

/// <summary>A recording as the call's people see it (T-174): its state and, once ready, its manifest for the player (T-175).</summary>
public sealed record RecordingDto(Guid Id, Guid CallId, Guid ConversationId, Guid StartedBy, RecordingStatus Status, DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt, long DurationMs, JsonElement Manifest, DateTimeOffset? ExpiresAt = null, string? Label = null, bool Downloadable = true,
    // Whether I may change when it expires (T-871): whoever recorded it, and a meeting's organisers.
    bool ManagesExpiry = false, DateTimeOffset? TrashedAt = null, bool AudioOnly = false);

/// <summary>Starts or stops recording a call (spec §6.7): everyone in it sees the "being recorded" banner meanwhile.</summary>
/// <summary>Starts or stops a call's recording. <paramref name="Continuing"/>: the server carries on a recording that reached its length limit
/// (T-662), as its starter even if they left; the policies still apply.</summary>
/// <remarks><paramref name="AudioOnly"/>: "Choose what to record" (T-885; Microsoft Support "Start, stop, and find meeting recordings in Microsoft
/// Teams", read 2026-12-21: "Specify your spoken language and what you want to record."; "Audio only").</remarks>
public sealed record SetRecording(Guid CallId, bool On, bool Continuing = false, bool AudioOnly = false) : IRequest<CallDto>;

public sealed record GetRecording(Guid RecordingId) : IRequest<RecordingDto>;

/// <summary>Where one file of a ready recording is, for someone allowed to watch it (a name the manifest lists, nothing else).</summary>
/// <summary>One file of a recording; <paramref name="Download"/>: to save, refused where the reader may only watch (T-669).</summary>
public sealed record GetRecordingFile(Guid RecordingId, string File, bool Download = false) : IRequest<RecordingFileDto>;

public sealed record RecordingFileDto(string Bucket, string Key);

public sealed class SetRecordingHandler(BlueChatDbContext db, ICurrentUser currentUser, CallAccess access, MeetingRooms rooms, MediaNodes nodes,
    Recorders recorders, CallTicketKeys keys, BlueChat.Infrastructure.Policies.IPolicyResolver policies, TimeProvider clock)
    : IRequestHandler<SetRecording, CallDto>
{
    public async Task<CallDto> Handle(SetRecording request, CancellationToken ct)
    {
        var call = await access.RequireAsync(request.CallId, ct);
        if (call.State == CallState.Ended)
        {
            throw AppException.Conflict("call_ended");
        }

        if (request.On)
        {
            EndToEndRules.Refuse(call);
        }

        // Who may record: in a meeting as its options say — those who run it and its presenters by default, only those who run it, or
        // nobody (T-371); those who run it may always stop a recording. In a call anyone in it.
        var me = await db.CallParticipants.AsNoTracking().FirstOrDefaultAsync(p => p.CallId == call.Id && p.UserId == currentUser.UserId, ct);
        var meeting = await rooms.ForChatAsync(call.ConversationId, ct);
        var whoRecords = meeting is null ? MeetingRecorders.OrganizersAndPresenters : MeetingOptionsDto.Read(meeting.Options).Recorders;
        // "The value of -WhoCanRecordAndTranscribeDefaultOption is enforced" when organisers may not change it (T-625).
        if (meeting is not null && await policies.MeetingAsync(meeting.OrganizerId, ct) is { WhoCanRecordAndTranscribeAllowOverride: false } fixedBy)
        {
            whoRecords = MeetingOptionsDto.RecordersOf(fixedBy);
        }

        var runs = meeting is not null && Organizers.Includes(meeting, currentUser.UserId);
        var presenter = me is { Response: CallResponse.Joined, Role: CallRole.Presenter };
        var allowed = meeting is null
            ? me is { Response: CallResponse.Joined }
            : !request.On ? runs || (presenter && whoRecords == MeetingRecorders.OrganizersAndPresenters)
            : whoRecords switch
            {
                MeetingRecorders.NoOne => false,
                MeetingRecorders.Organizers => runs,
                _ => runs || presenter,
            };
        // Guests and people of another organisation neither start nor stop a recording (T-726; Microsoft Support "Start, stop, and find meeting
        // recordings in Microsoft Teams", read 2026-12-16: "Guests can't record meetings."; another organisation, guest or anonymous: "No").
        if (allowed && (me?.GuestName is not null
            || await db.Users.AsNoTracking().AnyAsync(u => u.Id == currentUser.UserId && (u.IsGuest || u.ExternalTenantId != null), ct)))
        {
            allowed = false;
        }

        // "View-only participants can't start recording or transcription for any meetings that require explicit consent." (T-768)
        if (request.On && me?.RecordingConsent == false && meeting is not null
            && (await policies.MeetingAsync(meeting.OrganizerId, ct)).ExplicitRecordingConsent == BlueChat.Infrastructure.Policies.RecordingConsentMode.Enabled)
        {
            allowed = false;
        }

        if (!allowed && !(request.Continuing && request.On))
        {
            throw AppException.Forbidden("recording_forbidden");
        }

        var active = await db.Recordings.FirstOrDefaultAsync(r => r.CallId == call.Id && (r.Status == RecordingStatus.Recording || r.Status == RecordingStatus.Stopping), ct);
        if (request.On && active is null)
        {
            // Meeting policy (docs/00 D46): the one who starts it and the meeting's organiser must both be allowed to record;
            // the starter's policy sets how long the recording lives.
            var mine = await policies.MeetingAsync(currentUser.UserId, ct);
            var expiryDays = mine.NewMeetingRecordingExpirationDays;
            // One-on-one calls follow the starter's calling policy instead (T-637).
            if (meeting is null && await db.Conversations.AsNoTracking().AnyAsync(c => c.Id == call.ConversationId && c.Type == ConversationType.OneOnOne, ct))
            {
                var calling = await policies.CallingAsync(currentUser.UserId, ct);
                if (!calling.AllowCloudRecordingForCalls)
                {
                    throw AppException.Forbidden("recording_disabled");
                }

                expiryDays = calling.CallRecordingExpirationDays;
            }
            else if (!mine.AllowCloudRecording
                || (meeting is not null && meeting.OrganizerId != currentUser.UserId && !(await policies.MeetingAsync(meeting.OrganizerId, ct)).AllowCloudRecording))
            {
                throw AppException.Forbidden("recording_disabled");
            }

            // Webinars and town halls: the organiser's events policy too (docs/00 D63).
            if (meeting?.Type is MeetingType.Webinar or MeetingType.TownHall && await policies.EventsAsync(meeting.OrganizerId, ct) is var events
                && !(meeting.Type == MeetingType.Webinar ? events.RecordingForWebinar : events.RecordingForTownhall))
            {
                throw AppException.Forbidden("recording_disabled");
            }

            var node = await nodes.FindAsync(call.NodeId) ?? throw new AppException(503, "media_unavailable");
            var recorder = await recorders.PickAsync() ?? throw new AppException(503, "recorder_unavailable");
            var recording = new Recording
            {
                CallId = call.Id, ConversationId = call.ConversationId, StartedBy = currentUser.UserId, RecorderId = recorder.Id, AudioOnly = request.AudioOnly,
                ExpiresAt = expiryDays < 0 ? null : clock.GetUtcNow().AddDays(Math.Clamp(expiryDays, 1, 99_999)),
            };
            // The recording inherits the meeting's sensitivity label as it is now (T-612).
            if (meeting is not null && MeetingOptionsDto.Read(meeting.Options).LabelId is { } labelId)
            {
                recording.Label = await db.MeetingLabels.Where(l => l.Id == labelId).Select(l => l.Name).FirstOrDefaultAsync(ct);
            }

            db.Recordings.Add(recording);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException error) when (IdentityResolver.IsUniqueViolation(error))
            {
                db.ChangeTracker.Clear(); // two people pressed Record at once: one recording
                return await access.DtoAsync(call, ct);
            }

            // The recorder's own ticket: the Record right only, for this call on this node (docs/00 D41).
            var now = clock.GetUtcNow();
            var ticket = await keys.SignAsync(new CallTicketClaims(call.Id, currentUser.TenantId, recording.Id, "Recorder", CallPermissions.Record, node.Id,
                now.ToUnixTimeSeconds(), now.Add(CallTicket.Lifetime).ToUnixTimeSeconds(), Guid.NewGuid().ToString("N")));
            await recorders.SendAsync(recorder.Id, new RecorderCommand(RecorderProtocol.Version, RecorderAction.Start, recording.Id, currentUser.TenantId, call.Id,
                node.RecordUrl, ticket, recording.AudioOnly));
            if (meeting is not null && (await policies.MeetingAsync(meeting.OrganizerId, ct)).ExplicitRecordingConsent == BlueChat.Infrastructure.Policies.RecordingConsentMode.Enabled)
            {
                await ConsentAsync(call, meeting, true, ct);
            }
        }
        else if (!request.On && active is { Status: RecordingStatus.Recording })
        {
            active.Status = RecordingStatus.Stopping;
            active.EndedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
            await recorders.SendAsync(active.RecorderId, new RecorderCommand(RecorderProtocol.Version, RecorderAction.Stop, active.Id, active.TenantId, call.Id));
            if (call.ConsentRequired && meeting is not null)
            {
                await ConsentAsync(call, meeting, false, ct);
            }
        }

        // Everyone in the call sees the banner come or go.
        await access.PublishAsync(call, "call.changed", ct);
        return await access.DtoAsync(call, ct);
    }

    /// <summary>Explicit recording consent (T-768; Microsoft Learn "Manage participant agreement for recording and transcription", updated
    /// 2026-05-11): once recording starts "all other participants are muted, with their cameras and content-share off"; "The user who
    /// initiates recording or transcription is considered to have given consent and remains unmuted." Stopped, everyone has them back.</summary>
    private async Task ConsentAsync(Call call, Meeting meeting, bool recorded, CancellationToken ct)
    {
        var tracked = await db.Calls.SingleAsync(c => c.Id == call.Id, ct);
        tracked.ConsentRequired = recorded;
        call.ConsentRequired = recorded;
        var participants = await db.CallParticipants.Where(p => p.CallId == call.Id && p.Response == CallResponse.Joined).ToListAsync(ct);
        foreach (var participant in participants)
        {
            if (recorded && participant.UserId == currentUser.UserId)
            {
                participant.RecordingConsent = true;
            }

            participant.ConsentNeeded = recorded && participant.RecordingConsent != true;
        }

        await db.SaveChangesAsync(ct);
        var options = MeetingOptionsDto.Read(meeting.Options);
        foreach (var participant in participants)
        {
            await rooms.SendPermissionsAsync(call, participant, options);
        }
    }
}

/// <summary>"they're asked to respond 'Yes' or 'No' to consent to be included in the meeting recording and transcription" (T-768): Yes gives
/// back the mic, camera and sharing; "If a participant responds 'No' to the question, they have a view-only meeting experience."</summary>
public sealed record SetRecordingConsent(Guid CallId, bool Consent) : IRequest<CallDto>;

public sealed class SetRecordingConsentHandler(BlueChatDbContext db, ICurrentUser currentUser, CallAccess access, MeetingRooms rooms)
    : IRequestHandler<SetRecordingConsent, CallDto>
{
    public async Task<CallDto> Handle(SetRecordingConsent request, CancellationToken ct)
    {
        var call = await access.RequireAsync(request.CallId, ct);
        var me = await db.CallParticipants.FirstOrDefaultAsync(p => p.CallId == call.Id && p.UserId == currentUser.UserId && p.Response == CallResponse.Joined, ct)
            ?? throw AppException.NotFound("call_not_found");
        var meeting = await rooms.ForChatAsync(call.ConversationId, ct);
        if (!call.ConsentRequired || meeting is null)
        {
            throw AppException.Conflict("recording_consent_not_needed");
        }

        me.RecordingConsent = request.Consent;
        me.ConsentNeeded = !request.Consent;
        await db.SaveChangesAsync(ct);
        await rooms.SendPermissionsAsync(call, me, MeetingOptionsDto.Read(meeting.Options));
        await access.PublishAsync(call, "call.changed", ct);
        return await access.DtoAsync(call, ct);
    }
}

public sealed class GetRecordingFileHandler(IMediator mediator, BlueChat.Infrastructure.Configuration.BcSettings settings)
    : IRequestHandler<GetRecordingFile, RecordingFileDto>
{
    public async Task<RecordingFileDto> Handle(GetRecordingFile request, CancellationToken ct)
    {
        var recording = await mediator.Send(new GetRecording(request.RecordingId), ct);
        var listed = recording.Status == RecordingStatus.Ready && recording.Manifest.TryGetProperty("streams", out var streams)
            && streams.EnumerateArray().Any(s => s.TryGetProperty("file", out var file) && file.GetString() == request.File);
        if (!listed)
        {
            throw AppException.NotFound("recording_not_found");
        }

        if (request.Download && !recording.Downloadable)
        {
            throw AppException.Forbidden("recording_download_blocked");
        }

        var tenant = await mediator.Send(new RecordingTenant(request.RecordingId), ct);
        return new RecordingFileDto(settings.RecordingsBucket, RecorderProtocol.ObjectKey(tenant, request.RecordingId, request.File));
    }
}

/// <summary>A chat's ready recordings, oldest first, for one of its people (a meeting's organiser reading through an application).</summary>
public sealed record GetChatRecordings(Guid ConversationId) : IRequest<IReadOnlyList<RecordingDto>>;

public sealed class GetChatRecordingsHandler(BlueChatDbContext db, IMediator mediator) : IRequestHandler<GetChatRecordings, IReadOnlyList<RecordingDto>>
{
    public async Task<IReadOnlyList<RecordingDto>> Handle(GetChatRecordings request, CancellationToken ct)
    {
        var ids = await db.Recordings.AsNoTracking().Where(r => r.ConversationId == request.ConversationId && r.Status == RecordingStatus.Ready)
            .OrderBy(r => r.CreatedAt).Select(r => r.Id).ToListAsync(ct);
        var list = new List<RecordingDto>();
        foreach (var id in ids)
        {
            // Each through GetRecording: the same right to watch it; those kept from them by the meeting's options are left out (T-372).
            try
            {
                list.Add(await mediator.Send(new GetRecording(id), ct));
            }
            catch (AppException error) when (error.Code is "recording_access_forbidden" or "recording_guest_not_shared")
            {
                return [];
            }
        }

        return list;
    }
}

/// <summary>
/// The ready recordings of a call outside any meeting that this person started (Graph adhocCall recordings, learn.microsoft.com/graph/api/
/// adhoccall-list-recordings, read 2026-12-13: <c>GET /users/{userId}/adhocCalls/{callId}/recordings</c>; the address the change
/// notification of such a recording names, docs/00 D90). The person reads them as one of the call's people.
/// </summary>
public sealed record GetAdhocCallRecordings(Guid CallId, Guid StartedBy) : IRequest<IReadOnlyList<RecordingDto>>;

public sealed class GetAdhocCallRecordingsHandler(BlueChatDbContext db, IMediator mediator) : IRequestHandler<GetAdhocCallRecordings, IReadOnlyList<RecordingDto>>
{
    public async Task<IReadOnlyList<RecordingDto>> Handle(GetAdhocCallRecordings request, CancellationToken ct)
    {
        var ids = await (from r in db.Recordings.AsNoTracking()
                         where r.CallId == request.CallId && r.StartedBy == request.StartedBy && r.Status == RecordingStatus.Ready
                               && !db.Meetings.Any(m => m.ConversationId == r.ConversationId)
                         orderby r.CreatedAt
                         select r.Id).ToListAsync(ct);
        var list = new List<RecordingDto>();
        foreach (var id in ids)
        {
            list.Add(await mediator.Send(new GetRecording(id), ct));
        }

        return list;
    }
}

/// <summary>The tenant a recording belongs to (its files live under it).</summary>
public sealed record RecordingTenant(Guid RecordingId) : IRequest<Guid>;

public sealed class RecordingTenantHandler(BlueChatDbContext db) : IRequestHandler<RecordingTenant, Guid>
{
    public async Task<Guid> Handle(RecordingTenant request, CancellationToken ct) =>
        await db.Recordings.AsNoTracking().Where(r => r.Id == request.RecordingId).Select(r => r.TenantId).SingleAsync(ct);
}

public sealed class GetRecordingHandler(BlueChatDbContext db, CallAccess access, MeetingRooms rooms, ICurrentUser currentUser,
    BlueChat.Infrastructure.Policies.IPolicyResolver policies)
    : IRequestHandler<GetRecording, RecordingDto>
{
    /// <summary>The recording's chat is a channel post's thread and I read that channel (T-890).</summary>
    private async Task<bool> ChannelReadsAsync(Guid conversationId, CancellationToken ct)
    {
        var channelId = await db.Conversations.AsNoTracking().Where(c => c.Id == conversationId).Select(c => c.ChannelId).FirstOrDefaultAsync(ct);
        return channelId is { } id && await ChannelReaders.Readable(db, currentUser.UserId).AnyAsync(c => c.Id == id, ct);
    }

    public async Task<RecordingDto> Handle(GetRecording request, CancellationToken ct)
    {
        var recording = await db.Recordings.AsNoTracking().FirstOrDefaultAsync(r => r.Id == request.RecordingId, ct)
            ?? throw AppException.NotFound("recording_not_found");
        // Shared with me directly (T-883): watched without being in the call's chat.
        var shared = await db.RecordingShares.AnyAsync(s => s.RecordingId == recording.Id && s.UserId == currentUser.UserId, ct);
        // The call's chat members watch it (spec §6.7 "quyền xem theo thành viên cuộc họp"). A channel meeting's: everyone who reads the
        // channel (T-890; Microsoft Support "Start, stop, and find meeting recordings in Microsoft Teams", read 2026-12-21: who can view a
        // channel meeting's recording, "Team"; "Play, share, and download …": "Everyone who is a part of the channel will have permission
        // to edit and view the recording.").
        var meeting = await rooms.ForChatAsync(recording.ConversationId, ct);
        // A town hall's published recording (T-1044) is open to the organisation as the event was.
        shared = shared || await TownHallRecordings.WatchesAsync(db, meeting, recording, currentUser.UserId, ct);
        if (!shared && !await ChannelReadsAsync(recording.ConversationId, ct))
        {
            await access.RequireAsync(recording.CallId, ct);
        }

        // A meeting's options may keep its recordings to the organisers or to specific people (T-372).
        if (!shared && meeting is not null && !Organizers.WatchesRecordings(meeting, currentUser.UserId))
        {
            throw AppException.Forbidden("recording_access_forbidden");
        }

        var manages = RecordingExpiryRules.Manages(recording, meeting, currentUser.UserId);
        // Guests and people of another organisation watch only what is shared with them (T-888; Microsoft Support "Play, share, and
        // download meeting recordings in Microsoft Teams", read 2026-12-21: "Guests and external attendees can only view a recording if
        // they're sent a direct link to the recording."; "Start, stop, and find meeting recordings": "only if it's explicitly shared with them").
        if (!shared && !manages
            && await db.Users.AsNoTracking().AnyAsync(u => u.Id == currentUser.UserId && (u.IsGuest || u.ExternalTenantId != null), ct))
        {
            throw AppException.Forbidden("recording_guest_not_shared");
        }

        // In the recycle bin (T-884): those who manage it see it there, to restore it; for everyone else it is deleted.
        var status = recording.Status == RecordingStatus.Trashed && !manages ? RecordingStatus.Deleted : recording.Status;
        // Gone for good: a legal hold may still keep its files (BUG-355), which is not for its people to see.
        var gone = status == RecordingStatus.Deleted || recording is { Status: RecordingStatus.Expired, TrashedAt: null };
        using var manifest = JsonDocument.Parse(gone ? "{}" : recording.Manifest);
        return new RecordingDto(recording.Id, recording.CallId, recording.ConversationId, recording.StartedBy, status, recording.CreatedAt,
            recording.EndedAt, recording.DurationMs, manifest.RootElement.Clone(), recording.ExpiresAt, recording.Label,
            await DownloadableAsync(meeting, ct), manages, recording.TrashedAt, recording.AudioOnly);
    }

    /// <summary>A channel meeting's recording whose organiser's policy blocks downloads (T-669): only the channel's owners — the team's owners,
    /// and a private channel's own — save it; its members watch it.</summary>
    private async Task<bool> DownloadableAsync(Meeting? meeting, CancellationToken ct)
    {
        if (meeting?.ChannelId is not { } channelId
            || (await policies.MeetingAsync(meeting.OrganizerId, ct)).ChannelRecordingDownload == BlueChat.Infrastructure.Policies.RecordingDownload.Allow)
        {
            return true;
        }

        var teamId = await db.Channels.AsNoTracking().Where(c => c.Id == channelId).Select(c => (Guid?)c.TeamId).FirstOrDefaultAsync(ct);
        return await db.TeamMembers.AnyAsync(m => m.TeamId == teamId && m.UserId == currentUser.UserId && m.Role == TeamMemberRole.Owner, ct)
            || await BlueChat.Application.Features.Teams.PrivateChannels.RoleAsync(db, channelId, currentUser.UserId, ct) == ChannelMemberRole.Owner;
    }
}

/// <summary>A new recording after one reached its length limit (T-662), under the same rules as pressing Record; refused, the call stays unrecorded.</summary>
public sealed class RecordingContinuation(BlueChatDbContext db, IMediator mediator, Microsoft.Extensions.Logging.ILogger<RecordingContinuation> logger)
    : IRecordingContinuation
{
    public async Task<bool> ContinueAsync(Guid callId, CancellationToken ct)
    {
        if (!await db.Calls.AnyAsync(c => c.Id == callId && c.State != CallState.Ended, ct))
        {
            return true;
        }

        try
        {
            // The next part is recorded as the last one was (T-885).
            var audioOnly = await db.Recordings.AsNoTracking().Where(r => r.CallId == callId).OrderByDescending(r => r.CreatedAt)
                .Select(r => r.AudioOnly).FirstOrDefaultAsync(ct);
            await mediator.Send(new SetRecording(callId, true, Continuing: true, AudioOnly: audioOnly), ct);
            return true;
        }
        catch (AppException error)
        {
            Microsoft.Extensions.Logging.LoggerExtensions.LogInformation(logger, "The recording of call {Call} did not continue: {Code}", callId, error.Code);
            return error.Code is not ("recorder_unavailable" or "media_unavailable");
        }
    }
}

/// <summary>
/// Changing when a recording expires (T-871; Microsoft Support "Recap and manage past events in the Microsoft Teams Events app", read
/// 2026-12-21: "Recordings will expire after a certain length of time specified by admin policies unless you extend them"; a length of time
/// to extend by, "Select a date", "Remove expiration"). Whoever recorded it and the meeting's organisers; a ready recording only; a new date
/// at least a day ahead.
/// </summary>
public static class RecordingExpiryRules
{
    public const int MaxDays = 99_999;

    public static bool Manages(Recording recording, Meeting? meeting, Guid userId) =>
        recording.StartedBy == userId || (meeting is not null && Organizers.Includes(meeting, userId));
}

/// <summary><paramref name="ExpiresAt"/> null: "Remove expiration".</summary>
public sealed record SetRecordingExpiry(Guid RecordingId, DateTimeOffset? ExpiresAt) : IRequest<RecordingDto>;

public sealed class SetRecordingExpiryHandler(BlueChatDbContext db, IMediator mediator, MeetingRooms rooms, ICurrentUser currentUser, TimeProvider clock)
    : IRequestHandler<SetRecordingExpiry, RecordingDto>
{
    public async Task<RecordingDto> Handle(SetRecordingExpiry request, CancellationToken ct)
    {
        // Seeing it first: the same checks as watching it.
        await mediator.Send(new GetRecording(request.RecordingId), ct);
        var recording = await db.Recordings.FirstAsync(r => r.Id == request.RecordingId, ct);
        if (!RecordingExpiryRules.Manages(recording, await rooms.ForChatAsync(recording.ConversationId, ct), currentUser.UserId))
        {
            throw AppException.Forbidden("recording_expiry_forbidden");
        }

        if (recording.Status != RecordingStatus.Ready)
        {
            throw AppException.Conflict("recording_not_ready");
        }

        var now = clock.GetUtcNow();
        if (request.ExpiresAt is { } at && (at < now.AddHours(23) || at > now.AddDays(RecordingExpiryRules.MaxDays)))
        {
            throw AppException.BadRequest("recording_expiry_invalid");
        }

        recording.ExpiresAt = request.ExpiresAt?.ToUniversalTime();
        await db.SaveChangesAsync(ct);
        return await mediator.Send(new GetRecording(request.RecordingId), ct);
    }
}

/// <summary>
/// Share a recording with people (T-883; Microsoft Support "Play, share, and download meeting recordings in Microsoft Teams", read
/// 2026-12-21: "If you organized the meeting, you can share the recording with people who weren't invited to the meeting"; "Guests and
/// external attendees can only view a recording if they're sent a direct link to the recording."): whoever manages the recording (who
/// recorded it, the meeting's organisers) gives people of the organisation, guests included, the recording itself (not the chat or the
/// meeting). Each new person is told in their activity, which opens it. Returns how many were new.
/// </summary>
public sealed record ShareRecording(Guid RecordingId, IReadOnlyList<Guid> UserIds) : IRequest<int>;

public sealed class ShareRecordingValidator : AbstractValidator<ShareRecording>
{
    public const int MaxPerShare = 50;
    public const int MaxShares = 500;

    public ShareRecordingValidator() =>
        RuleFor(x => x.UserIds).NotEmpty().Must(ids => ids.Count <= MaxPerShare && ids.All(id => id != Guid.Empty));
}

public sealed class ShareRecordingHandler(BlueChatDbContext db, IMediator mediator, MeetingRooms rooms, ICurrentUser currentUser,
    BlueChat.Infrastructure.Activity.ActivityFeed activity) : IRequestHandler<ShareRecording, int>
{
    public async Task<int> Handle(ShareRecording request, CancellationToken ct)
    {
        await mediator.Send(new GetRecording(request.RecordingId), ct);
        var recording = await db.Recordings.AsNoTracking().FirstAsync(r => r.Id == request.RecordingId, ct);
        var meeting = await rooms.ForChatAsync(recording.ConversationId, ct);
        if (!RecordingExpiryRules.Manages(recording, meeting, currentUser.UserId))
        {
            throw AppException.Forbidden("recording_share_forbidden");
        }

        if (recording.Status != RecordingStatus.Ready)
        {
            throw AppException.Conflict("recording_not_ready");
        }

        var ids = request.UserIds.Distinct().ToList();
        if (await db.Users.AsNoTracking().CountAsync(u => ids.Contains(u.Id), ct) != ids.Count)
        {
            throw AppException.BadRequest("recording_share_people_invalid");
        }

        var already = await db.RecordingShares.Where(s => s.RecordingId == recording.Id && ids.Contains(s.UserId)).Select(s => s.UserId).ToListAsync(ct);
        var added = ids.Except(already).ToList();
        if (await db.RecordingShares.CountAsync(s => s.RecordingId == recording.Id, ct) + added.Count > ShareRecordingValidator.MaxShares)
        {
            throw AppException.Conflict("recording_shares_full");
        }

        var title = meeting?.Title ?? await db.Conversations.AsNoTracking().Where(c => c.Id == recording.ConversationId).Select(c => c.Title).FirstOrDefaultAsync(ct);
        foreach (var userId in added)
        {
            db.RecordingShares.Add(new RecordingShare { RecordingId = recording.Id, UserId = userId, SharedBy = currentUser.UserId });
            activity.RecordingShared(userId, recording.Id, title);
        }

        await db.SaveChangesAsync(ct);
        return added.Count;
    }
}

/// <summary>
/// Who a recording is shared with, and taking that back (T-921; Microsoft Support "Manage sharing and permissions in OneDrive and SharePoint",
/// read 2026-12-22: "The sharing dialog shows people and groups with access"; "Select X next to their name"; "Use Remove access to stop
/// sharing the item with everyone except its owners"; removing "doesn't remove access granted through other sources"): for whoever manages the
/// recording. Someone in the chat or invited to the meeting still watches it as before.
/// </summary>
public sealed record GetRecordingShares(Guid RecordingId) : IRequest<IReadOnlyList<RecordingShareDto>>;

public sealed record RecordingShareDto(Guid UserId, string DisplayName);

/// <param name="UserId">Whose access ends; null for everyone's.</param>
public sealed record StopSharingRecording(Guid RecordingId, Guid? UserId) : IRequest<IReadOnlyList<RecordingShareDto>>;

public sealed class RecordingSharesHandler(BlueChatDbContext db, IMediator mediator, MeetingRooms rooms, ICurrentUser currentUser, TimeProvider clock)
    : IRequestHandler<GetRecordingShares, IReadOnlyList<RecordingShareDto>>, IRequestHandler<StopSharingRecording, IReadOnlyList<RecordingShareDto>>
{
    public async Task<IReadOnlyList<RecordingShareDto>> Handle(GetRecordingShares request, CancellationToken ct)
    {
        await RequireManagerAsync(request.RecordingId, ct);
        return await ListAsync(request.RecordingId, ct);
    }

    public async Task<IReadOnlyList<RecordingShareDto>> Handle(StopSharingRecording request, CancellationToken ct)
    {
        await RequireManagerAsync(request.RecordingId, ct);
        var now = clock.GetUtcNow();
        // Taken back already is what was asked for: no error.
        await db.RecordingShares.Where(s => s.RecordingId == request.RecordingId && (request.UserId == null || s.UserId == request.UserId))
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.DeletedAt, now), ct);
        return await ListAsync(request.RecordingId, ct);
    }

    private async Task RequireManagerAsync(Guid recordingId, CancellationToken ct)
    {
        await mediator.Send(new GetRecording(recordingId), ct);
        var recording = await db.Recordings.AsNoTracking().FirstAsync(r => r.Id == recordingId, ct);
        if (!RecordingExpiryRules.Manages(recording, await rooms.ForChatAsync(recording.ConversationId, ct), currentUser.UserId))
        {
            throw AppException.Forbidden("recording_share_forbidden");
        }
    }

    private async Task<IReadOnlyList<RecordingShareDto>> ListAsync(Guid recordingId, CancellationToken ct) =>
        await (from share in db.RecordingShares.AsNoTracking()
               join person in db.Users.AsNoTracking() on share.UserId equals person.Id
               where share.RecordingId == recordingId
               orderby person.DisplayName, person.Id
               select new RecordingShareDto(person.Id, person.DisplayName)).ToListAsync(ct);
}

/// <summary>
/// Delete one recording (T-884; Microsoft Support "Delete a meeting recording in Microsoft Teams", read 2026-12-21: "In Teams, the meeting
/// organizer and co-organizers can delete the meeting recording."; "If you delete a meeting recording, you can restore it in OneDrive."):
/// whoever manages it (the meeting's organisers; for a call outside a meeting, who recorded it) moves it to the recycle bin. It plays for
/// no one there and can be restored for <see cref="RecordingExpiry.TrashDays"/> days.
/// </summary>
public sealed record DeleteRecording(Guid RecordingId) : IRequest<RecordingDto>;

/// <summary>Out of the recycle bin again (T-884): "select the recording … Select Restore."</summary>
public sealed record RestoreRecording(Guid RecordingId) : IRequest<RecordingDto>;

public sealed class RecordingBinHandler(BlueChatDbContext db, IMediator mediator, MeetingRooms rooms, ICurrentUser currentUser, TimeProvider clock)
    : IRequestHandler<DeleteRecording, RecordingDto>, IRequestHandler<RestoreRecording, RecordingDto>
{
    public Task<RecordingDto> Handle(DeleteRecording request, CancellationToken ct) => MoveAsync(request.RecordingId, toBin: true, ct);

    public Task<RecordingDto> Handle(RestoreRecording request, CancellationToken ct) => MoveAsync(request.RecordingId, toBin: false, ct);

    private async Task<RecordingDto> MoveAsync(Guid recordingId, bool toBin, CancellationToken ct)
    {
        await mediator.Send(new GetRecording(recordingId), ct);
        var recording = await db.Recordings.FirstAsync(r => r.Id == recordingId, ct);
        if (!RecordingExpiryRules.Manages(recording, await rooms.ForChatAsync(recording.ConversationId, ct), currentUser.UserId))
        {
            throw AppException.Forbidden("recording_delete_forbidden");
        }

        // An expired one whose files are kept (T-886) is recovered too, with its expiration removed so it does not expire again at once.
        var expired = recording is { Status: RecordingStatus.Expired, TrashedAt: not null };
        if (toBin ? recording.Status != RecordingStatus.Ready : recording.Status != RecordingStatus.Trashed && !expired)
        {
            throw AppException.Conflict(toBin ? "recording_not_ready" : "recording_not_in_bin");
        }

        if (expired)
        {
            recording.ExpiresAt = null;
        }

        recording.Status = toBin ? RecordingStatus.Trashed : RecordingStatus.Ready;
        recording.TrashedAt = toBin ? clock.GetUtcNow() : null;
        await db.SaveChangesAsync(ct);
        return await mediator.Send(new GetRecording(recordingId), ct);
    }
}

/// <summary>One recording of a chat in its Files tab (T-889).</summary>
public sealed record ChatRecordingDto(Guid Id, DateTimeOffset StartedAt, long DurationMs, bool AudioOnly, DateTimeOffset? ExpiresAt, string? StartedByName);

/// <summary>
/// A chat's ready recordings, newest first, each only if I may watch it (T-889; Microsoft Support "Play, share, and download meeting
/// recordings in Microsoft Teams", read 2026-12-21: "you can access the recording through the Files or Shared tabs in the chat, channel, or
/// meeting details."). At most <see cref="ChatRecordingsHandler.Max"/>.
/// </summary>
public sealed record ListChatRecordings(Guid ConversationId) : IRequest<IReadOnlyList<ChatRecordingDto>>;

public sealed class ChatRecordingsHandler(BlueChatDbContext db, IMediator mediator, ICurrentUser currentUser)
    : IRequestHandler<ListChatRecordings, IReadOnlyList<ChatRecordingDto>>
{
    public const int Max = 50;

    public async Task<IReadOnlyList<ChatRecordingDto>> Handle(ListChatRecordings request, CancellationToken ct)
    {
        // Channel posts are reached through their channel only (docs/00 D19); the common guard covers chat and file requests, not calls (BUG-189).
        if (!await db.ConversationMembers.AsNoTracking().AnyAsync(m => m.ConversationId == request.ConversationId && m.UserId == currentUser.UserId
                && db.Conversations.Any(c => c.Id == m.ConversationId && c.Type != ConversationType.ChannelThread), ct))
        {
            throw AppException.NotFound("conversation_not_found");
        }

        return await WatchableAsync(db, mediator,
            db.Recordings.AsNoTracking().Where(r => r.ConversationId == request.ConversationId && r.Status == RecordingStatus.Ready), ct);
    }

    /// <summary>The newest <see cref="Max"/> of these that I may watch.</summary>
    public static async Task<IReadOnlyList<ChatRecordingDto>> WatchableAsync(BlueChatDbContext db, IMediator mediator, IQueryable<Recording> recordings,
        CancellationToken ct)
    {
        var rows = await recordings.OrderByDescending(r => r.CreatedAt).Take(Max).Select(r => new { r.Id, r.StartedBy }).ToListAsync(ct);
        var names = await db.Users.AsNoTracking().Where(u => rows.Select(r => r.StartedBy).Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        var shown = new List<ChatRecordingDto>();
        foreach (var row in rows)
        {
            try
            {
                // The same rules as opening it: the meeting's options (T-372), guests (T-888).
                var r = await mediator.Send(new GetRecording(row.Id), ct);
                shown.Add(new ChatRecordingDto(r.Id, r.StartedAt, r.DurationMs, r.AudioOnly, r.ExpiresAt, names.GetValueOrDefault(row.StartedBy)));
            }
            catch (AppException error) when (error.Status is 403 or 404)
            {
            }
        }

        return shown;
    }
}

/// <summary>A channel's meeting recordings for its Files tab (T-890; "For channel meetings, the recording will be stored on the Files tab for
/// the channel."): those of every post's thread in it, newest first, each only if I may watch it.</summary>
public sealed record ListChannelRecordings(Guid TeamId, Guid ChannelId) : IRequest<IReadOnlyList<ChatRecordingDto>>;

public sealed class ChannelRecordingsHandler(BlueChatDbContext db, IMediator mediator, BlueChat.Application.Features.Teams.ChannelPostAccess channels)
    : IRequestHandler<ListChannelRecordings, IReadOnlyList<ChatRecordingDto>>
{
    public async Task<IReadOnlyList<ChatRecordingDto>> Handle(ListChannelRecordings request, CancellationToken ct)
    {
        await channels.RequireChannelAsync(request.TeamId, request.ChannelId, write: false, ct);
        var threads = db.Conversations.Where(c => c.ChannelId == request.ChannelId).Select(c => c.Id);
        return await ChatRecordingsHandler.WatchableAsync(db, mediator,
            db.Recordings.AsNoTracking().Where(r => threads.Contains(r.ConversationId) && r.Status == RecordingStatus.Ready), ct);
    }
}
