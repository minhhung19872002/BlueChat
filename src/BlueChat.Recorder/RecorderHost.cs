using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;
using BlueChat.Infrastructure.Calls;
using BlueChat.Infrastructure.Storage;
using BlueChat.Media.Recording;
using StackExchange.Redis;

namespace BlueChat.Recorder;

/// <summary>The recorder's jobs: started and stopped by the API's commands (docs/00 D43), at most <see cref="RecorderSettings.Capacity"/>.</summary>
public sealed class RecorderHost(RecorderSettings settings, IObjectStore store, IConnectionMultiplexer valkey, TimeProvider clock, ILoggerFactory logs)
{
    private readonly ConcurrentDictionary<Guid, (Task Job, CancellationTokenSource Stop)> _jobs = new();

    public int Recordings => _jobs.Count;

    public void Apply(RecorderCommand command)
    {
        if (command.Action == RecorderAction.Stop)
        {
            if (_jobs.TryGetValue(command.RecordingId, out var running))
            {
                running.Stop.Cancel();
            }

            return;
        }

        if (command.Url is null || command.Ticket is null || _jobs.ContainsKey(command.RecordingId))
        {
            return;
        }

        var stop = new CancellationTokenSource();
        var job = new RecordingJob(command, settings, store, ConnectAsync, ReportAsync, clock, logs.CreateLogger<RecordingJob>());
        var task = Task.Run(async () =>
        {
            try
            {
                await job.RunAsync(stop.Token);
            }
            finally
            {
                _jobs.TryRemove(command.RecordingId, out _);
                stop.Dispose();
            }
        });
        _jobs[command.RecordingId] = (task, stop);
    }

    /// <summary>On shutdown, every recording is stopped and finished (its files uploaded) before the process ends.</summary>
    public async Task StopAllAsync()
    {
        foreach (var (_, stop) in _jobs.Values)
        {
            await stop.CancelAsync();
        }

        await Task.WhenAll(_jobs.Values.Select(j => j.Job));
    }

    private static async Task<WebSocket> ConnectAsync(Uri uri, CancellationToken ct)
    {
        var socket = new ClientWebSocket();
        await socket.ConnectAsync(uri, ct);
        return socket;
    }

    private Task ReportAsync(RecorderEvent e) =>
        valkey.GetSubscriber().PublishAsync(RedisChannel.Literal(RecorderProtocol.EventsChannel), JsonSerializer.Serialize(e, RecorderProtocol.Json));
}

/// <summary>Every 5 s: alive, and how many recordings it runs (the API picks the recorder with the most room).</summary>
public sealed class RecorderRegistration(RecorderHost host, RecorderSettings settings, IConnectionMultiplexer valkey, TimeProvider clock,
    ILogger<RecorderRegistration> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5), clock);
        do
        {
            try
            {
                await Recorders.ReportAsync(valkey.GetDatabase(), new RecorderInfo(settings.RecorderId, host.Recordings, settings.Capacity, clock.GetUtcNow()));
            }
            catch (Exception error) when (error is RedisException or TimeoutException)
            {
                log.LogWarning(error, "Could not register the recorder in Valkey");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

/// <summary>The API's commands for this recorder; a command that does not parse is logged and dropped.</summary>
public sealed class RecorderControl(RecorderHost host, RecorderSettings settings, IConnectionMultiplexer valkey, ILogger<RecorderControl> log) : IHostedService
{
    private RedisChannel Channel => RedisChannel.Literal(RecorderProtocol.ControlChannelFor(settings.RecorderId));

    public Task StartAsync(CancellationToken cancellationToken) => valkey.GetSubscriber().SubscribeAsync(Channel, (_, value) =>
    {
        try
        {
            if (JsonSerializer.Deserialize<RecorderCommand>(value.ToString(), RecorderProtocol.Json) is { V: RecorderProtocol.Version } command)
            {
                host.Apply(command);
            }
        }
        catch (JsonException error)
        {
            log.LogWarning(error, "Dropped a recorder command that is not version 1");
        }
    });

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await valkey.GetSubscriber().UnsubscribeAsync(Channel);
        await host.StopAllAsync();
    }
}
