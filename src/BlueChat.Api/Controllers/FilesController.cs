using System.Globalization;
using System.Text;
using BlueChat.Api.Web;
using BlueChat.Application.Features.Files;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Files;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;

namespace BlueChat.Api.Controllers;

/// <summary>Resumable uploads with the tus 1.0 protocol (core + creation) and downloads (spec §8.7). tus clients follow
/// the Location and Upload-Offset headers; PATCH bodies are raw bytes.</summary>
[ApiController]
[Route("api/v1/files")]
[SelfGuarded("Uploads belong to their uploader; downloads check conversation membership in the handlers.")]
public sealed class FilesController(IMediator mediator, FileUploads uploads) : ControllerBase
{
    private const string TusVersion = "1.0.0";

    /// <summary>Upper bound of one PATCH body; clients send chunks of a few megabytes (tus "chunkSize").</summary>
    private const long MaxPatchBytes = 64L * 1024 * 1024;

    [HttpOptions]
    public IActionResult Options()
    {
        Response.Headers["Tus-Resumable"] = TusVersion;
        Response.Headers["Tus-Version"] = TusVersion;
        Response.Headers["Tus-Extension"] = "creation";
        return NoContent();
    }

    [HttpPost]
    public async Task<IActionResult> Create(CancellationToken ct)
    {
        if (!TusRequest() || !long.TryParse(Request.Headers["Upload-Length"], NumberStyles.None, CultureInfo.InvariantCulture, out var length))
        {
            throw AppException.BadRequest("upload_invalid");
        }

        var metadata = ParseMetadata(Request.Headers["Upload-Metadata"].ToString());
        if (!metadata.TryGetValue("filename", out var name))
        {
            throw AppException.BadRequest("upload_invalid");
        }

        // A chat upload names its conversation; a channel upload (T-083) names its team and channel.
        BlueChat.Domain.FileItem file;
        if (metadata.TryGetValue("channelId", out var channelText) && Guid.TryParse(channelText, out var channelId)
            && metadata.TryGetValue("teamId", out var teamText) && Guid.TryParse(teamText, out var teamId))
        {
            file = await uploads.CreateForChannelAsync(teamId, channelId, name, length, ct);
        }
        else if (BlueChat.Infrastructure.Identity.SharedChannelGuests.Host(HttpContext) is not null)
        {
            // Someone of another organisation, through the host (T-073): only the shared channel's files, never a chat's.
            throw AppException.BadRequest("upload_invalid");
        }
        else if (metadata.TryGetValue("conversationId", out var conversation) && Guid.TryParse(conversation, out var conversationId))
        {
            file = await uploads.CreateAsync(conversationId, name, length, ct);
        }
        else
        {
            throw AppException.BadRequest("upload_invalid");
        }
        Response.Headers["Tus-Resumable"] = TusVersion;
        Response.Headers["Upload-Offset"] = file.ReceivedBytes.ToString(CultureInfo.InvariantCulture);
        return Created($"/api/v1/files/{file.Id}", ApiResponse.Ok(FileDto.From(file)));
    }

    [HttpHead("{fileId:guid}")]
    public async Task<IActionResult> Offset(Guid fileId, CancellationToken ct)
    {
        var file = await uploads.GetOwnAsync(fileId, ct);
        Response.Headers["Tus-Resumable"] = TusVersion;
        Response.Headers["Upload-Offset"] = file.ReceivedBytes.ToString(CultureInfo.InvariantCulture);
        Response.Headers["Upload-Length"] = file.Size.ToString(CultureInfo.InvariantCulture);
        Response.Headers.CacheControl = "no-store";
        return Ok();
    }

    [HttpPatch("{fileId:guid}")]
    [RequestSizeLimit(MaxPatchBytes)]
    public async Task<IActionResult> Append(Guid fileId, CancellationToken ct)
    {
        if (!TusRequest() || Request.ContentType != "application/offset+octet-stream")
        {
            return StatusCode(StatusCodes.Status415UnsupportedMediaType);
        }

        if (!long.TryParse(Request.Headers["Upload-Offset"], NumberStyles.None, CultureInfo.InvariantCulture, out var offset))
        {
            throw AppException.BadRequest("upload_invalid");
        }

        var file = await uploads.AppendAsync(fileId, offset, Request.Body, ct);
        Response.Headers["Tus-Resumable"] = TusVersion;
        Response.Headers["Upload-Offset"] = file.ReceivedBytes.ToString(CultureInfo.InvariantCulture);
        return NoContent();
    }

    /// <summary>The Files screen: recent files, files the caller shared, files in their teams (spec 8.7).</summary>
    [HttpGet("overview")]
    public async Task<ApiResponse<IReadOnlyList<BlueChat.Application.Features.Search.FileHitDto>>> Overview(
        [FromQuery] BlueChat.Application.Features.Files.FilesView view = BlueChat.Application.Features.Files.FilesView.Recent, CancellationToken ct = default) =>
        ApiResponse.Ok(await mediator.Send(new BlueChat.Application.Features.Files.GetFilesOverview(view), ct));

    public sealed record TransferBody(Guid TeamId, Guid ChannelId, Guid TargetTeamId, Guid TargetChannelId, Guid? TargetFolderId, bool Copy,
        BlueChat.Application.Features.Files.NameClash OnClash, IReadOnlyList<BlueChat.Application.Features.Files.TransferItem>? Items,
        string? DlpOverrideReason = null);

    /// <summary>Moves or copies files and folders of a channel's Files tab to a folder of this or another channel (T-988); the answer says what
    /// became of each. A 200 can hold refused items.</summary>
    [HttpPost("transfer")]
    public async Task<ApiResponse<BlueChat.Application.Features.Files.TransferResultDto>> Transfer(TransferBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new BlueChat.Application.Features.Files.TransferFiles(body.TeamId, body.ChannelId, body.TargetTeamId, body.TargetChannelId,
            body.TargetFolderId, body.Copy, body.OnClash, body.Items ?? [], body.DlpOverrideReason), ct));

    public sealed record EmptyFoldersBody(Guid TeamId, Guid ChannelId, IReadOnlyList<Guid>? FolderIds);

    /// <summary>After folders moved to another channel: removes those of the list that are empty now (T-988).</summary>
    [HttpPost("transfer/empty-folders")]
    public async Task<ApiResponse<object>> RemoveEmptyFolders(EmptyFoldersBody body, CancellationToken ct) =>
        ApiResponse.Ok<object>(new { removed = await mediator.Send(new BlueChat.Application.Features.Files.RemoveEmptyFolders(body.TeamId, body.ChannelId, body.FolderIds ?? []), ct) });

    public sealed record ZipBody(Guid? TeamId, Guid? ChannelId, IReadOnlyList<Guid>? FileIds, IReadOnlyList<Guid>? FolderIds);

    /// <summary>Files and folders of a channel's Files tab, or without a channel files sent in chats, as one ZIP (T-1004), written as it is read.</summary>
    [HttpPost("zip")]
    public async Task<IActionResult> Zip(ZipBody body, [FromServices] BlueChat.Application.Features.Files.FilesZipWriter writer, CancellationToken ct)
    {
        var zip = await mediator.Send(new BlueChat.Application.Features.Files.GetFilesZip(body.TeamId, body.ChannelId, body.FileIds ?? [], body.FolderIds ?? []), ct);
        Response.ContentType = "application/zip";
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.CacheControl = "private, no-store";
        var disposition = new ContentDispositionHeaderValue("attachment");
        if (zip.Name is not null)
        {
            disposition.SetHttpFileName(zip.Name);
        }

        Response.Headers.ContentDisposition = disposition.ToString();
        await writer.WriteAsync(zip, Response.Body, ct);
        return new EmptyResult();
    }

    public sealed record RenameBody(string Name, string? DlpOverrideReason = null);

    public sealed record FavoriteBody(bool Favorite);

    /// <summary>Marks a file as one of my favourites, or takes the mark off (T-735).</summary>
    [HttpPut("{fileId:guid}/favorite")]
    public async Task<IActionResult> Favorite(Guid fileId, FavoriteBody body, CancellationToken ct)
    {
        await mediator.Send(new BlueChat.Application.Features.Files.SetFileFavorite(fileId, body.Favorite), ct);
        return NoContent();
    }

    public sealed record AltTextBody(string? AltText);

    /// <summary>I opened the file (T-708): it heads my recently opened files.</summary>
    [HttpPost("{fileId:guid}/opened")]
    public async Task<IActionResult> Opened(Guid fileId, CancellationToken ct)
    {
        await mediator.Send(new BlueChat.Application.Features.Files.MarkFileOpened(fileId), ct);
        return NoContent();
    }

    /// <summary>An image's alt text (T-707), by its uploader.</summary>
    [HttpPut("{fileId:guid}/alt-text")]
    public async Task<ApiResponse<FileDto>> SetAltText(Guid fileId, AltTextBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new BlueChat.Application.Features.Files.SetFileAltText(fileId, body.AltText), ct));

    [HttpPut("{fileId:guid}/name")]
    public async Task<ApiResponse<FileDto>> Rename(Guid fileId, RenameBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new BlueChat.Application.Features.Files.RenameFile(fileId, body.Name ?? "", body.DlpOverrideReason), ct));

    [HttpDelete("{fileId:guid}")]
    public async Task<ApiResponse<object>> Delete(Guid fileId, CancellationToken ct)
    {
        await mediator.Send(new BlueChat.Application.Features.Files.DeleteFile(fileId), ct);
        return ApiResponse.Ok<object>(new { deleted = true });
    }

    public sealed record VersionBody(Guid FileId, string? DlpOverrideReason = null);

    public sealed record RestoreBody(string? DlpOverrideReason = null);

    /// <summary>T-122: a finished upload becomes the file's new content; the content it had is kept as an earlier version.</summary>
    [HttpPost("{fileId:guid}/versions")]
    public async Task<ApiResponse<FileDto>> AddVersion(Guid fileId, VersionBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new BlueChat.Application.Features.Files.AddFileVersion(fileId, body.FileId, body.DlpOverrideReason), ct));

    [HttpGet("{fileId:guid}/versions")]
    public async Task<ApiResponse<IReadOnlyList<BlueChat.Application.Features.Files.FileVersionDto>>> Versions(Guid fileId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new BlueChat.Application.Features.Files.GetFileVersions(fileId), ct));

    [HttpPost("{fileId:guid}/versions/{versionId:guid}/restore")]
    public async Task<ApiResponse<FileDto>> RestoreVersion(Guid fileId, Guid versionId,
        [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] RestoreBody? body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new BlueChat.Application.Features.Files.RestoreFileVersion(fileId, versionId, body?.DlpOverrideReason), ct));

    [HttpGet("{fileId:guid}")]
    public async Task<ApiResponse<FileDto>> Get(Guid fileId, CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new GetFile(fileId), ct));

    /// <summary>The bytes, as an attachment unless the type is one a browser shows without running anything. nosniff and a
    /// sandboxing CSP keep a file from ever acting as a BlueChat page.</summary>
    [HttpGet("{fileId:guid}/content")]
    public async Task<IActionResult> Content(Guid fileId, CancellationToken ct)
    {
        var content = await mediator.Send(new GetFileContent(fileId), ct);
        Response.RegisterForDisposeAsync(content.Body);
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        // A new version keeps the file's address (T-122), so a browser may keep the bytes but must ask each time; the tag names
        // the version, and an unchanged one is answered "not modified" (BUG-110).
        Response.Headers.CacheControl = "private, no-cache";
        var disposition = new ContentDispositionHeaderValue(content.File.Inline ? "inline" : "attachment");
        disposition.SetHttpFileName(content.File.Name);
        Response.Headers.ContentDisposition = disposition.ToString();
        return File(content.Body.Content, content.File.Inline ? content.File.ContentType : "application/octet-stream", lastModified: null,
            entityTag: new EntityTagHeaderValue($"\"{content.File.Id:N}-{content.File.Version}\""));
    }

    /// <summary>A small picture of an image or video, to show it in a list (T-924); 404 where there is none and the file itself is too large.</summary>
    [HttpGet("{fileId:guid}/preview")]
    public async Task<IActionResult> Preview(Guid fileId, CancellationToken ct)
    {
        var preview = await mediator.Send(new BlueChat.Application.Features.Files.GetFilePreview(fileId), ct);
        Response.RegisterForDisposeAsync(preview.Body);
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        Response.Headers.CacheControl = "private, no-cache";
        return File(preview.Body.Content, preview.ContentType, lastModified: null,
            entityTag: new EntityTagHeaderValue($"\"{preview.File.Id:N}-{preview.File.Version}{(preview.Small ? "-p" : "")}\""));
    }

    /// <summary>The picture of a file the caller just uploaded: a WebP or JPEG of at most 256 KB, once.</summary>
    [HttpPut("{fileId:guid}/preview")]
    [RequestSizeLimit(BlueChat.Application.Features.Files.FilePreviewRules.MaxBytes + 1024)]
    public async Task<IActionResult> SetPreview(Guid fileId, CancellationToken ct)
    {
        using var body = new MemoryStream();
        await Request.Body.CopyToAsync(body, ct);
        await mediator.Send(new BlueChat.Application.Features.Files.SetFilePreview(fileId, body.ToArray()), ct);
        return NoContent();
    }

    private bool TusRequest() => Request.Headers["Tus-Resumable"] == TusVersion;

    /// <summary>tus Upload-Metadata: comma-separated "key base64value" pairs.</summary>
    private static Dictionary<string, string> ParseMetadata(string header)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in header.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = pair.Split(' ', 2);
            try
            {
                values[parts[0]] = parts.Length == 2 ? Encoding.UTF8.GetString(Convert.FromBase64String(parts[1])) : "";
            }
            catch (FormatException)
            {
                throw AppException.BadRequest("upload_invalid");
            }
        }

        return values;
    }
}
