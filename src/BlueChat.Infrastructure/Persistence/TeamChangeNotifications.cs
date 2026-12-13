using BlueChat.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace BlueChat.Infrastructure.Persistence;

/// <summary>
/// Queues change notifications for team membership (Graph <c>/teams/{id}/members</c>, <c>/teams/getAllMembers</c>; docs/00 D90) in the same
/// save as the change itself, whichever handler makes it: a member added (created), removed or leaving (deleted), or given another role
/// (updated). Channels the same way (Graph <c>/teams/{id}/channels</c>, <c>/teams/getAllChannels</c>): created (or restored), renamed or
/// described anew (updated), deleted. The notification worker delivers them.
/// </summary>
public sealed class TeamChangeNotifications(TimeProvider clock) : SaveChangesInterceptor
{
    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        if (eventData.Context is BlueChatDbContext db)
        {
            await QueueAsync(db, cancellationToken);
        }

        return result;
    }

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        if (eventData.Context is BlueChatDbContext db)
        {
            QueueAsync(db, CancellationToken.None).GetAwaiter().GetResult();
        }

        return result;
    }

    private async Task QueueAsync(BlueChatDbContext db, CancellationToken ct)
    {
        var changes = new List<(Guid Team, Guid User, string ChangeType)>();
        foreach (var entry in db.ChangeTracker.Entries<TeamMember>())
        {
            var member = entry.Entity;
            switch (entry.State)
            {
                case EntityState.Added when member.DeletedAt is null:
                    changes.Add((member.TeamId, member.UserId, "created"));
                    break;
                case EntityState.Modified when entry.Property(m => m.DeletedAt).IsModified && entry.Property(m => m.DeletedAt).OriginalValue is null
                                               && member.DeletedAt is not null:
                    changes.Add((member.TeamId, member.UserId, "deleted"));
                    break;
                case EntityState.Modified when member.DeletedAt is null && entry.Property(m => m.Role).IsModified
                                               && !Equals(entry.Property(m => m.Role).OriginalValue, member.Role):
                    changes.Add((member.TeamId, member.UserId, "updated"));
                    break;
            }
        }

        var channels = new List<(Guid Team, Guid Channel, string ChangeType)>();
        foreach (var entry in db.ChangeTracker.Entries<Channel>())
        {
            var channel = entry.Entity;
            var deleted = entry.Property(c => c.DeletedAt);
            switch (entry.State)
            {
                case EntityState.Added when channel.DeletedAt is null:
                    channels.Add((channel.TeamId, channel.Id, "created"));
                    break;
                case EntityState.Modified when deleted.IsModified && deleted.OriginalValue is null && channel.DeletedAt is not null:
                    channels.Add((channel.TeamId, channel.Id, "deleted"));
                    break;
                case EntityState.Modified when deleted.IsModified && deleted.OriginalValue is not null && channel.DeletedAt is null:
                    channels.Add((channel.TeamId, channel.Id, "created"));
                    break;
                case EntityState.Modified when channel.DeletedAt is null
                                               && ((entry.Property(c => c.Name).IsModified && entry.Property(c => c.Name).OriginalValue != channel.Name)
                                                   || (entry.Property(c => c.Description).IsModified && entry.Property(c => c.Description).OriginalValue != channel.Description)):
                    channels.Add((channel.TeamId, channel.Id, "updated"));
                    break;
            }
        }

        foreach (var entry in db.ChangeTracker.Entries<Team>())
        {
            var team = entry.Entity;
            var deleted = entry.Property(t => t.DeletedAt);
            var changeType = entry.State switch
            {
                EntityState.Added when team.DeletedAt is null => "created",
                EntityState.Modified when deleted.IsModified && deleted.OriginalValue is null && team.DeletedAt is not null => "deleted",
                EntityState.Modified when team.DeletedAt is null && entry.Properties.Any(p => p.IsModified
                    && p.Metadata.Name is nameof(Team.Name) or nameof(Team.Description) or nameof(Team.Visibility) or nameof(Team.ArchivedAt) or nameof(Team.Settings)
                    or nameof(Team.DeletedAt) && !Equals(p.OriginalValue, p.CurrentValue)) => "updated",
                _ => null,
            };
            if (changeType is not null)
            {
                channels.Add((team.Id, Guid.Empty, changeType));
            }
        }

        if (channels.Count > 0)
        {
            await QueueChannelsAsync(db, channels, ct);
        }

        var inChannels = new List<(Guid Team, Guid Channel, Guid User, string ChangeType)>();
        foreach (var entry in db.ChangeTracker.Entries<ChannelMember>())
        {
            var member = entry.Entity;
            var deleted = entry.Property(m => m.DeletedAt);
            var changeType = entry.State switch
            {
                EntityState.Added when member.DeletedAt is null => "created",
                EntityState.Modified when deleted.IsModified && deleted.OriginalValue is null && member.DeletedAt is not null => "deleted",
                EntityState.Modified when member.DeletedAt is null && entry.Property(m => m.Role).IsModified
                    && !Equals(entry.Property(m => m.Role).OriginalValue, member.Role) => "updated",
                _ => null,
            };
            if (changeType is not null)
            {
                inChannels.Add((member.TeamId, member.ChannelId, member.UserId, changeType));
            }
        }

        if (inChannels.Count > 0)
        {
            await QueueChannelMembersAsync(db, inChannels, ct);
        }

        var chats = new List<(Guid Chat, string ChangeType)>();
        foreach (var entry in db.ChangeTracker.Entries<Conversation>())
        {
            var chat = entry.Entity;
            if (chat.Type == ConversationType.ChannelThread || chat.DeletedAt is not null)
            {
                continue;
            }

            if (entry.State == EntityState.Added)
            {
                chats.Add((chat.Id, "created"));
            }
            else if (entry.State == EntityState.Modified && entry.Properties.Any(p => p.IsModified
                         && p.Metadata.Name is nameof(Conversation.Title) or nameof(Conversation.AvatarKey) && !Equals(p.OriginalValue, p.CurrentValue)))
            {
                chats.Add((chat.Id, "updated"));
            }
        }

        if (chats.Count > 0)
        {
            await QueueChatsAsync(db, chats, ct);
        }

        // A person's own view of a chat: hidden, or read further (notifyOnUserSpecificProperties).
        var views = db.ChangeTracker.Entries<ConversationMember>().Where(e => e.State == EntityState.Modified && e.Entity.LeftAt is null
                && ((e.Property(m => m.Hidden).IsModified && e.Entity.Hidden && !e.Property(m => m.Hidden).OriginalValue)
                    || (e.Property(m => m.LastReadSequence).IsModified && e.Entity.LastReadSequence > e.Property(m => m.LastReadSequence).OriginalValue)))
            .Select(e => (e.Entity.ConversationId, e.Entity.UserId)).Distinct().ToList();
        if (views.Count > 0)
        {
            await QueueViewpointsAsync(db, views, ct);
        }

        var shares = new List<(Guid Tenant, Guid Team, Guid Channel, Guid Shared, string ChangeType)>();
        foreach (var entry in db.ChangeTracker.Entries<ChannelShare>())
        {
            if (ShareChange(entry.State, entry.Property(s => s.Status), entry.Property(s => s.DeletedAt)) is { } change)
            {
                shares.Add((entry.Entity.TenantId, entry.Entity.TeamId, entry.Entity.ChannelId, entry.Entity.SharedWithTeamId, change));
            }
        }

        foreach (var entry in db.ChangeTracker.Entries<ChannelExternalShare>())
        {
            if (entry.Entity.PartnerTeamId is { } partnerTeam
                && ShareChange(entry.State, entry.Property(s => s.Status), entry.Property(s => s.DeletedAt)) is { } change)
            {
                shares.Add((entry.Entity.TenantId, entry.Entity.TeamId, entry.Entity.ChannelId, partnerTeam, change));
            }
        }

        if (shares.Count > 0)
        {
            await QueueSharesAsync(db, shares, ct);
        }

        var ready = db.ChangeTracker.Entries<Recording>().Where(e => e.State == EntityState.Modified && e.Entity.Status == RecordingStatus.Ready
            && e.Property(r => r.Status).IsModified && !Equals(e.Property(r => r.Status).OriginalValue, RecordingStatus.Ready)).Select(e => e.Entity).ToList();
        foreach (var recording in ready)
        {
            await QueueRecordingAsync(db, recording, ct);
        }

        await QueueMeetingCallEventsAsync(db, ct);

        if (changes.Count == 0)
        {
            return;
        }

        var now = clock.GetUtcNow();
        var teams = changes.Select(c => c.Team).Distinct().ToList();
        var subscriptions = await db.ChangeSubscriptions.AsNoTracking()
            .Where(s => s.Members && !s.ChannelObjects && s.ExpiresAt > now && s.ConversationId == null
                && ((s.TeamId != null && teams.Contains(s.TeamId.Value)) || (s.UserId == null && s.AllChannels)))
            .Select(s => new { s.Id, s.TenantId, s.TeamId, s.ChangeTypes }).ToListAsync(ct);
        foreach (var s in subscriptions)
        {
            var types = s.ChangeTypes.Split(',');
            foreach (var change in changes.Where(c => (s.TeamId is null || c.Team == s.TeamId) && types.Contains(c.ChangeType)).Distinct())
            {
                db.ChangeNotifications.Add(new ChangeNotification
                {
                    TenantId = s.TenantId, SubscriptionId = s.Id, ChangeType = change.ChangeType, Resource = $"/teams/{change.Team}/members/{change.User}",
                    MemberUserId = change.User, DueAt = now,
                });
            }
        }
    }

    private async Task QueueChannelsAsync(BlueChatDbContext db, List<(Guid Team, Guid Channel, string ChangeType)> channels, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var teams = channels.Select(c => c.Team).Distinct().ToList();
        // Channel.Empty stands for the team itself.
        var subscriptions = await db.ChangeSubscriptions.AsNoTracking()
            .Where(s => (s.ChannelObjects || s.TeamObjects) && !s.Members && s.ExpiresAt > now
                && ((s.TeamId != null && teams.Contains(s.TeamId.Value)) || (s.UserId == null && s.AllChannels)))
            .Select(s => new { s.Id, s.TenantId, s.TeamId, s.ChangeTypes, s.TeamObjects }).ToListAsync(ct);
        foreach (var s in subscriptions)
        {
            var types = s.ChangeTypes.Split(',');
            foreach (var change in channels.Where(c => (s.TeamId is null || c.Team == s.TeamId) && (c.Channel == Guid.Empty) == s.TeamObjects
                         && types.Contains(c.ChangeType)).Distinct())
            {
                db.ChangeNotifications.Add(new ChangeNotification
                {
                    TenantId = s.TenantId, SubscriptionId = s.Id, ChangeType = change.ChangeType,
                    Resource = s.TeamObjects ? $"/teams/{change.Team}" : $"/teams/{change.Team}/channels/{change.Channel}",
                    MessageId = s.TeamObjects ? change.Team : change.Channel, DueAt = now,
                });
            }
        }
    }

    private async Task QueueChannelMembersAsync(BlueChatDbContext db, List<(Guid Team, Guid Channel, Guid User, string ChangeType)> changes, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var teams = changes.Select(c => c.Team).Distinct().ToList();
        var subscriptions = await db.ChangeSubscriptions.AsNoTracking()
            .Where(s => s.Members && s.ChannelObjects && s.ExpiresAt > now && ((s.TeamId != null && teams.Contains(s.TeamId.Value)) || (s.UserId == null && s.AllChannels)))
            .Select(s => new { s.Id, s.TenantId, s.TeamId, s.ChangeTypes }).ToListAsync(ct);
        foreach (var s in subscriptions)
        {
            var types = s.ChangeTypes.Split(',');
            foreach (var change in changes.Where(c => (s.TeamId is null || c.Team == s.TeamId) && types.Contains(c.ChangeType)).Distinct())
            {
                db.ChangeNotifications.Add(new ChangeNotification
                {
                    TenantId = s.TenantId, SubscriptionId = s.Id, ChangeType = change.ChangeType,
                    Resource = $"/teams/{change.Team}/channels/{change.Channel}/members/{change.User}", MemberUserId = change.User, DueAt = now,
                });
            }
        }
    }

    /// <summary>Chats themselves (Graph <c>/chats</c>, <c>/chats/{id}</c>, <c>/users/{id}/chats</c>): whether a person is in the chat is
    /// checked when it is delivered.</summary>
    private async Task QueueChatsAsync(BlueChatDbContext db, List<(Guid Chat, string ChangeType)> chats, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var ids = chats.Select(c => c.Chat).ToList();
        var subscriptions = await db.ChangeSubscriptions.AsNoTracking()
            .Where(s => s.ChatObjects && s.ExpiresAt > now && (s.AllChats || (s.ConversationId != null && ids.Contains(s.ConversationId.Value))))
            .Select(s => new { s.Id, s.TenantId, s.ConversationId, s.ChangeTypes }).ToListAsync(ct);
        foreach (var s in subscriptions)
        {
            var types = s.ChangeTypes.Split(',');
            foreach (var change in chats.Where(c => (s.ConversationId is null || c.Chat == s.ConversationId) && types.Contains(c.ChangeType)).Distinct())
            {
                db.ChangeNotifications.Add(new ChangeNotification
                {
                    TenantId = s.TenantId, SubscriptionId = s.Id, ChangeType = change.ChangeType, Resource = $"/chats/{change.Chat}", MessageId = change.Chat,
                    DueAt = now,
                });
            }
        }
    }

    /// <summary>A recording just ready (Graph <c>…/getAllRecordings</c>, <c>/communications/onlineMeetings/{id}/recordings</c>): created.</summary>
    private async Task QueueRecordingAsync(BlueChatDbContext db, Recording recording, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var meeting = await db.Meetings.IgnoreQueryFilters().AsNoTracking()
            .Where(m => m.ConversationId == recording.ConversationId && m.TenantId == recording.TenantId && m.DeletedAt == null)
            .Select(m => new { m.Id, m.OrganizerId }).FirstOrDefaultAsync(ct);
        var adhoc = meeting is null;
        var organiser = meeting?.OrganizerId ?? recording.StartedBy;
        var meetingId = meeting?.Id;
        var subscriptions = await db.ChangeSubscriptions.IgnoreQueryFilters().AsNoTracking()
            .Where(s => s.TenantId == recording.TenantId && s.DeletedAt == null && s.Recordings && s.ExpiresAt > now && s.AdhocCalls == adhoc
                && (s.MeetingId == null || s.MeetingId == meetingId) && (s.OrganiserId == null || s.OrganiserId == organiser))
            .Select(s => new { s.Id, s.ChangeTypes }).ToListAsync(ct);
        var resource = adhoc
            ? $"/users/{organiser}/adhocCalls/{recording.CallId}/recordings/{recording.Id}"
            : $"/users/{organiser}/onlineMeetings/{meetingId}/recordings/{recording.Id}";
        foreach (var s in subscriptions.Where(s => s.ChangeTypes.Split(',').Contains("created")))
        {
            db.ChangeNotifications.Add(new ChangeNotification
            {
                TenantId = recording.TenantId, SubscriptionId = s.Id, ChangeType = "created", Resource = resource, MessageId = recording.Id, DueAt = now,
            });
        }
    }

    /// <summary>
    /// A meeting's call events (Graph <c>…/meetingCallEvents</c>, docs/00 D90): callStarted when a call starts in the meeting's chat,
    /// callEnded when it ends, rosterUpdated when someone comes into the room, leaves it, or waits in the lobby (<c>participants@delta</c>,
    /// with <c>removedState</c> for who left). Each event is fixed as it happened.
    /// </summary>
    private async Task QueueMeetingCallEventsAsync(BlueChatDbContext db, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var events = new List<(Guid Call, Guid Chat, string Type, (Guid User, bool Lobby, bool Left)? Person)>();
        foreach (var entry in db.ChangeTracker.Entries<Call>())
        {
            if (entry.State == EntityState.Added)
            {
                events.Add((entry.Entity.Id, entry.Entity.ConversationId, "callStarted", null));
            }
            else if (entry.State == EntityState.Modified && entry.Entity.State == CallState.Ended && entry.Property(c => c.State).IsModified
                     && !Equals(entry.Property(c => c.State).OriginalValue, CallState.Ended))
            {
                events.Add((entry.Entity.Id, entry.Entity.ConversationId, "callEnded", null));
            }
        }

        var roster = new List<(Guid Call, Guid User, bool Lobby, bool Left)>();
        foreach (var entry in db.ChangeTracker.Entries<CallAttendance>())
        {
            if (entry.State == EntityState.Added && entry.Entity.LeftAt is null)
            {
                roster.Add((entry.Entity.CallId, entry.Entity.UserId, false, false));
            }
            else if (entry.State == EntityState.Modified && entry.Entity.LeftAt is not null && entry.Property(a => a.LeftAt).IsModified
                     && entry.Property(a => a.LeftAt).OriginalValue is null)
            {
                roster.Add((entry.Entity.CallId, entry.Entity.UserId, false, true));
            }
        }

        foreach (var entry in db.ChangeTracker.Entries<CallParticipant>())
        {
            var wasInLobby = entry.State == EntityState.Modified && entry.Property(p => p.Response).IsModified
                && Equals(entry.Property(p => p.Response).OriginalValue, CallResponse.Lobby);
            if (entry.Entity.Response == CallResponse.Lobby && (entry.State == EntityState.Added
                    || (entry.State == EntityState.Modified && entry.Property(p => p.Response).IsModified && !wasInLobby)))
            {
                roster.Add((entry.Entity.CallId, entry.Entity.UserId, true, false));
            }
            else if (wasInLobby && entry.Entity.Response != CallResponse.Admitted)
            {
                // Turned away or gone from the lobby; one let in is told when they come into the room.
                roster.Add((entry.Entity.CallId, entry.Entity.UserId, true, true));
            }
        }

        if (roster.Count > 0)
        {
            var callIds = roster.Select(r => r.Call).Distinct().ToList();
            var known = events.ToDictionary(e => e.Call, e => e.Chat);
            var chats = await db.Calls.IgnoreQueryFilters().AsNoTracking().Where(c => callIds.Contains(c.Id))
                .Select(c => new { c.Id, c.ConversationId }).ToDictionaryAsync(c => c.Id, c => c.ConversationId, ct);
            foreach (var r in roster)
            {
                if (chats.TryGetValue(r.Call, out var chat) || known.TryGetValue(r.Call, out chat))
                {
                    events.Add((r.Call, chat, "rosterUpdated", (r.User, r.Lobby, r.Left)));
                }
            }
        }

        if (events.Count == 0)
        {
            return;
        }

        var chatIds = events.Select(e => e.Chat).Distinct().ToList();
        var meetings = await db.Meetings.IgnoreQueryFilters().AsNoTracking().Where(m => chatIds.Contains(m.ConversationId) && m.DeletedAt == null)
            .Select(m => new { m.Id, m.ConversationId, m.TenantId }).ToListAsync(ct);
        if (meetings.Count == 0)
        {
            return;
        }

        var meetingIds = meetings.Select(m => m.Id).ToList();
        var subscriptions = await db.ChangeSubscriptions.IgnoreQueryFilters().AsNoTracking()
            .Where(s => s.MeetingCalls && s.DeletedAt == null && s.ExpiresAt > now && s.MeetingId != null && meetingIds.Contains(s.MeetingId.Value))
            .Select(s => new { s.Id, s.TenantId, s.MeetingId, s.Resource }).ToListAsync(ct);
        if (subscriptions.Count == 0)
        {
            return;
        }

        var people = events.Where(e => e.Person is not null).Select(e => e.Person!.Value.User).Distinct().ToList();
        var users = await db.Users.IgnoreQueryFilters().AsNoTracking().Where(u => people.Contains(u.Id))
            .Select(u => new { u.Id, u.DisplayName, u.TenantId, u.ExternalTenantId }).ToDictionaryAsync(u => u.Id, ct);
        var tenantIds = meetings.Select(m => m.TenantId).Concat(users.Values.Where(u => u.ExternalTenantId != null).Select(u => u.ExternalTenantId!.Value))
            .Distinct().ToList();
        var tenants = await db.Tenants.IgnoreQueryFilters().AsNoTracking().Where(t => tenantIds.Contains(t.Id))
            .ToDictionaryAsync(t => t.Id, t => t.BlueIdTenantId, ct);
        foreach (var e in events)
        {
            foreach (var meeting in meetings.Where(m => m.ConversationId == e.Chat))
            {
                foreach (var s in subscriptions.Where(s => s.MeetingId == meeting.Id && s.TenantId == meeting.TenantId))
                {
                    var id = Guid.CreateVersion7();
                    var data = new System.Text.Json.Nodes.JsonObject
                    {
                        ["@odata.type"] = "#microsoft.graph.callEvent", ["id"] = id.ToString(), ["eventType"] = e.Type,
                        ["eventDateTime"] = now.ToString("O", System.Globalization.CultureInfo.InvariantCulture), ["callId"] = e.Call.ToString(),
                    };
                    if (e.Person is { } person)
                    {
                        var user = users.GetValueOrDefault(person.User);
                        var participant = new System.Text.Json.Nodes.JsonObject
                        {
                            ["id"] = person.User.ToString(), ["isInLobby"] = person.Lobby,
                            ["info"] = new System.Text.Json.Nodes.JsonObject
                            {
                                ["identity"] = new System.Text.Json.Nodes.JsonObject
                                {
                                    ["user"] = new System.Text.Json.Nodes.JsonObject
                                    {
                                        ["id"] = person.User.ToString(), ["displayName"] = user?.DisplayName,
                                        // A person of another organisation is named with their own organisation.
                                        ["tenantId"] = tenants.GetValueOrDefault(user?.ExternalTenantId ?? meeting.TenantId),
                                    },
                                },
                            },
                        };
                        if (person.Left)
                        {
                            participant["removedState"] = new System.Text.Json.Nodes.JsonObject
                            {
                                ["reason"] = person.Lobby ? "Participant has entered an inactive state in the roster." : "Participant has left the meeting call.",
                            };
                        }

                        data["participants@delta"] = new System.Text.Json.Nodes.JsonArray(participant);
                    }

                    db.ChangeNotifications.Add(new ChangeNotification
                    {
                        Id = id, TenantId = meeting.TenantId, SubscriptionId = s.Id, ChangeType = "updated", Resource = s.Resource, MessageId = id,
                        EventData = data.ToJsonString(), DueAt = now,
                    });
                }
            }
        }
    }

    private async Task QueueViewpointsAsync(BlueChatDbContext db, List<(Guid Chat, Guid User)> views, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var people = views.Select(v => v.User).Distinct().ToList();
        var subscriptions = await db.ChangeSubscriptions.AsNoTracking()
            .Where(s => s.UserSpecific && s.ExpiresAt > now && s.UserId != null && people.Contains(s.UserId.Value))
            .Select(s => new { s.Id, s.TenantId, s.UserId, s.ConversationId, s.ChangeTypes }).ToListAsync(ct);
        foreach (var s in subscriptions.Where(s => s.ChangeTypes.Split(',').Contains("updated")))
        {
            foreach (var (chat, _) in views.Where(v => v.User == s.UserId && (s.ConversationId is null || s.ConversationId == v.Chat)))
            {
                db.ChangeNotifications.Add(new ChangeNotification
                {
                    TenantId = s.TenantId, SubscriptionId = s.Id, ChangeType = "updated", Resource = $"/chats/{chat}", MessageId = chat, DueAt = now,
                });
            }
        }
    }

    /// <summary>A share becoming active is "created"; an active one ending (deleted, or no longer active) is "deleted".</summary>
    private static string? ShareChange(EntityState state, Microsoft.EntityFrameworkCore.ChangeTracking.PropertyEntry<ChannelShare, ChannelShareStatus> status,
        Microsoft.EntityFrameworkCore.ChangeTracking.PropertyEntry<ChannelShare, DateTimeOffset?> deleted) =>
        ShareChange(state, status.CurrentValue, status.OriginalValue, status.IsModified, deleted.CurrentValue, deleted.OriginalValue);

    private static string? ShareChange(EntityState state,
        Microsoft.EntityFrameworkCore.ChangeTracking.PropertyEntry<ChannelExternalShare, ChannelShareStatus> status,
        Microsoft.EntityFrameworkCore.ChangeTracking.PropertyEntry<ChannelExternalShare, DateTimeOffset?> deleted) =>
        ShareChange(state, status.CurrentValue, status.OriginalValue, status.IsModified, deleted.CurrentValue, deleted.OriginalValue);

    private static string? ShareChange(EntityState state, ChannelShareStatus status, ChannelShareStatus wasStatus, bool statusModified,
        DateTimeOffset? deletedAt, DateTimeOffset? wasDeletedAt)
    {
        var active = status == ChannelShareStatus.Active && deletedAt is null;
        if (state == EntityState.Added)
        {
            return active ? "created" : null;
        }

        if (state != EntityState.Modified)
        {
            return null;
        }

        var wasActive = (statusModified ? wasStatus : status) == ChannelShareStatus.Active && wasDeletedAt is null;
        return active == wasActive ? null : active ? "created" : "deleted";
    }

    private async Task QueueSharesAsync(BlueChatDbContext db, List<(Guid Tenant, Guid Team, Guid Channel, Guid Shared, string ChangeType)> shares,
        CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var channelIds = shares.Select(s => s.Channel).Distinct().ToList();
        var subscriptions = await db.ChangeSubscriptions.IgnoreQueryFilters().AsNoTracking()
            .Where(s => s.SharedWithTeams && s.DeletedAt == null && s.ExpiresAt > now && s.ChannelId != null && channelIds.Contains(s.ChannelId.Value))
            .Select(s => new { s.Id, s.TenantId, s.ChannelId, s.ChangeTypes }).ToListAsync(ct);
        foreach (var s in subscriptions)
        {
            var types = s.ChangeTypes.Split(',');
            // Channel ids are unique across organisations; a share added in this save has no tenant stamped yet.
            foreach (var share in shares.Where(c => c.Channel == s.ChannelId && types.Contains(c.ChangeType)).Distinct())
            {
                db.ChangeNotifications.Add(new ChangeNotification
                {
                    TenantId = s.TenantId, SubscriptionId = s.Id, ChangeType = share.ChangeType,
                    Resource = $"/teams/{share.Team}/channels/{share.Channel}/sharedWithTeams/{share.Shared}", MessageId = share.Shared, DueAt = now,
                });
            }
        }
    }
}
