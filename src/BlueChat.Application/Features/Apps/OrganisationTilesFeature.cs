using BlueChat.Infrastructure.Identity;
using MediatR;

namespace BlueChat.Application.Features.Apps;

/// <summary>The organisation's custom app tiles from BlueAdmin (P-CHAT-15), for the apps page; empty when there are none to show.</summary>
public sealed record GetOrganisationTiles : IRequest<IReadOnlyList<OrganisationTile>>;

public sealed class GetOrganisationTilesHandler(OrganisationTiles tiles) : IRequestHandler<GetOrganisationTiles, IReadOnlyList<OrganisationTile>>
{
    public Task<IReadOnlyList<OrganisationTile>> Handle(GetOrganisationTiles request, CancellationToken ct) => tiles.ListAsync(ct);
}
