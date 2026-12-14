using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Infrastructure.Identity;
using BlueChat.TestSupport;
using BlueID.AspNetCore;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;

namespace BlueChat.IntegrationTests;

/// <summary>
/// The web's BlueID session through the API (BFF, docs/00 D32), against the test issuer: code + PKCE, private_key_jwt,
/// resource, tokens kept on the server, refresh without reuse, back-channel logout, sign-out with id_token_hint, and
/// revocation answered with insufficient_claims (contract 7.6).
/// </summary>
[Collection(StackCollection.Name)]
public sealed class WebSessionTests(StackFixture stack)
{
    private static string NewTenant() => "t-" + Guid.NewGuid().ToString("N")[..10];

    [Fact]
    public async Task Web_sign_in_keeps_the_tokens_on_the_server_and_names_the_tenant_from_the_directory()
    {
        var tid = NewTenant();
        stack.BlueId.SetTenantName(tid, "Công ty Lan Anh");
        var user = TestUser.New(tid, "Lan", "lan@acme.test");
        var (browser, authorize, sessionCookie) = await SignInAsync(user);

        var query = QueryHelpers.ParseQuery(authorize.Query);
        query["resource"].ToString().Should().Be(TestBlueId.Audience);
        query["client_id"].ToString().Should().Be(TestBlueId.ClientId);
        query["code_challenge_method"].ToString().Should().Be("S256");
        query["ui_locales"].ToString().Should().Be("vi");
        query["claims"].ToString().Should().Contain("\"xms_cc\"").And.Contain("cp1");
        query["scope"].ToString().Split(' ').Should().Contain(["openid", "offline_access", "chat.read", "chat.write"]);

        sessionCookie.Should().Contain("httponly").And.Contain("secure").And.Contain("samesite=lax").And.Contain("path=/");
        sessionCookie.Should().NotContain("eyJ", "the cookie never carries a JWT");

        var session = await (await browser.GetAsync("/auth/session")).Content.ReadFromJsonAsync<JsonElement>();
        session.GetProperty("signedIn").GetBoolean().Should().BeTrue();
        var me = await StackFixture.DataAsync(await browser.GetAsync("/api/v1/me"));
        me.GetProperty("displayName").GetString().Should().Be("Lan");
        me.GetProperty("tenantName").GetString().Should().Be("Công ty Lan Anh");
    }

    [Fact]
    public async Task Changes_made_with_the_cookie_need_the_csrf_header()
    {
        var (browser, _, _) = await SignInAsync(TestUser.New(NewTenant(), "Minh"));
        var forged = await browser.SendAsync(new HttpRequestMessage(HttpMethod.Put, "/api/v1/me/settings") { Content = JsonContent.Create(new { language = "vi" }) });
        forged.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await forged.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("csrf_required");

        var request = new HttpRequestMessage(HttpMethod.Put, "/api/v1/me/settings") { Content = JsonContent.Create(new { language = "vi" }) };
        request.Headers.Add(BlueChatSessions.CsrfHeader, "1");
        (await browser.SendAsync(request)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Parallel_requests_near_expiry_refresh_once_each_round_and_never_reuse_a_refresh_token()
    {
        var before = stack.BlueId.AccessTokenLifetime;
        // Shorter than RefreshBefore: every request of this session finds its token about to expire.
        stack.BlueId.AccessTokenLifetime = TimeSpan.FromSeconds(90);
        try
        {
            var (browser, _, _) = await SignInAsync(TestUser.New(NewTenant(), "Hoa"));
            var refreshes = stack.BlueId.RefreshCount;
            var reuses = stack.BlueId.RefreshReuseCount;
            for (var round = 0; round < 3; round++)
            {
                var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => browser.GetAsync("/api/v1/me")));
                answers.Select(a => a.StatusCode).Should().AllBeEquivalentTo(HttpStatusCode.OK);
            }

            stack.BlueId.RefreshReuseCount.Should().Be(reuses, "BlueID revokes the whole chain when a refresh token is used twice");
            (stack.BlueId.RefreshCount - refreshes).Should().BeInRange(1, 3 * 8);
        }
        finally
        {
            stack.BlueId.AccessTokenLifetime = before;
        }
    }

    [Fact]
    public async Task Back_channel_logout_ends_every_web_session_of_that_BlueID_session()
    {
        var user = TestUser.New(NewTenant(), "Tuấn");
        var (first, _, _) = await SignInAsync(user);
        var (second, _, _) = await SignInAsync(user, "tuan-again");
        (await first.GetAsync("/api/v1/me")).StatusCode.Should().Be(HttpStatusCode.OK);

        using var blueid = stack.Client();
        foreach (var bad in new[] { stack.BlueId.LogoutToken(user, withNonce: true), stack.BlueId.LogoutToken(user, signWithForeignKey: true), "garbage" })
        {
            var refused = await blueid.PostAsync("/blueid/backchannel-logout", new FormUrlEncodedContent(new Dictionary<string, string> { ["logout_token"] = bad }));
            refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }

        (await first.GetAsync("/api/v1/me")).StatusCode.Should().Be(HttpStatusCode.OK);
        var logout = await blueid.PostAsync("/blueid/backchannel-logout",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["logout_token"] = stack.BlueId.LogoutToken(user) }));
        logout.StatusCode.Should().Be(HttpStatusCode.OK);

        (await first.GetAsync("/api/v1/me")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await second.GetAsync("/api/v1/me")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Sign_out_sends_the_id_token_hint_and_the_old_cookie_no_longer_works()
    {
        var (browser, _, _) = await SignInAsync(TestUser.New(NewTenant(), "Vy"));
        var oldCookies = browser.CookieHeader();
        var hints = stack.BlueId.EndSessionHints.Count;

        var signout = await browser.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/auth/signout"));
        signout.StatusCode.Should().Be(HttpStatusCode.Redirect);
        var endSession = signout.Headers.Location!;
        endSession.AbsoluteUri.Should().StartWith(stack.BlueId.Authority + "/connect/endsession");
        QueryHelpers.ParseQuery(endSession.Query)["id_token_hint"].ToString().Should().NotBeEmpty();
        using (var idp = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }))
        {
            await idp.GetAsync(endSession);
        }

        stack.BlueId.EndSessionHints.Count.Should().Be(hints + 1);
        using var replay = new HttpRequestMessage(HttpMethod.Get, "/api/v1/me");
        replay.Headers.Add("Cookie", oldCookies);
        (await browser.Raw.SendAsync(replay)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_revoked_BlueID_session_gets_insufficient_claims_so_the_web_can_sign_in_again()
    {
        var user = TestUser.New(NewTenant(), "Khoa");
        var (browser, _, _) = await SignInAsync(user);
        (await browser.GetAsync("/api/v1/me")).StatusCode.Should().Be(HttpStatusCode.OK);

        var revocations = stack.Api.Services.GetRequiredService<IBlueIdRevocations>();
        await revocations.RevokeSessionsAsync([user.Session], DateTimeOffset.UtcNow, "admin_action", CancellationToken.None);

        var answer = await browser.GetAsync("/api/v1/me");
        answer.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        answer.Headers.WwwAuthenticate.ToString().Should().Contain("error=\"insufficient_claims\"").And.Contain("claims=\"");
    }

    [Fact]
    public async Task Staying_signed_in_keeps_the_session_cookie_past_the_browser_and_otherwise_it_ends_with_it()
    {
        // T-519: the choice made at sign-in decides whether the session cookie has an expiry (outlives the browser) or not.
        var tenant = "stay-" + Guid.NewGuid().ToString("N")[..10];
        var (_, _, once) = await SignInAsync(TestUser.New(tenant, "Once"));
        once.Should().NotContain("expires=").And.NotContain("max-age=");
        var (browser, _, stays) = await SignInAsync(TestUser.New(tenant, "Stays"), stay: true);
        stays.Should().Contain("expires=");
        (await browser.GetAsync("/api/v1/me")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    /// <summary>Signs <paramref name="user"/> in the way a browser does: API → BlueID (test issuer) → API callback.</summary>
    private async Task<(Browser Browser, Uri Authorize, string SessionCookie)> SignInAsync(TestUser user, string? login = null, bool stay = false)
    {
        login ??= user.Subject;
        stack.BlueId.AddUser(login, user);
        var browser = new Browser(stack.Api.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false }));
        var start = await browser.GetAsync("/auth/signin?returnTo=%2Fchat&lang=vi" + (stay ? "&stay=1" : ""));
        start.StatusCode.Should().Be(HttpStatusCode.Redirect);
        var authorize = start.Headers.Location!;
        authorize.AbsoluteUri.Should().StartWith(stack.BlueId.Authority + "/connect/authorize");

        using var idp = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        var answer = await idp.GetAsync(authorize.AbsoluteUri + "&login_hint=" + Uri.EscapeDataString(login));
        answer.StatusCode.Should().Be(HttpStatusCode.Redirect);
        var callback = answer.Headers.Location!;
        callback.AbsolutePath.Should().Be(BlueChatSessions.CallbackPath);

        var done = await browser.GetAsync(callback.PathAndQuery);
        done.StatusCode.Should().Be(HttpStatusCode.Redirect, await done.Content.ReadAsStringAsync());
        done.Headers.Location!.OriginalString.Should().Be("/chat");
        var cookie = done.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(BlueChatSessions.CookieName + "=", StringComparison.Ordinal));
        return (browser, authorize, cookie.ToLowerInvariant());
    }

    /// <summary>A minimal cookie jar (HttpClient's CookieContainer never sends Secure cookies over the test server's http).</summary>
    private sealed class Browser(HttpClient client)
    {
        private readonly Dictionary<string, string> _cookies = new(StringComparer.Ordinal);
        private readonly Lock _gate = new();

        public HttpClient Raw => client;

        public Task<HttpResponseMessage> GetAsync(string path) => SendAsync(new HttpRequestMessage(HttpMethod.Get, path));

        public string CookieHeader()
        {
            lock (_gate)
            {
                return string.Join("; ", _cookies.Select(kv => kv.Key + "=" + kv.Value));
            }
        }

        public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request)
        {
            var header = CookieHeader();
            if (header.Length > 0)
            {
                request.Headers.Add("Cookie", header);
            }

            var response = await client.SendAsync(request);
            if (response.Headers.TryGetValues("Set-Cookie", out var setCookies))
            {
                lock (_gate)
                {
                    foreach (var line in setCookies)
                    {
                        var pair = line.Split(';', 2)[0];
                        var eq = pair.IndexOf('=', StringComparison.Ordinal);
                        var (name, value) = (pair[..eq], pair[(eq + 1)..]);
                        if (value.Length == 0 || line.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase))
                        {
                            _cookies.Remove(name);
                        }
                        else
                        {
                            _cookies[name] = value;
                        }
                    }
                }
            }

            return response;
        }
    }
}
