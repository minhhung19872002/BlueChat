using System.Text.Json;
using StackExchange.Redis;

namespace BlueChat.Infrastructure.Realtime;

/// <summary>
/// Message on <see cref="ConnectionKicks.Channel"/>: every Gateway node closes its matching connections. <see cref="UserId"/>
/// <see cref="Guid.Empty"/> means every user of the tenant; <see cref="Session"/> narrows it to one BlueID session (sid).
/// <see cref="TenantId"/> <see cref="Guid.Empty"/> with a <see cref="Session"/>: that session wherever it is (back-channel
/// logout names only the sid).
/// </summary>
public sealed record UserControl(Guid TenantId, Guid UserId, string Reason, string? Session = null);

/// <summary>Closing open WebSocket connections when BlueID ends access (contract 7.5: "đóng kết nối đang mở").</summary>
public static class ConnectionKicks
{
    public const string ChannelName = "bc:control:user";

    public static RedisChannel Channel => RedisChannel.Literal(ChannelName);

    public static Task PublishAsync(IConnectionMultiplexer valkey, UserControl control) =>
        valkey.GetSubscriber().PublishAsync(Channel, JsonSerializer.SerializeToUtf8Bytes(control, ValkeyUserEventPublisher.Json));
}
