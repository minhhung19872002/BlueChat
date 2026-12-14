using System.Text.RegularExpressions;
using BlueChat.Application.Features.Meetings;
using BlueChat.Domain;
using BlueChat.Infrastructure.Calls;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Calls;

/// <summary>
/// Signs, at the moment someone joins by a meeting's link, that a program rather than a person drives the browser (T-515; Microsoft Learn
/// "Manage external bots and their access to meetings", updated 2026-11-24, read 2026-12-14: bots are detected from "join-time" signals,
/// "Some bots may not be detected" and "Detection may incorrectly identify a human participant as a bot"). BlueChat's own signals: the
/// browser says it is under automation (navigator.webdriver), or its user agent names a headless browser, an automation tool or an HTTP
/// library. A client that says nothing about itself is not suspected on that alone.
/// </summary>
public static partial class BotSignals
{
    [GeneratedRegex(@"HeadlessChrome|PhantomJS|Puppeteer|Playwright|Selenium|WebDriver|\b(bot|crawler|spider)\b|python-|aiohttp|"
        + @"curl/|Wget/|Go-http-client|node-fetch|undici|axios/|okhttp|Java/|libwww|HttpClient", RegexOptions.IgnoreCase)]
    private static partial Regex AutomatedAgent();

    public static bool Suspected(string? userAgent, bool automated) =>
        automated || (!string.IsNullOrWhiteSpace(userAgent) && AutomatedAgent().IsMatch(userAgent));
}

/// <summary>An organiser says a participant marked as a suspected bot is a person (T-515, "This is not a bot"): the mark goes for this meeting.</summary>
public sealed record ClearSuspectedBot(Guid CallId, Guid UserId) : IRequest<CallDto>;

public sealed class ClearSuspectedBotValidator : AbstractValidator<ClearSuspectedBot>
{
    public ClearSuspectedBotValidator()
    {
        RuleFor(r => r.CallId).NotEmpty();
        RuleFor(r => r.UserId).NotEmpty();
    }
}

public sealed class ClearSuspectedBotHandler(BlueChatDbContext db, ICurrentUser currentUser, CallAccess access, MeetingRooms rooms)
    : IRequestHandler<ClearSuspectedBot, CallDto>
{
    public async Task<CallDto> Handle(ClearSuspectedBot request, CancellationToken ct)
    {
        var call = await access.RequireAsync(request.CallId, ct);
        var meeting = await rooms.ForChatAsync(call.ConversationId, ct) ?? throw AppException.NotFound("meeting_not_found");
        if (!Organizers.Includes(meeting, currentUser.UserId))
        {
            throw AppException.Forbidden("lobby_admit_forbidden");
        }

        var target = await db.CallParticipants.FirstOrDefaultAsync(p => p.CallId == call.Id && p.UserId == request.UserId && p.SuspectedBot, ct)
            ?? throw AppException.NotFound("call_participant_not_found");
        target.SuspectedBot = false;
        await db.SaveChangesAsync(ct);
        await access.PublishAsync(call, "call.changed", ct);
        return await access.DtoAsync(call, ct);
    }
}
