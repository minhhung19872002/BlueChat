using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Policies;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BlueChat.Application.Features.Chat;

/// <summary>
/// Starts (or opens) a one-to-one chat with a member of another organisation found by e-mail address (external access, T-239,
/// docs/00 D88). Each organisation keeps its own copy of the chat with a stand-in for the other person.
/// </summary>
public sealed record StartExternalChat(string Address) : IRequest<ConversationDto>;

public sealed class StartExternalChatValidator : AbstractValidator<StartExternalChat>
{
    public StartExternalChatValidator() =>
        RuleFor(r => r.Address).NotEmpty().MaximumLength(320).EmailAddress().WithErrorCode("external_address_invalid");
}

public sealed class StartExternalChatHandler(BlueChatDbContext db, ICurrentUser currentUser, ExternalAccess access, IMediator mediator,
    IServiceScopeFactory scopes, IPolicyResolver policies) : IRequestHandler<StartExternalChat, ConversationDto>
{
    public async Task<ConversationDto> Handle(StartExternalChat request, CancellationToken ct)
    {
        var me = await db.Users.AsNoTracking().SingleAsync(u => u.Id == currentUser.UserId, ct);
        // Guests and stand-ins act for an organisation that is not their own: "users must be enabled for external access".
        if (me.IsGuest || me.ExternalTenantId is not null || !(await policies.ExternalAccessAsync(me.Id, ct)).AllowExternalChat)
        {
            throw AppException.Forbidden("external_access_blocked");
        }

        var mine = await db.Tenants.AsNoTracking().SingleAsync(t => t.Id == currentUser.TenantId, ct);
        var person = await access.FindAsync(mine.BlueIdTenantId, request.Address.Trim(), ct);
        if (!person.Access.ExternalOutbound)
        {
            throw AppException.Forbidden("external_access_blocked");
        }

        // Their organisation must use BlueChat here, and their account must be known to it (directory sync).
        var theirs = await db.Tenants.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(t => t.BlueIdTenantId == person.TenantId && t.DeletedAt == null && t.Status == TenantStatus.Active, ct)
            ?? throw AppException.NotFound("external_org_not_served");
        var them = await db.Users.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(u => u.TenantId == theirs.Id && u.BlueIdUserId == person.Subject && u.DeletedAt == null
                && u.Status == UserStatus.Active && u.ExternalTenantId == null && !u.IsGuest, ct)
            ?? throw AppException.NotFound("external_user_not_found");
        // "Both the organization setting and a user policy must allow it": theirs too, in their organisation; and they have not
        // blocked me.
        if (!await ExternalPeople.PolicyAllowsAsync(scopes, theirs.Id, them.Id, me.Email, ct)
            || !(await policies.ExternalAccessAsync(me.Id, ct)).Allows(them.Email)
            || await ExternalBlocklist.BetweenAsync(db, currentUser.TenantId, me.Email, theirs.Id, them.Email, ct)
            || await ExternalPeople.BlockedByAsync(db, theirs.Id, them.Id, me.BlueIdUserId, currentUser.TenantId, ct))
        {
            throw AppException.Forbidden("external_access_blocked");
        }

        var standIn = await ExternalPeople.StandInAsync(db, person.Subject, theirs.Id, them.DisplayName, them.Email, ct);
        var chat = await mediator.Send(new GetOrCreateDirectConversation(standIn), ct);
        var conversation = await db.Conversations.SingleAsync(c => c.Id == chat.Id, ct);
        var federationId = conversation.FederationId;

        // Their copy, written as them in their organisation (a unit of work never writes to two organisations).
        await using (var scope = scopes.CreateAsyncScope())
        {
            var services = scope.ServiceProvider;
            if (await services.GetRequiredService<JobIdentity>().ActAsAsync(theirs.Id, them.Id, ct) != ResolveFailure.None)
            {
                throw AppException.NotFound("external_user_not_found");
            }

            var theirDb = services.GetRequiredService<BlueChatDbContext>();
            var meThere = await ExternalPeople.StandInAsync(theirDb, me.BlueIdUserId, currentUser.TenantId, me.DisplayName, me.Email, ct);
            var theirChat = await services.GetRequiredService<IMediator>().Send(new GetOrCreateDirectConversation(meThere), ct);
            var theirConversation = await theirDb.Conversations.SingleAsync(c => c.Id == theirChat.Id, ct);
            federationId ??= theirConversation.FederationId ?? Guid.CreateVersion7();
            if (theirConversation.FederationId != federationId)
            {
                // A chat newly started from outside is a message request for them (T-239).
                if (theirConversation.FederationId is null)
                {
                    var theirMember = await theirDb.ConversationMembers.SingleAsync(m => m.ConversationId == theirConversation.Id && m.UserId == them.Id, ct);
                    theirMember.ExternalState = ExternalChatState.Pending;
                    theirMember.ImpersonationSuspected = await ExternalPeople.ImpersonationSuspectedAsync(theirDb, me.DisplayName, ct);
                    if (theirMember.ImpersonationSuspected)
                    {
                        // On their organisation's detections report (T-525).
                        theirDb.SecurityDetections.Add(new SecurityDetection
                        {
                            Kind = SecurityDetectionKind.ExternalImpersonation, UserId = them.Id, ConversationId = theirConversation.Id,
                            Subject = SecurityDetection.Cut(me.DisplayName, SecurityDetectionRules.MaxSubject),
                            Detail = me.Email is { } email ? SecurityDetection.Cut(email, SecurityDetectionRules.MaxDetail) : null,
                        });
                    }
                }

                theirConversation.FederationId = federationId;
                await theirDb.SaveChangesAsync(ct);
            }
        }

        if (conversation.FederationId != federationId)
        {
            conversation.FederationId = federationId;
            await db.SaveChangesAsync(ct);
        }

        return chat with { External = true };
    }
}

/// <summary>
/// Adds a person of another organisation to a group chat by e-mail address (T-239; Learn "Communicate with users from other organizations":
/// external people chat "1:1 and group"). One other organisation per group chat. Their organisation gets its own copy through the relay
/// (<see cref="ExternalChatRelay.Roster"/>), with the group's people of this organisation as stand-ins.
/// </summary>
public sealed record AddExternalGroupMember(Guid ConversationId, string Address) : IRequest<MessageDto>;

public sealed class AddExternalGroupMemberValidator : AbstractValidator<AddExternalGroupMember>
{
    public AddExternalGroupMemberValidator() =>
        RuleFor(r => r.Address).NotEmpty().MaximumLength(320).EmailAddress().WithErrorCode("external_address_invalid");
}

public sealed class AddExternalGroupMemberHandler(BlueChatDbContext db, ICurrentUser currentUser, ExternalAccess access, IMediator mediator,
    IServiceScopeFactory scopes, IPolicyResolver policies, ExternalChatRelay relay) : IRequestHandler<AddExternalGroupMember, MessageDto>
{
    public async Task<MessageDto> Handle(AddExternalGroupMember request, CancellationToken ct)
    {
        var conversation = await db.Conversations.FirstOrDefaultAsync(c => c.Id == request.ConversationId && c.Type == ConversationType.Group
            && db.ConversationMembers.Any(m => m.ConversationId == c.Id && m.UserId == currentUser.UserId && m.LeftAt == null), ct)
            ?? throw AppException.NotFound("conversation_not_found");
        var me = await db.Users.AsNoTracking().SingleAsync(u => u.Id == currentUser.UserId, ct);
        if (me.IsGuest || me.ExternalTenantId is not null || !(await policies.ExternalAccessAsync(me.Id, ct)).AllowExternalChat)
        {
            throw AppException.Forbidden("external_access_blocked");
        }

        var mine = await db.Tenants.AsNoTracking().SingleAsync(t => t.Id == currentUser.TenantId, ct);
        var person = await access.FindAsync(mine.BlueIdTenantId, request.Address.Trim(), ct);
        if (!person.Access.ExternalOutbound)
        {
            throw AppException.Forbidden("external_access_blocked");
        }

        var theirs = await db.Tenants.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(t => t.BlueIdTenantId == person.TenantId && t.DeletedAt == null && t.Status == TenantStatus.Active, ct)
            ?? throw AppException.NotFound("external_org_not_served");
        var them = await db.Users.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(u => u.TenantId == theirs.Id && u.BlueIdUserId == person.Subject && u.DeletedAt == null
                && u.Status == UserStatus.Active && u.ExternalTenantId == null && !u.IsGuest, ct)
            ?? throw AppException.NotFound("external_user_not_found");
        if (!await ExternalPeople.PolicyAllowsAsync(scopes, theirs.Id, them.Id, me.Email, ct)
            || !(await policies.ExternalAccessAsync(me.Id, ct)).Allows(them.Email)
            || await ExternalBlocklist.BetweenAsync(db, currentUser.TenantId, me.Email, theirs.Id, them.Email, ct))
        {
            throw AppException.Forbidden("external_access_blocked");
        }

        // One other organisation per group chat: a third would need the two others to allow each other too.
        var others = await (from m in db.ConversationMembers
                            join u in db.Users on m.UserId equals u.Id
                            where m.ConversationId == conversation.Id && u.ExternalTenantId != null
                            select u.ExternalTenantId!.Value).Distinct().ToListAsync(ct);
        if (others.Any(o => o != theirs.Id))
        {
            throw AppException.BadRequest("external_group_one_organisation");
        }

        var standIn = await ExternalPeople.StandInAsync(db, person.Subject, theirs.Id, them.DisplayName, them.Email, ct);
        if (conversation.FederationId is null)
        {
            conversation.FederationId = Guid.CreateVersion7();
            await db.SaveChangesAsync(ct);
        }

        var added = await mediator.Send(new AddConversationMembers(conversation.Id, [standIn], HistoryVisibility.None, null), ct);
        await relay.RosterAsync(conversation.Id, add: [person.Subject], remove: [], ct);
        return added;
    }
}

/// <summary>
/// Answers a chat someone of another organisation started (T-239), from Microsoft Support "Accept or block a message request in a
/// one-on-one chat": "When you accept, the sender can send you messages in Teams"; "When you block a person, they can't send you
/// messages in Teams. They also can't view your status." <c>Blocked</c> false accepts, or unblocks.
/// </summary>
public sealed record AnswerExternalChat(Guid ConversationId, bool Blocked) : IRequest<ConversationDto>;

public sealed class AnswerExternalChatHandler(BlueChatDbContext db, ICurrentUser currentUser, ChatListEvents listEvents,
    BlueChat.Infrastructure.Policies.IPolicyResolver policies)
    : IRequestHandler<AnswerExternalChat, ConversationDto>
{
    public async Task<ConversationDto> Handle(AnswerExternalChat request, CancellationToken ct)
    {
        var conversation = await db.Conversations.FirstOrDefaultAsync(c => c.Id == request.ConversationId, ct)
            ?? throw AppException.NotFound("conversation_not_found");
        var member = await db.ConversationMembers.FirstOrDefaultAsync(m => m.ConversationId == conversation.Id && m.UserId == currentUser.UserId
            && m.LeftAt == null, ct) ?? throw AppException.NotFound("conversation_not_found");
        // A one-on-one chat with a colleague (T-743): a request to answer, or, under priority account chat control, anyone to block.
        if (conversation.FederationId is null && !(conversation.Type == ConversationType.OneOnOne
                && (member.ExternalState != ExternalChatState.None || await PriorityChatControl.OnForAsync(db, policies, currentUser.UserId, ct))))
        {
            throw AppException.BadRequest("external_chat_only");
        }

        var state = request.Blocked ? ExternalChatState.Blocked : ExternalChatState.None;
        if (member.ExternalState != state)
        {
            member.ExternalState = state;
            await db.SaveChangesAsync(ct);
            await listEvents.PublishAsync(conversation.Id, ct);
        }

        return GetOrCreateSelfConversationHandler.ToDto(conversation, member);
    }
}

/// <summary>Stand-ins for people of other organisations (docs/00 D88).</summary>
public static class ExternalPeople
{
    /// <summary>
    /// Whether a person of another organisation writing first looks like someone posing as this organisation (T-330, D116; Microsoft
    /// Support "Prevent spam or phishing attempts from external chats in Microsoft Teams"): their name is the name of one of its people,
    /// or holds the organisation's own name as a word. <paramref name="db"/> acts in the receiving organisation.
    /// </summary>
    public static async Task<bool> ImpersonationSuspectedAsync(BlueChatDbContext db, string senderName, CancellationToken ct)
    {
        var name = Fold(senderName);
        if (name.Length == 0)
        {
            return false;
        }

        var organisation = Fold(await db.Tenants.AsNoTracking().Select(t => t.Name).FirstOrDefaultAsync(ct) ?? "");
        if (organisation.Length >= 3 && $" {name} ".Contains($" {organisation} ", StringComparison.Ordinal))
        {
            return true;
        }

        var lower = senderName.Trim().ToLowerInvariant();
        return await db.Users.AsNoTracking().AnyAsync(u => u.ExternalTenantId == null && !u.IsGuest && u.DeletedAt == null
            && u.Status == UserStatus.Active && u.DisplayName.ToLower() == lower, ct);
    }

    /// <summary>Lower case, no diacritics, words of letters and digits separated by single spaces.</summary>
    internal static string Fold(string text)
    {
        var builder = new System.Text.StringBuilder();
        foreach (var c in text.Normalize(System.Text.NormalizationForm.FormD).ToLowerInvariant())
        {
            if (char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            var letter = c == '\u0111' ? 'd' : c;
            if (char.IsLetterOrDigit(letter))
            {
                builder.Append(letter);
            }
            else if (builder.Length > 0 && builder[^1] != ' ')
            {
                builder.Append(' ');
            }
        }

        return builder.ToString().Trim();
    }

    /// <summary>Whether <paramref name="userId"/> of <paramref name="tenantId"/> blocked the person <paramref name="subject"/> of
    /// <paramref name="homeTenantId"/> (their copy of the chat with that person's stand-in, T-239).</summary>
    public static Task<bool> BlockedByAsync(BlueChatDbContext db, Guid tenantId, Guid userId, string subject, Guid homeTenantId, CancellationToken ct) =>
        (from member in db.ConversationMembers.IgnoreQueryFilters()
         join chat in db.Conversations.IgnoreQueryFilters() on member.ConversationId equals chat.Id
         join standIn in db.Users.IgnoreQueryFilters() on new { chat.TenantId, Subject = subject, Home = (Guid?)homeTenantId }
             equals new { standIn.TenantId, Subject = standIn.BlueIdUserId, Home = standIn.ExternalTenantId }
         where member.TenantId == tenantId && member.UserId == userId && member.ExternalState == ExternalChatState.Blocked
             && chat.FederationId != null && (chat.DirectUserOneId == standIn.Id || chat.DirectUserTwoId == standIn.Id)
         select member.Id).AnyAsync(ct);

    /// <summary>Whether a person's own external access policy lets them chat with someone at this address, read in their organisation.</summary>
    public static async Task<bool> PolicyAllowsAsync(IServiceScopeFactory scopes, Guid tenantId, Guid userId, string? address, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<JobIdentity>().ActAsAsync(tenantId, userId, ct) == ResolveFailure.None
            && (await scope.ServiceProvider.GetRequiredService<IPolicyResolver>().ExternalAccessAsync(userId, ct)).Allows(address);
    }

    /// <summary>The stand-in for <paramref name="subject"/> of <paramref name="homeTenantId"/> in the current organisation, made or refreshed.</summary>
    public static async Task<Guid> StandInAsync(BlueChatDbContext db, string subject, Guid homeTenantId, string displayName, string? email,
        CancellationToken ct)
    {
        var existing = await db.Users.FirstOrDefaultAsync(u => u.BlueIdUserId == subject, ct);
        if (existing is not null)
        {
            if (existing.ExternalTenantId != homeTenantId)
            {
                // A member or guest of this organisation already has this BlueID account: never stand in for them.
                throw AppException.Conflict("external_user_is_member");
            }

            if (existing.DisplayName != displayName || existing.Email != email || existing.Status != UserStatus.Active)
            {
                existing.DisplayName = displayName;
                existing.Email = email;
                existing.Status = UserStatus.Active;
                await db.SaveChangesAsync(ct);
            }

            return existing.Id;
        }

        var standIn = new UserCache { BlueIdUserId = subject, DisplayName = displayName, Email = email, ExternalTenantId = homeTenantId };
        db.Users.Add(standIn);
        await db.SaveChangesAsync(ct);
        return standIn.Id;
    }
}

/// <summary>Wakes the relay when something is queued (it also looks every few seconds on its own).</summary>
public sealed class ExternalChatSignal : IDisposable
{
    private readonly SemaphoreSlim _signal = new(0);

    public void Wake()
    {
        if (_signal.CurrentCount == 0)
        {
            _signal.Release();
        }
    }

    public Task WaitAsync(TimeSpan timeout, CancellationToken ct) => _signal.WaitAsync(timeout, ct);

    public void Dispose() => _signal.Dispose();
}

/// <summary>
/// The sending side of an external chat (docs/00 D88): what a person of this organisation does in its copy — send, edit, delete or
/// restore, react — is queued for the other copy. Before anything is done, BlueID's answer for the two organisations must still allow
/// it ("both … must allow it"); files are not shared ("Share files: No").
/// </summary>
public sealed class ExternalChatRelay(BlueChatDbContext db, ICurrentUser currentUser, ExternalAccess access, ExternalChatSignal signal, TimeProvider clock,
    BlueChat.Infrastructure.Realtime.IUserEventPublisher events, IPolicyResolver policies, IServiceScopeFactory scopes)
{
    public const string Send = "send";
    public const string Edit = "edit";
    public const string Delete = "delete";
    public const string React = "react";
    public const string Read = "read";

    /// <summary>A group chat's people (T-239): each side sends its own people (the other side keeps stand-ins for exactly them), the title,
    /// and which of the other side's people were added or removed here.</summary>
    public const string Roster = "roster";

    /// <summary><c>PartnerSubject</c>: the other person of a one-on-one chat; null for a group chat.</summary>
    private sealed record Link(Guid ConversationId, Guid FederationId, Guid PartnerTenantId, string Subject, string? PartnerSubject);

    /// <summary>Refuses what an external chat cannot carry, or anything at all once either organisation stops allowing it.</summary>
    public async Task RequireAllowedAsync(Guid conversationId, bool attachments, CancellationToken ct)
    {
        if (await LinkAsync(conversationId, ct) is not { } link)
        {
            // A chat request from a colleague (T-743): accept first; once I blocked them, unblock first. Their side is not told.
            switch (await StateAsync(conversationId, ct))
            {
                case ExternalChatState.Pending:
                    throw AppException.Conflict("external_request_pending");
                case ExternalChatState.Blocked:
                    throw AppException.Forbidden("external_access_blocked");
            }

            return;
        }

        if (attachments)
        {
            throw AppException.BadRequest("external_files_unsupported");
        }

        // A message request is answered first (T-239): accept, then write.
        if (await StateAsync(conversationId, ct) == ExternalChatState.Pending)
        {
            throw AppException.Conflict("external_request_pending");
        }

        if (!await AllowedAsync(link, ct))
        {
            throw AppException.Forbidden("external_access_blocked");
        }
    }

    private Task<ExternalChatState> StateAsync(Guid conversationId, CancellationToken ct) =>
        db.ConversationMembers.AsNoTracking().Where(m => m.ConversationId == conversationId && m.UserId == currentUser.UserId)
            .Select(m => m.ExternalState).FirstOrDefaultAsync(ct);

    /// <summary>Both organisations allow it (BlueID), and so do both people's external access policies.</summary>
    private async Task<bool> AllowedAsync(Link link, CancellationToken ct)
    {
        var mine = await db.Tenants.AsNoTracking().Where(t => t.Id == currentUser.TenantId).Select(t => t.BlueIdTenantId).SingleAsync(ct);
        var theirs = await db.Tenants.IgnoreQueryFilters().AsNoTracking().Where(t => t.Id == link.PartnerTenantId)
            .Select(t => t.BlueIdTenantId).SingleOrDefaultAsync(ct);
        if (theirs is null || await access.BetweenAsync(mine, theirs, ct) is not { ExternalOutbound: true }
            || !(await policies.ExternalAccessAsync(currentUser.UserId, ct)).AllowExternalChat
            || await StateAsync(link.ConversationId, ct) == ExternalChatState.Blocked)
        {
            return false;
        }

        // Their organisation blocks me (T-899).
        var myAddress = await db.Users.AsNoTracking().Where(u => u.Id == currentUser.UserId).Select(u => u.Email).SingleAsync(ct);
        if (await ExternalBlocklist.BlocksAsync(db, link.PartnerTenantId, myAddress, ct))
        {
            return false;
        }

        if (link.PartnerSubject is null)
        {
            // A group chat: its other organisation's people were each allowed when added.
            return true;
        }

        var them = await db.Users.IgnoreQueryFilters().AsNoTracking()
            .Where(u => u.TenantId == link.PartnerTenantId && u.BlueIdUserId == link.PartnerSubject && u.ExternalTenantId == null && u.DeletedAt == null)
            .Select(u => new { u.Id, u.Email }).FirstOrDefaultAsync(ct);
        return them is not null && them.Id is var id && await ExternalPeople.PolicyAllowsAsync(scopes, link.PartnerTenantId, id, myAddress, ct)
            && (await policies.ExternalAccessAsync(currentUser.UserId, ct)).Allows(them.Email)
            && !await ExternalBlocklist.BlocksAsync(db, currentUser.TenantId, them.Email, ct)
            && !await ExternalPeople.BlockedByAsync(db, link.PartnerTenantId, id, link.Subject, currentUser.TenantId, ct);
    }

    public async Task QueueAsync(Guid conversationId, string kind, Guid clientMessageId, object payload, CancellationToken ct)
    {
        // Reading a message request, or a blocked person's chat, tells them nothing (T-239).
        if (await LinkAsync(conversationId, ct) is not { } link
            || kind == Read && await StateAsync(conversationId, ct) != ExternalChatState.None)
        {
            return;
        }

        db.FederationOutbox.Add(new FederationOutboxItem
        {
            FederationId = link.FederationId, TargetTenantId = link.PartnerTenantId, ActorSubject = link.Subject, Kind = kind,
            ClientMessageId = clientMessageId, Payload = JsonSerializer.Serialize(payload), DueAt = clock.GetUtcNow(),
        });
        await db.SaveChangesAsync(ct);
        signal.Wake();
    }

    /// <summary>
    /// "Typing" in an external chat reaches the other copy's people at once, as the stand-in there (nothing is stored, so nothing is
    /// queued; nothing goes once either organisation stops allowing it).
    /// </summary>
    public async Task TypingAsync(Guid conversationId, CancellationToken ct)
    {
        if (await LinkAsync(conversationId, ct) is not { } link || await StateAsync(conversationId, ct) != ExternalChatState.None
            || !await AllowedAsync(link, ct))
        {
            return;
        }

        var copy = await db.Conversations.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.TenantId == link.PartnerTenantId && c.FederationId == link.FederationId && c.DeletedAt == null)
            .Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct);
        var standIn = await db.Users.IgnoreQueryFilters().AsNoTracking()
            .Where(u => u.TenantId == link.PartnerTenantId && u.BlueIdUserId == link.Subject && u.ExternalTenantId == currentUser.TenantId)
            .Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct);
        if (copy is null || standIn is null)
        {
            return;
        }

        var recipients = await db.ConversationMembers.IgnoreQueryFilters().AsNoTracking()
            .Where(m => m.TenantId == link.PartnerTenantId && m.ConversationId == copy && m.LeftAt == null && m.UserId != standIn)
            .Select(m => m.UserId).ToListAsync(ct);
        var payload = JsonSerializer.SerializeToElement(new { conversationId = copy, userId = standIn });
        var now = clock.GetUtcNow();
        await events.PublishManyAsync(recipients.Select(user => new BlueChat.Infrastructure.Realtime.UserEvent(Guid.CreateVersion7(), link.PartnerTenantId, user,
            "chat.typing", payload, now)).ToList(), ct);
    }

    /// <summary>Tells the other copy of a group chat who of this organisation is in it now, its title, and who of theirs was added or removed here.</summary>
    public async Task RosterAsync(Guid conversationId, IReadOnlyList<string> add, IReadOnlyList<string> remove, CancellationToken ct)
    {
        if (await LinkAsync(conversationId, ct) is not { PartnerSubject: null })
        {
            return;
        }

        var title = await db.Conversations.AsNoTracking().Where(c => c.Id == conversationId).Select(c => c.Title).SingleAsync(ct);
        var people = await (from m in db.ConversationMembers
                            join u in db.Users on m.UserId equals u.Id
                            where m.ConversationId == conversationId && m.LeftAt == null && u.ExternalTenantId == null
                            select new { subject = u.BlueIdUserId, name = u.DisplayName, email = u.Email }).ToListAsync(ct);
        var actor = await db.Users.AsNoTracking().Where(u => u.Id == currentUser.UserId)
            .Select(u => new { subject = u.BlueIdUserId, name = u.DisplayName, email = u.Email }).SingleAsync(ct);
        await QueueAsync(conversationId, Roster, Guid.NewGuid(), new { title, actor, people, add, remove }, ct);
    }

    /// <summary>The client id of a message of this copy (both copies share it).</summary>
    public Task<Guid> ClientIdAsync(Guid conversationId, Guid messageId, CancellationToken ct) =>
        db.Messages.AsNoTracking().Where(m => m.ConversationId == conversationId && m.Id == messageId).Select(m => m.ClientMessageId).SingleAsync(ct);

    /// <summary>The chat's other organisation, when it is an external chat and the one acting is a person of this organisation (a
    /// stand-in replaying the other side never echoes back).</summary>
    private async Task<Link?> LinkAsync(Guid conversationId, CancellationToken ct)
    {
        var chat = await db.Conversations.AsNoTracking().Where(c => c.Id == conversationId && c.FederationId != null)
            .Select(c => new { c.FederationId, c.Type, c.DirectUserOneId, c.DirectUserTwoId }).SingleOrDefaultAsync(ct);
        if (chat is null)
        {
            return null;
        }

        if (chat.Type == ConversationType.Group)
        {
            // Its one other organisation: of anyone who was ever in it, so the last of them leaving is still told.
            var self = await db.Users.AsNoTracking().Where(u => u.Id == currentUser.UserId).Select(u => new { u.BlueIdUserId, u.ExternalTenantId })
                .SingleOrDefaultAsync(ct);
            var partners = await (from m in db.ConversationMembers
                                  join u in db.Users on m.UserId equals u.Id
                                  where m.ConversationId == conversationId && u.ExternalTenantId != null
                                  select u.ExternalTenantId!.Value).Distinct().ToListAsync(ct);
            return self is null || self.ExternalTenantId is not null || partners.Count != 1 ? null
                : new Link(conversationId, chat.FederationId!.Value, partners[0], self.BlueIdUserId, null);
        }

        var people = await db.Users.AsNoTracking().Where(u => u.Id == chat.DirectUserOneId || u.Id == chat.DirectUserTwoId)
            .Select(u => new { u.Id, u.BlueIdUserId, u.ExternalTenantId }).ToListAsync(ct);
        var me = people.SingleOrDefault(p => p.Id == currentUser.UserId);
        var partner = people.SingleOrDefault(p => p.ExternalTenantId != null);
        return me is null || me.ExternalTenantId is not null || partner is null ? null
            : new Link(conversationId, chat.FederationId!.Value, partner.ExternalTenantId!.Value, me.BlueIdUserId, partner.BlueIdUserId);
    }
}

/// <summary>
/// Does one queued action in the other organisation's copy (docs/00 D88), as the person's stand-in there, through the same requests a
/// person makes, so that organisation's policies, DLP, retention and holds apply to its copy. Sending is idempotent by the shared client
/// id; an edit, deletion or reaction that comes before its message is tried again. Refusals of the other organisation are final.
/// </summary>
public sealed class ExternalChatDispatch(BlueChatDbContext db, JobIdentity identity, IMediator mediator, TimeProvider clock,
    ILogger<ExternalChatDispatch> log, BlueChat.Infrastructure.Tenancy.ITenantContext tenantContext,
    BlueChat.Infrastructure.Realtime.IUserEventPublisher events)
{
    private const int MaxAttempts = 8;

    /// <summary>False when nothing was due.</summary>
    public async Task<bool> RunOneAsync(CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        FederationOutboxItem? item;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            var now = clock.GetUtcNow();
            item = await db.FederationOutbox.FromSql($"""
                    SELECT o.* FROM chat.federation_outbox o WHERE o.done = false AND o.deleted_at IS NULL AND o.due_at <= {now}
                    ORDER BY o.created_at LIMIT 1 FOR UPDATE SKIP LOCKED
                    """).IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(ct);
            if (item is null)
            {
                return false;
            }

            // Claimed: another node does not take it while this one works on it.
            await db.FederationOutbox.IgnoreQueryFilters().Where(o => o.Id == item.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.DueAt, now.AddMinutes(2)).SetProperty(o => o.Attempts, o => o.Attempts + 1), ct);
            await transaction.CommitAsync(ct);
        }

        string? error = null;
        var retry = false;
        try
        {
            await ApplyAsync(item, ct);
        }
        catch (AppException failure) when (failure.Code is "message_not_found" or "not_found" && item.Kind != ExternalChatRelay.Send)
        {
            (error, retry) = (failure.Code, true);
        }
        catch (AppException failure)
        {
            error = failure.Code;
        }
        catch (FluentValidation.ValidationException)
        {
            error = "validation_failed";
        }
        catch (Exception failure) when (failure is DbUpdateException or InvalidOperationException or HttpRequestException)
        {
            (error, retry) = (failure.GetType().Name, true);
            log.LogWarning(failure, "External chat relay {Item} failed", item.Id);
        }

        var attempts = item.Attempts + 1;
        var done = error is null || !retry || attempts >= MaxAttempts;
        var due = clock.GetUtcNow().AddSeconds(Math.Min(300, 5 * Math.Pow(2, attempts)));
        await db.FederationOutbox.IgnoreQueryFilters().Where(o => o.Id == item.Id).ExecuteUpdateAsync(s => s
            .SetProperty(o => o.Done, done).SetProperty(o => o.DueAt, due)
            .SetProperty(o => o.Error, error == null ? null : error.Length > 500 ? error[..500] : error), ct);
        if (error is not null)
        {
            log.LogInformation("External chat relay {Item} ({Kind}): {Error}{Final}", item.Id, item.Kind, error, done ? "" : ", tried again later");
        }

        return true;
    }

    private async Task ApplyAsync(FederationOutboxItem item, CancellationToken ct)
    {
        if (item.Kind == ExternalChatRelay.Roster)
        {
            await RosterAsync(item, ct);
            return;
        }

        var chat = await db.Conversations.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.TenantId == item.TargetTenantId && c.FederationId == item.FederationId && c.DeletedAt == null)
            .Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct) ?? throw AppException.NotFound("conversation_not_found");
        var sender = await db.Users.IgnoreQueryFilters().AsNoTracking()
            .Where(u => u.TenantId == item.TargetTenantId && u.BlueIdUserId == item.ActorSubject && u.ExternalTenantId == item.TenantId)
            .Select(u => new { u.Id, u.Email }).FirstOrDefaultAsync(ct) ?? throw AppException.NotFound("user_not_found");
        var standIn = sender.Id;
        // Blocked by this organisation since it was queued (T-899), or known to theirs by another address.
        if (await ExternalBlocklist.BlocksAsync(db, item.TargetTenantId, sender.Email, ct)
            || await identity.ActAsAsync(item.TargetTenantId, standIn, ct) != ResolveFailure.None)
        {
            throw AppException.Forbidden("external_access_blocked");
        }

        using var doc = JsonDocument.Parse(item.Payload);
        var p = doc.RootElement;
        switch (item.Kind)
        {
            case ExternalChatRelay.Send:
                Guid? replyTo = null;
                if (Guid(p, "replyTo") is { } quoted)
                {
                    replyTo = await db.Messages.AsNoTracking().Where(m => m.ConversationId == chat && m.ClientMessageId == quoted)
                        .Select(m => (Guid?)m.Id).FirstOrDefaultAsync(ct);
                }

                await mediator.Send(new SendMessage(chat, item.ClientMessageId, Text(p, "text") ?? "",
                    Enum.Parse<MessageImportance>(Text(p, "importance") ?? nameof(MessageImportance.Normal)), replyTo, Html: Text(p, "html")), ct);
                break;
            case ExternalChatRelay.Edit:
                await mediator.Send(new EditMessage(chat, await MessageAsync(chat, item.ClientMessageId, standIn, ct), Text(p, "text") ?? "",
                    Text(p, "importance") is { } importance ? Enum.Parse<MessageImportance>(importance) : null, Text(p, "html")), ct);
                break;
            case ExternalChatRelay.Delete:
                await mediator.Send(new SetMessageDeleted(chat, await MessageAsync(chat, item.ClientMessageId, standIn, ct),
                    p.GetProperty("deleted").GetBoolean()), ct);
                break;
            case ExternalChatRelay.React:
                await mediator.Send(new SetMessageReaction(chat, await MessageAsync(chat, item.ClientMessageId, null, ct), Text(p, "emoji")!,
                    p.GetProperty("present").GetBoolean()), ct);
                break;
            case ExternalChatRelay.Read:
                // Read up to that message in their copy (a message still on its way is waited for, like an edit).
                var sequence = await db.Messages.AsNoTracking().Where(m => m.ConversationId == chat && m.ClientMessageId == item.ClientMessageId)
                    .Select(m => (long?)m.Sequence).FirstOrDefaultAsync(ct) ?? throw AppException.NotFound("message_not_found");
                await mediator.Send(new MarkConversationRead(chat, sequence), ct);
                break;
        }
    }

    /// <summary>A group chat's people, from its other copy: stand-ins for exactly the people the other side sends, this side's own people
    /// added or removed as it says. The first one makes this organisation's copy.</summary>
    private async Task RosterAsync(FederationOutboxItem item, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(item.Payload);
        var p = doc.RootElement;
        static (string Subject, string Name, string? Email) Person(JsonElement e) =>
            (e.GetProperty("subject").GetString()!, e.GetProperty("name").GetString()!, e.TryGetProperty("email", out var m) ? m.GetString() : null);
        var actor = Person(p.GetProperty("actor"));
        var people = p.GetProperty("people").EnumerateArray().Select(Person).ToList();
        var add = p.GetProperty("add").EnumerateArray().Select(e => e.GetString()!).ToList();
        var remove = p.GetProperty("remove").EnumerateArray().Select(e => e.GetString()!).ToList();
        var title = p.TryGetProperty("title", out var t) ? t.GetString() : null;

        // People this organisation blocks (T-899) do not come in with a group, nor bring anyone into one.
        var allowed = new List<(string Subject, string Name, string? Email)>();
        foreach (var person in people)
        {
            if (!await ExternalBlocklist.BlocksAsync(db, item.TargetTenantId, person.Email, ct))
            {
                allowed.Add(person);
            }
        }

        people = allowed;
        if (await ExternalBlocklist.BlocksAsync(db, item.TargetTenantId, actor.Email, ct))
        {
            add = [];
        }

        // This unit of work is the target organisation's; the one who acted there is their stand-in.
        tenantContext.Set(item.TargetTenantId, null);
        var actorThere = await ExternalPeople.StandInAsync(db, actor.Subject, item.TenantId, actor.Name, actor.Email, ct);
        if (await identity.ActAsAsync(item.TargetTenantId, actorThere, ct) != ResolveFailure.None)
        {
            throw AppException.Forbidden("external_access_blocked");
        }

        var chat = await db.Conversations.FirstOrDefaultAsync(c => c.FederationId == item.FederationId, ct);
        if (chat is null)
        {
            if (add.Count == 0)
            {
                return;
            }

            chat = new Conversation { Type = ConversationType.Group, Title = title, FederationId = item.FederationId };
            db.Conversations.Add(chat);
        }
        else if (chat.Type != ConversationType.Group)
        {
            return;
        }

        chat.Title = title;
        var theirs = new List<System.Guid>();
        foreach (var person in people)
        {
            theirs.Add(await ExternalPeople.StandInAsync(db, person.Subject, item.TenantId, person.Name, person.Email, ct));
        }

        var added = await db.Users.AsNoTracking().Where(u => add.Contains(u.BlueIdUserId) && u.ExternalTenantId == null && !u.IsGuest
            && u.Status == UserStatus.Active).Select(u => u.Id).ToListAsync(ct);
        var removed = await db.Users.AsNoTracking().Where(u => remove.Contains(u.BlueIdUserId) && u.ExternalTenantId == null).Select(u => u.Id).ToListAsync(ct);
        var now = clock.GetUtcNow();
        var rows = await db.ConversationMembers.Where(m => m.ConversationId == chat.Id).ToListAsync(ct);
        var sourceStandIns = await db.Users.AsNoTracking().Where(u => u.ExternalTenantId == item.TenantId).Select(u => u.Id).ToListAsync(ct);
        foreach (var row in rows.Where(r => r.LeftAt == null && ((sourceStandIns.Contains(r.UserId) && !theirs.Contains(r.UserId)) || removed.Contains(r.UserId))))
        {
            row.LeftAt = now;
            // They keep what was said while they were in the chat, nothing later.
            row.HistoryToSequence = chat.NextSequence - 1;
        }

        foreach (var userId in theirs.Concat(added).Distinct())
        {
            var row = rows.FirstOrDefault(r => r.UserId == userId);
            // Added to a group chat by someone outside the organisation (T-744; Microsoft Support "Accept, block, or delete chat or meeting
            // requests from people outside your organization"): "Select Accept or Delete" before taking part.
            var request = added.Contains(userId) ? ExternalChatState.Pending : ExternalChatState.None;
            if (row is null)
            {
                db.ConversationMembers.Add(new ConversationMember { ConversationId = chat.Id, UserId = userId, Role = ConversationMemberRole.Member, JoinedAt = now,
                    ExternalState = request });
            }
            else if (row.LeftAt is not null && (added.Contains(userId) || theirs.Contains(userId)))
            {
                row.LeftAt = null;
                row.JoinedAt = now;
                row.HistoryToSequence = null;
                row.ExternalState = request;
            }
        }

        await db.SaveChangesAsync(ct);
        var locals = await db.ConversationMembers.AsNoTracking().Where(m => m.ConversationId == chat.Id
                && db.Users.Any(u => u.Id == m.UserId && u.ExternalTenantId == null)).Select(m => m.UserId).ToListAsync(ct);
        var payload = JsonSerializer.SerializeToElement(new { conversationId = chat.Id });
        await events.PublishManyAsync(locals.Select(user => new BlueChat.Infrastructure.Realtime.UserEvent(System.Guid.CreateVersion7(), item.TargetTenantId, user,
            "chat.list.changed", payload, now)).ToList(), ct);
    }

    private async Task<Guid> MessageAsync(Guid chat, Guid clientMessageId, Guid? sender, CancellationToken ct) =>
        await db.Messages.AsNoTracking().Where(m => m.ConversationId == chat && m.ClientMessageId == clientMessageId && (sender == null || m.SenderId == sender))
            .Select(m => (Guid?)m.Id).FirstOrDefaultAsync(ct) ?? throw AppException.NotFound("message_not_found");

    private static string? Text(JsonElement p, string name) => p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static Guid? Guid(JsonElement p, string name) => Text(p, name) is { } text && System.Guid.TryParse(text, out var id) ? id : null;
}

/// <summary>Relays external chat actions as they are queued (woken by the relay; looks every 5 seconds too).</summary>
public sealed class ExternalChatWorker(IServiceScopeFactory scopes, ExternalChatSignal signal, ILogger<ExternalChatWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                bool more;
                do
                {
                    await using var scope = scopes.CreateAsyncScope();
                    more = await scope.ServiceProvider.GetRequiredService<ExternalChatDispatch>().RunOneAsync(stoppingToken);
                }
                while (more);

                await signal.WaitAsync(TimeSpan.FromSeconds(5), stoppingToken);
            }
            catch (Exception error) when (error is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                log.LogError(error, "External chat relay pass failed");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }
}

/// <summary>A chat with someone of another organisation that I blocked (T-742).</summary>
public sealed record BlockedContactDto(Guid ConversationId, string DisplayName, string? Email, bool Group);

/// <summary>
/// "Settings > Privacy > Edit blocked contacts" (T-742; Microsoft Support "Block or unblock people outside your org in Microsoft Teams", read
/// 2026-12-20): the people of other organisations I blocked, by name, to unblock ("Find the person you'd like to unblock, and then select
/// Unblock"). Unblocking is <see cref="AnswerExternalChat"/> with <c>Blocked</c> false.
/// </summary>
public sealed record GetBlockedContacts : IRequest<IReadOnlyList<BlockedContactDto>>;

public sealed class GetBlockedContactsHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<GetBlockedContacts, IReadOnlyList<BlockedContactDto>>
{
    public async Task<IReadOnlyList<BlockedContactDto>> Handle(GetBlockedContacts request, CancellationToken ct)
    {
        var rows = await (from member in db.ConversationMembers.AsNoTracking()
                          join chat in db.Conversations.AsNoTracking() on member.ConversationId equals chat.Id
                          where member.UserId == currentUser.UserId && member.LeftAt == null && member.ExternalState == ExternalChatState.Blocked
                              && (chat.FederationId != null || chat.Type == ConversationType.OneOnOne)
                          let otherId = chat.DirectUserOneId == currentUser.UserId ? chat.DirectUserTwoId : chat.DirectUserOneId
                          let other = db.Users.IgnoreQueryFilters().FirstOrDefault(user => user.Id == otherId)
                          select new { chat.Id, chat.Title, Group = chat.Type == ConversationType.Group, Name = other == null ? null : other.DisplayName,
                              Email = other == null ? null : other.Email }).ToListAsync(ct);
        return rows.Select(row => new BlockedContactDto(row.Id, row.Group ? row.Title ?? row.Name ?? "" : row.Name ?? row.Title ?? "", row.Group ? null : row.Email, row.Group))
            .OrderBy(row => row.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}
