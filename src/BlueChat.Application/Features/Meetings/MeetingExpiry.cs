using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Meetings;

/// <summary>
/// When a meeting's link stops working (T-897; Microsoft Learn "Limits and specifications for Microsoft Teams", updated 2026-12-15, read
/// 2026-12-22): a single meeting 60 days after its time; "Meet now" 60 days after the link was made; a series with an end 60 days after
/// its end or last occurrence; a series without one a year after it was last joined or changed. "When a meeting is joined or updated
/// before its expiration limit, an extra 60 days are added" (not for "Meet now"): counted here from that last use.
/// </summary>
public static class MeetingExpiry
{
    public const int Days = 60;

    /// <param name="lastOccurrenceEnd">The latest end of an occurrence moved on its own, if any.</param>
    /// <param name="lastUsed">When the meeting was last joined or changed.</param>
    public static DateTimeOffset At(Meeting meeting, DateTimeOffset? lastOccurrenceEnd, DateTimeOffset lastUsed)
    {
        if (meeting.Instant || meeting.Type == MeetingType.MeetNow)
        {
            return meeting.CreatedAt.AddDays(Days);
        }

        if (Recurrence.EndOf(meeting) is not { } end)
        {
            return lastUsed.AddYears(1);
        }

        var last = lastOccurrenceEnd > end ? lastOccurrenceEnd.Value : end;
        return (lastUsed > last ? lastUsed : last).AddDays(Days);
    }

    /// <summary>Whether the meeting can no longer be joined. One whose room is open still can.</summary>
    public static async Task<bool> IsExpiredAsync(BlueChatDbContext db, Meeting meeting, DateTimeOffset now, CancellationToken ct)
    {
        // Nothing expires sooner than this: most joins need no look at the calls.
        if (now < meeting.CreatedAt.AddDays(Days))
        {
            return false;
        }

        var calls = db.Calls.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.TenantId == meeting.TenantId && c.ConversationId == meeting.ConversationId && c.DeletedAt == null);
        if (await calls.AnyAsync(c => c.State != CallState.Ended, ct))
        {
            return false;
        }

        var joined = await calls.MaxAsync(c => (DateTimeOffset?)(c.EndedAt ?? c.CreatedAt), ct);
        var moved = meeting.Recurrence is null ? null : await db.MeetingOccurrences.IgnoreQueryFilters().AsNoTracking()
            .Where(o => o.TenantId == meeting.TenantId && o.MeetingId == meeting.Id && !o.Cancelled && o.DeletedAt == null)
            .MaxAsync(o => (DateTimeOffset?)o.EndAt, ct);
        return now >= At(meeting, moved, joined > meeting.UpdatedAt ? joined.Value : meeting.UpdatedAt);
    }

    public static async Task RequireAsync(BlueChatDbContext db, Meeting meeting, DateTimeOffset now, CancellationToken ct)
    {
        if (await IsExpiredAsync(db, meeting, now, ct))
        {
            throw AppException.Conflict("meeting_expired");
        }
    }
}
