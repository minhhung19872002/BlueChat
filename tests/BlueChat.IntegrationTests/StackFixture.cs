using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Tenancy;
using BlueChat.TestSupport;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;

namespace BlueChat.IntegrationTests;

/// <summary>Real PostgreSQL 16 + Valkey (containers), the test BlueID issuer, and the API in-process.</summary>
public sealed class StackFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:16.16-alpine")
        .WithDatabase("bluechat").WithUsername("bluechat").WithPassword("bluechat").Build();

    private readonly IContainer _valkey = new ContainerBuilder("valkey/valkey:8.1.12-alpine3.24")
        .WithPortBinding(6379, true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Ready to accept connections")).Build();

    /// <summary>Mailpit: an independent SMTP server for the missed activity emails, read back through its API.</summary>
    private readonly IContainer _mail = new ContainerBuilder("axllent/mailpit:v1.27.0")
        .WithPortBinding(1025, true).WithPortBinding(8025, true)
        .WithEnvironment("MP_SMTP_AUTH_ACCEPT_ANY", "1").WithEnvironment("MP_SMTP_AUTH_ALLOW_INSECURE", "1")
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request.ForPort(8025).ForPath("/livez"))).Build();

    public Uri MailApi => new($"http://127.0.0.1:{_mail.GetMappedPublicPort(8025)}");

    public GarageFixture Garage { get; } = new();

    public TestBlueId BlueId { get; private set; } = null!;

    /// <summary>The push service Web Push tests subscribe to; its origin is allowed by BC_PUSH_ALLOWED_ORIGINS.</summary>
    public FakePushService Push { get; private set; } = null!;

    /// <summary>The VAPID key the API signs with (base64url scalar).</summary>
    public string VapidKey { get; } = System.Buffers.Text.Base64Url.EncodeToString(
        System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256).ExportParameters(true).D);

    public WebApplicationFactory<Program> Api { get; private set; } = null!;

    public string ValkeyConnection => $"127.0.0.1:{_valkey.GetMappedPublicPort(6379)}";

    public const string BootstrapAdmin = "admin@acme.test";

    public async Task InitializeAsync()
    {
        await Task.WhenAll(_postgres.StartAsync(), _valkey.StartAsync(), _mail.StartAsync(), Garage.InitializeAsync());
        BlueId = await TestBlueId.StartAsync();
        Push = await FakePushService.StartAsync();
        Environment.SetEnvironmentVariable("BC_VAPID_PRIVATE_KEY", VapidKey);
        Environment.SetEnvironmentVariable("BC_VAPID_SUBJECT", "mailto:ops@bluechat.test");
        Environment.SetEnvironmentVariable("BC_PUSH_ALLOWED_ORIGINS", Push.Origin);
        Environment.SetEnvironmentVariable("BC_SMTP_HOST", "127.0.0.1");
        Environment.SetEnvironmentVariable("BC_SMTP_PORT", _mail.GetMappedPublicPort(1025).ToString(System.Globalization.CultureInfo.InvariantCulture));
        Environment.SetEnvironmentVariable("BC_SMTP_SECURITY", "None");
        Environment.SetEnvironmentVariable("BC_SMTP_USER", "bluechat");
        Environment.SetEnvironmentVariable("BC_SMTP_PASSWORD", "secret");
        Environment.SetEnvironmentVariable("BC_MAIL_FROM", "no-reply@bluechat.test");
        Environment.SetEnvironmentVariable("BC_CHANNEL_EMAIL_DOMAIN", "channels.bluechat.test");
        Environment.SetEnvironmentVariable("BC_INBOUND_MAIL_SECRET", "inbound-test-secret");
        Environment.SetEnvironmentVariable("BC_MEETING_REPLY_DOMAIN", "replies.bluechat.test");
        // Program reads BC_* at the top of Main: environment variables are visible there.
        Environment.SetEnvironmentVariable("BC_DB_CONNECTION", _postgres.GetConnectionString());
        Environment.SetEnvironmentVariable("BC_VALKEY", ValkeyConnection);
        Environment.SetEnvironmentVariable("BC_BLUEID_AUTHORITY", BlueId.Authority);
        Environment.SetEnvironmentVariable("BC_BLUEID_ALLOW_HTTP", "true");
        Environment.SetEnvironmentVariable("BC_DIRECTORY_SYNC_SECONDS", "0");
        Environment.SetEnvironmentVariable("BC_BLUEID_RESOURCE", TestBlueId.Audience);
        Environment.SetEnvironmentVariable("BC_BLUEADMIN_URL", BlueId.AdminUrl);
        Environment.SetEnvironmentVariable("BC_BLUEADMIN_RESOURCE", TestBlueId.AdminResource);
        Environment.SetEnvironmentVariable("BC_BLUEID_CLIENT_ID", TestBlueId.ClientId);
        Environment.SetEnvironmentVariable("BC_BLUEID_KEY_FILE", BlueId.ClientKeyFile);
        Environment.SetEnvironmentVariable("BC_BLUEID_KEY_ID", TestBlueId.ClientKeyId);
        Environment.SetEnvironmentVariable("BC_WEB_URL", "https://bluechat.test");
        Environment.SetEnvironmentVariable("BC_BOOTSTRAP_ADMINS", BootstrapAdmin);
        Environment.SetEnvironmentVariable("BC_S3_ENDPOINT", Garage.Options.Endpoint.ToString());
        Environment.SetEnvironmentVariable("BC_S3_ACCESS_KEY", GarageFixture.AccessKey);
        Environment.SetEnvironmentVariable("BC_S3_SECRET_KEY", GarageFixture.SecretKey);
        Environment.SetEnvironmentVariable("BC_LOG_DIR", Path.Combine(Path.GetTempPath(), "bluechat-tests-logs"));
        Api = new WebApplicationFactory<Program>().WithWebHostBuilder(b => Microsoft.AspNetCore.Hosting.HostingAbstractionsWebHostBuilderExtensions.UseEnvironment(b, "Testing"));
        _ = Api.Server; // start: applies migrations
    }

    public HttpClient Client(string? token = null, string? language = null)
    {
        var c = Api.CreateClient();
        if (token is not null)
        {
            c.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        }

        if (language is not null)
        {
            c.DefaultRequestHeaders.AcceptLanguage.ParseAdd(language);
        }

        return c;
    }

    /// <summary>A DbContext acting for <paramref name="tenantId"/> (or none: closed filter).</summary>
    public (AsyncServiceScope Scope, BlueChatDbContext Db) Db(Guid? tenantId = null)
    {
        var scope = Api.Services.CreateAsyncScope();
        if (tenantId is { } t)
        {
            scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(t, null);
        }

        return (scope, scope.ServiceProvider.GetRequiredService<BlueChatDbContext>());
    }

    public static async Task<JsonElement> DataAsync(HttpResponseMessage r)
    {
        if (!r.IsSuccessStatusCode)
        {
            // The answer says which refusal it is.
            throw new HttpRequestException($"{(int)r.StatusCode} from {r.RequestMessage?.RequestUri?.PathAndQuery}: {await r.Content.ReadAsStringAsync()}", null, r.StatusCode);
        }

        var body = await r.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("success").GetBoolean().Should().BeTrue();
        return body.GetProperty("data");
    }

    public async Task DisposeAsync()
    {
        await Api.DisposeAsync();
        await BlueId.DisposeAsync();
        await Push.DisposeAsync();
        await Task.WhenAll(_postgres.DisposeAsync().AsTask(), _valkey.DisposeAsync().AsTask(), _mail.DisposeAsync().AsTask(), Garage.DisposeAsync());
    }
}

[CollectionDefinition(Name)]
public sealed class StackCollection : ICollectionFixture<StackFixture>
{
    public const string Name = "stack";
}
