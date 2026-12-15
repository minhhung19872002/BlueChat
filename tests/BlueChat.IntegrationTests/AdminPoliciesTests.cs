using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>Admins set the organisation's policies, its defaults and who has which (T-231–T-238, docs/00 D51).</summary>
[Collection(StackCollection.Name)]
public sealed class AdminPoliciesTests(StackFixture stack)
{
    private static async Task<string?> CodeAsync(HttpResponseMessage r) =>
        (await r.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("code", out var c) ? c.GetString() : null;

    [Fact]
    public async Task Admins_create_policies_make_a_default_assign_people_and_the_policy_takes_effect()
    {
        var tenant = "pol-" + Guid.NewGuid().ToString("N")[..10];
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] }), "en");
        var ann = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Ann")), "en");
        var bob = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Bob")), "en");
        var annId = (await DataAsync(await ann.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var bobId = (await DataAsync(await bob.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();

        // People without the permission cannot read or change policies.
        (await ann.GetAsync("/api/v1/admin/policies")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // The first policy of a type becomes the default; unknown keys and values out of range are refused.
        var standard = await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.Messaging, name = "Global", settings = new { } }));
        standard.GetProperty("isDefault").GetBoolean().Should().BeTrue();
        var bad = await admin.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.Messaging, name = "Typo", settings = new { allowEditSentMesages = false } });
        (bad.StatusCode, await CodeAsync(bad)).Should().Be((HttpStatusCode.BadRequest, "policy_settings_invalid"));
        bad = await admin.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.Meeting, name = "Odd", settings = new { newMeetingRecordingExpirationDays = 0 } });
        (bad.StatusCode, await CodeAsync(bad)).Should().Be((HttpStatusCode.BadRequest, "policy_settings_invalid"));
        bad = await admin.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.Update, name = "Later", settings = new { } });
        (bad.StatusCode, await CodeAsync(bad)).Should().Be((HttpStatusCode.BadRequest, "policy_type_unsupported"));

        // A stricter policy assigned to Ann: she can no longer edit her messages; Bob, on the default, still can.
        var locked = await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.Messaging, name = "Locked", settings = new { allowEditSentMessages = false } }));
        var lockedId = locked.GetProperty("id").GetGuid();
        locked.GetProperty("isDefault").GetBoolean().Should().BeFalse();
        (await DataAsync(await admin.PostAsJsonAsync($"/api/v1/admin/policies/{lockedId}/assignments", new { userIds = new[] { annId } })))
            .GetProperty("assigned").GetInt32().Should().Be(1);
        var chat = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bobId }))).GetProperty("id").GetGuid();
        var annMessage = (await DataAsync(await ann.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "hi", importance = 0 })))
            .GetProperty("id").GetGuid();
        var refused = await ann.PutAsJsonAsync($"/api/v1/chats/{chat}/messages/{annMessage}", new { text = "edited" });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "policy_denied"));
        var bobMessage = (await DataAsync(await bob.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "yo", importance = 0 })))
            .GetProperty("id").GetGuid();
        (await bob.PutAsJsonAsync($"/api/v1/chats/{chat}/messages/{bobMessage}", new { text = "yo!" })).StatusCode.Should().Be(HttpStatusCode.OK);

        // Her effective policies: Messaging assigned (every key filled in), the others from the platform.
        var effective = (await DataAsync(await admin.GetAsync($"/api/v1/admin/policies/users/{annId}"))).EnumerateArray().ToList();
        var messaging = effective.Single(e => e.GetProperty("type").GetInt32() == (int)PolicyType.Messaging);
        (messaging.GetProperty("policyName").GetString(), messaging.GetProperty("assigned").GetBoolean()).Should().Be(("Locked", true));
        messaging.GetProperty("settings").GetProperty("allowEditSentMessages").GetBoolean().Should().BeFalse();
        messaging.GetProperty("settings").GetProperty("allowUrlPreviews").GetBoolean().Should().BeTrue();
        effective.Single(e => e.GetProperty("type").GetInt32() == (int)PolicyType.Meeting).GetProperty("settings")
            .GetProperty("newMeetingRecordingExpirationDays").GetInt32().Should().Be(120);

        // The default cannot be deleted until another takes its place; deleting Locked puts Ann back on the default.
        var notYet = await admin.DeleteAsync($"/api/v1/admin/policies/{standard.GetProperty("id").GetGuid()}");
        (notYet.StatusCode, await CodeAsync(notYet)).Should().Be((HttpStatusCode.Conflict, "policy_is_default"));
        (await DataAsync(await admin.PutAsync($"/api/v1/admin/policies/{lockedId}/default", null))).GetProperty("isDefault").GetBoolean().Should().BeTrue();
        (await DataAsync(await admin.GetAsync("/api/v1/admin/policies?type=Messaging"))).EnumerateArray().Count(p => p.GetProperty("isDefault").GetBoolean())
            .Should().Be(1, "one default per type");
        (await bob.PutAsJsonAsync($"/api/v1/chats/{chat}/messages/{bobMessage}", new { text = "yo again" })).StatusCode
            .Should().Be(HttpStatusCode.Forbidden, "the locked policy is now everyone's default");
        await DataAsync(await admin.PutAsync($"/api/v1/admin/policies/{standard.GetProperty("id").GetGuid()}/default", null));
        (await DataAsync(await admin.DeleteAsync($"/api/v1/admin/policies/{lockedId}"))).GetBoolean().Should().BeTrue();
        (await ann.PutAsJsonAsync($"/api/v1/chats/{chat}/messages/{annMessage}", new { text = "edited at last" })).StatusCode.Should().Be(HttpStatusCode.OK);

        // Every change is in the audit log.
        var tenantId = (await DataAsync(await admin.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            db.AuditLogs.Where(a => a.TenantId == tenantId && a.Entity == "policy").Select(a => a.Action).ToList().Should()
                .Contain(["policy.create", "policy.assign", "policy.default", "policy.delete"]);
        }
    }

    [Fact]
    public async Task A_messaging_policy_sets_which_clips_people_may_send()
    {
        // T-633: AllowVideoMessages and AudioMessageEnabledType ("ChatsAndChannels, ChatsOnly, Disabled").
        var tenant = "pol-" + Guid.NewGuid().ToString("N")[..10];
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] }), "en");
        var ann = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Ann")), "en");
        var me = await DataAsync(await ann.GetAsync("/api/v1/me"));
        (me.GetProperty("videoMessages").GetBoolean(), me.GetProperty("audioMessages").GetString()).Should().Be((true, "ChatsAndChannels"));
        await admin.GetAsync("/api/v1/me");
        var bad = await admin.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.Messaging, name = "Odd", settings = new { audioMessageEnabledType = "Everywhere" } });
        (bad.StatusCode, await CodeAsync(bad)).Should().Be((HttpStatusCode.BadRequest, "policy_settings_invalid"));
        var policy = await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.Messaging, name = "Voice in chats", settings = new { allowVideoMessages = false, audioMessageEnabledType = "ChatsOnly" } }));
        await DataAsync(await admin.PostAsJsonAsync($"/api/v1/admin/policies/{policy.GetProperty("id").GetGuid()}/assignments",
            new { userIds = new[] { me.GetProperty("userId").GetGuid() } }));
        me = await DataAsync(await ann.GetAsync("/api/v1/me"));
        (me.GetProperty("videoMessages").GetBoolean(), me.GetProperty("audioMessages").GetString()).Should().Be((false, "ChatsOnly"));
    }
}
