using BlueChat.Domain;
using BlueChat.Infrastructure.Audit;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Meetings;
using BlueChat.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Meetings;

/// <summary>How to share a meeting (T-1000, docs/00 D154).</summary>
/// <param name="Link">With its secret for those who may share the meeting, so that whoever they give it to types nothing; without it for others.</param>
/// <param name="Passcode">For its organisers; null for a meeting from before T-1000 until it is renewed, as only a hash of it was kept.</param>
/// <param name="CanRenew">Organisers and co-organisers, while the meeting is on.</param>
public sealed record MeetingJoinInfoDto(string JoinCode, string Link, string? Passcode, bool CanRenew);

public sealed record GetMeetingJoinInfo(Guid MeetingId) : IRequest<MeetingJoinInfoDto>;

/// <summary>A new ID, passcode and link secret: the old ones stop working, and everyone invited is sent the meeting again with the new.</summary>
public sealed record RenewMeetingJoinInfo(Guid MeetingId) : IRequest<MeetingJoinInfoDto>;

public sealed class GetMeetingJoinInfoHandler(BlueChatDbContext db, MeetingAccess access, MeetingJoinSecrets secrets)
    : IRequestHandler<GetMeetingJoinInfo, MeetingJoinInfoDto>
{
    public async Task<MeetingJoinInfoDto> Handle(GetMeetingJoinInfo request, CancellationToken ct)
    {
        var meeting = await access.RequireAsync(request.MeetingId, ct);
        var runs = Organizers.Includes(meeting, access.UserId);
        // Those invited have the link in their invitation and may pass it on, unless the organisers turned forwarding off. Others who can see the
        // meeting (someone who came in with the passcode, a channel's members) get an address that opens it for those already in.
        var mayShare = meeting.CancelledAt is null && (runs || (MeetingOptionsDto.Read(meeting.Options).AllowInviteForwarding
            && await db.MeetingInvitees.AnyAsync(i => i.MeetingId == meeting.Id && i.UserId == access.UserId, ct)));
        var secret = mayShare ? await secrets.ReadAsync(db, meeting, ct) : null;
        return new MeetingJoinInfoDto(meeting.JoinCode, secrets.Link(meeting, secret), runs ? secret?.Passcode : null,
            runs && meeting.CancelledAt is null && MeetingJoinSecrets.HasSecret(meeting));
    }
}

public sealed class RenewMeetingJoinInfoHandler(BlueChatDbContext db, MeetingAccess access, MeetingJoinSecrets secrets, AuditWriter audit,
    BlueChat.Infrastructure.Policies.IPolicyResolver policies, TimeProvider clock) : IRequestHandler<RenewMeetingJoinInfo, MeetingJoinInfoDto>
{
    public async Task<MeetingJoinInfoDto> Handle(RenewMeetingJoinInfo request, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var meeting = await access.RequireAsync(request.MeetingId, ct);
            if (!Organizers.Includes(meeting, access.UserId))
            {
                throw AppException.Forbidden("meeting_organizer_only");
            }

            if (meeting.CancelledAt is not null)
            {
                throw AppException.Conflict("meeting_cancelled");
            }

            if (!MeetingJoinSecrets.HasSecret(meeting))
            {
                throw AppException.BadRequest("meeting_link_fixed");
            }

            var passcode = MeetingRules.NewPasscode((await policies.MeetingAsync(meeting.OrganizerId, ct)).PasscodeComplexity);
            meeting.JoinCode = MeetingRules.NewJoinCode();
            meeting.PasscodeHash = MeetingRules.HashPasscode(passcode);
            var secret = secrets.Renew(meeting, passcode);
            meeting.IcsSequence++; // iTIP: their calendars take the new link as a change of the meeting
            var invitees = await db.MeetingInvitees.Where(i => i.MeetingId == meeting.Id).ToListAsync(ct);
            await MeetingMails.EnqueueAsync(db, meeting, "REQUEST", invitees, clock.GetUtcNow(), ct);
            try
            {
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                await db.SaveChangesAsync(ct);
                // Who and which meeting, never the values.
                await audit.WriteAsync(new AuditEntry("meeting.link_renewed", AuditResult.Success, meeting.TenantId, access.UserId, Entity: "meeting",
                    EntityId: meeting.Id.ToString()), ct);
                await transaction.CommitAsync(ct);
                return new MeetingJoinInfoDto(meeting.JoinCode, secrets.Link(meeting, secret), passcode, true);
            }
            catch (DbUpdateException error) when (IdentityResolver.IsUniqueViolation(error) && attempt < 3)
            {
                db.ChangeTracker.Clear(); // an ID already taken: another
            }
        }
    }
}
