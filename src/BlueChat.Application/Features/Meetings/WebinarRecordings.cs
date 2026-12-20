using System.Text.Json;
using BlueChat.Application.Features.Calls;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Media.Recording;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Meetings;

/// <summary>
/// A webinar's recording for its registrants (T-654; Microsoft Support "Manage webinar emails in Microsoft Teams", read 2026-12-15:
/// "Event recording available": "Notifies attendee that the event recording is published and ready to review", sent "As soon as recording
/// is published"). The organiser publishes one of the webinar's ready recordings; registered people get a mail with their own link and
/// watch it with that link, account or not. Taking it back (or another one) stops the old link from showing it.
/// </summary>
public sealed record PublishWebinarRecording(Guid MeetingId, Guid? RecordingId) : IRequest<WebinarSettingsDto>;

/// <summary>The published recording, for a registrant's own link.</summary>
public sealed record GetWebinarRecording(string Code, string Token) : IRequest<RecordingDto>;

public sealed record GetWebinarRecordingFile(string Code, string Token, string File) : IRequest<RecordingFileDto>;

public sealed class PublishWebinarRecordingHandler(BlueChatDbContext db, MeetingAccess access, WebinarRegistrations registrations, TimeProvider clock,
    BlueChat.Infrastructure.Policies.IPolicyResolver policies)
    : IRequestHandler<PublishWebinarRecording, WebinarSettingsDto>
{
    public async Task<WebinarSettingsDto> Handle(PublishWebinarRecording request, CancellationToken ct)
    {
        var meeting = await access.RequireOrganizerAsync(request.MeetingId, ct);
        var webinar = await db.Webinars.FirstOrDefaultAsync(w => w.MeetingId == meeting.Id, ct) ?? throw AppException.NotFound("webinar_not_found");
        if (request.RecordingId is { } recordingId)
        {
            // One of this webinar's own recordings, ready to watch.
            if (!await db.Recordings.AnyAsync(r => r.Id == recordingId && r.ConversationId == meeting.ConversationId && r.Status == RecordingStatus.Ready, ct))
            {
                throw AppException.NotFound("recording_not_found");
            }

            // The organiser's events policy says which webinars may publish recordings (T-809).
            if (!PublishAllowed((await policies.EventsAsync(meeting.OrganizerId, ct)).AllowedWebinarTypesForRecordingPublish, webinar.Public))
            {
                throw AppException.Forbidden("recording_publish_off");
            }

            if (webinar.RecordingId != recordingId)
            {
                var now = clock.GetUtcNow();
                foreach (var registration in await db.WebinarRegistrations.Where(r => r.MeetingId == meeting.Id && r.Status == RegistrationStatus.Registered)
                             .ToListAsync(ct))
                {
                    if (!registration.Email.EndsWith(WebinarRules.NoMailDomain, StringComparison.Ordinal)
                        && registrations.LinkOf(meeting, registration) is { } link)
                    {
                        db.MeetingMails.Add(new MeetingMail
                        {
                            MeetingId = meeting.Id, Email = registration.Email, Name = registration.Name, Method = MeetingMailMethods.Recording,
                            Sequence = meeting.IcsSequence, NextAttemptAt = now, JoinUrl = WebinarRecordingAccess.RecordingLink(link),
                        });
                    }
                }
            }
        }

        webinar.RecordingId = request.RecordingId;
        await db.SaveChangesAsync(ct);
        return WebinarRules.Dto(webinar);
    }

    public static bool PublishAllowed(BlueChat.Infrastructure.Policies.RecordingPublishTypes types, bool publicWebinar) =>
        types == BlueChat.Infrastructure.Policies.RecordingPublishTypes.Everyone
        || !publicWebinar && types == BlueChat.Infrastructure.Policies.RecordingPublishTypes.EveryoneInCompanyIncludingGuests;
}

public sealed class WebinarRecordingAccess(BlueChatDbContext db, WebinarLookup lookup)
{
    /// <summary>A registrant's recording page: their own link with "/recording" before the token.</summary>
    public static string RecordingLink(string joinLink) => joinLink.Replace("?t=", "/recording?t=", StringComparison.Ordinal);

    /// <summary>The published, ready recording a registered person's own link opens; not found otherwise (never says which part failed).</summary>
    public async Task<(Meeting Meeting, Recording Recording)> RequireAsync(string code, string token, CancellationToken ct)
    {
        var (meeting, webinar) = await lookup.FindAsync(code, ct);
        var hash = WebinarRules.Hash(token);
        var registered = token.Length > 0 && await db.WebinarRegistrations.AnyAsync(r => r.MeetingId == meeting.Id && r.TokenHash == hash
            && r.Status == RegistrationStatus.Registered, ct);
        var recording = registered && webinar.RecordingId is { } id
            ? await db.Recordings.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id && r.ConversationId == meeting.ConversationId
                && r.Status == RecordingStatus.Ready, ct)
            : null;
        return recording is null ? throw AppException.NotFound("recording_not_found") : (meeting, recording);
    }
}

public sealed class GetWebinarRecordingHandler(WebinarRecordingAccess access) : IRequestHandler<GetWebinarRecording, RecordingDto>
{
    public async Task<RecordingDto> Handle(GetWebinarRecording request, CancellationToken ct)
    {
        var (_, recording) = await access.RequireAsync(request.Code, request.Token, ct);
        using var manifest = JsonDocument.Parse(recording.Manifest);
        return new RecordingDto(recording.Id, recording.CallId, recording.ConversationId, recording.StartedBy, recording.Status, recording.CreatedAt,
            recording.EndedAt, recording.DurationMs, manifest.RootElement.Clone(), recording.ExpiresAt, recording.Label);
    }
}

public sealed class GetWebinarRecordingFileHandler(WebinarRecordingAccess access, BlueChat.Infrastructure.Configuration.BcSettings settings)
    : IRequestHandler<GetWebinarRecordingFile, RecordingFileDto>
{
    public async Task<RecordingFileDto> Handle(GetWebinarRecordingFile request, CancellationToken ct)
    {
        var (meeting, recording) = await access.RequireAsync(request.Code, request.Token, ct);
        using var manifest = JsonDocument.Parse(recording.Manifest);
        var listed = manifest.RootElement.TryGetProperty("streams", out var streams)
            && streams.EnumerateArray().Any(s => s.TryGetProperty("file", out var file) && file.GetString() == request.File);
        return listed ? new RecordingFileDto(settings.RecordingsBucket, RecorderProtocol.ObjectKey(meeting.TenantId, recording.Id, request.File))
            : throw AppException.NotFound("recording_not_found");
    }
}
