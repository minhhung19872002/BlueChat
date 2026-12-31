using System.Globalization;
using System.Net;
using System.Text;
using BlueChat.Domain;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Localization;
using BlueChat.Infrastructure.Mail;
using BlueChat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BlueChat.Infrastructure.Meetings;

/// <summary>
/// Invitations by e-mail (spec §9.2, iMIP RFC 6047): every invitee with an address gets the meeting as an iCalendar
/// REQUEST when it is created or changed and a CANCEL when it is cancelled, with the meeting's current SEQUENCE. Mails go
/// through an outbox and are retried (1, 2, 4… minutes, eight tries); nothing is sent without SMTP configured.
/// </summary>
public sealed class MeetingMails(IServiceScopeFactory scopes, BcSettings settings, MeetingResponseLinks links, MeetingJoinSecrets secrets, TimeProvider clock, ILogger<MeetingMails> log)
{
    public const int MaxAttempts = 8;
    public const int BatchSize = 50;

    /// <summary>How much of a meeting's agenda an invitation carries (T-991); the rest is behind the link to it.</summary>
    public const int AgendaLength = 2_000;

    /// <summary>For how long a mail being sent is left alone by the other senders; one cut off midway goes out after it.</summary>
    private static readonly TimeSpan Claim = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Queues one mail per invitee in <paramref name="to"/> that has an address (call before SaveChanges, in the same unit
    /// of work): REQUEST to those invited now, CANCEL to those dropped or to everyone when the meeting is cancelled.
    /// Someone invited to single occurrences only is written to about each of those still to come, never the series (BUG-360).
    /// The passcode and the link's secret are not in the queue: they are read when the mail goes out (T-1000).
    /// </summary>
    public static async Task EnqueueAsync(BlueChatDbContext db, Meeting meeting, string method, IReadOnlyList<MeetingInvitee> to,
        DateTimeOffset now, CancellationToken ct, DateTimeOffset? occurrence = null)
    {
        var userIds = to.Where(i => i.UserId is not null).Select(i => i.UserId!.Value).ToList();
        var users = await db.Users.Where(u => userIds.Contains(u.Id) && u.Email != null).ToDictionaryAsync(u => u.Id, u => (u.Email!, u.DisplayName), ct);
        foreach (var invitee in to)
        {
            var (email, name) = invitee.UserId is { } id ? users.GetValueOrDefault(id) : (invitee.Email, null);
            if (string.IsNullOrWhiteSpace(email))
            {
                continue;
            }

            var about = occurrence is not null || invitee.OnlyOccurrence is null ? [occurrence]
                : invitee.Singles().Where(o => WholeDays.EndOf(meeting.StartAt, meeting.EndAt, meeting.AllDay, meeting.TimeZone, o) > now)
                    .Select(o => (DateTimeOffset?)o).ToList();
            db.MeetingMails.AddRange(about.Select(one => new MeetingMail
            {
                MeetingId = meeting.Id, Email = email, Name = name, Method = method, Sequence = meeting.IcsSequence, NextAttemptAt = now, OccurrenceStart = one,
            }));
        }
    }

    /// <summary>Sends what is due; returns how many went out.</summary>
    public async Task<int> RunAsync(CancellationToken ct)
    {
        if (settings.Smtp is null)
        {
            return 0;
        }

        var now = clock.GetUtcNow();
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BlueChatDbContext>();
        var due = await db.MeetingMails.IgnoreQueryFilters()
            .Where(m => m.SentAt == null && m.DeletedAt == null && m.Attempts < MaxAttempts && m.NextAttemptAt <= now)
            .OrderBy(m => m.NextAttemptAt).Take(BatchSize).ToListAsync(ct);
        var sent = 0;
        foreach (var mail in due)
        {
            // Another server, or a run still going on, may have the same mail: whoever claims it sends it (BUG-240).
            var claimed = clock.GetUtcNow() + Claim;
            if (await db.MeetingMails.IgnoreQueryFilters().Where(m => m.Id == mail.Id && m.SentAt == null && m.NextAttemptAt == mail.NextAttemptAt)
                    .ExecuteUpdateAsync(set => set.SetProperty(m => m.NextAttemptAt, claimed), ct) == 0)
            {
                continue;
            }

            try
            {
                await SendAsync(db, mail, now, ct);
                mail.SentAt = now;
                mail.Passcode = null; // a guest's one-time code leaves the database once it is in their mail
                sent++;
            }
            catch (Exception error) when (error is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                mail.Attempts++;
                mail.NextAttemptAt = now + TimeSpan.FromMinutes(1 << Math.Min(mail.Attempts - 1, 6));
                mail.LastError = error.Message.Length > 500 ? error.Message[..500] : error.Message;
                log.LogWarning(error, "Meeting invitation to {Domain} failed (attempt {Attempts})", mail.Email[(mail.Email.IndexOf('@') + 1)..], mail.Attempts);
            }

            await db.SaveChangesAsync(ct);
        }

        return sent;
    }

    private async Task SendAsync(BlueChatDbContext db, MeetingMail mail, DateTimeOffset now, CancellationToken ct)
    {
        var meeting = await db.Meetings.IgnoreQueryFilters().FirstAsync(m => m.Id == mail.MeetingId, ct);
        // "Enable attendee emails" off (T-659): "all Teams webinar emails, including cancellation and event recording emails" stay unsent.
        if (meeting.Type == MeetingType.Webinar && mail.Method != "VERIFY"
            && await db.Webinars.IgnoreQueryFilters().AnyAsync(w => w.MeetingId == meeting.Id && !w.AttendeeMails, ct)
            && await db.WebinarRegistrations.IgnoreQueryFilters().AnyAsync(r => r.MeetingId == meeting.Id && r.Email == mail.Email.ToLower() && r.DeletedAt == null, ct))
        {
            return;
        }

        if (mail.Method == "VERIFY")
        {
            await SendCodeAsync(db, meeting, mail, ct);
            return;
        }

        if (MeetingMailMethods.IsNotice(mail.Method))
        {
            await SendNoticeAsync(db, meeting, mail, ct);
            return;
        }

        // People of one occurrence are named with that one alone, those taken off one (T-1013) with the others.
        var invitees = (await db.MeetingInvitees.IgnoreQueryFilters().Where(i => i.MeetingId == meeting.Id && i.DeletedAt == null).ToListAsync(ct))
            .Where(i => mail.OccurrenceStart is { } one ? i.IsInvitedTo(one) : i.OnlyOccurrence is null).ToList();
        var people = invitees.Select(i => i.UserId).Append(meeting.OrganizerId).OfType<Guid>().ToList();
        var users = await db.Users.IgnoreQueryFilters().Where(u => people.Contains(u.Id)).ToDictionaryAsync(u => u.Id, ct);
        var organizer = users.GetValueOrDefault(meeting.OrganizerId);
        var organisation = await db.Tenants.IgnoreQueryFilters().Where(t => t.Id == meeting.TenantId)
            .Select(t => new { t.DefaultLocale, t.InviteLogoUrl, t.InviteLegalUrl, t.InviteHelpUrl, t.InviteFooter }).FirstOrDefaultAsync(ct);
        var language = organisation?.DefaultLocale;
        var culture = CultureInfo.GetCultureInfo(language ?? "en");
        string L(string key, params object[] args) => string.Format(culture, JsonStringLocalizerFactory.Get(key, culture), args);
        // The join information in the languages the organiser's meeting policy names (T-628), else the organisation's.
        var joinCultures = (await InviteLanguagesAsync(meeting, ct)).Select(CultureInfo.GetCultureInfo).DefaultIfEmpty(culture).ToList();
        IEnumerable<string> J(string key, params object[] args) =>
            joinCultures.Select(c => string.Format(c, JsonStringLocalizerFactory.Get(key, c), args)).Distinct();

        // A webinar registrant's mail (it has their own link) names only them, never the organisation's people (BUG-078).
        var attendees = mail.JoinUrl is not null ? [new ICalendarAttendee(mail.Email, mail.Name, true, "NEEDS-ACTION")]
            : invitees.Select(i => i.UserId is { } id && users.TryGetValue(id, out var u)
                ? (u.Email is { } e ? new ICalendarAttendee(e, u.DisplayName, i.Required, PartStat(i.Response)) : null)
                : i.Email is { } email ? new ICalendarAttendee(email, null, i.Required, PartStat(i.Response)) : null)
            .OfType<ICalendarAttendee>().ToList();
        // The link that lets its holder in, and the passcode (T-1000): to those invited now, never with a cancellation, so that someone taken off
        // does not get what was renewed since.
        var invited = mail.JoinUrl is null && mail.Method != "CANCEL" && attendees.Any(a => string.Equals(a.Email, mail.Email, StringComparison.OrdinalIgnoreCase));
        var secret = invited ? await secrets.ReadAsync(db, meeting, ct) : null;
        var shownPasscode = invited ? secret?.Passcode ?? mail.Passcode : null;
        // A webinar registrant's own link (T-186) stands in for the code and passcode.
        var joinUrl = mail.JoinUrl ?? secrets.Link(meeting, secret);
        var code = string.Join(' ', Enumerable.Range(0, 4).Select(k => meeting.JoinCode.Substring(k * 3, 3)));
        var description = new StringBuilder();
        foreach (var c in joinCultures)
        {
            string Lc(string key, params object[] args) => string.Format(c, JsonStringLocalizerFactory.Get(key, c), args);
            description.AppendLine(Lc("meetingMail.join", joinUrl));
            if (mail.JoinUrl is null)
            {
                description.AppendLine(Lc("meetingMail.code", code));
            }

            if (shownPasscode is { } passcode)
            {
                description.AppendLine(Lc("meetingMail.passcode", passcode));
            }
        }

        // One occurrence (T-141): its own times and RECURRENCE-ID; the series: the rule with the occurrences cancelled on their own left out.
        var exceptions = await db.MeetingOccurrences.IgnoreQueryFilters().Where(o => o.MeetingId == meeting.Id && o.DeletedAt == null).ToListAsync(ct);
        var occurrence = mail.OccurrenceStart is { } original ? exceptions.FirstOrDefault(o => o.OriginalStart == original) : null;
        // One with nothing of its own is where the rule puts it (BUG-360).
        var (start, end) = occurrence is not null ? (occurrence.StartAt, occurrence.EndAt)
            : mail.OccurrenceStart is { } at ? (at, WholeDays.EndOf(meeting.StartAt, meeting.EndAt, meeting.AllDay, meeting.TimeZone, at))
            : (meeting.StartAt, meeting.EndAt);
        // The occurrence's own title and details (T-960), else the meeting's. The details go with the invitation (BUG-239): someone invited by e-mail
        // has no other place to read them. A cancellation has none.
        var title = occurrence?.Title ?? meeting.Title;
        var details = mail.Method == "CANCEL" || (occurrence?.DescriptionHtml ?? meeting.DescriptionHtml) is not { Length: > 0 } written ? null
            : Chat.MessageContent.FromHtml(written, new Dictionary<Guid, string?>());
        if (details is { Text.Length: > 0 })
        {
            description.Insert(0, details.Text.Trim() + Environment.NewLine + Environment.NewLine);
        }

        var (agenda, agendaUrl) = await AgendaAsync(db, meeting, mail, users.Values, ct);
        var agendaText = new StringBuilder();
        if (agendaUrl is not null)
        {
            // Under the join information: an agenda can be long, and the link to join must not end up below it.
            agendaText.AppendLine(L("meetingMail.agenda"));
            if (agenda is not null)
            {
                agendaText.AppendLine(agenda.Text);
                if (agenda.Cut)
                {
                    agendaText.AppendLine(L("meetingMail.agendaMore"));
                }
            }

            agendaText.AppendLine($"{L("meetingMail.agendaOpen")}: {agendaUrl}");
            description.AppendLine().Append(agendaText);
        }

        // Where people meet (T-1006): the place written and the organisation's room (T-511).
        var room = meeting.RoomId is { } roomId
            ? await db.BookableRooms.IgnoreQueryFilters().Where(r => r.Id == roomId && r.TenantId == meeting.TenantId && r.DeletedAt == null).Select(r => r.Name).FirstOrDefaultAsync(ct) : null;
        var place = string.Join(", ", new[] { occurrence?.Location ?? meeting.Location, room }.Where(part => !string.IsNullOrEmpty(part)));

        // Where their calendar app sends the answer (T-977): their own reply address, else the organiser's as ever.
        var replyTo = await ReplyAddressAsync(db, meeting, mail, ct);
        // The occurrences this person was taken off on their own are left out of their series, as the cancelled ones are.
        var off = invitees.FirstOrDefault(i => string.Equals(i.UserId is { } known ? users.GetValueOrDefault(known)?.Email : i.Email, mail.Email, StringComparison.OrdinalIgnoreCase))
            ?.NotOccurrences ?? [];
        var e = new ICalendarEvent(meeting.IcsUid, mail.Sequence, start, end, meeting.TimeZone, meeting.Recurrence,
            title, description.ToString().TrimEnd(), joinUrl, replyTo ?? (mail.JoinUrl is null ? organizer?.Email ?? settings.Smtp!.From : settings.Smtp!.From),
            organizer?.DisplayName, attendees,
            mail.OccurrenceStart, exceptions.Where(o => o.Cancelled).Select(o => o.OriginalStart).Union(off).Order().ToList(), place, meeting.AllDay,
            meeting is { Type: MeetingType.Scheduled, Recurrence: null } && !IsFalse(meeting.Options, "allowTimeProposals"));
        var cancel = mail.Method == "CANCEL";
        var calendar = cancel ? ICalendar.Cancel(e, now) : ICalendar.Request(e, now);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(meeting.TimeZone);
        var when = WholeDays.Words(start, end, meeting.AllDay, meeting.TimeZone, culture);
        // What the calendar part says to a calendar, said to the person too (BUG-353); one occurrence, or a reminder of one, does not repeat.
        var repeats = meeting.Recurrence is { } rule && mail.OccurrenceStart is null && mail.Method != "REMINDER" ? RecurrenceText.Of(rule, meeting.StartAt, zone, culture) : null;
        var template = await TemplateAsync(db, meeting, MeetingMailMethods.TemplateKind(mail.Method, mail.Sequence, mail.JoinUrl is not null), ct);
        var subject = template?.Subject ?? L(cancel ? "meetingMail.cancelSubject" : mail.Method == "REMINDER" ? "meetingMail.reminderSubject"
            : mail.Sequence == 0 ? "meetingMail.subject" : "meetingMail.updateSubject", title);
        var text = new StringBuilder().AppendLine(subject).AppendLine(when);
        if (repeats is not null)
        {
            text.AppendLine(repeats);
        }

        if (place.Length > 0)
        {
            text.AppendLine(L("meetingMail.place", place));
        }

        // The meeting's sensitivity label (T-611): "Recipients in your organization see the sensitivity label"; outside people do not.
        var sensitivity = mail.JoinUrl is null && users.Values.Any(u => string.Equals(u.Email, mail.Email, StringComparison.OrdinalIgnoreCase))
            && LabelId(meeting.Options) is { } labelId
            ? await db.MeetingLabels.IgnoreQueryFilters().Where(l => l.Id == labelId && l.TenantId == meeting.TenantId && l.DeletedAt == null)
                .Select(l => l.Name).FirstOrDefaultAsync(ct)
            : null;
        if (sensitivity is not null)
        {
            text.AppendLine(L("meetingMail.sensitivity", sensitivity));
        }

        text.AppendLine();
        if (!cancel)
        {
            text.Append(description);
        }

        // An event's theming (T-337: the banner shows "across town hall emails", the theme colour customises "email links").
        var themed = meeting.Type is MeetingType.Webinar or MeetingType.TownHall;
        var html = new StringBuilder();
        // The organisation's logo (T-819, "Displayed in meeting invites"); an event's own banner takes its place.
        if (organisation?.InviteLogoUrl is { } logo && !(themed && meeting.BannerFileId is not null))
        {
            html.Append("<p><img src=\"").Append(WebUtility.HtmlEncode(logo)).Append("\" alt=\"\" style=\"max-height:60px;max-width:240px\"></p>");
        }

        if (themed && meeting.BannerFileId is not null)
        {
            html.Append("<p><img src=\"").Append(WebUtility.HtmlEncode($"{settings.WebUrl}/api/v1/events/{meeting.JoinCode}/banner"))
                .Append("\" alt=\"\" width=\"600\" style=\"max-width:100%;height:auto\"></p>");
        }

        var linkStyle = themed && meeting.ThemeColor is { } colour
            ? $" style=\"display:inline-block;padding:8px 16px;border-radius:4px;background:{colour};color:#ffffff;text-decoration:none\"" : "";
        html.Append("<p><strong>").Append(WebUtility.HtmlEncode(subject)).Append("</strong><br>").Append(WebUtility.HtmlEncode(when));
        if (repeats is not null)
        {
            html.Append("<br>").Append(WebUtility.HtmlEncode(repeats));
        }

        if (place.Length > 0)
        {
            html.Append("<br>").Append(WebUtility.HtmlEncode(L("meetingMail.place", place)));
        }

        if (sensitivity is not null)
        {
            html.Append("<br>").Append(WebUtility.HtmlEncode(L("meetingMail.sensitivity", sensitivity)));
        }

        html.Append("</p>");
        // The organiser's message (T-655), as plain text above the details.
        if (template?.Body is { } message)
        {
            text.AppendLine(message).AppendLine();
            html.Append("<p>").Append(WebUtility.HtmlEncode(message).Replace("\n", "<br>", StringComparison.Ordinal)).Append("</p>");
        }

        if (details is { Text.Length: > 0 })
        {
            html.Append("<div>").Append(details.Html).Append("</div>");
        }

        if (!cancel)
        {
            html.Append("<p><a href=\"").Append(WebUtility.HtmlEncode(joinUrl)).Append('"').Append(linkStyle).Append('>')
                .Append(WebUtility.HtmlEncode(string.Join(" / ", J("meetingMail.joinButton")))).Append("</a></p>");
            if (mail.JoinUrl is null)
            {
                html.Append("<p>").Append(string.Join("<br>", J("meetingMail.code", code).Select(WebUtility.HtmlEncode)));
                if (shownPasscode is { } p)
                {
                    html.Append("<br>").Append(string.Join("<br>", J("meetingMail.passcode", p).Select(WebUtility.HtmlEncode)));
                }

                html.Append("</p>");
            }

            // Answer links (T-144): to a confirmation page, so a mail scanner opening them changes nothing.
            html.Append("<p>");
            foreach (var answer in new[] { MeetingResponse.Accepted, MeetingResponse.Tentative, MeetingResponse.Declined })
            {
                var url = links.Url(meeting.TenantId, meeting.Id, mail.Email, answer);
                var label = L($"meetingMail.answer.{answer.ToString().ToLowerInvariant()}");
                html.Append("<a href=\"").Append(WebUtility.HtmlEncode(url)).Append("\">").Append(WebUtility.HtmlEncode(label)).Append("</a> &nbsp; ");
                text.AppendLine($"{label}: {url}");
            }

            html.Append("</p>");
            if (agendaUrl is not null)
            {
                html.Append("<hr><p><strong>").Append(WebUtility.HtmlEncode(L("meetingMail.agenda"))).Append("</strong></p>");
                if (agenda is not null)
                {
                    html.Append("<div>").Append(agenda.Html).Append("</div>");
                    if (agenda.Cut)
                    {
                        html.Append("<p><em>").Append(WebUtility.HtmlEncode(L("meetingMail.agendaMore"))).Append("</em></p>");
                    }
                }

                html.Append("<p><a href=\"").Append(WebUtility.HtmlEncode(agendaUrl)).Append("\">").Append(WebUtility.HtmlEncode(L("meetingMail.agendaOpen"))).Append("</a></p>");
            }
        }

        // The organisation's help and privacy pages and footer (T-819), under the details.
        var footerLinks = new[] { ("meetingMail.help", organisation?.InviteHelpUrl), ("meetingMail.legal", organisation?.InviteLegalUrl) }
            .Where(link => link.Item2 is not null).ToList();
        if (footerLinks.Count > 0 || organisation?.InviteFooter is not null)
        {
            html.Append("<hr><p style=\"font-size:12px;color:#555555\">");
            text.AppendLine();
            foreach (var (key, url) in footerLinks)
            {
                html.Append("<a href=\"").Append(WebUtility.HtmlEncode(url)).Append("\">").Append(WebUtility.HtmlEncode(L(key))).Append("</a> &nbsp; ");
                text.AppendLine($"{L(key)}: {url}");
            }

            if (organisation?.InviteFooter is { } footer)
            {
                html.Append(footerLinks.Count > 0 ? "<br>" : "").Append(WebUtility.HtmlEncode(footer).Replace("\n", "<br>", StringComparison.Ordinal));
                text.AppendLine(footer);
            }

            html.Append("</p>");
        }

        await new SmtpSender(settings.Smtp!, clock).SendAsync(new MailMessage(mail.Email, subject, text.ToString(), html.ToString(), calendar, mail.Method,
            template?.SenderName, replyTo), ct);
    }

    /// <summary>
    /// The meeting's agenda, its shared notes as they are when the mail leaves (T-991, docs/00 D152), and where to open them. Only for people who
    /// can open them there: accounts of this organisation, never an address from outside or a registrant. A meeting that prevents copying sends
    /// the link alone. An event's notes are its staff's, not its audience's, so they are not sent.
    /// </summary>
    private async Task<(Chat.NoteExcerpt? Agenda, string? Url)> AgendaAsync(BlueChatDbContext db, Meeting meeting, MeetingMail mail, IEnumerable<UserCache> users,
        CancellationToken ct)
    {
        if (mail.Method != "REQUEST" || mail.JoinUrl is not null || meeting.Type is MeetingType.Webinar or MeetingType.TownHall
            || !users.Any(u => u.TenantId == meeting.TenantId && u.Status == UserStatus.Active && u.ExternalTenantId is null
                && string.Equals(u.Email, mail.Email, StringComparison.OrdinalIgnoreCase)))
        {
            return (null, null);
        }

        var html = await db.MeetingNotes.IgnoreQueryFilters().Where(n => n.MeetingId == meeting.Id && n.TenantId == meeting.TenantId && n.DeletedAt == null)
            .Select(n => n.Html).FirstOrDefaultAsync(ct);
        if (string.IsNullOrEmpty(html) || Chat.MessageContent.Excerpt(html, AgendaLength) is not { Text.Length: > 0 } agenda)
        {
            return (null, null);
        }

        return (PreventsCopying(meeting.Options) ? null : agenda, $"{settings.WebUrl}/calendar?notes={meeting.Id}");
    }

    /// <summary>An option that is on unless it was turned off.</summary>
    private static bool IsFalse(string options, string name)
    {
        using var document = System.Text.Json.JsonDocument.Parse(string.IsNullOrWhiteSpace(options) ? "{}" : options);
        return document.RootElement.TryGetProperty(name, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.False;
    }

    private static bool PreventsCopying(string options)
    {
        using var document = System.Text.Json.JsonDocument.Parse(string.IsNullOrWhiteSpace(options) ? "{}" : options);
        return document.RootElement.TryGetProperty("preventCopying", out var prevent) && prevent.ValueKind == System.Text.Json.JsonValueKind.True;
    }

    /// <summary>
    /// The invitee's reply address (docs/00 D141); null without a reply domain and for a webinar registrant, who has no answer to give. It is chosen
    /// with their first invitation and stays: a calendar app takes an update only from the ORGANIZER it knows, so those invited before the domain
    /// was set up keep the organiser's own address.
    /// </summary>
    private async Task<string?> ReplyAddressAsync(BlueChatDbContext db, Meeting meeting, MeetingMail mail, CancellationToken ct)
    {
        if (settings.MeetingReplyDomain is not { } domain || mail.JoinUrl is not null)
        {
            return null;
        }

        var address = mail.Email.Trim().ToLowerInvariant();
        // Someone taken off the meeting gets the cancellation from the same address.
        var theirs = db.MeetingInvitees.IgnoreQueryFilters().AsNoTracking().Where(i => i.TenantId == meeting.TenantId && i.MeetingId == meeting.Id
            && (i.Email == address || db.Users.IgnoreQueryFilters().Any(u => u.Id == i.UserId && u.TenantId == i.TenantId && u.Email != null && u.Email.ToLower() == address)))
            .OrderByDescending(i => i.DeletedAt == null).ThenByDescending(i => i.CreatedAt).ThenBy(i => i.Id);
        var invitee = await theirs.FirstOrDefaultAsync(ct);
        if (invitee is { ReplyToken: null, DeletedAt: null } && mail.Method == "REQUEST"
            && !await db.MeetingMails.IgnoreQueryFilters().AnyAsync(m => m.MeetingId == meeting.Id && m.Email.ToLower() == address && m.Method == "REQUEST"
                && m.JoinUrl == null && m.SentAt != null && m.CreatedAt >= invitee.CreatedAt, ct))
        {
            // Another server may be sending them another mail of this meeting: the first token stays.
            await db.MeetingInvitees.IgnoreQueryFilters().Where(i => i.Id == invitee.Id && i.ReplyToken == null)
                .ExecuteUpdateAsync(set => set.SetProperty(i => i.ReplyToken, MeetingReplyAddresses.NewToken()), ct);
            invitee = await theirs.FirstAsync(ct);
        }

        return invitee?.ReplyToken is null ? null : MeetingReplyAddresses.Address(invitee, domain);
    }

    /// <summary>The organiser's meeting policy's invitation languages (T-628), read within the meeting's organisation.</summary>
    private async Task<IReadOnlyList<string>> InviteLanguagesAsync(Meeting meeting, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<Tenancy.ITenantContext>().Set(meeting.TenantId, null);
        return (await scope.ServiceProvider.GetRequiredService<Policies.IPolicyResolver>().MeetingAsync(meeting.OrganizerId, ct)).MeetingInviteLanguages;
    }

    /// <summary>The meeting's sensitivity label id from its options (camelCase JSON, see MeetingOptionsDto); null when none.</summary>
    private static Guid? LabelId(string options)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(string.IsNullOrWhiteSpace(options) ? "{}" : options);
            return document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                && document.RootElement.TryGetProperty("labelId", out var id) && id.ValueKind == System.Text.Json.JsonValueKind.String
                && id.TryGetGuid(out var value) ? value : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>A guest's one-time code (T-605): the code alone, no calendar, no link to the meeting.</summary>
    private async Task SendCodeAsync(BlueChatDbContext db, Meeting meeting, MeetingMail mail, CancellationToken ct)
    {
        var language = await db.Tenants.IgnoreQueryFilters().Where(t => t.Id == meeting.TenantId).Select(t => t.DefaultLocale).FirstOrDefaultAsync(ct);
        var culture = CultureInfo.GetCultureInfo(language ?? "en");
        string L(string key, params object[] args) => string.Format(culture, JsonStringLocalizerFactory.Get(key, culture), args);
        var code = mail.Passcode ?? throw new InvalidOperationException("A verification mail without its code.");
        var subject = L("meetingMail.verifySubject", meeting.Title);
        var text = L("meetingMail.verifyText", code, (int)GuestVerifyingMinutes);
        var html = "<p>" + WebUtility.HtmlEncode(text) + "</p>";
        await new SmtpSender(settings.Smtp!, clock).SendAsync(new MailMessage(mail.Email, subject, text, html), ct);
    }

    /// <summary>A webinar registration notice (T-652): pending approval, on the waitlist, or turned down; with the webinar's time and page.</summary>
    private async Task SendNoticeAsync(BlueChatDbContext db, Meeting meeting, MeetingMail mail, CancellationToken ct)
    {
        var language = await db.Tenants.IgnoreQueryFilters().Where(t => t.Id == meeting.TenantId).Select(t => t.DefaultLocale).FirstOrDefaultAsync(ct);
        var culture = CultureInfo.GetCultureInfo(language ?? "en");
        string L(string key, params object[] args) => string.Format(culture, JsonStringLocalizerFactory.Get(key, culture), args);
        var kind = mail.Method.ToLowerInvariant();
        var template = await TemplateAsync(db, meeting, kind, ct);
        var subject = template?.Subject ?? L($"meetingMail.{kind}Subject", meeting.Title);
        var when = TimeZoneInfo.ConvertTime(meeting.StartAt, TimeZoneInfo.FindSystemTimeZoneById(meeting.TimeZone)).ToString("f", culture) + " (" + meeting.TimeZone + ")";
        // The recording mail (T-654) carries the registrant's own recording link; the others point at the registration page.
        var page = mail.Method == MeetingMailMethods.Recording && mail.JoinUrl is { } own ? own : $"{settings.WebUrl}/webinar/{meeting.JoinCode}";
        var body = template?.Body ?? L(meeting.Type == MeetingType.TownHall ? "meetingMail.townHallRecordingText" : $"meetingMail.{kind}Text", meeting.Title);
        var text = new StringBuilder().AppendLine(subject).AppendLine(when).AppendLine().AppendLine(body).AppendLine(page).ToString();
        var html = "<p><strong>" + WebUtility.HtmlEncode(subject) + "</strong><br>" + WebUtility.HtmlEncode(when) + "</p><p>" + WebUtility.HtmlEncode(body).Replace("\n", "<br>", StringComparison.Ordinal)
            + "</p><p><a href=\"" + WebUtility.HtmlEncode(page) + "\">" + WebUtility.HtmlEncode(page) + "</a></p>";
        await new SmtpSender(settings.Smtp!, clock).SendAsync(new MailMessage(mail.Email, subject, text, html, FromName: template?.SenderName), ct);
    }

    /// <summary>The organiser's wording of a webinar registrant mail (T-655), if any.</summary>
    private static async Task<WebinarMailTemplate?> TemplateAsync(BlueChatDbContext db, Meeting meeting, string? kind, CancellationToken ct)
    {
        if (kind is null || meeting.Type != MeetingType.Webinar)
        {
            return null;
        }

        var json = await db.Webinars.IgnoreQueryFilters().Where(w => w.MeetingId == meeting.Id).Select(w => w.MailTemplates).FirstOrDefaultAsync(ct);
        return json is null ? null : WebinarMailTemplates.Read(json).GetValueOrDefault(kind);
    }

    /// <summary>How long a guest's code lasts, as told in the mail (the application's GuestVerifying.Lifetime).</summary>
    private const double GuestVerifyingMinutes = 10;

    private static string PartStat(MeetingResponse response) => response switch
    {
        MeetingResponse.Accepted => "ACCEPTED",
        MeetingResponse.Tentative => "TENTATIVE",
        MeetingResponse.Declined => "DECLINED",
        _ => "NEEDS-ACTION",
    };
}

public sealed class MeetingMailWorker(MeetingMails mails, TimeProvider clock, ILogger<MeetingMailWorker> log) : BackgroundService
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(PollInterval, clock);
        do
        {
            try
            {
                await mails.RunAsync(stoppingToken);
            }
            catch (Exception error) when (error is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                log.LogError(error, "Meeting invitation pass failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
