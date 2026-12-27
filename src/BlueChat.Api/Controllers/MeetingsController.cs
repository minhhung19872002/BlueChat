using BlueChat.Api.Web;
using BlueChat.Application.Features.Meetings;
using BlueChat.Domain;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>Scheduled meetings (spec §9.2, T-140): create, read, list by time, change, cancel, answer.</summary>
[ApiController]
[Route("api/v1/meetings")]
[SelfGuarded("A meeting is visible to its organiser, its invitees and its chat's members; changes are the organiser's (MeetingAccess).")]
public sealed class MeetingsController(IMediator mediator) : ControllerBase
{
    /// <param name="AgendaHtml">The agenda (T-991): the meeting's shared notes, from the start or changed with the meeting; null leaves them alone.</param>
    /// <param name="AgendaVersion">When changing a meeting: the version of the notes the agenda was written from.</param>
    /// <param name="Location">Where people meet (T-1006); when changing a meeting, null leaves it as it is and empty takes it away.</param>
    public sealed record MeetingBody(string Title, string? DescriptionHtml, DateTimeOffset StartAt, DateTimeOffset EndAt, string TimeZone,
        string? Recurrence, IReadOnlyList<MeetingInviteeInput>? Invitees, Guid? TeamId = null, Guid? ChannelId = null, Guid? TemplateId = null,
        Guid? LabelId = null, bool Instant = false, string? AgendaHtml = null, int AgendaVersion = 0, string? Location = null,
        bool? AllDay = null, bool InviteChannel = false);

    /// <param name="Proposal">Another time (T-1007), with a tentative answer or a decline.</param>
    public sealed record ResponseBody(MeetingResponse Response, string? Note = null, DateTimeOffset? OccurrenceStart = null, ProposedTime? Proposal = null);

    /// <param name="StartAt">The proposed start as the organiser saw it.</param>
    public sealed record AcceptProposalBody(Guid? UserId, DateTimeOffset StartAt, string? Email = null);

    [HttpPost]
    public async Task<ApiResponse<CreatedMeetingDto>> Create(MeetingBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CreateMeeting(body.Title ?? "", body.DescriptionHtml, body.StartAt, body.EndAt, body.TimeZone ?? "",
            body.Recurrence, body.Invitees ?? [], body.TeamId, body.ChannelId, body.TemplateId, body.LabelId,
            body.Instant, body.AgendaHtml, body.Location, body.AllDay ?? false, body.InviteChannel), ct));

    /// <summary>My meetings that overlap [from, to) (at most 62 days).</summary>
    [HttpGet]
    public async Task<ApiResponse<IReadOnlyList<MeetingDto>>> List([FromQuery] DateTimeOffset from, [FromQuery] DateTimeOffset to, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetMyMeetings(from, to), ct));

    public sealed record ShowAsBody(MeetingShowAs ShowAs);

    /// <param name="Minutes">Before the start; -1 never, null as my settings say.</param>
    public sealed record ReminderBody(int? Minutes);

    /// <summary>When I am reminded of a meeting (T-1005).</summary>
    [HttpPut("{meetingId:guid}/reminder")]
    public async Task<ApiResponse<MeetingDto>> Reminder(Guid meetingId, ReminderBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetMeetingReminder(meetingId, body.Minutes), ct));

    /// <summary>My own "Show as" for this meeting (T-349).</summary>
    [HttpPut("{meetingId:guid}/show-as")]
    public async Task<ApiResponse<MeetingDto>> ShowAs(Guid meetingId, ShowAsBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetMeetingShowAs(meetingId, body.ShowAs), ct));

    public sealed record CategoriesBody(IReadOnlyList<string> Categories);

    /// <summary>My own colour categories for this meeting (T-727).</summary>
    [HttpPut("{meetingId:guid}/categories")]
    public async Task<ApiResponse<MeetingDto>> Categories(Guid meetingId, CategoriesBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetMeetingCategories(meetingId, body.Categories ?? []), ct));

    public sealed record AvailabilityBody(IReadOnlyList<Guid> UserIds, DateTimeOffset From, DateTimeOffset To, Guid? Except = null);

    /// <summary>When the people to invite are busy or tentative (T-347, the scheduler of a new meeting): times only.</summary>
    [HttpPost("availability")]
    public async Task<ApiResponse<IReadOnlyList<PersonAvailabilityDto>>> Availability(AvailabilityBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetAvailability(body.UserIds ?? [], body.From, body.To, body.Except), ct));

    /// <summary>My past meetings with their recaps, newest first (T-346).</summary>
    [HttpGet("recaps")]
    public async Task<ApiResponse<IReadOnlyList<MeetingRecapItemDto>>> Recaps([FromQuery] string? q, [FromQuery] bool attended = false,
        [FromQuery] bool recorded = false, [FromQuery] DateTimeOffset? before = null, [FromQuery] int limit = 30, [FromQuery] bool missed = false,
        [FromQuery] bool followed = false, CancellationToken ct = default) =>
        ApiResponse.Ok(await mediator.Send(new GetMyMeetingRecaps(q, attended, recorded, before, limit, missed, followed), ct));

    public sealed record JoinBody(string? Passcode, string? LinkSecret = null);

    /// <summary>A meeting by its join code (T-147): what it is and whether a passcode is needed.</summary>
    /// <summary>At home: meetings of other organisations the caller is invited to (T-239), joined through those organisations.</summary>
    [HttpGet("/api/v1/external-meetings")]
    public async Task<ApiResponse<IReadOnlyList<ExternalMeetingDto>>> External(CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetExternalMeetings(), ct));

    [HttpGet("by-code/{code}")]
    public async Task<ApiResponse<MeetingLobbyDto>> ByCode(string code, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetMeetingByCode(code), ct));

    /// <summary>Whether this ID and passcode let me in (T-999), without joining; a wrong ID and a wrong passcode answer alike.</summary>
    [HttpPost("by-code/{code}/check")]
    public async Task<ApiResponse<bool>> CheckCode(string code, JoinBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CheckMeetingCode(code, body.Passcode), ct));

    [HttpPost("by-code/{code}/join")]
    public async Task<ApiResponse<MeetingDto>> Join(string code, JoinBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new JoinMeetingByCode(code, body.Passcode, body.LinkSecret), ct));

    /// <summary>How to share the meeting (T-1000): its ID and link; the link's secret for those who may share it, the passcode for its organisers.</summary>
    [HttpGet("{meetingId:guid}/join-info")]
    public async Task<ApiResponse<MeetingJoinInfoDto>> JoinInfo(Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetMeetingJoinInfo(meetingId), ct));

    /// <summary>A new ID, passcode and link (T-1000), for its organisers: the old ones stop working and everyone invited is sent the new.</summary>
    [HttpPost("{meetingId:guid}/join-info/renew")]
    public async Task<ApiResponse<MeetingJoinInfoDto>> RenewJoinInfo(Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new RenewMeetingJoinInfo(meetingId), ct));

    /// <summary>A channel meeting into my own calendar (T-548).</summary>
    [HttpPost("{meetingId:guid}/add-to-calendar")]
    public async Task<ApiResponse<MeetingDto>> AddToCalendar(Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AddChannelMeetingToCalendar(meetingId), ct));

    [HttpGet("{meetingId:guid}")]
    public async Task<ApiResponse<MeetingDto>> Get(Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetMeeting(meetingId), ct));

    [HttpPut("{meetingId:guid}")]
    public async Task<ApiResponse<MeetingDto>> Update(Guid meetingId, MeetingBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new UpdateMeeting(meetingId, body.Title ?? "", body.DescriptionHtml, body.StartAt, body.EndAt,
            body.TimeZone ?? "", body.Recurrence, body.Invitees ?? [], body.AgendaHtml, body.AgendaVersion, body.Location, body.AllDay), ct));

    /// <summary>"Delete recap content" (T-340): the meeting's recordings and notes, for its organisers; how many parts were deleted.</summary>
    [HttpDelete("{meetingId:guid}/recap")]
    public async Task<ApiResponse<int>> DeleteRecap(Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new DeleteMeetingRecap(meetingId), ct));

    /// <summary>After the meeting (T-177): each time it met, its chat, notes, Q&amp;A and polls; attendance for those who run it.</summary>
    [HttpGet("{meetingId:guid}/recap")]
    public async Task<ApiResponse<MeetingRecapDto>> Recap(Guid meetingId, [FromQuery] int rooms = GetMeetingRecap.DefaultRooms, CancellationToken ct = default) =>
        ApiResponse.Ok(await mediator.Send(new GetMeetingRecap(meetingId, rooms), ct));

    /// <summary>"Share" the recap (T-881): the people get the recap and are told; how many were new.</summary>
    [HttpPost("{meetingId:guid}/recap/shares")]
    public async Task<ApiResponse<int>> ShareRecap(Guid meetingId, [FromBody] ShareRecapBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new ShareMeetingRecap(meetingId, body.UserIds ?? []), ct));

    /// <summary>Who the recap is shared with (T-921), for its organisers.</summary>
    [HttpGet("{meetingId:guid}/recap/shares")]
    public async Task<ApiResponse<IReadOnlyList<RecapShareDto>>> RecapShares(Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetRecapShares(meetingId), ct));

    /// <summary>Stops sharing the recap with one person (T-921).</summary>
    [HttpDelete("{meetingId:guid}/recap/shares/{userId:guid}")]
    public async Task<ApiResponse<IReadOnlyList<RecapShareDto>>> StopSharingRecap(Guid meetingId, Guid userId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new StopSharingRecap(meetingId, userId), ct));

    /// <summary>Stops sharing the recap with everyone (T-921).</summary>
    [HttpDelete("{meetingId:guid}/recap/shares")]
    public async Task<ApiResponse<IReadOnlyList<RecapShareDto>>> StopSharingRecapWithAll(Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new StopSharingRecap(meetingId, null), ct));

    /// <summary>"Request access" to a recap (T-882): its organisers are told.</summary>
    [HttpPost("{meetingId:guid}/recap/access-requests")]
    public async Task<ApiResponse<bool>> RequestRecapAccess(Guid meetingId, CancellationToken ct)
    {
        await mediator.Send(new RequestRecapAccess(meetingId), ct);
        return ApiResponse.Ok(true);
    }

    /// <summary>Who asked for the recap (T-882), for its organisers.</summary>
    [HttpGet("{meetingId:guid}/recap/access-requests")]
    public async Task<ApiResponse<IReadOnlyList<RecapAccessRequestDto>>> RecapAccessRequests(Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetRecapAccessRequests(meetingId), ct));

    /// <summary>Answer a request for the recap (T-882): approve shares it.</summary>
    [HttpPost("{meetingId:guid}/recap/access-requests/{userId:guid}")]
    public async Task<ApiResponse<bool>> AnswerRecapAccess(Guid meetingId, Guid userId, [FromBody] AnswerRecapAccessBody body, CancellationToken ct)
    {
        await mediator.Send(new AnswerRecapAccess(meetingId, userId, body.Approve), ct);
        return ApiResponse.Ok(true);
    }

    /// <summary>The meeting's notes (T-173): its people read and write them together, kept after the meeting.</summary>
    [HttpGet("{meetingId:guid}/notes")]
    public async Task<ApiResponse<MeetingNoteDto>> Notes(Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetMeetingNote(meetingId), ct));

    public sealed record NoteBody(string Html, int BaseVersion);

    [HttpPut("{meetingId:guid}/notes")]
    public async Task<ApiResponse<MeetingNoteDto>> SaveNotes(Guid meetingId, NoteBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SaveMeetingNote(meetingId, body.Html, body.BaseVersion), ct));

    /// <summary>Who can be mentioned in the notes: the people who can open them (T-982).</summary>
    [HttpGet("{meetingId:guid}/notes/people")]
    public async Task<ApiResponse<IReadOnlyList<MeetingNotePersonDto>>> NotePeople(Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetMeetingNotePeople(meetingId), ct));

    public sealed record NoteItemBody(bool Checked);

    /// <summary>Ticks or clears one checklist item of the notes as they are now (T-982).</summary>
    [HttpPut("{meetingId:guid}/notes/items/{itemId:guid}")]
    public async Task<ApiResponse<MeetingNoteDto>> CheckNoteItem(Guid meetingId, Guid itemId, NoteItemBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CheckMeetingNoteItem(meetingId, itemId, body.Checked), ct));

    /// <summary>Breakout rooms (T-168–T-170): all of them for those who run the meeting, my own room for everyone else.</summary>
    [HttpGet("{meetingId:guid}/breakouts")]
    public async Task<ApiResponse<BreakoutStateDto>> Breakouts(Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetBreakouts(meetingId), ct));

    public sealed record BreakoutManagersBody(IReadOnlyList<Guid>? UserIds);

    /// <summary>Breakout room managers (T-714): presenters the organisers appoint.</summary>
    [HttpPut("{meetingId:guid}/breakouts/managers")]
    public async Task<ApiResponse<BreakoutStateDto>> BreakoutManagers(Guid meetingId, BreakoutManagersBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetBreakoutManagers(meetingId, body.UserIds ?? []), ct));

    /// <summary>Takes control of the breakout rooms (T-714): one manager at a time.</summary>
    [HttpPost("{meetingId:guid}/breakouts/control")]
    public async Task<ApiResponse<BreakoutStateDto>> TakeBreakoutControl(Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new TakeBreakoutControl(meetingId), ct));

    public sealed record BreakoutSettingsBody(bool AutoMove);

    /// <summary>"Automatically move people to rooms" (T-713).</summary>
    [HttpPut("{meetingId:guid}/breakouts/settings")]
    public async Task<ApiResponse<BreakoutStateDto>> BreakoutSettings(Guid meetingId, BreakoutSettingsBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetBreakoutAutoMove(meetingId, body.AutoMove), ct));

    /// <summary>One more breakout room (T-712).</summary>
    [HttpPost("{meetingId:guid}/breakouts/rooms")]
    public async Task<ApiResponse<BreakoutStateDto>> AddBreakout(Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AddBreakout(meetingId), ct));

    /// <summary>Deletes a closed breakout room (T-712).</summary>
    [HttpDelete("{meetingId:guid}/breakouts/rooms/{roomId:guid}")]
    public async Task<ApiResponse<BreakoutStateDto>> DeleteBreakout(Guid meetingId, Guid roomId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new DeleteBreakout(meetingId, roomId), ct));

    public sealed record CreateBreakoutsBody(int Count, bool Automatic, bool SelfSelect = false);

    [HttpPost("{meetingId:guid}/breakouts")]
    public async Task<ApiResponse<BreakoutStateDto>> CreateBreakouts(Guid meetingId, CreateBreakoutsBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CreateBreakouts(meetingId, body.Count, body.Automatic, body.SelfSelect), ct));

    public sealed record AssignBody(Guid UserId, Guid? RoomId);

    [HttpPut("{meetingId:guid}/breakouts/assignments")]
    public async Task<ApiResponse<BreakoutStateDto>> Assign(Guid meetingId, AssignBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AssignBreakout(meetingId, body.UserId, body.RoomId), ct));

    public sealed record ShuffleBody(bool UnassignedOnly);

    /// <summary>Spreads people over the rooms at random: everyone, or those in no room yet (T-1022).</summary>
    [HttpPost("{meetingId:guid}/breakouts/shuffle")]
    public async Task<ApiResponse<BreakoutStateDto>> ShuffleBreakouts(Guid meetingId, ShuffleBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new ShuffleBreakouts(meetingId, body.UnassignedOnly), ct));

    public sealed record ImportBreakoutsBody(string Csv);

    /// <summary>Rooms and who goes where, from the text of a CSV file with room names and email addresses (T-1022).</summary>
    [HttpPost("{meetingId:guid}/breakouts/import")]
    public async Task<ApiResponse<BreakoutImportDto>> ImportBreakouts(Guid meetingId, ImportBreakoutsBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new ImportBreakouts(meetingId, body.Csv), ct));

    public sealed record ChooseRoomBody(Guid? RoomId);

    /// <summary>Joins or switches to an open room by oneself, or goes back to the main meeting (no room), when people choose (T-168).</summary>
    [HttpPut("{meetingId:guid}/breakouts/mine")]
    public async Task<ApiResponse<BreakoutStateDto>> ChooseBreakout(Guid meetingId, ChooseRoomBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new ChooseBreakout(meetingId, body.RoomId), ct));

    public sealed record OpenBody(int? Minutes);

    [HttpPost("{meetingId:guid}/breakouts/open")]
    public async Task<ApiResponse<BreakoutStateDto>> OpenBreakouts(Guid meetingId, OpenBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new OpenBreakouts(meetingId, body.Minutes), ct));

    [HttpPost("{meetingId:guid}/breakouts/close")]
    public async Task<ApiResponse<BreakoutStateDto>> CloseBreakouts(Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CloseBreakouts(meetingId), ct));

    public sealed record RenameRoomBody(string Name);

    /// <summary>Names a breakout room (T-168).</summary>
    [HttpPut("{meetingId:guid}/breakouts/rooms/{roomId:guid}/name")]
    public async Task<ApiResponse<BreakoutStateDto>> RenameBreakout(Guid meetingId, Guid roomId, RenameRoomBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new RenameBreakout(meetingId, roomId, body.Name), ct));

    public sealed record AnnounceBody(string Text);

    [HttpPost("{meetingId:guid}/breakouts/announce")]
    public async Task<ApiResponse<BreakoutStateDto>> Announce(Guid meetingId, AnnounceBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AnnounceToBreakouts(meetingId, body.Text), ct));

    public sealed record OccurrenceBody(DateTimeOffset StartAt, DateTimeOffset EndAt, string? Title = null, string? DescriptionHtml = null, string? Location = null,
        IReadOnlyList<MeetingInviteeInput>? Invitees = null, IReadOnlyList<MeetingInviteeInput>? Removed = null);

    /// <summary>Change one occurrence of a recurring meeting (T-141, T-960): its time, and its own title, details and place when given; <c>occurrence</c> is when the rule puts it (ISO 8601).</summary>
    [HttpPut("{meetingId:guid}/occurrences")]
    public async Task<ApiResponse<MeetingDto>> ChangeOccurrence(Guid meetingId, [FromQuery] DateTimeOffset occurrence, OccurrenceBody body,
        CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new ChangeOccurrence(meetingId, occurrence, body.StartAt, body.EndAt, body.Title, body.DescriptionHtml, body.Location, body.Invitees, body.Removed), ct));

    /// <summary>Cancel one occurrence of a recurring meeting (T-141).</summary>
    [HttpPost("{meetingId:guid}/occurrences/cancel")]
    public async Task<ApiResponse<MeetingDto>> CancelOccurrence(Guid meetingId, [FromQuery] DateTimeOffset occurrence, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CancelOccurrence(meetingId, occurrence), ct));

    /// <summary>A series from one of its occurrences on (T-1009): what changing "this and all following" starts from.</summary>
    [HttpGet("{meetingId:guid}/following")]
    public async Task<ApiResponse<MeetingDto>> Following(Guid meetingId, [FromQuery] DateTimeOffset occurrence, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetFollowing(meetingId, occurrence), ct));

    /// <summary>Change an occurrence and all after it (T-1009): they become a series of their own, which is returned; those before stay as they were.</summary>
    [HttpPut("{meetingId:guid}/following")]
    public async Task<ApiResponse<MeetingDto>> ChangeFollowing(Guid meetingId, [FromQuery] DateTimeOffset occurrence, MeetingBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new ChangeFollowing(meetingId, occurrence, new UpdateMeeting(meetingId, body.Title ?? "", body.DescriptionHtml, body.StartAt,
            body.EndAt, body.TimeZone ?? "", body.Recurrence, body.Invitees ?? [], Location: body.Location, AllDay: body.AllDay)), ct));

    /// <summary>Cancel an occurrence and all after it (T-1009): the series ends before it.</summary>
    [HttpPost("{meetingId:guid}/following/cancel")]
    public async Task<ApiResponse<MeetingDto>> CancelFollowing(Guid meetingId, [FromQuery] DateTimeOffset occurrence, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CancelFollowing(meetingId, occurrence), ct));

    /// <summary>The meeting's Q&amp;A (T-172): published questions, plus my own waiting ones (all of them for the organiser).</summary>
    [HttpGet("{meetingId:guid}/questions")]
    public async Task<ApiResponse<IReadOnlyList<MeetingQuestionDto>>> Questions(Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetMeetingQuestions(meetingId), ct));

    /// <summary>T-172: the questions and answers as CSV, for organizers and co-organizers.</summary>
    [HttpGet("{meetingId:guid}/questions/export")]
    public async Task<IActionResult> ExportQuestions(Guid meetingId, CancellationToken ct) =>
        File(System.Text.Encoding.UTF8.GetBytes(await mediator.Send(new ExportMeetingQuestions(meetingId), ct)), "text/csv; charset=utf-8", "questions.csv");

    public sealed record AskBody(string Text, bool Anonymous = false);

    [HttpPost("{meetingId:guid}/questions")]
    public async Task<ApiResponse<MeetingQuestionDto>> Ask(Guid meetingId, AskBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AskMeetingQuestion(meetingId, body.Text, body.Anonymous), ct));

    public sealed record VoteBody(bool On);

    [HttpPut("questions/{questionId:guid}/vote")]
    public async Task<ApiResponse<MeetingQuestionDto>> Vote(Guid questionId, VoteBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new VoteMeetingQuestion(questionId, body.On), ct));

    public sealed record ReactBody(string Emoji, bool On);

    /// <summary>Add or take back an emoji on a question (T-873).</summary>
    [HttpPut("questions/{questionId:guid}/reaction")]
    public async Task<ApiResponse<MeetingQuestionDto>> React(Guid questionId, ReactBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new ReactMeetingQuestion(questionId, body.Emoji, body.On), ct));

    public sealed record ReplyBody(string Text, bool AsOrganizer = false, bool Anonymous = false);

    /// <summary>A written answer under a published question (T-172).</summary>
    [HttpPost("questions/{questionId:guid}/replies")]
    public async Task<ApiResponse<MeetingQuestionDto>> Reply(Guid questionId, ReplyBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new ReplyMeetingQuestion(questionId, body.Text, body.AsOrganizer, body.Anonymous), ct));

    /// <summary>Every question in the feed goes to the archive (T-1021).</summary>
    [HttpPost("{meetingId:guid}/questions/archive")]
    public async Task<ApiResponse<IReadOnlyList<MeetingQuestionDto>>> ArchiveQuestions(Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new ArchiveMeetingQuestions(meetingId), ct));

    public sealed record ModerateBody(QuestionAction Action);

    [HttpPost("questions/{questionId:guid}/moderate")]
    public async Task<ApiResponse<MeetingQuestionDto>> Moderate(Guid questionId, ModerateBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new ModerateMeetingQuestion(questionId, body.Action), ct));

    /// <summary>The meeting's rooms (each time it met), to pick an attendance report (T-176): the organiser's.</summary>
    [HttpGet("{meetingId:guid}/rooms")]
    public async Task<ApiResponse<IReadOnlyList<BlueChat.Application.Features.Calls.MeetingRoomDto>>> Rooms(Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new BlueChat.Application.Features.Calls.GetMeetingRooms(meetingId), ct));

    /// <summary>Meeting options (T-148): anyone who sees the meeting reads them; the organiser changes them.</summary>
    /// <summary>An event's theming (T-337): banner, logo and theme colour of a webinar or town hall.</summary>
    [HttpGet("{meetingId:guid}/theming")]
    public async Task<ApiResponse<BlueChat.Application.Features.Meetings.EventThemingDto>> Theming(Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new BlueChat.Application.Features.Meetings.GetEventTheming(meetingId), ct));

    [HttpPut("{meetingId:guid}/theming")]
    public async Task<ApiResponse<BlueChat.Application.Features.Meetings.EventThemingDto>> SetTheming(Guid meetingId, ThemingBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new BlueChat.Application.Features.Meetings.SetEventTheming(meetingId, body.BannerFileId, body.LogoFileId, body.ThemeColor), ct));

    public sealed record ThemingBody(Guid? BannerFileId, Guid? LogoFileId, string? ThemeColor);

    [HttpGet("{meetingId:guid}/options")]
    public async Task<ApiResponse<MeetingOptionsDto>> Options(Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetMeetingOptions(meetingId), ct));

    /// <summary>"Provide CART captions" > "Copy link" (T-793): the captioner's link, for the meeting's organisers; null while it is off.</summary>
    [HttpGet("{meetingId:guid}/cart-link")]
    public async Task<ApiResponse<string?>> CartLink(Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetCartLink(meetingId), ct));

    [HttpPut("{meetingId:guid}/options")]
    public async Task<ApiResponse<MeetingOptionsDto>> SetOptions(Guid meetingId, MeetingOptionsDto body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new UpdateMeetingOptions(meetingId, body), ct));

    [HttpPost("{meetingId:guid}/cancel")]
    public async Task<ApiResponse<MeetingDto>> Cancel(Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CancelMeeting(meetingId), ct));

    /// <summary>Forwards a meeting I was invited to (T-458): the people come as optional invitees, the organiser is told.</summary>
    [HttpPost("{meetingId:guid}/forward")]
    public async Task<ApiResponse<MeetingDto>> Forward(Guid meetingId, [FromBody] ForwardMeetingRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new ForwardMeeting(meetingId, request.UserIds ?? [], request.Note, request.OccurrenceStart), ct));

    /// <summary>Takes a cancelled meeting off my own calendar (T-456).</summary>
    [HttpPost("{meetingId:guid}/remove-from-calendar")]
    public async Task<ApiResponse<bool>> RemoveFromCalendar(Guid meetingId, CancellationToken ct)
    {
        await mediator.Send(new RemoveMeetingFromCalendar(meetingId), ct);
        return ApiResponse.Ok(true);
    }

    [HttpPost("{meetingId:guid}/response")]
    public async Task<ApiResponse<MeetingDto>> Respond(Guid meetingId, ResponseBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new RespondToMeeting(meetingId, body.Response, body.Note, body.OccurrenceStart, Proposal: body.Proposal), ct));

    /// <summary>The organiser moves the meeting to the time an invitee proposed (T-1007).</summary>
    [HttpPost("{meetingId:guid}/proposal/accept")]
    public async Task<ApiResponse<MeetingDto>> AcceptProposal(Guid meetingId, AcceptProposalBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AcceptProposedTime(meetingId, body.UserId, body.Email, body.StartAt), ct));
}

public sealed record ForwardMeetingRequest(IReadOnlyList<Guid>? UserIds, string? Note, DateTimeOffset? OccurrenceStart = null);

public sealed record ShareRecapBody(IReadOnlyList<Guid>? UserIds);

public sealed record AnswerRecapAccessBody(bool Approve);
