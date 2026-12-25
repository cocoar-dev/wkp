using Wkp.Platform.Forecasts;
using Wkp.Platform.Store;

namespace Wkp.Platform.Climate;

/// <summary>Something the reader of an answer has to know.</summary>
/// <param name="Code">Fixed, for programs. The text is for people.</param>
public sealed record Note(string Code, string Text);

internal static class Notes
{
    private static readonly Dictionary<string, (string En, string De)> Names = new()
    {
        [ForecastValue.ConditionField] = ("the kind of weather", "die Wetterlage"),
        [ForecastValue.RainProbability.Field] = ("the probability of rain", "die Regenwahrscheinlichkeit"),
        [ForecastValue.GustMax.Field] = ("the gusts", "die Böen"),
        [Quantity.TemperatureMax.Field] = ("the maximum temperature", "die Höchsttemperatur"),
        [Quantity.TemperatureMin.Field] = ("the minimum temperature", "die Tiefsttemperatur"),
        [Quantity.RainDayShare.Field] = ("the days with rain", "die Regentage"),
        [Quantity.RainAmount.Field] = ("the amount of rain", "die Regenmenge"),
        [Quantity.SunshineHours.Field] = ("the hours of sunshine", "die Sonnenstunden"),
        [DayQuantity.SnowDepth.Field] = ("the depth of the snow", "die Schneehöhe"),
    };

    public static Note NoForecast(Language language) => Say(language, "typical_only",
        "Typical values are no forecast. They say nothing about a single day.",
        "Übliche Werte sind keine Vorhersage. Sie sagen nichts über einen einzelnen Tag.");

    public static Note ForecastMissing(Language language) => Say(language, "forecast_missing",
        "There is no forecast for some of the next days.",
        "Für einen Teil der nächsten Tage liegt keine Vorhersage vor.");

    public static Note ForecastOutdated(Language language) => Say(language, "forecast_outdated",
        "The last forecast is older than a day and does not count any more.",
        "Die letzte Vorhersage ist älter als einen Tag und zählt nicht mehr.");

    public static Note Entered(Language language) => Say(language, "entered_values",
        "People entered some of the values. They go before what the sources say.",
        "Einige Werte haben Menschen eingetragen. Sie gehen den Quellen vor.");

    /// <param name="fields">The names in the answer.</param>
    public static Note ForecastUnknown(IEnumerable<string> fields, Language language) => Say(language, "unknown_forecast_values",
        $"Nobody forecasts here: {List(fields, Language.En)}.", $"Dafür gibt es hier keine Vorhersage: {List(fields, Language.De)}.");

    public static Note ElevationAdjusted(Language language) => Say(language, "elevation_adjusted",
        "The forecast temperatures are from a grid and were converted to the elevation of the place.",
        "Die vorhergesagten Temperaturen stammen aus einem Raster und wurden auf die Höhe des Orts umgerechnet.");

    public static Note PastDays(Language language) => Say(language, "past_days_left_out",
        "The period began in the past. These days are left out.",
        "Der Zeitraum beginnt in der Vergangenheit. Diese Tage fehlen.");

    public static Note Unknown(IEnumerable<Quantity> quantities, Language language) => Unknown(quantities.Select(q => q.Field), language);

    /// <param name="fields">The names in the answer.</param>
    public static Note Unknown(IEnumerable<string> fields, Language language) => Say(language, "unknown_values",
        $"Not known here: {List(fields, Language.En)}.", $"Hier nicht bekannt: {List(fields, Language.De)}.");

    public static Note YearsOfHistory(int first, int last, Language language) => Say(language, "years_of_history",
        $"The answer is about {first} to {last}. What was before is not known here, so nothing is the highest or the lowest ever.",
        $"Die Antwort gilt für {first} bis {last}. Was davor war, ist hier nicht bekannt. Nichts davon ist also ein Rekord für alle Zeiten.");

    public static Note IncompleteYears(IEnumerable<int> years, Language language) => Say(language, "incomplete_years",
        $"Days are missing in {string.Join(", ", years)}. Without enough days a year has no average and no sum, but its highest and lowest values count.",
        $"In {string.Join(", ", years)} fehlen Tage. Ohne genug Tage hat ein Jahr keinen Mittelwert und keine Summe, seine höchsten und tiefsten Werte zählen aber.");

    public static Note RunningYear(int year, DateOnly last, Language language) => Say(language, "running_year",
        $"{year} is there to compare. It counts neither for the average nor for the extremes. The last measured day is {last:yyyy-MM-dd}.",
        $"{year} steht zum Vergleich dabei und zählt weder zum Durchschnitt noch zu den Höchstwerten. Der letzte gemessene Tag ist der {last:dd.MM.yyyy}.");

    public static Note RunningYearMissing(int year, DateOnly last, Language language) => Say(language, "running_year_missing",
        $"There are no measured values of these days in {year} yet. The last measured day is {last:yyyy-MM-dd}.",
        $"Für {year} gibt es an diesen Tagen noch keine gemessenen Werte. Der letzte gemessene Tag ist der {last:dd.MM.yyyy}.");

    public static Note OlderYears(IEnumerable<Quantity> quantities, Language language) => Say(language, "older_years",
        $"There are not enough recent years. Older ones are included for: {List(quantities, Language.En)}.",
        $"Es gibt nicht genug aktuelle Jahre. Ältere sind enthalten für: {List(quantities, Language.De)}.");

    public static Note ElevationUnknown(Language language) => Say(language, "elevation_unknown",
        "Without an elevation in the question nobody checked whether the stations are at a similar height. In the mountains the values can be far off.",
        "Ohne Höhe in der Frage ist nicht geprüft, ob die Stationen ähnlich hoch liegen. Im Gebirge können die Werte weit daneben liegen.");

    public static Note StationsOnly(Language language) => Say(language, "stations_only",
        "The results are weather stations and no destinations. Whether a place is worth a visit is not known here.",
        "Die Treffer sind Wetterstationen und keine Reiseziele. Ob sich ein Ort lohnt, ist hier nicht bekannt.");

    public static Note StationsUnknown(int count, IEnumerable<Quantity> quantities, Language language) => Say(language, "stations_without_values",
        $"Stations that lack a value of the search are no results, even if nothing else speaks against them: {count}. Missing: {List(quantities, Language.En)}.",
        $"Stationen ohne einen gesuchten Wert sind keine Treffer, auch wenn sonst nichts gegen sie spricht: {count}. Es fehlen: {List(quantities, Language.De)}.");

    public static Note MoreResults(Language language) => Say(language, "more_results",
        "There are more results than the limit allows. Narrow the search or sort it in another way.",
        "Es gibt mehr Treffer, als die Grenze erlaubt. Die Suche enger fassen oder anders sortieren.");

    public static Note NoResults(Language language) => Say(language, "no_results",
        "No station has all that was asked for. Wider limits or a larger area may help.",
        "Keine Station erfüllt alles Gesuchte. Weitere Grenzen oder ein größeres Gebiet können helfen.");

    private static string List(IEnumerable<Quantity> quantities, Language language) => List(quantities.Select(q => q.Field), language);

    private static string List(IEnumerable<string> fields, Language language) =>
        string.Join(", ", fields.Select(field => language == Language.De ? Names[field].De : Names[field].En));

    private static Note Say(Language language, string code, string en, string de) => new(code, language == Language.De ? de : en);
}
