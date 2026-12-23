using System.Globalization;
using Wkp.Platform.Api;
using Wkp.Platform.Store;

namespace Wkp.Platform.Climate;

/// <summary>A search as somebody asks it. The limits themselves are allowed values.</summary>
public sealed record ClimateQuestion(int Month)
{
    public double? Lat { get; init; }

    public double? Lon { get; init; }

    public double? RadiusKm { get; init; }

    public string? Bbox { get; init; }

    public Limits TemperatureMax { get; init; }

    public Limits TemperatureMin { get; init; }

    public Limits RainDayShare { get; init; }

    public Limits RainAmount { get; init; }

    public Limits SunshineHours { get; init; }

    public Limits DayLength { get; init; }

    public string? Temperature { get; init; }

    public string? Sun { get; init; }

    public string? Rain { get; init; }

    public bool? HeavyRain { get; init; }

    public string? Sort { get; init; }

    public int? Limit { get; init; }

    /// <summary>Whether the answer also says where all the stations are, such as for a map.</summary>
    public bool Positions { get; init; }
}

public readonly record struct Limits(double? Min, double? Max)
{
    internal bool Exist => Min is not null || Max is not null;

    internal bool Contain(double value) => !(value < Min) && !(value > Max);
}

internal sealed record Circle(double Lat, double Lon, double Metres);

internal sealed record Box(double West, double South, double East, double North);

/// <summary>A search that was checked.</summary>
internal sealed class ClimateCriteria
{
    public const int DefaultResults = 20;
    public const int MaxResults = 50;
    public const string Distance = "distance";
    public const string DayLengthField = "dayLength";

    /// <summary>Half of the way around the earth.</summary>
    private const double MaxRadiusKm = 20_040;

    private readonly Dictionary<Quantity, Limits> _limits;
    private readonly HashSet<string>? _temperature;
    private readonly HashSet<string>? _sun;
    private readonly HashSet<string>? _rain;
    private readonly bool? _heavyRain;
    private readonly Limits _dayLength;
    private readonly DateOnly _first;
    private readonly DateOnly _last;

    public ClimateCriteria(ClimateQuestion question)
    {
        if (question.Month is < 1 or > 12)
        {
            throw ProblemException.Invalid("'month' must be from 1 to 12.");
        }

        (Month, (_first, _last)) = (question.Month, TypicalWeather.DaysOf(question.Month));
        (Circle, Box) = (CircleOf(question), question.Bbox is { } box ? BoxOf(box) : null);
        if (Circle is not null && Box is not null)
        {
            throw ProblemException.Invalid("An area is either 'lat', 'lon' and 'radiusKm' or 'bbox', not both.");
        }

        _limits = new[]
        {
            (Quantity.TemperatureMax, question.TemperatureMax), (Quantity.TemperatureMin, question.TemperatureMin), (Quantity.RainDayShare, question.RainDayShare),
            (Quantity.RainAmount, question.RainAmount), (Quantity.SunshineHours, question.SunshineHours),
        }.Where(l => Check(l.Item1.Field, l.Item2).Exist).ToDictionary(l => l.Item1, l => l.Item2);
        _dayLength = Check(DayLengthField, question.DayLength);
        _temperature = Keys("temperature", question.Temperature, Traits.Steps.Temperature);
        _sun = Keys("sun", question.Sun, Traits.Steps.Sun);
        _rain = Keys("rain", question.Rain, Traits.Steps.Rain);
        _heavyRain = question.HeavyRain;
        Needed =
        [
            .. Quantity.All.Where(q => _limits.ContainsKey(q)
                || (q == Quantity.TemperatureMax && _temperature is not null) || (q == Quantity.SunshineHours && _sun is not null)
                || (q == Quantity.RainDayShare && (_rain is not null || _heavyRain is not null)) || (q == Quantity.RainAmount && _heavyRain is not null)),
        ];

        Limit = question.Limit ?? DefaultResults;
        if (Limit is < 1 or > MaxResults)
        {
            throw ProblemException.Invalid($"'limit' must be from 1 to {MaxResults}.");
        }

        var sort = question.Sort ?? (Circle is null ? $"-{Quantity.TemperatureMax.Field}" : Distance);
        (Descending, SortField) = (sort.StartsWith('-'), sort.TrimStart('-'));
        if (sort == Distance ? Circle is null : SortField != DayLengthField && Quantity.All.All(q => q.Field != SortField))
        {
            throw ProblemException.Invalid(
                $"'sort' must be '{Distance}', which needs 'lat', 'lon' and 'radiusKm', or one of {string.Join(", ", Quantity.All.Select(q => q.Field))}, {DayLengthField}, "
                + "with '-' before it for the greatest first.");
        }
    }

    public int Month { get; }

    public Circle? Circle { get; }

    public Box? Box { get; }

    public int Limit { get; }

    public string SortField { get; }

    public bool Descending { get; }

    /// <summary>The values without which nobody can say whether a station fits.</summary>
    public IReadOnlyList<Quantity> Needed { get; }

    public double DayLength(double lat) => TypicalWeather.DayLength(lat, _first, _last);

    public TypicalValues Values(Func<Quantity, double?> value, double lat, Language language) => TypicalWeather.Values(value, lat, _first, _last, language);

    /// <summary>Whether nothing that is known speaks against the station.</summary>
    /// <param name="value">Rounded as in the answer, so that nobody sees a value beyond the limits.</param>
    public bool Allow(Func<Quantity, double?> value, double lat)
    {
        foreach (var (quantity, limits) in _limits)
        {
            if (value(quantity) is { } known && !limits.Contain(known))
            {
                return false;
            }
        }

        var traits = Traits.Of(value(Quantity.TemperatureMax), value(Quantity.SunshineHours), value(Quantity.RainDayShare), value(Quantity.RainAmount));
        return Fits(_temperature, traits.Temperature) && Fits(_sun, traits.Sun) && Fits(_rain, traits.Rain)
            && (_heavyRain is null || traits.HeavyRain is null || traits.HeavyRain == _heavyRain)
            && (!_dayLength.Exist || _dayLength.Contain(DayLength(lat)));

        static bool Fits(HashSet<string>? wanted, string? trait) => wanted is null || trait is null || wanted.Contains(trait);
    }

    private static Circle? CircleOf(ClimateQuestion question)
    {
        if (question is { Lat: null, Lon: null, RadiusKm: null })
        {
            return null;
        }

        if (question is not { Lat: { } lat, Lon: { } lon, RadiusKm: { } radius })
        {
            throw ProblemException.Invalid("'lat', 'lon' and 'radiusKm' belong together.");
        }

        Place.CheckPosition(lat, lon);
        return radius is > 0 and <= MaxRadiusKm ? new(lat, lon, radius * 1000) : throw ProblemException.Invalid($"'radiusKm' must be above 0 and at most {MaxRadiusKm:0}.");
    }

    private static Box BoxOf(string text)
    {
        var parts = Array.ConvertAll(text.Split(','), p => double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : double.NaN);
        return parts is [>= -180 and <= 180, >= -90 and <= 90, >= -180 and <= 180, >= -90 and <= 90] && parts[1] <= parts[3]
            ? new(parts[0], parts[1], parts[2], parts[3])
            : throw ProblemException.Invalid("'bbox' must be four numbers in degrees, separated by commas: west, south, east and north. South must not be above north.");
    }

    private static Limits Check(string field, Limits limits) =>
        (limits.Min is { } min && !double.IsFinite(min)) || (limits.Max is { } max && !double.IsFinite(max)) || limits.Min > limits.Max
            ? throw ProblemException.Invalid($"The least value for '{field}' must not be above the greatest one, and both must be numbers.")
            : limits;

    private static HashSet<string>? Keys(string name, string? text, IReadOnlyList<Step> steps)
    {
        if (text is null)
        {
            return null;
        }

        var keys = text.Split(',', StringSplitOptions.TrimEntries).ToHashSet();
        return keys.IsSubsetOf(steps.Select(s => s.Key))
            ? keys
            : throw ProblemException.Invalid($"'{name}' must be one or more of {string.Join(", ", steps.Select(s => s.Key))}, separated by commas.");
    }
}
