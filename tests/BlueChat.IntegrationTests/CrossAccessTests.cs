using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.RegularExpressions;
using BlueChat.Api.Controllers;
using BlueChat.TestSupport;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;

namespace BlueChat.IntegrationTests;

/// <summary>Spec §7.2 "cross access": someone outside a conversation, in the same tenant or another one, calling any
/// endpoint of it is refused. The endpoints are found by reflection, so a new one is covered without editing this test.</summary>
[Collection(StackCollection.Name)]
public sealed partial class CrossAccessTests(StackFixture stack)
{
    [Fact]
    public async Task Nobody_outside_a_conversation_can_use_any_of_its_endpoints()
    {
        var tenant = "xa-" + Guid.NewGuid().ToString("N")[..10];
        var alice = await PersonAsync(tenant, "Alice");
        var bob = await PersonAsync(tenant, "Bob");
        var carol = await PersonAsync(tenant, "Carol");
        var outsider = await PersonAsync(tenant, "Outsider");
        var stranger = await PersonAsync("xb-" + Guid.NewGuid().ToString("N")[..10], "Stranger");
        var chat = (await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync("/api/v1/chats/group",
            new { title = "Private", participantIds = new[] { bob.Id, carol.Id } }))).GetProperty("id").GetGuid();
        var message = (await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "secret https://example.com" }))).GetProperty("id").GetGuid();
        var before = (await StackFixture.DataAsync(await alice.Client.GetAsync($"/api/v1/chats/{chat}/messages"))).GetRawText();

        var endpoints = Endpoints().ToList();
        endpoints.Should().HaveCountGreaterThan(30);
        var allowed = new List<string>();
        foreach (var caller in new[] { outsider, stranger })
        {
            foreach (var (method, template) in endpoints)
            {
                var path = "/api/v1/chats/" + RouteParameter().Replace(template, match => match.Groups[1].Value switch
                {
                    "conversationId" => chat.ToString(),
                    "messageId" => message.ToString(),
                    "userId" => bob.Id.ToString(),
                    var other => throw new InvalidOperationException($"No value for {{{other}}} in {template}"),
                });
                // Query values a GET may need (search); the others ignore them.
                using var request = new HttpRequestMessage(new HttpMethod(method), method == "GET" ? path + "?q=secret" : path);
                if (method is "POST" or "PUT" or "PATCH")
                {
                    // One plausible body for every endpoint (unknown fields are ignored), so a refusal is about access and
                    // not about validation.
                    request.Content = JsonContent.Create(new
                    {
                        clientMessageId = Guid.CreateVersion7(), text = "x", html = (string?)null, emoji = "👍", sequence = 1L, title = "x",
                        userIds = new[] { caller.Id }, history = 2, sendAt = DateTimeOffset.UtcNow.AddHours(1), importance = 0,
                        messageId = message, sectionId = (Guid?)null, until = (DateTimeOffset?)null, fileId = (Guid?)null,
                    });
                }

                var response = await caller.Client.SendAsync(request);
                if (response.StatusCode is not (HttpStatusCode.NotFound or HttpStatusCode.Forbidden))
                {
                    allowed.Add($"{caller.Name}: {method} {template} -> {(int)response.StatusCode}");
                }
            }
        }

        allowed.Should().BeEmpty();
        (await StackFixture.DataAsync(await alice.Client.GetAsync($"/api/v1/chats/{chat}/messages"))).GetRawText().Should().Be(before);
    }

    /// <summary>The other resources with their own ids: someone else's scheduled message, section and file.</summary>
    [Fact]
    public async Task Nobody_else_can_use_a_persons_scheduled_messages_sections_or_files()
    {
        var tenant = "xa-" + Guid.NewGuid().ToString("N")[..10];
        var alice = await PersonAsync(tenant, "Alice");
        var bob = await PersonAsync(tenant, "Bob");
        var outsider = await PersonAsync(tenant, "Outsider");
        var stranger = await PersonAsync("xb-" + Guid.NewGuid().ToString("N")[..10], "Stranger");
        var chat = (await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id })))
            .GetProperty("id").GetGuid();
        var scheduled = (await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/scheduled",
            new { text = "later", sendAt = DateTimeOffset.UtcNow.AddHours(2) }))).GetProperty("id").GetGuid();
        var section = (await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync("/api/v1/chats/sections", new { name = "Mine" })))
            .GetProperty("id").GetGuid();
        var file = await FileUploadTests.UploadAsync(alice.Client, chat, "plan.txt", "plan"u8.ToArray());
        await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "file", attachmentIds = new[] { file } }));

        var endpoints = Routes(typeof(ChatsController), "/api/v1/chats/").Concat(Routes(typeof(FilesController), "/api/v1/files/"))
            .Where(route => !route.Template.Contains("{conversationId", StringComparison.Ordinal) && route.Template.Contains('{'))
            .ToList();
        endpoints.Should().HaveCountGreaterThan(8);
        var allowed = new List<string>();
        foreach (var caller in new[] { outsider, stranger })
        {
            foreach (var (method, template) in endpoints)
            {
                var path = RouteParameter().Replace(template, match => match.Groups[1].Value switch
                {
                    "id" => scheduled.ToString(),
                    "sectionId" => section.ToString(),
                    "fileId" => file.ToString(),
                    var other => throw new InvalidOperationException($"No value for {{{other}}} in {template}"),
                });
                using var request = new HttpRequestMessage(new HttpMethod(method), path);
                request.Headers.Add("Tus-Resumable", "1.0.0");
                if (method == "PATCH")
                {
                    request.Content = new ByteArrayContent("more"u8.ToArray());
                    request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/offset+octet-stream");
                    request.Headers.Add("Upload-Offset", "0");
                }
                else if (method is "POST" or "PUT")
                {
                    request.Content = JsonContent.Create(new { text = "taken", name = "taken", sendAt = DateTimeOffset.UtcNow.AddHours(3), conversationIds = Array.Empty<Guid>() });
                }

                var response = await caller.Client.SendAsync(request);
                if (response.StatusCode is not (HttpStatusCode.NotFound or HttpStatusCode.Forbidden))
                {
                    allowed.Add($"{caller.Name}: {method} {template} -> {(int)response.StatusCode}");
                }
            }
        }

        allowed.Should().BeEmpty();
        (await StackFixture.DataAsync(await alice.Client.GetAsync($"/api/v1/chats/{chat}/scheduled")))[0].GetProperty("text").GetString().Should().Be("later");
        (await StackFixture.DataAsync(await alice.Client.GetAsync("/api/v1/chats/sections")))[0].GetProperty("name").GetString().Should().Be("Mine");
    }

    private static IEnumerable<(string Method, string Template)> Routes(Type controller, string prefix) =>
        controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .SelectMany(method => method.GetCustomAttributes<HttpMethodAttribute>())
            .Where(attribute => attribute.Template is not null)
            .SelectMany(attribute => attribute.HttpMethods.Select(verb => (verb, prefix + attribute.Template!)));

    private static IEnumerable<(string Method, string Template)> Endpoints() =>
        typeof(ChatsController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .SelectMany(method => method.GetCustomAttributes<HttpMethodAttribute>())
            .Where(attribute => attribute.Template?.Contains("{conversationId", StringComparison.Ordinal) == true)
            .SelectMany(attribute => attribute.HttpMethods.Select(verb => (verb, attribute.Template!)));

    [GeneratedRegex(@"\{(\w+)(:[^}]*)?\}")]
    private static partial Regex RouteParameter();

    private sealed record Caller(string Name, HttpClient Client, Guid Id);

    private async Task<Caller> PersonAsync(string tenant, string name)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)));
        var me = await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"));
        return new Caller(name, client, me.GetProperty("userId").GetGuid());
    }
}
