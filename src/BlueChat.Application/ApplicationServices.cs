using BlueChat.Application.Common;
using BlueChat.Application.Features.Chat;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace BlueChat.Application;

public static class ApplicationServices
{
    public static IServiceCollection AddBlueChatApplication(this IServiceCollection services)
    {
        services.AddMediatR(c =>
        {
            c.RegisterServicesFromAssembly(typeof(ApplicationServices).Assembly);
            c.AddOpenBehavior(typeof(ValidationBehavior<,>));
            c.AddOpenBehavior(typeof(ChannelThreadGuard<,>));
            c.AddOpenBehavior(typeof(NameMaskBehavior<,>));
            c.AddOpenBehavior(typeof(MeetingChangedBehavior<,>));
        });
        services.AddValidatorsFromAssembly(typeof(ApplicationServices).Assembly, includeInternalTypes: true);
        services.AddScoped<ChatListEvents>();
        services.AddScoped<BlueChat.Application.Features.Files.FilesZipWriter>();
        services.AddScoped<BlueChat.Application.Features.Calls.GuestChats>();
        services.AddScoped<BlueChat.Application.Features.Calls.RewindAccess>();
        services.AddScoped<BlueChat.Application.Features.Calls.OutsiderChats>();
        services.AddScoped<BlueChat.Application.Features.Teams.TeamAccess>();
        services.AddScoped<BlueChat.Application.Features.Teams.OrgWideTeams>();
        services.AddScoped<BlueChat.Infrastructure.Identity.IDirectoryListener>(sp => sp.GetRequiredService<BlueChat.Application.Features.Teams.OrgWideTeams>());
        services.AddScoped<BlueChat.Application.Features.Teams.GroupTeams>();
        services.AddScoped<BlueChat.Infrastructure.Identity.IDirectoryListener>(sp => sp.GetRequiredService<BlueChat.Application.Features.Teams.GroupTeams>());
        services.AddScoped<BlueChat.Application.Features.Admin.BarrierEnforcement>();
        services.AddScoped<BlueChat.Application.Features.Polls.PollAccess>();
        services.AddScoped<BlueChat.Application.Features.Calls.CallAccess>();
        services.AddScoped<BlueChat.Application.Features.Me.DelegatorSettingsAccess>();
        services.AddScoped<BlueChat.Application.Features.Meetings.SharedCalendarEditor>();
        services.AddScoped<BlueChat.Infrastructure.Calls.IParkedCallRinger, BlueChat.Application.Features.Calls.ParkedCallRinger>();
        services.AddScoped<BlueChat.Application.Features.Calls.MeetingRooms>();
        services.AddScoped<BlueChat.Application.Features.Meetings.NameMasks>();
        services.AddScoped<BlueChat.Application.Features.Meetings.RoomBookings>();
        services.AddScoped<BlueChat.Application.Features.Meetings.DeskList>();
        services.AddScoped<BlueChat.Application.Features.Meetings.RoomReleases>();
        services.AddScoped<BlueChat.Application.Features.Meetings.RoomReleaseStep>();
        services.AddScoped<BlueChat.Infrastructure.Chat.ISenderMask, BlueChat.Application.Features.Meetings.MeetingSenderMask>();
        services.AddScoped<BlueChat.Application.Features.Calls.MeetingModeration>();
        services.AddScoped<BlueChat.Application.Features.Meetings.MeetingAccess>();
        services.AddScoped<BlueChat.Application.Features.Meetings.MeetingNotePeople>();
        services.AddScoped<BlueChat.Application.Features.Chat.ChatNotePage>();
        services.AddScoped<BlueChat.Application.Features.Meetings.MeetingNoteWriter>();
        services.AddScoped<BlueChat.Application.Features.Meetings.MeetingAgenda>();
        services.AddScoped<BlueChat.Application.Features.Meetings.MeetingCodes>();
        services.AddScoped<BlueChat.Application.Features.Meetings.WebinarLookup>();
        services.AddScoped<BlueChat.Application.Features.Meetings.WebinarRecordingAccess>();
        services.AddScoped<BlueChat.Application.Features.Meetings.ExternalMeetingJoins>();
        services.AddScoped<BlueChat.Application.Features.Chat.SupervisedChats>();
        services.AddScoped<BlueChat.Infrastructure.Calls.IRecordingContinuation, BlueChat.Application.Features.Calls.RecordingContinuation>();
        services.AddScoped<BlueChat.Application.Features.Calls.CallPlacement>();
        services.AddScoped<BlueChat.Application.Features.Meetings.WebinarRegistrations>();
        services.AddScoped<BlueChat.Application.Features.Meetings.ExternalPresenters>();
        services.AddScoped<BlueChat.Application.Features.Meetings.WebinarReminders>();
        services.AddScoped<BlueChat.Application.Features.Apps.WorkflowRunner>();
        services.AddScoped<BlueChat.Application.Features.Apps.WorkflowReactions>();
        services.AddScoped<BlueChat.Infrastructure.Chat.IMessageChangeListener>(sp => sp.GetRequiredService<BlueChat.Application.Features.Apps.WorkflowReactions>());
        services.AddScoped<BlueChat.Application.Features.Meetings.MeetingQuestions>();
        services.AddScoped<BlueChat.Application.Features.Polls.MeetingPollDrafts>();
        services.AddScoped<BlueChat.Application.Features.Meetings.MeetingOccurrences>();
        services.AddScoped<BlueChat.Application.Features.Meetings.FollowingOccurrences>();
        services.AddScoped<BlueChat.Application.Features.Meetings.InvitationAnswers>();
        services.AddScoped<BlueChat.Application.Features.Meetings.Breakouts>();
        services.AddScoped<BlueChat.Application.Features.Meetings.BreakoutTimers>();
        services.AddScoped<Features.Presence.PresenceService>();
        services.AddScoped<BlueChat.Application.Features.Admin.DeviceUsage>();
        services.AddScoped<BlueChat.Application.Features.Admin.NetworkSites>();
        services.AddScoped<BlueChat.Application.Features.Teams.ChannelPostAccess>();
        services.AddScoped<BlueChat.Application.Features.Teams.ScheduledPosts>();
        services.AddScoped<BlueChat.Infrastructure.Chat.IScheduledPostSender, BlueChat.Application.Features.Teams.ScheduledPostSender>();
        services.AddScoped<BlueChat.Application.Features.Teams.ChannelEmails>();
        services.AddScoped<BlueChat.Application.Features.Apps.OutgoingWebhookTrigger>();
        services.AddScoped<BlueChat.Application.Features.Apps.OutgoingWebhookDispatch>();
        services.AddSingleton<BlueChat.Application.Features.Apps.OutgoingWebhookSignal>();
        services.AddScoped<BlueChat.Application.Features.Chat.ExternalChatRelay>();
        services.AddScoped<BlueChat.Application.Features.Chat.ExternalChatDispatch>();
        services.AddSingleton<BlueChat.Application.Features.Chat.ExternalChatSignal>();
        services.AddScoped<BlueChat.Application.Features.Apps.SubscriptionAddresses>();
        services.AddScoped<BlueChat.Infrastructure.Chat.IMessageChangeListener, BlueChat.Application.Features.Apps.ChangeSubscriptionListener>();
        services.AddScoped<BlueChat.Application.Features.Apps.ChangeNotificationDispatch>();
        services.AddScoped<BlueChat.Application.Features.Chat.MessageReminderSweep>();
        services.AddScoped<BlueChat.Application.Features.Teams.TeamExpirySweep>();
        services.AddScoped<BlueChat.Application.Features.Teams.TeamExpiryStep>();
        services.AddScoped<BlueChat.Application.Features.Chat.MessageReminderTeller>();
        services.AddScoped<BlueChat.Application.Features.Apps.PresenceChangeWatch>();
        services.AddSingleton<BlueChat.Application.Features.Apps.ChangeNotificationSignal>();
        services.AddScoped<BlueChat.Infrastructure.Chat.IMessageChangeListener, BlueChat.Application.Features.Apps.BotMessageListener>();
        services.AddScoped<BlueChat.Application.Features.Apps.BotActivityDispatch>();
        services.AddScoped<BlueChat.Application.Features.Apps.BotPlaces>();
        services.AddSingleton<BlueChat.Application.Features.Apps.BotActivitySignal>();
        services.AddScoped<BlueChat.Application.Features.Teams.PrivateChannelAccess>();
        services.AddScoped<BlueChat.Application.Features.Teams.ExternalTeamShareList>();
        services.AddScoped<BlueChat.Application.Features.Teams.ExternalChannelPolicies>();
        services.AddScoped<BlueChat.Application.Features.Chat.ExternalChatRestrictions>();
        services.AddScoped<BlueChat.Application.Features.Meetings.ExternalInvitees>();
        services.AddScoped<BlueChat.Application.Features.Teams.ExternalTeamMemberships>();
        services.AddScoped<BlueChat.Application.Features.Teams.TeamTagAccess>();
        services.AddScoped<ReadReceipts>();
        return services;
    }
}
