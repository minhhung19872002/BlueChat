using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Audit;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Admin;

public sealed record SegmentDto(Guid Id, string Name, IReadOnlyList<Guid> UserIds);

public sealed record BarrierDto(Guid Id, Guid SegmentA, Guid SegmentB);

public sealed record DlpPolicyDto(Guid Id, string Name, SensitiveInfoTypes Types, IReadOnlyList<string> Keywords, RetentionLocations Locations, bool Enabled,
    bool AllowOverride = false);

public sealed record BarriersDto(IReadOnlyList<SegmentDto> Segments, IReadOnlyList<BarrierDto> Barriers);

public sealed record GetBarriers : IRequest<BarriersDto>;

public sealed record SaveSegment(Guid? Id, string Name, IReadOnlyList<Guid> UserIds) : IRequest<SegmentDto>;

/// <summary>Removes a segment and the barriers that use it.</summary>
public sealed record DeleteSegment(Guid Id) : IRequest;

public sealed record AddBarrier(Guid SegmentA, Guid SegmentB) : IRequest<BarrierDto>;

public sealed record DeleteBarrier(Guid Id) : IRequest;

public sealed record GetDlpPolicies : IRequest<IReadOnlyList<DlpPolicyDto>>;

public sealed record SaveDlpPolicy(Guid? Id, string Name, SensitiveInfoTypes Types, IReadOnlyList<string> Keywords, RetentionLocations Locations, bool Enabled,
    bool AllowOverride = false) : IRequest<DlpPolicyDto>;

public sealed record DeleteDlpPolicy(Guid Id) : IRequest;

public sealed class SaveSegmentValidator : AbstractValidator<SaveSegment>
{
    public SaveSegmentValidator()
    {
        RuleFor(r => r.Name).Must(n => n is not null && n.Trim().Length is > 0 and <= 200).WithErrorCode("policy_name_invalid");
        RuleFor(r => r.UserIds).NotNull().Must(u => u.Count is > 0 and <= 10_000).WithErrorCode("segment_invalid");
    }
}

public sealed class SaveDlpPolicyValidator : AbstractValidator<SaveDlpPolicy>
{
    public SaveDlpPolicyValidator()
    {
        RuleFor(r => r.Name).Must(n => n is not null && n.Trim().Length is > 0 and <= 200).WithErrorCode("policy_name_invalid");
        RuleFor(r => r).Must(r => r.Keywords is not null && r.Keywords.Count <= 200 && r.Keywords.All(k => k is { Length: > 0 and <= 100 })
                && ((r.Types & ~(SensitiveInfoTypes.CreditCard | SensitiveInfoTypes.VnCitizenId | SensitiveInfoTypes.Iban)) == 0) && (r.Types != SensitiveInfoTypes.None || r.Keywords.Count > 0)
                && r.Locations != RetentionLocations.None && (r.Locations & ~(RetentionLocations.Chats | RetentionLocations.ChannelMessages)) == 0)
            .WithErrorCode("dlp_policy_invalid");
    }
}

internal static class BarrierViews
{
    public static SegmentDto Dto(Segment s) => new(s.Id, s.Name, JsonSerializer.Deserialize<List<Guid>>(s.UserIds) ?? []);

    public static DlpPolicyDto Dto(DlpPolicy p) => new(p.Id, p.Name, p.Types, JsonSerializer.Deserialize<List<string>>(p.Keywords) ?? [], p.Locations, p.Enabled,
        p.AllowOverride);

    public static async Task AuditAsync(AuditWriter audit, ICurrentUser user, string action, string entity, Guid id, object value, CancellationToken ct) =>
        await audit.WriteAsync(new AuditEntry(action, AuditResult.Success, user.TenantId, user.UserId, Entity: entity, EntityId: id.ToString(),
            NewValueJson: JsonSerializer.Serialize(value)), ct);
}

public sealed class GetBarriersHandler(BlueChatDbContext db) : IRequestHandler<GetBarriers, BarriersDto>
{
    public async Task<BarriersDto> Handle(GetBarriers request, CancellationToken ct) => new(
        (await db.Segments.AsNoTracking().OrderBy(s => s.Name).ToListAsync(ct)).Select(BarrierViews.Dto).ToList(),
        await db.InformationBarriers.AsNoTracking().Select(b => new BarrierDto(b.Id, b.SegmentA, b.SegmentB)).ToListAsync(ct));
}

public sealed class SaveSegmentHandler(BlueChatDbContext db, ICurrentUser user, AuditWriter audit, BarrierEnforcement enforcement) : IRequestHandler<SaveSegment, SegmentDto>
{
    public async Task<SegmentDto> Handle(SaveSegment request, CancellationToken ct)
    {
        var ids = request.UserIds.Distinct().ToList();
        if (await db.Users.CountAsync(u => ids.Contains(u.Id), ct) != ids.Count)
        {
            throw AppException.BadRequest("segment_invalid");
        }

        var segment = request.Id is { } id ? await db.Segments.FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw AppException.NotFound("segment_not_found")
            : db.Segments.Add(new Segment { Name = "" }).Entity;
        segment.Name = request.Name.Trim();
        segment.UserIds = JsonSerializer.Serialize(ids);
        await db.SaveChangesAsync(ct);
        var dto = BarrierViews.Dto(segment);
        await BarrierViews.AuditAsync(audit, user, request.Id is null ? "segment.create" : "segment.update", "segment", segment.Id, dto, ct);
        // Someone new in a segment may now be kept apart from people they share chats or teams with.
        await enforcement.ApplyAsync(ct);
        return dto;
    }
}

public sealed class DeleteSegmentHandler(BlueChatDbContext db, ICurrentUser user, AuditWriter audit, TimeProvider clock) : IRequestHandler<DeleteSegment>
{
    public async Task Handle(DeleteSegment request, CancellationToken ct)
    {
        var segment = await db.Segments.FirstOrDefaultAsync(s => s.Id == request.Id, ct) ?? throw AppException.NotFound("segment_not_found");
        var now = clock.GetUtcNow();
        segment.DeletedAt = now;
        await db.InformationBarriers.Where(b => b.SegmentA == segment.Id || b.SegmentB == segment.Id).ExecuteUpdateAsync(s => s.SetProperty(b => b.DeletedAt, now), ct);
        await db.SaveChangesAsync(ct);
        await BarrierViews.AuditAsync(audit, user, "segment.delete", "segment", segment.Id, new { segment.Name }, ct);
    }
}

public sealed class AddBarrierHandler(BlueChatDbContext db, ICurrentUser user, AuditWriter audit, BarrierEnforcement enforcement) : IRequestHandler<AddBarrier, BarrierDto>
{
    public async Task<BarrierDto> Handle(AddBarrier request, CancellationToken ct)
    {
        if (request.SegmentA == request.SegmentB || await db.Segments.CountAsync(s => s.Id == request.SegmentA || s.Id == request.SegmentB, ct) != 2)
        {
            throw AppException.BadRequest("segment_invalid");
        }

        var existing = await db.InformationBarriers.FirstOrDefaultAsync(b => (b.SegmentA == request.SegmentA && b.SegmentB == request.SegmentB)
            || (b.SegmentA == request.SegmentB && b.SegmentB == request.SegmentA), ct);
        var barrier = existing ?? db.InformationBarriers.Add(new InformationBarrier { SegmentA = request.SegmentA, SegmentB = request.SegmentB }).Entity;
        await db.SaveChangesAsync(ct);
        var dto = new BarrierDto(barrier.Id, barrier.SegmentA, barrier.SegmentB);
        await BarrierViews.AuditAsync(audit, user, "barrier.create", "barrier", barrier.Id, dto, ct);
        await enforcement.ApplyAsync(ct);
        return dto;
    }
}

public sealed class DeleteBarrierHandler(BlueChatDbContext db, ICurrentUser user, AuditWriter audit, TimeProvider clock) : IRequestHandler<DeleteBarrier>
{
    public async Task Handle(DeleteBarrier request, CancellationToken ct)
    {
        var barrier = await db.InformationBarriers.FirstOrDefaultAsync(b => b.Id == request.Id, ct) ?? throw AppException.NotFound("barrier_not_found");
        barrier.DeletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await BarrierViews.AuditAsync(audit, user, "barrier.delete", "barrier", barrier.Id, new { barrier.SegmentA, barrier.SegmentB }, ct);
    }
}

public sealed class GetDlpPoliciesHandler(BlueChatDbContext db) : IRequestHandler<GetDlpPolicies, IReadOnlyList<DlpPolicyDto>>
{
    public async Task<IReadOnlyList<DlpPolicyDto>> Handle(GetDlpPolicies request, CancellationToken ct) =>
        (await db.DlpPolicies.AsNoTracking().OrderBy(p => p.Name).ToListAsync(ct)).Select(BarrierViews.Dto).ToList();
}

public sealed class SaveDlpPolicyHandler(BlueChatDbContext db, ICurrentUser user, AuditWriter audit) : IRequestHandler<SaveDlpPolicy, DlpPolicyDto>
{
    public async Task<DlpPolicyDto> Handle(SaveDlpPolicy request, CancellationToken ct)
    {
        var policy = request.Id is { } id ? await db.DlpPolicies.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw AppException.NotFound("policy_not_found")
            : db.DlpPolicies.Add(new DlpPolicy { Name = "" }).Entity;
        policy.Name = request.Name.Trim();
        policy.Types = request.Types;
        policy.Keywords = JsonSerializer.Serialize(request.Keywords.Select(k => k.Trim()).Where(k => k.Length > 0).Distinct().ToList());
        policy.Locations = request.Locations;
        policy.Enabled = request.Enabled;
        policy.AllowOverride = request.AllowOverride;
        await db.SaveChangesAsync(ct);
        var dto = BarrierViews.Dto(policy);
        await BarrierViews.AuditAsync(audit, user, request.Id is null ? "dlp.create" : "dlp.update", "dlp_policy", policy.Id, dto, ct);
        return dto;
    }
}

public sealed class DeleteDlpPolicyHandler(BlueChatDbContext db, ICurrentUser user, AuditWriter audit, TimeProvider clock) : IRequestHandler<DeleteDlpPolicy>
{
    public async Task Handle(DeleteDlpPolicy request, CancellationToken ct)
    {
        var policy = await db.DlpPolicies.FirstOrDefaultAsync(p => p.Id == request.Id, ct) ?? throw AppException.NotFound("policy_not_found");
        policy.DeletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await BarrierViews.AuditAsync(audit, user, "dlp.delete", "dlp_policy", policy.Id, new { policy.Name }, ct);
    }
}
