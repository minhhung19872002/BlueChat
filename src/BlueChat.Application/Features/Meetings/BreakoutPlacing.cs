using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Meetings;

/// <summary>
/// Spreads people over the rooms at random (T-1022; Microsoft Support "Assign people to breakout rooms in Microsoft Teams", read 2026-12-28:
/// "select Shuffle to assign everyone randomly"; "Select Everyone to shuffle all participants."; "Select Only unassigned people to shuffle
/// participants who haven't been assigned to a room.").
/// </summary>
public sealed record ShuffleBreakouts(Guid MeetingId, bool UnassignedOnly) : IRequest<BreakoutStateDto>;

public sealed class ShuffleBreakoutsHandler(BlueChatDbContext db, Breakouts breakouts) : IRequestHandler<ShuffleBreakouts, BreakoutStateDto>
{
    public async Task<BreakoutStateDto> Handle(ShuffleBreakouts request, CancellationToken ct)
    {
        var meeting = await breakouts.RequireRunAsync(request.MeetingId, ct);
        var rooms = await db.BreakoutRooms.AsNoTracking().Where(r => r.MeetingId == meeting.Id).OrderBy(r => r.Number).ToListAsync(ct);
        if (rooms.Count == 0)
        {
            throw AppException.NotFound("breakout_not_found");
        }

        var assigned = await db.BreakoutAssignments.AsNoTracking().Where(a => a.MeetingId == meeting.Id).Select(a => new { a.UserId, a.RoomId }).ToListAsync(ct);
        var people = (await breakouts.PresentAsync(meeting, ct)).Where(id => !request.UnassignedOnly || assigned.All(a => a.UserId != id)).ToArray();
        Random.Shared.Shuffle(people);
        // Each to the room with the fewest people, counting those who stay where they are.
        var sizes = rooms.ToDictionary(r => r.Id, r => assigned.Count(a => a.RoomId == r.Id && !people.Contains(a.UserId)));
        var placed = new Dictionary<Guid, BreakoutRoom>();
        foreach (var userId in people)
        {
            var room = rooms.MinBy(r => sizes[r.Id])!;
            sizes[room.Id]++;
            placed[userId] = room;
        }

        await breakouts.PlaceAsync(meeting, placed, ct);
        return await breakouts.StateAsync(meeting, ct);
    }
}

/// <param name="NotInMeeting">Addresses of the file that belong to nobody who may be placed: not invited, or running the rooms.</param>
public sealed record BreakoutImportDto(BreakoutStateDto State, int Placed, IReadOnlyList<string> NotInMeeting);

/// <summary>
/// Rooms and who goes where from a CSV file (T-1022; the same page: "Breakout rooms will be created based on the room names in your CSV file.";
/// "Participants will be assigned to rooms based on their email addresses."; "Importing a new CSV file may replace existing breakout room
/// assignments."; importing "doesn't invite participants to the meeting"). A room of that name is used as it is; people not in the file stay.
/// </summary>
public sealed record ImportBreakouts(Guid MeetingId, string Csv) : IRequest<BreakoutImportDto>;

public sealed class ImportBreakoutsValidator : AbstractValidator<ImportBreakouts>
{
    public ImportBreakoutsValidator() => RuleFor(r => r.Csv).NotEmpty().MaximumLength(500_000);
}

public sealed class ImportBreakoutsHandler(BlueChatDbContext db, Breakouts breakouts, TimeProvider clock) : IRequestHandler<ImportBreakouts, BreakoutImportDto>
{
    public async Task<BreakoutImportDto> Handle(ImportBreakouts request, CancellationToken ct)
    {
        var meeting = await breakouts.RequireRunAsync(request.MeetingId, ct);
        await breakouts.RequireAllowedAsync(meeting, ct);
        var rows = BreakoutCsv.Read(request.Csv);
        if (rows.Count == 0 || rows.Count > Breakouts.MaxMeetingSize || rows.Any(r => r.Room.Length > 100))
        {
            throw AppException.BadRequest("breakout_csv_invalid");
        }

        var rooms = await db.BreakoutRooms.Where(r => r.MeetingId == meeting.Id).OrderBy(r => r.Number).ToListAsync(ct);
        var byName = new Dictionary<string, BreakoutRoom>(StringComparer.OrdinalIgnoreCase);
        foreach (var room in rooms)
        {
            byName.TryAdd(room.Name, room);
        }

        var missing = rows.Select(r => r.Room).Distinct(StringComparer.OrdinalIgnoreCase).Where(name => !byName.ContainsKey(name)).ToList();
        if (rooms.Count + missing.Count > Breakouts.MaxRooms)
        {
            throw AppException.Conflict("breakouts_full");
        }

        var number = rooms.Count == 0 ? 0 : rooms.Max(r => r.Number);
        foreach (var name in missing)
        {
            var room = breakouts.NewRoom(meeting, ++number, rooms.Count > 0 && rooms.All(r => r.SelfSelect), clock.GetUtcNow(), name);
            room.ManualMove = rooms.Any(r => r.ManualMove);
            byName[name] = room;
        }

        await db.SaveChangesAsync(ct);
        // The people of the meeting (its chat), whether or not they are in it now.
        var emails = rows.Select(r => r.Email).ToList();
        var people = await (from m in db.ConversationMembers.AsNoTracking()
                            join u in db.Users.AsNoTracking() on m.UserId equals u.Id
                            where m.ConversationId == meeting.ConversationId && m.LeftAt == null && u.Email != null && emails.Contains(u.Email.ToLower())
                            select new { u.Id, Email = u.Email!.ToLower() }).ToListAsync(ct);
        var placed = new Dictionary<Guid, BreakoutRoom>();
        var unknown = new List<string>();
        foreach (var row in rows)
        {
            var found = people.Where(p => p.Email == row.Email && !Breakouts.Manages(meeting, p.Id)).ToList();
            if (found.Count == 0)
            {
                unknown.Add(row.Email);
            }

            foreach (var person in found)
            {
                placed[person.Id] = byName[row.Room];
            }
        }

        await breakouts.PlaceAsync(meeting, placed, ct);
        return new BreakoutImportDto(await breakouts.StateAsync(meeting, ct), placed.Count, unknown);
    }
}

/// <summary>Reads a file of room names and email addresses, in either order, with or without a line of titles.</summary>
public static class BreakoutCsv
{
    private static readonly char[] Separators = [',', ';', '\t'];

    /// <summary>One row per address (its last one counts), the address in lower case. Lines without both are left out.</summary>
    public static IReadOnlyList<(string Room, string Email)> Read(string csv)
    {
        var lines = Lines(csv.TrimStart('\uFEFF')).Where(l => l.Count >= 2).ToList();
        if (lines.Count == 0)
        {
            return [];
        }

        // The addresses are in the column that has the most of them.
        var column = Enumerable.Range(0, lines.Max(l => l.Count)).MaxBy(i => lines.Count(l => i < l.Count && IsEmail(l[i])));
        var rows = new Dictionary<string, string>();
        foreach (var line in lines.Where(l => column < l.Count && IsEmail(l[column])))
        {
            if (line.Where((cell, i) => i != column && cell.Length > 0).FirstOrDefault() is { } room)
            {
                rows[line[column].ToLowerInvariant()] = room;
            }
        }

        return rows.Select(r => (r.Value, r.Key)).ToList();
    }

    private static bool IsEmail(string cell) => cell.Length <= 320 && cell.IndexOf('@', StringComparison.Ordinal) is > 0 and var at && at < cell.Length - 1
        && !cell.Any(char.IsWhiteSpace);

    /// <summary>RFC 4180 fields, separated by what the first line uses: spreadsheets write a comma, a semicolon or a tab.</summary>
    private static List<List<string>> Lines(string csv)
    {
        var end = csv.IndexOfAny(['\r', '\n']);
        var first = end < 0 ? csv : csv[..end];
        var separator = Separators.MaxBy(c => first.Count(x => x == c));
        var lines = new List<List<string>>();
        var line = new List<string>();
        var cell = new System.Text.StringBuilder();
        var quoted = false;
        void EndCell()
        {
            line.Add(cell.ToString().Trim());
            cell.Clear();
        }

        for (var i = 0; i < csv.Length; i++)
        {
            var c = csv[i];
            if (quoted)
            {
                if (c != '"')
                {
                    cell.Append(c);
                }
                else if (i + 1 < csv.Length && csv[i + 1] == '"')
                {
                    cell.Append(c);
                    i++;
                }
                else
                {
                    quoted = false;
                }
            }
            else if (c == '"' && string.IsNullOrWhiteSpace(cell.ToString()))
            {
                cell.Clear();
                quoted = true;
            }
            else if (c == separator)
            {
                EndCell();
            }
            else if (c is '\r' or '\n')
            {
                EndCell();
                lines.Add(line);
                line = [];
            }
            else
            {
                cell.Append(c);
            }
        }

        EndCell();
        lines.Add(line);
        return lines;
    }
}
