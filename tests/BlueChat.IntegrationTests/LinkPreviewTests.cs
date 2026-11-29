using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Chat;
using BlueChat.TestSupport;
using BlueChat.Turn;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BlueChat.IntegrationTests;

/// <summary>A small web site on loopback for the preview tests. Loopback is internal, so tests that fetch from it must
/// allow 127.0.0.1 explicitly; the production policy refuses it.</summary>
public sealed class TestSite : IAsyncDisposable
{
    private readonly WebApplication _app;
    private int _pageHits;

    private TestSite(WebApplication app) => _app = app;

    public Uri Root { get; private set; } = null!;

    public int PageHits => _pageHits;

    public static async Task<TestSite> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        var site = new TestSite(app);
        app.MapGet("/page", (HttpContext context) =>
        {
            Interlocked.Increment(ref site._pageHits);
            return Results.Content("""
                <html><head><title>Fallback title</title>
                <meta property="og:title" content="  Launch   notes ">
                <meta name="description" content="What we ship next week.">
                <meta property="og:site_name" content="Example News">
                <meta property="og:image" content="/cover.png">
                </head><body>hello</body></html>
                """, "text/html; charset=utf-8");
        });
        // A real 1x1 PNG, an SVG (markup, never kept) and an image over the 2 MB limit.
        app.MapGet("/cover.png", () => Results.Bytes(Png, "image/png"));
        app.MapGet("/lying.png", () => Results.Bytes("<svg xmlns='http://www.w3.org/2000/svg'><script>alert(1)</script></svg>"u8.ToArray(), "image/png"));
        app.MapGet("/big.png", () => Results.Bytes([.. Png, .. new byte[3 * 1024 * 1024]], "image/png"));
        // Headers at once, then the body one byte every 200 ms: only a deadline on the whole read stops it.
        app.MapGet("/slow.png", async (HttpContext context) =>
        {
            context.Response.ContentType = "image/png";
            await context.Response.Body.WriteAsync(Png.AsMemory(0, 8));
            await context.Response.Body.FlushAsync();
            for (var i = 0; i < 100 && !context.RequestAborted.IsCancellationRequested; i++)
            {
                await Task.Delay(200, context.RequestAborted);
                await context.Response.Body.WriteAsync(new byte[1]);
                await context.Response.Body.FlushAsync();
            }
        });
        app.MapGet("/to-metadata", () => Results.Redirect("http://169.254.169.254/latest/meta-data/"));
        app.MapGet("/to-private", () => Results.Redirect("http://10.0.0.1/"));
        app.MapGet("/to-page", () => Results.Redirect("/page"));
        app.MapGet("/json", () => Results.Json(new { title = "not html" }));
        app.MapGet("/huge", () => Results.Content("<html><head><title>Huge</title></head><body>" + new string('x', 2_000_000) + "</body></html>", "text/html"));
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        site.Root = new Uri(address);
        return site;
    }

    public static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    public LinkPreviewOptions AllowingThisSite() => new()
    {
        Addresses = PeerAddressPolicy.AllowList(System.Net.IPNetwork.Parse("127.0.0.1/32")),
        Ports = new HashSet<int> { Root.Port },
    };

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();
}

public sealed class LinkPreviewFetcherTests : IAsyncLifetime
{
    private TestSite _site = null!;

    public async Task InitializeAsync() => _site = await TestSite.StartAsync();

    public async Task DisposeAsync() => await _site.DisposeAsync();

    [Fact]
    public async Task The_production_policy_refuses_loopback_and_names_that_resolve_to_it()
    {
        using var fetcher = new LinkPreviewFetcher(new LinkPreviewOptions { Ports = new HashSet<int> { _site.Root.Port } });
        (await fetcher.FetchAsync(new Uri(_site.Root, "/page"), CancellationToken.None)).Should().BeNull();
        (await fetcher.FetchAsync(new Uri($"http://localhost:{_site.Root.Port}/page"), CancellationToken.None)).Should().BeNull();
        _site.PageHits.Should().Be(0);
    }

    [Fact]
    public void Only_http_and_https_on_web_ports_without_credentials_are_fetched()
    {
        using var fetcher = new LinkPreviewFetcher(new LinkPreviewOptions());
        fetcher.IsAllowedUrl(new Uri("https://example.com/a")).Should().BeTrue();
        fetcher.IsAllowedUrl(new Uri("http://example.com:8080/a")).Should().BeFalse();
        fetcher.IsAllowedUrl(new Uri("https://user:pass@example.com/")).Should().BeFalse();
        fetcher.IsAllowedUrl(new Uri("ftp://example.com/")).Should().BeFalse();
        fetcher.IsAllowedUrl(new Uri("file:///etc/passwd")).Should().BeFalse();
    }

    [Fact]
    public async Task An_allowed_page_gives_its_open_graph_text_and_redirects_are_checked_at_every_hop()
    {
        // Port 80 is allowed here so that the redirect targets reach the address check at connect time.
        var options = _site.AllowingThisSite();
        options.Ports = new HashSet<int> { _site.Root.Port, 80 };
        using var fetcher = new LinkPreviewFetcher(options);
        var page = await fetcher.FetchAsync(new Uri(_site.Root, "/to-page"), CancellationToken.None);
        page.Should().Be(new FetchedPreview("Launch notes", "What we ship next week.", "Example News", new Uri(_site.Root, "/cover.png").AbsoluteUri));

        (await fetcher.FetchAsync(new Uri(_site.Root, "/to-metadata"), CancellationToken.None)).Should().BeNull();
        (await fetcher.FetchAsync(new Uri(_site.Root, "/to-private"), CancellationToken.None)).Should().BeNull();
        (await fetcher.FetchAsync(new Uri(_site.Root, "/json"), CancellationToken.None)).Should().BeNull();
        (await fetcher.FetchAsync(new Uri(_site.Root, "/huge"), CancellationToken.None))!.Title.Should().Be("Huge");
    }

    [Fact]
    public async Task A_server_that_trickles_its_body_is_cut_off_by_the_deadline()
    {
        var options = _site.AllowingThisSite();
        options.Timeout = TimeSpan.FromSeconds(1);
        using var fetcher = new LinkPreviewFetcher(options);
        var started = System.Diagnostics.Stopwatch.StartNew();
        var fetching = () => fetcher.FetchImageAsync(new Uri(_site.Root, "/slow.png"), CancellationToken.None);
        await fetching.Should().ThrowAsync<HttpRequestException>();
        started.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Preview_images_are_kept_only_as_small_raster_images_judged_by_their_bytes()
    {
        using var fetcher = new LinkPreviewFetcher(_site.AllowingThisSite());
        var image = await fetcher.FetchImageAsync(new Uri(_site.Root, "/cover.png"), CancellationToken.None);
        image!.ContentType.Should().Be("image/png");
        image.Content.Should().Equal(TestSite.Png);
        (await fetcher.FetchImageAsync(new Uri(_site.Root, "/lying.png"), CancellationToken.None)).Should().BeNull();
        (await fetcher.FetchImageAsync(new Uri(_site.Root, "/big.png"), CancellationToken.None)).Should().BeNull();
        (await fetcher.FetchImageAsync(new Uri(_site.Root, "/to-metadata"), CancellationToken.None)).Should().BeNull();
    }
}

[Collection(StackCollection.Name)]
public sealed class LinkPreviewApiTests(StackFixture stack) : IAsyncLifetime
{
    private TestSite _site = null!;
    private LinkPreviewOptions _options = null!;
    private (PeerAddressPolicy Addresses, IReadOnlySet<int> Ports) _saved;

    public async Task InitializeAsync()
    {
        _site = await TestSite.StartAsync();
        _options = stack.Api.Services.GetRequiredService<LinkPreviewOptions>();
        _saved = (_options.Addresses, _options.Ports);
        var allow = _site.AllowingThisSite();
        _options.Addresses = allow.Addresses;
        _options.Ports = allow.Ports;
    }

    public async Task DisposeAsync()
    {
        _options.Addresses = _saved.Addresses;
        _options.Ports = _saved.Ports;
        await _site.DisposeAsync();
    }

    [Fact]
    public async Task A_message_link_is_previewed_once_per_day_for_readers_and_the_policy_can_turn_it_off()
    {
        var tenant = "chat-" + Guid.NewGuid().ToString("N")[..10];
        var alice = await PersonAsync(tenant, "Alice");
        var bob = await PersonAsync(tenant, "Bob");
        var chat = (await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id })))
            .GetProperty("id").GetGuid();
        var withLink = (await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = $"see {new Uri(_site.Root, "/page")}." }))).GetProperty("id").GetGuid();
        var plain = (await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "no link here" }))).GetProperty("id").GetGuid();

        var preview = await StackFixture.DataAsync(await bob.Client.GetAsync($"/api/v1/chats/{chat}/messages/{withLink}/link-preview"));
        preview.GetProperty("title").GetString().Should().Be("Launch notes");
        preview.GetProperty("siteName").GetString().Should().Be("Example News");
        preview.GetProperty("hasImage").GetBoolean().Should().BeTrue();
        var image = await bob.Client.GetAsync($"/api/v1/chats/{chat}/messages/{withLink}/link-preview/image");
        image.StatusCode.Should().Be(HttpStatusCode.OK);
        image.Content.Headers.ContentType!.MediaType.Should().Be("image/png");
        image.Headers.GetValues("X-Content-Type-Options").Should().Contain("nosniff");
        (await image.Content.ReadAsByteArrayAsync()).Should().Equal(TestSite.Png);
        (await bob.Client.GetAsync($"/api/v1/chats/{chat}/messages/{Guid.CreateVersion7()}/link-preview/image")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        await StackFixture.DataAsync(await alice.Client.GetAsync($"/api/v1/chats/{chat}/messages/{withLink}/link-preview"));
        _site.PageHits.Should().Be(1, "the second reader gets the cached preview");
        (await StackFixture.DataAsync(await bob.Client.GetAsync($"/api/v1/chats/{chat}/messages/{plain}/link-preview"))).ValueKind
            .Should().Be(JsonValueKind.Null);

        var outsider = await PersonAsync(tenant, "Outsider");
        (await outsider.Client.GetAsync($"/api/v1/chats/{chat}/messages/{withLink}/link-preview")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await outsider.Client.GetAsync($"/api/v1/chats/{chat}/messages/{withLink}/link-preview/image")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var (scope, db) = stack.Db(await TenantIdAsync(bob.Id));
        await using (scope)
        {
            db.Policies.Add(new Policy { Type = PolicyType.Messaging, Name = "Global", IsDefault = true, Settings = """{"allowUrlPreviews":false}""" });
            await db.SaveChangesAsync();
        }

        (await StackFixture.DataAsync(await bob.Client.GetAsync($"/api/v1/chats/{chat}/messages/{withLink}/link-preview"))).ValueKind
            .Should().Be(JsonValueKind.Null);
        (await bob.Client.GetAsync($"/api/v1/chats/{chat}/messages/{withLink}/link-preview/image")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private async Task<Guid> TenantIdAsync(Guid userId)
    {
        var (scope, db) = stack.Db();
        await using (scope)
        {
            return await db.Users.IgnoreQueryFilters().Where(user => user.Id == userId).Select(user => user.TenantId).SingleAsync();
        }
    }

    private async Task<(HttpClient Client, Guid Id)> PersonAsync(string tenant, string name)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)));
        var me = await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"));
        return (client, me.GetProperty("userId").GetGuid());
    }
}
