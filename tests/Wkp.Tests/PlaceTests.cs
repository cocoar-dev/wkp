using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Wkp.Platform.Places;

namespace Wkp.Tests;

/// <summary>To find a position by a name.</summary>
public sealed class PlaceTests(DatabaseServer server) : IAsyncLifetime
{
    private readonly Platform _platform = new(server);

    public async ValueTask InitializeAsync()
    {
        await _platform.InitializeAsync();
        await _platform.Publish("dwd-climat", new Row("temperature_max", 20, "Oak Hill"), new Row("temperature_max", 20, "Hillside", 49), new Row("temperature_max", 20, "100%", 50));
        await _platform.Forecast("dwd-mosmix", 3, new ForecastRow("HILL"));
    }

    public ValueTask DisposeAsync() => _platform.DisposeAsync();

    [Fact]
    public async Task Without_a_catalog_the_store_knows_its_stations_and_the_places_of_forecasts()
    {
        var answer = (await _platform.Reader.GetFromJsonAsync<PlacesAnswer>("/api/v1/places?q=hill", PlatformTests.Json))!;
        Assert.Equal(CatalogState.None, answer.Catalog);
        Assert.Equal([(FoundKind.ForecastPlace, "HILL"), (FoundKind.Station, "Station Hillside"), (FoundKind.Station, "Station Oak Hill")],
            answer.Places.Select(p => (p.Kind, p.Name)));
        Assert.Equal(200, answer.Places[0].Elevation);
        Assert.Equal("Station 100%", Assert.Single((await _platform.Reader.GetFromJsonAsync<PlacesAnswer>("/api/v1/places?q=0%25", PlatformTests.Json))!.Places).Name);
        Assert.Equal(HttpStatusCode.BadRequest, (await _platform.Reader.GetAsync("/api/v1/places?q=h")).StatusCode);
    }

    [Fact]
    public async Task A_catalog_is_asked_with_a_token_of_the_service()
    {
        var catalog = new Catalog();
        await using var host = await Host(catalog);
        using var reader = host.User("read");
        for (var i = 0; i < 2; i++)
        {
            var answer = (await reader.GetFromJsonAsync<PlacesAnswer>("/api/v1/places?q=hill town", PlatformTests.Json))!;
            Assert.Equal((CatalogState.Answered, new FoundPlace(FoundKind.Place, "Hill Town", "Hill Town, AT", 47.5, 15.5, null)), (answer.Catalog, answer.Places[0]));
        }

        // One token is enough for both.
        Assert.Equal(["/token", "/api/v1/places?q=hill%20town&limit=6", "/api/v1/places?q=hill%20town&limit=6"], catalog.Asked);
        Assert.DoesNotContain("hill", host.Log.All, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "{}")]
    [InlineData(HttpStatusCode.Unauthorized, "{}")]
    [InlineData(HttpStatusCode.OK, "<html>")]
    [InlineData(HttpStatusCode.OK, "{}")]
    [InlineData(HttpStatusCode.OK, """{"items":[{"name":"Nowhere","position":{"lat":91,"lon":0}}]}""")]
    public async Task When_the_catalog_fails_the_store_still_answers(HttpStatusCode status, string body)
    {
        await using var host = await Host(new Catalog { Status = status, Body = body });
        using var reader = host.User("read");
        var answer = (await reader.GetFromJsonAsync<PlacesAnswer>("/api/v1/places?q=hill", PlatformTests.Json))!;
        Assert.Equal((CatalogState.Unavailable, 3), (answer.Catalog, answer.Places.Count));
    }

    [Theory]
    [InlineData("http://places.example", null, false)]
    [InlineData("https://places.example", "http://id.example/token", false)]
    [InlineData("https://places.example", "https://id.example/token", true)]
    [InlineData("http://localhost:5180", null, true)]
    [InlineData(null, null, true)]
    public void A_secret_only_goes_over_a_protected_connection(string? address, string? token, bool allowed)
    {
        var settings = new PlaceCatalogSettings { Address = address, TokenAddress = token };
        if (allowed)
        {
            settings.Validate();
        }
        else
        {
            Assert.Throws<InvalidOperationException>(settings.Validate);
        }
    }

    private async Task<PlatformHost> Host(Catalog catalog)
    {
        var host = new PlatformHost(_platform.ConnectionString)
        {
            Configure = services =>
            {
                services.AddSingleton(new PlaceCatalogSettings
                {
                    Address = "https://places.example/",
                    TokenAddress = "https://id.example/token",
                    ClientId = "wkp",
                    ClientSecret = "secret",
                    Scope = "places",
                });
                services.AddHttpClient(PlaceCatalog.Client).ConfigurePrimaryHttpMessageHandler(() => catalog);
            },
        };
        Assert.Equal(HttpStatusCode.OK, (await host.WaitUntilReady()).StatusCode);
        return host;
    }

    private sealed class Catalog : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];

        public HttpStatusCode Status { get; init; } = HttpStatusCode.OK;

        public string Body { get; init; } =
            """{"revision":1,"items":[{"name":"Hill Town","category":"district","position":{"lat":47.5,"lon":15.5},"address":{"locality":"Hill Town","country":"AT"}}]}""";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.Add(request.RequestUri!.PathAndQuery);
            if (request.RequestUri.Host == "id.example")
            {
                Assert.Equal("grant_type=client_credentials&client_id=wkp&client_secret=secret&scope=places", await request.Content!.ReadAsStringAsync(cancellationToken));
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { access_token = "t", expires_in = 300 }) };
            }

            Assert.Equal("Bearer t", request.Headers.Authorization?.ToString());
            return new(Status) { Content = new StringContent(Body) };
        }
    }
}
