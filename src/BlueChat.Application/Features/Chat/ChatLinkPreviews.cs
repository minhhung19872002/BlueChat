using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Html.Parser;
using BlueChat.Domain;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Policies;
using BlueChat.Infrastructure.Storage;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Chat;

/// <summary>Preview of the first web link in a message (T-039, docs/00 D11). <c>HasImage</c>: the page's image can be
/// loaded from <c>…/link-preview/image</c>, a copy kept by BlueChat.</summary>
public sealed record LinkPreviewDto(string Url, string? Title, string? Description, string? SiteName, bool HasImage = false);

/// <summary>Previews are asked for per message, never for an arbitrary URL, so the endpoint cannot be used as a proxy to
/// fetch addresses the caller chooses freely.</summary>
public sealed record GetLinkPreview(Guid ConversationId, Guid MessageId) : IRequest<LinkPreviewDto?>;

/// <summary>The stored preview image of a message's link; 404 when there is none or the reader may not see previews.</summary>
public sealed record GetLinkPreviewImage(Guid ConversationId, Guid MessageId) : IRequest<StoredObject>;

public sealed class GetLinkPreviewValidator : AbstractValidator<GetLinkPreview>
{
    public GetLinkPreviewValidator()
    {
        RuleFor(request => request.ConversationId).NotEmpty();
        RuleFor(request => request.MessageId).NotEmpty();
    }
}

public sealed class GetLinkPreviewImageValidator : AbstractValidator<GetLinkPreviewImage>
{
    public GetLinkPreviewImageValidator()
    {
        RuleFor(request => request.ConversationId).NotEmpty();
        RuleFor(request => request.MessageId).NotEmpty();
    }
}

public sealed class GetLinkPreviewImageHandler(BlueChatDbContext db, ICurrentUser currentUser, IPolicyResolver policies,
    LinkPreviewFetcher fetcher, IObjectStore objects, BcSettings settings) : IRequestHandler<GetLinkPreviewImage, StoredObject>
{
    public async Task<StoredObject> Handle(GetLinkPreviewImage request, CancellationToken ct)
    {
        var url = await LinkPreviewSource.UrlAsync(db, currentUser, policies, fetcher, request.ConversationId, request.MessageId, ct);
        var hash = url is null ? null : LinkPreviewSource.Hash(url);
        var row = hash is null ? null : await db.LinkPreviews.AsNoTracking().FirstOrDefaultAsync(item => item.UrlHash == hash, ct);
        if (row is not { Status: LinkPreviewStatus.Ok, ImageKey: { } key })
        {
            throw AppException.NotFound("link_preview_image_not_found");
        }

        return await objects.GetAsync(settings.FilesBucket, key, ct) ?? throw AppException.NotFound("link_preview_image_not_found");
    }
}

/// <summary>Which link of a message is previewed, for a reader who may see it.</summary>
public static partial class LinkPreviewSource
{
    [GeneratedRegex(@"https?://[^\s<>""']+", RegexOptions.IgnoreCase)]
    private static partial Regex UrlInText();

    public static string Hash(Uri url) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(url.AbsoluteUri)));

    /// <summary>404 when the caller cannot read the message; null when previews are off for the caller or the message
    /// has no link that may be fetched.</summary>
    public static async Task<Uri?> UrlAsync(BlueChatDbContext db, ICurrentUser currentUser, IPolicyResolver policies, LinkPreviewFetcher fetcher,
        Guid conversationId, Guid messageId, CancellationToken ct)
    {
        var member = await MessageAccess.RequireReaderAsync(db, currentUser, conversationId, ct);
        var message = await db.Messages.AsNoTracking().FirstOrDefaultAsync(item => item.Id == messageId
            && item.ConversationId == conversationId && item.DeletedAt == null
            && item.Sequence >= member.HistoryFromSequence
            && (member.HistoryToSequence == null || item.Sequence <= member.HistoryToSequence), ct)
            ?? throw AppException.NotFound("message_not_found");
        if (!(await policies.MessagingAsync(currentUser.UserId, ct)).AllowUrlPreviews)
        {
            return null;
        }

        var url = FirstLink(message);
        return url is not null && fetcher.IsAllowedUrl(url) ? url : null;
    }

    /// <summary>The first http(s) link: an anchor of the rich body, else a URL written in the text.</summary>
    private static Uri? FirstLink(ChatMessage message)
    {
        if (message.BodyHtml.Contains("<a", StringComparison.OrdinalIgnoreCase))
        {
            using var document = new HtmlParser().ParseDocument(message.BodyHtml);
            var href = document.QuerySelector("a[href]")?.GetAttribute("href");
            if (Uri.TryCreate(href, UriKind.Absolute, out var linked))
            {
                return linked;
            }
        }

        var match = UrlInText().Match(message.BodyText);
        return match.Success && Uri.TryCreate(match.Value.TrimEnd('.', ',', ')', ';', '!', '?'), UriKind.Absolute, out var written) ? written : null;
    }
}

public sealed class GetLinkPreviewHandler(
    BlueChatDbContext db,
    ICurrentUser currentUser,
    IPolicyResolver policies,
    LinkPreviewFetcher fetcher,
    IObjectStore objects,
    BcSettings settings,
    TimeProvider clock) : IRequestHandler<GetLinkPreview, LinkPreviewDto?>
{
    public static readonly TimeSpan CacheFor = TimeSpan.FromHours(24);

    public async Task<LinkPreviewDto?> Handle(GetLinkPreview request, CancellationToken ct)
    {
        var url = await LinkPreviewSource.UrlAsync(db, currentUser, policies, fetcher, request.ConversationId, request.MessageId, ct);
        if (url is null)
        {
            return null;
        }

        var hash = LinkPreviewSource.Hash(url);
        var cached = await db.LinkPreviews.FirstOrDefaultAsync(item => item.UrlHash == hash, ct);
        var now = clock.GetUtcNow();
        if (cached is null || now - cached.FetchedAt > CacheFor)
        {
            cached ??= db.LinkPreviews.Add(new LinkPreview { UrlHash = hash, Url = url.AbsoluteUri }).Entity;
            var previousKey = cached.ImageKey;
            await RefreshAsync(cached, url, now, ct);
            var saved = false;
            try
            {
                await db.SaveChangesAsync(ct);
                saved = true;
            }
            catch (Exception error)
            {
                // Whatever went wrong, our copy of the image is referenced by nothing.
                if (cached.ImageKey is not null && cached.ImageKey != previousKey)
                {
                    await DeleteQuietlyAsync(cached.ImageKey, CancellationToken.None);
                }

                var lostRace = error is DbUpdateConcurrencyException || (error is DbUpdateException update && IdentityResolver.IsUniqueViolation(update));
                if (!lostRace)
                {
                    throw;
                }

                // Another reader refreshed the same page at the same moment; its row is as good as ours.
                db.ChangeTracker.Clear();
                cached = await db.LinkPreviews.AsNoTracking().SingleAsync(item => item.UrlHash == hash, ct);
            }

            // The old copy goes only once the row no longer points at it.
            if (saved && previousKey is not null && previousKey != cached.ImageKey)
            {
                await DeleteQuietlyAsync(previousKey, ct);
            }
        }

        return cached.Status == LinkPreviewStatus.Ok && (cached.Title ?? cached.Description) is not null
            ? new LinkPreviewDto(cached.Url, cached.Title, cached.Description, cached.SiteName, cached.ImageKey is not null)
            : null;
    }

    private async Task RefreshAsync(LinkPreview row, Uri url, DateTimeOffset now, CancellationToken ct)
    {
        row.FetchedAt = now;
        // One deadline for the page and its image together, so a reader never waits more than one timeout.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(fetcher.Timeout);
        try
        {
            var page = await fetcher.FetchAsync(url, deadline.Token);
            row.Status = page is null ? LinkPreviewStatus.Refused : LinkPreviewStatus.Ok;
            row.Title = page?.Title;
            row.Description = page?.Description;
            row.SiteName = page?.SiteName;
            row.ImageUrl = page?.ImageUrl;
            await CopyImageAsync(row, deadline.Token, ct);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException)
        {
            if (ct.IsCancellationRequested)
            {
                throw;
            }

            row.Status = LinkPreviewStatus.Failed;
        }
    }

    /// <summary>Keeps a copy of the page's image in BlueChat's store, so viewers never load it from the third-party site.
    /// Every copy has its own key (tenant, URL hash, new id): a refresh never overwrites an object another row or reader
    /// still uses. Any problem with the image, storage included, only leaves the preview without one.</summary>
    private async Task CopyImageAsync(LinkPreview row, CancellationToken fetchToken, CancellationToken ct)
    {
        row.ImageKey = null;
        row.ImageContentType = null;
        if (row.ImageUrl is null || !Uri.TryCreate(row.ImageUrl, UriKind.Absolute, out var imageUrl))
        {
            return;
        }

        try
        {
            var image = await fetcher.FetchImageAsync(imageUrl, fetchToken);
            if (image is null)
            {
                return;
            }

            var key = $"link-previews/{currentUser.TenantId:N}/{row.UrlHash}/{Guid.CreateVersion7():N}";
            await objects.PutAsync(settings.FilesBucket, key, image.Content, image.ContentType, ct);
            row.ImageKey = key;
            row.ImageContentType = image.ContentType;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException && !ct.IsCancellationRequested)
        {
            // No image this time (also when the shared deadline ran out).
        }
    }

    /// <summary>Removing an unused copy is housekeeping: a storage error must not fail the reader's request.</summary>
    private async Task DeleteQuietlyAsync(string key, CancellationToken ct)
    {
        try
        {
            await objects.DeleteAsync(settings.FilesBucket, key, ct);
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or IOException && !ct.IsCancellationRequested)
        {
            // Left behind; it is never referenced again.
        }
    }
}
