using BlueChat.Api.Web;
using BlueChat.Application.Features.Apps;
using BlueChat.Application.Features.Chat;
using BlueChat.Domain;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

[ApiController]
[Route("api/v1/chats")]
[SelfGuarded("Every operation is scoped to the caller by the chat handlers' active-membership checks; an organisation's application token reaches only GET of one message, of a chat's members and pinned message and POST of a new chat, with its organisation-wide roles (OrganisationApps).")]
public sealed class ChatsController(IMediator mediator) : ControllerBase
{
    [HttpGet]
    public async Task<ApiResponse<IReadOnlyList<ConversationDto>>> List([FromQuery] bool includeHidden = false, CancellationToken ct = default) =>
        ApiResponse.Ok(await mediator.Send(new GetMyConversations(includeHidden), ct));

    [HttpGet("sections")]
    public async Task<ApiResponse<IReadOnlyList<ChatSectionDto>>> Sections(CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetMySections(), ct));

    [HttpPost("sections")]
    public async Task<ApiResponse<ChatSectionDto>> CreateSection(SectionNameRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CreateSection(request.Name), ct));

    [HttpPut("sections/{sectionId:guid}")]
    public async Task<ApiResponse<ChatSectionDto>> RenameSection(Guid sectionId, SectionNameRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new RenameSection(sectionId, request.Name), ct));

    [HttpDelete("sections/{sectionId:guid}")]
    public async Task<ApiResponse<object>> DeleteSection(Guid sectionId, CancellationToken ct)
    {
        await mediator.Send(new DeleteSection(sectionId), ct);
        return ApiResponse.Ok<object>(new { deleted = true });
    }

    [HttpPut("sections/order")]
    public async Task<ApiResponse<IReadOnlyList<ChatSectionDto>>> ReorderSections(ReorderSectionsRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new ReorderSections(request.SectionIds), ct));

    [HttpPut("sections/{sectionId:guid}/chats")]
    public async Task<ApiResponse<ChatSectionDto>> ReorderSectionChats(Guid sectionId, ReorderPinsRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new ReorderSectionChats(sectionId, request.ConversationIds), ct));

    [HttpPut("{conversationId:guid}/section")]
    public async Task<ApiResponse<IReadOnlyList<ChatSectionDto>>> MoveToSection(Guid conversationId, MoveToSectionRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new MoveChatToSection(conversationId, request.SectionId), ct));

    [HttpPut("pins")]
    public async Task<ApiResponse<IReadOnlyList<ConversationDto>>> ReorderPins(ReorderPinsRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new ReorderPinnedConversations(request.ConversationIds), ct));

    [HttpPut("{conversationId:guid}/pin")]
    public async Task<ApiResponse<ConversationDto>> Pin(Guid conversationId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetConversationPinned(conversationId, true), ct));

    [HttpDelete("{conversationId:guid}/pin")]
    public async Task<ApiResponse<ConversationDto>> Unpin(Guid conversationId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetConversationPinned(conversationId, false), ct));

    [HttpPut("{conversationId:guid}/hidden")]
    public async Task<ApiResponse<ConversationDto>> Hide(Guid conversationId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetConversationHidden(conversationId, true), ct));

    [HttpDelete("{conversationId:guid}/hidden")]
    public async Task<ApiResponse<ConversationDto>> Unhide(Guid conversationId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetConversationHidden(conversationId, false), ct));

    /// <summary>Removes a one-on-one chat's history for me only (T-478); the other person keeps it.</summary>
    [HttpDelete("{conversationId:guid}/history")]
    public async Task<ApiResponse<ConversationDto>> RemoveHistory(Guid conversationId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new RemoveConversationHistory(conversationId), ct));

    [HttpPut("{conversationId:guid}/mute")]
    public async Task<ApiResponse<ConversationDto>> Mute(Guid conversationId,
        [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] MuteRequest? request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetConversationMuted(conversationId, true, request?.Until), ct));

    [HttpDelete("{conversationId:guid}/mute")]
    public async Task<ApiResponse<ConversationDto>> Unmute(Guid conversationId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetConversationMuted(conversationId, false, null), ct));

    public sealed record ReportBody(MessageReportReason Reason, string? Note, IReadOnlyList<Guid>? ParticipantIds = null);

    /// <summary>Reports a chat message as suspicious (T-324); channel posts go through the same route with their message id.</summary>
    [HttpPost("{conversationId:guid}/messages/{messageId:guid}/report")]
    public async Task<ApiResponse<MessageReportDto>> Report(Guid conversationId, Guid messageId, [FromBody] ReportBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new ReportMessage(messageId, body.Reason, body.Note), ct));

    /// <summary>Marks every chat read (T-319); <c>changed</c> is how many were unread, at most a batch per call.</summary>
    [HttpPost("read-all")]
    public async Task<ApiResponse<ReadAllResult>> ReadAll(CancellationToken ct) =>
        ApiResponse.Ok(new ReadAllResult(await mediator.Send(new MarkAllConversationsRead(), ct)));

    public sealed record ReadAllResult(int Changed);

    [HttpPost("{conversationId:guid}/unread")]
    public async Task<ApiResponse<ConversationDto>> MarkUnread(Guid conversationId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new MarkConversationUnread(conversationId), ct));

    /// <summary>
    /// Graph's <c>POST /chats</c> (T-215): every member listed, the caller included; one-on-one returns the existing chat. An organisation's
    /// application (role Chat.Create.All) creates a chat among people of its organisation without being a member.
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Create(CreateChatRequest request, [FromServices] ICurrentUser me, CancellationToken ct)
    {
        var chatType = request.ChatType ?? (ConversationType)(-1);
        var members = request.Members ?? [];
        if (OrganisationApps.IsApp(User))
        {
            return Ok(ApiResponse.Ok(await mediator.Send(new CreateOrganisationChat(chatType, request.Topic, members), ct)));
        }

        var others = members.Where(id => id != me.UserId).Distinct().ToList();
        if (!members.Contains(me.UserId) || others.Count != members.Count - 1)
        {
            throw AppException.BadRequest("group_members_invalid");
        }

        return chatType switch
        {
            ConversationType.OneOnOne when others.Count == 1 && string.IsNullOrWhiteSpace(request.Topic) =>
                Ok(ApiResponse.Ok(await mediator.Send(new GetOrCreateDirectConversation(others[0]), ct))),
            ConversationType.OneOnOne => throw AppException.BadRequest(others.Count == 1 ? "chat_topic_invalid" : "group_members_invalid"),
            ConversationType.Group => Ok(ApiResponse.Ok(await mediator.Send(new CreateGroupConversation(request.Topic, others), ct))),
            _ => throw AppException.BadRequest("validation_failed"),
        };
    }

    [HttpPost("self")]
    public async Task<ApiResponse<ConversationDto>> Self(CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetOrCreateSelfConversation(), ct));

    [HttpPost("direct")]
    public async Task<ApiResponse<ConversationDto>> Direct(CreateDirectChatRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetOrCreateDirectConversation(request.UserId), ct));

    /// <summary>A chat with a member of another organisation, found by e-mail address (external access, docs/00 D88).</summary>
    [HttpPost("external")]
    public async Task<ApiResponse<ConversationDto>> External(CreateExternalChatRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new StartExternalChat(request.Address), ct));

    /// <summary>A person of another organisation into a group chat, by e-mail address (T-239): one other organisation per group chat.</summary>
    [HttpPost("{conversationId:guid}/external-members")]
    public async Task<ApiResponse<MessageDto>> AddExternalMember(Guid conversationId, CreateExternalChatRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AddExternalGroupMember(conversationId, request.Address), ct));

    [HttpPost("group")]
    public async Task<ApiResponse<ConversationDto>> Group(CreateGroupChatRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CreateGroupConversation(request.Title, request.ParticipantIds), ct));

    [HttpPost("{conversationId:guid}/members")]
    public async Task<ApiResponse<MessageDto>> AddMembers(Guid conversationId, AddChatMembersRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AddConversationMembers(conversationId, request.UserIds, request.History,
            request.HistoryDays), ct));

    /// <summary>A group chat's join link (T-642): whether "Allow join via link" is on, and the link's token.</summary>
    [HttpGet("{conversationId:guid}/join-link")]
    public async Task<ApiResponse<ChatJoinLinkDto>> JoinLink(Guid conversationId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetChatJoinLink(conversationId), ct));

    [HttpPut("{conversationId:guid}/join-link")]
    public async Task<ApiResponse<ChatJoinLinkDto>> SetJoinLink(Guid conversationId, ChatJoinLinkRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetChatJoinLink(conversationId, request.On), ct));

    /// <summary>What a join link leads to, before joining (T-642).</summary>
    [HttpGet("join/{token}")]
    public async Task<ApiResponse<ChatJoinPreviewDto>> JoinPreview(string token, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new PreviewChatJoinLink(token), ct));

    /// <summary>Joins the group chat behind a join link (T-642); answers with the chat's id.</summary>
    [HttpPost("join/{token}")]
    public async Task<ApiResponse<object>> Join(string token, CancellationToken ct) =>
        ApiResponse.Ok<object>(new { conversationId = await mediator.Send(new JoinChatByLink(token), ct) });

    [HttpGet("{conversationId:guid}/members")]
    public async Task<ApiResponse<IReadOnlyList<ConversationMemberDto>>> Members(Guid conversationId, CancellationToken ct) =>
        ApiResponse.Ok(OrganisationApps.IsApp(User)
            ? await mediator.Send(new GetOrganisationChatMembers(conversationId), ct)
            : await mediator.Send(new GetConversationMembers(conversationId), ct));

    /// <summary>Names of people who left or were removed, for their messages and the chat's system messages (BUG-096).</summary>
    [HttpGet("{conversationId:guid}/former-members")]
    public async Task<ApiResponse<IReadOnlyList<FormerMemberDto>>> FormerMembers(Guid conversationId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetFormerConversationMembers(conversationId), ct));

    [HttpDelete("{conversationId:guid}/members/{userId:guid}")]
    public async Task<ApiResponse<MessageDto>> RemoveMember(Guid conversationId, Guid userId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new RemoveConversationMember(conversationId, userId), ct));

    [HttpPost("{conversationId:guid}/leave")]
    public async Task<ApiResponse<MessageDto>> Leave(Guid conversationId, [FromQuery] bool removeHistory = false, CancellationToken ct = default) =>
        ApiResponse.Ok(await mediator.Send(new LeaveConversation(conversationId, removeHistory), ct));

    [HttpPut("{conversationId:guid}/image")]
    public async Task<ApiResponse<MessageDto>> SetImage(Guid conversationId, ChatImageRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetConversationImage(conversationId, request.FileId), ct));

    [HttpGet("{conversationId:guid}/image")]
    public async Task<IActionResult> Image(Guid conversationId, CancellationToken ct)
    {
        var image = await mediator.Send(new GetConversationImage(conversationId), ct);
        Response.RegisterForDisposeAsync(image);
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.CacheControl = "private, max-age=86400";
        return File(image.Content, image.ContentType.StartsWith("image/", StringComparison.Ordinal) ? image.ContentType : "application/octet-stream");
    }

    [HttpPut("{conversationId:guid}/title")]
    public async Task<ApiResponse<MessageDto>> Rename(Guid conversationId, RenameChatRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new RenameConversation(conversationId, request.Title), ct));

    [HttpGet("{conversationId:guid}/messages")]
    public async Task<ApiResponse<MessagePageDto>> Messages(Guid conversationId, [FromQuery] long afterSequence = 0,
        [FromQuery] int limit = 50, [FromQuery] long? beforeSequence = null, CancellationToken ct = default) =>
        ApiResponse.Ok(await mediator.Send(new GetMessages(conversationId, afterSequence, limit, beforeSequence), ct));

    /// <summary>One message (Graph GET /chats/{id}/messages/{id}); also for an organisation's application with Chat.Messages.Read.All.</summary>
    [HttpGet("{conversationId:guid}/messages/{messageId:guid}")]
    public async Task<ApiResponse<MessageDto>> Message(Guid conversationId, Guid messageId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetChatMessage(conversationId, messageId, OrganisationApps.IsApp(User)), ct));

    /// <summary>A copy of a file I may read, ready to attach here (T-335, "Attach files" from the cloud).</summary>
    [HttpPost("{conversationId:guid}/files/copy")]
    public async Task<ApiResponse<BlueChat.Application.Features.Files.FileDto>> CopyFile(Guid conversationId, [FromBody] CopyFileBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new BlueChat.Application.Features.Files.CopyFileToChat(conversationId, body.FileId ?? Guid.Empty), ct));

    /// <summary>The file to copy; a missing one is refused after the caller's access to the chat is checked.</summary>
    public sealed record CopyFileBody(Guid? FileId);

    /// <summary>This chat's recordings I may watch, newest first (T-889).</summary>
    [HttpGet("{conversationId:guid}/recordings")]
    public async Task<ApiResponse<IReadOnlyList<BlueChat.Application.Features.Calls.ChatRecordingDto>>> Recordings(Guid conversationId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new BlueChat.Application.Features.Calls.ListChatRecordings(conversationId), ct));

    [HttpGet("{conversationId:guid}/files")]
    public async Task<ApiResponse<IReadOnlyList<BlueChat.Application.Features.Files.SharedFileDto>>> Files(Guid conversationId,
        [FromQuery] bool imagesOnly = false, [FromQuery] long? beforeSequence = null, [FromQuery] int limit = 50, CancellationToken ct = default) =>
        ApiResponse.Ok(await mediator.Send(new BlueChat.Application.Features.Files.GetChatFiles(conversationId, imagesOnly, beforeSequence, limit), ct));

    /// <summary>Links shared in this chat (T-345).</summary>
    [HttpGet("{conversationId:guid}/links")]
    public async Task<ApiResponse<IReadOnlyList<BlueChat.Application.Features.Files.SharedLinkDto>>> Links(Guid conversationId, [FromQuery] int limit = 50,
        CancellationToken ct = default) =>
        ApiResponse.Ok(await mediator.Send(new BlueChat.Application.Features.Files.GetChatLinks(conversationId, limit), ct));

    [HttpGet("{conversationId:guid}/search")]
    public async Task<ApiResponse<IReadOnlyList<MessageDto>>> Search(Guid conversationId, [FromQuery] string? q, [FromQuery] int limit = 20,
        [FromQuery] bool hasAttachment = false, [FromQuery] Guid? senderId = null, [FromQuery] DateTimeOffset? from = null, [FromQuery] DateTimeOffset? to = null,
        [FromQuery] string? fileType = null, CancellationToken ct = default) =>
        ApiResponse.Ok(await mediator.Send(new SearchMessages(conversationId, q ?? "", limit, hasAttachment, senderId, from, to, fileType), ct));

    [HttpPost("{conversationId:guid}/messages")]
    public async Task<ApiResponse<MessageDto>> Send(Guid conversationId, SendChatMessageRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SendMessage(conversationId, request.ClientMessageId, request.Text, request.Importance,
            request.ReplyToMessageId, request.Forward, request.Html, request.AttachmentIds, request.DraftRevision,
            request.DraftDevice, DlpOverrideReason: request.DlpOverrideReason), ct));

    public sealed record ExternalRequestAnswer(bool Blocked);

    public sealed record CardActionRequest(string Type, string? Verb, System.Text.Json.JsonElement? Data, IReadOnlyDictionary<string, string>? Inputs);

public sealed record ChatTabRequest(string? Name, string? Url, Guid? AppId = null);

    /// <summary>T-043: website tabs of a chat.</summary>
    [HttpGet("{conversationId:guid}/tabs")]
    public async Task<ApiResponse<IReadOnlyList<ChatTabDto>>> Tabs(Guid conversationId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetChatTabs(conversationId), ct));

    [HttpPost("{conversationId:guid}/tabs")]
    public async Task<ApiResponse<ChatTabDto>> AddTab(Guid conversationId, ChatTabRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AddChatTab(conversationId, request.Name ?? "", request.Url ?? "", request.AppId), ct));

    [HttpPut("{conversationId:guid}/tabs/{tabId:guid}")]
    public async Task<ApiResponse<ChatTabDto>> RenameTab(Guid conversationId, Guid tabId, ChatTabRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new RenameChatTab(conversationId, tabId, request.Name ?? ""), ct));

    [HttpDelete("{conversationId:guid}/tabs/{tabId:guid}")]
    public async Task<ApiResponse<object>> RemoveTab(Guid conversationId, Guid tabId, CancellationToken ct)
    {
        await mediator.Send(new RemoveChatTab(conversationId, tabId), ct);
        return ApiResponse.Ok<object>(new { removed = true });
    }

    public sealed record ChatNoteBody(string Html, int BaseVersion);

    public sealed record ChatNoteItemBody(bool Checked);

    /// <summary>A group chat's shared notes (T-1023); a save names the version it started from.</summary>
    [HttpGet("{conversationId:guid}/notes")]
    public async Task<ApiResponse<ChatNoteDto>> Notes(Guid conversationId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetChatNote(conversationId), ct));

    [HttpPut("{conversationId:guid}/notes")]
    public async Task<ApiResponse<ChatNoteDto>> SaveNotes(Guid conversationId, ChatNoteBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SaveChatNote(conversationId, body.Html, body.BaseVersion), ct));

    /// <summary>Who can be mentioned in the notes.</summary>
    [HttpGet("{conversationId:guid}/notes/people")]
    public async Task<ApiResponse<IReadOnlyList<ChatNotePersonDto>>> NotePeople(Guid conversationId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetChatNotePeople(conversationId), ct));

    /// <summary>Ticks or clears one checklist item of the notes as they are now.</summary>
    [HttpPut("{conversationId:guid}/notes/items/{itemId:guid}")]
    public async Task<ApiResponse<ChatNoteDto>> CheckNoteItem(Guid conversationId, Guid itemId, ChatNoteItemBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CheckChatNoteItem(conversationId, itemId, body.Checked), ct));

    [HttpGet("{conversationId:guid}/pinned-message")]
    public async Task<ApiResponse<PinnedMessageDto?>> PinnedMessage(Guid conversationId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetPinnedMessage(conversationId, OrganisationApps.IsApp(User)), ct));

    [HttpPut("{conversationId:guid}/pinned-message")]
    public async Task<ApiResponse<PinnedMessageDto?>> PinMessage(Guid conversationId, PinMessageRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetPinnedMessage(conversationId, request.MessageId), ct));

    [HttpDelete("{conversationId:guid}/pinned-message")]
    public async Task<ApiResponse<PinnedMessageDto?>> UnpinMessage(Guid conversationId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetPinnedMessage(conversationId, null), ct));

    [HttpGet("saved")]
    public async Task<ApiResponse<IReadOnlyList<SavedMessageDto>>> Saved([FromQuery] DateTimeOffset? before = null,
        [FromQuery] int limit = 50, [FromQuery] SavedPlace where = SavedPlace.All, CancellationToken ct = default) =>
        ApiResponse.Ok(await mediator.Send(new GetSavedMessages(before, limit, where), ct));

    [HttpPut("{conversationId:guid}/messages/{messageId:guid}/saved")]
    public async Task<ApiResponse<object>> Save(Guid conversationId, Guid messageId, CancellationToken ct)
    {
        await mediator.Send(new SetMessageSaved(conversationId, messageId, true), ct);
        return ApiResponse.Ok<object>(new { saved = true });
    }

    [HttpDelete("{conversationId:guid}/messages/{messageId:guid}/saved")]
    public async Task<ApiResponse<object>> Unsave(Guid conversationId, Guid messageId, CancellationToken ct)
    {
        await mediator.Send(new SetMessageSaved(conversationId, messageId, false), ct);
        return ApiResponse.Ok<object>(new { saved = false });
    }

    [HttpGet("{conversationId:guid}/changes")]
    public async Task<ApiResponse<MessageChangesDto>> Changes(Guid conversationId, [FromQuery] long after = 0,
        [FromQuery] int limit = 100, CancellationToken ct = default) =>
        ApiResponse.Ok(await mediator.Send(new GetMessageChanges(conversationId, after, limit), ct));

    [HttpPut("{conversationId:guid}/messages/{messageId:guid}")]
    public async Task<ApiResponse<MessageDto>> Edit(Guid conversationId, Guid messageId, EditChatMessageRequest request,
        CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new EditMessage(conversationId, messageId, request.Text, request.Importance, request.Html, request.DlpOverrideReason), ct));

    [HttpPost("{conversationId:guid}/scheduled")]
    public async Task<ApiResponse<ScheduledMessageDto>> Schedule(Guid conversationId, ScheduleMessageRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new ScheduleMessage(conversationId, request.Text, request.SendAt, request.Importance,
            request.ReplyToMessageId, request.Html), ct));

    [HttpGet("{conversationId:guid}/scheduled")]
    public async Task<ApiResponse<IReadOnlyList<ScheduledMessageDto>>> Scheduled(Guid conversationId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetScheduledMessages(conversationId), ct));

    [HttpPut("scheduled/{id:guid}")]
    public async Task<ApiResponse<ScheduledMessageDto>> Reschedule(Guid id, UpdateScheduledRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new UpdateScheduledMessage(id, request.Text, request.SendAt, request.Html), ct));

    [HttpDelete("scheduled/{id:guid}")]
    public async Task<ApiResponse<object>> CancelScheduled(Guid id, CancellationToken ct)
    {
        await mediator.Send(new CancelScheduledMessage(id), ct);
        return ApiResponse.Ok<object>(new { cancelled = true });
    }

    [HttpGet("drafts")]
    public async Task<ApiResponse<IReadOnlyList<DraftDto>>> Drafts(CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetMyDrafts(), ct));

    [HttpPut("{conversationId:guid}/draft")]
    public async Task<ApiResponse<DraftDto?>> SaveDraft(Guid conversationId, SaveDraftRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SaveDraft(conversationId, request.Text, request.ReplyToMessageId, request.Importance, request.Html,
            request.Revision, request.Device), ct));

    [HttpDelete("{conversationId:guid}/messages/{messageId:guid}")]
    public async Task<ApiResponse<MessageDto>> Delete(Guid conversationId, Guid messageId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetMessageDeleted(conversationId, messageId, true), ct));

    [HttpPost("{conversationId:guid}/messages/{messageId:guid}/restore")]
    public async Task<ApiResponse<MessageDto>> Restore(Guid conversationId, Guid messageId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetMessageDeleted(conversationId, messageId, false), ct));

    /// <summary>The emoji travels in the body: a path segment would need escaping rules for every client.</summary>
    /// <summary>An Action.Execute or Action.Submit on a bot's card (T-212), sent to the bot; also for a channel post's conversation.</summary>
    [HttpPost("{conversationId:guid}/messages/{messageId:guid}/card-actions")]
    public async Task<ApiResponse<bool>> CardAction(Guid conversationId, Guid messageId, CardActionRequest request, CancellationToken ct)
    {
        await mediator.Send(new SubmitCardAction(conversationId, messageId, request.Type, request.Verb, request.Data, request.Inputs), ct);
        return ApiResponse.Ok(true);
    }

    [HttpPost("{conversationId:guid}/messages/{messageId:guid}/reactions")]
    public async Task<ApiResponse<MessageDto>> React(Guid conversationId, Guid messageId, ReactionRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetMessageReaction(conversationId, messageId, request.Emoji, true), ct));

    [HttpPost("{conversationId:guid}/messages/{messageId:guid}/reactions/remove")]
    public async Task<ApiResponse<MessageDto>> Unreact(Guid conversationId, Guid messageId, ReactionRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetMessageReaction(conversationId, messageId, request.Emoji, false), ct));

    [HttpGet("{conversationId:guid}/receipts")]
    public async Task<ApiResponse<ReadReceiptsDto>> Receipts(Guid conversationId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetReadReceipts(conversationId), ct));

    /// <summary>200 with null data when the message has no previewable link or previews are turned off.</summary>
    [HttpGet("{conversationId:guid}/messages/{messageId:guid}/link-preview")]
    public async Task<ApiResponse<LinkPreviewDto?>> LinkPreview(Guid conversationId, Guid messageId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetLinkPreview(conversationId, messageId), ct));

    /// <summary>BlueChat's copy of the preview image (PNG, JPEG, GIF or WebP by its bytes); nosniff and a closed CSP like
    /// every other stored image.</summary>
    [HttpGet("{conversationId:guid}/messages/{messageId:guid}/link-preview/image")]
    public async Task<IActionResult> LinkPreviewImage(Guid conversationId, Guid messageId, CancellationToken ct)
    {
        var image = await mediator.Send(new GetLinkPreviewImage(conversationId, messageId), ct);
        Response.RegisterForDisposeAsync(image);
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        Response.Headers.CacheControl = "private, max-age=3600";
        return File(image.Content, image.ContentType.StartsWith("image/", StringComparison.Ordinal) ? image.ContentType : "application/octet-stream");
    }

    [HttpGet("{conversationId:guid}/messages/{messageId:guid}/read-by")]
    public async Task<ApiResponse<IReadOnlyList<Guid>>> ReadBy(Guid conversationId, Guid messageId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetReadBy(conversationId, messageId), ct));

    /// <summary>Accepts (or unblocks) a chat someone of another organisation started, or blocks them (T-239).</summary>
    [HttpPut("{conversationId:guid}/external-request")]
    public async Task<ApiResponse<ConversationDto>> AnswerExternal(Guid conversationId, ExternalRequestAnswer request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AnswerExternalChat(conversationId, request.Blocked), ct));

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

public sealed record CreateChatRequest(ConversationType? ChatType, string? Topic, IReadOnlyList<Guid>? Members);

public sealed record CreateDirectChatRequest(Guid UserId);

public sealed record CreateExternalChatRequest(string Address);

public sealed record CreateGroupChatRequest(string? Title, IReadOnlyList<Guid> ParticipantIds);

public sealed record AddChatMembersRequest(IReadOnlyList<Guid> UserIds, HistoryVisibility History, int? HistoryDays);

public sealed record RenameChatRequest(string Title);

public sealed record ChatImageRequest(Guid? FileId);

public sealed record SendChatMessageRequest(
    Guid ClientMessageId,
    string Text,
    MessageImportance Importance = MessageImportance.Normal,
    Guid? ReplyToMessageId = null,
    IReadOnlyList<ForwardSource>? Forward = null,
    string? Html = null,
    IReadOnlyList<Guid>? AttachmentIds = null,
    long DraftRevision = 0,
    string? DraftDevice = null,
    string? DlpOverrideReason = null);

public sealed record PinMessageRequest(Guid MessageId);

/// <summary><c>Html</c>, when given, is the rich body and <c>Text</c> may be empty.</summary>
/// <summary><c>DlpOverrideReason</c>: why the edit goes out past a DLP policy that allows it (T-254).</summary>
public sealed record EditChatMessageRequest(string Text, MessageImportance? Importance = null, string? Html = null, string? DlpOverrideReason = null);

public sealed record SaveDraftRequest(string Text, Guid? ReplyToMessageId = null, MessageImportance Importance = MessageImportance.Normal,
    string? Html = null, long Revision = 0, string? Device = null);

public sealed record ScheduleMessageRequest(string Text, DateTimeOffset SendAt,
    MessageImportance Importance = MessageImportance.Normal, Guid? ReplyToMessageId = null, string? Html = null);

public sealed record UpdateScheduledRequest(string Text, DateTimeOffset SendAt, string? Html = null);

public sealed record ReorderPinsRequest(IReadOnlyList<Guid> ConversationIds);

public sealed record SectionNameRequest(string Name);

public sealed record ReorderSectionsRequest(IReadOnlyList<Guid> SectionIds);

public sealed record MoveToSectionRequest(Guid? SectionId);

public sealed record MuteRequest(DateTimeOffset? Until);

public sealed record ReactionRequest(string Emoji);

public sealed record ReadConversationRequest(long Sequence);

public sealed record ReadConversationDto(long LastReadSequence);

public sealed record ChatJoinLinkRequest(bool On);
