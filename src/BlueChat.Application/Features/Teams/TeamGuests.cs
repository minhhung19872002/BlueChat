using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Activity;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Teams;

/// <summary>
/// A team owner adds someone outside the organisation by e-mail (T-240, docs/00 D85; Learn "Add guests to a team", read
/// 2026-12-07): BlueID makes (or finds) their guest account at once (contract 1.26, 4.1) and they join the team as a guest, before
/// they accept — they sign in once they have.
/// </summary>
public sealed record InviteTeamGuest(Guid TeamId, string Email, string? DisplayName) : IRequest<IReadOnlyList<TeamMemberDto>>;

public sealed class InviteTeamGuestValidator : AbstractValidator<InviteTeamGuest>
{
    public InviteTeamGuestValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        RuleFor(request => request.Email).NotEmpty().MaximumLength(254).EmailAddress().WithErrorCode("guest_email_invalid");
        RuleFor(request => request.DisplayName).MaximumLength(200).Must(name => name is null || !name.Contains('\0')).WithErrorCode("guest_name_invalid");
    }
}

public sealed class InviteTeamGuestHandler(BlueChatDbContext db, ICurrentUser currentUser, TeamAccess access, GuestInvitations invitations,
    BlueChat.Infrastructure.Audit.AuditWriter audit, TimeProvider clock) : IRequestHandler<InviteTeamGuest, IReadOnlyList<TeamMemberDto>>
{
    public async Task<IReadOnlyList<TeamMemberDto>> Handle(InviteTeamGuest request, CancellationToken ct)
    {
        var (team, _) = await access.RequireOwnerAsync(request.TeamId, ct);
        TeamAccess.RequireActive(team);
        TeamAccess.RequireOwnPeople(team);
        if (team.Visibility == TeamVisibility.OrgWide)
        {
            // Learn: guests are not part of org-wide teams.
            throw AppException.BadRequest("org_wide_no_guests");
        }

        TeamLabelRules.RequireGuestsAllowed(await TeamLabelRules.OfAsync(db, team, ct), anyGuest: true);

        // The organisation's "Guest access" (BlueAdmin, D81): off means no guest in BlueChat at all.
        var defaults = await AdminCenter.AdminCenterSettingsBook.DefaultsAsync(db, ct);
        if (defaults.GetValueOrDefault(PolicyType.Guest) is { } guestPolicy
            && JsonDocument.Parse(guestPolicy.Settings).RootElement.TryGetProperty("allowGuestAccess", out var allowed) && allowed.ValueKind == JsonValueKind.False)
        {
            throw AppException.Forbidden("guest_access_disabled");
        }

        var guest = await invitations.InviteAsync(request.Email.Trim(), string.IsNullOrWhiteSpace(request.DisplayName) ? null : request.DisplayName.Trim(), ct);
        var user = await db.Users.FirstOrDefaultAsync(u => u.BlueIdUserId == guest.Subject, ct);
        if (user is null)
        {
            user = new UserCache { TenantId = currentUser.TenantId, BlueIdUserId = guest.Subject, DisplayName = guest.DisplayName, Email = guest.Mail, IsGuest = true, UpdatedFromBlueIdAt = clock.GetUtcNow() };
            db.Users.Add(user);
            await db.SaveChangesAsync(ct);
        }
        else if (!user.IsGuest || user.Status != UserStatus.Active)
        {
            // BlueID answered for an existing guest; a locked or deleted copy here is not someone to add.
            throw AppException.BadRequest(user.IsGuest ? "user_inactive" : "guest_is_member");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await access.LockAsync(request.TeamId, ct);
        if (await db.TeamMembers.AnyAsync(member => member.TeamId == request.TeamId && member.UserId == user.Id, ct))
        {
            throw AppException.Conflict("already_team_member");
        }

        if (await db.TeamMembers.CountAsync(member => member.TeamId == request.TeamId, ct) >= TeamLimits.MaxMembers)
        {
            throw AppException.BadRequest("team_full");
        }

        await TeamLimits.RequireTeamRoomAsync(db, [user.Id], ct);
        db.TeamMembers.Add(new TeamMember { TeamId = request.TeamId, UserId = user.Id, Role = TeamMemberRole.Guest });
        access.Activity.Team(user.Id, request.TeamId, ActivityKind.AddedToTeam);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new BlueChat.Infrastructure.Audit.AuditEntry("team.guest.invite", AuditResult.Success, currentUser.TenantId, currentUser.UserId,
            Entity: "team", EntityId: request.TeamId.ToString(),
            NewValueJson: JsonSerializer.Serialize(new { guest = guest.Subject, existing = guest.Existing })), ct);
        await transaction.CommitAsync(ct);
        await access.PublishAsync(request.TeamId, null, ct);
        return await access.MembersAsync(request.TeamId, ct);
    }
}
