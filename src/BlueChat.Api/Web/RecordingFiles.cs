using BlueChat.Application.Features.Calls;
using BlueChat.Infrastructure.Storage;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Web;

/// <summary>One stream file of a ready recording, with byte ranges so a player seeks (T-175); the reader's right is checked by GetRecordingFile.</summary>
internal static class RecordingFiles
{
    public static async Task<IActionResult> ServeAsync(ControllerBase controller, IMediator mediator, IObjectStore store, Guid recordingId, string file,
        CancellationToken ct, bool download = false)
    {
        var where = await mediator.Send(new GetRecordingFile(recordingId, file, download), ct);
        if (download)
        {
            // To save (T-669): the file under its own name; the name is one the recording's manifest lists.
            controller.Response.Headers.ContentDisposition = new Microsoft.Net.Http.Headers.ContentDispositionHeaderValue("attachment") { FileNameStar = file }
                .ToString();
        }

        return await ServeAsync(controller, store, where, ct);
    }

    /// <summary>A file whose reader's right was already checked (a webinar registrant's own link, T-654).</summary>
    public static async Task<IActionResult> ServeAsync(ControllerBase controller, IObjectStore store, RecordingFileDto where, CancellationToken ct)
    {
        controller.Response.Headers.AcceptRanges = "bytes";
        controller.Response.Headers.CacheControl = "private, max-age=3600";
        var range = controller.Request.GetTypedHeaders().Range?.Ranges.FirstOrDefault();
        if (range is { From: { } from })
        {
            var part = await store.GetRangeAsync(where.Bucket, where.Key, from, range.To, ct);
            if (part is null)
            {
                return controller.StatusCode(StatusCodes.Status416RangeNotSatisfiable);
            }

            controller.Response.StatusCode = StatusCodes.Status206PartialContent;
            controller.Response.Headers.ContentRange = $"bytes {part.From}-{part.To}/{part.Total}";
            controller.Response.ContentLength = part.To - part.From + 1;
            controller.Response.ContentType = "video/webm";
            await using (part)
            {
                await part.Content.CopyToAsync(controller.Response.Body, ct);
            }

            return new EmptyResult();
        }

        var whole = await store.GetAsync(where.Bucket, where.Key, ct);
        if (whole is null)
        {
            return controller.NotFound();
        }

        return controller.File(whole.Content, where.Key.EndsWith(".json", StringComparison.Ordinal) ? "application/json" : "video/webm");
    }
}
