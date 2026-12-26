using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Audit;
using BlueChat.TestSupport;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>Admins read and export their organisation's audit log (T-243, docs/00 D52).</summary>
[Collection(StackCollection.Name)]
public sealed class AdminAuditLogTests(StackFixture stack)
{
    private HttpClient Admin(string tenant) => stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] }), "en");

    /// <summary>BUG-244: the address and the browser of the request are kept, and the chain covers them; work outside a request has neither.</summary>
    [Fact]
    public async Task A_row_keeps_the_address_and_the_browser_of_its_request()
    {
        var tenant = "aud-" + Guid.NewGuid().ToString("N")[..10];
        var admin = Admin(tenant);
        await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.Messaging, name = "A", settings = new { } }));
        var action = "test." + Guid.NewGuid().ToString("N");
        await using (var scope = stack.Api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BlueChat.Infrastructure.Persistence.BlueChatDbContext>();
            var tenantId = db.AuditLogs.OrderByDescending(a => a.Id).First(a => a.Action == "policy.create").TenantId;
            var http = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
            var context = new DefaultHttpContext();
            context.Connection.RemoteIpAddress = IPAddress.Parse("::ffff:203.0.113.7");
            context.Request.Headers.UserAgent = new string('x', 600);
            http.HttpContext = context;
            await scope.ServiceProvider.GetRequiredService<AuditWriter>().WriteAsync(new AuditEntry(action, AuditResult.Success, tenantId));
            http.HttpContext = null;
            await scope.ServiceProvider.GetRequiredService<AuditWriter>().WriteAsync(new AuditEntry(action, AuditResult.Success, tenantId));
            db.AuditLogs.Where(a => a.Action == action).OrderBy(a => a.Id).Select(a => a.UserAgent).First().Should().HaveLength(512);
        }

        var rows = (await DataAsync(await admin.GetAsync($"/api/v1/admin/audit?action={action}"))).EnumerateArray().ToList();
        rows.Select(r => r.GetProperty("ip").GetString()).Should().Equal(null, "203.0.113.7");
        // The chain is shared by every test of the run: name the row that broke it, whoever wrote it.
        var verified = await DataAsync(await admin.GetAsync("/api/v1/admin/audit/verify"));
        var broken = verified.GetProperty("firstBrokenId") is { ValueKind: JsonValueKind.Number } id ? await RowsAroundAsync(id.GetInt64()) : "";
        verified.GetProperty("valid").GetBoolean().Should().BeTrue("the chain holds, not broken at {0}", broken);
    }

    private async Task<string> RowsAroundAsync(long id)
    {
        await using var scope = stack.Api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BlueChat.Infrastructure.Persistence.BlueChatDbContext>();
        var rows = await db.AuditLogs.AsNoTracking().Where(a => a.Id <= id).OrderByDescending(a => a.Id).Take(2).ToListAsync();
        return string.Join(" after ", rows.Select(a =>
            $"[{a.Id} {a.Action} {a.OccurredAt:O} own hash {AuditWriter.ComputeHash(a).SequenceEqual(a.Hash)} prev {Convert.ToHexString(a.PrevHash)} hash {Convert.ToHexString(a.Hash)} old {a.OldValue} new {a.NewValue}]"));
    }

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

        // Who did it, by name (BUG-244), in the list, in the export and as a keyword.
        rows.Should().OnlyContain(r => r.GetProperty("actor").GetString() == "Admin");
        lines[1].Should().Contain(",Admin,");
        (await DataAsync(await admin.GetAsync("/api/v1/admin/audit?action=policy.&keyword=admin"))).GetArrayLength().Should().Be(3);

        // Without the permission: nothing.
        var member = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Member")), "en");
        (await member.GetAsync("/api/v1/admin/audit")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await member.GetAsync("/api/v1/admin/audit/export")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
