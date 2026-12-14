using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.TestSupport;

namespace BlueChat.IntegrationTests;

/// <summary>Custom admin roles (T-527): made from chosen permissions, never more than the maker holds, given to people of the organisation.</summary>
[Collection(StackCollection.Name)]
public sealed class CustomRolesTests(StackFixture stack)
{
    private const string Roles = "/api/v1/admin/custom-roles";

    [Fact]
    public async Task An_administrator_makes_a_role_for_managing_policies_and_gives_it_to_someone()
    {
        var tenant = "roles-" + Guid.NewGuid().ToString("N")[..10];
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] }), "en");
        var lan = await PersonAsync(tenant, "Lan");
        var minh = await PersonAsync(tenant, "Minh");
        (await lan.Client.GetAsync("/api/v1/admin/policies")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // What the administrator may put in a role: what they hold, minus managing roles.
        var catalog = await StackFixture.DataAsync(await admin.GetAsync(Roles));
        var grantable = catalog.GetProperty("grantable").EnumerateArray().Select(item => item.GetString()).ToList();
        grantable.Should().Contain(["chat.admin.policies.view", "chat.admin.policies.edit"]).And.NotContain(["chat.admin.roles.edit", "chat.admin.compliance.edit"]);
        await RefusedAsync(await admin.PostAsJsonAsync(Roles, new { name = "Too much", permissions = new[] { "chat.admin.compliance.edit" } }),
            HttpStatusCode.Forbidden, "custom_role_permission_not_allowed");
        await RefusedAsync(await admin.PostAsJsonAsync(Roles, new { name = "Roles", permissions = new[] { "chat.admin.roles.edit" } }),
            HttpStatusCode.Forbidden, "custom_role_permission_not_allowed");
        (await admin.PostAsJsonAsync(Roles, new { name = "Empty", permissions = Array.Empty<string>() })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var role = await StackFixture.DataAsync(await admin.PostAsJsonAsync(Roles,
            new { name = " Policy helper ", description = "Looks after meeting and messaging policies", permissions = new[] { "chat.admin.policies.view", "chat.admin.policies.edit" } }));
        var id = role.GetProperty("id").GetGuid();
        role.GetProperty("name").GetString().Should().Be("Policy helper");
        await RefusedAsync(await admin.PostAsJsonAsync(Roles, new { name = "Policy helper", permissions = new[] { "chat.admin.reports.view" } }),
            HttpStatusCode.Conflict, "custom_role_name_taken");

        // Lan gets it and can manage policies at once, and nothing else; people cannot hand out roles.
        await RefusedAsync(await minh.Client.PostAsJsonAsync($"{Roles}/{id}/members", new { userIds = new[] { minh.Id } }), HttpStatusCode.Forbidden, "forbidden");
        var given = await StackFixture.DataAsync(await admin.PostAsJsonAsync($"{Roles}/{id}/members", new { userIds = new[] { lan.Id, lan.Id } }));
        given.GetProperty("members").EnumerateArray().Select(member => member.GetProperty("displayName").GetString()).Should().Equal("Lan");
        Permissions(await StackFixture.DataAsync(await lan.Client.GetAsync("/api/v1/me"))).Should().BeEquivalentTo("chat.admin.policies.view", "chat.admin.policies.edit");
        (await lan.Client.GetAsync("/api/v1/admin/policies")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await lan.Client.GetAsync("/api/v1/admin/audit")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await lan.Client.GetAsync(Roles)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Narrowing the role narrows what Lan can do; taking it away ends it.
        await StackFixture.DataAsync(await admin.PutAsJsonAsync($"{Roles}/{id}", new { name = "Policy viewer", permissions = new[] { "chat.admin.policies.view" } }));
        Permissions(await StackFixture.DataAsync(await lan.Client.GetAsync("/api/v1/me"))).Should().BeEquivalentTo("chat.admin.policies.view");
        await StackFixture.DataAsync(await admin.DeleteAsync($"{Roles}/{id}/members/{lan.Id}"));
        Permissions(await StackFixture.DataAsync(await lan.Client.GetAsync("/api/v1/me"))).Should().BeEmpty();

        // Deleting the role takes it from everyone who had it; every change is audited.
        await StackFixture.DataAsync(await admin.PostAsJsonAsync($"{Roles}/{id}/members", new { userIds = new[] { minh.Id } }));
        Permissions(await StackFixture.DataAsync(await minh.Client.GetAsync("/api/v1/me"))).Should().BeEquivalentTo("chat.admin.policies.view");
        await StackFixture.DataAsync(await admin.DeleteAsync($"{Roles}/{id}"));
        Permissions(await StackFixture.DataAsync(await minh.Client.GetAsync("/api/v1/me"))).Should().BeEmpty();
        (await StackFixture.DataAsync(await admin.GetAsync(Roles))).GetProperty("roles").GetArrayLength().Should().Be(0);
        await RefusedAsync(await admin.PostAsJsonAsync($"{Roles}/{id}/members", new { userIds = new[] { minh.Id } }), HttpStatusCode.NotFound, "custom_role_not_found");
        (await StackFixture.DataAsync(await admin.GetAsync("/api/v1/admin/audit?action=custom_role."))).EnumerateArray()
            .Select(row => row.GetProperty("action").GetString()).Should().BeEquivalentTo(
                ["custom_role.create", "custom_role.assign", "custom_role.update", "custom_role.unassign", "custom_role.assign", "custom_role.delete"]);
    }

    private sealed record Person(HttpClient Client, Guid Id);

    private static List<string?> Permissions(JsonElement me) => me.GetProperty("permissions").EnumerateArray().Select(item => item.GetString()).ToList();

    private static async Task RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.Should().Be(status);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
    }

    private async Task<Person> PersonAsync(string tenant, string name)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)), "en");
        var me = await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"));
        return new Person(client, me.GetProperty("userId").GetGuid());
    }
}
