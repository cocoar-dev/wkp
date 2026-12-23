using System.Text.RegularExpressions;
using Wkp.Platform.Agents;
using Wkp.Platform.Api;

namespace Wkp.Platform.Hosting;

/// <summary>Headers and files of the user interface.</summary>
internal static partial class WebDefaults
{
    /// <summary>What belongs to the service and not to the user interface.</summary>
    private static readonly string[] Service = ["/api", "/auth", "/health", AgentEndpoint.Path, "/.well-known"];

    public static void UseSecurityHeaders(this WebApplication app, MapSettings map)
    {
        var tiles = string.Join(' ', new[] { MapSource(map.TilesUrl), MapSource(map.GlyphsUrl) }.Distinct());
        // The map and the components position elements with inline styles.
        var policy = $"default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; "
            + $"font-src 'self' data:; connect-src 'self' {tiles}; worker-src 'self'; object-src 'none'; base-uri 'self'; "
            + "form-action 'self'; frame-ancestors 'none'";
        app.Use((http, next) =>
        {
            // Late, because an answer to a failure starts with empty headers.
            http.Response.OnStarting(() =>
            {
                var headers = http.Response.Headers;
                headers.ContentSecurityPolicy = policy;
                headers.XContentTypeOptions = "nosniff";
                // A server of maps may ask to see which site uses it.
                headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
                headers["Permissions-Policy"] = "geolocation=(), camera=(), microphone=()";
                headers["Cross-Origin-Opener-Policy"] = "same-origin";
                if (IsService(http.Request.Path))
                {
                    headers.CacheControl = "no-store";
                }

                return Task.CompletedTask;
            });
            return next(http);
        });
    }

    public static void MapUserInterface(this WebApplication app)
    {
        // Paths of the service that do not exist must not answer with the page.
        foreach (var prefix in Service)
        {
            app.Map(prefix + "/{**path}", IResult () => throw ProblemException.NotFound("There is no such address.")).AllowAnonymous().ExcludeFromDescription();
        }

        app.MapFallbackToFile("index.html", new StaticFileOptions { OnPrepareResponse = c => c.Context.Response.Headers.CacheControl = "no-cache" })
            .AllowAnonymous();
    }

    internal static StaticFileOptions Files { get; } = new()
    {
        OnPrepareResponse = context => context.Context.Response.Headers.CacheControl =
            // Vite names these files by their content.
            context.Context.Request.Path.StartsWithSegments("/assets") ? "public, max-age=31536000, immutable" : "no-cache",
    };

    private static bool IsService(PathString path) => Service.Any(prefix => path.StartsWithSegments(prefix));

    /// <summary>The origin of an address of the map for the policy.</summary>
    internal static string MapSource(string url)
    {
        var origin = Origin().Match(url);
        return origin.Success
            ? origin.Value
            : throw new InvalidOperationException("Map:TilesUrl and Map:GlyphsUrl must be addresses such as https://tiles.example/planet.");
    }

    [GeneratedRegex(@"^https?://[A-Za-z0-9.-]+(:\d+)?(?=/)")]
    private static partial Regex Origin();
}
