using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Audit;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Realtime;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace BlueChat.IntegrationTests;

/// <summary>BlueID security events (contract 7), BlueChat's application roles (5.3) and the tenant status question (7.7).</summary>
[Collection(StackCollection.Name)]
public sealed class BlueIdEventsTests(StackFixture stack)
{
    private static string NewTenant() => "t-" + Guid.NewGuid().ToString("N")[..10];

    [Fact]
    public async Task A_disabled_user_is_locked_out_at_once_and_their_connections_are_closed()
    {
        var tid = NewTenant();
        var user = TestUser.New(tid, "Bình");
        var token = stack.BlueId.Token(user);
        using var client = stack.Client(token);
        var me = await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"));
        var userId = me.GetProperty("userId").GetGuid();

        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        var kicks = new List<UserControl>();
        await valkey.GetSubscriber().SubscribeAsync(ConnectionKicks.Channel, (_, value) =>
        {
            lock (kicks) kicks.Add(JsonSerializer.Deserialize<UserControl>((byte[])value!, ValkeyUserEventPublisher.Json)!);
        });

        var set = stack.BlueId.SecurityEvent("user.disabled", tid, "user", user.Subject, """{"reason":"admin_action"}""",
            DateTimeOffset.UtcNow.AddSeconds(1));
        (await PushAsync(set)).StatusCode.Should().Be(HttpStatusCode.Accepted);
        // At least once: the same event again changes nothing and is still accepted.
        (await PushAsync(set)).StatusCode.Should().Be(HttpStatusCode.Accepted);

        var refused = await client.GetAsync("/api/v1/me");
        refused.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        refused.Headers.WwwAuthenticate.ToString().Should().Contain("insufficient_claims");
        await WaitForAsync(() => { lock (kicks) return kicks.Any(k => k.UserId == userId && k.Reason == "account_locked"); });

        var (scope, db) = stack.Db();
        await using (scope)
        {
            (await db.Users.IgnoreQueryFilters().SingleAsync(u => u.Id == userId)).Status.Should().Be(UserStatus.Locked);
        }

        // user.enabled: a token issued after the event works again.
        (await PushAsync(stack.BlueId.SecurityEvent("user.enabled", tid, "user", user.Subject, "{}"))).StatusCode.Should().Be(HttpStatusCode.Accepted);
        await Task.Delay(TimeSpan.FromSeconds(2.2));
        using var again = stack.Client(stack.BlueId.Token(user));
        (await again.GetAsync("/api/v1/me")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Revoking_one_session_refuses_only_that_session()
    {
        var tid = NewTenant();
        var phone = TestUser.New(tid, "Nam");
        var laptop = phone with { Session = Guid.NewGuid().ToString("N") };
        using var phoneClient = stack.Client(stack.BlueId.Token(phone));
        using var laptopClient = stack.Client(stack.BlueId.Token(laptop));
        (await phoneClient.GetAsync("/api/v1/me")).StatusCode.Should().Be(HttpStatusCode.OK);

        var set = stack.BlueId.SecurityEvent("user.sessions_revoked", tid, "user", phone.Subject,
            $$"""{"reason":"user_action","sessionIds":["{{phone.Session}}"]}""");
        (await PushAsync(set)).StatusCode.Should().Be(HttpStatusCode.Accepted);

        (await phoneClient.GetAsync("/api/v1/me")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await laptopClient.GetAsync("/api/v1/me")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_suspended_tenant_is_refused_until_it_resumes()
    {
        var tid = NewTenant();
        using var client = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Thu")));
        (await client.GetAsync("/api/v1/me")).StatusCode.Should().Be(HttpStatusCode.OK);

        (await PushAsync(stack.BlueId.SecurityEvent("tenant.suspended", tid, "tenant", tid, """{"reason":"billing"}"""))).StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await client.GetAsync("/api/v1/me")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await TenantAsync(tid)).Status.Should().Be(TenantStatus.Suspended);

        (await PushAsync(stack.BlueId.SecurityEvent("tenant.resumed", tid, "tenant", tid, "{}"))).StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await TenantAsync(tid)).Status.Should().Be(TenantStatus.Active);
        (await client.GetAsync("/api/v1/me")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Events_with_a_foreign_signature_or_the_wrong_content_type_are_refused()
    {
        var tid = NewTenant();
        using var http = stack.Client();
        using var wrongType = new StringContent(stack.BlueId.SecurityEvent("tenant.suspended", tid, "tenant", tid, "{}"), Encoding.ASCII, "application/json");
        (await http.PostAsync("/blueid/events", wrongType)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var forged = stack.BlueId.Token(TestUser.New(tid, "X"));
        var refused = await PushAsync(forged);
        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("err").GetString().Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task BlueIDs_Chat_Admin_role_gives_the_admin_permissions()
    {
        var tid = NewTenant();
        using var plain = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Member")));
        using var admin = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Admin") with { Roles = ["Chat.Admin"] }));
        (await StackFixture.DataAsync(await plain.GetAsync("/api/v1/me"))).GetProperty("permissions").GetArrayLength().Should().Be(0);
        var permissions = (await StackFixture.DataAsync(await admin.GetAsync("/api/v1/me"))).GetProperty("permissions")
            .EnumerateArray().Select(p => p.GetString()!).ToList();
        permissions.Should().BeEquivalentTo(RolePermissions.Of(AdminRole.TenantAdmin));
    }

    [Fact]
    public async Task BlueIDs_CHAT_ADMIN_admin_role_gives_the_admin_permissions()
    {
        // BlueID 1.27 (contract 13.3): bid_admin_roles CHAT_ADMIN, people only, the whole tenant.
        var tid = NewTenant();
        using var admin = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Admin") with { BlueIdAdminRoles = ["CHAT_ADMIN"] }));
        using var other = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Helpdesk") with { BlueIdAdminRoles = ["HELPDESK_ADMIN"] }));
        (await StackFixture.DataAsync(await admin.GetAsync("/api/v1/me"))).GetProperty("permissions").EnumerateArray().Select(p => p.GetString()!)
            .Should().BeEquivalentTo(RolePermissions.Of(AdminRole.TenantAdmin));
        (await StackFixture.DataAsync(await other.GetAsync("/api/v1/me"))).GetProperty("permissions").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task A_deleted_tenant_loses_every_row_and_answers_not_provisioned()
    {
        var tid = NewTenant();
        var alice = TestUser.New(tid, "Alice");
        var bob = TestUser.New(tid, "Bob");
        using var aliceClient = stack.Client(stack.BlueId.Token(alice));
        using var bobClient = stack.Client(stack.BlueId.Token(bob));
        var bobId = (await StackFixture.DataAsync(await bobClient.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var chat = await StackFixture.DataAsync(await aliceClient.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bobId }));
        await StackFixture.DataAsync(await aliceClient.PostAsJsonAsync($"/api/v1/chats/{chat.GetProperty("id").GetGuid()}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "hello" }));
        var other = NewTenant();
        using (var otherClient = stack.Client(stack.BlueId.Token(TestUser.New(other, "Neighbour"))))
        {
            (await otherClient.GetAsync("/api/v1/me")).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        // Contract 7.7 before the deletion.
        var status = await StatusAsync(tid);
        status.GetProperty("provisioned").GetBoolean().Should().BeTrue();
        status.GetProperty("activeUsers").GetInt64().Should().Be(2);
        using (var http = stack.Client())
        {
            using var bad = new HttpRequestMessage(HttpMethod.Get, $"/blueid/tenants/{tid}/status");
            bad.Headers.Authorization = new AuthenticationHeaderValue("Bearer", stack.BlueId.StatusQuestion(tid, signWithForeignKey: true));
            (await http.SendAsync(bad)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            using var otherTenant = new HttpRequestMessage(HttpMethod.Get, $"/blueid/tenants/{tid}/status");
            otherTenant.Headers.Authorization = new AuthenticationHeaderValue("Bearer", stack.BlueId.StatusQuestion(other));
            (await http.SendAsync(otherTenant)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        var tenantId = (await TenantAsync(tid)).Id;
        (await PushAsync(stack.BlueId.SecurityEvent("tenant.deleted", tid, "tenant", tid, """{"deletedAt":"2026-11-30T00:00:00Z"}"""))).StatusCode
            .Should().Be(HttpStatusCode.Accepted);
        (await TenantAsync(tid)).Status.Should().Be(TenantStatus.Deleting);
        (await aliceClient.GetAsync("/api/v1/me")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await StatusAsync(tid)).GetProperty("provisioned").GetBoolean().Should().BeFalse();

        await using (var scope = stack.Api.Services.CreateAsyncScope())
        {
            var purge = scope.ServiceProvider.GetRequiredService<TenantPurge>();
            while (await purge.PurgeNextAsync(CancellationToken.None))
            {
            }
        }

        var (dbScope, db) = stack.Db();
        await using (dbScope)
        {
            var leftovers = await db.Database.SqlQuery<long>($"""
                    SELECT count(*) AS "Value" FROM tenant.tenants WHERE id = {tenantId}
                    UNION ALL SELECT count(*) FROM org.users_cache WHERE tenant_id = {tenantId}
                    UNION ALL SELECT count(*) FROM chat.conversations WHERE tenant_id = {tenantId}
                    UNION ALL SELECT count(*) FROM chat.messages WHERE tenant_id = {tenantId}
                    UNION ALL SELECT count(*) FROM chat.conversation_members WHERE tenant_id = {tenantId}
                    """).ToListAsync();
            leftovers.Should().AllBeEquivalentTo(0L);
            (await db.Tenants.IgnoreQueryFilters().CountAsync(t => t.BlueIdTenantId == other)).Should().Be(1, "only the deleted tenant goes");

            // BUG-350: nothing the deleted organisation's audit rows said is left, yet the chain every other one shares still holds.
            (await db.AuditLogs.CountAsync(a => a.TenantId == tenantId)).Should().Be(0);
            (await db.AuditLogs.AsNoTracking().Where(a => a.NewValue != null).Select(a => a.NewValue!).ToListAsync()).Should().NotContain(v => v.Contains(tid));
            var verifier = dbScope.ServiceProvider.GetRequiredService<AuditChainVerifier>();
            (await verifier.VerifyAsync()).Should().Match<AuditVerification>(v => v.Valid);

            // Emptying a row by hand, as a purge does, is still found: no purge recorded it.
            var victim = await db.AuditLogs.AsNoTracking().Where(a => a.Action == "tenant.provisioned").OrderBy(a => a.Id).FirstAsync();
            await using (await db.Database.BeginTransactionAsync())
            {
                await db.Database.ExecuteSqlAsync($"""
                    UPDATE audit.audit_logs SET tenant_id = NULL, user_id = NULL, actor = NULL, ip = NULL, user_agent = NULL, action = 'purged', entity = NULL,
                        entity_id = NULL, old_value = NULL, new_value = NULL WHERE id = {victim.Id}
                    """);
                (await verifier.VerifyAsync()).Valid.Should().BeFalse();
            }
        }
    }

    private async Task<HttpResponseMessage> PushAsync(string set)
    {
        using var http = stack.Client();
        using var content = new StringContent(set, Encoding.ASCII);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/secevent+jwt");
        return await http.PostAsync("/blueid/events", content);
    }

    private async Task<JsonElement> StatusAsync(string tid)
    {
        using var http = stack.Client();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/blueid/tenants/{tid}/status");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", stack.BlueId.StatusQuestion(tid));
        var response = await http.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<Tenant> TenantAsync(string tid)
    {
        var (scope, db) = stack.Db();
        await using (scope)
        {
            return await db.Tenants.IgnoreQueryFilters().AsNoTracking().SingleAsync(t => t.BlueIdTenantId == tid);
        }
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 50 && !condition(); i++)
        {
            await Task.Delay(100);
        }

        condition().Should().BeTrue();
    }
}
