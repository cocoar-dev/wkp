using Wkp.Platform.Api;
using Wkp.Platform.Store;

namespace Wkp.Platform.Places;

public enum FoundKind
{
    /// <summary>From the place catalog.</summary>
    Place,

    /// <summary>A station of the store.</summary>
    Station,

    /// <summary>A place that a source forecasts for.</summary>
    ForecastPlace,
}

/// <summary>Whether the place catalog had a part in an answer.</summary>
public enum CatalogState
{
    /// <summary>The settings name none.</summary>
    None,
    Answered,
    Unavailable,
}

/// <param name="Detail">What tells it apart from others with the same name, such as the city and the code of the country.</param>
/// <param name="Elevation">In metres, if it is known.</param>
public sealed record FoundPlace(FoundKind Kind, string Name, string? Detail, double Lat, double Lon, double? Elevation);

public sealed record PlacesAnswer(IReadOnlyList<FoundPlace> Places, CatalogState Catalog);

/// <summary>
/// Finds a position by a name, for the people who use the user interface. The store itself only knows the names of stations and of the
/// places in forecasts. All the others are in a place catalog, if there is one.
/// </summary>
public sealed class PlaceFinder(WeatherReader weather, PlaceCatalog catalog)
{
    private const int MinLetters = 2;
    private const int MaxLetters = 100;
    private const int OfEach = 6;

    internal async Task<PlacesAnswer> Find(string text, CancellationToken cancellationToken)
    {
        var name = text.Trim();
        if (name.Length is < MinLetters or > MaxLetters)
        {
            throw ProblemException.Invalid($"'q' must have {MinLetters} to {MaxLetters} characters.");
        }

        var places = catalog.Find(name, OfEach, cancellationToken);
        var points = await weather.Read(snapshot => Points(snapshot, name), cancellationToken);
        var (found, state) = await places;
        return new([.. found, .. points], state);
    }

    /// <summary>Names that begin with the text first, then those with a word that does. The forecast knows a place under the same name as a station does.</summary>
    private static Task<List<FoundPlace>> Points(WeatherSnapshot snapshot, string name) => snapshot.Connection.Query("""
        select kind, name, st_y(position::geometry), st_x(position::geometry), elevation from (
          select distinct on (kind, lower(name), round(st_y(position::geometry)), round(st_x(position::geometry))) *,
            case when lower(name) = lower($1) then 0 when starts_with(lower(name), lower($1)) then 1 when lower(name) like '% ' || $2 || '%' then 2 else 3 end as rank
          from weather.point where name is not null and lower(name) like '%' || $2 || '%') p
        order by rank, length(name), name, kind desc, id limit $3
        """,
        row => new FoundPlace(
            row.GetString(0) == "station" ? FoundKind.Station : FoundKind.ForecastPlace, row.GetString(1), null, Math.Round(row.GetDouble(2), 4), Math.Round(row.GetDouble(3), 4),
            row.Optional<float?>(4) is { } height ? Math.Round(height) : null),
        snapshot.CancellationToken, name, Pattern(name), OfEach);

    /// <summary>The characters with a meaning in a pattern stand for themselves.</summary>
    private static string Pattern(string text) => text.ToLowerInvariant().Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_");
}
