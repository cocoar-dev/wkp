using System.Net.Http.Headers;
using System.Text.Json;
using Wkp.Platform.Climate;

namespace Wkp.Platform.Places;

/// <summary>The section <c>Places</c> of the configuration: a service that knows the names of places. Everything else works without it.</summary>
public sealed record PlaceCatalogSettings
{
    /// <summary>Its address, such as <c>https://places.example</c>. It answers <c>/api/v1/places?q=</c>.</summary>
    public string? Address { get; init; }

    /// <summary>Where this service gets a token for it, with its own identifier and secret. Without it the catalog is asked without a token.</summary>
    public string? TokenAddress { get; init; }
    public string? ClientId { get; init; }
    public string? ClientSecret { get; init; }

    /// <summary>Scopes to ask for, separated by spaces.</summary>
    public string? Scope { get; init; }

    internal bool IsSet => !string.IsNullOrWhiteSpace(Address);

    /// <summary>A secret and what people look for never go over the network unprotected.</summary>
    internal PlaceCatalogSettings Validate()
    {
        if (IsSet && !IsSafe(Address) || !string.IsNullOrWhiteSpace(TokenAddress) && !IsSafe(TokenAddress))
        {
            throw new InvalidOperationException("Places:Address and Places:TokenAddress must start with https://. Only this computer may do without it.");
        }

        return this;
    }

    private static bool IsSafe(string? text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var address) && (address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp && address.IsLoopback);
}

/// <summary>Asks the place catalog. When it does not answer, the search goes on without it.</summary>
public sealed class PlaceCatalog(PlaceCatalogSettings catalog, IHttpClientFactory clients, TimeProvider clock, ILogger<PlaceCatalog> log)
{
    internal const string Client = "places";

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(3);

    private readonly PlaceCatalogSettings _settings = catalog.Validate();
    private readonly SemaphoreSlim _renewing = new(1);
    private (string Token, DateTimeOffset Until)? _token;

    internal async Task<(IReadOnlyList<FoundPlace> Places, CatalogState State)> Find(string name, int limit, CancellationToken cancellationToken)
    {
        if (!_settings.IsSet)
        {
            return ([], CatalogState.None);
        }

        using var end = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        end.CancelAfter(Patience);
        try
        {
            using var client = clients.CreateClient(Client);
            using var question = new HttpRequestMessage(HttpMethod.Get, $"{_settings.Address!.TrimEnd('/')}/api/v1/places?q={Uri.EscapeDataString(name)}&limit={limit}");
            if (!string.IsNullOrWhiteSpace(_settings.TokenAddress))
            {
                question.Headers.Authorization = new("Bearer", await Token(client, end.Token));
            }

            using var response = await client.SendAsync(question, end.Token);
            if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
            {
                _token = null;
            }

            response.EnsureSuccessStatusCode();
            using var answer = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(end.Token), cancellationToken: end.Token);
            return ([.. answer.RootElement.GetProperty("items").EnumerateArray().Select(item => Read(item)).Take(limit)], CatalogState.Answered);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested
            && exception is HttpRequestException or Api.ProblemException or OperationCanceledException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            // The message could repeat the address with what somebody looked for.
            log.LogWarning("The place catalog does not answer ({Kind}).", (exception as HttpRequestException)?.StatusCode?.ToString() ?? exception.GetType().Name);
            return ([], CatalogState.Unavailable);
        }
    }

    private static FoundPlace Read(JsonElement item)
    {
        var position = item.GetProperty("position");
        var address = item.TryGetProperty("address", out var a) && a.ValueKind == JsonValueKind.Object ? a : default;
        string? Part(string name) => address.ValueKind == JsonValueKind.Object && address.TryGetProperty(name, out var part) ? part.GetString() : null;
        var detail = string.Join(", ", new[] { Part("locality"), Part("country") }.Where(p => !string.IsNullOrWhiteSpace(p)));
        var (lat, lon) = (position.GetProperty("lat").GetDouble(), position.GetProperty("lon").GetDouble());
        Place.CheckPosition(lat, lon);
        return new(FoundKind.Place, item.GetProperty("name").GetString()!, detail.Length == 0 ? null : detail, lat, lon, null);
    }

    private async Task<string> Token(HttpClient client, CancellationToken cancellationToken)
    {
        await _renewing.WaitAsync(cancellationToken);
        try
        {
            if (_token is { } known && known.Until > clock.GetUtcNow())
            {
                return known.Token;
            }

            using var request = new HttpRequestMessage(HttpMethod.Post, _settings.TokenAddress);
            request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = _settings.ClientId ?? "",
                ["client_secret"] = _settings.ClientSecret ?? "",
                ["scope"] = _settings.Scope ?? "",
            });
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            using var response = await client.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            using var answer = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            var token = answer.RootElement.GetProperty("access_token").GetString()!;
            var seconds = answer.RootElement.TryGetProperty("expires_in", out var lifetime) ? lifetime.GetInt32() : 0;
            // Some time before its end, so that it is still valid when it arrives.
            _token = (token, clock.GetUtcNow().AddSeconds(seconds - 30));
            return token;
        }
        finally
        {
            _renewing.Release();
        }
    }
}

internal static class PlaceServices
{
    public static IServiceCollection AddPlaces(this IServiceCollection services)
    {
        // Its log would name what somebody looks for.
        services.AddHttpClient(PlaceCatalog.Client).RemoveAllLoggers().ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
        return services.AddSingleton<PlaceCatalog>().AddSingleton<PlaceFinder>();
    }
}
