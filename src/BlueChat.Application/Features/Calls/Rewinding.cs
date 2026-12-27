using System.Text.RegularExpressions;
using BlueChat.Domain;
using BlueChat.Infrastructure.Calls;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Tenancy;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Calls;

// Rewinding a live town hall (T-1020, docs/00 D158). Microsoft Support "Attend a town hall in Microsoft Teams" (undated, read 2026-12-27): "Rewind to
// previous moments during a town hall or watch from the beginning if you join after it starts."

/// <summary>One part that can be watched: its files are at <c>rewind/{Number}/{file}</c>, listed by its <c>manifest.json</c>.</summary>
public sealed record RewindPartDto(int Number, long StartMs, long DurationMs);

/// <param name="Available">The event is being kept; false: there is nothing to rewind to.</param>
/// <param name="StartedAt">When it began being kept; null until the first part is stored.</param>
public sealed record RewindDto(bool Available, DateTimeOffset? StartedAt, IReadOnlyList<RewindPartDto> Parts);

/// <param name="Pass">A guest's pass (T-178); null: the caller's own session.</param>
public sealed record GetRewind(Guid CallId, string? Pass = null, bool Guest = false) : IRequest<RewindDto>;

public sealed record GetRewindFile(Guid CallId, int Part, string File, string? Pass = null, bool Guest = false) : IRequest<RecordingFileDto>;

/// <summary>Whoever is in the event now, and only while it is live: the same people who are watching it.</summary>
public sealed class RewindAccess(BlueChatDbContext db, ICurrentUser currentUser, ITenantContext tenant, GuestPasses passes)
{
    public async Task<Rewind?> FindAsync(Guid callId, bool guest, string? sealedPass, CancellationToken ct)
    {
        Guid person;
        if (guest)
        {
            var pass = passes.Read(sealedPass) ?? throw AppException.NotFound("call_not_found");
            tenant.Set(pass.TenantId, null);
            person = pass.GuestId;
        }
        else
        {
            person = currentUser.UserId;
        }

        if (!await db.CallParticipants.AnyAsync(p => p.CallId == callId && p.UserId == person && p.Response == CallResponse.Joined
                && (p.GuestName != null) == guest && db.Calls.Any(c => c.Id == callId && c.State != CallState.Ended), ct))
        {
            throw AppException.NotFound("call_not_found");
        }

        return await db.Rewinds.AsNoTracking().FirstOrDefaultAsync(r => r.CallId == callId && r.EndedAt == null, ct);
    }
}

public sealed class GetRewindHandler(RewindAccess access, Rewinds rewinds) : IRequestHandler<GetRewind, RewindDto>
{
    public async Task<RewindDto> Handle(GetRewind request, CancellationToken ct)
    {
        if (await access.FindAsync(request.CallId, request.Guest, request.Pass, ct) is not { } rewind)
        {
            return new RewindDto(false, null, []);
        }

        var index = await rewinds.IndexAsync(rewind, ct);
        return new RewindDto(true, index?.StartedAt, [.. (index?.Parts ?? []).Select(p => new RewindPartDto(p.Number, p.StartMs, p.DurationMs))]);
    }
}

public sealed partial class GetRewindFileHandler(RewindAccess access, BlueChat.Infrastructure.Configuration.BcSettings settings)
    : IRequestHandler<GetRewindFile, RecordingFileDto>
{
    /// <summary>The names a recorder gives: nothing that leads out of the part's folder.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,120}\.(webm|json)\z")]
    private static partial Regex Name();

    public async Task<RecordingFileDto> Handle(GetRewindFile request, CancellationToken ct)
    {
        if (request.Part < 0 || !Name().IsMatch(request.File)
            || await access.FindAsync(request.CallId, request.Guest, request.Pass, ct) is not { } rewind)
        {
            throw AppException.NotFound("recording_not_found");
        }

        return new RecordingFileDto(settings.RecordingsBucket, Rewinds.KeyOf(rewind, $"part-{request.Part}/{request.File}"));
    }
}
