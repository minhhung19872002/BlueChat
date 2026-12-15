using BlueChat.Domain;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BlueChat.Application.Features.Meetings;

/// <summary>
/// Reminder mails to registered people (T-186, docs/00 D60): one a day before (or as many hours before as the organiser chose, T-653;
/// Microsoft Support "Manage webinar emails in Microsoft Teams", read 2026-12-15: "Set how many hours or days before the event to send the
/// reminder email") and one an hour before the webinar starts, each carrying the person's own join link. A registration made after a
/// reminder's time does not get that one.
/// </summary>
public sealed class WebinarReminders(BlueChatDbContext db, ITenantContext tenant, WebinarRegistrations registrations, IServiceScopeFactory scopes)
{
    public const int DefaultReminderHours = 24;
    public const int MaxReminderHours = 168;
    public static readonly TimeSpan HourBefore = TimeSpan.FromHours(1);

    /// <summary>When the first reminder goes, before the start.</summary>
    public static TimeSpan FirstBefore(int? hours) => TimeSpan.FromHours(hours ?? DefaultReminderHours);

    public async Task<int> RunAsync(DateTimeOffset now, CancellationToken ct)
    {
        // Webinars starting within the longest lead; each one's own lead is applied here.
        var soon = now + TimeSpan.FromHours(MaxReminderHours);
        var candidates = await (from r in db.WebinarRegistrations.IgnoreQueryFilters()
                                join m in db.Meetings.IgnoreQueryFilters() on r.MeetingId equals m.Id
                                join w in db.Webinars.IgnoreQueryFilters() on m.Id equals w.MeetingId
                                where r.DeletedAt == null && m.DeletedAt == null && m.CancelledAt == null && r.Status == RegistrationStatus.Registered
                                      && m.StartAt > now && m.StartAt <= soon && (r.RemindedDayAt == null || r.RemindedHourAt == null)
                                select new { r.Id, r.TenantId, r.CreatedAt, r.RemindedDayAt, r.RemindedHourAt, m.StartAt, w.ReminderHours }).ToListAsync(ct);
        var due = candidates.Where(c =>
            (c.RemindedDayAt == null && c.StartAt <= now + FirstBefore(c.ReminderHours) && c.CreatedAt < c.StartAt - FirstBefore(c.ReminderHours))
            || (c.RemindedHourAt == null && c.StartAt <= now + HourBefore && c.CreatedAt < c.StartAt - HourBefore)).Take(200).ToList();
        foreach (var group in due.GroupBy(d => d.TenantId))
        {
            // A unit of work acts for one organisation: each gets its own scope.
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<WebinarReminders>().RemindAsync(group.Key, group.Select(g => g.Id).ToList(), now, ct);
        }

        return due.Count;
    }

    private async Task RemindAsync(Guid tenantId, List<Guid> ids, DateTimeOffset now, CancellationToken ct)
    {
        tenant.Set(tenantId, null);
        foreach (var registration in await db.WebinarRegistrations.Where(r => ids.Contains(r.Id)).ToListAsync(ct))
        {
            var meeting = await db.Meetings.FirstAsync(m => m.Id == registration.MeetingId, ct);
            var hour = meeting.StartAt <= now + HourBefore;
            if (hour)
            {
                registration.RemindedHourAt = now;
                registration.RemindedDayAt ??= now; // too late for the day-before one: only the closer reminder goes
            }
            else
            {
                registration.RemindedDayAt = now;
            }

            if (!registration.Email.EndsWith(WebinarRules.NoMailDomain, StringComparison.Ordinal))
            {
                db.MeetingMails.Add(new MeetingMail
                {
                    MeetingId = meeting.Id, Email = registration.Email, Name = registration.Name, Method = "REMINDER", Sequence = meeting.IcsSequence,
                    NextAttemptAt = now, JoinUrl = registrations.LinkOf(meeting, registration),
                });
            }
        }

        await db.SaveChangesAsync(ct);
    }
}

public sealed class WebinarReminderWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<WebinarReminderWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5), clock);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<WebinarReminders>().RunAsync(clock.GetUtcNow(), stoppingToken);
            }
            catch (Exception error) when (error is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                log.LogError(error, "Webinar reminder pass failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
