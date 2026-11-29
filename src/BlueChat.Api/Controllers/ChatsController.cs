using BlueChat.Api.Web;
using BlueChat.Application.Features.Chat;
using BlueChat.Domain;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

[ApiController]
[Route("api/v1/chats")]
[SelfGuarded("Every operation is scoped to the caller by the chat handlers' active-membership checks.")]
public sealed class ChatsController(IMediator mediator) : ControllerBase
{
    [HttpGet]
    public async Task<ApiResponse<IReadOnlyList<ConversationDto>>> List(CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetMyConversations(), ct));

    [HttpPost("self")]
    public async Task<ApiResponse<ConversationDto>> Self(CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetOrCreateSelfConversation(), ct));

    [HttpPost("direct")]
    public async Task<ApiResponse<ConversationDto>> Direct(CreateDirectChatRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetOrCreateDirectConversation(request.UserId), ct));

    [HttpPost("group")]
    public async Task<ApiResponse<ConversationDto>> Group(CreateGroupChatRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CreateGroupConversation(request.Title, request.ParticipantIds), ct));

    [HttpPost("{conversationId:guid}/members")]
    public async Task<ApiResponse<MessageDto>> AddMembers(Guid conversationId, AddChatMembersRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AddConversationMembers(conversationId, request.UserIds, request.History,
            request.HistoryDays), ct));

    [HttpDelete("{conversationId:guid}/members/{userId:guid}")]
    public async Task<ApiResponse<MessageDto>> RemoveMember(Guid conversationId, Guid userId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new RemoveConversationMember(conversationId, userId), ct));

    [HttpPost("{conversationId:guid}/leave")]
    public async Task<ApiResponse<MessageDto>> Leave(Guid conversationId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new LeaveConversation(conversationId), ct));

    [HttpPut("{conversationId:guid}/title")]
    public async Task<ApiResponse<MessageDto>> Rename(Guid conversationId, RenameChatRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new RenameConversation(conversationId, request.Title), ct));

    [HttpGet("{conversationId:guid}/messages")]
    public async Task<ApiResponse<MessagePageDto>> Messages(Guid conversationId, [FromQuery] long afterSequence = 0,
        [FromQuery] int limit = 50, CancellationToken ct = default) =>
        ApiResponse.Ok(await mediator.Send(new GetMessages(conversationId, afterSequence, limit), ct));

    [HttpPost("{conversationId:guid}/messages")]
    public async Task<ApiResponse<MessageDto>> Send(Guid conversationId, SendChatMessageRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SendMessage(conversationId, request.ClientMessageId, request.Text, request.Importance), ct));

    [HttpPut("{conversationId:guid}/read")]
    public async Task<ApiResponse<ReadConversationDto>> Read(Guid conversationId, ReadConversationRequest request, CancellationToken ct) =>
        ApiResponse.Ok(new ReadConversationDto(await mediator.Send(new MarkConversationRead(conversationId, request.Sequence), ct)));

    [HttpPost("{conversationId:guid}/typing")]
    public async Task<ApiResponse<object>> Typing(Guid conversationId, CancellationToken ct) 
    {
        await mediator.Send(new NotifyTyping(conversationId), ct);
        return ApiResponse.Ok<object>(new { });
    }
}

public sealed record CreateDirectChatRequest(Guid UserId);

public sealed record CreateGroupChatRequest(string Title, IReadOnlyList<Guid> ParticipantIds);

public sealed record AddChatMembersRequest(IReadOnlyList<Guid> UserIds, HistoryVisibility History, int? HistoryDays);

public sealed record RenameChatRequest(string Title);

public sealed record SendChatMessageRequest(Guid ClientMessageId, string Text, MessageImportance Importance = MessageImportance.Normal);

public sealed record ReadConversationRequest(long Sequence);

public sealed record ReadConversationDto(long LastReadSequence);
