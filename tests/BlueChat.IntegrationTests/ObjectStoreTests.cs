using System.Security.Cryptography;
using System.Text;
using BlueChat.Infrastructure.Storage;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

namespace BlueChat.IntegrationTests;

public sealed class SigV4Tests
{
    /// <summary>"get-vanilla" from the AWS Signature Version 4 test suite.</summary>
    [Fact]
    public void Signs_the_aws_get_vanilla_example()
    {
        var headers = new Dictionary<string, string> { ["Host"] = "example.amazonaws.com", ["X-Amz-Date"] = "20150830T123600Z" };
        var authorization = SigV4.Authorization("GET", new Uri("https://example.amazonaws.com/"), headers, SigV4.EmptyPayloadHash,
            new DateTimeOffset(2015, 8, 30, 12, 36, 0, TimeSpan.Zero), "us-east-1", "service", "AKIDEXAMPLE",
            "wJalrXUtnFEMI/K7MDENG+bPxRfiCYEXAMPLEKEY");
        authorization.Should().Be("AWS4-HMAC-SHA256 Credential=AKIDEXAMPLE/20150830/us-east-1/service/aws4_request, "
            + "SignedHeaders=host;x-amz-date, Signature=5fa00fa31553b73ebf1942676e86291e8372ff2a2260956d9b8aae1d763fbf31");
    }

    [Fact]
    public void Encodes_like_s3_expects()
    {
        SigV4.Encode("a b/ç~.-_", keepSlash: true).Should().Be("a%20b/%C3%A7~.-_");
        SigV4.Encode("a/b", keepSlash: false).Should().Be("a%2Fb");
    }
}

/// <summary>A single-node Garage (docs/00 Z5) with one key and the files bucket, set up like scripts/s3-init.sh.</summary>
public sealed class GarageFixture : IAsyncLifetime
{
    public const string Bucket = "bc-files";
    public const string RecordingsBucket = "bc-recordings";
    public const string AccessKey = "GK0123456789abcdef01234567";
    public const string SecretKey = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private readonly IContainer _garage = new ContainerBuilder("dxflrs/garage:v2.5.0")
        .WithEnvironment("GARAGE_RPC_SECRET", "a1b2c3d4e5f60718293a4b5c6d7e8f90a1b2c3d4e5f60718293a4b5c6d7e8f90")
        .WithEnvironment("GARAGE_ADMIN_TOKEN", "test-admin-token")
        .WithResourceMapping(Encoding.UTF8.GetBytes(GarageConfiguration()),
            FilePath.Of("/etc/garage.toml"))
        .WithPortBinding(3900, true)
        // The image has no shell, so readiness comes from the log line rather than a port probe run inside it.
        .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("S3 API server listening"))
        .Build();

    public S3Options Options { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await _garage.StartAsync();
        string nodeId = "";
        for (var attempt = 0; attempt < 30 && nodeId.Length == 0; attempt++)
        {
            var status = await _garage.ExecAsync(["/garage", "status"]);
            nodeId = status.Stdout.Split('\n').Select(line => line.Trim().Split(' ')[0])
                .FirstOrDefault(token => token.Length == 16 && token.All(Uri.IsHexDigit)) ?? "";
            if (nodeId.Length == 0) await Task.Delay(500);
        }

        nodeId.Should().NotBeEmpty("Garage should report its node");
        await Run("layout", "assign", "-z", "dc1", "-c", "1G", nodeId);
        await Run("layout", "apply", "--version", "1");
        await Run("key", "import", "--yes", "-n", "test", AccessKey, SecretKey);
        foreach (var bucket in new[] { Bucket, RecordingsBucket })
        {
            await Run("bucket", "create", bucket);
            await Run("bucket", "allow", "--read", "--write", "--owner", bucket, "--key", AccessKey);
        }
        Options = new S3Options
        {
            Endpoint = new Uri($"http://127.0.0.1:{_garage.GetMappedPublicPort(3900)}"),
            Region = "garage",
            AccessKey = AccessKey,
            SecretKey = SecretKey,
        };
    }

    public async Task DisposeAsync() => await _garage.DisposeAsync();

    private async Task Run(params string[] args)
    {
        var result = await _garage.ExecAsync(["/garage", .. args]);
        result.ExitCode.Should().Be(0, $"garage {string.Join(' ', args)}: {result.Stderr}");
    }

    /// <summary>The deployment's own configuration. It listens on every IPv6 and IPv4 address; a host without IPv6 (some CI and cloud
    /// machines) refuses that, so there Garage listens on IPv4 only.</summary>
    private static string GarageConfiguration()
    {
        var text = File.ReadAllText(Path.Combine(RepositoryRoot(), "deploy", "garage", "garage.toml"));
        return System.Net.Sockets.Socket.OSSupportsIPv6 ? text : text.Replace("[::]", "0.0.0.0", StringComparison.Ordinal);
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "BlueChat.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("BlueChat.slnx not found.");
    }
}

public sealed class ObjectStoreTests(GarageFixture garage) : IClassFixture<GarageFixture>
{
    private S3ObjectStore Store() => new(new HttpClient(), garage.Options, TimeProvider.System);

    [Fact]
    public async Task Objects_round_trip_including_keys_that_need_encoding()
    {
        var store = Store();
        var key = "tenant/ảnh chụp #1 (final).txt";
        await store.PutAsync(GarageFixture.Bucket, key, Encoding.UTF8.GetBytes("xin chào"), "text/plain; charset=utf-8", CancellationToken.None);

        await using (var read = await store.GetAsync(GarageFixture.Bucket, key, CancellationToken.None))
        {
            read.Should().NotBeNull();
            read!.ContentType.Should().StartWith("text/plain");
            (await new StreamReader(read.Content).ReadToEndAsync()).Should().Be("xin chào");
        }

        await store.DeleteAsync(GarageFixture.Bucket, key, CancellationToken.None);
        (await store.GetAsync(GarageFixture.Bucket, key, CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task A_multipart_upload_joins_its_parts_in_order()
    {
        var store = Store();
        var part1 = RandomNumberGenerator.GetBytes(5 * 1024 * 1024);
        var part2 = RandomNumberGenerator.GetBytes(1234);
        var upload = await store.StartMultipartAsync(GarageFixture.Bucket, "big/file.bin", "application/octet-stream", CancellationToken.None);
        var second = await store.UploadPartAsync(GarageFixture.Bucket, "big/file.bin", upload, 2, part2, CancellationToken.None);
        var first = await store.UploadPartAsync(GarageFixture.Bucket, "big/file.bin", upload, 1, part1, CancellationToken.None);
        await store.CompleteMultipartAsync(GarageFixture.Bucket, "big/file.bin", upload, [second, first], CancellationToken.None);

        await using var read = await store.GetAsync(GarageFixture.Bucket, "big/file.bin", CancellationToken.None);
        using var copy = new MemoryStream();
        await read!.Content.CopyToAsync(copy);
        copy.ToArray().Should().Equal([.. part1, .. part2]);
    }

    [Fact]
    public async Task A_wrong_secret_is_refused()
    {
        var bad = new S3ObjectStore(new HttpClient(), new S3Options
        {
            Endpoint = garage.Options.Endpoint, Region = "garage", AccessKey = GarageFixture.AccessKey, SecretKey = new string('f', 64),
        }, TimeProvider.System);
        var act = () => bad.PutAsync(GarageFixture.Bucket, "x", new byte[] { 1 }, "application/octet-stream", CancellationToken.None);
        (await act.Should().ThrowAsync<HttpRequestException>()).Which.StatusCode.Should().Be(System.Net.HttpStatusCode.Forbidden);
    }
}
