using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BlueChat.TestSupport;

namespace BlueChat.IntegrationTests;

/// <summary>E-mail to a channel (T-754): the address, who may send, the post the mail becomes, the limits, the administrator's switch.</summary>
[Collection(StackCollection.Name)]
public sealed class ChannelEmailTests(StackFixture stack)
{
    private const string Secret = "inbound-test-secret";

    [Fact]
    public async Task Mail_to_a_channel_address_becomes_a_post_with_its_attachments_and_the_original()
    {
        var tenant = "ce-" + Guid.NewGuid().ToString("N")[..10];
        var admin = await PersonAsync(tenant, "Admin", StackFixture.BootstrapAdmin);
        var ann = await PersonAsync(tenant, "Ann", $"ann@{tenant}.test");
        var ben = await PersonAsync(tenant, "Ben", null);
        var outsider = await PersonAsync(tenant, "Out", null);
        var team = await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Sales", firstChannelName = "Chung", memberIds = new[] { ben.Id } }));
        var teamId = team.GetProperty("id").GetGuid();
        var channelId = team.GetProperty("channels")[0].GetProperty("id").GetGuid();
        var url = $"/api/v1/teams/{teamId}/channels/{channelId}/email";

        var none = await StackFixture.DataAsync(await ben.Client.GetAsync(url));
        (none.GetProperty("available").GetBoolean(), none.GetProperty("address").ValueKind).Should().Be((true, JsonValueKind.Null));
        (await outsider.Client.PostAsync(url, null)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Ben gets it; asking again gives the same address; Ann (team owner) sees it and may manage it too.
        var got = await StackFixture.DataAsync(await ben.Client.PostAsync(url, null));
        var address = got.GetProperty("address").GetString()!;
        address.Should().MatchRegex("^[0-9a-f]{20}@channels\\.bluechat\\.test$");
        (await StackFixture.DataAsync(await ben.Client.PostAsync(url, null))).GetProperty("address").GetString().Should().Be(address);
        (await StackFixture.DataAsync(await ann.Client.GetAsync(url))).GetProperty("youMayManage").GetBoolean().Should().BeTrue();

        // Without the inbound secret nothing is accepted.
        (await Deliver(address, Mail("x@example.com", "Hi", "Body"), "wrong")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Deliver("nobody@channels.bluechat.test", Mail("x@example.com", "Hi", "Body"))).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var mail = Mail("Client Co <Buyer@Example.com>", "=?UTF-8?B?QsOhbyBnacOh?= Q3", "Xin chào,\r\nplease see the =\r\nattached quote.",
            ("quote.pdf", "application/pdf", "%PDF-1.4 test"u8.ToArray()));
        var posted = await Deliver(address, mail);
        posted.StatusCode.Should().Be(HttpStatusCode.OK, await posted.Content.ReadAsStringAsync());
        var post = (await StackFixture.DataAsync(await ann.Client.GetAsync($"/api/v1/teams/{teamId}/channels/{channelId}/posts"))).EnumerateArray().First();
        post.GetProperty("subject").GetString().Should().Be("Báo giá Q3");
        var message = post.GetProperty("post");
        message.GetProperty("bodyText").GetString().Should().Be("Xin chào,\nplease see the attached quote.");
        message.GetProperty("via").GetString().Should().Be("Client Co <buyer@example.com>");
        var names = message.GetProperty("attachments").EnumerateArray().Select(a => a.GetProperty("name").GetString()!).ToList();
        names.Should().HaveCount(2);
        names[0].Should().MatchRegex(@"^quote \([0-9a-f]{8}\)\.pdf$");
        names[1].Should().Be("Original email.eml");

        // Only people in the organisation: Ann's own address is one, the client's is not.
        (await ben.Client.PutAsJsonAsync($"{url}/senders", new { senders = "Domains", domains = Array.Empty<string>() })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await outsider.Client.PutAsJsonAsync($"{url}/senders", new { senders = "Anyone" })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync($"{url}/senders", new { senders = "Organization" }));
        await Expect(await Deliver(address, Mail("buyer@example.com", "Again", "x")), HttpStatusCode.Forbidden, "channel_email_sender_refused");
        (await Deliver(address, Mail($"Ann <ann@{tenant}.test>", "Inside", "x"))).StatusCode.Should().Be(HttpStatusCode.OK);
        // Only some domains.
        var domains = await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"{url}/senders", new { senders = "Domains", domains = new[] { "Example.com" } }));
        domains.GetProperty("domains")[0].GetString().Should().Be("example.com");
        (await Deliver(address, Mail("buyer@example.com", "Domain", "x"))).StatusCode.Should().Be(HttpStatusCode.OK);
        await Expect(await Deliver(address, Mail("someone@other.test", "Other", "x")), HttpStatusCode.Forbidden, "channel_email_sender_refused");

        // More than 20 attachments is refused.
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"{url}/senders", new { senders = "Anyone" }));
        var many = Enumerable.Range(1, 21).Select(i => ($"f{i}.txt", "application/octet-stream", new byte[] { 1, 2, 3 })).ToArray();
        await Expect(await Deliver(address, Mail("x@example.com", "Many", "x", many)), HttpStatusCode.BadRequest, "channel_email_limits");

        // The administrator turns e-mail to channels off: the address is no longer shown and mail bounces.
        await StackFixture.DataAsync(await admin.Client.PutAsJsonAsync("/api/v1/admin/messaging-settings", new { priorityAccountChatControl = false, channelEmail = false }));
        (await StackFixture.DataAsync(await ben.Client.GetAsync(url))).GetProperty("available").GetBoolean().Should().BeFalse();
        (await Deliver(address, Mail("x@example.com", "Off", "x"))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        await StackFixture.DataAsync(await admin.Client.PutAsJsonAsync("/api/v1/admin/messaging-settings", new { priorityAccountChatControl = false, channelEmail = true }));

        // Removed: mail bounces; getting one again makes a new address.
        (await StackFixture.DataAsync(await ann.Client.DeleteAsync(url))).GetProperty("address").ValueKind.Should().Be(JsonValueKind.Null);
        (await Deliver(address, Mail("x@example.com", "Gone", "x"))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await StackFixture.DataAsync(await ben.Client.PostAsync(url, null))).GetProperty("address").GetString().Should().NotBe(address);
    }

    private static byte[] Mail(string from, string subject, string text, params (string Name, string Type, byte[] Content)[] files)
    {
        var mail = new StringBuilder();
        mail.Append($"From: {from}\r\nTo: channel\r\nSubject: {subject}\r\nMIME-Version: 1.0\r\n");
        if (files.Length == 0)
        {
            mail.Append($"Content-Type: text/plain; charset=utf-8\r\nContent-Transfer-Encoding: quoted-printable\r\n\r\n{text}\r\n");
            return Encoding.UTF8.GetBytes(mail.ToString());
        }

        mail.Append("Content-Type: multipart/mixed; boundary=\"b1\"\r\n\r\npreamble\r\n--b1\r\n");
        mail.Append($"Content-Type: text/plain; charset=utf-8\r\nContent-Transfer-Encoding: quoted-printable\r\n\r\n{text}\r\n");
        foreach (var (name, type, content) in files)
        {
            mail.Append($"--b1\r\nContent-Type: {type}; name=\"{name}\"\r\nContent-Disposition: attachment; filename=\"{name}\"\r\n");
            mail.Append($"Content-Transfer-Encoding: base64\r\n\r\n{Convert.ToBase64String(content, Base64FormattingOptions.InsertLineBreaks)}\r\n");
        }

        mail.Append("--b1--\r\n");
        return Encoding.UTF8.GetBytes(mail.ToString());
    }

    private async Task<HttpResponseMessage> Deliver(string to, byte[] raw, string secret = Secret)
    {
        using var client = stack.Client(null);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/inbound/channel-mail?to={Uri.EscapeDataString(to)}")
        {
            Content = new ByteArrayContent(raw) { Headers = { ContentType = new MediaTypeHeaderValue("message/rfc822") } },
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        return await client.SendAsync(request);
    }

    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(string tenant, string name, string? email)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name, email)));
        return new Person(client, (await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private static async Task Expect(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.Should().Be(status);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
    }
}
