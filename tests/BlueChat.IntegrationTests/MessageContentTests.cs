using System.Text.RegularExpressions;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Infrastructure.Chat;
using BlueChat.TestSupport;

namespace BlueChat.IntegrationTests;

/// <summary>Rich text (T-016, T-017) and mentions (T-033, T-034): what survives the server sanitiser, and that no XSS
/// vector does (spec §12, "lọc HTML (bộ mẫu XSS)").</summary>
public sealed class MessageContentTests
{
    private static readonly HashSet<Guid> NoMembers = [];

    /// <summary>T-750: a shared contact keeps its person id and name, and is not a mention (no one is notified).</summary>
    [Fact]
    public void A_shared_contact_is_kept_and_notifies_no_one()
    {
        var person = Guid.NewGuid();
        var body = MessageContent.FromHtml(
            $"<p>Ask <span data-type=\"contact\" data-id=\"{person}\">Binh Tran</span> or <span data-type=\"contact\" data-id=\"nobody\">Fake</span></p>",
            new HashSet<Guid> { person });
        body.Html.Should().Contain($"data-type=\"contact\" data-id=\"{person}\"").And.Contain(">Binh Tran<");
        body.Html.Should().NotContain("data-id=\"nobody\"");
        body.Mentions.Should().BeEmpty();
        body.Text.Should().Be("Ask Binh Tran or Fake");
    }

    [Fact]
    public void Formatting_lists_tables_links_and_code_blocks_survive()
    {
        var body = MessageContent.FromHtml("""
            <h2>Plan</h2><p><strong>Bold</strong> <em>it</em> <u>u</u> <s>gone</s> <span style="color: #c00; font-size: 18px">red</span></p>
            <ul><li>one</li><li>two</li></ul><blockquote>quoted</blockquote>
            <pre><code class="language-csharp evil">var x = 1;</code></pre>
            <table><tbody><tr><td>a</td><td>b</td></tr></tbody></table>
            <p><a href="https://example.com/x">link</a></p>
            """, NoMembers);
        body.Html.Should().Contain("<h2>Plan</h2>").And.Contain("<strong>Bold</strong>").And.Contain("<li>two</li>")
            .And.Contain("<code class=\"language-csharp\">").And.Contain("<td>b</td>").And.Contain("color: rgba(204, 0, 0, 1)");
        body.Html.Should().Contain("href=\"https://example.com/x\"").And.Contain("rel=\"noopener noreferrer nofollow\"").And.Contain("target=\"_blank\"");
        body.Html.Should().NotContain("evil");
        body.Text.Should().Contain("Plan\n").And.Contain("one\ntwo\n").And.Contain("var x = 1;").And.Contain("a\tb\t");
    }

    public static TheoryData<string> XssVectors() =>
    [
        "<script>alert(1)</script>hi",
        "<img src=x onerror=alert(1)>hi",
        "<a href=\"javascript:alert(1)\">hi</a>",
        "<a href=\"jav&#x09;ascript:alert(1)\">hi</a>",
        "<a href=\"data:text/html;base64,PHNjcmlwdD5hbGVydCgxKTwvc2NyaXB0Pg==\">hi</a>",
        "<svg onload=alert(1)>hi</svg>",
        "<iframe src=\"https://evil.example\"></iframe>hi",
        "<p style=\"background-image: url(javascript:alert(1))\">hi</p>",
        "<p style=\"width: expression(alert(1))\">hi</p>",
        "<span data-type=\"mention\" data-id=\"everyone\" onmouseover=\"alert(1)\">@all</span>",
        "<math><mtext><table><mglyph><style><img src=x onerror=alert(1)></style></mglyph></table></mtext></math>hi",
        "<noscript><p title=\"</noscript><img src=x onerror=alert(1)>\">hi</p></noscript>",
        "<form action=\"https://evil.example\"><input name=x></form>hi",
        "<object data=\"https://evil.example/x.swf\"></object>hi",
        "<base href=\"https://evil.example/\">hi",
        "<meta http-equiv=\"refresh\" content=\"0;url=https://evil.example\">hi",
        "<div style=\"position: fixed; inset: 0\">hi</div>",
        "<a href=\"  JaVaScRiPt:alert(1)\">hi</a>",
        "<a href=\"&#106;avascript:alert(1)\">hi</a>",
        "<a href=\"&#x6A;&#x61;&#x76;&#x61;&#x73;&#x63;&#x72;&#x69;&#x70;&#x74;:alert(1)\">hi</a>",
        "<a href=\"vbscript:msgbox(1)\">hi</a>",
        "<img src=\"x\" srcset=\"javascript:alert(1)\">hi",
        "<table background=\"javascript:alert(1)\"><tr><td>hi</td></tr></table>",
        "<details open ontoggle=alert(1)>hi</details>",
        "<svg><use href=\"data:image/svg+xml;base64,PHN2Zz48c2NyaXB0PmFsZXJ0KDEpPC9zY3JpcHQ+PC9zdmc+#x\"></use></svg>hi",
        "<span style=\"color: red; behavior: url(x.htc)\">hi</span>",
        "<code><script>alert(1)</script></code>",
        "<pre><img src=x onerror=alert(1)></pre>",
        "<a href=\"https://ok.example\" onclick=\"alert(1)\" target=\"_top\">hi</a>",
        "<p><style>p { background: url(javascript:alert(1)) }</style>hi</p>",
        "<textarea><img src=x onerror=alert(1)></textarea>hi",
        "<template><img src=x onerror=alert(1)></template>hi",
        // Found by the fuzz test: mention markers and link targets on the wrong elements.
        "<a data-id=\" jAvAsCrIpT:alert(1)\" href=\"https://ok.example\">hi</a>",
        "<table href=\"expression(alert(1))\"><tr><td>hi</td></tr></table>",
        "<span data-id=\"javascript:alert(1)\">hi</span>",
    ];

    [Theory]
    [InlineData("<span style=\"font-size: 20px; color: #c00\">x</span>", "font-size: 20px", true)]
    [InlineData("<span style=\"color: rgb(1, 2, 3)\">x</span>", "color: rgba(1, 2, 3, 1)", true)]
    [InlineData("<span style=\"color: red\">x</span>", "color: rgba(255, 0, 0, 1)", true)]
    [InlineData("<span style=\"font-size: 9999px\">x</span>", "9999px", false)]
    [InlineData("<span style=\"font-size: 100vw\">x</span>", "100vw", false)]
    [InlineData("<p style=\"text-align: center\">x</p>", "center", true)]
    [InlineData("<span style=\"background-color: #fff176\">x</span>", "background-color: rgba(255, 241, 118, 1)", true)] // highlight, T-336
    public void Only_the_editors_css_values_are_kept(string html, string value, bool kept) =>
        MessageContent.FromHtml(html, NoMembers).Html.Contains(value, StringComparison.Ordinal).Should().Be(kept);

    [Theory]
    [InlineData("<p>hi <span data-type=\"emoji\" data-id=\"custom:0b9e2c1a-8d1f-4c3a-9b8e-1f2a3b4c5d6e\">:party:</span></p>",
        "<span data-type=\"emoji\" data-id=\"custom:0b9e2c1a-8d1f-4c3a-9b8e-1f2a3b4c5d6e\">:party:</span>", "hi :party:")]
    [InlineData("<p><span data-type=\"emoji\" data-id=\"custom:0b9e2c1a-8d1f-4c3a-9b8e-1f2a3b4c5d6e\"><b>x</b> evil</span></p>",
        "<span data-type=\"emoji\" data-id=\"custom:0b9e2c1a-8d1f-4c3a-9b8e-1f2a3b4c5d6e\">:emoji:</span>", ":emoji:")]
    [InlineData("<p><span data-type=\"emoji\" data-id=\"javascript:alert(1)\">:x:</span></p>", "<span>:x:</span>", ":x:")]
    public void Organisation_emojis_in_text_keep_a_well_formed_key_and_label(string html, string expected, string text)
    {
        var body = MessageContent.FromHtml(html, NoMembers);
        body.Html.Should().Contain(expected);
        body.Text.Should().Be(text);
    }

    /// <summary>Fuzz (spec §12): random mixes of tags, attributes, protocols, entities and broken nesting, repeatable by
    /// the seed; whatever comes in, nothing dangerous comes out.</summary>
    [Fact]
    public void Random_markup_never_yields_anything_dangerous()
    {
        string[] tags = ["p", "a", "img", "svg", "math", "script", "style", "iframe", "span", "code", "pre", "table", "td", "noscript", "template",
            "textarea", "details", "object", "form", "base", "meta", "mglyph", "use", "xmp", "plaintext", "title"];
        string[] attributes = ["href", "src", "srcset", "style", "onerror", "onload", "onclick", "data-type", "data-id", "class", "title", "formaction",
            "xlink:href", "background", "action", "ontoggle"];
        string[] values = ["javascript:alert(1)", " jAvAsCrIpT:alert(1)", "&#106;avascript:alert(1)", "java	script:alert(1)", "vbscript:x",
            "data:text/html,<script>alert(1)</script>", "url(javascript:alert(1))", "expression(alert(1))", "position:fixed", "font-size: 9999px", "font-size:100vw; color:red", "mention",
            "language-js", "https://ok.example", "\"><img src=x onerror=alert(1)>", "</p><script>alert(1)</script>"];
        var random = new Random(20261129);
        var problems = new List<string>();
        for (var round = 0; round < 10000; round++)
        {
            var html = new System.Text.StringBuilder();
            for (var piece = random.Next(1, 8); piece > 0; piece--)
            {
                var tag = tags[random.Next(tags.Length)];
                html.Append('<').Append(tag);
                for (var count = random.Next(0, 3); count > 0; count--)
                {
                    html.Append(' ').Append(attributes[random.Next(attributes.Length)]).Append("=\"").Append(values[random.Next(values.Length)]).Append('"');
                }

                html.Append('>').Append(random.Next(3) == 0 ? "<script>alert(1)</script>" : "text");
                if (random.Next(3) != 0)
                {
                    html.Append("</").Append(tags[random.Next(tags.Length)]).Append('>');
                }
            }

            var sanitized = MessageContent.FromHtml(html.ToString(), NoMembers).Html;
            using var document = new AngleSharp.Html.Parser.HtmlParser().ParseDocument("<body>" + sanitized + "</body>");
            foreach (var element in document.Body!.QuerySelectorAll("*"))
            {
                var bad = element.LocalName is "script" or "style" or "iframe" or "img" or "svg" or "math" or "object" or "form" or "base" or "meta"
                    || (element.LocalName != "span" && (element.HasAttribute("data-id") || element.HasAttribute("data-type")))
                    || (element.LocalName != "a" && element.HasAttribute("href"))
                    || Regex.IsMatch(element.GetAttribute("style") ?? "", @"font-size:\s*(?!12px|20px)")
                    || element.Attributes.Any(attribute => attribute.Name.StartsWith("on", StringComparison.Ordinal)
                        || Regex.IsMatch(attribute.Value, @"javascript:|vbscript:|data:|expression\(|url\(|position", RegexOptions.IgnoreCase));
                if (bad)
                {
                    problems.Add($"{html} => {sanitized}");
                    break;
                }
            }
        }

        problems.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(XssVectors))]
    public void No_xss_vector_survives(string html)
    {
        // Judge the result as a browser would: parse it and look at elements and attributes, not at escaped text.
        var sanitized = MessageContent.FromHtml(html, NoMembers).Html;
        using var document = new AngleSharp.Html.Parser.HtmlParser().ParseDocument("<body>" + sanitized + "</body>");
        var allowed = new[] { "p", "br", "strong", "b", "em", "i", "u", "s", "strike", "del", "span", "h1", "h2", "h3", "ul", "ol", "li",
            "blockquote", "pre", "code", "a", "table", "thead", "tbody", "tr", "th", "td", "hr" };
        foreach (var element in document.Body!.QuerySelectorAll("*"))
        {
            allowed.Should().Contain(element.LocalName);
            foreach (var attribute in element.Attributes)
            {
                attribute.Name.Should().NotStartWith("on");
                var value = attribute.Value.ToLowerInvariant();
                value.Should().NotContain("javascript:").And.NotContain("vbscript:").And.NotContain("data:").And.NotContain("expression(").And.NotContain("url(")
                    .And.NotContain("position");
            }
        }

        document.Body.TextContent.Should().NotContain("alert(1)</script>");
    }

    [Fact]
    public void Mentions_count_only_current_members_and_everyone()
    {
        var member = Guid.NewGuid();
        var stranger = Guid.NewGuid();
        var body = MessageContent.FromHtml($"""
            <p><span data-type="mention" data-id="{member}">@Ann</span> <span data-type="mention" data-id="{stranger}">@Bob</span>
            <span data-type="mention" data-id="everyone">@everyone</span> <span data-type="mention" data-id="{member}">@Ann</span></p>
            """, new HashSet<Guid> { member });
        body.Mentions.Should().Equal(new MessageMention(MessageMention.User, member), new MessageMention(MessageMention.Everyone, null));
        body.Html.Should().NotContain(stranger.ToString()).And.Contain("@Bob");
    }
}

/// <summary>The same content rules through the API, including mentions when editing.</summary>
[Collection(StackCollection.Name)]
public sealed class RichMessageApiTests(StackFixture stack)
{
    [Fact]
    public async Task Rich_messages_store_safe_html_and_validated_mentions_on_send_and_edit()
    {
        var tenant = "chat-" + Guid.NewGuid().ToString("N")[..10];
        var alice = await PersonAsync(tenant, "Alice");
        var bob = await PersonAsync(tenant, "Bob");
        var chat = (await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id })))
            .GetProperty("id").GetGuid();

        var sent = await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new
        {
            clientMessageId = Guid.CreateVersion7(),
            text = "",
            html = $"<p><strong>Hi</strong> <span data-type=\"mention\" data-id=\"{bob.Id}\">@Bob</span><script>x()</script></p>",
        }));
        sent.GetProperty("bodyHtml").GetString().Should().Contain("<strong>Hi</strong>").And.NotContain("script");
        sent.GetProperty("bodyText").GetString().Should().Be("Hi @Bob");
        sent.GetProperty("mentions")[0].GetProperty("userId").GetGuid().Should().Be(bob.Id);

        var id = sent.GetProperty("id").GetGuid();
        var edited = await StackFixture.DataAsync(await alice.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/messages/{id}",
            new { text = "", html = "<p>Hi <span data-type=\"mention\" data-id=\"everyone\">@everyone</span></p>" }));
        edited.GetProperty("mentions")[0].GetProperty("kind").GetString().Should().Be("everyone");

        (await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "", html = "<script>only()</script>" }))
            .StatusCode.Should().Be(System.Net.HttpStatusCode.BadRequest);
    }

    private async Task<(HttpClient Client, Guid Id)> PersonAsync(string tenant, string name)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)));
        var me = await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"));
        return (client, me.GetProperty("userId").GetGuid());
    }
}
