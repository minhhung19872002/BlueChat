using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Policies;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Polls;

/// <summary>
/// Polls in a town hall (T-811; Microsoft Support "Host a town hall in Microsoft Teams", read 2026-12-21: "Get real-time feedback from your
/// audience by creating a poll during a town hall."; "Poll data will remain accessible for up to 36 hours after the event ends."). Its
/// organisers and presenters create them in the event's meeting chat as in any meeting (T-171); attendees, who read none of that chat, get
/// the polls on their own and answer them, while the organiser's events policy allows apps for everyone (BroadcastPremiumApps).
/// </summary>
public static class TownHallPolls
{
    public static readonly TimeSpan KeptAfterEnd = TimeSpan.FromHours(36);

    /// <summary>Whether <paramref name="userId"/> is an attendee of the town hall of <paramref name="conversationId"/> who gets its polls now.</summary>
    public static async Task<bool> AudienceMayAsync(BlueChatDbContext db, IPolicyResolver policies, TimeProvider clock, Guid conversationId, Guid userId,
        CancellationToken ct)
    {
        var meeting = await db.Meetings.AsNoTracking().FirstOrDefaultAsync(m => m.ConversationId == conversationId && m.Type == MeetingType.TownHall, ct);
        if (meeting is null || !await db.ConversationMembers.AnyAsync(m => m.ConversationId == conversationId && m.UserId == userId && m.LeftAt == null
                && m.Role == ConversationMemberRole.Audience, ct)
            || !(await policies.EventsAsync(meeting.OrganizerId, ct)).BroadcastPremiumApps)
        {
            return false;
        }

        // Until 36 hours after the event's last run ended.
        var last = await db.Calls.AsNoTracking().Where(c => c.ConversationId == conversationId).OrderByDescending(c => c.CreatedAt)
            .Select(c => new { c.State, c.EndedAt }).FirstOrDefaultAsync(ct);
        return last is null || last.State != CallState.Ended || last.EndedAt is not { } ended || clock.GetUtcNow() - ended <= KeptAfterEnd;
    }
}

/// <summary>The town hall's polls for one of its attendees, newest first.</summary>
public sealed record GetTownHallPolls(Guid MeetingId) : IRequest<IReadOnlyList<PollView>>;

public sealed class GetTownHallPollsHandler(BlueChatDbContext db, ICurrentUser currentUser, IPolicyResolver policies, TimeProvider clock)
    : IRequestHandler<GetTownHallPolls, IReadOnlyList<PollView>>
{
    public async Task<IReadOnlyList<PollView>> Handle(GetTownHallPolls request, CancellationToken ct)
    {
        var conversationId = await db.Meetings.AsNoTracking().Where(m => m.Id == request.MeetingId && m.Type == MeetingType.TownHall)
            .Select(m => (Guid?)m.ConversationId).FirstOrDefaultAsync(ct) ?? throw AppException.NotFound("meeting_not_found");
        if (!await TownHallPolls.AudienceMayAsync(db, policies, clock, conversationId, currentUser.UserId, ct))
        {
            return [];
        }

        var polls = await db.Polls.AsNoTracking()
            .Where(p => p.ConversationId == conversationId && db.Messages.Any(m => m.Id == p.MessageId && m.DeletedAt == null))
            .OrderByDescending(p => p.CreatedAt).Take(50).ToListAsync(ct);
        return polls.Select(p => new PollView(p.Id, p.Question, JsonSerializer.Deserialize<List<PollOption>>(p.Options, PollJson) ?? [],
            p.MultipleSelections, p.RecordNames, p.ShareResults, p.ClosedAt is not null, p.CreatedBy ?? Guid.Empty, p.ClosesAt)).ToList();
    }

    private static readonly JsonSerializerOptions PollJson = new(JsonSerializerDefaults.Web);
}
