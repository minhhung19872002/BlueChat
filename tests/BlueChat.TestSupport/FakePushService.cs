using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace BlueChat.TestSupport;

/// <summary>One push as the push service received it.</summary>
public sealed record ReceivedPush(string Path, byte[] Body, string? Authorization, string? ContentEncoding, string? Ttl, string? Urgency);

/// <summary>A stand-in push service (RFC 8030 §5): accepts POSTs to any path with 201, or 410 for paths under /gone/,
/// and keeps what arrived.</summary>
public sealed class FakePushService : IAsyncDisposable
{
    private readonly WebApplication _app;

    private FakePushService(WebApplication app, string origin)
    {
        _app = app;
        Origin = origin;
    }

    public string Origin { get; }

    public ConcurrentQueue<ReceivedPush> Received { get; } = new();

    public static async Task<FakePushService> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        FakePushService? self = null;
        app.MapPost("/{**path}", async (HttpContext context, string path) =>
        {
            using var buffer = new MemoryStream();
            await context.Request.Body.CopyToAsync(buffer);
            self!.Received.Enqueue(new ReceivedPush("/" + path, buffer.ToArray(), context.Request.Headers.Authorization,
                context.Request.Headers.ContentEncoding, context.Request.Headers["TTL"], context.Request.Headers["Urgency"]));
            return path.StartsWith("gone/", StringComparison.Ordinal) ? Results.StatusCode(410) : Results.StatusCode(201);
        });
        await app.StartAsync();
        self = new FakePushService(app, app.Urls.First().Replace("[::]", "127.0.0.1", StringComparison.Ordinal).TrimEnd('/'));
        return self;
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();
}
