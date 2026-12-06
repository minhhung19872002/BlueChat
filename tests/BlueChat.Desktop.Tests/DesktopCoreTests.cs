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
    [InlineData("BLUECHAT://Calendar/", "https://chat.acme.test/calendar")]
    [InlineData("bluechat:chat?c=9", "https://chat.acme.test/chat?c=9")]
    [InlineData("bluechat://evil.example/steal", "https://chat.acme.test/")]
    [InlineData("bluechat://meet/..%2f..%2fadmin", "https://chat.acme.test/meet")]
    public void Links_open_the_same_page_on_the_organisations_server_and_nowhere_else(string link, string expected) =>
        DesktopLinks.ToServerUri(link, Server)!.ToString().Should().Be(expected);

    [Fact]
    public void Other_schemes_are_not_links_and_only_the_server_stays_inside()
    {
        DesktopLinks.ToServerUri("https://chat.acme.test/chat", Server).Should().BeNull();
        DesktopLinks.ToServerUri("not a link", Server).Should().BeNull();
        DesktopLinks.IsInside(new Uri("https://chat.acme.test/teams"), Server).Should().BeTrue();
        DesktopLinks.IsInside(new Uri("https://id.acme.test/login"), Server).Should().BeFalse();
        DesktopLinks.IsInside(new Uri("http://chat.acme.test/"), Server).Should().BeFalse();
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
    }
}
