using System.Security.Cryptography;
using BlueChat.Application.Features.Chat;
using BlueChat.Application.Features.Meetings;
using BlueChat.Application.Features.People;
using BlueChat.Application.Features.Teams;
using BlueChat.Domain;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Policies;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BlueChat.Application.Features.Apps;

/// <summary>
/// A workflow as its owner sees it (T-911): <c>Text</c> is posted into the chat or channel on the chosen weekdays (<c>Weekdays</c>, bit 0 =
/// Monday), or on <c>DayOfMonth</c> (the month's last day when it is shorter), at <c>MinuteOfDay</c> in <c>TimeZone</c>.
/// </summary>
public sealed record WorkflowDto(Guid Id, string Name, Guid? ConversationId, Guid? TeamId, Guid? ChannelId, string Text, int Weekdays, int? DayOfMonth,
    int MinuteOfDay, string TimeZone, bool Enabled, DateTimeOffset? NextRunAt, DateTimeOffset? LastRunAt, bool LastRunFailed, WorkflowStart Start,
    string? Emoji, bool FirstOnly, bool Anyone, Guid? ForwardConversationId, Guid? ForwardTeamId, Guid? ForwardChannelId, string? Keywords,
    Guid OwnerId, string OwnerName, IReadOnlyList<WorkflowPerson> CoOwners);

public sealed record WorkflowPerson(Guid UserId, string DisplayName);

/// <summary>
/// What the owner fills in, when creating and when editing. With <c>Start</c> = Reaction (T-912) the days and time do not count: the text
/// answers the message reacted to with <c>Emoji</c> (Message, T-914: the message I run it on; Keyword, T-913: a new message with one of <c>Keywords</c>, separated by commas), or goes with it to the chat or channel it is forwarded to (it may then be empty).
/// </summary>
public sealed record WorkflowDraft(string Name, string Text, int Weekdays, int? DayOfMonth, int MinuteOfDay, string TimeZone,
    WorkflowStart Start = WorkflowStart.Schedule, string? Emoji = null, bool FirstOnly = false, bool Anyone = false,
    Guid? ForwardConversationId = null, Guid? ForwardTeamId = null, Guid? ForwardChannelId = null, string? Keywords = null)
{
    public bool Forwards => ForwardConversationId is not null || ForwardChannelId is not null;
}

public sealed record CreateWorkflow(Guid? ConversationId, Guid? TeamId, Guid? ChannelId, WorkflowDraft Draft) : IRequest<WorkflowDto>;

/// <summary>My workflows, optionally only those of one chat or channel.</summary>
public sealed record GetMyWorkflows(Guid? ConversationId = null, Guid? ChannelId = null) : IRequest<IReadOnlyList<WorkflowDto>>;

public sealed record UpdateWorkflow(Guid Id, WorkflowDraft Draft) : IRequest<WorkflowDto>;

/// <summary>
/// Runs one of my workflows on a message (T-914): in a chat, or in a channel's post when the team and channel are given. <c>Text</c> replaces the
/// workflow's own for this run; <c>RunId</c> makes a repeated request post once.
/// </summary>
public sealed record RunWorkflow(Guid Id, Guid RunId, Guid ConversationId, Guid MessageId, Guid? TeamId, Guid? ChannelId, string? Text) : IRequest<WorkflowDto>;

public sealed record SetWorkflowEnabled(Guid Id, bool Enabled) : IRequest<WorkflowDto>;

/// <summary>The people who own a workflow with its owner (T-916), as a whole list.</summary>
public sealed record SetWorkflowCoOwners(Guid Id, IReadOnlyList<Guid> UserIds) : IRequest<WorkflowDto>;

public sealed record DeleteWorkflow(Guid Id) : IRequest;

public static class WorkflowRules
{
    public const int MaxPerOwner = 50;

    public const int MaxCoOwners = 10;

    public const int AllWeekdays = 0b111_1111;

    /// <summary>Failed runs in a row after which a workflow turns itself off (its owner left the chat, the team was archived…).</summary>
    public const int FailuresBeforeOff = 3;

    /// <summary>A run later than this (the service was down) is skipped: a morning reminder is no use in the evening.</summary>
    public static readonly TimeSpan Lateness = TimeSpan.FromHours(1);

    /// <summary>The keywords of a comma-separated list, each once.</summary>
    public static IReadOnlyList<string> Words(string? keywords) =>
        (keywords ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>Whether a text has one of the keywords as a word of its own, whatever its case ("in" is not in "printer").</summary>
    public static bool Mentions(string text, string? keywords) => Words(keywords).Any(word =>
    {
        for (var at = text.IndexOf(word, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(word, at + 1, StringComparison.OrdinalIgnoreCase))
        {
            if ((at == 0 || !char.IsLetterOrDigit(text[at - 1])) && (at + word.Length == text.Length || !char.IsLetterOrDigit(text[at + word.Length])))
            {
                return true;
            }
        }

        return false;
    });

    /// <summary>The planned time of a workflow that a reaction or a message starts.</summary>
    private static readonly DateTimeOffset Never = new(9999, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>The first run strictly after <paramref name="after"/>. A time the clock skips in spring runs an hour later.</summary>
    public static DateTimeOffset Next(int weekdays, int? dayOfMonth, int minuteOfDay, string timeZone, DateTimeOffset after)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZone);
        var day = TimeZoneInfo.ConvertTime(after, zone).Date;
        // 62 days hold two month ends and every weekday.
        for (var i = 0; i <= 62; i++, day = day.AddDays(1))
        {
            var wanted = dayOfMonth is { } monthly
                ? day.Day == Math.Min(monthly, DateTime.DaysInMonth(day.Year, day.Month))
                : (weekdays >> (((int)day.DayOfWeek + 6) % 7) & 1) == 1;
            if (!wanted)
            {
                continue;
            }

            var wall = DateTime.SpecifyKind(day.AddMinutes(minuteOfDay), DateTimeKind.Unspecified);
            if (zone.IsInvalidTime(wall))
            {
                wall = wall.AddHours(1);
            }

            var at = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(wall, zone), TimeSpan.Zero);
            if (at > after)
            {
                return at;
            }
        }

        throw new InvalidOperationException("A workflow needs a weekday or a day of the month.");
    }

    public static DateTimeOffset Next(Workflow w, DateTimeOffset after) => w.Start != WorkflowStart.Schedule ? Never : Next(w.Weekdays, w.DayOfMonth, w.MinuteOfDay, w.TimeZone, after);

    public static void Apply(Workflow workflow, WorkflowDraft draft)
    {
        workflow.Name = draft.Name.Trim();
        workflow.Text = draft.Text.Trim();
        workflow.Weekdays = draft.DayOfMonth is null ? draft.Weekdays : 0;
        workflow.DayOfMonth = draft.DayOfMonth;
        workflow.MinuteOfDay = draft.MinuteOfDay;
        workflow.TimeZone = draft.TimeZone;
        var answers = draft.Start != WorkflowStart.Schedule;
        workflow.Start = draft.Start;
        workflow.Emoji = draft.Start == WorkflowStart.Reaction ? draft.Emoji : null;
        workflow.Keywords = draft.Start == WorkflowStart.Keyword ? string.Join(", ", Words(draft.Keywords)) : null;
        workflow.FirstOnly = draft.Start == WorkflowStart.Reaction && draft.FirstOnly;
        workflow.Anyone = draft.Start is WorkflowStart.Reaction or WorkflowStart.Keyword && draft.Anyone;
        workflow.ForwardConversationId = answers ? draft.ForwardConversationId : null;
        workflow.ForwardTeamId = answers ? draft.ForwardTeamId : null;
        workflow.ForwardChannelId = answers ? draft.ForwardChannelId : null;
    }

    public static async Task<Workflow> MineAsync(BlueChatDbContext db, ICurrentUser user, Guid id, CancellationToken ct) =>
        await db.Workflows.FirstOrDefaultAsync(w => w.Id == id && (w.OwnerId == user.UserId || w.CoOwnerIds.Contains(user.UserId)), ct) ?? throw AppException.NotFound("workflow_not_found");

    public static async Task<WorkflowDto> ToDtoAsync(BlueChatDbContext db, Workflow workflow, CancellationToken ct) => (await ToDtosAsync(db, [workflow], ct))[0];

    public static async Task<IReadOnlyList<WorkflowDto>> ToDtosAsync(BlueChatDbContext db, IReadOnlyList<Workflow> workflows, CancellationToken ct)
    {
        var ids = workflows.SelectMany(w => w.CoOwnerIds.Append(w.OwnerId)).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        return workflows.Select(w => ToDto(w, names)).ToList();
    }

    private static WorkflowDto ToDto(Workflow w, Dictionary<Guid, string> names) => new(w.Id, w.Name, w.ConversationId, w.TeamId, w.ChannelId, w.Text, w.Weekdays, w.DayOfMonth, w.MinuteOfDay,
        w.TimeZone, w.Enabled, w.Enabled && w.Start == WorkflowStart.Schedule ? w.NextRunAt : null, w.LastRunAt, w.FailureCount > 0, w.Start, w.Emoji, w.FirstOnly,
        w.Anyone, w.ForwardConversationId, w.ForwardTeamId, w.ForwardChannelId, w.Keywords, w.OwnerId, names.GetValueOrDefault(w.OwnerId, ""),
        w.CoOwnerIds.Where(names.ContainsKey).Select(id => new WorkflowPerson(id, names[id])).ToList());
}

public sealed class WorkflowDraftValidator : AbstractValidator<WorkflowDraft>
{
    public WorkflowDraftValidator()
    {
        RuleFor(d => d.Start).IsInEnum().WithErrorCode("workflow_reaction_invalid");
        RuleFor(d => d.Name).Must(n => n is not null && n.Trim().Length is > 0 and <= 80 && !n.Contains('\0')).WithErrorCode("workflow_name_invalid");
        RuleFor(d => d).Must(d => d.Text is not null && d.Text.Length <= 4000 && !d.Text.Contains('\0')
            && (d.Text.Trim().Length > 0 || (d.Start != WorkflowStart.Schedule && d.Forwards))).WithErrorCode("workflow_text_invalid");
        RuleFor(d => d).Must(d => d.Start != WorkflowStart.Reaction || (d.Emoji is { Length: <= 64 } && Reactions.IsValid(d.Emoji)))
            .WithErrorCode("workflow_reaction_invalid");
        RuleFor(d => d).Must(d => d.Start != WorkflowStart.Keyword || (d.Keywords is { Length: <= 300 } && !d.Keywords.Contains('\0')
            && WorkflowRules.Words(d.Keywords).Count is > 0 and <= 20)).WithErrorCode("workflow_keywords_invalid");
        RuleFor(d => d).Must(d => d.Start == WorkflowStart.Schedule || (!(d.ForwardConversationId is not null && d.ForwardChannelId is not null) && d.ForwardTeamId is null == d.ForwardChannelId is null))
            .WithErrorCode("workflow_target_invalid");
        RuleFor(d => d).Must(d => d.TimeZone is not null && MeetingRules.IsTimeZone(d.TimeZone) && (d.Start != WorkflowStart.Schedule
            || ((d.DayOfMonth is null ? d.Weekdays is > 0 and <= WorkflowRules.AllWeekdays : d.DayOfMonth is >= 1 and <= 31) && d.MinuteOfDay is >= 0 and < 1440)))
            .WithErrorCode("workflow_schedule_invalid");
    }
}

public sealed class CreateWorkflowValidator : AbstractValidator<CreateWorkflow>
{
    public CreateWorkflowValidator()
    {
        RuleFor(r => r).Must(r => r.ConversationId is not null ^ (r.TeamId is not null && r.ChannelId is not null)).WithErrorCode("workflow_target_invalid");
        RuleFor(r => r.Draft).SetValidator(new WorkflowDraftValidator());
    }
}

public sealed class UpdateWorkflowValidator : AbstractValidator<UpdateWorkflow>
{
    public UpdateWorkflowValidator() => RuleFor(r => r.Draft).SetValidator(new WorkflowDraftValidator());
}

/// <summary>The owner must be able to post in a workflow's places when it is saved; each run checks again as the owner.</summary>
internal static class WorkflowPlaces
{
    public static async Task RequireMayPostAsync(BlueChatDbContext db, ICurrentUser currentUser, ChannelPostAccess channels, Guid? conversationId, Guid? teamId,
        Guid? channelId, CancellationToken ct)
    {
        if (conversationId is { } chat)
        {
            var member = await db.ConversationMembers.AnyAsync(m => m.ConversationId == chat && m.UserId == currentUser.UserId && m.LeftAt == null, ct)
                && await db.Conversations.AnyAsync(c => c.Id == chat && c.Type != ConversationType.ChannelThread, ct);
            if (!member)
            {
                throw AppException.NotFound("conversation_not_found");
            }

            return;
        }

        var (_, channel) = await channels.RequireChannelAsync(teamId!.Value, channelId!.Value, write: true, ct);
        await channels.RequireMayWriteAsync(teamId.Value, channel, reply: false, ct);
    }

    public static Task RequireForwardAsync(BlueChatDbContext db, ICurrentUser currentUser, ChannelPostAccess channels, WorkflowDraft draft, CancellationToken ct) =>
        draft.Start != WorkflowStart.Schedule && draft.Forwards
            ? RequireMayPostAsync(db, currentUser, channels, draft.ForwardConversationId, draft.ForwardTeamId, draft.ForwardChannelId, ct) : Task.CompletedTask;

    /// <summary>Answers a message where it is (in a channel's post when <paramref name="channelId"/> is given), or forwards it with the text.</summary>
    public static async Task AnswerAsync(IMediator mediator, Workflow workflow, string text, Guid runId, Guid conversationId, Guid messageId, Guid? teamId,
        Guid? channelId, CancellationToken ct)
    {
        IReadOnlyList<ForwardSource> source = [new ForwardSource(conversationId, messageId)];
        if (workflow.ForwardConversationId is { } chat)
        {
            await mediator.Send(new SendMessage(chat, runId, text, MessageImportance.Normal, Forward: source, Via: workflow.Name), ct);
        }
        else if (workflow.ForwardChannelId is { } channel)
        {
            await mediator.Send(new CreateChannelPost(workflow.ForwardTeamId!.Value, channel, runId, null, text, null, Via: workflow.Name, Forward: source), ct);
        }
        else if (channelId is { } here)
        {
            await mediator.Send(new ReplyToChannelPost(teamId!.Value, here, conversationId, runId, text, null, Via: workflow.Name), ct);
        }
        else
        {
            await mediator.Send(new SendMessage(conversationId, runId, text, MessageImportance.Normal, messageId, Via: workflow.Name), ct);
        }
    }
}

public sealed class CreateWorkflowHandler(BlueChatDbContext db, ICurrentUser currentUser, ChannelPostAccess channels, IPolicyResolver policies, TimeProvider clock)
    : IRequestHandler<CreateWorkflow, WorkflowDto>
{
    public async Task<WorkflowDto> Handle(CreateWorkflow request, CancellationToken ct)
    {
        await AppAccess.RequireAsync(policies, currentUser, BuiltInApps.Workflows, ct);
        await GuestRules.RequireMemberAsync(db, currentUser, ct);
        await WorkflowPlaces.RequireMayPostAsync(db, currentUser, channels, request.ConversationId, request.TeamId, request.ChannelId, ct);
        await WorkflowPlaces.RequireForwardAsync(db, currentUser, channels, request.Draft, ct);
        await Reactions.RequireUsableAsync(db, policies, currentUser, request.Draft.Emoji ?? "", request.Draft.Start == WorkflowStart.Reaction, ct);

        if (await db.Workflows.CountAsync(w => w.OwnerId == currentUser.UserId, ct) >= WorkflowRules.MaxPerOwner)
        {
            throw AppException.Conflict("workflow_limit");
        }

        var workflow = new Workflow
        {
            Name = "", Text = "", TimeZone = "", OwnerId = currentUser.UserId, ConversationId = request.ConversationId, TeamId = request.TeamId, ChannelId = request.ChannelId,
        };
        WorkflowRules.Apply(workflow, request.Draft);
        workflow.NextRunAt = WorkflowRules.Next(workflow, clock.GetUtcNow());
        db.Workflows.Add(workflow);
        await db.SaveChangesAsync(ct);
        return await WorkflowRules.ToDtoAsync(db, workflow, ct);
    }
}

public sealed class GetMyWorkflowsHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<GetMyWorkflows, IReadOnlyList<WorkflowDto>>
{
    public async Task<IReadOnlyList<WorkflowDto>> Handle(GetMyWorkflows request, CancellationToken ct) =>
        await WorkflowRules.ToDtosAsync(db, await db.Workflows.AsNoTracking().Where(w => (w.OwnerId == currentUser.UserId || w.CoOwnerIds.Contains(currentUser.UserId))
                && (w.Start == WorkflowStart.Message || request.ConversationId == null || w.ConversationId == request.ConversationId)
                && (w.Start == WorkflowStart.Message || request.ChannelId == null || w.ChannelId == request.ChannelId))
            .OrderBy(w => w.Name).ThenBy(w => w.Id).ToListAsync(ct), ct);
}

public sealed class UpdateWorkflowHandler(BlueChatDbContext db, ICurrentUser currentUser, ChannelPostAccess channels, IPolicyResolver policies, TimeProvider clock)
    : IRequestHandler<UpdateWorkflow, WorkflowDto>
{
    public async Task<WorkflowDto> Handle(UpdateWorkflow request, CancellationToken ct)
    {
        await AppAccess.RequireAsync(policies, currentUser, BuiltInApps.Workflows, ct);
        var workflow = await WorkflowRules.MineAsync(db, currentUser, request.Id, ct);
        await WorkflowPlaces.RequireForwardAsync(db, currentUser, channels, request.Draft, ct);
        await Reactions.RequireUsableAsync(db, policies, currentUser, request.Draft.Emoji ?? "", request.Draft.Start == WorkflowStart.Reaction, ct);
        if (workflow.OwnerId != currentUser.UserId)
        {
            // Nobody writes in another person's name: from here on it posts as the co-owner who changed it, who must be able to post there.
            await GuestRules.RequireMemberAsync(db, currentUser, ct);
            await WorkflowPlaces.RequireMayPostAsync(db, currentUser, channels, workflow.ConversationId, workflow.TeamId, workflow.ChannelId, ct);
            workflow.CoOwnerIds = [.. workflow.CoOwnerIds.Where(id => id != currentUser.UserId), workflow.OwnerId];
            workflow.OwnerId = currentUser.UserId;
        }

        WorkflowRules.Apply(workflow, request.Draft);
        workflow.NextRunAt = WorkflowRules.Next(workflow, clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return await WorkflowRules.ToDtoAsync(db, workflow, ct);
    }
}

public sealed class SetWorkflowCoOwnersHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<SetWorkflowCoOwners, WorkflowDto>
{
    public async Task<WorkflowDto> Handle(SetWorkflowCoOwners request, CancellationToken ct)
    {
        var workflow = await WorkflowRules.MineAsync(db, currentUser, request.Id, ct);
        var wanted = request.UserIds.Where(id => id != workflow.OwnerId).Distinct().ToList();
        var added = wanted.Except(workflow.CoOwnerIds).ToList();
        // Members of the organisation who are in the chat or team it belongs to (one that runs from a message belongs to none).
        var anywhere = workflow.Start == WorkflowStart.Message;
        var allowed = await db.Users.CountAsync(u => added.Contains(u.Id) && !u.IsGuest && u.BotId == null
            && (anywhere || (workflow.ConversationId != null
                ? db.ConversationMembers.Any(m => m.ConversationId == workflow.ConversationId && m.UserId == u.Id && m.LeftAt == null)
                : db.TeamMembers.Any(m => m.TeamId == workflow.TeamId && m.UserId == u.Id))), ct);
        if (wanted.Count > WorkflowRules.MaxCoOwners || allowed != added.Count)
        {
            throw AppException.Conflict("workflow_co_owner_invalid");
        }

        workflow.CoOwnerIds = wanted;
        await db.SaveChangesAsync(ct);
        return await WorkflowRules.ToDtoAsync(db, workflow, ct);
    }
}

public sealed class RunWorkflowHandler(BlueChatDbContext db, ICurrentUser currentUser, IPolicyResolver policies, IMediator mediator, TimeProvider clock)
    : IRequestHandler<RunWorkflow, WorkflowDto>
{
    public async Task<WorkflowDto> Handle(RunWorkflow request, CancellationToken ct)
    {
        await AppAccess.RequireAsync(policies, currentUser, BuiltInApps.Workflows, ct);
        var workflow = await WorkflowRules.MineAsync(db, currentUser, request.Id, ct);
        if (workflow.Start != WorkflowStart.Message || !workflow.Enabled || request.TeamId is null != request.ChannelId is null)
        {
            throw AppException.Conflict("workflow_not_runnable");
        }

        // Posting is refused here as it would be for a message I write: no access, a deleted message, an empty text…
        await WorkflowPlaces.AnswerAsync(mediator, workflow, request.Text ?? workflow.Text, request.RunId, request.ConversationId, request.MessageId,
            request.TeamId, request.ChannelId, ct);
        workflow.LastRunAt = clock.GetUtcNow();
        workflow.FailureCount = 0;
        await db.SaveChangesAsync(ct);
        return await WorkflowRules.ToDtoAsync(db, workflow, ct);
    }
}

public sealed class SetWorkflowEnabledHandler(BlueChatDbContext db, ICurrentUser currentUser, IPolicyResolver policies, TimeProvider clock)
    : IRequestHandler<SetWorkflowEnabled, WorkflowDto>
{
    public async Task<WorkflowDto> Handle(SetWorkflowEnabled request, CancellationToken ct)
    {
        var workflow = await WorkflowRules.MineAsync(db, currentUser, request.Id, ct);
        if (request.Enabled)
        {
            await AppAccess.RequireAsync(policies, currentUser, BuiltInApps.Workflows, ct);
            // Runs missed while it was off are not made up for.
            workflow.NextRunAt = WorkflowRules.Next(workflow, clock.GetUtcNow());
            workflow.FailureCount = 0;
        }

        workflow.Enabled = request.Enabled;
        await db.SaveChangesAsync(ct);
        return await WorkflowRules.ToDtoAsync(db, workflow, ct);
    }
}

public sealed class DeleteWorkflowHandler(BlueChatDbContext db, ICurrentUser currentUser, TimeProvider clock) : IRequestHandler<DeleteWorkflow>
{
    public async Task Handle(DeleteWorkflow request, CancellationToken ct)
    {
        (await WorkflowRules.MineAsync(db, currentUser, request.Id, ct)).DeletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// Notes the workflows a reaction (T-912) or a new message (T-913) starts; <see cref="WorkflowRunner"/> runs them within seconds. What an app
/// or a workflow posted starts none, so two workflows can never keep answering each other.
/// </summary>
public sealed class WorkflowReactions(BlueChatDbContext db, ICurrentUser currentUser, TimeProvider clock) : IMessageChangeListener
{
    public async Task ChangedAsync(StoredMessage message, string changeType, CancellationToken ct)
    {
        if (changeType != "created" || message.Kind != MessageKind.Text || message.Via is not null || message.ByApp || message.BodyText.Length == 0)
        {
            return;
        }

        // Of the chat itself, or of the channel whose post this is.
        var watching = await db.Workflows.AsNoTracking().Where(w => w.Start == WorkflowStart.Keyword && w.Enabled && (w.Anyone || w.OwnerId == message.SenderId)
                && (w.ConversationId == message.ConversationId
                    || (w.ChannelId != null && db.Conversations.Any(c => c.Id == message.ConversationId && c.ChannelId == w.ChannelId))))
            .Select(w => new { w.Id, w.Keywords }).ToListAsync(ct);
        foreach (var workflow in watching.Where(w => WorkflowRules.Mentions(message.BodyText, w.Keywords)))
        {
            await QueueAsync(workflow.Id, message.ConversationId, message.Id, message.SenderId, ct);
        }
    }

    /// <summary><paramref name="channelId"/> for a message in a channel's post, null in a chat.</summary>
    public async Task ReactedAsync(Guid conversationId, Guid? channelId, Guid messageId, string emoji, CancellationToken ct)
    {
        var started = await db.Workflows.AsNoTracking().Where(w => w.Start == WorkflowStart.Reaction && w.Enabled && w.Emoji == emoji
                && (channelId == null ? w.ConversationId == conversationId : w.ChannelId == channelId) && (w.Anyone || w.OwnerId == currentUser.UserId))
            .Select(w => new { w.Id, w.FirstOnly }).ToListAsync(ct);
        foreach (var workflow in started)
        {
            await QueueAsync(workflow.Id, conversationId, messageId, workflow.FirstOnly ? Guid.Empty : currentUser.UserId, ct);
        }
    }

    private Task QueueAsync(Guid workflowId, Guid conversationId, Guid messageId, Guid person, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        return db.Database.ExecuteSqlAsync($"""
            INSERT INTO chat.workflow_runs (id, tenant_id, workflow_id, conversation_id, message_id, reactor_id, created_at, updated_at)
            VALUES ({Guid.CreateVersion7()}, {currentUser.TenantId}, {workflowId}, {conversationId}, {messageId}, {person}, {now}, {now})
            ON CONFLICT DO NOTHING
            """, ct);
    }
}

/// <summary>
/// Runs the workflows that are due (T-911). Rows are claimed with <c>FOR UPDATE SKIP LOCKED</c> and stay locked while they post, so several
/// API nodes never run one twice; the message's client id comes from the workflow and the planned time, so a run repeated after a crash
/// replays instead of posting again. Each run acts as the owner, who must still be allowed to post there.
/// </summary>
public sealed class WorkflowRunner(BlueChatDbContext db, IServiceScopeFactory scopes, ILogger<WorkflowRunner> log)
{
    public const int BatchSize = 50;

    private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(1);

    public async Task<int> RunDueAsync(DateTimeOffset now, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var due = await db.Workflows.FromSql($"""
                SELECT * FROM chat.workflows
                WHERE deleted_at IS NULL AND enabled AND next_run_at <= {now} AND (retry_at IS NULL OR retry_at <= {now})
                ORDER BY next_run_at
                LIMIT {BatchSize}
                FOR UPDATE SKIP LOCKED
                """).IgnoreQueryFilters().ToListAsync(ct);
        foreach (var workflow in due)
        {
            if (now - workflow.NextRunAt <= WorkflowRules.Lateness)
            {
                try
                {
                    Ran(workflow, await PostAsync(workflow, null, ct), now);
                }
                catch (Exception error) when (error is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    // Database or network: the same run again shortly, without holding up the others.
                    log.LogError(error, "Workflow {WorkflowId} could not run", workflow.Id);
                    workflow.RetryAt = now + RetryDelay;
                    continue;
                }
            }

            workflow.RetryAt = null;
            workflow.NextRunAt = WorkflowRules.Next(workflow, now);
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return due.Count;
    }

    private static void Ran(Workflow workflow, string? failure, DateTimeOffset now)
    {
        workflow.LastRunAt = now;
        workflow.FailureCount = failure is null ? 0 : workflow.FailureCount + 1;
        workflow.Enabled = workflow.Enabled && workflow.FailureCount < WorkflowRules.FailuresBeforeOff;
    }

    /// <summary>Runs what reactions started (T-912), oldest first; one of a workflow deleted or turned off meanwhile is dropped.</summary>
    public async Task<int> RunReactionsAsync(DateTimeOffset now, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var runs = await db.WorkflowRuns.FromSql($"""
                SELECT * FROM chat.workflow_runs
                WHERE deleted_at IS NULL AND ran_at IS NULL
                ORDER BY created_at
                LIMIT {BatchSize}
                FOR UPDATE SKIP LOCKED
                """).IgnoreQueryFilters().ToListAsync(ct);
        var ids = runs.Select(r => r.WorkflowId).Distinct().ToList();
        var workflows = await db.Workflows.IgnoreQueryFilters().Where(w => ids.Contains(w.Id) && w.DeletedAt == null).ToDictionaryAsync(w => w.Id, ct);
        foreach (var run in runs)
        {
            if (workflows.TryGetValue(run.WorkflowId, out var workflow) && workflow.Enabled && workflow.Start != WorkflowStart.Schedule
                && now - run.CreatedAt <= WorkflowRules.Lateness)
            {
                try
                {
                    Ran(workflow, await PostAsync(workflow, run, ct), now);
                }
                catch (Exception error) when (error is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    // Database or network: tried again at the next pass, for up to an hour.
                    log.LogError(error, "Workflow {WorkflowId} could not run", run.WorkflowId);
                    continue;
                }
            }

            run.RanAt = now;
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return runs.Count(r => r.RanAt is not null);
    }

    /// <summary>Null when posted, otherwise the code of what stopped it. <paramref name="run"/>: the reaction that started it.</summary>
    private async Task<string?> PostAsync(Workflow workflow, WorkflowRun? run, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        if (await scope.ServiceProvider.GetRequiredService<JobIdentity>().ActAsAsync(workflow.TenantId, workflow.OwnerId, ct) != ResolveFailure.None)
        {
            return "user_locked";
        }

        try
        {
            await AppAccess.RequireAsync(scope.ServiceProvider.GetRequiredService<IPolicyResolver>(), scope.ServiceProvider.GetRequiredService<ICurrentUser>(),
                BuiltInApps.Workflows, ct);
            var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
            if (run is not null)
            {
                await WorkflowPlaces.AnswerAsync(mediator, workflow, workflow.Text, run.Id, run.ConversationId, run.MessageId, workflow.TeamId, workflow.ChannelId, ct);
                return null;
            }

            var id = RunId(workflow.Id, workflow.NextRunAt);
            if (workflow.ConversationId is { } chat)
            {
                await mediator.Send(new SendMessage(chat, id, workflow.Text, MessageImportance.Normal, Via: workflow.Name), ct);
            }
            else
            {
                await mediator.Send(new CreateChannelPost(workflow.TeamId!.Value, workflow.ChannelId!.Value, id, null, workflow.Text, null, Via: workflow.Name), ct);
            }

            return null;
        }
        catch (AppException error)
        {
            log.LogInformation("Workflow {WorkflowId} was refused: {Code}", workflow.Id, error.Code);
            return error.Code;
        }
    }

    private static Guid RunId(Guid workflow, DateTimeOffset at)
    {
        Span<byte> bytes = stackalloc byte[24];
        workflow.TryWriteBytes(bytes);
        BitConverter.TryWriteBytes(bytes[16..], at.UtcTicks);
        return new Guid(SHA256.HashData(bytes).AsSpan(0, 16));
    }
}

/// <summary>Runs <see cref="WorkflowRunner"/> every few seconds in the API process.</summary>
public sealed class WorkflowWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<WorkflowWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5), clock);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var runner = scope.ServiceProvider.GetRequiredService<WorkflowRunner>();
                while (await runner.RunReactionsAsync(clock.GetUtcNow(), stoppingToken) == WorkflowRunner.BatchSize
                    || await runner.RunDueAsync(clock.GetUtcNow(), stoppingToken) == WorkflowRunner.BatchSize)
                {
                    // A full batch means more may be due; keep going before sleeping.
                }
            }
            catch (Exception error) when (error is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                log.LogError(error, "Workflow pass failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
