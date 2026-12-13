using BlueChat.Api.Web;
using BlueChat.Application.Features.Chat;
using BlueChat.Application.Features.Files;
using BlueChat.Infrastructure.Identity;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;

namespace BlueChat.Api.Controllers;

/// <summary>The images inside a chat or channel message (Graph hostedContents; T-215, docs/00 D89): whoever may read the message reads them.</summary>
[ApiController]
[Route("api/v1")]
[SelfGuarded("Each request first reads the message through GetChatMessage/GetChannelMessage, which apply the caller's (or the organisation's application's) right to read it; only that message's inline images are served.")]
public sealed class HostedContentsController(IMediator mediator) : ControllerBase
{
    [HttpGet("chats/{conversationId:guid}/messages/{messageId:guid}/hosted-contents")]
    public async Task<ApiResponse<IReadOnlyList<HostedContentDto>>> ChatList(Guid conversationId, Guid messageId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetHostedContents(conversationId, null, null, null, messageId, OrganisationApps.IsApp(User)), ct));

    [HttpGet("chats/{conversationId:guid}/messages/{messageId:guid}/hosted-contents/{contentId:guid}/value")]
    public async Task<IActionResult> ChatValue(Guid conversationId, Guid messageId, Guid contentId, CancellationToken ct) =>
        Serve(await mediator.Send(new GetHostedContent(conversationId, null, null, null, messageId, contentId, OrganisationApps.IsApp(User)), ct));

    [HttpGet("teams/{teamId:guid}/channels/{channelId:guid}/posts/{postId:guid}/messages/{messageId:guid}/hosted-contents")]
    public async Task<ApiResponse<IReadOnlyList<HostedContentDto>>> ChannelList(Guid teamId, Guid channelId, Guid postId, Guid messageId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetHostedContents(null, teamId, channelId, postId, messageId, OrganisationApps.IsApp(User)), ct));

    [HttpGet("teams/{teamId:guid}/channels/{channelId:guid}/posts/{postId:guid}/messages/{messageId:guid}/hosted-contents/{contentId:guid}/value")]
    public async Task<IActionResult> ChannelValue(Guid teamId, Guid channelId, Guid postId, Guid messageId, Guid contentId, CancellationToken ct) =>
        Serve(await mediator.Send(new GetHostedContent(null, teamId, channelId, postId, messageId, contentId, OrganisationApps.IsApp(User)), ct));

    /// <summary>As the file content endpoint serves it: nosniff and a sandboxing CSP keep an image from acting as a page.</summary>
    private FileStreamResult Serve(FileContent content)
    {
        Response.RegisterForDisposeAsync(content.Body);
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        Response.Headers.CacheControl = "private, no-cache";
        return File(content.Body.Content, content.File.Inline ? content.File.ContentType : "application/octet-stream", lastModified: null,
            entityTag: new EntityTagHeaderValue($"\"{content.File.Id:N}-{content.File.Version}\""));
    }
}
