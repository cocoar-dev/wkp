using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Web;
using Wkp.Platform.Hosting;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using Serilog.Events;

namespace Wkp.Tests;

/// <summary>Who may use the tools for agents, and how an agent finds the way to the sign-in.</summary>
public sealed class AgentAccessTests(DatabaseServer server) : IAsyncLifetime
{
    private const string Scope = "openid profile permissions wkp";
    private const string Document = "/.well-known/oauth-protected-resource/mcp";

    private const string AgentAddress = "https://localhost/mcp";
    private const string AgentScope = "permissions wkp.agents";

    /// <summary>As a provider issues it that follows RFC 8707: for the address alone, with the permissions named after it.</summary>
    private static readonly string TokenForAgents =
        PlatformHost.Token([], audience: AgentAddress, access: "{\"" + AgentAddress + "\": { \"permissions\": [\"wkp:read\"] } }");

    private readonly string _name = DatabaseServer.NewName();
    private PlatformHost _host = null!;

    private ProxiedHost Addressed() => new(server.Name(_name))
    {
        Auth = new() { Authority = PlatformHost.Issuer, Audience = PlatformHost.Audience, Scope = Scope, Agents = new() { Address = AgentAddress, Scope = AgentScope } },
    };

    public async ValueTask InitializeAsync()
    {
        await server.Create(_name);
        _host = new ProxiedHost(server.Name(_name)) { Auth = new() { Authority = PlatformHost.Issuer, Audience = PlatformHost.Audience, Scope = Scope } };
        Assert.Equal(HttpStatusCode.OK, (await _host.WaitUntilReady()).StatusCode);
    }

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    private static HttpRequestMessage Request(string method = "tools/list") => new(HttpMethod.Post, "/mcp")
    {
        Content = JsonContent.Create(new { jsonrpc = "2.0", id = 1, method }),
        Headers = { Accept = { new("application/json"), new("text/event-stream") } },
    };

    [Theory]
    [InlineData("read")]
    [InlineData("edit")]
    public async Task Whoever_may_read_may_ask(string permission)
    {
        using var client = _host.User(permission);
        await using var agent = await _host.Agent(client);
        Assert.NotEqual(true, (await agent.CallToolAsync("get_coverage")).IsError);
    }

    [Fact]
    public async Task Asks_for_a_sign_in_without_a_token() => await Asked(_host.CreateClient(new() { BaseAddress = new("https://localhost") }));

    [Theory]
    [MemberData(nameof(AccessTests.WrongTokens), MemberType = typeof(AccessTests))]
    public async Task Asks_for_a_sign_in_with_a_wrong_token(string token) => await Asked(_host.WithToken(token));

    private static async Task Asked(HttpClient client)
    {
        using (client)
        {
            foreach (var request in new[] { Request(), new(HttpMethod.Get, "/mcp") })
            {
                var answer = await client.SendAsync(request);
                Assert.Equal(HttpStatusCode.Unauthorized, answer.StatusCode);
                Assert.Equal($"Bearer scope=\"{Scope}\", resource_metadata=\"https://localhost{Document}\"", answer.Headers.WwwAuthenticate.ToString());
            }
        }
    }

    [Fact]
    public async Task Refuses_who_may_not_read()
    {
        using var stranger = _host.User("something");
        var answer = await stranger.SendAsync(Request());
        Assert.Equal(HttpStatusCode.Forbidden, answer.StatusCode);
        Assert.StartsWith("Bearer error=\"insufficient_scope\"", answer.Headers.WwwAuthenticate.ToString());
        Assert.Empty((await stranger.GetAsync("/api/v1/reference")).Headers.WwwAuthenticate);
    }

    [Fact]
    public async Task Names_the_provider_at_the_address_the_client_sees()
    {
        using var nobody = _host.CreateClient(new() { BaseAddress = new("http://weather.example") });
        nobody.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
        var answer = await nobody.SendAsync(Request());
        Assert.Contains($"resource_metadata=\"https://weather.example{Document}\"", answer.Headers.WwwAuthenticate.ToString());
        var document = await nobody.GetFromJsonAsync<JsonElement>(Document);
        Assert.Equal("https://weather.example/mcp", document.GetProperty("resource").GetString());
        Assert.Equal([PlatformHost.Issuer], document.GetProperty("authorization_servers").EnumerateArray().Select(s => s.GetString()));
        Assert.Equal(Scope.Split(' '), document.GetProperty("scopes_supported").EnumerateArray().Select(s => s.GetString()));
        Assert.Equal(["header"], document.GetProperty("bearer_methods_supported").EnumerateArray().Select(s => s.GetString()));
    }

    [Fact]
    public async Task A_token_for_the_address_of_the_agents_opens_nothing_else()
    {
        await using var host = Addressed();
        await host.WaitUntilReady();
        using var agent = host.WithToken(TokenForAgents);
        Assert.Equal(HttpStatusCode.OK, (await agent.SendAsync(Request())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await agent.GetAsync("/api/v1/me")).StatusCode);

        using var service = host.User("read");
        Assert.Equal(HttpStatusCode.OK, (await service.SendAsync(Request())).StatusCode);
        using var other = host.WithToken(PlatformHost.Token(["read"], audience: "https://other.example/mcp"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.SendAsync(Request())).StatusCode);
        // Without the setting the address opens nothing at all.
        using var unknown = _host.WithToken(TokenForAgents);
        Assert.Equal(HttpStatusCode.Unauthorized, (await unknown.SendAsync(Request())).StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(AgentAddress)]
    public async Task An_agent_finds_its_way_through_the_sign_in(string? address)
    {
        await using var addressed = Addressed();
        var host = address is null ? _host : addressed;
        await host.WaitUntilReady();
        var scope = address is null ? Scope : AgentScope;
        using var provider = new Provider(host.Server.CreateHandler(), address is null ? PlatformHost.Token(["read"]) : TokenForAgents);
        using var web = new HttpClient(provider);
        await using var agent = await McpClient.CreateAsync(new HttpClientTransport(new()
        {
            Endpoint = new("https://localhost/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
            OAuth = new()
            {
                RedirectUri = new("http://localhost:1234/callback"),
                DynamicClientRegistration = new() { ClientName = "Example Agent" },
                AuthorizationCallbackHandler = (context, _) =>
                {
                    provider.Asked = HttpUtility.ParseQueryString(context.AuthorizationUri.Query);
                    return Task.FromResult<ModelContextProtocol.Authentication.AuthorizationResult?>(new() { Code = "c", State = provider.Asked["state"], Iss = PlatformHost.Issuer });
                },
            },
        }, web));
        Assert.Contains("get_weather", (await agent.ListToolsAsync()).Select(t => t.Name));
        Assert.Equal((AgentAddress, "S256"), (provider.Asked["resource"], provider.Asked["code_challenge_method"]));
        Assert.Equal(scope.Split(' ').Order(), provider.Asked["scope"]!.Split(' ').Order());
    }

    [Fact]
    public async Task Is_no_page_and_keeps_the_headers()
    {
        using var reader = _host.User("read");
        var answer = await reader.SendAsync(Request());
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.True(answer.Headers.CacheControl!.NoStore);
        Assert.True(answer.Headers.Contains("Content-Security-Policy"));
        var listen = await reader.GetAsync("/mcp");
        Assert.Equal((HttpStatusCode.MethodNotAllowed, "POST"), (listen.StatusCode, listen.Content.Headers.Allow.Single()));
        foreach (var path in new[] { "/mcp/sse", "/.well-known/oauth-protected-resource", "/.well-known/oauth-authorization-server" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync(path)).StatusCode);
        }

        Assert.DoesNotContain("/mcp", await reader.GetStringAsync("/api/v1/openapi.json"));
    }

    [Fact]
    public async Task The_log_never_says_what_an_agent_looks_for()
    {
        using var reader = _host.User("read");
        await using var agent = await _host.Agent(reader);
        foreach (var arguments in new Dictionary<string, object?>[] { new() { ["q"] = "searched" }, new() { ["searched"] = "a" } })
        {
            await agent.CallToolAsync("get_coverage", arguments);
        }

        await Assert.ThrowsAnyAsync<ModelContextProtocol.McpException>(() => agent.CallToolAsync("searched").AsTask());
        await reader.PostAsync("/mcp", new StringContent("""{"jsonrpc":"2.0","id":1,"method":"searched" """, null, "application/json"));
        Assert.Contains("HTTP POST /mcp responded 200", _host.Log.All);
        Assert.Equal(LogEventLevel.Verbose, _host.Services.GetRequiredService<LoggingSettings>().LogLevel["Default"]);
        Assert.DoesNotContain("searched", _host.Log.All);
    }

    [Fact]
    public async Task Waits_for_the_database_like_the_api()
    {
        await using var host = new PlatformHost("Host=127.0.0.1;Port=9");
        using var reader = host.User("read");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await reader.SendAsync(Request())).StatusCode);
    }

    [Theory]
    [InlineData("127.0.0.1", "localhost:5190", "1", 503)]
    [InlineData("127.0.0.1", "localhost:5190", null, 403)]
    [InlineData("192.0.2.1", "localhost:5190", "1", 401)]
    [InlineData("127.0.0.1", "rebound.example", "1", 401)]
    public async Task Development_serves_this_computer_only(string address, string name, string? header, int status)
    {
        await using var host = new PlatformHost("Host=127.0.0.1;Port=9", "Development") { Auth = new() };
        var answer = await host.Server.SendAsync(http =>
        {
            http.Connection.RemoteIpAddress = IPAddress.Parse(address);
            http.Request.Host = new(name);
            http.Request.Method = "POST";
            http.Request.Path = "/mcp";
            http.Request.ContentType = "application/json";
            if (header is not null)
            {
                http.Request.Headers["X-WKP-Request"] = header;
            }
        });
        Assert.Equal(status, answer.Response.StatusCode);
    }

    /// <summary>As behind a proxy that ends TLS, and with everything in the log that the settings can put there.</summary>
    private sealed class ProxiedHost(string connection) : PlatformHost(connection)
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("FORWARDEDHEADERS_ENABLED", "true");
            builder.ConfigureServices(services => services.AddSingleton(new LoggingSettings
            {
                LogLevel = new Dictionary<string, LogEventLevel> { ["Default"] = LogEventLevel.Verbose },
            }));
        }
    }

    /// <summary>An identity provider that exists only in this process. Everything else goes to the service.</summary>
    private sealed class Provider(HttpMessageHandler service, string token) : DelegatingHandler(service)
    {
        public System.Collections.Specialized.NameValueCollection Asked { get; set; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            request.RequestUri!.Host != "id.example" ? await base.SendAsync(request, cancellationToken)
            : request.RequestUri.AbsolutePath switch
            {
                "/.well-known/openid-configuration" => Answer(new
                {
                    issuer = PlatformHost.Issuer,
                    authorization_endpoint = $"{PlatformHost.Issuer}/authorize",
                    token_endpoint = $"{PlatformHost.Issuer}/token",
                    registration_endpoint = $"{PlatformHost.Issuer}/register",
                    response_types_supported = new[] { "code" },
                    code_challenge_methods_supported = new[] { "S256" },
                    token_endpoint_auth_methods_supported = new[] { "none" },
                }),
                "/register" => Answer(new { client_id = "example-agent", redirect_uris = new[] { "http://localhost:1234/callback" }, token_endpoint_auth_method = "none" }, HttpStatusCode.Created),
                "/token" => Answer(new { access_token = token, token_type = "Bearer", expires_in = 300 }),
                _ => new(HttpStatusCode.NotFound),
            };

        private static HttpResponseMessage Answer(object body, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = JsonContent.Create(body) };
    }
}
