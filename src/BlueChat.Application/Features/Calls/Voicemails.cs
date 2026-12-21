using System.Text.Json;
using BlueChat.Application.Features.Me;
using BlueChat.Application.Features.People;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Policies;
using BlueChat.Infrastructure.Realtime;
using BlueChat.Infrastructure.Storage;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Calls;

/// <summary>
/// Voicemail (T-760). Microsoft Learn "Configure call forwarding and delegation settings" (updated 2026-12-07): "unanswered calls are
/// forwarded to voicemail after 30 seconds by default"; Set-CsTeamsCallingPolicy "AllowVoicemail: Enables inbound calls to be routed to
/// voicemail"; Microsoft Support "Check your voicemail in Microsoft Teams" (read 2026-12-20): "Calls > History > All > Voicemail", "The
/// voicemail table lists the caller, duration, date, and time of each voicemail message", "Listen to your voicemails by using the playback
/// controls", "Call someone back". In BlueChat the caller of a one-on-one call nobody answered records the message in their browser.
/// </summary>
public static class VoicemailRules
{
    /// <summary>The longest message, in seconds (BlueChat's own limit; Microsoft's pages give none).</summary>
    public const int MaxSeconds = 180;

    /// <summary>Three minutes of Opus as browsers record it stays far below this.</summary>
    public const int MaxBytes = 4 * 1024 * 1024;

    /// <summary>How long after the call ended the caller may still leave the message.</summary>
    public static readonly TimeSpan LeaveWithin = TimeSpan.FromMinutes(10);

    /// <summary>Whether unanswered calls to this person go to voicemail: their calling policy, then their own setting.</summary>
    public static async Task<bool> AcceptsAsync(BlueChatDbContext db, IPolicyResolver policies, Guid userId, CancellationToken ct)
    {
        var mode = (await policies.CallingAsync(userId, ct)).AllowVoicemail;
        if (mode != VoicemailMode.UserOverride)
        {
            return mode == VoicemailMode.AlwaysEnabled;
        }

        var json = await db.UserSettings.AsNoTracking().Where(s => s.UserId == userId).Select(s => s.Settings).FirstOrDefaultAsync(ct);
        var own = json is null ? null : JsonSerializer.Deserialize<UserSettingsDto>(json, UserSettingsDto.Json)!;
        // Forwarding everything to voicemail (T-763) takes voicemail whatever the unanswered switch says.
        // "If unanswered" to someone else (T-766) sends the call there, not to voicemail.
        return own is null || (own.Voicemail && own.UnansweredTarget == "voicemail") || own is { CallHandling: "forward", CallTarget: "voicemail" };
    }

    /// <summary>"Forward to voicemail" counts unless the calling policy turns voicemail off (choosing it is the person's own setting).</summary>
    public static async Task<bool> AcceptsForwardAsync(BlueChatDbContext db, IPolicyResolver policies, Guid userId, CancellationToken ct) =>
        (await policies.CallingAsync(userId, ct)).AllowVoicemail != VoicemailMode.AlwaysDisabled;

    /// <summary>The call I placed that nobody answered, and who I called, when I may still leave them a voicemail; refused otherwise.</summary>
    public static async Task<(Call Call, Guid RecipientId)> TargetAsync(BlueChatDbContext db, IPolicyResolver policies, Guid me, Guid callId,
        DateTimeOffset now, CancellationToken ct)
    {
        var call = await db.Calls.AsNoTracking().FirstOrDefaultAsync(c => c.Id == callId, ct) ?? throw AppException.NotFound("call_not_found");
        // Transferred to someone's voicemail (T-781): the one left on the call, for a while, once.
        if (call.VoicemailFrom == me && call.VoicemailFor is { } transferredTo)
        {
            if (call.VoicemailAt + LeaveWithin < now || await db.Voicemails.AnyAsync(v => v.CallId == call.Id, ct)
                || !await AcceptsForwardAsync(db, policies, transferredTo, ct))
            {
                throw AppException.Forbidden("voicemail_unavailable");
            }

            return (call, transferredTo);
        }

        var direct = await db.Conversations.AsNoTracking().AnyAsync(c => c.Id == call.ConversationId && c.Type == ConversationType.OneOnOne, ct);
        if (call.StartedBy != me || !direct)
        {
            throw AppException.NotFound("call_not_found");
        }

        var recipient = await db.CallParticipants.AsNoTracking().Where(p => p.CallId == call.Id && p.UserId != me && p.OnBehalfOf == null)
            .Select(p => new { p.UserId, p.Response }).FirstOrDefaultAsync(ct);
        if (call.State != CallState.Ended || call.AnsweredAt is not null || call.EndedAt is not { } ended || ended + LeaveWithin < now
            || recipient is null || recipient.Response is not (CallResponse.Missed or CallResponse.Declined or CallResponse.Pending)
            || await db.Voicemails.AnyAsync(v => v.CallId == call.Id, ct)
            || !await AcceptsAsync(db, policies, recipient.UserId, ct))
        {
            throw AppException.Forbidden("voicemail_unavailable");
        }

        return (call, recipient.UserId);
    }
}

public sealed record VoicemailTargetDto(Guid RecipientId, string RecipientName, int MaxSeconds,
    /// <summary>They recorded a greeting (T-761): the caller plays it from <c>calls/{id}/voicemail/greeting</c> before recording.</summary>
    bool Greeting = false,
    /// <summary>A typed greeting to read aloud (T-772): their out-of-office one while they are out of office, else their typed one when
    /// they recorded none.</summary>
    string? GreetingText = null,
    /// <summary>The language of their default greeting (T-848), for when there is neither a recorded nor a typed one: theirs, else their
    /// own language, else the organisation's.</summary>
    string? GreetingLanguage = null,
    /// <summary>Their call answer rule (T-849): "record", "recordOrTransfer", "greetingThenEnd" or "transfer" ("endWithoutGreeting" offers
    /// no voicemail at all).</summary>
    string AnswerRule = "record",
    /// <summary>Who the caller may be (or is) transferred to under a transfer rule.</summary>
    Guid? TransferToId = null, string? TransferToName = null);

public sealed record VoicemailDto(Guid Id, Guid CallerId, string CallerName, Guid ConversationId, int DurationSeconds, DateTimeOffset ReceivedAt, bool Read);

/// <summary>Whether I may leave a voicemail after the call I placed, and to whom (the browser asks when the call ends unanswered).</summary>
public sealed record GetVoicemailTarget(Guid CallId) : IRequest<VoicemailTargetDto>;

public sealed record LeaveVoicemail(Guid CallId, byte[] Content, int DurationSeconds) : IRequest<Guid>;

public sealed record GetMyVoicemails : IRequest<IReadOnlyList<VoicemailDto>>;

public sealed record GetVoicemailAudio(Guid Id) : IRequest<StoredObject>;

public sealed record MarkVoicemail(Guid Id, bool Read) : IRequest;

public sealed record DeleteVoicemail(Guid Id) : IRequest;

public sealed class LeaveVoicemailValidator : AbstractValidator<LeaveVoicemail>
{
    public LeaveVoicemailValidator()
    {
        RuleFor(r => r.Content).NotEmpty().Must(c => c.Length <= VoicemailRules.MaxBytes).WithErrorCode("voicemail_too_large");
        RuleFor(r => r.DurationSeconds).InclusiveBetween(1, VoicemailRules.MaxSeconds).WithErrorCode("voicemail_too_long");
    }
}

public sealed class GetVoicemailTargetHandler(BlueChatDbContext db, ICurrentUser currentUser, IPolicyResolver policies, TimeProvider clock)
    : IRequestHandler<GetVoicemailTarget, VoicemailTargetDto>
{
    public async Task<VoicemailTargetDto> Handle(GetVoicemailTarget request, CancellationToken ct)
    {
        var (_, recipient) = await VoicemailRules.TargetAsync(db, policies, currentUser.UserId, request.CallId, clock.GetUtcNow(), ct);
        var name = await db.Users.AsNoTracking().Where(u => u.Id == recipient).Select(u => u.DisplayName).FirstAsync(ct);
        var recorded = await db.VoicemailGreetings.AnyAsync(g => g.UserId == recipient, ct);
        var json = await db.UserSettings.AsNoTracking().Where(s => s.UserId == recipient).Select(s => s.Settings).FirstOrDefaultAsync(ct);
        var own = json is null ? null : JsonSerializer.Deserialize<UserSettingsDto>(json, UserSettingsDto.Json);
        var now = clock.GetUtcNow();
        var away = await db.PresenceSettings.AsNoTracking().AnyAsync(p => p.UserId == recipient && p.OutOfOfficeStart != null && p.OutOfOfficeStart <= now
            && (p.OutOfOfficeEnd == null || p.OutOfOfficeEnd > now), ct);
        // Also the voice the typed greetings are read in.
        var language = own?.GreetingLanguage ?? own?.Language
            ?? await db.Tenants.AsNoTracking().Select(t => t.DefaultLocale).FirstOrDefaultAsync(ct);
        // Call answer rules (T-849): "end the call without playing your greeting" leaves nothing to offer; a transfer needs someone active.
        var rule = own?.VoicemailAnswerRule ?? "record";
        if (rule == "endWithoutGreeting")
        {
            throw AppException.Forbidden("voicemail_unavailable");
        }

        var transfer = rule is "transfer" or "recordOrTransfer" && own?.VoicemailTransferUserId is { } to
            ? await db.Users.AsNoTracking().Where(u => u.Id == to && u.Id != currentUser.UserId && u.DeletedAt == null && u.Status == UserStatus.Active)
                .Select(u => new { u.Id, u.DisplayName }).FirstOrDefaultAsync(ct)
            : null;
        if (transfer is null && rule is "transfer" or "recordOrTransfer")
        {
            rule = rule == "transfer" ? "greetingThenEnd" : "record";
        }
        if (away && own is { OutOfOfficeGreeting: "outOfOffice" } && !string.IsNullOrWhiteSpace(own.OutOfOfficeGreetingText))
        {
            return new VoicemailTargetDto(recipient, name, VoicemailRules.MaxSeconds, false, own.OutOfOfficeGreetingText.Trim(), language, rule,
                transfer?.Id, transfer?.DisplayName);
        }

        // "If you've recorded a greeting, it will override this setting."
        return new VoicemailTargetDto(recipient, name, VoicemailRules.MaxSeconds, recorded,
            !recorded && !string.IsNullOrWhiteSpace(own?.VoicemailGreetingText) ? own!.VoicemailGreetingText.Trim() : null, language, rule,
            transfer?.Id, transfer?.DisplayName);
    }
}

public sealed class LeaveVoicemailHandler(BlueChatDbContext db, ICurrentUser currentUser, IPolicyResolver policies, IObjectStore objects,
    BcSettings settings, IUserEventPublisher events, TimeProvider clock, ISender mediator) : IRequestHandler<LeaveVoicemail, Guid>
{
    public async Task<Guid> Handle(LeaveVoicemail request, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var (call, recipient) = await VoicemailRules.TargetAsync(db, policies, currentUser.UserId, request.CallId, now, ct);
        // Only the rules that let the caller record (T-849).
        var json = await db.UserSettings.AsNoTracking().Where(s => s.UserId == recipient).Select(s => s.Settings).FirstOrDefaultAsync(ct);
        var rule = json is null ? "record" : JsonSerializer.Deserialize<UserSettingsDto>(json, UserSettingsDto.Json)?.VoicemailAnswerRule ?? "record";
        if (rule is not ("record" or "recordOrTransfer"))
        {
            throw AppException.Forbidden("voicemail_unavailable");
        }

        var contentType = NamePronunciationRules.SniffAudio(request.Content) ?? throw AppException.BadRequest("voicemail_audio_invalid");
        var voicemail = new Voicemail
        {
            // A transferred one (T-781) belongs to the chat of the caller and the one it is for, so "call back" reaches the caller.
            CallId = call.Id, ConversationId = call.VoicemailFor == recipient
                ? (await mediator.Send(new BlueChat.Application.Features.Chat.GetOrCreateDirectConversation(recipient), ct)).Id : call.ConversationId,
            CallerId = currentUser.UserId, RecipientId = recipient,
            ObjectKey = $"voicemails/{currentUser.TenantId:N}/{Guid.CreateVersion7():N}", ContentType = contentType, DurationSeconds = request.DurationSeconds,
        };
        await objects.PutAsync(settings.FilesBucket, voicemail.ObjectKey, request.Content, contentType, ct);
        db.Voicemails.Add(voicemail);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Two messages for one call at once: the first stays.
            throw AppException.Forbidden("voicemail_unavailable");
        }

        await events.PublishAsync(new UserEvent(Guid.CreateVersion7(), currentUser.TenantId, recipient, "voicemail.received",
            JsonSerializer.SerializeToElement(new { voicemailId = voicemail.Id, callerId = currentUser.UserId }, ValkeyUserEventPublisher.Json), now), ct);
        return voicemail.Id;
    }
}

public sealed class GetMyVoicemailsHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<GetMyVoicemails, IReadOnlyList<VoicemailDto>>
{
    public async Task<IReadOnlyList<VoicemailDto>> Handle(GetMyVoicemails request, CancellationToken ct) =>
        await db.Voicemails.AsNoTracking().Where(v => v.RecipientId == currentUser.UserId).OrderByDescending(v => v.CreatedAt).Take(200)
            .Select(v => new VoicemailDto(v.Id, v.CallerId, db.Users.Where(u => u.Id == v.CallerId).Select(u => u.DisplayName).FirstOrDefault() ?? "",
                v.ConversationId, v.DurationSeconds, v.CreatedAt, v.ReadAt != null))
            .ToListAsync(ct);
}

public sealed class GetVoicemailAudioHandler(BlueChatDbContext db, ICurrentUser currentUser, IObjectStore objects, BcSettings settings)
    : IRequestHandler<GetVoicemailAudio, StoredObject>
{
    public async Task<StoredObject> Handle(GetVoicemailAudio request, CancellationToken ct)
    {
        var key = await db.Voicemails.AsNoTracking().Where(v => v.Id == request.Id && v.RecipientId == currentUser.UserId).Select(v => v.ObjectKey)
            .FirstOrDefaultAsync(ct) ?? throw AppException.NotFound("voicemail_not_found");
        return await objects.GetAsync(settings.FilesBucket, key, ct) ?? throw AppException.NotFound("voicemail_not_found");
    }
}

public sealed class MarkVoicemailHandler(BlueChatDbContext db, ICurrentUser currentUser, TimeProvider clock) : IRequestHandler<MarkVoicemail>
{
    public async Task Handle(MarkVoicemail request, CancellationToken ct)
    {
        var voicemail = await db.Voicemails.FirstOrDefaultAsync(v => v.Id == request.Id && v.RecipientId == currentUser.UserId, ct)
            ?? throw AppException.NotFound("voicemail_not_found");
        voicemail.ReadAt = request.Read ? voicemail.ReadAt ?? clock.GetUtcNow() : null;
        await db.SaveChangesAsync(ct);
    }
}

public sealed class DeleteVoicemailHandler(BlueChatDbContext db, ICurrentUser currentUser, TimeProvider clock) : IRequestHandler<DeleteVoicemail>
{
    public async Task Handle(DeleteVoicemail request, CancellationToken ct)
    {
        var voicemail = await db.Voicemails.FirstOrDefaultAsync(v => v.Id == request.Id && v.RecipientId == currentUser.UserId, ct)
            ?? throw AppException.NotFound("voicemail_not_found");
        voicemail.DeletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>"Customize voicemail settings (such as recording a greeting …)" (T-761): mine, at most a minute, replaced by a new one.</summary>
public static class VoicemailGreetingRules
{
    public const int MaxSeconds = 60;

    public const int MaxBytes = 2 * 1024 * 1024;
}

public sealed record SetVoicemailGreeting(byte[] Content) : IRequest;

public sealed record DeleteVoicemailGreeting : IRequest;

public sealed record GetMyVoicemailGreeting : IRequest<StoredObject>;

/// <summary>The greeting of the person I just called without an answer, while I may leave them a voicemail.</summary>
public sealed record GetCalleeVoicemailGreeting(Guid CallId) : IRequest<StoredObject>;

public sealed class SetVoicemailGreetingValidator : AbstractValidator<SetVoicemailGreeting>
{
    public SetVoicemailGreetingValidator() =>
        RuleFor(r => r.Content).NotEmpty().Must(c => c.Length <= VoicemailGreetingRules.MaxBytes).WithErrorCode("voicemail_too_large");
}

public sealed class SetVoicemailGreetingHandler(BlueChatDbContext db, ICurrentUser currentUser, IObjectStore objects, BcSettings settings, TimeProvider clock)
    : IRequestHandler<SetVoicemailGreeting>
{
    public async Task Handle(SetVoicemailGreeting request, CancellationToken ct)
    {
        var contentType = NamePronunciationRules.SniffAudio(request.Content) ?? throw AppException.BadRequest("voicemail_audio_invalid");
        var greeting = new VoicemailGreeting
        {
            UserId = currentUser.UserId, ObjectKey = $"voicemail-greetings/{currentUser.TenantId:N}/{Guid.CreateVersion7():N}", ContentType = contentType,
        };
        await objects.PutAsync(settings.FilesBucket, greeting.ObjectKey, request.Content, contentType, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await UserLock.AcquireAsync(db, currentUser.TenantId, currentUser.UserId, "voicemail-greeting", ct);
        foreach (var old in await db.VoicemailGreetings.Where(g => g.UserId == currentUser.UserId).ToListAsync(ct))
        {
            old.DeletedAt = clock.GetUtcNow();
        }

        await db.SaveChangesAsync(ct);
        db.VoicemailGreetings.Add(greeting);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }
}

public sealed class DeleteVoicemailGreetingHandler(BlueChatDbContext db, ICurrentUser currentUser, TimeProvider clock) : IRequestHandler<DeleteVoicemailGreeting>
{
    public async Task Handle(DeleteVoicemailGreeting request, CancellationToken ct)
    {
        foreach (var old in await db.VoicemailGreetings.Where(g => g.UserId == currentUser.UserId).ToListAsync(ct))
        {
            old.DeletedAt = clock.GetUtcNow();
        }

        await db.SaveChangesAsync(ct);
    }
}

public sealed class GetMyVoicemailGreetingHandler(BlueChatDbContext db, ICurrentUser currentUser, IObjectStore objects, BcSettings settings)
    : IRequestHandler<GetMyVoicemailGreeting, StoredObject>
{
    public async Task<StoredObject> Handle(GetMyVoicemailGreeting request, CancellationToken ct) =>
        await VoicemailGreetingReader.ReadAsync(db, objects, settings, currentUser.UserId, ct);
}

public sealed class GetCalleeVoicemailGreetingHandler(BlueChatDbContext db, ICurrentUser currentUser, IPolicyResolver policies, IObjectStore objects,
    BcSettings settings, TimeProvider clock) : IRequestHandler<GetCalleeVoicemailGreeting, StoredObject>
{
    public async Task<StoredObject> Handle(GetCalleeVoicemailGreeting request, CancellationToken ct)
    {
        var (_, recipient) = await VoicemailRules.TargetAsync(db, policies, currentUser.UserId, request.CallId, clock.GetUtcNow(), ct);
        return await VoicemailGreetingReader.ReadAsync(db, objects, settings, recipient, ct);
    }
}

internal static class VoicemailGreetingReader
{
    public static async Task<StoredObject> ReadAsync(BlueChatDbContext db, IObjectStore objects, BcSettings settings, Guid userId, CancellationToken ct)
    {
        var key = await db.VoicemailGreetings.AsNoTracking().Where(g => g.UserId == userId).Select(g => g.ObjectKey).FirstOrDefaultAsync(ct)
            ?? throw AppException.NotFound("voicemail_greeting_not_found");
        return await objects.GetAsync(settings.FilesBucket, key, ct) ?? throw AppException.NotFound("voicemail_greeting_not_found");
    }
}
