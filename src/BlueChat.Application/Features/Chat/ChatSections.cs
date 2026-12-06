using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Chat;

/// <summary>A person's own section of the chat list with its chats in order (T-014).</summary>
public sealed record ChatSectionDto(Guid Id, string Name, int SortOrder, IReadOnlyList<Guid> ConversationIds);

/// <summary>Microsoft: "Create up to 50 sections. Each section can include up to 50 conversations"
/// (support.microsoft.com/en-us/teams/teams-channels/reorder-chats-and-channels-in-microsoft-teams, read 2026-11-29).</summary>
public static class SectionLimits
{
    public const int MaxSections = 50;
    public const int MaxItemsPerSection = 50;
}

public sealed record GetMySections : IRequest<IReadOnlyList<ChatSectionDto>>;

public sealed record CreateSection(string Name) : IRequest<ChatSectionDto>;

public sealed record RenameSection(Guid SectionId, string Name) : IRequest<ChatSectionDto>;

/// <summary>Deletes a section; its chats go back to the general list.</summary>
public sealed record DeleteSection(Guid SectionId) : IRequest;

/// <summary>Sets the order of all the caller's sections; the list must name exactly those sections.</summary>
public sealed record ReorderSections(IReadOnlyList<Guid> SectionIds) : IRequest<IReadOnlyList<ChatSectionDto>>;

/// <summary>Moves a chat into a section (at the end), or out of any section when <c>SectionId</c> is null.</summary>
public sealed record MoveChatToSection(Guid ConversationId, Guid? SectionId, bool Channel = false) : IRequest<IReadOnlyList<ChatSectionDto>>;

/// <summary>Sets the order of the chats in one section; the list must name exactly those chats.</summary>
public sealed record ReorderSectionChats(Guid SectionId, IReadOnlyList<Guid> ConversationIds) : IRequest<ChatSectionDto>;

public sealed class CreateSectionValidator : AbstractValidator<CreateSection>
{
    public CreateSectionValidator() => SectionRules.Name(this, request => request.Name);
}

public sealed class RenameSectionValidator : AbstractValidator<RenameSection>
{
    public RenameSectionValidator()
    {
        RuleFor(request => request.SectionId).NotEmpty();
        SectionRules.Name(this, request => request.Name);
    }
}

public sealed class ReorderSectionsValidator : AbstractValidator<ReorderSections>
{
    public ReorderSectionsValidator() => RuleFor(request => request.SectionIds).NotNull()
        .Must(ids => ids.Distinct().Count() == ids.Count && ids.Count <= SectionLimits.MaxSections).WithErrorCode("sections_invalid");
}

public sealed class ReorderSectionChatsValidator : AbstractValidator<ReorderSectionChats>
{
    public ReorderSectionChatsValidator()
    {
        RuleFor(request => request.SectionId).NotEmpty();
        RuleFor(request => request.ConversationIds).NotNull()
            .Must(ids => ids.Distinct().Count() == ids.Count && ids.Count <= SectionLimits.MaxItemsPerSection).WithErrorCode("sections_invalid");
    }
}

public sealed class MoveChatToSectionValidator : AbstractValidator<MoveChatToSection>
{
    public MoveChatToSectionValidator() => RuleFor(request => request.ConversationId).NotEmpty();
}

public sealed class GetMySectionsHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<GetMySections, IReadOnlyList<ChatSectionDto>>
{
    public Task<IReadOnlyList<ChatSectionDto>> Handle(GetMySections request, CancellationToken ct) => SectionRules.ListAsync(db, currentUser, ct);
}

public sealed class CreateSectionHandler(BlueChatDbContext db, ICurrentUser currentUser, ChatListEvents events) : IRequestHandler<CreateSection, ChatSectionDto>
{
    public async Task<ChatSectionDto> Handle(CreateSection request, CancellationToken ct)
    {
        // One person's section changes run one at a time, so the limit and the order numbers hold.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await UserLock.AcquireAsync(db, currentUser.TenantId, currentUser.UserId, "sections", ct);
        var orders = await db.Sections.Where(section => section.UserId == currentUser.UserId).Select(section => section.SortOrder).ToListAsync(ct);
        if (orders.Count >= SectionLimits.MaxSections)
        {
            throw AppException.BadRequest("sections_full");
        }

        var section = new ChatSection { UserId = currentUser.UserId, Name = request.Name.Trim(), SortOrder = orders.Count == 0 ? 0 : orders.Max() + 1 };
        db.Sections.Add(section);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await events.PublishAsync(null, ct);
        return new ChatSectionDto(section.Id, section.Name, section.SortOrder, []);
    }
}

public sealed class RenameSectionHandler(BlueChatDbContext db, ICurrentUser currentUser, ChatListEvents events) : IRequestHandler<RenameSection, ChatSectionDto>
{
    public async Task<ChatSectionDto> Handle(RenameSection request, CancellationToken ct)
    {
        var section = await SectionRules.RequireAsync(db, currentUser, request.SectionId, ct);
        section.Name = request.Name.Trim();
        await db.SaveChangesAsync(ct);
        await events.PublishAsync(null, ct);
        return (await SectionRules.ListAsync(db, currentUser, ct)).Single(item => item.Id == section.Id);
    }
}

public sealed class DeleteSectionHandler(BlueChatDbContext db, ICurrentUser currentUser, ChatListEvents events, TimeProvider clock)
    : IRequestHandler<DeleteSection>
{
    public async Task Handle(DeleteSection request, CancellationToken ct)
    {
        // Same per-person lock as creating and moving, so orders and the one-section-per-chat rule hold.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await UserLock.AcquireAsync(db, currentUser.TenantId, currentUser.UserId, "sections", ct);
        var section = await SectionRules.RequireAsync(db, currentUser, request.SectionId, ct);
        var now = clock.GetUtcNow();
        section.DeletedAt = now;
        foreach (var item in await db.SectionItems.Where(item => item.SectionId == section.Id).ToListAsync(ct))
        {
            item.DeletedAt = now;
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await events.PublishAsync(null, ct);
    }
}

public sealed class ReorderSectionsHandler(BlueChatDbContext db, ICurrentUser currentUser, ChatListEvents events)
    : IRequestHandler<ReorderSections, IReadOnlyList<ChatSectionDto>>
{
    public async Task<IReadOnlyList<ChatSectionDto>> Handle(ReorderSections request, CancellationToken ct)
    {
        // Same per-person lock as creating and moving, so orders and the one-section-per-chat rule hold.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await UserLock.AcquireAsync(db, currentUser.TenantId, currentUser.UserId, "sections", ct);
        var sections = await db.Sections.Where(section => section.UserId == currentUser.UserId).ToListAsync(ct);
        if (sections.Count != request.SectionIds.Count || !sections.Select(section => section.Id).ToHashSet().SetEquals(request.SectionIds))
        {
            throw AppException.Conflict("sections_changed");
        }

        for (var index = 0; index < request.SectionIds.Count; index++)
        {
            sections.Single(section => section.Id == request.SectionIds[index]).SortOrder = index;
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await events.PublishAsync(null, ct);
        return await SectionRules.ListAsync(db, currentUser, ct);
    }
}

public sealed class MoveChatToSectionHandler(BlueChatDbContext db, ICurrentUser currentUser, ChatListEvents events, TimeProvider clock)
    : IRequestHandler<MoveChatToSection, IReadOnlyList<ChatSectionDto>>
{
    public async Task<IReadOnlyList<ChatSectionDto>> Handle(MoveChatToSection request, CancellationToken ct)
    {
        if (request.Channel)
        {
            // A section holds "chats and channels" (T-014): a channel the caller reads, kept by its id.
            if (!await ChannelReaders.Readable(db, currentUser.UserId).AnyAsync(channel => channel.Id == request.ConversationId, ct))
            {
                throw AppException.NotFound("channel_not_found");
            }
        }
        else
        {
            await ChatListEvents.RequireMembershipAsync(db, currentUser, request.ConversationId, ct);
        }

        // Two saves in one transaction: the old row must be gone before the new one is inserted, or the
        // one-section-per-chat index would refuse it. The per-person lock makes concurrent moves (two tabs) and the
        // 50-chat limit safe.
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await UserLock.AcquireAsync(db, currentUser.TenantId, currentUser.UserId, "sections", ct);
            var current = await db.SectionItems.FirstOrDefaultAsync(item => item.UserId == currentUser.UserId
                && item.ConversationId == request.ConversationId, ct);
            if (current?.SectionId == request.SectionId)
            {
                await transaction.RollbackAsync(ct);
                return await SectionRules.ListAsync(db, currentUser, ct);
            }

            if (current is not null)
            {
                current.DeletedAt = clock.GetUtcNow();
                await db.SaveChangesAsync(ct);
            }

            if (request.SectionId is { } sectionId)
            {
                await SectionRules.RequireAsync(db, currentUser, sectionId, ct);
                var orders = await db.SectionItems.Where(item => item.SectionId == sectionId).Select(item => item.SortOrder).ToListAsync(ct);
                if (orders.Count >= SectionLimits.MaxItemsPerSection)
                {
                    throw AppException.BadRequest("section_full");
                }

                db.SectionItems.Add(new ChatSectionItem
                {
                    SectionId = sectionId,
                    UserId = currentUser.UserId,
                    ConversationId = request.ConversationId,
                    SortOrder = orders.Count == 0 ? 0 : orders.Max() + 1,
                });
                await db.SaveChangesAsync(ct);
            }

            await transaction.CommitAsync(ct);
        }

        await events.PublishAsync(request.ConversationId, ct);
        return await SectionRules.ListAsync(db, currentUser, ct);
    }
}

public sealed class ReorderSectionChatsHandler(BlueChatDbContext db, ICurrentUser currentUser, ChatListEvents events)
    : IRequestHandler<ReorderSectionChats, ChatSectionDto>
{
    public async Task<ChatSectionDto> Handle(ReorderSectionChats request, CancellationToken ct)
    {
        // Same per-person lock as creating and moving, so orders and the one-section-per-chat rule hold.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await UserLock.AcquireAsync(db, currentUser.TenantId, currentUser.UserId, "sections", ct);
        var section = await SectionRules.RequireAsync(db, currentUser, request.SectionId, ct);
        var items = await db.SectionItems.Where(item => item.SectionId == section.Id).ToListAsync(ct);
        if (items.Count != request.ConversationIds.Count || !items.Select(item => item.ConversationId).ToHashSet().SetEquals(request.ConversationIds))
        {
            throw AppException.Conflict("sections_changed");
        }

        for (var index = 0; index < request.ConversationIds.Count; index++)
        {
            items.Single(item => item.ConversationId == request.ConversationIds[index]).SortOrder = index;
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await events.PublishAsync(null, ct);
        return (await SectionRules.ListAsync(db, currentUser, ct)).Single(item => item.Id == section.Id);
    }
}

internal static class SectionRules
{
    public static void Name<T>(AbstractValidator<T> validator, System.Linq.Expressions.Expression<Func<T, string>> name) =>
        validator.RuleFor(name).NotNull().Must(value => value.Trim().Length is >= 1 and <= 100).WithErrorCode("section_name_invalid");

    public static async Task<ChatSection> RequireAsync(BlueChatDbContext db, ICurrentUser currentUser, Guid sectionId, CancellationToken ct) =>
        await db.Sections.FirstOrDefaultAsync(section => section.Id == sectionId && section.UserId == currentUser.UserId, ct)
        ?? throw AppException.NotFound("section_not_found");

    public static async Task<IReadOnlyList<ChatSectionDto>> ListAsync(BlueChatDbContext db, ICurrentUser currentUser, CancellationToken ct)
    {
        var sections = await db.Sections.AsNoTracking().Where(section => section.UserId == currentUser.UserId)
            .OrderBy(section => section.SortOrder).ThenBy(section => section.CreatedAt).ToListAsync(ct);
        var items = await db.SectionItems.AsNoTracking().Where(item => item.UserId == currentUser.UserId)
            .OrderBy(item => item.SortOrder).ThenBy(item => item.CreatedAt).ToListAsync(ct);
        var bySection = items.ToLookup(item => item.SectionId);
        return sections.Select(section => new ChatSectionDto(section.Id, section.Name, section.SortOrder,
            bySection[section.Id].Select(item => item.ConversationId).ToList())).ToList();
    }
}
