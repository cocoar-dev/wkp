namespace Wkp.Platform.Climate;

public enum Language
{
    En,
    De,
}

/// <param name="Below">The value has to be below. Missing at the last step, which has no upper limit.</param>
public sealed record Step(string Key, double? Below);

/// <summary>The steps behind the words. Temperature is the average maximum in degrees Celsius, sun is hours per day, rain the share of days with rain.</summary>
/// <param name="HeavyRainFrom">Millimetres on a day with rain.</param>
public sealed record TraitSteps(IReadOnlyList<Step> Temperature, IReadOnlyList<Step> Sun, IReadOnlyList<Step> Rain, double HeavyRainFrom);

/// <summary>What the values mean, as keys. What is not known is missing.</summary>
public sealed record WeatherTraits(string? Temperature, string? Sun, string? Rain, bool? HeavyRain);

/// <summary>Turns numbers into words by fixed rules.</summary>
internal static class Traits
{
    private const double DaysPerMonth = 365.25 / 12;

    public static readonly TraitSteps Steps = new(
        [new("freezing", 0), new("cold", 8), new("cool", 15), new("mild", 22), new("warm", 28), new("hot", 34), new("very_hot", null)],
        [new("hardly_any", 2), new("little", 4), new("some", 6), new("much", 9), new("very_much", null)],
        [new("hardly_any", 0.1), new("rare", 0.25), new("occasional", 0.4), new("frequent", 0.6), new("most_days", null)],
        10);

    private static readonly Dictionary<string, (string En, string De)> Temperature = new()
    {
        ["freezing"] = ("freezing", "frostig"),
        ["cold"] = ("cold", "kalt"),
        ["cool"] = ("cool", "kühl"),
        ["mild"] = ("mild", "mild"),
        ["warm"] = ("warm", "warm"),
        ["hot"] = ("hot", "heiß"),
        ["very_hot"] = ("very hot", "sehr heiß"),
    };

    private static readonly Dictionary<string, (string En, string De)> Sun = new()
    {
        ["hardly_any"] = ("hardly any sun", "kaum Sonne"),
        ["little"] = ("little sun", "wenig Sonne"),
        ["some"] = ("sunny at times", "zeitweise sonnig"),
        ["much"] = ("often sunny", "oft sonnig"),
        ["very_much"] = ("mostly very sunny", "meist sehr sonnig"),
    };

    private static readonly Dictionary<string, (string En, string De)> Rain = new()
    {
        ["hardly_any"] = ("hardly any rain", "kaum Regen"),
        ["rare"] = ("rarely rain", "selten Regen"),
        ["occasional"] = ("occasional rain", "gelegentlich Regen"),
        ["frequent"] = ("frequent rain", "häufig Regen"),
        ["most_days"] = ("rain on most days", "an den meisten Tagen Regen"),
    };

    /// <param name="rainAmount">Millimetres per month.</param>
    public static WeatherTraits Of(double? temperatureMax, double? sunshineHours, double? rainDayShare, double? rainAmount) => new(
        Key(Steps.Temperature, temperatureMax), Key(Steps.Sun, sunshineHours), Key(Steps.Rain, rainDayShare),
        rainDayShare is { } share && rainAmount is { } amount ? share > 0 && amount / (share * DaysPerMonth) >= Steps.HeavyRainFrom : null);

    /// <returns>A short sentence, or null when nothing is known.</returns>
    public static string? Sentence(WeatherTraits traits, Language language)
    {
        string Word((string En, string De) words) => language == Language.De ? words.De : words.En;
        var parts = new List<string>();
        if (traits.Temperature is { } temperature)
        {
            parts.Add(Word(Temperature[temperature]));
        }

        if (traits.Sun is { } sun)
        {
            parts.Add(Word(Sun[sun]));
        }

        if (traits.Rain is { } rain)
        {
            parts.Add(Word(Rain[rain]) + (traits.HeavyRain == true ? Word((", often heavy", ", oft kräftig")) : ""));
        }

        return parts.Count == 0 ? null : $"{char.ToUpperInvariant(parts[0][0])}{string.Join(", ", parts)[1..]}.";
    }

    private static string? Key(IReadOnlyList<Step> steps, double? value) => value is { } known ? steps.First(s => s.Below is not { } below || known < below).Key : null;
}
