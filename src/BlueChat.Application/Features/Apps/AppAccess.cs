using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Policies;

namespace BlueChat.Application.Features.Apps;

/// <summary>Whether the caller's app permission policy lets them use one of BlueChat's apps (T-237, docs/00 D73).</summary>
public static class AppAccess
{
    public static async Task RequireAsync(IPolicyResolver policies, ICurrentUser user, string app, CancellationToken ct)
    {
        if (!(await policies.AppsAsync(user.UserId, ct)).Allows(app))
        {
            throw AppException.Forbidden("app_blocked");
        }
    }
}
