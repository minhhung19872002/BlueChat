using BlueChat.Api.Web;
using BlueChat.Application.Features.Calls;
using BlueChat.Application.Features.Chat;
using BlueChat.Infrastructure.Calls;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>Calls in chats (T-130–T-133, docs/00 D34).</summary>
[ApiController]
[Route("api/v1")]
[SelfGuarded("Every call belongs to a chat: the handlers require a current member of that chat.")]
public sealed class CallsController(IMediator mediator) : ControllerBase
{
    public sealed record StartBody(bool Video, bool ScreenShare = false);

    [HttpPost("chats/{conversationId:guid}/calls")]
    public async Task<ApiResponse<CallDto>> Start(Guid conversationId, StartBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new StartCall(conversationId, body.Video, body.ScreenShare), ct));

    /// <summary>Call history (T-138), newest first; page with <c>before</c> (the last row's startedAt).</summary>
    [HttpGet("calls")]
    public async Task<ApiResponse<IReadOnlyList<CallHistoryEntry>>> History([FromQuery] DateTimeOffset? before, [FromQuery] int limit = 50,
        CancellationToken ct = default) => ApiResponse.Ok(await mediator.Send(new GetCallHistory(before, limit), ct));

    /// <summary>Removes a call from my call history, on all my devices (T-788).</summary>
    [HttpDelete("calls/{callId:guid}/history")]
    public async Task<ApiResponse<object?>> RemoveFromHistory(Guid callId, CancellationToken ct)
    {
        await mediator.Send(new RemoveFromCallHistory(callId), ct);
        return ApiResponse.Ok<object?>(null);
    }

    [HttpGet("calls/{callId:guid}")]
    public async Task<ApiResponse<CallDto>> Get(Guid callId, CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new GetCall(callId), ct));

    /// <summary>Reports a call one was in as suspicious (T-328).</summary>
    [HttpPost("calls/{callId:guid}/report")]
    public async Task<ApiResponse<MessageReportDto>> Report(Guid callId, [FromBody] ChatsController.ReportBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new ReportCall(callId, body.Reason, body.Note, body.ParticipantIds), ct));

    public sealed record TicketBody(bool Consent = false, bool CaptureProtected = false, bool Companion = false);

    /// <summary>A ticket for the media node; <c>consent</c> agrees to the meeting's consent message when it asks for one (T-494).</summary>
    [HttpPost("calls/{callId:guid}/ticket")]
    public async Task<ApiResponse<CallTicketDto>> Ticket(Guid callId, [FromBody] TicketBody? body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetCallTicket(callId, body?.Consent == true, body?.CaptureProtected == true, body?.Companion == true), ct));

    /// <summary>Whether joining this call's meeting asks for consent first, and the message (T-494).</summary>
    [HttpGet("calls/{callId:guid}/consent")]
    public async Task<ApiResponse<MeetingConsentDto>> Consent(Guid callId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetMeetingConsent(callId), ct));

    public sealed record InviteBody(Guid UserId);

    /// <summary>My hold (T-541), besides the media node's, so delegates see the call held.</summary>
    [HttpPut("calls/{id:guid}/hold")]
    public async Task<ApiResponse<object>> Hold(Guid id, HoldBody body, CancellationToken ct)
    {
        await mediator.Send(new SetMyHold(id, body.On), ct);
        return ApiResponse.Ok<object>(new { onHold = body.On });
    }

    public sealed record HoldBody(bool On);

    /// <summary>Calls my delegates hold for me (T-546), which I can resume with delegate-resume.</summary>
    [HttpGet("calls/held-for-me")]
    public async Task<ApiResponse<IReadOnlyList<HeldForMeDto>>> HeldForMe(CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetCallsHeldForMe(), ct));

    /// <summary>A delegate resumes a delegator's held call (T-541), or a delegator one a delegate holds for them (T-546); a ticket follows.</summary>
    [HttpPost("calls/{id:guid}/delegate-resume")]
    public async Task<ApiResponse<CallDto>> DelegateResume(Guid id, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new ResumeForDelegator(id), ct));

    /// <summary>A delegate calls someone on a delegator's behalf (T-539); a ticket follows as usual.</summary>
    [HttpPost("calls/on-behalf")]
    public async Task<ApiResponse<CallDto>> CallOnBehalf(OnBehalfBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CallOnBehalf(body.DelegatorId, body.UserId, body.Video), ct));

    public sealed record OnBehalfBody(Guid DelegatorId, Guid UserId, bool Video);

    /// <summary>Parks a call (T-535): returns the code that picks it up.</summary>
    [HttpPost("calls/{callId:guid}/park")]
    public async Task<ApiResponse<ParkedCallDto>> Park(Guid callId, CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new ParkCall(callId), ct));

    /// <summary>Picks up a parked call with its code (T-535); a ticket follows as usual.</summary>
    [HttpPost("calls/parked/{code}/pick-up")]
    public async Task<ApiResponse<CallDto>> PickUp(string code, CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new PickUpParkedCall(code), ct));

    /// <summary>A delegate joins a delegator's call going on (T-533); a ticket follows as usual.</summary>
    [HttpPost("calls/{callId:guid}/delegate-join")]
    public async Task<ApiResponse<CallDto>> JoinAsDelegate(Guid callId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new JoinAsDelegate(callId), ct));

    /// <summary>Locks or unlocks a call against delegates joining (T-533).</summary>
    [HttpPut("calls/{callId:guid}/delegates-locked")]
    public async Task<ApiResponse<CallDto>> SetDelegatesLocked(Guid callId, LockBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetDelegatesLocked(callId, body.Locked), ct));

    public sealed record LockBody(bool Locked);

    /// <summary>The timer on the meeting stage (T-746): start (with seconds), pause, resume, reset or stop.</summary>
    [HttpPut("calls/{callId:guid}/timer")]
    public async Task<ApiResponse<CallDto>> SetTimer(Guid callId, TimerBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetCallTimer(callId, body.Action, body.Seconds), ct));

    public sealed record TimerBody(CallTimerAction Action, int? Seconds);

    /// <summary>An interpreter switches the language they interpret into (T-598).</summary>
    [HttpPut("calls/{callId:guid}/interpreting")]
    public async Task<ApiResponse<CallDto>> SetInterpreting(Guid callId, InterpretingBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetInterpreting(callId, body.Language ?? ""), ct));

    public sealed record InterpretingBody(string? Language);

    /// <summary>"Edit display name" (T-664): my name in this meeting only; empty goes back to my own.</summary>
    [HttpPut("calls/{callId:guid}/name")]
    public async Task<ApiResponse<CallDto>> SetMeetingName(Guid callId, MeetingNameBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetMeetingName(callId, body.Name), ct));

    public sealed record MeetingNameBody(string? Name);

    /// <summary>"Make an interpreter" (T-599): someone in the meeting interprets from one language into another.</summary>
    [HttpPut("calls/{callId:guid}/participants/{userId:guid}/interpreter")]
    public async Task<ApiResponse<CallDto>> MakeInterpreter(Guid callId, Guid userId, InterpreterBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetInterpreter(callId, userId, body.From ?? "", body.To ?? ""), ct));

    /// <summary>"Make an attendee" (T-599): the interpreter goes back to listening.</summary>
    [HttpDelete("calls/{callId:guid}/participants/{userId:guid}/interpreter")]
    public async Task<ApiResponse<CallDto>> MakeAttendee(Guid callId, Guid userId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetInterpreter(callId, userId, null, null), ct));

    public sealed record InterpreterBody(string? From, string? To);

    /// <summary>The people I last transferred calls to (T-836), offered under the transfer search.</summary>
    [HttpGet("calls/transfer-suggestions")]
    public async Task<ApiResponse<IReadOnlyList<CallPersonDto>>> TransferSuggestions(CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetTransferSuggestions(), ct));

    /// <summary>Transfers a one-on-one call to someone else (T-779).</summary>
    [HttpPost("calls/{callId:guid}/transfer")]
    public async Task<ApiResponse<CallDto>> Transfer(Guid callId, TransferBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new TransferCall(callId, body.UserId, body.RingBack, body.ToVoicemail, body.Topic, body.Summary), ct));

    public sealed record TransferBody(Guid UserId, bool RingBack = false, bool ToVoicemail = false, string? Topic = null, string? Summary = null);

    /// <summary>My public key for an end-to-end encrypted call (T-790).</summary>
    [HttpPut("calls/{callId:guid}/e2ee")]
    public async Task<ApiResponse<CallDto>> SetKey(Guid callId, KeyBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetCallKey(callId, body.PublicKey), ct));

    public sealed record KeyBody(string PublicKey);

    /// <summary>A new group key for an end-to-end encrypted meeting (T-791), wrapped for each of the others.</summary>
    [HttpPut("calls/{callId:guid}/e2ee/group")]
    public async Task<ApiResponse<CallDto>> SetGroupKey(Guid callId, GroupKeyBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetGroupKey(callId, body.Epoch, body.Keys ?? []), ct));

    public sealed record GroupKeyBody(int Epoch, IReadOnlyList<WrappedKey>? Keys);

    /// <summary>"Call merge" (T-786): brings the people of a call I hold into this one.</summary>
    [HttpPost("calls/{callId:guid}/merge")]
    public async Task<ApiResponse<CallDto>> Merge(Guid callId, MergeBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new MergeCalls(callId, body.CallId), ct));

    public sealed record MergeBody(Guid CallId);

    /// <summary>What the one who transferred the call told me about it (T-784).</summary>
    [HttpGet("calls/{callId:guid}/context")]
    public async Task<ApiResponse<CallContextDto>> Context(Guid callId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetCallContext(callId), ct));

    [HttpPost("calls/{callId:guid}/participants")]
    public async Task<ApiResponse<CallDto>> Invite(Guid callId, InviteBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new InviteToCall(callId, body.UserId), ct));

    public sealed record LobbyBody(IReadOnlyList<Guid>? UserIds, bool Admit);

    public sealed record LobbyMessageBody(string Text);

    /// <summary>The lobby chat (T-711): the organisers write to the people waiting.</summary>
    [HttpPost("calls/{callId:guid}/lobby/messages")]
    public async Task<ApiResponse<LobbyMessageDto>> SendLobbyMessage(Guid callId, LobbyMessageBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SendLobbyMessage(callId, body.Text ?? ""), ct));

    /// <summary>The lobby chat as the caller may see it (T-711).</summary>
    [HttpGet("calls/{callId:guid}/lobby/messages")]
    public async Task<ApiResponse<IReadOnlyList<LobbyMessageDto>>> LobbyMessages(Guid callId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetLobbyMessages(callId), ct));

    /// <summary>A meeting's lobby (T-151): let people in (no ids: everyone waiting) or turn them away.</summary>
    [HttpPost("calls/{callId:guid}/lobby")]
    public async Task<ApiResponse<CallDto>> Lobby(Guid callId, LobbyBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AnswerLobby(callId, body.UserIds ?? [], body.Admit), ct));

    /// <summary>"This is not a bot" (T-515): an organiser clears a participant's suspected-bot mark for this meeting.</summary>
    [HttpPost("calls/{callId:guid}/participants/{userId:guid}/not-bot")]
    public async Task<ApiResponse<CallDto>> NotBot(Guid callId, Guid userId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new ClearSuspectedBot(callId, userId), ct));

    public sealed record ModerateBody(ModerationAction Action, IReadOnlyList<Guid>? UserIds);

    /// <summary>Mute people (none named: everyone but me) or remove them from a meeting's room (T-164, T-165).</summary>
    [HttpPost("calls/{callId:guid}/moderate")]
    public async Task<ApiResponse<CallDto>> Moderate(Guid callId, ModerateBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new ModerateCall(callId, body.Action, body.UserIds ?? []), ct));

    public sealed record RoleBody(BlueChat.Domain.CallRole Role);

    /// <summary>Make someone a presenter or an attendee during the meeting (T-152).</summary>
    [HttpPut("calls/{callId:guid}/participants/{userId:guid}/role")]
    public async Task<ApiResponse<CallDto>> Role(Guid callId, Guid userId, RoleBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetCallRole(callId, userId, body.Role), ct));

    public sealed record RecordingBody(bool On, bool AudioOnly = false);

    /// <summary>Start or stop recording the call (T-174): in a meeting those who run it and presenters, in a call anyone in it.</summary>
    [HttpPost("calls/{callId:guid}/recording")]
    public async Task<ApiResponse<CallDto>> Recording(Guid callId, RecordingBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetRecording(callId, body.On, AudioOnly: body.AudioOnly), ct));

    public sealed record RecordingConsentBody(bool Consent);

    /// <summary>My answer to recording consent (T-768): Yes gives back the mic, camera and sharing; No stays view-only.</summary>
    [HttpPut("calls/{callId:guid}/recording-consent")]
    public async Task<ApiResponse<CallDto>> RecordingConsent(Guid callId, RecordingConsentBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetRecordingConsent(callId, body.Consent), ct));

    /// <summary>A recording and, once ready, its manifest (T-174, T-175): for the call's people.</summary>
    [HttpGet("recordings/{recordingId:guid}")]
    public async Task<ApiResponse<RecordingDto>> GetRecording(Guid recordingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetRecording(recordingId), ct));

    public sealed record RecordingExpiryBody(DateTimeOffset? ExpiresAt);

    /// <summary>When a recording expires (T-871): extend it, pick a date, or null to remove the expiration.</summary>
    public sealed record ShareRecordingBody(IReadOnlyList<Guid>? UserIds);

    /// <summary>Share a recording with people (T-883): they watch it and are told; how many were new.</summary>
    [HttpPost("recordings/{recordingId:guid}/shares")]
    public async Task<ApiResponse<int>> ShareRecording(Guid recordingId, ShareRecordingBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new ShareRecording(recordingId, body.UserIds ?? []), ct));

    /// <summary>Who a recording is shared with directly (T-921), for whoever manages it.</summary>
    [HttpGet("recordings/{recordingId:guid}/shares")]
    public async Task<ApiResponse<IReadOnlyList<RecordingShareDto>>> RecordingShares(Guid recordingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetRecordingShares(recordingId), ct));

    /// <summary>Stops sharing a recording with one person (T-921).</summary>
    [HttpDelete("recordings/{recordingId:guid}/shares/{userId:guid}")]
    public async Task<ApiResponse<IReadOnlyList<RecordingShareDto>>> StopSharingRecording(Guid recordingId, Guid userId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new StopSharingRecording(recordingId, userId), ct));

    /// <summary>Stops sharing a recording with everyone (T-921).</summary>
    [HttpDelete("recordings/{recordingId:guid}/shares")]
    public async Task<ApiResponse<IReadOnlyList<RecordingShareDto>>> StopSharingRecordingWithAll(Guid recordingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new StopSharingRecording(recordingId, null), ct));

    /// <summary>Delete a recording (T-884): to the recycle bin, restorable for 30 days.</summary>
    [HttpDelete("recordings/{recordingId:guid}")]
    public async Task<ApiResponse<RecordingDto>> DeleteRecording(Guid recordingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new DeleteRecording(recordingId), ct));

    /// <summary>Restore a deleted recording from the recycle bin (T-884).</summary>
    [HttpPost("recordings/{recordingId:guid}/restore")]
    public async Task<ApiResponse<RecordingDto>> RestoreRecording(Guid recordingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new RestoreRecording(recordingId), ct));

    [HttpPut("recordings/{recordingId:guid}/expiry")]
    public async Task<ApiResponse<RecordingDto>> SetRecordingExpiry(Guid recordingId, RecordingExpiryBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetRecordingExpiry(recordingId, body.ExpiresAt), ct));

    /// <summary>One stream file of a ready recording, with byte ranges so the player seeks (T-175); <c>download=true</c> to save it, which a
    /// channel meeting's members may be refused (T-669).</summary>
    [HttpGet("recordings/{recordingId:guid}/files/{file}")]
    public Task<IActionResult> RecordingFile(Guid recordingId, string file, [FromServices] BlueChat.Infrastructure.Storage.IObjectStore store,
        CancellationToken ct, [FromQuery] bool download = false) => RecordingFiles.ServeAsync(this, mediator, store, recordingId, file, ct, download);

    /// <summary>A meeting room's attendance (T-176), for its organiser.</summary>
    [HttpGet("calls/{callId:guid}/attendance")]
    public async Task<ApiResponse<AttendanceReportDto>> Attendance(Guid callId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetAttendance(callId), ct));

    /// <summary>The same as CSV to download (T-176).</summary>
    [HttpGet("calls/{callId:guid}/attendance.csv")]
    public async Task<IActionResult> AttendanceCsv(Guid callId, CancellationToken ct)
    {
        var report = await mediator.Send(new GetAttendance(callId), ct);
        var name = $"attendance-{report.StartedAt.UtcDateTime:yyyy-MM-dd-HHmm}.csv";
        return File(System.Text.Encoding.UTF8.GetBytes(GetAttendanceHandler.Csv(report)), "text/csv; charset=utf-8", name);
    }

    /// <summary>End the meeting for everyone (T-165).</summary>
    [HttpPost("calls/{callId:guid}/end")]
    public async Task<ApiResponse<CallDto>> End(Guid callId, CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new EndCallForEveryone(callId), ct));

    [HttpPost("calls/{callId:guid}/decline")]
    public async Task<ApiResponse<CallDto>> Decline(Guid callId, CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new DeclineCall(callId), ct));

    /// <summary>I hang up: an unanswered call stops ringing, a one-on-one call ends for both (BUG-197).</summary>
    [HttpPost("calls/{callId:guid}/hang-up")]
    public async Task<ApiResponse<CallDto>> HangUp(Guid callId, CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new HangUpCall(callId), ct));

    public sealed record GuestJoinBody(string? Name, string? Passcode, string? WebinarToken = null, bool Consent = false, bool Automated = false,
        string? Email = null, string? EmailCode = null, string? Captcha = null, string? LinkSecret = null);

    /// <summary>
    /// Someone without an account joins a meeting by its link (T-178, docs/00 D47): name and passcode (or the link's own secret, T-1000), their pass (if any) in
    /// the X-BC-Guest header. Called again while waiting; answers where they stand and, once let in, a ticket.
    /// </summary>
    [AllowAnonymous]
    [HttpPost("guest/meetings/{code}/join")]
    public async Task<ApiResponse<GuestJoinDto>> GuestJoin(string code, GuestJoinBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GuestJoinMeeting(code, body.Name ?? "", body.Passcode ?? "", Request.Headers[GuestPasses.Header].FirstOrDefault(),
            body.WebinarToken, HttpContext.Connection.RemoteIpAddress?.ToString(), body.Consent, Request.Headers.UserAgent.ToString(), body.Automated,
            body.Email, body.EmailCode, body.Captcha, body.LinkSecret), ct));

    public sealed record QualityBody(DateTimeOffset From, DateTimeOffset To, int AudioPackets, double? RttMsAvg, double? RttMsMax, double? LossUpAvg,
        double? LossDownAvg, double? JitterMsAvg, string? Connection, int VideoPackets = 0, double? VideoFrameLossAvg = null, double? VideoLossAvg = null,
        string? Network = null, int? VideoFreezes = null, double? VideoFreezeMs = null)
    {
        public ReportCallQuality For(Guid callId, System.Net.IPAddress? client) => new(callId, From, To, AudioPackets, RttMsAvg, RttMsMax, LossUpAvg,
            LossDownAvg, JitterMsAvg, Connection, VideoPackets, VideoFrameLossAvg, VideoLossAvg, client?.ToString(), Network, VideoFreezes, VideoFreezeMs);
    }

    /// <summary>About a minute of my connection to the call, from my browser (spec §6.8, T-242).</summary>
    [HttpPost("calls/{callId:guid}/quality")]
    public async Task<ApiResponse<bool>> Quality(Guid callId, QualityBody body, CancellationToken ct)
    {
        await mediator.Send(body.For(callId, HttpContext.Connection.RemoteIpAddress), ct);
        return ApiResponse.Ok(true);
    }

    public sealed record RatingBody(int Rating, string? Comment);

    /// <summary>"Rate My Call" (T-803): my answer to the call quality survey.</summary>
    [HttpPost("calls/{callId:guid}/rating")]
    public async Task<ApiResponse<bool>> Rate(Guid callId, RatingBody body, CancellationToken ct)
    {
        await mediator.Send(new BlueChat.Application.Features.Calls.RateCall(callId, body.Rating, body.Comment), ct);
        return ApiResponse.Ok(true);
    }

    /// <summary>A guest's answer to the survey when the meeting ends (T-804), by their pass in the X-BC-Guest header.</summary>
    [AllowAnonymous]
    [HttpPost("guest/calls/{callId:guid}/rating")]
    public async Task<ApiResponse<bool>> GuestRate(Guid callId, RatingBody body, CancellationToken ct)
    {
        await mediator.Send(new BlueChat.Application.Features.Calls.GuestRateCall(Request.Headers[GuestPasses.Header].FirstOrDefault(),
            new BlueChat.Application.Features.Calls.RateCall(callId, body.Rating, body.Comment)), ct);
        return ApiResponse.Ok(true);
    }

    /// <summary>What of the live town hall I am in can be rewound to (T-1020).</summary>
    [HttpGet("calls/{callId:guid}/rewind")]
    public async Task<ApiResponse<RewindDto>> Rewind(Guid callId, CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new GetRewind(callId), ct));

    /// <summary>One file of a part of it: its <c>manifest.json</c>, or a stream the manifest lists.</summary>
    [HttpGet("calls/{callId:guid}/rewind/{part:int}/{file}")]
    public async Task<IActionResult> RewindFile(Guid callId, int part, string file, [FromServices] BlueChat.Infrastructure.Storage.IObjectStore store,
        CancellationToken ct) => await RecordingFiles.ServeAsync(this, store, await mediator.Send(new GetRewindFile(callId, part, file), ct), ct);

    /// <summary>The same for a guest watching a public town hall, by their pass in the X-BC-Guest header.</summary>
    [AllowAnonymous]
    [HttpGet("guest/calls/{callId:guid}/rewind")]
    public async Task<ApiResponse<RewindDto>> GuestRewind(Guid callId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetRewind(callId, Request.Headers[GuestPasses.Header].FirstOrDefault(), Guest: true), ct));

    [AllowAnonymous]
    [HttpGet("guest/calls/{callId:guid}/rewind/{part:int}/{file}")]
    public async Task<IActionResult> GuestRewindFile(Guid callId, int part, string file, [FromServices] BlueChat.Infrastructure.Storage.IObjectStore store,
        CancellationToken ct) => await RecordingFiles.ServeAsync(this, store,
            await mediator.Send(new GetRewindFile(callId, part, file, Request.Headers[GuestPasses.Header].FirstOrDefault(), Guest: true), ct), ct);

    public sealed record GuestMessageBody(Guid ClientMessageId, string? Text);

    /// <summary>The meeting's chat for a guest without an account (T-1001), by their pass in the X-BC-Guest header: what is new or changed since <c>after</c>.</summary>
    [AllowAnonymous]
    [HttpGet("guest/calls/{callId:guid}/chat")]
    public async Task<ApiResponse<GuestChatDto>> GuestChat(Guid callId, CancellationToken ct, [FromQuery] long after = 0) =>
        ApiResponse.Ok(await mediator.Send(new GetGuestChat(Request.Headers[GuestPasses.Header].FirstOrDefault(), callId, after), ct));

    /// <summary>A guest writes in the meeting's chat (T-1001): plain text.</summary>
    [AllowAnonymous]
    [HttpPost("guest/calls/{callId:guid}/chat")]
    public async Task<ApiResponse<GuestChatMessageDto>> GuestSend(Guid callId, GuestMessageBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SendGuestMessage(Request.Headers[GuestPasses.Header].FirstOrDefault(), callId, body.ClientMessageId, body.Text ?? ""), ct));

    /// <summary>The chat of a meeting for a person of another organisation who is in it (T-1015), through its organisation.</summary>
    [HttpGet("calls/{callId:guid}/outsider-chat")]
    public async Task<ApiResponse<GuestChatDto>> OutsiderChat(Guid callId, CancellationToken ct, [FromQuery] long after = 0) =>
        ApiResponse.Ok(await mediator.Send(new GetOutsiderChat(new OutsiderPlace(CallId: callId), after), ct));

    [HttpPost("calls/{callId:guid}/outsider-chat")]
    public async Task<ApiResponse<GuestChatMessageDto>> OutsiderSend(Guid callId, GuestMessageBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SendOutsiderMessage(new OutsiderPlace(CallId: callId), body.ClientMessageId, body.Text ?? ""), ct));

    /// <summary>The same before and after it, for one who accepted the invitation (T-1018).</summary>
    [HttpGet("meetings/{meetingId:guid}/outsider-chat")]
    public async Task<ApiResponse<GuestChatDto>> OutsiderMeetingChat(Guid meetingId, CancellationToken ct, [FromQuery] long after = 0) =>
        ApiResponse.Ok(await mediator.Send(new GetOutsiderChat(new OutsiderPlace(MeetingId: meetingId), after), ct));

    [HttpPost("meetings/{meetingId:guid}/outsider-chat")]
    public async Task<ApiResponse<GuestChatMessageDto>> OutsiderMeetingSend(Guid meetingId, GuestMessageBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SendOutsiderMessage(new OutsiderPlace(MeetingId: meetingId), body.ClientMessageId, body.Text ?? ""), ct));

    /// <summary>The same from a guest without an account (T-242), by their pass in the X-BC-Guest header.</summary>
    [AllowAnonymous]
    [HttpPost("guest/calls/{callId:guid}/quality")]
    public async Task<ApiResponse<bool>> GuestQuality(Guid callId, QualityBody body, CancellationToken ct)
    {
        await mediator.Send(new GuestReportCallQuality(Request.Headers[GuestPasses.Header].FirstOrDefault(), body.For(callId, HttpContext.Connection.RemoteIpAddress)), ct);
        return ApiResponse.Ok(true);
    }

    /// <summary>The public key media nodes check call tickets with (JWKS, RFC 7517); no secret in it.</summary>
    [AllowAnonymous]
    [HttpGet("calls/ticket-keys")]
    public async Task<IActionResult> TicketKeys([FromServices] CallTicketKeys keys)
    {
        Response.Headers.CacheControl = "public, max-age=300";
        return new JsonResult(await keys.JwksAsync());
    }
}
