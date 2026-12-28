using System.Security.Cryptography;
using System.Text;
using BlueChat.Desktop.Core;

namespace BlueChat.Desktop.Tests;

/// <summary>Links, signed updates and the web bridge of the desktop app (docs/00 D69).</summary>
public sealed class DesktopCoreTests
{
    private static readonly Uri Server = new("https://chat.acme.test/");

    [Theory]
    [InlineData("bluechat://chat?c=1f2e", "https://chat.acme.test/chat?c=1f2e")]
    [InlineData("bluechat://teams?team=a&channel=b", "https://chat.acme.test/teams?team=a&channel=b")]
    [InlineData("bluechat://meet/123456789012", "https://chat.acme.test/meet/123456789012")]
    [InlineData("bluechat://meet/123456789012#k=Ab3", "https://chat.acme.test/meet/123456789012#k=Ab3")]
    [InlineData("bluechat://meet/123456789012#k=<b>", "https://chat.acme.test/meet/123456789012")]
    [InlineData("bluechat://chat#k=Ab3", "https://chat.acme.test/chat")]
    [InlineData("BLUECHAT://Calendar/", "https://chat.acme.test/calendar")]
    [InlineData("bluechat:chat?c=9", "https://chat.acme.test/chat?c=9")]
    [InlineData("bluechat://evil.example/steal", "https://chat.acme.test/")]
    [InlineData("bluechat://meet/..%2f..%2fadmin", "https://chat.acme.test/meet")]
    public void Links_open_the_same_page_on_the_organisations_server_and_nowhere_else(string link, string expected) =>
        DesktopLinks.ToServerUri(link, Server)!.ToString().Should().Be(expected);

    [Fact]
    public void A_page_that_could_not_be_reached_is_tried_again_for_as_long_as_it_takes()
    {
        PageRetry.Wanted(success: false, canceled: false, httpStatus: 0).Should().BeTrue("the network was not up yet");
        PageRetry.Wanted(success: false, canceled: false, httpStatus: 502).Should().BeTrue("the server is being updated");
        PageRetry.Wanted(success: false, canceled: false, httpStatus: 404).Should().BeFalse("the server answered");
        PageRetry.Wanted(success: false, canceled: true, httpStatus: 0).Should().BeFalse("another page was opened instead");
        PageRetry.Wanted(success: true, canceled: false, httpStatus: 200).Should().BeFalse();
        PageRetry.Wait(0).Should().BeLessThan(PageRetry.Wait(3));
        PageRetry.Wait(1000).Should().Be(TimeSpan.FromSeconds(30));

        PageRetry.Target(new Uri("https://chat.acme.test/chat?c=1"), Server).Should().Be(new Uri("https://chat.acme.test/chat?c=1"));
        PageRetry.Target(new Uri("https://chat.acme.test/auth/callback?code=used"), Server).Should().Be(Server);
        PageRetry.Target(new Uri("https://id.acme.test/login"), Server).Should().Be(Server);
        PageRetry.Target(null, Server).Should().Be(Server);
    }

    [Fact]
    public void Other_schemes_are_not_links_and_only_the_server_stays_inside()
    {
        DesktopLinks.ToServerUri("https://chat.acme.test/chat", Server).Should().BeNull();
        DesktopLinks.ToServerUri("not a link", Server).Should().BeNull();
        DesktopLinks.IsInside(new Uri("https://chat.acme.test/teams"), Server).Should().BeTrue();
        DesktopLinks.IsInside(new Uri("https://id.acme.test/login"), Server).Should().BeFalse();
        DesktopLinks.IsInside(new Uri("http://chat.acme.test/"), Server).Should().BeFalse();
        // A popped-out chat gets its own window (T-450); only the server's own page with popout=1.
        DesktopLinks.IsPopOut(new Uri("https://chat.acme.test/chat?c=abc&popout=1"), Server).Should().BeTrue();
        DesktopLinks.IsPopOut(new Uri("https://chat.acme.test/chat?c=abc"), Server).Should().BeFalse();
        DesktopLinks.IsPopOut(new Uri("https://chat.acme.test/chat?c=abc&popout=10"), Server).Should().BeFalse();
        DesktopLinks.IsPopOut(new Uri("https://evil.test/chat?popout=1"), Server).Should().BeFalse();
        // Shared content and RTT draw into an empty window (T-984); anything with an address is not one.
        DesktopLinks.IsBlank("").Should().BeTrue();
        DesktopLinks.IsBlank("about:blank").Should().BeTrue();
        DesktopLinks.IsBlank("https://chat.acme.test/").Should().BeFalse();
        DesktopLinks.IsBlank("about:blank#x").Should().BeFalse();
        DesktopLinks.IsBlank("data:text/html,x").Should().BeFalse();
    }

    private static (ECDsa Key, UpdateManifest Manifest) Release(string version = "1.4.0", string platform = "windows-x64")
    {
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var package = Encoding.UTF8.GetBytes("package bytes");
        var manifest = new UpdateManifest(UpdateManifest.ProductName, platform, version, "https://chat.acme.test/desktop/BlueChat-1.4.0.zip",
            Convert.ToHexString(SHA256.HashData(package)).ToLowerInvariant(), package.Length);
        return (key, manifest with { Signature = UpdateVerifier.Sign(manifest, key) });
    }

    [Fact]
    public void A_release_is_installed_only_when_signed_by_the_release_key_ours_and_newer()
    {
        var (key, manifest) = Release();
        using var publicKey = UpdateVerifier.PublicKeyFromPem(key.ExportSubjectPublicKeyInfoPem());
        UpdateVerifier.Check(manifest, publicKey, "windows-x64", new Version(1, 3, 9)).Should().Be(UpdateCheck.Newer);
        UpdateVerifier.Check(manifest, publicKey, "windows-x64", new Version(1, 4, 0)).Should().Be(UpdateCheck.NotNewer);
        // The installer's address is for the web page: the signature, and the apps already out, do not know it (T-904).
        UpdateVerifier.Check(UpdateManifest.Parse((manifest with { Setup = "https://chat.example.com/desktop/setup.exe" }).ToJson())!, publicKey, "windows-x64", new Version(1, 3, 9))
            .Should().Be(UpdateCheck.Newer);
        manifest.ToJson().Should().NotContain("setup");
        UpdateVerifier.Check(manifest, publicKey, "macos-arm64", new Version(1, 0)).Should().Be(UpdateCheck.WrongProductOrPlatform);

        // Any change to what was signed breaks it: a newer version, another download, another hash.
        UpdateVerifier.Check(manifest with { Version = "9.9.9" }, publicKey, "windows-x64", new Version(1, 0)).Should().Be(UpdateCheck.BadSignature);
        UpdateVerifier.Check(manifest with { Url = "https://evil.example/x.zip" }, publicKey, "windows-x64", new Version(1, 0)).Should().Be(UpdateCheck.BadSignature);
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        UpdateVerifier.Check(manifest with { Signature = UpdateVerifier.Sign(manifest, other) }, publicKey, "windows-x64", new Version(1, 0))
            .Should().Be(UpdateCheck.BadSignature);
        UpdateVerifier.Check(manifest with { Url = "http://chat.acme.test/x.zip" }, publicKey, "windows-x64", new Version(1, 0)).Should().Be(UpdateCheck.Malformed);
        UpdateVerifier.Check(manifest with { Signature = null }, publicKey, "windows-x64", new Version(1, 0)).Should().Be(UpdateCheck.Malformed);
        UpdateManifest.Parse(manifest.ToJson()).Should().Be(manifest);
        key.Dispose();
    }

    [Fact]
    public async Task The_downloaded_package_must_be_the_signed_one()
    {
        var (key, manifest) = Release();
        (await UpdateVerifier.PackageMatchesAsync(new MemoryStream(Encoding.UTF8.GetBytes("package bytes")), manifest, default)).Should().BeTrue();
        (await UpdateVerifier.PackageMatchesAsync(new MemoryStream(Encoding.UTF8.GetBytes("package bytez")), manifest, default)).Should().BeFalse();
        (await UpdateVerifier.PackageMatchesAsync(new MemoryStream(Encoding.UTF8.GetBytes("package bytes!")), manifest, default)).Should().BeFalse();
        key.Dispose();
    }

    [Fact]
    public void Bridge_messages_keep_to_their_limits_and_paths_to_the_server()
    {
        var long_ = new string('x', 1000);
        var message = BridgeMessage.Parse($$"""{"type":"notify","title":"{{long_}}","body":"{{long_}}","path":"/chat?c=1"}""")!;
        (message.Title!.Length, message.Body!.Length, message.Path).Should().Be((BridgeMessage.MaxTitle, BridgeMessage.MaxBody, "/chat?c=1"));
        BridgeMessage.Parse("""{"type":"notify","path":"https://evil.example/"}""")!.Path.Should().BeNull();
        BridgeMessage.Parse("""{"type":"notify","path":"//evil.example/"}""")!.Path.Should().BeNull();
        BridgeMessage.Parse("not json").Should().BeNull();
        new BridgeMessage("toggleMute").ToJson().Should().Be("""{"type":"toggleMute"}""");
        BridgeMessage.Parse("""{"type":"keepOnTop"}""")!.Type.Should().Be("keepOnTop"); // T-410
        BridgeMessage.Parse("""{"type":"keepOnTopState"}""")!.Type.Should().Be("keepOnTopState"); // T-469
        new BridgeMessage("keptOnTop", On: true).ToJson().Should().Be("""{"type":"keptOnTop","on":true}""");
        BridgeMessage.Parse("""{"type":"language","language":"vi"}""")!.Language.Should().Be("vi");
        // A chat message's notification names its chat, to be answered in place (T-902).
        BridgeMessage.Parse("""{"type":"notify","title":"Ann","chat":"0193e6a0-0000-7000-8000-000000000001"}""")!.Chat.Should().Be("0193e6a0-0000-7000-8000-000000000001");
        BridgeMessage.Parse("""{"type":"notify","title":"Ann","chat":"../x"}""")!.Chat.Should().BeNull();
        BridgeMessage.Parse("""{"type":"banners","corner":"topLeft","on":true}""")!.Should().Be(new BridgeMessage("banners", On: true, Corner: "topLeft")); // T-903
        new BridgeMessage("reply", Body: "ok", Chat: "c1").ToJson().Should().Be("""{"type":"reply","body":"ok","chat":"c1"}""");
        // An incoming call (T-945): two or three buttons with words, and a call that is a real id.
        var ring = BridgeMessage.Parse("""{"type":"ring","title":"Ann","call":"0193e6a0-0000-7000-8000-000000000001","buttons":["No","Yes","Video"]}""")!;
        ring.Call.Should().Be("0193e6a0-0000-7000-8000-000000000001");
        ring.Buttons.Should().Equal("No", "Yes", "Video");
        BridgeMessage.Parse("""{"type":"ring","title":"Ann","call":"x","buttons":["No"]}""")!.Should().Match<BridgeMessage>(m => m.Call == null && m.Buttons == null);
        BridgeMessage.RingAnswers.Should().Equal("decline", "audio", "video");
        // Declined with a message (T-1036): the button's words and at least one ready-made reply, or none at all.
        BridgeMessage.Parse("""{"type":"ring","title":"Ann","replies":["Reply","Later"]}""")!.Replies.Should().Equal("Reply", "Later");
        BridgeMessage.Parse("""{"type":"ring","title":"Ann","replies":["Reply"]}""")!.Replies.Should().BeNull();
        BridgeMessage.Parse("""{"type":"ring","title":"Ann","replies":["Reply"," "]}""")!.Replies.Should().BeNull();
        new BridgeMessage("ringReply", Body: "later", Call: "c1").ToJson().Should().Be("""{"type":"ringReply","body":"later","call":"c1"}""");
    }
}

/// <summary>Installing a release: only a verified manifest and a matching package are unpacked (docs/00 D69).</summary>
public sealed class UpdateInstallerTests : IDisposable
{
    private readonly string _apps = Path.Combine(Path.GetTempPath(), "bc-desktop-tests-" + Guid.NewGuid().ToString("N"));
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public void Dispose()
    {
        _key.Dispose();
        if (Directory.Exists(_apps))
        {
            Directory.Delete(_apps, recursive: true);
        }
    }

    private sealed class Server(Dictionary<string, byte[]> files) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(files.TryGetValue(request.RequestUri!.ToString(), out var body)
                ? new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(body) }
                : new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
    }

    private static byte[] Zip(params (string Name, string Text)[] entries)
    {
        using var memory = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(memory, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, text) in entries)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(text);
            }
        }

        return memory.ToArray();
    }

    private (HttpClient Http, Uri ManifestUrl) Release(byte[] package, byte[]? served = null, string version = "2.0.0")
    {
        const string url = "https://chat.acme.test/desktop/BlueChat-2.0.0-windows-x64.zip";
        var manifest = new UpdateManifest(UpdateManifest.ProductName, "windows-x64", version, url, Convert.ToHexString(SHA256.HashData(package)).ToLowerInvariant(), package.Length);
        manifest = manifest with { Signature = UpdateVerifier.Sign(manifest, _key) };
        var manifestUrl = new Uri("https://chat.acme.test/desktop/windows-x64.json");
        return (new HttpClient(new Server(new() { [manifestUrl.ToString()] = Encoding.UTF8.GetBytes(manifest.ToJson()), [url] = served ?? package })), manifestUrl);
    }

    [Fact]
    public async Task A_signed_newer_release_is_unpacked_beside_the_running_copy_and_named_current()
    {
        var (http, manifestUrl) = Release(Zip(("BlueChat.exe", "new app"), ("readme.txt", "hi")));
        (await UpdateInstaller.InstallAsync(http, manifestUrl, _key, "windows-x64", new Version(1, 0), _apps, "BlueChat.exe", default)).Should().Be("2.0.0");
        File.ReadAllText(Path.Combine(_apps, "2.0.0", "BlueChat.exe")).Should().Be("new app");
        File.ReadAllText(Path.Combine(_apps, UpdateInstaller.CurrentFile)).Should().Be("2.0.0");
        (await UpdateInstaller.InstallAsync(http, manifestUrl, _key, "windows-x64", new Version(2, 0), _apps, "BlueChat.exe", default)).Should().BeNull("not newer");
    }

    [Fact]
    public async Task A_changed_download_or_a_package_without_the_app_is_never_installed()
    {
        var package = Zip(("BlueChat.exe", "new app"));
        var tampered = Zip(("BlueChat.exe", "evil app"));
        var (http, manifestUrl) = Release(package, served: tampered);
        (await UpdateInstaller.InstallAsync(http, manifestUrl, _key, "windows-x64", new Version(1, 0), _apps, "BlueChat.exe", default)).Should().BeNull();
        Directory.Exists(Path.Combine(_apps, "2.0.0")).Should().BeFalse();

        var (http2, manifestUrl2) = Release(Zip(("other.exe", "x")));
        (await UpdateInstaller.InstallAsync(http2, manifestUrl2, _key, "windows-x64", new Version(1, 0), _apps, "BlueChat.exe", default)).Should().BeNull();
        Directory.Exists(Path.Combine(_apps, "2.0.0")).Should().BeFalse();
        File.Exists(Path.Combine(_apps, UpdateInstaller.CurrentFile)).Should().BeFalse();

        // More bytes than announced: the download stops there, nothing is installed.
        var (http3, manifestUrl3) = Release(package, served: [.. package, .. new byte[1_000_000]]);
        (await UpdateInstaller.InstallAsync(http3, manifestUrl3, _key, "windows-x64", new Version(1, 0), _apps, "BlueChat.exe", default)).Should().BeNull();

        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        (await UpdateInstaller.InstallAsync(Release(package).Http, manifestUrl, other, "windows-x64", new Version(1, 0), _apps, "BlueChat.exe", default))
            .Should().BeNull("signed with another key");
    }

    [Fact]
    public async Task One_version_is_one_folder_whatever_its_spelling()
    {
        var (http, manifestUrl) = Release(Zip(("BlueChat.exe", "new app")), version: "02.0.0");
        (await UpdateInstaller.InstallAsync(http, manifestUrl, _key, "windows-x64", new Version(1, 0), _apps, "BlueChat.exe", default)).Should().Be("2.0.0");
        Directory.Exists(Path.Combine(_apps, "2.0.0")).Should().BeTrue();
        File.ReadAllText(Path.Combine(_apps, UpdateInstaller.CurrentFile)).Should().Be("2.0.0");
    }

    [Theory]
    [InlineData(null, 1.0)]
    [InlineData(1.25, 1.25)]
    [InlineData(0.1, 0.25)]
    [InlineData(9.0, 5.0)]
    [InlineData(double.NaN, 1.0)]
    [InlineData(1.3333, 1.33)]
    public void The_zoom_level_comes_back_within_what_the_window_can_show(double? stored, double expected) =>
        Assert.Equal(expected, DesktopZoom.Restore(stored));

    [Fact]
    public void Only_a_zoom_level_other_than_100_percent_is_kept()
    {
        Assert.Null(DesktopZoom.Store(1.0));
        Assert.Null(DesktopZoom.Store(1.001));
        Assert.Equal(1.5, DesktopZoom.Store(1.5));
        Assert.Equal(0.25, DesktopZoom.Store(0.1));
    }
}
