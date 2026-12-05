using BlueChat.Media;
using StackExchange.Redis;

namespace BlueChat.MediaNode;

/// <summary>
/// Listens on this node's control channel in Valkey (docs/00 D38) and applies the API's moderation commands to the calls it
/// hosts. A command that does not parse is logged and dropped. StackExchange.Redis re-subscribes after a reconnect.
/// </summary>
public sealed class NodeControl(MediaNodeHost host, IConnectionMultiplexer valkey, ILogger<NodeControl> log) : IHostedService
{
    private RedisChannel Channel => RedisChannel.Literal(NodeCommand.ChannelFor(host.Settings.NodeId));

    public Task StartAsync(CancellationToken cancellationToken) =>
        valkey.GetSubscriber().SubscribeAsync(Channel, (_, value) => Receive(value.ToString()));

    public Task StopAsync(CancellationToken cancellationToken) => valkey.GetSubscriber().UnsubscribeAsync(Channel);

    public void Receive(string json)
    {
        if (NodeCommand.Parse(json) is { } command)
        {
            host.Apply(command);
        }
        else
        {
            log.LogWarning("Dropped a control message that is not a version 1 command ({Length} bytes)", json.Length);
        }
    }
}
