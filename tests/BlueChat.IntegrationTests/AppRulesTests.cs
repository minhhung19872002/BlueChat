using BlueChat.Application.Features.Apps;

namespace BlueChat.IntegrationTests;

/// <summary>Where a tab app may run (D87): its content host, exact valid domains, and "*." standing for exactly one label.</summary>
public sealed class AppRulesTests
{
    private static readonly string[] Domains = ["*.cdn.example.com", "login.example.net"];

    [Theory]
    [InlineData("tasks.example.com", true)]
    [InlineData("TASKS.example.com", true)]
    [InlineData("eu.cdn.example.com", true)]
    [InlineData("a.eu.cdn.example.com", false)]
    [InlineData("cdn.example.com", false)]
    [InlineData("evilcdn.example.com", false)]
    [InlineData("login.example.net", true)]
    [InlineData("x.login.example.net", false)]
    [InlineData("example.com", false)]
    public void Hosts(string host, bool allowed) =>
        AppRules.Allows(host, "https://tasks.example.com/tab", Domains).Should().Be(allowed);

    [Theory]
    [InlineData("tasks.example.com", true)]
    [InlineData("*.example.com", true)]
    [InlineData("*.com", false)]
    [InlineData("https://tasks.example.com", false)]
    [InlineData("tasks.example.com/path", false)]
    [InlineData("Tasks.example.com", false)]
    [InlineData("a.*.example.com", false)]
    [InlineData("localhost", false)]
    public void Domain_entries(string domain, bool valid) => AppRules.IsDomain(domain).Should().Be(valid);
}
