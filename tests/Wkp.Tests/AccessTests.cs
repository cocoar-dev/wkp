using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Wkp.Platform.Api;
using Wkp.Platform.Hosting;
using Wkp.Platform.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

namespace Wkp.Tests;

public sealed class AccessTests(Platform platform) : PlatformTests(platform)
{
    private IEnumerable<(string Method, string Path, RouteEndpoint Endpoint)> Endpoints() =>
        from endpoint in Platform.Service<IEnumerable<EndpointDataSource>>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
        let path = "/" + endpoint.RoutePattern.RawText!.TrimStart('/').Replace("{documentName}", "v1").Replace("{id:long}", "1").Replace("{id:guid}", Guid.Empty.ToString())
        where path.StartsWith("/api/", StringComparison.Ordinal) && !path.Contains("**")
        from method in endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods
        select (method, path, endpoint);

    private static HttpRequestMessage Request(string method, string path) =>
        new(new(method), path) { Content = method == "GET" ? null : new StringContent("{}", null, "application/json") };

    [Fact]
    public async Task Nothing_of_the_api_answers_without_a_sign_in()
    {
        using var nobody = Platform.Host.CreateClient();
        var endpoints = Endpoints().ToList();
        Assert.True(endpoints.Count >= 3);
        foreach (var (method, path, endpoint) in endpoints)
        {
            Assert.Null(endpoint.Metadata.GetMetadata<IAllowAnonymous>());
            await Fails(await nobody.SendAsync(Request(method, path)), HttpStatusCode.Unauthorized, "unauthenticated");
        }
    }

    [Fact]
    public async Task Each_permission_opens_only_its_own_endpoints()
    {
        using var stranger = Platform.Host.User("something");
        using var publisher = Platform.Host.User("publish");
        foreach (var (method, path, endpoint) in Endpoints().Where(e => e.Path != "/api/v1/me"))
        {
            await Fails(await stranger.SendAsync(Request(method, path)), HttpStatusCode.Forbidden, "forbidden");
            var policy = Assert.Single(endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>()).Policy;
            foreach (var (client, own) in new[] { (Reader, Permissions.Read), (Editor, Permissions.Edit), (publisher, Permissions.Publish) })
            {
                var answer = await client.SendAsync(Request(method, path));
                Assert.True(
                    (policy == Permissions.Read || policy == own) == (answer.StatusCode != HttpStatusCode.Forbidden),
                    $"{own} at {method} {path}: {answer.StatusCode}");
            }
        }
    }

    [Theory]
    [InlineData("read", "read")]
    [InlineData("edit", "read edit")]
    [InlineData("publish", "read publish")]
    [InlineData("edit publish", "read edit publish")]
    [InlineData("other", "")]
    public async Task Says_who_somebody_is(string granted, string expected)
    {
        using var client = Platform.Host.User(granted.Split(' '));
        var me = await Get<MeAnswer>("me", client);
        Assert.Equal(("Test Editor", expected, "oidc"), (me.Name, string.Join(' ', me.Permissions), me.SignIn));
    }

    [Theory]
    [InlineData("""{ "wkp": { "permissions": ["wkp:edit", "other:all"] }, "other": { "permissions": ["wkp:publish"] } }""", "read edit")]
    [InlineData("""{ "other": { "permissions": ["wkp:edit"] } }""", "")]
    [InlineData("""{ "wkp": { "roles": ["wkp:edit"], "permissions": "wkp:edit" } }""", "")]
    [InlineData("""{ "wkp": ["wkp:edit"] }""", "")]
    [InlineData("\"wkp:edit\"", "")]
    public async Task Takes_the_permissions_for_this_service_only(string access, string expected)
    {
        using var client = Platform.Host.WithToken(PlatformHost.Token([], access: access));
        Assert.Equal(expected, string.Join(' ', (await Get<MeAnswer>("me", client)).Permissions));
    }

    public static TheoryData<string> WrongTokens()
    {
        string[] edit = ["edit"];
        using var rsa = RSA.Create(2048);
        var foreign = new SigningCredentials(new RsaSecurityKey(rsa.ExportParameters(true)) { KeyId = "test" }, SecurityAlgorithms.RsaSha256);
        var symmetric = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(new string('k', 64))) { KeyId = "test" }, SecurityAlgorithms.HmacSha256);
        var good = PlatformHost.Token(edit).Split('.');
        var none = Base64UrlEncoder.Encode("""{"alg":"none","typ":"JWT"}""");
        return
        [
            PlatformHost.Token(edit, issuer: "https://other.example"),
            PlatformHost.Token(edit, audience: "other"),
            PlatformHost.Token(edit, lifetime: TimeSpan.FromMinutes(-2)),
            PlatformHost.Token(edit, credentials: foreign),
            PlatformHost.Token(edit, credentials: symmetric),
            $"{none}.{good[1]}.",
            $"{good[0]}.{good[1]}.",
            "nonsense",
        ];
    }

    [Theory]
    [MemberData(nameof(WrongTokens))]
    public async Task Accepts_only_tokens_of_the_provider_for_this_service(string token)
    {
        using var client = Platform.Host.WithToken(token);
        await Fails(await client.GetAsync("/api/v1/me"), HttpStatusCode.Unauthorized, "unauthenticated");
    }

    [Fact]
    public async Task Unknown_addresses_say_so()
    {
        foreach (var path in new[] { "/api/v1/nothing", "/api", "/auth/nothing", "/health/nothing", "/mcp/sse", "/" })
        {
            await Fails(await Reader.GetAsync(path), HttpStatusCode.NotFound, "not_found");
        }
    }

    [Fact]
    public async Task Describes_itself()
    {
        var description = JsonDocument.Parse(await Reader.GetStringAsync("/api/v1/openapi.json")).RootElement;
        Assert.True(description.GetProperty("paths").TryGetProperty("/api/v1/reference", out _));
        Assert.True(description.GetProperty("components").GetProperty("schemas").TryGetProperty("SourceInfo", out _));
    }

    [Theory]
    [InlineData("weather?lat=48.123,5&lon=16&from=2099-01-01&until=2099-01-02")]
    [InlineData("weather?lat=48.123x&lon=16&from=2099-01-01&until=2099-01-02")]
    [InlineData("weather?lat=48.123&lon=16&from=2099-01-01&until=48.123")]
    [InlineData("weather?lat=48.123&lon=181&from=2099-01-01&until=2099-01-02")]
    [InlineData("weather?lat=48.123&lon=16&from=2099-01-01&until=2098-01-01")]
    [InlineData("weather?lat=48.123&lon=16&from=2099-01-01&until=2099-03-04")]
    [InlineData("weather?lat=48.123&lon=16&from=2099-01-01")]
    [InlineData("climate?lat=NaN&lon=48.123")]
    [InlineData("climate?lat=48.123&lon=16&elevation=NaN")]
    [InlineData("climate?lat=48.123&lon=16&elevation=9001")]
    [InlineData("climate?lat=48.123&lon=16&elevation=1,5")]
    [InlineData("climate?lat=48.123&lon=16&lang=48.123")]
    public async Task A_wrong_question_is_not_repeated_anywhere(string question)
    {
        var answer = await Reader.GetAsync($"/api/v1/{question}");
        var body = await answer.Content.ReadAsStringAsync();
        await Fails(answer, HttpStatusCode.BadRequest, "invalid");
        Assert.All(new[] { "48.123", "2099", "2098", "181" }, value => Assert.DoesNotContain(value, JsonDocument.Parse(body).RootElement.GetProperty("detail").GetString()));
        Assert.DoesNotContain("48.123", Platform.Host.Log.All);
        Assert.DoesNotContain("2099", Platform.Host.Log.All);
    }

    [Fact]
    public async Task Every_answer_carries_the_security_headers()
    {
        var headers = (await Reader.GetAsync("/api/v1/me")).Headers;
        var policy = headers.GetValues("Content-Security-Policy").Single();
        Assert.StartsWith("default-src 'self'; script-src 'self';", policy);
        Assert.Contains("connect-src 'self' https://tiles.openfreemap.org;", policy);
        Assert.Contains("frame-ancestors 'none'", policy);
        Assert.Equal("nosniff", headers.GetValues("X-Content-Type-Options").Single());
        Assert.True(headers.CacheControl!.NoStore);
        // The exception handler starts the answer anew.
        Assert.True((await Reader.GetAsync("/api/v1/nothing")).Headers.Contains("Content-Security-Policy"));
    }

    [Fact]
    public async Task What_belongs_to_the_service_never_answers_with_the_page()
    {
        foreach (var path in new[] { "/api/nothing", "/auth/nothing", "/health/nothing", "/mcp/nothing", "/.well-known/nothing" })
        {
            await Fails(await Reader.GetAsync(path), HttpStatusCode.NotFound, "not_found");
        }
    }

    [Theory]
    [InlineData("/points?q=a", true)]
    [InlineData("//evil.example", false)]
    [InlineData("/\\evil.example", false)]
    [InlineData("https://evil.example", false)]
    [InlineData("/\t/evil.example", false)]
    [InlineData(null, false)]
    public void A_sign_in_leads_back_to_this_site(string? url, bool local) => Assert.Equal(local, IdentitySetup.IsLocal(url));
}
