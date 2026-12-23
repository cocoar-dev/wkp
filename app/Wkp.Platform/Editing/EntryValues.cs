using System.Text.Json;
using Wkp.Platform.Api;
using Wkp.Platform.Climate;
using Wkp.Platform.Forecasts;
using Wkp.Platform.Importing;
using Wkp.Platform.Store;

namespace Wkp.Platform.Editing;

/// <summary>What the imports say about one value. One of the two is there.</summary>
public sealed record KnownValue(double? Value, Condition? Condition)
{
    internal string Json() => JsonSerializer.Serialize(this, Deliveries.Json);

    internal static KnownValue? Of(string? json) => json is null ? null : JsonSerializer.Deserialize<KnownValue>(json, Deliveries.Json);
}

/// <summary>A value that people can enter: one of the typical weather of a month, or one of a day.</summary>
/// <param name="Key">Its name in the database.</param>
/// <param name="Field">Its name in answers.</param>
internal sealed record EditableValue(string Key, string Field, float Min, float Max, float Deviation)
{
    private static readonly EditableValue[] Months = [.. Quantity.All.Select(q => new EditableValue(q.Key, q.Field, q.Min, q.Max, q.Deviation))];

    private static readonly EditableValue[] Days =
    [
        .. ForecastValue.All.Select(v => new EditableValue(v.Key, v.Field, v.Min, v.Max, v.Deviation)),
        new(ForecastValue.ConditionField, ForecastValue.ConditionField, 0, 0, 0),
    ];

    public bool IsCondition => Key == ForecastValue.ConditionField;

    public static EditableValue Named(string field, bool ofDay) => Array.Find(ofDay ? Days : Months, v => v.Field == field)
        ?? throw ProblemException.Invalid($"'field' must be one of: {string.Join(", ", (ofDay ? Days : Months).Select(v => v.Field))}.");

    public static EditableValue Of(string key, bool ofDay) => Array.Find(ofDay ? Days : Months, v => v.Key == key)!;

    /// <summary>Whether the import says something else by now than when somebody decided.</summary>
    /// <param name="known">What it said then.</param>
    /// <param name="now">What it says now.</param>
    /// <param name="entered">What the person decided on.</param>
    public bool IsRemarkable(KnownValue? known, KnownValue? now, KnownValue entered) =>
        // The words for a day change all the time, and an import that knows nothing any more contradicts nobody.
        !IsCondition && now?.Value is { } value && Math.Abs(value - (known ?? entered).Value!.Value) > Deviation;
}

/// <summary>What the imports say at the places of entries, as if there were no entries.</summary>
internal static class ImportedValues
{
    /// <returns>For each question in the same order. Null when no import knows the value.</returns>
    public static async Task<IReadOnlyList<KnownValue?>> Read(
        WeatherSnapshot snapshot, IReadOnlyList<(Place Place, EditableValue Value, int? Month, DateOnly? Day)> questions, DateTimeOffset now)
    {
        var answers = new KnownValue?[questions.Count];
        var places = questions.Where(q => q.Month is not null).Select(q => q.Place).Distinct().ToList();
        var typical = places.Count == 0 ? [] : await TypicalWeather.Imported(snapshot, places, now);
        var forecasts = new Dictionary<Place, Forecasts.Forecasts.Imported>();
        foreach (var place in questions.Where(q => q.Day is not null).Select(q => q.Place).Distinct())
        {
            forecasts[place] = await Forecast(snapshot, place, now);
        }

        foreach (var (i, question) in questions.Index())
        {
            answers[i] = question.Month is { } month
                ? typical[places.IndexOf(question.Place)].GetValueOrDefault(Quantity.All.First(q => q.Key == question.Value.Key))?.Months[month - 1] is { } value
                    ? new(value, null) : null
                : forecasts[question.Place].Days.FirstOrDefault(d => d.Date == question.Day) is { } day && day.Has(question.Value.Field)
                    ? question.Value.IsCondition ? new(null, day.Condition) : new(day.Number(question.Value.Field), null)
                    : null;
        }

        return answers;
    }

    /// <summary>All the days that a forecast can have.</summary>
    public static Task<Forecasts.Forecasts.Imported> Forecast(WeatherSnapshot snapshot, Place place, DateTimeOffset now)
    {
        var today = PlaceTime.Today(place.TimeZone, now);
        return Forecasts.Forecasts.Import(snapshot, place, today, today.AddDays(Forecasts.Forecasts.Days - 1), now);
    }
}
