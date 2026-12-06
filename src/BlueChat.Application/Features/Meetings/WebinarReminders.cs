using BlueChat.Domain;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BlueChat.Application.Features.Meetings;

/// <summary>
/// Reminder mails to registered people (T-186, docs/00 D60): one a day before and one an hour before the webinar starts,
/// each carrying the person's own join link. A registration made after a reminder's time does not get that one.
/// </summary>
public sealed class WebinarReminders(BlueChatDbContext db, ITenantContext tenant, WebinarRegistrations registrations, IServiceScopeFactory scopes)
{
    public static readonly TimeSpan DayBefore = TimeSpan.FromDays(1);
    public static readonly TimeSpan HourBefore = TimeSpan.FromHours(1);

    public async Task<int> RunAsync(DateTimeOffset now, CancellationToken ct)
    {
        var soon = now + DayBefore;
        var due = await (from r in db.WebinarRegistrations.IgnoreQueryFilters()
                         join m in db.Meetings.IgnoreQueryFilters() on r.MeetingId equals m.Id
                         where r.DeletedAt == null && m.DeletedAt == null && m.CancelledAt == null && r.Status == RegistrationStatus.Registered
                               && m.StartAt > now && m.StartAt <= soon
                               && ((r.RemindedDayAt == null && r.CreatedAt < m.StartAt - DayBefore) || (r.RemindedHourAt == null && m.StartAt <= now + HourBefore
                                   && r.CreatedAt < m.StartAt - HourBefore))
                         select new { r.Id, r.TenantId }).Take(200).ToListAsync(ct);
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
