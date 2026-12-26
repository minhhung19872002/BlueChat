using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Policies;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using BlueChat.Application.Features.Chat;

namespace BlueChat.Application.Features.Meetings;

/// <summary>
/// People of another organisation invited to a scheduled meeting by e-mail address (T-239, docs/00 D88): when the address is a BlueChat
/// person of an organisation external access allows, on both sides, they are invited as themselves — a stand-in here, so the invitation
/// reaches their own account at home and they join through this organisation like a person of it. Anyone else stays an e-mail invitee
/// (they join from the link, as an anonymous guest).
/// </summary>
public sealed class ExternalInvitees(BlueChatDbContext db, ICurrentUser currentUser, ExternalAccess access, IPolicyResolver policies,
    IServiceScopeFactory scopes)
{
    /// <summary>The invitees with the addresses of people of other organisations turned into their stand-ins; <paramref name="keep"/>
    /// are addresses already invited as addresses (their invitation stays as it was).</summary>
    public async Task<IReadOnlyList<MeetingInviteeInput>> ResolveAsync(IReadOnlyList<MeetingInviteeInput> invitees, IReadOnlyCollection<string> keep,
        CancellationToken ct)
    {
        var addresses = invitees.Where(i => i.Email is { } e && !keep.Contains(e.Trim().ToLowerInvariant())).ToList();
        if (addresses.Count == 0)
        {
            return invitees;
        }

        var me = await db.Users.AsNoTracking().SingleAsync(u => u.Id == currentUser.UserId, ct);
        if (me.IsGuest || me.ExternalTenantId is not null || !(await policies.ExternalAccessAsync(me.Id, ct)).AllowExternalChat)
        {
            return invitees;
        }

        var mine = await db.Tenants.AsNoTracking().Where(t => t.Id == currentUser.TenantId).Select(t => t.BlueIdTenantId).SingleAsync(ct);
        var resolved = new List<MeetingInviteeInput>();
        foreach (var invitee in invitees)
        {
            resolved.Add(addresses.Contains(invitee) && await StandInAsync(mine, me, invitee.Email!.Trim(), ct) is { } standIn
                ? new MeetingInviteeInput(standIn, null, invitee.Required)
                : invitee);
        }

        // The same person twice (by address and as a stand-in already invited) counts once.
        return resolved.GroupBy(i => i.UserId?.ToString() ?? i.Email!.Trim().ToLowerInvariant()).Select(g => g.First()).ToList();
    }

    private async Task<Guid?> StandInAsync(string mine, UserCache me, string address, CancellationToken ct)
    {
        ExternalPerson person;
        try
        {
            person = await access.FindAsync(mine, address, ct);
        }
        catch (AppException)
        {
            // Not a person of an organisation this one may reach (or BlueID cannot say now): an e-mail invitation, as before.
            return null;
        }

        if (!person.Access.ExternalOutbound)
        {
            return null;
        }

        var theirs = await db.Tenants.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(t => t.BlueIdTenantId == person.TenantId && t.DeletedAt == null && t.Status == TenantStatus.Active, ct);
        var them = theirs is null ? null : await db.Users.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(u => u.TenantId == theirs.Id && u.BlueIdUserId == person.Subject && u.DeletedAt == null
                && u.Status == UserStatus.Active && u.ExternalTenantId == null && !u.IsGuest, ct);
        if (theirs is null || them is null || theirs.Id == currentUser.TenantId || !(await policies.ExternalAccessAsync(me.Id, ct)).Allows(them.Email)
            || !await ExternalPeople.PolicyAllowsAsync(scopes, theirs.Id, them.Id, me.Email, ct))
        {
            return null;
        }

        try
        {
            return await ExternalPeople.StandInAsync(db, person.Subject, theirs.Id, them.DisplayName, them.Email, ct);
        }
        catch (AppException)
        {
            return null; // a member or guest here already: the address stays an address
        }
    }
}

/// <summary>A meeting of another organisation the caller is invited to (T-239): it is joined through that organisation.</summary>
public sealed record ExternalMeetingDto(Guid HostId, string HostName, Guid MeetingId, string Title, DateTimeOffset StartAt, DateTimeOffset EndAt,
    string TimeZone, string Organizer, Guid ConversationId, MeetingResponse Response, Guid MeId,
    /// <summary>Its organiser sent the person a message request flagged as possible impersonation, still unanswered (T-330): a warning
    /// before joining (T-518).</summary>
    bool ScamSuspected = false,
    /// <summary>It lasts whole days (T-1008).</summary>
    bool AllDay = false);

/// <summary>Meetings of other organisations the caller is invited to that have not ended (with a day's grace), soonest first.</summary>
public sealed record GetExternalMeetings : IRequest<IReadOnlyList<ExternalMeetingDto>>;

public sealed class GetExternalMeetingsHandler(BlueChatDbContext db, ICurrentUser currentUser, ExternalAccess access, TimeProvider clock)
    : IRequestHandler<GetExternalMeetings, IReadOnlyList<ExternalMeetingDto>>
{
    public async Task<IReadOnlyList<ExternalMeetingDto>> Handle(GetExternalMeetings request, CancellationToken ct)
    {
        var since = clock.GetUtcNow().AddDays(-1);
        var rows = await (from user in db.Users.IgnoreQueryFilters()
                          join invitee in db.MeetingInvitees.IgnoreQueryFilters() on user.Id equals invitee.UserId
                          join meeting in db.Meetings.IgnoreQueryFilters() on invitee.MeetingId equals meeting.Id
                          join host in db.Tenants.IgnoreQueryFilters() on meeting.TenantId equals host.Id
                          join organizer in db.Users.IgnoreQueryFilters() on meeting.OrganizerId equals organizer.Id
                          where user.ExternalTenantId == currentUser.TenantId && user.BlueIdUserId == currentUser.BlueIdUserId && user.DeletedAt == null
                              && user.Status == UserStatus.Active && invitee.DeletedAt == null && meeting.DeletedAt == null && meeting.CancelledAt == null
                              && (meeting.EndAt >= since || meeting.Recurrence != null) && host.DeletedAt == null && host.Status == TenantStatus.Active
                          orderby meeting.StartAt
                          select new { HostId = host.Id, HostName = host.Name, HostTid = host.BlueIdTenantId, meeting.Id, meeting.Title, meeting.StartAt,
                              meeting.EndAt, meeting.TimeZone, meeting.AllDay, Organizer = organizer.DisplayName, OrganizerBlueId = organizer.BlueIdUserId, meeting.ConversationId,
                              invitee.Response, MeId = user.Id })
            .AsNoTracking().ToListAsync(ct);
        if (rows.Count == 0)
        {
            return [];
        }

        var mine = await db.Tenants.AsNoTracking().Where(t => t.Id == currentUser.TenantId).Select(t => t.BlueIdTenantId).SingleAsync(ct);
        var allowed = new Dictionary<string, bool>();
        foreach (var tid in rows.Select(r => r.HostTid).Distinct())
        {
            allowed[tid] = (await access.BetweenAsync(mine, tid, ct))?.ExternalOutbound == true;
        }

        // Organisers whose message request to the person here looked like impersonation and is unanswered (T-330), by organisation and account.
        var organisers = rows.Select(r => r.OrganizerBlueId).Distinct().ToList();
        var flagged = (await (from member in db.ConversationMembers.AsNoTracking()
                              join chat in db.Conversations.AsNoTracking() on member.ConversationId equals chat.Id
                              join other in db.Users.AsNoTracking() on (chat.DirectUserOneId == member.UserId ? chat.DirectUserTwoId : chat.DirectUserOneId) equals (Guid?)other.Id
                              where member.UserId == currentUser.UserId && member.ImpersonationSuspected && member.ExternalState == ExternalChatState.Pending
                                  && member.LeftAt == null && chat.Type == ConversationType.OneOnOne && other.ExternalTenantId != null
                                  && organisers.Contains(other.BlueIdUserId)
                              select new { Host = other.ExternalTenantId!.Value, other.BlueIdUserId }).ToListAsync(ct))
            .Select(x => (x.Host, x.BlueIdUserId)).ToHashSet();
        return rows.Where(r => allowed[r.HostTid]).Select(r => new ExternalMeetingDto(r.HostId, r.HostName, r.Id, r.Title, r.StartAt, r.EndAt,
            r.TimeZone, r.Organizer, r.ConversationId, r.Response, r.MeId, flagged.Contains((r.HostId, r.OrganizerBlueId)), r.AllDay)).ToList();
    }
}

/// <summary>
/// "People can join external meetings hosted by" (T-666; Microsoft Learn "Prevent users from joining external Microsoft Teams meetings", updated 2026-07-09, read 2026-12-15): someone joining another organisation's meeting as themselves (a
/// stand-in there, T-239) is held to their own organisation's meeting policy: "Only people in trusted orgs" lets them into meetings of
/// organisations their external access reaches by direct connect; "No one" keeps them to their own organisation's. It "doesn't affect meetings
/// in other organizations where your users are signed in as guests", "doesn't prevent users from joining external meeting anonymously", nor
/// "external shared channel meetings"; events are not covered either ("APPLIES TO" Meetings only).
/// </summary>
public sealed class ExternalMeetingJoins(BlueChatDbContext db, ICurrentUser currentUser, ExternalAccess access, IServiceScopeFactory scopes)
{
    public async Task RequireAsync(Meeting meeting, CancellationToken ct)
    {
        if (meeting.Type is not (MeetingType.Scheduled or MeetingType.MeetNow or MeetingType.Breakout) || meeting.ChannelId is not null)
        {
            return;
        }

        var homes = await SharedChannelGuests.HomesAsync(db, [currentUser.UserId], ct);
        if (!homes.TryGetValue(currentUser.UserId, out var home))
        {
            return; // a person of this organisation, a guest account here, or an anonymous guest
        }

        ExternalMeetingJoin rule;
        await using (var scope = scopes.CreateAsyncScope())
        {
            if (await scope.ServiceProvider.GetRequiredService<JobIdentity>().ActAsAsync(home.TenantId, home.UserId, ct) != ResolveFailure.None)
            {
                throw AppException.Forbidden("external_meeting_join_blocked");
            }

            rule = (await scope.ServiceProvider.GetRequiredService<IPolicyResolver>().MeetingAsync(home.UserId, ct)).ExternalMeetingJoin;
        }

        if (rule == ExternalMeetingJoin.EnabledForAnyone)
        {
            return;
        }

        if (rule == ExternalMeetingJoin.EnabledForTrustedOrgs)
        {
            var tids = await db.Tenants.IgnoreQueryFilters().AsNoTracking().Where(t => t.Id == home.TenantId || t.Id == meeting.TenantId)
                .Select(t => new { t.Id, t.BlueIdTenantId }).ToListAsync(ct);
            var mine = tids.FirstOrDefault(t => t.Id == home.TenantId)?.BlueIdTenantId;
            var host = tids.FirstOrDefault(t => t.Id == meeting.TenantId)?.BlueIdTenantId;
            if (mine is not null && host is not null && (await access.BetweenAsync(mine, host, ct))?.DirectOutbound == true)
            {
                return;
            }
        }

        throw AppException.Forbidden("external_meeting_join_blocked");
    }
}

