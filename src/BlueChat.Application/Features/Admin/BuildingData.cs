using System.Net;
using System.Net.Sockets;
using BlueChat.Domain;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Tenancy;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace BlueChat.Application.Features.Admin;

/// <summary>A problem on one line of an uploaded file: columns, address, range, name, flag or overlap (with the line it overlaps).</summary>
public sealed record BuildingDataProblem(int Line, string Problem, int? OtherLine = null);

/// <summary>Networks stored; with problems, nothing was stored.</summary>
public sealed record BuildingDataResultDto(int Networks, IReadOnlyList<BuildingDataProblem> Problems);

public sealed record NetworkSiteDto(string NetworkIp, int NetworkRange, string NetworkName, string BuildingName, string? City, string? Country, bool InsideCorp,
    string? PublicIp);

/// <summary>Replace the tenant's building data with a file (T-242, docs/00 D53).</summary>
public sealed record UploadBuildingData(string Content) : IRequest<BuildingDataResultDto>;

public sealed record GetBuildingData : IRequest<IReadOnlyList<NetworkSiteDto>>;

/// <summary>
/// The tenant's networks and their buildings, so call quality can be read by building (spec 10.2 "theo vị trí"). The file is the one
/// Microsoft Learn "Upload tenant and building data in Call Quality Dashboard" describes (updated 2026-07-22, read 2026-12-07), so an
/// organisation keeps one list: no header ("The first line of the data file is expected to be real data"), comma or TAB separated,
/// columns NetworkIP, NetworkName, NetworkRange, BuildingName, OwnershipType, BuildingType, BuildingOfficeType, City, ZipCode, Country,
/// State, Region, InsideCorp, ExpressRoute, VPN and PublicIP (optional). New uploads "are checked for any overlapping ranges": here an
/// overlap rejects the file. BlueChat keeps the columns it reads by (address, range, names, city, country, InsideCorp, PublicIP).
/// </summary>
public static class BuildingData
{
    public const int MaxNetworks = 20_000;
    public const int MaxBytes = 4 * 1024 * 1024;

    public sealed record Network(int Line, IPAddress Address, int Range, NetworkSite Site);

    public static (List<Network> Networks, List<BuildingDataProblem> Problems) Parse(string content)
    {
        var networks = new List<Network>();
        var problems = new List<BuildingDataProblem>();
        var lines = content.Replace("\r\n", "\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = i + 1;
            var text = lines[i].Trim('﻿', ' ', '\r');
            if (text.Length == 0)
            {
                continue;
            }

            var cells = text.Split(text.Contains('\t') ? '\t' : ',').Select(c => c.Trim()).ToArray();
            if (cells.Length is < 14 or > 16)
            {
                problems.Add(new(line, "columns"));
                continue;
            }

            if (!IPAddress.TryParse(cells[0], out var address) || address.AddressFamily is not (AddressFamily.InterNetwork or AddressFamily.InterNetworkV6))
            {
                problems.Add(new(line, "address"));
                continue;
            }

            var max = address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
            if (!int.TryParse(cells[2], out var range) || range < 8 || range > max || !IsNetworkStart(address, range))
            {
                problems.Add(new(line, "range"));
                continue;
            }

            if (cells[1].Length is 0 or > 200 || cells[3].Length is 0 or > 200 || cells[7].Length > 100 || cells[9].Length > 100)
            {
                problems.Add(new(line, "name"));
                continue;
            }

            if (Flag(cells[12]) is not { } inside || Flag(cells[13]) is null || (cells.Length > 14 && cells[14].Length > 0 && Flag(cells[14]) is null))
            {
                problems.Add(new(line, "flag"));
                continue;
            }

            IPAddress? publicIp = null;
            if (cells.Length > 15 && cells[15].Length > 0 && !IPAddress.TryParse(cells[15], out publicIp))
            {
                problems.Add(new(line, "address"));
                continue;
            }

            networks.Add(new(line, address, range, new NetworkSite
            {
                NetworkIp = address.ToString(), NetworkRange = range, NetworkName = cells[1], BuildingName = cells[3],
                City = cells[7].Length > 0 ? cells[7] : null, Country = cells[9].Length > 0 ? cells[9] : null, InsideCorp = inside,
                PublicIp = publicIp?.ToString(),
            }));
        }

        if (networks.Count > MaxNetworks)
        {
            problems.Add(new(networks[MaxNetworks].Line, "too_many"));
        }

        // Overlaps: sorted by first address, a network overlaps one before it when it starts inside it.
        foreach (var family in networks.GroupBy(n => n.Address.AddressFamily))
        {
            var sorted = family.OrderBy(n => Number(n.Address)).ThenBy(n => n.Range).ToList();
            Network? widest = null;
            foreach (var n in sorted)
            {
                if (widest is not null && Contains(widest.Address, widest.Range, n.Address))
                {
                    problems.Add(new(n.Line, "overlap", widest.Line));
                    continue;
                }

                widest = n;
            }
        }

        problems.Sort((a, b) => a.Line.CompareTo(b.Line));
        return (networks, problems);
    }

    /// <summary>
    /// The building of an address: the narrowest network holding it, else the one network whose PublicIP it is (the address the
    /// server sees is a NAT's when people come over the internet; Microsoft's PublicIP column names that egress address).
    /// </summary>
    public static string? Match(IReadOnlyList<NetworkSite> sites, IPAddress? address)
    {
        if (address is null)
        {
            return null;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        NetworkSite? best = null;
        foreach (var site in sites)
        {
            if (IPAddress.TryParse(site.NetworkIp, out var network) && network.AddressFamily == address.AddressFamily
                && Contains(network, site.NetworkRange, address) && (best is null || site.NetworkRange > best.NetworkRange))
            {
                best = site;
            }
        }

        if (best is not null)
        {
            return best.BuildingName;
        }

        var text = address.ToString();
        var egress = sites.Where(s => s.PublicIp == text).Select(s => s.BuildingName).Distinct().ToList();
        return egress.Count == 1 ? egress[0] : null;
    }

    private static bool? Flag(string cell) => cell switch
    {
        "1" or "true" or "True" or "TRUE" => true,
        "0" or "false" or "False" or "FALSE" => false,
        _ => null,
    };

    private static System.Numerics.BigInteger Number(IPAddress address) => new(address.GetAddressBytes(), isUnsigned: true, isBigEndian: true);

    private static bool IsNetworkStart(IPAddress address, int range) => Contains(address, range, address) && Mask(address, range) == Number(address);

    private static System.Numerics.BigInteger Mask(IPAddress address, int range)
    {
        var bits = address.GetAddressBytes().Length * 8;
        var all = (System.Numerics.BigInteger.One << bits) - 1;
        var host = (System.Numerics.BigInteger.One << (bits - range)) - 1;
        return Number(address) & (all ^ host);
    }

    private static bool Contains(IPAddress network, int range, IPAddress address) =>
        network.AddressFamily == address.AddressFamily && Mask(address, range) == Mask(network, range);
}

/// <summary>The tenant's networks for matching, cached per tenant on this node; an upload drops the entry here.</summary>
public sealed class NetworkSites(BlueChatDbContext db, IMemoryCache cache)
{
    private static string Key(Guid tenantId) => $"bc:network-sites:{tenantId}";

    public async Task<IReadOnlyList<NetworkSite>> ForTenantAsync(Guid tenantId, CancellationToken ct) =>
        (await cache.GetOrCreateAsync(Key(tenantId), async entry =>
        {
            // Other nodes see an upload within this time.
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5);
            return (IReadOnlyList<NetworkSite>)await db.NetworkSites.AsNoTracking().ToListAsync(ct);
        }))!;

    public void Forget(Guid tenantId) => cache.Remove(Key(tenantId));
}

public sealed class UploadBuildingDataValidator : AbstractValidator<UploadBuildingData>
{
    public UploadBuildingDataValidator() => RuleFor(r => r.Content).NotNull().MaximumLength(BuildingData.MaxBytes);
}

public sealed class UploadBuildingDataHandler(BlueChatDbContext db, ITenantContext tenant, NetworkSites sites) : IRequestHandler<UploadBuildingData, BuildingDataResultDto>
{
    public async Task<BuildingDataResultDto> Handle(UploadBuildingData request, CancellationToken ct)
    {
        var (networks, problems) = BuildingData.Parse(request.Content);
        if (problems.Count > 0)
        {
            return new BuildingDataResultDto(0, problems.Take(100).ToList());
        }

        // The file replaces the list (an empty file clears it).
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.NetworkSites.ExecuteDeleteAsync(ct);
        db.NetworkSites.AddRange(networks.Select(n => n.Site));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        sites.Forget(tenant.TenantId!.Value);
        return new BuildingDataResultDto(networks.Count, []);
    }
}

public sealed class GetBuildingDataHandler(BlueChatDbContext db) : IRequestHandler<GetBuildingData, IReadOnlyList<NetworkSiteDto>>
{
    public async Task<IReadOnlyList<NetworkSiteDto>> Handle(GetBuildingData request, CancellationToken ct) =>
        await db.NetworkSites.AsNoTracking().OrderBy(s => s.BuildingName).ThenBy(s => s.NetworkIp)
            .Select(s => new NetworkSiteDto(s.NetworkIp, s.NetworkRange, s.NetworkName, s.BuildingName, s.City, s.Country, s.InsideCorp, s.PublicIp))
            .ToListAsync(ct);
}
