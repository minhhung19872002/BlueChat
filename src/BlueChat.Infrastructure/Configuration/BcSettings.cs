using Microsoft.Extensions.Configuration;
using Npgsql;

namespace BlueChat.Infrastructure.Configuration;

/// <summary>
/// Process configuration from BC_* environment variables (spec §0.1). A missing required variable stops the process
/// with a message naming it (see deploy/.env.example).
/// </summary>
public sealed class BcSettings
{
    public required string DbConnection { get; init; }

    public required string Valkey { get; init; }

    /// <summary>BlueID issuer URL (OIDC discovery at /.well-known/openid-configuration). docs/00 Z1.</summary>
    public required string BlueIdAuthority { get; init; }

    /// <summary>BlueChat's resource identifier at BlueID: the aud of its access tokens and SETs (BlueID docs/05 3.1),
    /// e.g. https://api.chat.example.com.</summary>
    public required string BlueIdResource { get; init; }

    /// <summary>BlueChat's first-party client at BlueID (private_key_jwt); needed for sign-in and calls to BlueID.</summary>
    public string? BlueIdClientId { get; init; }

    /// <summary>Other clients of BlueChat's own that get the whole API (BC_BLUEID_FIRST_PARTY_CLIENTS, comma-separated); every
    /// other application keeps to the public API by its scopes (docs/00 D89).</summary>
    public IReadOnlySet<string> FirstPartyClients { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>PEM of the client's private key (its public JWKS is registered at BlueID).</summary>
    public string? BlueIdPrivateKeyPem { get; init; }

    public string? BlueIdKeyId { get; init; }

    /// <summary>The mail domain of channel addresses (BC_CHANNEL_EMAIL_DOMAIN, T-754), e.g. <c>channels.chat.example.com</c>; unset: no channel
    /// e-mail. Mail to it reaches <c>POST /api/v1/inbound/channel-mail</c> from the mail system.</summary>
    public string? ChannelEmailDomain { get; init; }

    /// <summary>The bearer the mail system sends with each received channel e-mail or meeting reply (BC_INBOUND_MAIL_SECRET); unset: none accepted.</summary>
    public string? InboundMailSecret { get; init; }

    /// <summary>The mail domain calendar apps send meeting answers to (BC_MEETING_REPLY_DOMAIN, T-977), e.g. <c>replies.chat.example.com</c>; mail to
    /// it reaches <c>POST /api/v1/inbound/meeting-reply</c>. Null, also without the inbound secret: invitations name the organiser's own address.</summary>
    public string? MeetingReplyDomain { get; init; }

    /// <summary>BlueAdmin's address (BC_BLUEADMIN_URL), for the organisation's custom app tiles (P-CHAT-15, BlueAdmin contract 2.5); unset:
    /// no tiles.</summary>
    public string? BlueAdminUrl { get; init; }

    /// <summary>BlueAdmin's resource at BlueID (BC_BLUEADMIN_RESOURCE, BID_RESOURCE_ADMIN there), the target of the launcher.read exchange.</summary>
    public string? BlueAdminResource { get; init; }

    /// <summary>The root BlueAdmin's TLS certificate chains to (BC_BLUEADMIN_CA_FILE), when not a public one: in development BlueAdmin's
    /// own Caddy root, not BlueID's. Unset: the system's trust.</summary>
    public string? BlueAdminCaFile { get; init; }

    /// <summary>Bearer BlueID sends with pushed security events, when the registration sets one.</summary>
    public string? BlueIdEventToken { get; init; }

    /// <summary>Also fetch security events by polling (RFC 8936, contract 7.4) when BlueID cannot push to this API.</summary>
    public bool BlueIdPollEvents { get; init; }

    /// <summary>Seconds between directory delta rounds per served tenant (docs/00 D83); 0 turns the sync off.</summary>
    public int DirectorySyncSeconds { get; init; } = 900;

    /// <summary>A root certificate to trust for BlueID only (BlueID dev's Caddy CA); unset: the OS trust store.</summary>
    public string? BlueIdCaFile { get; init; }

    /// <summary>Plain-HTTP BlueID only in development and tests.</summary>
    public bool BlueIdRequireHttps { get; init; } = true;

    /// <summary>Public URL of the web app (CORS origin of the API and Gateway).</summary>
    public required string WebUrl { get; init; }

    /// <summary>CIDR ranges of reverse proxies whose X-Forwarded-For is trusted.</summary>
    public IReadOnlyList<string> TrustedProxies { get; init; } = [];

    /// <summary>
    /// Internal networks outgoing webhooks, bots and change notifications may call besides public addresses (BC_CALLBACK_ALLOW_NETWORKS);
    /// empty in production. For a bot run on the same host in development.
    /// </summary>
    public IReadOnlyList<System.Net.IPNetwork> CallbackAllowNetworks { get; init; } = [];

    /// <summary>Those calls may use plain http (BC_CALLBACK_ALLOW_HTTP=true); development only.</summary>
    public bool CallbackAllowHttp { get; init; }

    /// <summary>
    /// E-mail addresses given the TenantAdmin role the first time they sign in, when their tenant has no admin yet
    /// (bootstrap of a new tenant; afterwards admins assign roles in the admin centre).
    /// </summary>
    public IReadOnlySet<string> BootstrapAdmins { get; init; } = new HashSet<string>();

    /// <summary>BlueID tenant ids whose users are platform administrators (all tenants).</summary>
    public IReadOnlySet<string> PlatformTenants { get; init; } = new HashSet<string>();

    public string LogDirectory { get; init; } = "logs";

    /// <summary>S3 store (docs/00 Z5). The API needs it for files and refuses to start without it; the Gateway does not.</summary>
    public Storage.S3Options? S3 { get; init; }

    /// <summary>Bucket for chat and channel files.</summary>
    public string FilesBucket { get; init; } = "bc-files";

    /// <summary>Where recorders put finished recordings (docs/00 D43).</summary>
    public string RecordingsBucket { get; init; } = "bc-recordings";

    /// <summary>BC_RECORDING_DEPLOYED=false: this installation runs no recorder on purpose, so none answering is no fault (P-CHAT-22).</summary>
    public bool RecordingDeployed { get; init; } = true;

    /// <summary>Web Push (docs/00 D26); null (no BC_VAPID_PRIVATE_KEY) turns push off.</summary>
    public Push.PushOptions? Push { get; init; }

    /// <summary>Outgoing mail (missed activity emails, docs/00 D28); null (no BC_SMTP_HOST) sends none.</summary>
    public Mail.SmtpOptions? Smtp { get; init; }

    public Storage.S3Options RequireS3() => S3 ?? throw new InvalidOperationException(
        "Required environment variable BC_S3_ENDPOINT (with BC_S3_ACCESS_KEY and BC_S3_SECRET_KEY) is not set. See deploy/.env.example.");

    /// <summary>The API signs web users in at BlueID with its own client (docs/00 D32): client id and private key.</summary>
    public void RequireBlueIdClient()
    {
        if (string.IsNullOrEmpty(BlueIdClientId) || string.IsNullOrEmpty(BlueIdPrivateKeyPem))
        {
            throw new InvalidOperationException(
                "Required environment variables BC_BLUEID_CLIENT_ID and BC_BLUEID_KEY_FILE (with BC_BLUEID_KEY_ID) are not set. See deploy/.env.example.");
        }
    }

    public static BcSettings Load(IConfiguration config)
    {
        string Required(string key)
        {
            var v = config[key];
            return string.IsNullOrWhiteSpace(v)
                ? throw new InvalidOperationException($"Required environment variable {key} is not set. See deploy/.env.example.")
                : v;
        }

        static string? Optional(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();

        static IReadOnlyList<string> List(string? v) =>
            (v ?? "").Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return new BcSettings
        {
            DbConnection = WithPoolSize(Required("BC_DB_CONNECTION"), config["BC_DB_MAX_POOL"]),
            Valkey = Required("BC_VALKEY"),
            BlueIdAuthority = Required("BC_BLUEID_AUTHORITY").TrimEnd('/'),
            BlueIdResource = Required("BC_BLUEID_RESOURCE").TrimEnd('/'),
            BlueIdClientId = Optional(config["BC_BLUEID_CLIENT_ID"]),
            FirstPartyClients = (Optional(config["BC_BLUEID_FIRST_PARTY_CLIENTS"]) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToHashSet(StringComparer.Ordinal),
            BlueIdPrivateKeyPem = Optional(config["BC_BLUEID_KEY_FILE"]) is { } keyFile ? File.ReadAllText(keyFile) : null,
            BlueIdKeyId = Optional(config["BC_BLUEID_KEY_ID"]),
            BlueIdEventToken = Optional(config["BC_BLUEID_EVENT_TOKEN"]),
            BlueAdminUrl = Optional(config["BC_BLUEADMIN_URL"])?.TrimEnd('/'),
            ChannelEmailDomain = Optional(config["BC_CHANNEL_EMAIL_DOMAIN"])?.Trim().ToLowerInvariant(),
            InboundMailSecret = Optional(config["BC_INBOUND_MAIL_SECRET"]),
            MeetingReplyDomain = Optional(config["BC_INBOUND_MAIL_SECRET"]) is null ? null : Optional(config["BC_MEETING_REPLY_DOMAIN"])?.ToLowerInvariant(),
            BlueAdminResource = Optional(config["BC_BLUEADMIN_RESOURCE"]),
            BlueAdminCaFile = Optional(config["BC_BLUEADMIN_CA_FILE"]),
            BlueIdCaFile = Optional(config["BC_BLUEID_CA_FILE"]),
            BlueIdPollEvents = string.Equals(config["BC_BLUEID_POLL_EVENTS"], "true", StringComparison.OrdinalIgnoreCase),
            DirectorySyncSeconds = int.TryParse(config["BC_DIRECTORY_SYNC_SECONDS"], out var directorySeconds) && directorySeconds >= 0 ? directorySeconds : 900,
            BlueIdRequireHttps = !string.Equals(config["BC_BLUEID_ALLOW_HTTP"], "true", StringComparison.OrdinalIgnoreCase),
            WebUrl = Required("BC_WEB_URL").TrimEnd('/'),
            TrustedProxies = List(config["BC_TRUSTED_PROXIES"]),
            CallbackAllowNetworks = List(config["BC_CALLBACK_ALLOW_NETWORKS"]).Select(cidr => System.Net.IPNetwork.TryParse(cidr, out var network) ? network
                : throw new InvalidOperationException($"BC_CALLBACK_ALLOW_NETWORKS: {cidr} is not a CIDR range.")).ToList(),
            CallbackAllowHttp = string.Equals(config["BC_CALLBACK_ALLOW_HTTP"], "true", StringComparison.OrdinalIgnoreCase),
            BootstrapAdmins = List(config["BC_BOOTSTRAP_ADMINS"]).Select(e => e.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal),
            PlatformTenants = List(config["BC_PLATFORM_TENANTS"]).ToHashSet(StringComparer.Ordinal),
            LogDirectory = config["BC_LOG_DIR"] ?? "logs",
            S3 = string.IsNullOrWhiteSpace(config["BC_S3_ENDPOINT"]) ? null : new Storage.S3Options
            {
                Endpoint = new Uri(config["BC_S3_ENDPOINT"]!),
                Region = config["BC_S3_REGION"] ?? "garage",
                AccessKey = Required("BC_S3_ACCESS_KEY"),
                SecretKey = Required("BC_S3_SECRET_KEY"),
            },
            FilesBucket = config["BC_S3_BUCKET_FILES"] ?? "bc-files",
            RecordingsBucket = config["BC_S3_BUCKET_RECORDINGS"] ?? "bc-recordings",
            RecordingDeployed = !string.Equals(config["BC_RECORDING_DEPLOYED"], "false", StringComparison.OrdinalIgnoreCase),
            Push = string.IsNullOrWhiteSpace(config["BC_VAPID_PRIVATE_KEY"]) ? null : new Push.PushOptions
            {
                VapidPrivateKey = config["BC_VAPID_PRIVATE_KEY"]!,
                Subject = config["BC_VAPID_SUBJECT"] ?? Required("BC_WEB_URL").TrimEnd('/'),
                AllowedOrigins = List(config["BC_PUSH_ALLOWED_ORIGINS"]),
            },
            Smtp = string.IsNullOrWhiteSpace(config["BC_SMTP_HOST"]) ? null : new Mail.SmtpOptions
            {
                Host = config["BC_SMTP_HOST"]!,
                Port = int.TryParse(config["BC_SMTP_PORT"], out var smtpPort) ? smtpPort : 587,
                Security = Enum.TryParse<Mail.SmtpSecurity>(config["BC_SMTP_SECURITY"], ignoreCase: true, out var security) ? security : Mail.SmtpSecurity.StartTls,
                User = string.IsNullOrWhiteSpace(config["BC_SMTP_USER"]) ? null : config["BC_SMTP_USER"],
                Password = config["BC_SMTP_PASSWORD"],
                From = Required("BC_MAIL_FROM"),
            },
        };
    }

    /// <summary>BC_DB_MAX_POOL caps this process's connections unless the connection string sets one; connections are not reset
    /// when returned to the pool unless the connection string says so.</summary>
    public static string WithPoolSize(string connection, string? maxPool)
    {
        var b = new NpgsqlConnectionStringBuilder(connection);
        if (int.TryParse(maxPool, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var max) && max > 0
            && !connection.Contains("Pool Size", StringComparison.OrdinalIgnoreCase))
        {
            b.MaxPoolSize = max;
        }

        // EF Core opens and closes a pooled connection around each query; resetting it (DISCARD ALL) costs a round trip
        // every time. BlueChat keeps no session state (no SET, temporary tables, LISTEN or session advisory locks), so the
        // reset is skipped unless the connection string asks for it (docs/00 D68).
        if (!connection.Contains("Reset On Close", StringComparison.OrdinalIgnoreCase))
        {
            b.NoResetOnClose = true;
        }

        return b.ConnectionString;
    }
}
