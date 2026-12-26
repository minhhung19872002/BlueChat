// TEST ONLY. Stand-in BlueID for the E2E stack:
//   dotnet run --project tools/TestBlueIdRunner -- [--port 5190] [--access-seconds 900] [--client-key-out path] [--seed-api url] [--photos folder]
// Users (login → tenant): alice, bob (tenant "acme"), carol (tenant "globex"), the acceptance groups' people of acme.test. Pick one with the cookie test_login on the
// issuer's origin, or login_hint. --client-key-out writes BlueChat's client key (BC_BLUEID_KEY_FILE of the API).
using System.Globalization;
using BlueChat.TestSupport;

var opts = args.Select((v, i) => (v, i)).Where(x => x.v.StartsWith("--", StringComparison.Ordinal))
    .ToDictionary(x => x.v[2..], x => x.i + 1 < args.Length ? args[x.i + 1] : "");
var port = int.Parse(opts.GetValueOrDefault("port", "5190"), CultureInfo.InvariantCulture);
var seconds = int.Parse(opts.GetValueOrDefault("access-seconds", "900"), CultureInfo.InvariantCulture);

var listenHost = opts.GetValueOrDefault("listen", "127.0.0.1");
var publicAuthority = Environment.GetEnvironmentVariable("BC_TEST_BLUEID_ISSUER");
await using var server = await TestBlueId.StartAsync(port, listenHost, string.IsNullOrWhiteSpace(publicAuthority) ? null : publicAuthority);
server.AccessTokenLifetime = TimeSpan.FromSeconds(seconds);
server.AddUser("alice", new TestUser("e2e-alice", "acme", "Alice Nguyễn", "alice@acme.test"));
server.AddUser("bob", new TestUser("e2e-bob", "acme", "Bob Trần", "bob@acme.test"));
server.AddUser("carol", new TestUser("e2e-carol", "globex", "Carol Smith", "carol@globex.test"));
// The people the acceptance groups play (tests/phase0/accept, TEST_ISSUER): each signs in with the address as login.
foreach (var name in new[] { "Acme Admin", "Ana Nguyen", "Ana Wang", "Chloe Le", "Aroha Nguyen", "Agnieszka Tupou", "Ana Ivanova", "Ana Sharma" })
{
    var login = name == "Acme Admin" ? "admin" : name.ToLowerInvariant().Replace(' ', '.');
    server.AddUser($"{login}@acme.test", new TestUser($"e2e-{login}", "acme", name, $"{login}@acme.test"));
}
server.SetTenantName("acme", "Acme");
server.SetTenantName("globex", "Globex");
// Photos of people in the directory (T-968): "<tenant>/<subject>.png" under the folder.
if (opts.GetValueOrDefault("photos") is { Length: > 0 } photos)
{
    foreach (var file in Directory.EnumerateFiles(photos, "*.png", SearchOption.AllDirectories))
    {
        server.PutPhoto(Path.GetFileName(Path.GetDirectoryName(file))!, Path.GetFileNameWithoutExtension(file), File.ReadAllBytes(file));
    }
}

if (opts.GetValueOrDefault("client-key-out") is { Length: > 0 } keyOut)
{
    File.Copy(server.ClientKeyFile, keyOut, overwrite: true);
}

Console.WriteLine($"TEST BlueID ready at {server.Authority} (access tokens {seconds} s, client {TestBlueId.ClientId})");
// --seed-api http://api:8080 (or BC_TEST_SEED_API): fill the stack with the sample data of spec 14.2 once it is up (docs/00 D70).
var seedApi = opts.GetValueOrDefault("seed-api") is { Length: > 0 } seedArg ? seedArg : Environment.GetEnvironmentVariable("BC_TEST_SEED_API");
if (!string.IsNullOrWhiteSpace(seedApi))
{
    _ = Task.Run(async () =>
    {
        try
        {
            foreach (var (tenant, people) in await SampleData.For(server, new Uri(seedApi)).RunAsync(CancellationToken.None))
            {
                Console.WriteLine(people > 0 ? $"Sample data for {tenant}: {people} people." : $"Sample data for {tenant} was there already.");
            }
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Sample data failed: {error.Message}");
        }
    });
}
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
try
{
    await Task.Delay(Timeout.Infinite, stop.Token);
}
catch (OperationCanceledException)
{
}
