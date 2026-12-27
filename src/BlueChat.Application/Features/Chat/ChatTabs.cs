using System.Text.Json;
using BlueChat.Application.Features.Teams;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Policies;
using BlueChat.Infrastructure.Realtime;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Chat;

/// <summary>A tab of a chat: a website (T-043), like a channel's (T-085, docs/00 D31), opened in a new browser tab and never framed;
/// or one of the organisation's apps (T-086, D87), framed with SSO (<see cref="App"/>). Any member of the chat who is not a guest
/// adds, renames or removes one (Teams shows "+" at the top of every chat; Microsoft's pages give no narrower rule), within the
/// website app's policy and its allowed domains; an app's tab needs the app turned on.</summary>
public sealed record ChatTabDto(Guid Id, string Name, string Url, Guid? CreatedBy, Apps.AppTabInfo? App = null);

public sealed record GetChatTabs(Guid ConversationId) : IRequest<IReadOnlyList<ChatTabDto>>;

/// <summary>Adds a website tab (<see cref="Url"/>) or a tab of one of the organisation's apps (<see cref="AppId"/>, its page as the address).</summary>
public sealed record AddChatTab(Guid ConversationId, string Name, string Url, Guid? AppId = null) : IRequest<ChatTabDto>;

public sealed record RenameChatTab(Guid ConversationId, Guid TabId, string Name) : IRequest<ChatTabDto>;

public sealed record RemoveChatTab(Guid ConversationId, Guid TabId) : IRequest;

internal static class ChatTabValidation
{
    public static bool ValidName(string? name) => name is not null && name.Trim().Length is > 0 and <= ChannelTabRules.MaxName && !name.Any(char.IsControl);
}

public sealed class GetChatTabsValidator : AbstractValidator<GetChatTabs>
{
    public GetChatTabsValidator() => RuleFor(request => request.ConversationId).NotEmpty();
}

public sealed class AddChatTabValidator : AbstractValidator<AddChatTab>
{
    public AddChatTabValidator()
    {
        RuleFor(request => request.ConversationId).NotEmpty();
        RuleFor(request => request.Name).Must(ChatTabValidation.ValidName).WithErrorCode("tab_invalid");
        RuleFor(request => request.Url).NotEmpty().MaximumLength(ChannelTabRules.MaxUrl).When(request => request.AppId is null).WithErrorCode("tab_url_invalid");
    }
}

public sealed class RenameChatTabValidator : AbstractValidator<RenameChatTab>
{
    public RenameChatTabValidator()
    {
        RuleFor(request => request.ConversationId).NotEmpty();
        RuleFor(request => request.TabId).NotEmpty();
        RuleFor(request => request.Name).Must(ChatTabValidation.ValidName).WithErrorCode("tab_invalid");
    }
}

public sealed class RemoveChatTabValidator : AbstractValidator<RemoveChatTab>
{
    public RemoveChatTabValidator()
    {
        RuleFor(request => request.ConversationId).NotEmpty();
        RuleFor(request => request.TabId).NotEmpty();
    }
}

internal static class ChatGuests
{
    /// <summary>Whether a member of a chat is a guest: their account says so, not only their role, which chats people start themselves do not set
    /// (BUG-374).</summary>
    public static async Task<bool> IsAsync(BlueChatDbContext db, Guid userId, ConversationMemberRole role, CancellationToken ct) =>
        role == ConversationMemberRole.Guest || await db.Users.AnyAsync(user => user.Id == userId && user.IsGuest, ct);
}

internal static class ChatTabAccess
{
    /// <summary>A current member of a chat (not a channel post's conversation); <paramref name="change"/> also refuses guests.</summary>
    public static async Task RequireAsync(BlueChatDbContext db, ICurrentUser currentUser, Guid conversationId, bool change, CancellationToken ct)
    {
        var member = await (from item in db.ConversationMembers.AsNoTracking()
                            join conversation in db.Conversations.AsNoTracking() on item.ConversationId equals conversation.Id
                            where item.ConversationId == conversationId && item.UserId == currentUser.UserId && item.LeftAt == null
                                  && conversation.Type != ConversationType.ChannelThread
                            select item).FirstOrDefaultAsync(ct) ?? throw AppException.NotFound("conversation_not_found");
        if (change && await ChatGuests.IsAsync(db, currentUser.UserId, member.Role, ct))
        {
            throw AppException.Forbidden();
        }
    }

    /// <summary>Tabs as people see them: an app's tab carries the app; tabs of an app the organisation turned off, or that
    /// <paramref name="permissions"/> blocks for the viewer, are not shown.</summary>
    public static async Task<List<ChatTabDto>> ViewsAsync(BlueChatDbContext db, IQueryable<ChatTab> tabs, CancellationToken ct,
        AppPermissionPolicySettings? permissions = null)
    {
        var rows = await (
            from tab in tabs.AsNoTracking()
            join app in db.Apps on tab.AppId equals (Guid?)app.Id into apps
            from app in apps.DefaultIfEmpty()
            orderby tab.SortOrder, tab.Id
            select new { tab, app }).ToListAsync(ct);
        return rows.Where(r => r.tab.AppId is null || (r.app is { Enabled: true } && permissions?.AllowsTenantApp(r.app.Id) != false))
            .Select(r => new ChatTabDto(r.tab.Id, r.tab.Name, r.tab.Url, r.tab.CreatedBy,
                r.app is null ? null : new Apps.AppTabInfo(r.app.Id, r.app.Name, r.app.ContentUrl, r.app.ValidDomains)))
            .ToList();
    }

    /// <summary>Everyone in the chat reloads its tabs.</summary>
    public static async Task NotifyAsync(BlueChatDbContext db, IUserEventPublisher events, ICurrentUser currentUser, TimeProvider clock, Guid conversationId,
        CancellationToken ct)
    {
        var recipients = await db.ConversationMembers.AsNoTracking().Where(item => item.ConversationId == conversationId && item.LeftAt == null)
            .Select(item => item.UserId).ToListAsync(ct);
        var payload = JsonSerializer.SerializeToElement(new { conversationId });
        var now = clock.GetUtcNow();
        await events.PublishManyAsync(recipients.Select(recipient => new UserEvent(Guid.CreateVersion7(), currentUser.TenantId, recipient,
            "chat.tabs.changed", payload, now)).ToList(), ct);
    }
}

public sealed class GetChatTabsHandler(BlueChatDbContext db, ICurrentUser currentUser, IPolicyResolver policies) : IRequestHandler<GetChatTabs, IReadOnlyList<ChatTabDto>>
{
    public async Task<IReadOnlyList<ChatTabDto>> Handle(GetChatTabs request, CancellationToken ct)
    {
        await ChatTabAccess.RequireAsync(db, currentUser, request.ConversationId, change: false, ct);
        return await ChatTabAccess.ViewsAsync(db, db.ChatTabs.Where(tab => tab.ConversationId == request.ConversationId), ct,
            await policies.AppsAsync(currentUser.UserId, ct));
    }
}

public sealed class AddChatTabHandler(BlueChatDbContext db, ICurrentUser currentUser, IPolicyResolver policies, IUserEventPublisher events, TimeProvider clock)
    : IRequestHandler<AddChatTab, ChatTabDto>
{
    public async Task<ChatTabDto> Handle(AddChatTab request, CancellationToken ct)
    {
        await ChatTabAccess.RequireAsync(db, currentUser, request.ConversationId, change: true, ct);
        string url;
        if (request.AppId is { } appId)
        {
            url = (await Apps.TenantAppAccess.RequireAsync(db, policies, currentUser, appId, ct)).ContentUrl;
        }
        else
        {
            await Apps.AppAccess.RequireAsync(policies, currentUser, BuiltInApps.Website, ct);
            var domains = (await policies.TeamsAsync(currentUser.UserId, ct)).WebsiteTabDomains;
            if (!ChannelTabRules.Allows(request.Url.Trim(), domains, out var uri))
            {
                throw AppException.BadRequest("tab_url_invalid");
            }

            url = uri!.AbsoluteUri;
        }

        ChatTab tab;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await UserLock.AcquireAsync(db, currentUser.TenantId, request.ConversationId, "chat-tabs", ct);
            var count = await db.ChatTabs.CountAsync(item => item.ConversationId == request.ConversationId, ct);
            if (count >= ChannelTabRules.MaxTabs)
            {
                throw AppException.BadRequest("tabs_full");
            }

            tab = new ChatTab { ConversationId = request.ConversationId, Name = request.Name.Trim(), Url = url, SortOrder = count, AppId = request.AppId };
            db.ChatTabs.Add(tab);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        await ChatTabAccess.NotifyAsync(db, events, currentUser, clock, request.ConversationId, ct);
        return (await ChatTabAccess.ViewsAsync(db, db.ChatTabs.Where(item => item.Id == tab.Id), ct)).Single();
    }
}

public sealed class RenameChatTabHandler(BlueChatDbContext db, ICurrentUser currentUser, IUserEventPublisher events, TimeProvider clock)
    : IRequestHandler<RenameChatTab, ChatTabDto>
{
    public async Task<ChatTabDto> Handle(RenameChatTab request, CancellationToken ct)
    {
        await ChatTabAccess.RequireAsync(db, currentUser, request.ConversationId, change: true, ct);
        var tab = await db.ChatTabs.FirstOrDefaultAsync(item => item.Id == request.TabId && item.ConversationId == request.ConversationId, ct)
            ?? throw AppException.NotFound("tab_not_found");
        tab.Name = request.Name.Trim();
        await db.SaveChangesAsync(ct);
        await ChatTabAccess.NotifyAsync(db, events, currentUser, clock, request.ConversationId, ct);
        return (await ChatTabAccess.ViewsAsync(db, db.ChatTabs.Where(item => item.Id == tab.Id), ct)).Single();
    }
}

public sealed class RemoveChatTabHandler(BlueChatDbContext db, ICurrentUser currentUser, IUserEventPublisher events, TimeProvider clock)
    : IRequestHandler<RemoveChatTab>
{
    public async Task Handle(RemoveChatTab request, CancellationToken ct)
    {
        await ChatTabAccess.RequireAsync(db, currentUser, request.ConversationId, change: true, ct);
        var tab = await db.ChatTabs.FirstOrDefaultAsync(item => item.Id == request.TabId && item.ConversationId == request.ConversationId, ct)
            ?? throw AppException.NotFound("tab_not_found");
        tab.DeletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await ChatTabAccess.NotifyAsync(db, events, currentUser, clock, request.ConversationId, ct);
    }
}
