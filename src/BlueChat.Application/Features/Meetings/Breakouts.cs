using System.Text.Json;
using BlueChat.Application.Features.Calls;
using BlueChat.Domain;
using BlueChat.Infrastructure.Calls;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Realtime;
using BlueChat.Media;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Meetings;

public sealed record BreakoutPersonDto(Guid UserId, string DisplayName);

public sealed record BreakoutRoomDto(Guid Id, int Number, string Name, Guid ConversationId, bool Open, DateTimeOffset? ClosesAt,
    IReadOnlyList<BreakoutPersonDto> People);

/// <summary>
/// A meeting's breakout rooms as one of its people sees them (T-168–T-170): those who run the meeting see every room and
/// who is in it; everyone else sees only the room they are in. <see cref="MainConversationId"/> is where to come back.
/// </summary>
/// With <see cref="SelfSelect"/>, everyone sees the open rooms too, to choose one.
/// <param name="Allowed">Whether rooms may be created: the organiser's meeting policy (T-615).</param>
/// <param name="AutoMove">People go into their room when it opens and back when it closes (T-713); off, they are asked.</param>
/// <param name="Manages">I run the rooms: an organiser or a breakout room manager (T-714).</param>
/// <param name="InControl">I am the one in control of the rooms now (T-714).</param>
/// <param name="Controller">Who took control, when someone did (T-714).</param>
/// <param name="Managers">The breakout room managers (T-714).</param>
public sealed record BreakoutStateDto(Guid MeetingId, Guid MainConversationId, IReadOnlyList<BreakoutRoomDto> Rooms, Guid? MyRoomId, bool SelfSelect = false,
    bool Allowed = true, bool AutoMove = true, bool Manages = false, bool InControl = false, BreakoutPersonDto? Controller = null,
    IReadOnlyList<BreakoutPersonDto>? Managers = null,
    // For the organisers: the invited people who are presenters, whom they may make managers before the meeting too (T-976).
    IReadOnlyList<BreakoutPersonDto>? Presenters = null);

public sealed record GetBreakouts(Guid MeetingId) : IRequest<BreakoutStateDto>;

/// <summary>Creates the rooms (replacing closed ones); automatic: the people in the meeting's room now, spread evenly.
/// <c>SelfSelect</c>: people choose their room (T-168).</summary>
public sealed record CreateBreakouts(Guid MeetingId, int Count, bool Automatic, bool SelfSelect = false) : IRequest<BreakoutStateDto>;

/// <summary>
/// Joins or switches to an open room by oneself (T-168). Microsoft Support "Join a breakout room in Microsoft Teams" (read
/// 2026-12-06): "If you can self-select a room, you'll be able to view the list of open rooms and join from there. You'll also be
/// able to switch between open rooms while breakout rooms are in session"; the previous room's chat history stays readable but
/// takes no new messages. Without a room, back to the main meeting.
/// </summary>
public sealed record ChooseBreakout(Guid MeetingId, Guid? RoomId) : IRequest<BreakoutStateDto>;

/// <summary>Puts someone in a room, moves them, or takes them out (no room).</summary>
public sealed record AssignBreakout(Guid MeetingId, Guid UserId, Guid? RoomId) : IRequest<BreakoutStateDto>;

/// <summary>Opens every room; with minutes, they close by themselves then (T-169).</summary>
public sealed record OpenBreakouts(Guid MeetingId, int? Minutes) : IRequest<BreakoutStateDto>;

public sealed record CloseBreakouts(Guid MeetingId) : IRequest<BreakoutStateDto>;

/// <summary>A message to every room (T-169): in each room's chat, and shown at once to the people in them.</summary>
public sealed record AnnounceToBreakouts(Guid MeetingId, string Text) : IRequest<BreakoutStateDto>;

/// <summary>One more room (T-712; Microsoft Support "Manage breakout rooms in Microsoft Teams", read 2026-12-16: "To add another breakout
/// room during the meeting, … select Add room."): closed until opened, numbered after the last, self-selected like the others.</summary>
public sealed record AddBreakout(Guid MeetingId) : IRequest<BreakoutStateDto>;

/// <summary>Deletes one room (T-712: "Hover over a room and select More options > Delete"; "To delete a breakout room, the room must be closed
/// first."): those assigned to it are assigned nowhere; its chat stays readable to those who were in it.</summary>
public sealed record DeleteBreakout(Guid MeetingId, Guid RoomId) : IRequest<BreakoutStateDto>;

/// <summary>Names a room (T-168): its chat and its own meeting take the name too.</summary>
public sealed record RenameBreakout(Guid MeetingId, Guid RoomId, string Name) : IRequest<BreakoutStateDto>;

public sealed class RenameBreakoutValidator : AbstractValidator<RenameBreakout>
{
    public RenameBreakoutValidator() => RuleFor(r => r.Name).NotEmpty().MaximumLength(100).Must(name => name.Trim().Length > 0);
}

public sealed class CreateBreakoutsValidator : AbstractValidator<CreateBreakouts>
{
    public CreateBreakoutsValidator() => RuleFor(r => r.Count).InclusiveBetween(1, Breakouts.MaxRooms);
}

public sealed class OpenBreakoutsValidator : AbstractValidator<OpenBreakouts>
{
    public OpenBreakoutsValidator() => RuleFor(r => r.Minutes).InclusiveBetween(1, 240).When(r => r.Minutes is not null);
}

public sealed class AnnounceToBreakoutsValidator : AbstractValidator<AnnounceToBreakouts>
{
    public AnnounceToBreakoutsValidator() => RuleFor(r => r.Text).NotEmpty().MaximumLength(1000);
}

/// <summary>
/// Breakout rooms: each room is a meeting of its own (<see cref="MeetingType.Breakout"/>) with its own chat, so its call
/// works as any meeting room (tickets, roles, moderation, chat). Its chat's members are the people assigned to it and those
/// who run the parent meeting, which is what lets them in and nobody else.
/// </summary>
public sealed class Breakouts(BlueChatDbContext db, ICurrentUser currentUser, MeetingAccess access, IUserEventPublisher events, MediaNodes nodes,
    CallEndings endings, TimeProvider clock, BlueChat.Infrastructure.Policies.IPolicyResolver policies)
{
    /// <summary>The organiser's meeting policy allows breakout rooms (T-615).</summary>
    public async Task<bool> AllowedAsync(Meeting meeting, CancellationToken ct) => (await policies.MeetingAsync(meeting.OrganizerId, ct)).AllowBreakoutRooms;

    /// <summary>"Meeting · room", within the chat title's 200 characters (the meeting's title is cut, the room name kept; BUG-086).</summary>
    public static string RoomTitle(string meetingTitle, string room)
    {
        var suffix = " · " + room;
        var room200 = suffix.Length >= 200 ? suffix[..200] : suffix;
        var keep = Math.Max(0, 200 - room200.Length);
        return (meetingTitle.Length > keep ? meetingTitle[..keep] : meetingTitle) + room200;
    }

    /// <summary>Microsoft Support "What's new in Microsoft Teams", August-September 2026 (read 2026-12-13): "Breakout rooms in Teams
    /// meetings and events now support up to 1,000 participants across 100 rooms" (the older how-to page still says 50; D117).</summary>
    public const int MaxRooms = 100;

    /// <summary>A meeting with breakout rooms holds at most this many people (Learn "Limits and specifications for Microsoft Teams",
    /// Meetings and calls, read 2026-12-13: "creating breakout rooms in a meeting or event automatically limits the number of attendees
    /// to 1,000"; T-331, docs/00 D117).</summary>
    public const int MaxMeetingSize = 1000;

    /// <summary>Refuses where a meeting may have no breakout rooms.</summary>
    public async Task RequireAllowedAsync(Meeting meeting, CancellationToken ct)
    {
        if (meeting.Type == MeetingType.Breakout)
        {
            throw AppException.BadRequest("breakout_in_breakout");
        }

        // "Breakout rooms" are not available in an end-to-end encrypted meeting (T-791).
        if (MeetingOptionsDto.Read(meeting.Options).EndToEndEncryption)
        {
            throw AppException.Forbidden("call_end_to_end");
        }

        // Not where the organiser's meeting policy turns them off (T-615).
        if (!await AllowedAsync(meeting, ct))
        {
            throw AppException.Forbidden("breakouts_disabled");
        }

        // Not in a town hall (an event for large audiences), nor in a meeting already above the size rooms allow (T-331).
        if (meeting.Type == MeetingType.TownHall)
        {
            throw AppException.BadRequest("breakout_in_town_hall");
        }

        if (await db.Calls.Where(c => c.ConversationId == meeting.ConversationId && c.State != CallState.Ended)
                .SelectMany(c => db.CallParticipants.Where(p => p.CallId == c.Id && p.Response == CallResponse.Joined)).CountAsync(ct) > MaxMeetingSize)
        {
            throw AppException.BadRequest("breakout_meeting_too_large");
        }
    }

    /// <summary>Who may be placed in rooms, in the order they came: the people in the meeting's room now; before the meeting (T-715: rooms made
    /// from the calendar), its invitees, the people of its chat. Not those who run the rooms.</summary>
    public async Task<IReadOnlyList<Guid>> PresentAsync(Meeting meeting, CancellationToken ct)
    {
        var call = await db.Calls.AsNoTracking().FirstOrDefaultAsync(c => c.ConversationId == meeting.ConversationId && c.State != CallState.Ended, ct);
        var present = call is not null
            ? await db.CallParticipants.AsNoTracking().Where(p => p.CallId == call.Id && p.Response == CallResponse.Joined).OrderBy(p => p.JoinedAt)
                .Select(p => p.UserId).ToListAsync(ct)
            : await db.ConversationMembers.AsNoTracking().Where(m => m.ConversationId == meeting.ConversationId && m.LeftAt == null)
                .OrderBy(m => m.JoinedAt).ThenBy(m => m.UserId).Select(m => m.UserId).ToListAsync(ct);
        return present.Where(id => !Manages(meeting, id)).ToList();
    }

    /// <summary>Puts several people in rooms at once (T-1022), out of the ones they were in.</summary>
    public async Task PlaceAsync(Meeting meeting, IReadOnlyDictionary<Guid, BreakoutRoom> placed, CancellationToken ct)
    {
        var people = placed.Keys.ToList();
        var before = await db.BreakoutAssignments.AsNoTracking().Where(a => a.MeetingId == meeting.Id && people.Contains(a.UserId)).ToListAsync(ct);
        var moved = placed.Where(p => before.All(a => a.UserId != p.Key || a.RoomId != p.Value.Id)).ToList();
        var movers = moved.Select(p => p.Key).ToList();
        var now = clock.GetUtcNow();
        await db.BreakoutAssignments.Where(a => a.MeetingId == meeting.Id && movers.Contains(a.UserId)).ExecuteUpdateAsync(a => a.SetProperty(x => x.DeletedAt, now), ct);
        foreach (var (userId, room) in moved)
        {
            db.BreakoutAssignments.Add(new BreakoutAssignment { MeetingId = meeting.Id, RoomId = room.Id, UserId = userId });
        }

        await db.SaveChangesAsync(ct);
        foreach (var room in await db.BreakoutRooms.Where(r => r.MeetingId == meeting.Id).ToListAsync(ct))
        {
            await SyncMembersAsync(meeting, room, ct);
        }

        await db.SaveChangesAsync(ct);
        await PublishAsync(meeting, null, ct);
    }

    /// <summary>A new, closed room numbered <paramref name="number"/>: its own chat and meeting (T-168, T-712).</summary>
    public BreakoutRoom NewRoom(Meeting meeting, int number, bool selfSelect, DateTimeOffset now, string? name = null)
    {
        name ??= number.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var title = RoomTitle(meeting.Title, name);
        var chat = new Conversation { Type = ConversationType.Meeting, Title = title };
        db.Conversations.Add(chat);
        var child = new Meeting
        {
            OrganizerId = meeting.OrganizerId, Title = title, StartAt = now, EndAt = meeting.EndAt > now ? meeting.EndAt : now.AddHours(1),
            TimeZone = meeting.TimeZone, Type = MeetingType.Breakout, ConversationId = chat.Id, JoinCode = MeetingRules.NewJoinCode(),
            PasscodeHash = MeetingRules.HashPasscode(MeetingRules.NewPasscode()), IcsUid = $"{Guid.CreateVersion7():N}@bluechat",
            // Only the room's chat members get in at all, so inside it everyone goes straight in and presents.
            Options = JsonSerializer.Serialize(MeetingOptionsDto.Read(meeting.Options) with
            {
                LobbyBypass = LobbyBypass.Organization, Presenters = Presenters.Everyone, PresenterIds = [], Locked = false,
            }, MeetingOptionsDto.Json),
        };
        db.Meetings.Add(child);
        var room = new BreakoutRoom { MeetingId = meeting.Id, RoomMeetingId = child.Id, Number = number, Name = name, SelfSelect = selfSelect };
        db.BreakoutRooms.Add(room);
        return room;
    }

    /// <summary>Runs the rooms (T-714): the organisers and the breakout room managers.</summary>
    public static bool Manages(Meeting meeting, Guid userId) => Organizers.Includes(meeting, userId) || meeting.BreakoutManagerIds.Contains(userId);

    /// <summary>In control of the rooms now (T-714): whoever took control, or the organisers while nobody has.</summary>
    public static bool InControl(Meeting meeting, Guid userId) =>
        meeting.BreakoutControllerId is { } controller ? controller == userId && Manages(meeting, userId) : Organizers.Includes(meeting, userId);

    /// <summary>The meeting, for someone who runs its rooms and is in control of them now (T-714).</summary>
    public async Task<Meeting> RequireRunAsync(Guid meetingId, CancellationToken ct)
    {
        var meeting = await access.RequireAsync(meetingId, ct);
        if (!Manages(meeting, currentUser.UserId))
        {
            throw AppException.Forbidden("meeting_organizer_only");
        }

        return InControl(meeting, currentUser.UserId) ? meeting : throw AppException.Conflict("breakouts_other_in_control");
    }

    public async Task<BreakoutStateDto> StateAsync(Meeting meeting, CancellationToken ct)
    {
        var rooms = await db.BreakoutRooms.AsNoTracking().Where(r => r.MeetingId == meeting.Id).OrderBy(r => r.Number).ToListAsync(ct);
        var assignments = await db.BreakoutAssignments.AsNoTracking().Where(a => a.MeetingId == meeting.Id).ToListAsync(ct);
        var ids = assignments.Select(a => a.UserId).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        var roomChats = await db.Meetings.AsNoTracking().Where(m => rooms.Select(r => r.RoomMeetingId).Contains(m.Id))
            .ToDictionaryAsync(m => m.Id, m => m.ConversationId, ct);
        var mine = assignments.FirstOrDefault(a => a.UserId == currentUser.UserId)?.RoomId;
        var runs = Manages(meeting, currentUser.UserId);
        // Who runs the rooms and who is in control (T-714), for those who run them.
        var managing = runs ? meeting.BreakoutManagerIds.Append(meeting.BreakoutControllerId ?? Guid.Empty).Where(id => id != Guid.Empty).Distinct().ToList() : [];
        var managerNames = managing.Count == 0 ? [] : await db.Users.AsNoTracking().Where(u => managing.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        var presenters = new List<BreakoutPersonDto>();
        if (Organizers.Includes(meeting, currentUser.UserId))
        {
            var options = MeetingOptionsDto.Read(meeting.Options);
            presenters = (await db.MeetingInvitees.AsNoTracking().Where(i => i.MeetingId == meeting.Id && i.UserId != null)
                    .Join(db.Users.AsNoTracking().Where(u => u.Status == UserStatus.Active), i => i.UserId, u => u.Id, (_, u) => new { u.Id, u.DisplayName })
                    .OrderBy(u => u.DisplayName).ToListAsync(ct))
                .Where(u => MeetingRooms.RoleOf(meeting, options, u.Id) == CallRole.Presenter).Select(u => new BreakoutPersonDto(u.Id, u.DisplayName)).ToList();
        }

        var selfSelect = rooms.Count > 0 && rooms.All(r => r.SelfSelect);
        return new BreakoutStateDto(meeting.Id, meeting.ConversationId, rooms.Where(r => runs || r.Id == mine || (selfSelect && r.Open)).Select(r => new BreakoutRoomDto(r.Id, r.Number,
            r.Name, roomChats[r.RoomMeetingId], r.Open, r.ClosesAt,
            assignments.Where(a => a.RoomId == r.Id).Select(a => new BreakoutPersonDto(a.UserId, names.GetValueOrDefault(a.UserId, ""))).ToList())).ToList(), mine,
            selfSelect, !runs || await AllowedAsync(meeting, ct), !rooms.Any(r => r.ManualMove), runs, runs && InControl(meeting, currentUser.UserId),
            runs && meeting.BreakoutControllerId is { } controller ? new BreakoutPersonDto(controller, managerNames.GetValueOrDefault(controller, "")) : null,
            runs ? meeting.BreakoutManagerIds.Select(id => new BreakoutPersonDto(id, managerNames.GetValueOrDefault(id, ""))).ToList() : [], presenters);
    }

    /// <summary>Everyone in the meeting's chat and in the rooms' chats looks again ("meeting.breakout"); with a text, it is an announcement.</summary>
    public async Task PublishAsync(Meeting meeting, string? announcement, CancellationToken ct)
    {
        var chats = await db.BreakoutRooms.AsNoTracking().Where(r => r.MeetingId == meeting.Id)
            .Join(db.Meetings.AsNoTracking(), r => r.RoomMeetingId, m => m.Id, (r, m) => m.ConversationId).ToListAsync(ct);
        chats.Add(meeting.ConversationId);
        var people = await db.ConversationMembers.AsNoTracking().Where(m => chats.Contains(m.ConversationId) && m.LeftAt == null)
            .Select(m => m.UserId).Distinct().ToListAsync(ct);
        var payload = JsonSerializer.SerializeToElement(new { meetingId = meeting.Id, announcement }, ValkeyUserEventPublisher.Json);
        var now = clock.GetUtcNow();
        await events.PublishManyAsync(people.Select(userId => new UserEvent(Guid.CreateVersion7(), meeting.TenantId, userId, "meeting.breakout", payload, now))
            .ToList(), ct);
    }

    /// <summary>Who may be in a room's chat: those it is assigned to, and those who run the meeting.</summary>
    public async Task SyncMembersAsync(Meeting meeting, BreakoutRoom room, CancellationToken ct)
    {
        var chat = await db.Meetings.Where(m => m.Id == room.RoomMeetingId).Select(m => m.ConversationId).SingleAsync(ct);
        var wanted = await db.BreakoutAssignments.Where(a => a.RoomId == room.Id).Select(a => a.UserId).ToListAsync(ct);
        wanted.Add(meeting.OrganizerId);
        wanted.AddRange(MeetingOptionsDto.Read(meeting.Options).CoOrganizerIds);
        wanted.AddRange(meeting.BreakoutManagerIds); // "Join any room" (T-714)
        var members = await db.ConversationMembers.Where(m => m.ConversationId == chat).ToListAsync(ct);
        var now = clock.GetUtcNow();
        foreach (var member in members)
        {
            member.LeftAt = wanted.Contains(member.UserId) ? null : member.LeftAt ?? now;
        }

        foreach (var userId in wanted.Distinct().Where(id => members.All(m => m.UserId != id)))
        {
            db.ConversationMembers.Add(new ConversationMember
            {
                ConversationId = chat, UserId = userId, JoinedAt = now,
                Role = userId == meeting.OrganizerId ? ConversationMemberRole.Owner : ConversationMemberRole.Member,
            });
        }
    }

    /// <summary>Closes every room of a meeting: their calls end for everyone (the node disconnects them), people go back.</summary>
    public async Task CloseAllAsync(Meeting meeting, CancellationToken ct)
    {
        var rooms = await db.BreakoutRooms.Where(r => r.MeetingId == meeting.Id && r.Open).ToListAsync(ct);
        foreach (var room in rooms)
        {
            room.Open = false;
            room.ClosesAt = null;
        }

        await db.SaveChangesAsync(ct);
        var roomChats = await db.Meetings.Where(m => rooms.Select(r => r.RoomMeetingId).Contains(m.Id)).Select(m => m.ConversationId).ToListAsync(ct);
        var calls = await db.Calls.Where(c => roomChats.Contains(c.ConversationId) && c.State != CallState.Ended).ToListAsync(ct);
        foreach (var call in calls)
        {
            await nodes.SendToCallAsync(call.NodeId, new NodeCommand(call.Id, NodeAction.End));
            await endings.EndAsync(call, CallEndings.Ended, ct);
        }

        await PublishAsync(meeting, null, ct);
    }
}

public sealed class GetBreakoutsHandler(MeetingAccess access, Breakouts breakouts) : IRequestHandler<GetBreakouts, BreakoutStateDto>
{
    public async Task<BreakoutStateDto> Handle(GetBreakouts request, CancellationToken ct) =>
        await breakouts.StateAsync(await access.RequireAsync(request.MeetingId, ct), ct);
}

public sealed class CreateBreakoutsHandler(BlueChatDbContext db, Breakouts breakouts, TimeProvider clock) : IRequestHandler<CreateBreakouts, BreakoutStateDto>
{
    public async Task<BreakoutStateDto> Handle(CreateBreakouts request, CancellationToken ct)
    {
        var meeting = await breakouts.RequireRunAsync(request.MeetingId, ct);
        await breakouts.RequireAllowedAsync(meeting, ct);
        if (await db.BreakoutRooms.AnyAsync(r => r.MeetingId == meeting.Id && r.Open, ct))
        {
            throw AppException.Conflict("breakouts_open");
        }

        // New rooms replace the old ones (rows are never hard-deleted).
        var now = clock.GetUtcNow();
        await db.BreakoutAssignments.Where(a => a.MeetingId == meeting.Id).ExecuteUpdateAsync(a => a.SetProperty(x => x.DeletedAt, now), ct);
        await db.BreakoutRooms.Where(r => r.MeetingId == meeting.Id).ExecuteUpdateAsync(r => r.SetProperty(x => x.DeletedAt, now), ct);

        var rooms = new List<BreakoutRoom>();
        for (var number = 1; number <= request.Count; number++)
        {
            rooms.Add(breakouts.NewRoom(meeting, number, request.SelfSelect, now));
        }

        // People choose for themselves: nobody is placed beforehand.
        if (request.Automatic && !request.SelfSelect)
        {
            // Except those who run it, spread evenly in the order they came.
            var present = await breakouts.PresentAsync(meeting, ct);
            var index = 0;
            foreach (var userId in present)
            {
                db.BreakoutAssignments.Add(new BreakoutAssignment { MeetingId = meeting.Id, RoomId = rooms[index++ % rooms.Count].Id, UserId = userId });
            }
        }

        await db.SaveChangesAsync(ct);
        foreach (var room in rooms)
        {
            await breakouts.SyncMembersAsync(meeting, room, ct);
        }

        await db.SaveChangesAsync(ct);
        await breakouts.PublishAsync(meeting, null, ct);
        return await breakouts.StateAsync(meeting, ct);
    }
}

public sealed class AssignBreakoutHandler(BlueChatDbContext db, Breakouts breakouts, TimeProvider clock) : IRequestHandler<AssignBreakout, BreakoutStateDto>
{
    public async Task<BreakoutStateDto> Handle(AssignBreakout request, CancellationToken ct)
    {
        var meeting = await breakouts.RequireRunAsync(request.MeetingId, ct);
        // Someone of the meeting (its chat), not someone who runs it.
        if (Breakouts.Manages(meeting, request.UserId)
            || !await db.ConversationMembers.AnyAsync(m => m.ConversationId == meeting.ConversationId && m.UserId == request.UserId && m.LeftAt == null, ct))
        {
            throw AppException.NotFound("user_not_found");
        }

        BreakoutRoom? target = null;
        if (request.RoomId is { } roomId)
        {
            target = await db.BreakoutRooms.FirstOrDefaultAsync(r => r.Id == roomId && r.MeetingId == meeting.Id, ct) ?? throw AppException.NotFound("breakout_not_found");
        }

        var current = await db.BreakoutAssignments.FirstOrDefaultAsync(a => a.MeetingId == meeting.Id && a.UserId == request.UserId, ct);
        var previousRoom = current is null ? null : await db.BreakoutRooms.FirstAsync(r => r.Id == current.RoomId, ct);
        if (current is not null && current.RoomId != target?.Id)
        {
            current.DeletedAt = clock.GetUtcNow();
        }

        if (target is not null && current?.RoomId != target.Id)
        {
            db.BreakoutAssignments.Add(new BreakoutAssignment { MeetingId = meeting.Id, RoomId = target.Id, UserId = request.UserId });
        }

        await db.SaveChangesAsync(ct);
        foreach (var room in new[] { previousRoom, target }.OfType<BreakoutRoom>().DistinctBy(r => r.Id))
        {
            await breakouts.SyncMembersAsync(meeting, room, ct);
        }

        await db.SaveChangesAsync(ct);
        await breakouts.PublishAsync(meeting, null, ct);
        return await breakouts.StateAsync(meeting, ct);
    }
}

public sealed class ChooseBreakoutHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingAccess access, Breakouts breakouts, TimeProvider clock)
    : IRequestHandler<ChooseBreakout, BreakoutStateDto>
{
    public async Task<BreakoutStateDto> Handle(ChooseBreakout request, CancellationToken ct)
    {
        var meeting = await access.RequireAsync(request.MeetingId, ct);
        var me = currentUser.UserId;
        // Those who run the meeting join any room as managers; choosing is for the people of the meeting (its chat).
        if (Breakouts.Manages(meeting, me)
            || !await db.ConversationMembers.AnyAsync(m => m.ConversationId == meeting.ConversationId && m.UserId == me && m.LeftAt == null, ct))
        {
            throw AppException.Forbidden("breakout_choose_denied");
        }

        var rooms = await db.BreakoutRooms.Where(r => r.MeetingId == meeting.Id).ToListAsync(ct);
        if (rooms.Count == 0 || !rooms.All(r => r.SelfSelect))
        {
            throw AppException.Forbidden("breakout_choose_denied");
        }

        BreakoutRoom? target = null;
        if (request.RoomId is { } roomId)
        {
            target = rooms.FirstOrDefault(r => r.Id == roomId) ?? throw AppException.NotFound("breakout_not_found");
            if (!target.Open)
            {
                throw AppException.Conflict("breakout_closed");
            }
        }

        var current = await db.BreakoutAssignments.FirstOrDefaultAsync(a => a.MeetingId == meeting.Id && a.UserId == me, ct);
        var previousRoom = current is null ? null : rooms.FirstOrDefault(r => r.Id == current.RoomId);
        if (current is not null && current.RoomId != target?.Id)
        {
            current.DeletedAt = clock.GetUtcNow();
        }

        if (target is not null && current?.RoomId != target.Id)
        {
            db.BreakoutAssignments.Add(new BreakoutAssignment { MeetingId = meeting.Id, RoomId = target.Id, UserId = me });
        }

        await db.SaveChangesAsync(ct);
        foreach (var room in new[] { previousRoom, target }.OfType<BreakoutRoom>().DistinctBy(r => r.Id))
        {
            await breakouts.SyncMembersAsync(meeting, room, ct);
        }

        await db.SaveChangesAsync(ct);
        await breakouts.PublishAsync(meeting, null, ct);
        return await breakouts.StateAsync(meeting, ct);
    }
}

public sealed class OpenBreakoutsHandler(BlueChatDbContext db, Breakouts breakouts, TimeProvider clock) : IRequestHandler<OpenBreakouts, BreakoutStateDto>
{
    public async Task<BreakoutStateDto> Handle(OpenBreakouts request, CancellationToken ct)
    {
        var meeting = await breakouts.RequireRunAsync(request.MeetingId, ct);
        var rooms = await db.BreakoutRooms.Where(r => r.MeetingId == meeting.Id).ToListAsync(ct);
        if (rooms.Count == 0)
        {
            throw AppException.NotFound("breakout_not_found");
        }

        var closesAt = request.Minutes is { } minutes ? clock.GetUtcNow().AddMinutes(minutes) : (DateTimeOffset?)null;
        foreach (var room in rooms)
        {
            room.Open = true;
            room.ClosesAt = closesAt;
        }

        await db.SaveChangesAsync(ct);
        await breakouts.PublishAsync(meeting, null, ct);
        return await breakouts.StateAsync(meeting, ct);
    }
}

public sealed class CloseBreakoutsHandler(Breakouts breakouts) : IRequestHandler<CloseBreakouts, BreakoutStateDto>
{
    public async Task<BreakoutStateDto> Handle(CloseBreakouts request, CancellationToken ct)
    {
        var meeting = await breakouts.RequireRunAsync(request.MeetingId, ct);
        await breakouts.CloseAllAsync(meeting, ct);
        return await breakouts.StateAsync(meeting, ct);
    }
}

public sealed class AnnounceToBreakoutsHandler(BlueChatDbContext db, IMessageStore store, Breakouts breakouts) : IRequestHandler<AnnounceToBreakouts, BreakoutStateDto>
{
    public async Task<BreakoutStateDto> Handle(AnnounceToBreakouts request, CancellationToken ct)
    {
        var meeting = await breakouts.RequireRunAsync(request.MeetingId, ct);
        var chats = await db.BreakoutRooms.Where(r => r.MeetingId == meeting.Id && r.Open)
            .Join(db.Meetings, r => r.RoomMeetingId, m => m.Id, (r, m) => m.ConversationId).ToListAsync(ct);
        if (chats.Count == 0)
        {
            throw AppException.Conflict("breakouts_closed");
        }

        foreach (var chat in chats)
        {
            await store.StoreAsync(new StoreMessageRequest(chat, Guid.NewGuid(), request.Text.Trim(), MessageImportance.Important), ct);
        }

        await breakouts.PublishAsync(meeting, request.Text.Trim(), ct);
        return await breakouts.StateAsync(meeting, ct);
    }
}

/// <summary>The organisers make presenters breakout room managers (T-714; Microsoft Support "Manage breakout rooms in Microsoft Teams", read
/// 2026-12-16: "To make someone a breakout room manager, first invite them to the meeting and make them a presenter."; "Turn the Assign presenters
/// to manage rooms toggle on."). None: only the organisers.</summary>
public sealed record SetBreakoutManagers(Guid MeetingId, IReadOnlyList<Guid> UserIds) : IRequest<BreakoutStateDto>;

public sealed class SetBreakoutManagersValidator : AbstractValidator<SetBreakoutManagers>
{
    public SetBreakoutManagersValidator() => RuleFor(r => r.UserIds).NotNull().Must(ids => ids.Count <= 50 && ids.Distinct().Count() == ids.Count);
}

public sealed class SetBreakoutManagersHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingAccess access, Breakouts breakouts)
    : IRequestHandler<SetBreakoutManagers, BreakoutStateDto>
{
    public async Task<BreakoutStateDto> Handle(SetBreakoutManagers request, CancellationToken ct)
    {
        var meeting = await access.RequireAsync(request.MeetingId, ct);
        if (!Organizers.Includes(meeting, currentUser.UserId))
        {
            throw AppException.Forbidden("meeting_organizer_only");
        }

        // Presenters of this meeting, of the organiser's organisation, who are not organisers already.
        var options = MeetingOptionsDto.Read(meeting.Options);
        var ids = request.UserIds.Where(id => !Organizers.Includes(meeting, id)).ToList();
        var known = await db.Users.AsNoTracking().CountAsync(u => ids.Contains(u.Id) && u.Status == UserStatus.Active, ct);
        var presenting = options.Presenters switch
        {
            Presenters.Everyone or Presenters.Organization => true,
            Presenters.Specific => ids.All(options.PresenterIds.Contains),
            _ => ids.Count == 0,
        };
        if (known != ids.Count || !presenting)
        {
            throw AppException.BadRequest("breakout_manager_not_presenter");
        }

        var tracked = await db.Meetings.FirstAsync(m => m.Id == meeting.Id, ct);
        tracked.BreakoutManagerIds = ids;
        // A manager taken off loses control; the organisers have it again.
        if (tracked.BreakoutControllerId is { } controller && !Breakouts.Manages(tracked, controller))
        {
            tracked.BreakoutControllerId = null;
        }

        await db.SaveChangesAsync(ct);
        foreach (var room in await db.BreakoutRooms.Where(r => r.MeetingId == meeting.Id).ToListAsync(ct))
        {
            await breakouts.SyncMembersAsync(tracked, room, ct);
        }

        await db.SaveChangesAsync(ct);
        await breakouts.PublishAsync(tracked, null, ct);
        return await breakouts.StateAsync(tracked, ct);
    }
}

/// <summary>Takes control of the breakout rooms (T-714: "Select Manage rooms."; "Only one breakout manager can take control of breakout rooms at a
/// time"): from whoever had it.</summary>
public sealed record TakeBreakoutControl(Guid MeetingId) : IRequest<BreakoutStateDto>;

public sealed class TakeBreakoutControlHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingAccess access, Breakouts breakouts)
    : IRequestHandler<TakeBreakoutControl, BreakoutStateDto>
{
    public async Task<BreakoutStateDto> Handle(TakeBreakoutControl request, CancellationToken ct)
    {
        var meeting = await access.RequireAsync(request.MeetingId, ct);
        if (!Breakouts.Manages(meeting, currentUser.UserId))
        {
            throw AppException.Forbidden("meeting_organizer_only");
        }

        var tracked = await db.Meetings.FirstAsync(m => m.Id == meeting.Id, ct);
        tracked.BreakoutControllerId = currentUser.UserId;
        await db.SaveChangesAsync(ct);
        await breakouts.PublishAsync(tracked, null, ct);
        return await breakouts.StateAsync(tracked, ct);
    }
}

/// <summary>"Automatically move people to rooms" (T-713; Microsoft Support "Manage breakout rooms in Microsoft Teams", read 2026-12-16:
/// "they'll join the open rooms right away unless you turn off the Automatically move people to rooms toggle"; off, "to allow
/// participants to either rejoin the main meeting or leave altogether after time expires").</summary>
public sealed record SetBreakoutAutoMove(Guid MeetingId, bool AutoMove) : IRequest<BreakoutStateDto>;

public sealed class SetBreakoutAutoMoveHandler(BlueChatDbContext db, Breakouts breakouts) : IRequestHandler<SetBreakoutAutoMove, BreakoutStateDto>
{
    public async Task<BreakoutStateDto> Handle(SetBreakoutAutoMove request, CancellationToken ct)
    {
        var meeting = await breakouts.RequireRunAsync(request.MeetingId, ct);
        var manual = !request.AutoMove;
        if (await db.BreakoutRooms.Where(r => r.MeetingId == meeting.Id).ExecuteUpdateAsync(r => r.SetProperty(x => x.ManualMove, manual), ct) == 0)
        {
            throw AppException.NotFound("breakout_room_not_found");
        }

        await breakouts.PublishAsync(meeting, null, ct);
        return await breakouts.StateAsync(meeting, ct);
    }
}

public sealed class AddBreakoutHandler(BlueChatDbContext db, Breakouts breakouts, TimeProvider clock) : IRequestHandler<AddBreakout, BreakoutStateDto>
{
    public async Task<BreakoutStateDto> Handle(AddBreakout request, CancellationToken ct)
    {
        var meeting = await breakouts.RequireRunAsync(request.MeetingId, ct);
        if (meeting.Type == MeetingType.Breakout)
        {
            throw AppException.BadRequest("breakout_in_breakout");
        }

        if (!await breakouts.AllowedAsync(meeting, ct))
        {
            throw AppException.Forbidden("breakouts_disabled");
        }

        if (meeting.Type == MeetingType.TownHall)
        {
            throw AppException.BadRequest("breakout_in_town_hall");
        }

        var rooms = await db.BreakoutRooms.AsNoTracking().Where(r => r.MeetingId == meeting.Id).Select(r => new { r.Number, r.SelfSelect, r.ManualMove })
            .ToListAsync(ct);
        if (rooms.Count >= Breakouts.MaxRooms)
        {
            throw AppException.Conflict("breakouts_full");
        }

        var room = breakouts.NewRoom(meeting, rooms.Count == 0 ? 1 : rooms.Max(r => r.Number) + 1, rooms.Count > 0 && rooms.All(r => r.SelfSelect),
            clock.GetUtcNow());
        room.ManualMove = rooms.Any(r => r.ManualMove);
        await db.SaveChangesAsync(ct);
        await breakouts.SyncMembersAsync(meeting, room, ct);
        await db.SaveChangesAsync(ct);
        await breakouts.PublishAsync(meeting, null, ct);
        return await breakouts.StateAsync(meeting, ct);
    }
}

public sealed class DeleteBreakoutHandler(BlueChatDbContext db, Breakouts breakouts, TimeProvider clock) : IRequestHandler<DeleteBreakout, BreakoutStateDto>
{
    public async Task<BreakoutStateDto> Handle(DeleteBreakout request, CancellationToken ct)
    {
        var meeting = await breakouts.RequireRunAsync(request.MeetingId, ct);
        var room = await db.BreakoutRooms.FirstOrDefaultAsync(r => r.Id == request.RoomId && r.MeetingId == meeting.Id, ct)
            ?? throw AppException.NotFound("breakout_room_not_found");
        if (room.Open)
        {
            throw AppException.Conflict("breakout_room_open");
        }

        // Rows are never hard-deleted; the room's chat keeps its history for those who were in it.
        var now = clock.GetUtcNow();
        room.DeletedAt = now;
        await db.BreakoutAssignments.Where(a => a.RoomId == room.Id).ExecuteUpdateAsync(a => a.SetProperty(x => x.DeletedAt, now), ct);
        await db.SaveChangesAsync(ct);
        await breakouts.PublishAsync(meeting, null, ct);
        return await breakouts.StateAsync(meeting, ct);
    }
}

public sealed class RenameBreakoutHandler(BlueChatDbContext db, Breakouts breakouts) : IRequestHandler<RenameBreakout, BreakoutStateDto>
{
    public async Task<BreakoutStateDto> Handle(RenameBreakout request, CancellationToken ct)
    {
        var meeting = await breakouts.RequireRunAsync(request.MeetingId, ct);
        var room = await db.BreakoutRooms.FirstOrDefaultAsync(r => r.Id == request.RoomId && r.MeetingId == meeting.Id, ct)
            ?? throw AppException.NotFound("breakout_room_not_found");
        var name = request.Name.Trim();
        room.Name = name;
        var roomMeeting = await db.Meetings.FirstAsync(m => m.Id == room.RoomMeetingId, ct);
        roomMeeting.Title = Breakouts.RoomTitle(meeting.Title, name);
        await db.Conversations.Where(c => c.Id == roomMeeting.ConversationId).ExecuteUpdateAsync(u => u.SetProperty(c => c.Title, roomMeeting.Title), ct);
        await db.SaveChangesAsync(ct);
        await breakouts.PublishAsync(meeting, null, ct);
        return await breakouts.StateAsync(meeting, ct);
    }
}
