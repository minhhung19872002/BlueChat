using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>Supervised chats (T-673; Microsoft Learn "Use supervised chats", updated 2026-10-08, read 2026-12-15).</summary>
[Collection(StackCollection.Name)]
public sealed class SupervisedChatTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(string tenant, string name)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)), "en");
        return new Person(client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private static async Task RefusedAsync(HttpResponseMessage response, string code)
    {
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
    }

    private static async Task<Guid> GroupAsync(Person starter, params Person[] others) =>
        (await DataAsync(await starter.Client.PostAsJsonAsync("/api/v1/chats/group",
            new { title = "Class", participantIds = others.Select(o => o.Id).ToArray() }))).GetProperty("id").GetGuid();

    [Fact]
    public async Task Chat_permission_roles_decide_who_starts_chats_with_whom_and_supervisors_stay()
    {
        var tenant = "sup-" + Guid.NewGuid().ToString("N")[..10];
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] }), "en");
        var teacher = await PersonAsync(tenant, "Teacher");
        var staff = await PersonAsync(tenant, "Staff");
        var student = await PersonAsync(tenant, "Student");
        var pupil = await PersonAsync(tenant, "Pupil");

        // Before supervision: anyone starts a chat with anyone, and that chat stays unsupervised afterwards.
        var before = await GroupAsync(student, pupil, staff);

        // The organisation's default messaging policy turns supervision on: everyone is Restricted by default.
        await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.Messaging, name = "Global",
            settings = new { allowRoleBasedChatPermissions = true, allowRemoveGroupChatMembers = true } }));
        async Task AssignAsync(string name, string role, Person person, bool deleteAny = false)
        {
            var policy = (await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.Messaging, name,
                settings = new { chatPermissionRole = role, allowRemoveGroupChatMembers = true, allowFullChatPermissionUserToDeleteAnyMessage = deleteAny } })))
                .GetProperty("id").GetGuid();
            await DataAsync(await admin.PostAsJsonAsync($"/api/v1/admin/policies/{policy}/assignments", new { userIds = new[] { person.Id } }));
        }

        await AssignAsync("Educators", "Full", teacher);
        await AssignAsync("Staff", "Limited", staff);

        // Restricted "can only start chats with users who have full permissions".
        await RefusedAsync(await student.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = pupil.Id }), "chat_supervision_blocked");
        await RefusedAsync(await student.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = staff.Id }), "chat_supervision_blocked");
        await DataAsync(await student.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = teacher.Id }));
        // Limited "can't start chats with restricted users".
        await RefusedAsync(await staff.Client.PostAsJsonAsync("/api/v1/chats/group",
            new { title = "x", participantIds = new[] { teacher.Id, student.Id } }), "chat_supervision_blocked");
        // Full "can start chats with any user"; a limited person "can be brought into the conversation" there.
        var supervised = await GroupAsync(teacher, student, pupil);
        await RefusedAsync(await student.Client.PostAsJsonAsync($"/api/v1/chats/{supervised}/members", new { userIds = new[] { staff.Id }, history = 2 }),
            "chat_supervision_blocked");
        await DataAsync(await teacher.Client.PostAsJsonAsync($"/api/v1/chats/{supervised}/members", new { userIds = new[] { staff.Id }, history = 2 }));

        // "Supervisors aren't allowed to leave chats and other participants aren't allowed to remove them".
        await RefusedAsync(await teacher.Client.PostAsync($"/api/v1/chats/{supervised}/leave", null), "chat_supervisor_stays");
        await RefusedAsync(await staff.Client.DeleteAsync($"/api/v1/chats/{supervised}/members/{teacher.Id}"), "chat_supervisor_stays");
        await DataAsync(await teacher.Client.DeleteAsync($"/api/v1/chats/{supervised}/members/{pupil.Id}"));

        // T-674 "AllowFullChatPermissionUserToDeleteAnyMessage": off by default, then a supervisor deletes anyone's group chat message.
        var said = (await DataAsync(await student.Client.PostAsJsonAsync($"/api/v1/chats/{supervised}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "hello" }))).GetProperty("id").GetGuid();
        (await DataAsync(await teacher.Client.GetAsync("/api/v1/me"))).GetProperty("deleteAnyChatMessage").GetBoolean().Should().BeFalse();
        (await teacher.Client.DeleteAsync($"/api/v1/chats/{supervised}/messages/{said}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await AssignAsync("Educators who moderate", "Full", teacher, deleteAny: true);
        (await DataAsync(await teacher.Client.GetAsync("/api/v1/me"))).GetProperty("deleteAnyChatMessage").GetBoolean().Should().BeTrue();
        await DataAsync(await teacher.Client.DeleteAsync($"/api/v1/chats/{supervised}/messages/{said}"));
        (await staff.Client.DeleteAsync($"/api/v1/chats/{supervised}/messages/{said}")).StatusCode.Should().NotBe(HttpStatusCode.OK);

        // Chats from before supervision are left as they were.
        var newcomer = await PersonAsync(tenant, "Newcomer");
        await DataAsync(await student.Client.PostAsJsonAsync($"/api/v1/chats/{before}/members", new { userIds = new[] { newcomer.Id }, history = 2 }));
    }
}
