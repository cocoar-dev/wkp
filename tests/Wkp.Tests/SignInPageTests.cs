using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Wkp.Platform.Api;
using Microsoft.AspNetCore.Hosting;
using Npgsql;

namespace Wkp.Tests;

/// <summary>The sign-in page of the service, and the lasting sessions it needs.</summary>
public sealed class SignInPageTests(DatabaseServer server) : IAsyncLifetime
{
    private const string Email = "somebody@example.com";
    private readonly IdentityProvider _provider = new() { Refresh = "first" };
    private readonly List<PlatformHost> _hosts = [];
    private string _database = null!;
    private PlatformHost _host = null!;
    private HttpClient _browser = null!;

    public async ValueTask InitializeAsync()
    {
        var name = DatabaseServer.NewName();
        await server.Create(name);
        _database = server.Name(name);
        _host = await Start();
        _browser = Browser(_host);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var host in _hosts)
        {
            await host.DisposeAsync();
        }

        _provider.Dispose();
    }

    private async Task<PlatformHost> Start(bool ownPage = true)
    {
        var host = new ProxiedHost(_database)
        {
            Auth = new()
            {
                Authority = PlatformHost.Issuer,
                Audience = PlatformHost.Audience,
                ClientId = "wkp-ui",
                ClientSecret = "not-a-secret",
                Scope = "openid offline_access",
                OwnPage = ownPage,
            },
            Configure = _provider.Serve,
        };
        _hosts.Add(host);
        await host.WaitUntilReady();
        return host;
    }

    private static HttpClient Browser(PlatformHost host, string? cookie = null, string address = "203.0.113.7")
    {
        var browser = host.CreateClient(new() { AllowAutoRedirect = false, HandleCookies = cookie is null, BaseAddress = new("https://localhost") });
        browser.DefaultRequestHeaders.Add("X-WKP-Request", "1");
        browser.DefaultRequestHeaders.Add("X-Forwarded-For", address);
        browser.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
        if (cookie is not null)
        {
            browser.DefaultRequestHeaders.Add("Cookie", cookie);
        }

        return browser;
    }

    private Task<HttpResponseMessage> Post(string path, object? body = null) => _browser.PostAsJsonAsync($"/auth/{path}", body ?? new { });

    private async Task<string> SignIn()
    {
        var answer = await Post("code/redeem", new { email = Email, code = "123456" });
        Assert.Equal(HttpStatusCode.NoContent, answer.StatusCode);
        return Cookie(answer);
    }

    private static string Cookie(HttpResponseMessage answer) =>
        Assert.Single(answer.Headers.GetValues("Set-Cookie"), c => c.StartsWith("__Host-wkp=", StringComparison.Ordinal));

    private async Task<string> May(HttpClient? browser = null) =>
        string.Join(' ', (await (browser ?? _browser).GetFromJsonAsync<MeAnswer>("/api/v1/me", PlatformTests.Json))!.Permissions);

    private static async Task<(HttpStatusCode, string?)> Problem(HttpResponseMessage answer) =>
        (answer.StatusCode, JsonDocument.Parse(await answer.Content.ReadAsStringAsync()).RootElement.GetProperty("code").GetString());

    private async Task<T> Scalar<T>(string sql)
    {
        await using var source = NpgsqlDataSource.Create(_database);
        await using var command = source.CreateCommand(sql);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    [Fact]
    public async Task Signs_in_with_a_code()
    {
        Assert.Equal("""{"ownPage":true}""", await _browser.GetStringAsync("/auth/options"));
        Assert.Equal(HttpStatusCode.NoContent, (await Post("code", new { email = $" {Email} " })).StatusCode);
        Assert.Equal((HttpStatusCode.BadRequest, "code_invalid"), await Problem(await Post("code/redeem", new { email = Email, code = "000000" })));
        Assert.Equal(HttpStatusCode.Unauthorized, (await _browser.GetAsync("/api/v1/me")).StatusCode);

        var cookie = await SignIn();
        foreach (var attribute in new[] { "path=/", "secure", "samesite=lax", "httponly", "expires=" })
        {
            Assert.Contains(attribute, cookie, StringComparison.OrdinalIgnoreCase);
        }

        var me = (await _browser.GetFromJsonAsync<MeAnswer>("/api/v1/me", PlatformTests.Json))!;
        Assert.Equal(("u2", "Browser User", "oidc", true), (me.Id, me.Name, me.SignIn, me.Passkeys));
        Assert.Equal(["read", "edit"], me.Permissions);
        // Modgud limits the attempts of each browser, not those of the service.
        Assert.Equal([("mail", "203.0.113.7"), ("code", "203.0.113.7"), ("code", "203.0.113.7")], _provider.ForBrowsers);
        foreach (var secret in new[] { Email, "123456", "not-a-secret", "opaque", "203.0.113.7" })
        {
            Assert.DoesNotContain(secret, _host.Log.All);
        }
    }

    [Fact]
    public async Task Signs_in_with_a_passkey()
    {
        var begun = JsonDocument.Parse(await (await Post("passkey/begin")).Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(("c1", "AAAA"), (begun.GetProperty("ceremonyId").GetString(), begun.GetProperty("options").GetProperty("challenge").GetString()));
        object Signed(string signature) => new { ceremonyId = "c1", credential = new { id = "k", response = new { signature } } };
        Assert.Equal((HttpStatusCode.BadRequest, "passkey_refused"), await Problem(await Post("passkey", Signed("bad"))));
        Assert.Equal(HttpStatusCode.NoContent, (await Post("passkey", Signed("good"))).StatusCode);
        Assert.Equal("read edit", await May());
        Assert.Equal(["begin", "passkey", "passkey"], _provider.ForBrowsers.Select(asked => asked.What));
    }

    [Fact]
    public async Task Sets_up_a_passkey_for_whoever_is_signed_in()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await Post("passkeys/begin")).StatusCode);
        using var token = _host.User("edit");
        Assert.Equal(HttpStatusCode.Unauthorized, (await token.PostAsJsonAsync("/auth/passkeys/begin", new { })).StatusCode);

        await SignIn();
        var begun = JsonDocument.Parse(await (await Post("passkeys/begin")).Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(("e1", "BBBB"), (begun.GetProperty("ceremonyId").GetString(), begun.GetProperty("options").GetProperty("challenge").GetString()));
        Assert.Equal((HttpStatusCode.BadRequest, "passkey_refused"),
            await Problem(await Post("passkeys", new { ceremonyId = "e1", credential = new { id = "old" } })));
        Assert.Equal(HttpStatusCode.NoContent, (await Post("passkeys", new { ceremonyId = "e1", credential = new { id = "new" } })).StatusCode);
    }

    [Fact]
    public async Task A_passkey_needs_a_recent_sign_in()
    {
        await SignIn();
        _host.Clock.Ahead += TimeSpan.FromMinutes(14);
        Assert.Equal(HttpStatusCode.OK, (await Post("passkeys/begin")).StatusCode);
        // The session goes on, with new tokens as well.
        _host.Clock.Ahead += TimeSpan.FromMinutes(2);
        Assert.Equal((HttpStatusCode.BadRequest, "sign_in_again"), await Problem(await Post("passkeys/begin")));
        Assert.Equal(("read edit", 2), (await May(), _provider.Refreshed));
        await SignIn();
        Assert.Equal(HttpStatusCode.OK, (await Post("passkeys/begin")).StatusCode);
    }

    [Fact]
    public async Task One_browser_cannot_try_without_end()
    {
        var guess = new { email = Email, code = "000000" };
        for (var i = 0; i < 10; i++)
        {
            Assert.Equal((HttpStatusCode.BadRequest, "code_invalid"), await Problem(await Post("code/redeem", guess)));
        }

        var refused = await Post("code/redeem", guess);
        Assert.Equal((HttpStatusCode.TooManyRequests, "rate_limited"), await Problem(refused));
        Assert.InRange(refused.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 1, 10);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Post("code", new { email = Email })).StatusCode);
        Assert.Equal(10, _provider.ForBrowsers.Count);

        using var other = Browser(_host, address: "2001:db8:1:2::1");
        Assert.Equal(HttpStatusCode.NoContent, (await other.PostAsJsonAsync("/auth/code/redeem", new { email = Email, code = "123456" })).StatusCode);
    }

    [Fact]
    public async Task One_browser_cannot_use_up_the_codes_of_everybody()
    {
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(HttpStatusCode.NoContent, (await Post("code", new { email = Email })).StatusCode);
        }

        var refused = await Post("code", new { email = Email });
        Assert.Equal((HttpStatusCode.TooManyRequests, "rate_limited"), await Problem(refused));
        Assert.InRange(refused.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 60, 180);
        Assert.Equal(5, _provider.ForBrowsers.Count);

        // The code that came goes on to open a session, and another browser gets one.
        Assert.Equal(HttpStatusCode.NoContent, (await Post("code/redeem", new { email = Email, code = "123456" })).StatusCode);
        using var other = Browser(_host, address: "2001:db8:1:2::1");
        Assert.Equal(HttpStatusCode.NoContent, (await other.PostAsJsonAsync("/auth/code", new { email = Email })).StatusCode);
    }

    [Fact]
    public async Task A_flood_of_codes_does_not_reach_the_provider()
    {
        await SignIn();
        var guesses = Enumerable.Range(0, 60).Select(async i =>
        {
            using var browser = Browser(_host, address: $"2001:db8:0:{i:x}::1");
            return (await browser.PostAsJsonAsync("/auth/code/redeem", new { email = Email, code = "000000" })).StatusCode;
        });
        Assert.Contains(HttpStatusCode.TooManyRequests, await Task.WhenAll(guesses));
        // It has room for the question about the session.
        Assert.InRange(_provider.ForBrowsers.Count, 30, 40);
        _host.Clock.Ahead += TimeSpan.FromSeconds(61);
        Assert.Equal(("read edit", 1), (await May(), _provider.Refreshed));
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, "rate_limited", HttpStatusCode.TooManyRequests, "rate_limited")]
    [InlineData(HttpStatusCode.BadRequest, "mfa_required", HttpStatusCode.BadRequest, "second_factor")]
    [InlineData(HttpStatusCode.BadRequest, "unauthorized_client", HttpStatusCode.ServiceUnavailable, "unavailable")]
    [InlineData(HttpStatusCode.InternalServerError, "", HttpStatusCode.ServiceUnavailable, "unavailable")]
    public async Task Says_why_a_sign_in_fails(HttpStatusCode status, string error, HttpStatusCode expected, string code)
    {
        _provider.Failure = (status, error);
        var answer = await Post("code/redeem", new { email = Email, code = "123456" });
        Assert.Equal((expected, code), await Problem(answer));
        Assert.Equal(status == HttpStatusCode.TooManyRequests ? 90 : expected == HttpStatusCode.ServiceUnavailable ? 2 : null, answer.Headers.RetryAfter?.Delta?.TotalSeconds);
        Assert.False(answer.Headers.Contains("Set-Cookie"));
    }

    [Fact]
    public async Task Refuses_what_another_site_or_nobody_sent()
    {
        using var foreign = _host.CreateClient(new() { BaseAddress = new("https://localhost") });
        foreach (var path in new[] { "code", "code/redeem", "passkey/begin", "passkey", "passkeys/begin" })
        {
            Assert.Contains((await foreign.PostAsJsonAsync($"/auth/{path}", new { })).StatusCode, new[] { HttpStatusCode.Forbidden, HttpStatusCode.Unauthorized });
        }

        foreach (var email in new[] { "", "  ", new string('a', 400) })
        {
            Assert.Equal((HttpStatusCode.BadRequest, "invalid"), await Problem(await Post("code", new { email })));
        }

        Assert.Empty(_provider.ForBrowsers);
    }

    [Fact]
    public async Task Without_the_setting_only_the_provider_signs_in()
    {
        var host = await Start(ownPage: false);
        using var browser = Browser(host);
        Assert.Equal("""{"ownPage":false}""", await browser.GetStringAsync("/auth/options"));
        Assert.Equal(HttpStatusCode.NotFound, (await browser.PostAsJsonAsync("/auth/code", new { email = Email })).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await browser.GetAsync("/auth/sign-in")).StatusCode);
    }

    [Fact]
    public async Task A_session_outlasts_the_service()
    {
        var cookie = (await SignIn()).Split(';')[0];
        await _host.DisposeAsync();
        // The provider is asked at once, because nobody did for a while, and only once by requests at the same time.
        _provider.User = new { sub = "u2", name = "Browser User", permission = new[] { "wkp:read" } };
        using var browser = Browser(await Start(), cookie);
        Assert.All(await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => May(browser))), may => Assert.Equal("read", may));
        Assert.Equal(1, _provider.Refreshed);

        // And the new refresh token is the one that the next start uses.
        await _hosts[1].DisposeAsync();
        using var later = Browser(await Start(), cookie);
        Assert.Equal(("read", 2), (await May(later), _provider.Refreshed));
    }

    [Fact]
    public async Task A_session_lasts_as_long_as_somebody_uses_it()
    {
        await SignIn();
        for (var week = 0; week < 6; week++)
        {
            _host.Clock.Ahead += TimeSpan.FromDays(7);
            var answer = await _browser.GetAsync("/api/v1/me");
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
            Assert.Contains("expires=", Cookie(answer));
        }

        // Prolonged once a day at most.
        Assert.False((await _browser.GetAsync("/api/v1/me")).Headers.Contains("Set-Cookie"));
        _host.Clock.Ahead += TimeSpan.FromDays(31);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _browser.GetAsync("/api/v1/me")).StatusCode);
    }

    [Fact]
    public async Task Signing_out_leaves_nothing_behind()
    {
        var cookie = (await SignIn()).Split(';')[0];
        Assert.Equal(1L, await Scalar<long>("select count(*) from access.session"));
        Assert.Equal(HttpStatusCode.NoContent, (await Post("sign-out")).StatusCode);
        Assert.Equal(0L, await Scalar<long>("select count(*) from access.session"));
        Assert.Equal(["first"], _provider.Revoked);
        using var thief = Browser(_host, cookie);
        Assert.Equal(HttpStatusCode.Unauthorized, (await thief.GetAsync("/api/v1/me")).StatusCode);
    }

    [Fact]
    public async Task The_next_sign_in_forgets_sessions_that_nobody_continued()
    {
        await SignIn();
        _host.Clock.Ahead += TimeSpan.FromDays(31);
        await SignIn();
        Assert.Equal(1L, await Scalar<long>("select count(*) from access.session"));
    }

    [Fact]
    public async Task The_database_does_not_open_a_session()
    {
        var key = (await SignIn()).Split(';')[0].Split('=')[1];
        var row = await Scalar<string>("select encode(id, 'base64') || encode(id, 'escape') || encode(content, 'escape') from access.session");
        foreach (var known in new[] { key, "first", "opaque", "Browser User", "u2" })
        {
            Assert.DoesNotContain(known, row);
        }

        using var guess = Browser(_host, $"__Host-wkp={await Scalar<string>("select rtrim(translate(encode(id, 'base64'), '+/', '-_'), '=') from access.session")}");
        Assert.Equal(HttpStatusCode.Unauthorized, (await guess.GetAsync("/api/v1/me")).StatusCode);
        using var nonsense = Browser(_host, "__Host-wkp=nonsense");
        Assert.Equal(HttpStatusCode.Unauthorized, (await nonsense.GetAsync("/api/v1/me")).StatusCode);
    }

    [Fact]
    public async Task A_database_that_is_away_is_no_sign_out()
    {
        await SignIn();
        await Scalar<object>("alter table access.session rename to away; select ''::text");
        // Whoever works goes on, and a new process says that something is wrong.
        _host.Clock.Ahead += TimeSpan.FromSeconds(61);
        Assert.Equal("read edit", await May());
        Assert.Contains("would not outlast a restart", _host.Log.All);
        Assert.Equal(HttpStatusCode.InternalServerError, (await Post("sign-out")).StatusCode);
        Assert.Equal("read edit", await May());

        await Scalar<object>("alter table access.away rename to session; select ''::text");
        Assert.Equal(HttpStatusCode.NoContent, (await Post("sign-out")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _browser.GetAsync("/api/v1/me")).StatusCode);
    }

    [Fact]
    public async Task A_session_ends_when_the_provider_is_silent_for_long()
    {
        var cookie = (await SignIn()).Split(';')[0];
        _host.Clock.Ahead += TimeSpan.FromHours(1);
        Assert.Equal("read edit", await May());
        _provider.Failure = (HttpStatusCode.TooManyRequests, "");
        _host.Clock.Ahead += TimeSpan.FromHours(7);
        Assert.Equal("read edit", await May());
        _host.Clock.Ahead += TimeSpan.FromMinutes(90);
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "unavailable"), await Problem(await _browser.GetAsync("/api/v1/me")));
        Assert.Equal(HttpStatusCode.OK, (await _browser.GetAsync("/auth/options")).StatusCode);

        // A restart does not forget how long that is, and the first answer opens the session again.
        await _host.DisposeAsync();
        var host = await Start();
        host.Clock.Ahead = _host.Clock.Ahead;
        using var browser = Browser(host, cookie);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await browser.GetAsync("/api/v1/me")).StatusCode);
        _provider.Failure = null;
        host.Clock.Ahead += TimeSpan.FromSeconds(61);
        Assert.Equal("read edit", await May(browser));
    }

    [Fact]
    public async Task Signing_in_again_ends_the_session_before()
    {
        var before = (await SignIn()).Split(';')[0];
        var after = (await SignIn()).Split(';')[0];
        Assert.NotEqual(before, after);
        Assert.Equal(["first"], _provider.Revoked);
        Assert.Equal(1L, await Scalar<long>("select count(*) from access.session"));
        using var thief = Browser(_host, before);
        Assert.Equal(HttpStatusCode.Unauthorized, (await thief.GetAsync("/api/v1/me")).StatusCode);
        Assert.Equal("read edit", await May());
        // A wrong code ends nothing.
        await Post("code/redeem", new { email = Email, code = "000000" });
        Assert.Equal("read edit", await May());
    }

    [Fact]
    public async Task A_key_opens_a_session_in_one_way_only()
    {
        var cookie = (await SignIn()).Split(';')[0];
        foreach (var other in new[] { $"{cookie}=", $"{cookie}%3D", $"{cookie}%20", $"{cookie}%0A" })
        {
            using var thief = Browser(_host, other);
            Assert.Equal(HttpStatusCode.Unauthorized, (await thief.GetAsync("/api/v1/me")).StatusCode);
        }

        using var same = Browser(_host, cookie);
        Assert.Equal("read edit", await May(same));
    }

    /// <summary>As behind a proxy that ends TLS and names the browser.</summary>
    private sealed class ProxiedHost(string connection) : PlatformHost(connection)
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("FORWARDEDHEADERS_ENABLED", "true");
        }
    }
}
