using BlueChat.Infrastructure.Storage;
using BlueChat.Recorder;

System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
var builder = WebApplication.CreateBuilder(args);
var settings = RecorderSettings.Load(builder.Configuration);
string Required(string key) => string.IsNullOrWhiteSpace(builder.Configuration[key])
    ? throw new InvalidOperationException($"Required environment variable {key} is not set. See deploy/.env.example.")
    : builder.Configuration[key]!;

builder.Services.AddSingleton(settings);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<StackExchange.Redis.IConnectionMultiplexer>(_ => StackExchange.Redis.ConnectionMultiplexer.Connect(Required("BC_VALKEY")));
builder.Services.AddSingleton(new S3Options
{
    Endpoint = new Uri(Required("BC_S3_ENDPOINT")),
    Region = builder.Configuration["BC_S3_REGION"] ?? "garage",
    AccessKey = Required("BC_S3_ACCESS_KEY"),
    SecretKey = Required("BC_S3_SECRET_KEY"),
});
builder.Services.AddHttpClient<IObjectStore, S3ObjectStore>();
builder.Services.AddSingleton<RecorderHost>();
// Stopping waits for the recordings to be stored (deploy/docker-compose.yml gives it 10 minutes).
builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromMinutes(9.5));
builder.Services.AddHostedService<RecorderRegistration>();
builder.Services.AddHostedService<RecorderControl>();

var app = builder.Build();
app.MapGet("/health/live", () => Results.Ok());
app.MapGet("/health/ready", (RecorderHost host) => Results.Json(new { recorder = settings.RecorderId, recordings = host.Recordings, capacity = settings.Capacity }));
app.Run();
