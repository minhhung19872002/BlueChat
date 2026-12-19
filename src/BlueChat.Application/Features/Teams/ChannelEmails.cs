using System.Security.Cryptography;
using System.Text.RegularExpressions;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Files;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Mail;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Teams;

/// <summary>
/// E-mail to a channel (T-754; Microsoft Support "Send an email to a channel in Microsoft Teams", read 2026-12-20): "Go to the channel name,
/// and select More options > Get email address"; the mail becomes a post anyone can reply to ("Replying to the post in Teams doesn't send an
/// email reply to the original sender"); "View original email" for the whole mail; attachments go to the channel's files with "a unique
/// ID is appended at the end of file name"; refused when "The email contains more than 50 inline images", "has more than 20 file
/// attachments" or "an attachment that's more than 10 MB", and when "the channel moderation setting" keeps connectors out. "This feature
/// needs to be turned on by your IT admin": here it is on unless an administrator turns it off, and needs a mail domain configured.
/// </summary>
public static partial class ChannelEmailRules
{
    public const int MaxAttachments = 20;
    public const int MaxInlineImages = 50;
    public const int MaxFileBytes = 10 * 1024 * 1024;
    public const int MaxDomains = 20;

    /// <summary>The whole message the mail system may hand over.</summary>
    public const int MaxMessageBytes = 40 * 1024 * 1024;

    public const string OriginalName = "Original email.eml";

    public static bool IsDomain(string value) => value.Length <= 253 && Domain().IsMatch(value);

    public static string NewLocalPart() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(10));

    /// <summary>"report.pdf" → "report (1a2b3c4d).pdf".</summary>
    public static string WithId(string name)
    {
        var clean = FileUploads.CleanName(name);
        var extension = Path.GetExtension(clean);
        var stem = clean[..^extension.Length];
        var id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4));
        stem = stem.Length > 200 ? stem[..200] : stem;
        return $"{(stem.Length == 0 ? "attachment" : stem)} ({id}){extension}";
    }

    public static string Cut(string value, int max) => value.Length <= max ? value : value[..(max - 1)] + "…";

    [GeneratedRegex(@"^(?=.{1,253}$)([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,63}$")]
    private static partial Regex Domain();
}

/// <summary>A channel's address, or none yet: <c>Available</c> when the organisation allows channel e-mail; <c>YouMayManage</c> for the person
/// who got it and team owners.</summary>
/// <para><c>Senders</c>: Anyone, Organization or Domains.</para>
public sealed record ChannelEmailDto(string? Address, string Senders, IReadOnlyList<string> Domains, bool Available, bool YouMayManage);

public sealed record GetChannelEmail(Guid TeamId, Guid ChannelId) : IRequest<ChannelEmailDto>;

/// <summary>"Get email address": the channel's address, made the first time it is asked for.</summary>
public sealed record CreateChannelEmail(Guid TeamId, Guid ChannelId) : IRequest<ChannelEmailDto>;

/// <summary>Who may send: anyone, only people in the organisation, or only from some domains.</summary>
public sealed record SetChannelEmailSenders(Guid TeamId, Guid ChannelId, ChannelEmailSenders Senders, IReadOnlyList<string> Domains) : IRequest<ChannelEmailDto>;

/// <summary>Remove the address: mail to it bounces from then on.</summary>
public sealed record RemoveChannelEmail(Guid TeamId, Guid ChannelId) : IRequest<ChannelEmailDto>;

/// <summary>A mail the mail system received for <c>Recipient</c> (the envelope recipient), as raw RFC 5322 bytes: the new post's id.</summary>
public sealed record DeliverChannelEmail(string Recipient, byte[] Raw) : IRequest<Guid>;

public sealed class GetChannelEmailValidator : AbstractValidator<GetChannelEmail>
{
    public GetChannelEmailValidator() => ChannelPostValidation.Ids(this, r => r.TeamId, r => r.ChannelId);
}

public sealed class CreateChannelEmailValidator : AbstractValidator<CreateChannelEmail>
{
    public CreateChannelEmailValidator() => ChannelPostValidation.Ids(this, r => r.TeamId, r => r.ChannelId);
}

public sealed class RemoveChannelEmailValidator : AbstractValidator<RemoveChannelEmail>
{
    public RemoveChannelEmailValidator() => ChannelPostValidation.Ids(this, r => r.TeamId, r => r.ChannelId);
}

public sealed class SetChannelEmailSendersValidator : AbstractValidator<SetChannelEmailSenders>
{
    public SetChannelEmailSendersValidator()
    {
        ChannelPostValidation.Ids(this, r => r.TeamId, r => r.ChannelId);
        RuleFor(r => r.Senders).IsInEnum();
        RuleFor(r => r.Domains).Must((r, domains) => domains is not null && domains.Count <= ChannelEmailRules.MaxDomains
                && domains.All(d => d is not null && ChannelEmailRules.IsDomain(d.Trim().ToLowerInvariant()))
                && (r.Senders != ChannelEmailSenders.Domains || domains.Count > 0))
            .WithErrorCode("channel_email_domains_invalid");
    }
}

/// <summary>Reading and changing a channel's address.</summary>
public sealed class ChannelEmails(BlueChatDbContext db, ICurrentUser currentUser, ChannelPostAccess access, BcSettings settings)
{
    public async Task<bool> AvailableAsync(CancellationToken ct) =>
        settings.ChannelEmailDomain is not null && !await db.Tenants.AsNoTracking().Select(t => t.ChannelEmailOff).FirstOrDefaultAsync(ct);

    public async Task<ChannelEmailDto> DtoAsync(Guid teamId, Guid channelId, CancellationToken ct)
    {
        var email = await db.ChannelEmails.AsNoTracking().FirstOrDefaultAsync(e => e.ChannelId == channelId && e.TeamId == teamId, ct);
        var available = await AvailableAsync(ct);
        var mayManage = email is not null && (email.OwnerId == currentUser.UserId || await access.RoleInTeamAsync(teamId, ct) == TeamMemberRole.Owner);
        return email is null || !available
            ? new ChannelEmailDto(null, nameof(ChannelEmailSenders.Anyone), [], available, false)
            : new ChannelEmailDto($"{email.LocalPart}@{settings.ChannelEmailDomain}", email.Senders.ToString(), email.Domains, true, mayManage);
    }

    /// <summary>The channel's address for a change by the person who got it or a team owner.</summary>
    public async Task<ChannelEmail> RequireManagedAsync(Guid teamId, Guid channelId, CancellationToken ct)
    {
        await access.RequireChannelAsync(teamId, channelId, write: true, ct);
        if (!await AvailableAsync(ct))
        {
            throw AppException.BadRequest("channel_email_unavailable");
        }

        var email = await db.ChannelEmails.FirstOrDefaultAsync(e => e.ChannelId == channelId && e.TeamId == teamId, ct)
            ?? throw AppException.NotFound("channel_email_not_found");
        if (email.OwnerId != currentUser.UserId && await access.RoleInTeamAsync(teamId, ct) != TeamMemberRole.Owner)
        {
            throw AppException.Forbidden("forbidden");
        }

        return email;
    }
}

public sealed class GetChannelEmailHandler(ChannelPostAccess access, ChannelEmails emails) : IRequestHandler<GetChannelEmail, ChannelEmailDto>
{
    public async Task<ChannelEmailDto> Handle(GetChannelEmail request, CancellationToken ct)
    {
        await access.RequireChannelAsync(request.TeamId, request.ChannelId, write: false, ct);
        return await emails.DtoAsync(request.TeamId, request.ChannelId, ct);
    }
}

public sealed class CreateChannelEmailHandler(BlueChatDbContext db, ICurrentUser currentUser, ChannelPostAccess access, ChannelEmails emails)
    : IRequestHandler<CreateChannelEmail, ChannelEmailDto>
{
    public async Task<ChannelEmailDto> Handle(CreateChannelEmail request, CancellationToken ct)
    {
        await access.RequireChannelAsync(request.TeamId, request.ChannelId, write: true, ct);
        if (await access.RoleInTeamAsync(request.TeamId, ct) == TeamMemberRole.Guest)
        {
            throw AppException.Forbidden("forbidden");
        }

        if (!await emails.AvailableAsync(ct))
        {
            throw AppException.BadRequest("channel_email_unavailable");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await UserLock.AcquireAsync(db, currentUser.TenantId, request.ChannelId, "channel-email", ct);
        if (!await db.ChannelEmails.AnyAsync(e => e.ChannelId == request.ChannelId, ct))
        {
            db.ChannelEmails.Add(new ChannelEmail
            {
                TeamId = request.TeamId, ChannelId = request.ChannelId, OwnerId = currentUser.UserId, LocalPart = ChannelEmailRules.NewLocalPart(),
            });
            await db.SaveChangesAsync(ct);
        }

        await transaction.CommitAsync(ct);
        return await emails.DtoAsync(request.TeamId, request.ChannelId, ct);
    }
}

public sealed class SetChannelEmailSendersHandler(BlueChatDbContext db, ChannelEmails emails) : IRequestHandler<SetChannelEmailSenders, ChannelEmailDto>
{
    public async Task<ChannelEmailDto> Handle(SetChannelEmailSenders request, CancellationToken ct)
    {
        var email = await emails.RequireManagedAsync(request.TeamId, request.ChannelId, ct);
        email.Senders = request.Senders;
        email.Domains = request.Senders == ChannelEmailSenders.Domains
            ? [.. request.Domains.Select(d => d.Trim().ToLowerInvariant()).Distinct(StringComparer.Ordinal)] : [];
        await db.SaveChangesAsync(ct);
        return await emails.DtoAsync(request.TeamId, request.ChannelId, ct);
    }
}

public sealed class RemoveChannelEmailHandler(BlueChatDbContext db, ChannelEmails emails, TimeProvider clock) : IRequestHandler<RemoveChannelEmail, ChannelEmailDto>
{
    public async Task<ChannelEmailDto> Handle(RemoveChannelEmail request, CancellationToken ct)
    {
        var email = await emails.RequireManagedAsync(request.TeamId, request.ChannelId, ct);
        email.DeletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return await emails.DtoAsync(request.TeamId, request.ChannelId, ct);
    }
}

public sealed class DeliverChannelEmailHandler(BlueChatDbContext db, BcSettings settings, JobIdentity identity, FileUploads uploads, IMediator mediator)
    : IRequestHandler<DeliverChannelEmail, Guid>
{
    public async Task<Guid> Handle(DeliverChannelEmail request, CancellationToken ct)
    {
        var recipient = request.Recipient.Trim().Trim('<', '>').ToLowerInvariant();
        var at = recipient.LastIndexOf('@');
        if (settings.ChannelEmailDomain is not { } domain || at <= 0 || recipient[(at + 1)..] != domain)
        {
            throw AppException.NotFound("channel_email_not_found");
        }

        var local = recipient[..at];
        var email = await db.ChannelEmails.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(e => e.LocalPart == local && e.DeletedAt == null, ct);
        if (email is null || await db.Tenants.IgnoreQueryFilters().AsNoTracking().Where(t => t.Id == email.TenantId).Select(t => t.ChannelEmailOff).FirstOrDefaultAsync(ct))
        {
            throw AppException.NotFound("channel_email_not_found");
        }

        MimeMessage mail;
        try
        {
            mail = MimeReader.Read(request.Raw);
        }
        catch (FormatException)
        {
            throw AppException.BadRequest("channel_email_invalid");
        }

        await RequireSenderAsync(email, mail.FromAddress, ct);
        var attachments = mail.Files.Where(f => !f.Inline).ToList();
        if (attachments.Count > ChannelEmailRules.MaxAttachments || mail.Files.Count(f => f.Inline) > ChannelEmailRules.MaxInlineImages
            || mail.Files.Any(f => f.Content.Length > ChannelEmailRules.MaxFileBytes))
        {
            throw AppException.BadRequest("channel_email_limits");
        }

        // Posted in the name of the person who got the address, marked as from the sender.
        if (await identity.ActAsAsync(email.TenantId, email.OwnerId, ct) != ResolveFailure.None)
        {
            throw AppException.Forbidden("channel_email_owner_inactive");
        }

        var files = new List<Guid>();
        foreach (var (name, content) in attachments.Select(f => (ChannelEmailRules.WithId(f.Name), f.Content)).Append((ChannelEmailRules.OriginalName, request.Raw)))
        {
            var file = await uploads.CreateForChannelAsync(email.TeamId, email.ChannelId, name, content.Length, ct);
            if (content.Length > 0)
            {
                await using var stream = new MemoryStream(content, writable: false);
                file = await uploads.AppendAsync(file.Id, 0, stream, ct);
            }

            // A file of a type the organisation blocks is left out, as in any post.
            if (file.Status == FileStatus.Ready)
            {
                files.Add(file.Id);
            }
        }

        var from = mail.FromName is { } name2 ? $"{name2} <{mail.FromAddress}>" : mail.FromAddress!;
        var subject = mail.Subject.Length == 0 ? null : ChannelEmailRules.Cut(mail.Subject, ChannelPostLimits.MaxSubject);
        var text = ChannelEmailRules.Cut(mail.Text, 20_000);
        var post = await mediator.Send(new CreateChannelPost(email.TeamId, email.ChannelId, Guid.NewGuid(), subject, text, null,
            AttachmentIds: files, Via: ChannelEmailRules.Cut(from, 80)), ct);
        return post.Post.Id;
    }

    private async Task RequireSenderAsync(ChannelEmail email, string? from, CancellationToken ct)
    {
        if (from is null)
        {
            throw AppException.BadRequest("channel_email_invalid");
        }

        var allowed = email.Senders switch
        {
            ChannelEmailSenders.Anyone => true,
            ChannelEmailSenders.Domains => email.Domains.Contains(from[(from.LastIndexOf('@') + 1)..]),
            _ => await db.Users.IgnoreQueryFilters().AnyAsync(u => u.TenantId == email.TenantId && u.DeletedAt == null && u.Status == UserStatus.Active
                && u.Email != null && u.Email.ToLower() == from, ct),
        };
        if (!allowed)
        {
            throw AppException.Forbidden("channel_email_sender_refused");
        }
    }
}
