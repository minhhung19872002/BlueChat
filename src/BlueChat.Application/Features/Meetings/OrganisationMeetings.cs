using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Tenancy;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Meetings;

/// <summary>
/// Graph's online meetings with the application permission OnlineMeetings.ReadWrite.All (learn.microsoft.com/graph/api/application-post-onlinemeetings,
/// updated 2026-10-28; onlinemeeting-update, updated 2026-11-17; onlinemeeting-delete, updated 2026-10-28; read 2026-12-13): the application
/// works "on behalf of" the user named in the path, <c>/users/{userId}/onlineMeetings</c>. BlueChat role <c>Meetings.ReadWrite.All</c>
/// (T-215, docs/00 D89): the request then acts as that person, the meeting's organiser — the organiser's own rules, invitations and
/// notices. Graph also needs an application access policy per user; in BlueChat the tenant administrator's grant of the role is that policy
/// for the whole organisation.
/// </summary>
public sealed record ActAsMeetingOrganiser(Guid UserId) : IRequest;

public sealed class ActAsMeetingOrganiserHandler(BlueChatDbContext db, ITenantContext tenant, JobIdentity identity) : IRequestHandler<ActAsMeetingOrganiser>
{
    public async Task Handle(ActAsMeetingOrganiser request, CancellationToken ct)
    {
        var person = await db.Users.AsNoTracking().AnyAsync(u => u.Id == request.UserId && u.Status == UserStatus.Active && !u.IsGuest
            && u.ExternalTenantId == null && u.BotId == null && u.ApplicationClientId == null, ct);
        if (!person || tenant.TenantId is not { } tenantId || await identity.ActAsAsync(tenantId, request.UserId, ct) != ResolveFailure.None)
        {
            throw AppException.NotFound("user_not_found");
        }
    }
}
