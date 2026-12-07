using BlueChat.Api.Web;
using BlueChat.Application.Features.Apps;
using BlueChat.Domain;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>The organisation's tab apps (T-213, T-214, docs/00 D87): added, changed, turned off and deleted by admins.</summary>
[ApiController]
[Authorize]
[Route("api/v1/admin/apps")]
public sealed class AdminAppsController(IMediator mediator) : ControllerBase
{
    public sealed record AppBody(string Name, string? Description, string BlueIdClientId, string ContentUrl, IReadOnlyList<string>? ValidDomains, bool Enabled = true);

    [HttpGet]
    [RequirePermission(Permissions.PoliciesView)]
    public async Task<ApiResponse<IReadOnlyList<TenantAppDto>>> List(CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new GetTenantApps(), ct));

    [HttpPost]
    [RequirePermission(Permissions.PoliciesEdit)]
    public async Task<ApiResponse<TenantAppDto>> Create(AppBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SaveTenantApp(null, body.Name ?? "", body.Description, body.BlueIdClientId ?? "", body.ContentUrl ?? "",
            body.ValidDomains ?? [], body.Enabled), ct));

    [HttpPut("{id:guid}")]
    [RequirePermission(Permissions.PoliciesEdit)]
    public async Task<ApiResponse<TenantAppDto>> Update(Guid id, AppBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SaveTenantApp(id, body.Name ?? "", body.Description, body.BlueIdClientId ?? "", body.ContentUrl ?? "",
            body.ValidDomains ?? [], body.Enabled), ct));

    [HttpDelete("{id:guid}")]
    [RequirePermission(Permissions.PoliciesEdit)]
    public async Task<ApiResponse<bool>> Delete(Guid id, CancellationToken ct)
    {
        await mediator.Send(new DeleteTenantApp(id), ct);
        return ApiResponse.Ok(true);
    }
}

/// <summary>The organisation's apps for people: those they may add as tabs, and the token a tab's page asks for (contract 9.1).</summary>
[ApiController]
[Authorize]
[Route("api/v1/apps")]
[SelfGuarded("Apps of the caller's own organisation (tenant filter); the token is the caller's own, traded at BlueID, which checks the app's pre-authorization.")]
public sealed class AppsController(IMediator mediator) : ControllerBase
{
    [HttpGet]
    public async Task<ApiResponse<IReadOnlyList<AppTabInfo>>> Available(CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new GetAvailableApps(), ct));

    /// <summary>The person's token for the app's API (<c>aud = api://{clientId}</c>, at most 15 minutes). Never cached by the browser.</summary>
    [HttpPost("{id:guid}/token")]
    public async Task<ApiResponse<BlueChat.Infrastructure.Identity.AppTabToken>> Token(Guid id, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return ApiResponse.Ok(await mediator.Send(new GetAppTabToken(id), ct));
    }
}
