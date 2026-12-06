using BlueChat.Media.Transport;

namespace BlueChat.MediaNode;

/// <summary>Builds the media node process (tests and tools start it in-process with their own key source).</summary>
public static class MediaNodeApp
{
    public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? configure = null)
    {
        System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        var builder = WebApplication.CreateBuilder(args);
        configure?.Invoke(builder);
        var settings = MediaNodeSettings.Load(builder.Configuration);
        builder.Services.AddSingleton(settings);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton(sp => new BlueChat.Media.Transport.MediaNode(new MediaNodeOptions
        {
            AdvertisedAddress = settings.AdvertisedAddress,
            UdpPort = settings.UdpPort,
            TcpPort = settings.TcpPort,
        }, sp.GetRequiredService<TimeProvider>()));
        builder.Services.AddHttpClient();
        builder.Services.AddSingleton<ITicketKeys>(sp => sp.GetService<TicketKeysOverride>()?.Keys
            ?? new HttpTicketKeys(sp.GetRequiredService<IHttpClientFactory>().CreateClient(), settings.TicketKeysUrl!, sp.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton<MediaNodeHost>();
        if (settings.Valkey is { } valkey)
        {
            builder.Services.AddSingleton<StackExchange.Redis.IConnectionMultiplexer>(_ => StackExchange.Redis.ConnectionMultiplexer.Connect(valkey));
            builder.Services.AddHostedService<NodeRegistration>();
            builder.Services.AddHostedService<NodeControl>();
        }

        var app = builder.Build();
        app.Services.GetRequiredService<BlueChat.Media.Transport.MediaNode>().Start();
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(15) });
        app.Map(MediaNodeHost.SignalPath, (HttpContext http, MediaNodeHost host) => host.HandleAsync(http));
        app.Map(MediaNodeHost.RecordPath, (HttpContext http, MediaNodeHost host) => host.HandleRecordAsync(http));
        app.Map(MediaNodeHost.RelayPath, (HttpContext http, MediaNodeHost host) => host.HandleRelayAsync(http));
        app.MapGet("/health/live", () => Results.Ok());
        app.MapGet("/health/ready", (MediaNodeHost host) => Results.Json(new
        {
            node = host.Settings.NodeId,
            rooms = host.RoomCount,
            participants = host.ParticipantCount,
            transports = host.Node.TransportCount,
        }));
        return app;
    }
}

/// <summary>Lets an in-process host (tests, tools) supply ticket keys instead of the API's JWKS.</summary>
public sealed record TicketKeysOverride(ITicketKeys Keys);
