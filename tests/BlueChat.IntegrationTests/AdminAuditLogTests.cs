using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>Admins read and export their organisation's audit log (T-243, docs/00 D52).</summary>
[Collection(StackCollection.Name)]
public sealed class AdminAuditLogTests(StackFixture stack)
{
    private HttpClient Admin(string tenant) => stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] }), "en");

    [Fact]
    public async Task The_log_shows_only_this_organisations_rows_filters_pages_and_exports_safe_csv()
    {
        var tenant = "aud-" + Guid.NewGuid().ToString("N")[..10];
        var other = "aud-" + Guid.NewGuid().ToString("N")[..10];
        var admin = Admin(tenant);
        var otherAdmin = Admin(other);
        // Audited changes: three policies here (one named like a formula), one in the other organisation.
        foreach (var name in new[] { "A", "B", "=HYPERLINK(\"x\")" })
        {
            await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.Messaging, name, settings = new { } }));
        }

        await DataAsync(await otherAdmin.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.Messaging, name = "Elsewhere", settings = new { } }));

        var rows = (await DataAsync(await admin.GetAsync("/api/v1/admin/audit?action=policy.&limit=2"))).EnumerateArray().ToList();
        rows.Should().HaveCount(2);
        rows.Select(r => r.GetProperty("id").GetInt64()).Should().BeInDescendingOrder();
        var older = (await DataAsync(await admin.GetAsync($"/api/v1/admin/audit?action=policy.&before={rows[1].GetProperty("id").GetInt64()}"))).EnumerateArray().ToList();
        older.Should().ContainSingle("three policy changes in all");
        rows.Concat(older).Should().OnlyContain(r => r.GetProperty("action").GetString() == "policy.create");
        rows.Concat(older).Select(r => r.GetProperty("newValue").GetString()).Should().NotContain(v => v!.Contains("Elsewhere"), "only this organisation's rows");

        var csv = await (await admin.GetAsync("/api/v1/admin/audit/export?action=policy.")).Content.ReadAsStringAsync();
        var lines = csv.TrimStart('﻿').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        lines[0].Should().StartWith("Id,Time,Action,Result");
        lines.Should().HaveCount(4);
        csv.Should().NotContain(",{\"Type\"", "JSON cells are quoted").And.NotContain("Elsewhere");

        // A keyword anywhere in the row, any case, % and _ taken literally (T-733); the export follows it.
        var found = (await DataAsync(await admin.GetAsync("/api/v1/admin/audit?keyword=hyperlink"))).EnumerateArray().ToList();
        found.Should().ContainSingle().Which.GetProperty("newValue").GetString().Should().Contain("HYPERLINK");
        (await DataAsync(await admin.GetAsync("/api/v1/admin/audit?keyword=elsewhere"))).GetArrayLength().Should().Be(0, "only this organisation's rows");
        (await DataAsync(await admin.GetAsync("/api/v1/admin/audit?keyword=%25"))).GetArrayLength().Should().Be(0);
        (await (await admin.GetAsync("/api/v1/admin/audit/export?keyword=HyperLink")).Content.ReadAsStringAsync())
            .TrimStart('\ufeff').Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Should().HaveCount(2);

        // Without the permission: nothing.
        var member = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Member")), "en");
        (await member.GetAsync("/api/v1/admin/audit")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await member.GetAsync("/api/v1/admin/audit/export")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
