using System.Globalization;
using System.Net;
using BlueChat.Application.Features.Meetings;
using BlueChat.Domain;
using BlueChat.Infrastructure.Localization;
using BlueChat.Infrastructure.Meetings;
using BlueChat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Api.Web;

/// <summary>
/// Answering an invitation from its mail (spec §9.2 "nhận phản hồi trả lời qua liên kết trong thư", T-144), without an
/// account: GET shows the meeting and one button, POST (that button) records the answer. Outside /api, so a BlueChat cookie
/// a guest may also have does not make the form a cookie request that would need the CSRF header; the signed token is the
/// only authority. The page is server-rendered HTML in the tenant's language, with no script.
/// </summary>
public static class MeetingResponseEndpoints
{
    public const string Path = "/invite/respond";

    public static void MapMeetingResponses(this WebApplication app)
    {
        app.MapGet(Path, async (string? t, string? r, MeetingResponseLinks links, BlueChatDbContext db, CancellationToken ct) =>
        {
            var (claim, meeting, culture) = await LoadAsync(t, links, db, ct);
            if (meeting is null || !TryParse(r, out var response))
            {
                return Page(culture, "invite.invalidTitle", "invite.invalidBody", null, HttpStatusCode.BadRequest);
            }

            var zone = TimeZoneInfo.FindSystemTimeZoneById(meeting.TimeZone);
            var when = TimeZoneInfo.ConvertTime(meeting.StartAt, zone).ToString("f", culture) + " (" + meeting.TimeZone + ")";
            var form = $"""
                <form method="post" action="{Path}">
                  <input type="hidden" name="t" value="{WebUtility.HtmlEncode(t)}">
                  <input type="hidden" name="r" value="{response.ToString().ToLowerInvariant()}">
                  <button type="submit">{Html(Text(culture, $"invite.confirm.{response.ToString().ToLowerInvariant()}"))}</button>
                </form>
                """;
            return Page(culture, null, null, $"<h1>{Html(meeting.Title)}</h1><p>{Html(when)}</p><p>{Html(claim!.Email)}</p>{form}",
                HttpStatusCode.OK, meeting.CancelledAt is not null ? "invite.cancelled" : null);
        }).AllowAnonymous();

        app.MapPost(Path, async (HttpContext http, MeetingResponseLinks links, InvitationAnswers answers, BlueChatDbContext db, CancellationToken ct) =>
        {
            var form = await http.Request.ReadFormAsync(ct);
            var (claim, meeting, culture) = await LoadAsync(form["t"], links, db, ct);
            if (meeting is null || !TryParse(form["r"], out var response))
            {
                return Page(culture, "invite.invalidTitle", "invite.invalidBody", null, HttpStatusCode.BadRequest);
            }

            if (meeting.CancelledAt is not null)
            {
                return Page(culture, "invite.cancelled", null, $"<h1>{Html(meeting.Title)}</h1>", HttpStatusCode.Conflict);
            }

            // The invitee by address: a guest's own row, or a member of the organisation whose directory address it is.
            var invitee = await db.MeetingInvitees.IgnoreQueryFilters()
                .Where(i => i.TenantId == claim!.TenantId && i.MeetingId == meeting.Id && i.DeletedAt == null
                    && (i.Email == claim.Email || db.Users.IgnoreQueryFilters().Any(u => u.Id == i.UserId && u.TenantId == claim.TenantId && u.Email != null && u.Email.ToLower() == claim.Email)))
                .FirstOrDefaultAsync(ct);
            if (invitee is null || !await answers.RecordAsync(invitee, response, ct))
            {
                return Page(culture, "invite.invalidTitle", "invite.notInvited", null, HttpStatusCode.NotFound);
            }

            return Page(culture, $"invite.done.{response.ToString().ToLowerInvariant()}", null, $"<h1>{Html(meeting.Title)}</h1>", HttpStatusCode.OK);
        }).AllowAnonymous().DisableAntiforgery();
    }

    private static async Task<(MeetingResponseLinks.Claim? Claim, Meeting? Meeting, CultureInfo Culture)> LoadAsync(string? token,
        MeetingResponseLinks links, BlueChatDbContext db, CancellationToken ct)
    {
        var fallback = CultureInfo.GetCultureInfo(JsonStringLocalizerFactory.Fallback);
        if (!links.TryRead(token, out var claim))
        {
            return (null, null, fallback);
        }

        var meeting = await db.Meetings.IgnoreQueryFilters()
            .FirstOrDefaultAsync(m => m.Id == claim!.MeetingId && m.TenantId == claim.TenantId && m.DeletedAt == null, ct);
        var language = await db.Tenants.IgnoreQueryFilters().Where(x => x.Id == claim!.TenantId).Select(x => x.DefaultLocale).FirstOrDefaultAsync(ct);
        return (claim, meeting, language is null ? fallback : CultureInfo.GetCultureInfo(language));
    }

    private static bool TryParse(string? value, out MeetingResponse response)
    {
        response = value switch
        {
            "accepted" => MeetingResponse.Accepted,
            "tentative" => MeetingResponse.Tentative,
            "declined" => MeetingResponse.Declined,
            _ => MeetingResponse.None,
        };
        return response != MeetingResponse.None;
    }

    private static string Text(CultureInfo culture, string key) => JsonStringLocalizerFactory.Get(key, culture);

    private static string Html(string text) => WebUtility.HtmlEncode(text);

    private const string Style =
        "body{font-family:system-ui,sans-serif;max-width:32rem;margin:3rem auto;padding:0 1rem;line-height:1.5}" +
        "button{font:inherit;padding:.5rem 1rem;border-radius:.4rem;border:1px solid #888;cursor:pointer}";

    private static IResult Page(CultureInfo culture, string? titleKey, string? bodyKey, string? content, HttpStatusCode status, string? noteKey = null)
    {
        var title = titleKey is null ? "BlueChat" : Text(culture, titleKey);
        var html = $"""
            <!doctype html>
            <html lang="{culture.TwoLetterISOLanguageName}">
            <head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>{Html(title)}</title>
            <style>{Style}</style></head>
            <body>
            {(titleKey is null ? "" : $"<h1>{Html(title)}</h1>")}
            {(bodyKey is null ? "" : $"<p>{Html(Text(culture, bodyKey))}</p>")}
            {(noteKey is null ? "" : $"<p><strong>{Html(Text(culture, noteKey))}</strong></p>")}
            {content}
            </body></html>
            """;
        return Results.Content(html, "text/html; charset=utf-8", statusCode: (int)status);
    }
}
