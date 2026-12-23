using Wkp.Platform.Store;

namespace Wkp.Platform.Climate;

/// <summary>Something the reader of an answer has to know.</summary>
/// <param name="Code">Fixed, for programs. The text is for people.</param>
public sealed record Note(string Code, string Text);

internal static class Notes
{
    private static readonly Dictionary<string, (string En, string De)> Names = new()
    {
        [Quantity.TemperatureMax.Key] = ("the maximum temperature", "die Höchsttemperatur"),
        [Quantity.TemperatureMin.Key] = ("the minimum temperature", "die Tiefsttemperatur"),
        [Quantity.RainDayShare.Key] = ("the days with rain", "die Regentage"),
        [Quantity.RainAmount.Key] = ("the amount of rain", "die Regenmenge"),
        [Quantity.SunshineHours.Key] = ("the hours of sunshine", "die Sonnenstunden"),
    };

    public static Note NoForecast(Language language) => Say(language, "typical_only",
        "These are typical values and no forecast. They say nothing about a single day.",
        "Das sind übliche Werte und keine Vorhersage. Sie sagen nichts über einen einzelnen Tag.");

    public static Note ForecastMissing(Language language) => Say(language, "forecast_missing",
        "There is no forecast for the next days. The typical weather takes its place.",
        "Für die nächsten Tage liegt keine Vorhersage vor. An ihre Stelle tritt das übliche Wetter.");

    public static Note PastDays(Language language) => Say(language, "past_days_left_out",
        "The period began in the past. These days are left out.",
        "Der Zeitraum beginnt in der Vergangenheit. Diese Tage fehlen.");

    public static Note Unknown(IEnumerable<Quantity> quantities, Language language) => Say(language, "unknown_values",
        $"Not known here: {List(quantities, Language.En)}.", $"Hier nicht bekannt: {List(quantities, Language.De)}.");

    public static Note OlderYears(IEnumerable<Quantity> quantities, Language language) => Say(language, "older_years",
        $"There are not enough recent years. Older ones are included for: {List(quantities, Language.En)}.",
        $"Es gibt nicht genug aktuelle Jahre. Ältere sind enthalten für: {List(quantities, Language.De)}.");

    public static Note ElevationUnknown(Language language) => Say(language, "elevation_unknown",
        "Without an elevation in the question nobody checked whether the stations are at a similar height. In the mountains the values can be far off.",
        "Ohne Höhe in der Frage ist nicht geprüft, ob die Stationen ähnlich hoch liegen. Im Gebirge können die Werte weit daneben liegen.");

    private static string List(IEnumerable<Quantity> quantities, Language language) =>
        string.Join(", ", quantities.Select(q => language == Language.De ? Names[q.Key].De : Names[q.Key].En));

    private static Note Say(Language language, string code, string en, string de) => new(code, language == Language.De ? de : en);
}
