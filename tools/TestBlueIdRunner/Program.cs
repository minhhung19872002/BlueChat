// TEST ONLY. Stand-in BlueID for E2E: dotnet run --project tools/TestBlueIdRunner -- [--port 5190] [--access-seconds 300]
// Users (login → tenant): alice, bob (tenant "acme"), carol (tenant "globex"). Pick one with the cookie test_login
// on the issuer origin, or login_hint.
using System.Globalization;
using BlueChat.TestSupport;

var opts = args.Select((v, i) => (v, i)).Where(x => x.v.StartsWith("--", StringComparison.Ordinal))
    .ToDictionary(x => x.v[2..], x => x.i + 1 < args.Length ? args[x.i + 1] : "");
var port = int.Parse(opts.GetValueOrDefault("port", "5190"), CultureInfo.InvariantCulture);
var seconds = int.Parse(opts.GetValueOrDefault("access-seconds", "300"), CultureInfo.InvariantCulture);

var listenHost = opts.GetValueOrDefault("listen", "127.0.0.1");
var publicAuthority = Environment.GetEnvironmentVariable("BC_TEST_BLUEID_ISSUER");
await using var server = await TestBlueIdOidcServer.StartAsync(port, "bluechat-web", TimeSpan.FromSeconds(seconds),
    listenHost, string.IsNullOrWhiteSpace(publicAuthority) ? null : publicAuthority);
server.AddUser("alice", new TestUser("e2e-alice", "acme", "Alice Nguyễn", "alice@acme.test", "Acme"));
server.AddUser("bob", new TestUser("e2e-bob", "acme", "Bob Trần", "bob@acme.test", "Acme"));
server.AddUser("carol", new TestUser("e2e-carol", "globex", "Carol Smith", "carol@globex.test", "Globex"));
Console.WriteLine($"TEST BlueID ready at {server.Authority} (access tokens {seconds} s)");
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
try
{
    await Task.Delay(Timeout.Infinite, stop.Token);
}
catch (OperationCanceledException)
{
}
