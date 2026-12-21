using BlueChat.Api.Web;
using BlueChat.Application.Features.Meetings;
using BlueChat.Domain;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>The organisation's holidays (T-857): everyone reads them; admins who edit policies add and delete them.</summary>
[ApiController]
[Authorize]
[Route("api/v1")]
public sealed class HolidaysController(IMediator mediator) : ControllerBase
{
    [HttpGet("holidays")]
    [SelfGuarded("Everyone in the tenant sees its holidays; the tenant filter scopes the list.")]
    public async Task<ApiResponse<IReadOnlyList<HolidayDto>>> List(CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetHolidays(), ct));

    [HttpPost("admin/holidays")]
    [RequirePermission(Permissions.PoliciesEdit)]
    public async Task<ApiResponse<HolidayDto>> Add([FromBody] AddHoliday request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(request, ct));

    [HttpDelete("admin/holidays/{id:guid}")]
    [RequirePermission(Permissions.PoliciesEdit)]
    public async Task<ApiResponse<object>> Delete(Guid id, CancellationToken ct)
    {
        await mediator.Send(new DeleteHoliday(id), ct);
        return ApiResponse.Ok<object>(new { deleted = true });
    }
}
