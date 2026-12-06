using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.People;

/// <summary>
/// What guests cannot do (T-240, docs/00 D65), from Microsoft Learn "Guest experience in Teams"
/// (learn.microsoft.com/microsoftteams/guest-experience, updated 2026-02-04, read 2026-12-06): a guest cannot "Create a team",
/// "Discover and join a public team", "Create meetings or access schedules", "Add apps (tabs, bots, or connectors)".
/// </summary>
public static class GuestRules
{
    public static Task<bool> IsGuestAsync(BlueChatDbContext db, ICurrentUser user, CancellationToken ct) =>
        db.Users.AnyAsync(u => u.Id == user.UserId && u.IsGuest, ct);

    public static async Task RequireMemberAsync(BlueChatDbContext db, ICurrentUser user, CancellationToken ct)
    {
        if (await IsGuestAsync(db, user, ct))
        {
            throw AppException.Forbidden("guest_not_allowed");
        }
    }
}
