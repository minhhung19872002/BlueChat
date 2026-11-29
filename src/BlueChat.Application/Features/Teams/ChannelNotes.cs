using BlueChat.Domain;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Teams;

/// <summary>A channel's Notes tab (T-084, spec 8.3: "soạn thảo chung dạng trang đơn giản"): one rich-text page that the
/// channel's readers read and its writers edit. A save names the version it started from; a save from an older version is
/// refused (<c>note_changed</c>) so nobody silently overwrites another person's edit. The HTML goes through the same
/// sanitiser as messages. Microsoft's Notes tab was not compared yet.</summary>
public sealed record ChannelNoteDto(string Html, string Text, int Version, Guid? UpdatedBy, DateTimeOffset? UpdatedAt);

public sealed record GetChannelNote(Guid TeamId, Guid ChannelId) : IRequest<ChannelNoteDto>;

public sealed record SaveChannelNote(Guid TeamId, Guid ChannelId, string Html, int BaseVersion) : IRequest<ChannelNoteDto>;

public sealed class GetChannelNoteValidator : AbstractValidator<GetChannelNote>
{
    public GetChannelNoteValidator() => ChannelPostValidation.Ids(this, request => request.TeamId, request => request.ChannelId);
}

public sealed class SaveChannelNoteValidator : AbstractValidator<SaveChannelNote>
{
    public SaveChannelNoteValidator()
    {
        ChannelPostValidation.Ids(this, request => request.TeamId, request => request.ChannelId);
        RuleFor(request => request.Html).NotNull().MaximumLength(MessageContent.MaxHtmlLength).WithErrorCode("note_invalid");
        RuleFor(request => request.BaseVersion).GreaterThanOrEqualTo(0);
    }
}

public sealed class GetChannelNoteHandler(BlueChatDbContext db, ChannelPostAccess access) : IRequestHandler<GetChannelNote, ChannelNoteDto>
{
    public async Task<ChannelNoteDto> Handle(GetChannelNote request, CancellationToken ct)
    {
        await access.RequireChannelAsync(request.TeamId, request.ChannelId, write: false, ct);
        var note = await db.ChannelNotes.AsNoTracking().FirstOrDefaultAsync(item => item.ChannelId == request.ChannelId, ct);
        return note is null ? new ChannelNoteDto("", "", 0, null, null) : new ChannelNoteDto(note.Html, note.Text, note.Version, note.UpdatedBy, note.UpdatedAt);
    }
}

public sealed class SaveChannelNoteHandler(BlueChatDbContext db, ICurrentUser currentUser, ChannelPostAccess access, TeamAccess teams)
    : IRequestHandler<SaveChannelNote, ChannelNoteDto>
{
    public async Task<ChannelNoteDto> Handle(SaveChannelNote request, CancellationToken ct)
    {
        await access.RequireChannelAsync(request.TeamId, request.ChannelId, write: true, ct);
        var body = MessageContent.FromHtml(request.Html, new HashSet<Guid>());
        if (body.Text.Length > MessageContent.MaxTextLength)
        {
            throw AppException.BadRequest("note_invalid");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // One channel's note saves run one at a time, so the version check and the increment cannot interleave.
        await UserLock.AcquireAsync(db, currentUser.TenantId, request.ChannelId, "channel-note", ct);
        var note = await db.ChannelNotes.FirstOrDefaultAsync(item => item.ChannelId == request.ChannelId, ct);
        if ((note?.Version ?? 0) != request.BaseVersion)
        {
            throw AppException.Conflict("note_changed");
        }

        if (note is null)
        {
            note = new ChannelNote { ChannelId = request.ChannelId, TeamId = request.TeamId };
            db.ChannelNotes.Add(note);
        }

        note.Html = body.Html;
        note.Text = body.Text;
        note.Version++;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await teams.PublishAsync(request.TeamId, null, ct);
        return new ChannelNoteDto(note.Html, note.Text, note.Version, note.UpdatedBy, note.UpdatedAt);
    }
}
