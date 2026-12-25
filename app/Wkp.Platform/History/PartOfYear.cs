using System.Globalization;
using Wkp.Platform.Api;

namespace Wkp.Platform.History;

/// <summary>The same days in every year, such as a month or a holiday. They can go over the turn of the year.</summary>
internal sealed record PartOfYear(int FromMonth, int FromDay, int UntilMonth, int UntilDay)
{
    /// <summary>About a season.</summary>
    private const int MaxDays = 92;

    /// <summary>A year with 29 February, and one before such a year.</summary>
    private static readonly int[] Longest = [2024, 2023];

    public string From => $"{FromMonth:00}-{FromDay:00}";

    public string Until => $"{UntilMonth:00}-{UntilDay:00}";

    private bool IsOverNewYear => (UntilMonth, UntilDay).CompareTo((FromMonth, FromDay)) < 0;

    public static PartOfYear Of(string from, string until)
    {
        var (first, last) = (Day(nameof(from), from), Day(nameof(until), until));
        var part = new PartOfYear(first.Month, first.Day, last.Month, last.Day);
        return Longest.Max(year => part.In(year).Count) <= MaxDays ? part : throw ProblemException.Invalid($"A part of the year has at most {MaxDays} days.");
    }

    /// <summary>The days that begin in a year. 29 February is only there in a leap year.</summary>
    public IReadOnlyList<DateOnly> In(int year)
    {
        // The day before 1 March is the last one of February in every year.
        var first = FromDay > DateTime.DaysInMonth(year, FromMonth) ? new(year, FromMonth + 1, 1) : new DateOnly(year, FromMonth, FromDay);
        var end = IsOverNewYear ? year + 1 : year;
        var last = new DateOnly(end, UntilMonth, Math.Min(UntilDay, DateTime.DaysInMonth(end, UntilMonth)));
        return [.. Enumerable.Range(0, Math.Max(0, last.DayNumber - first.DayNumber + 1)).Select(first.AddDays)];
    }

    private static DateOnly Day(string name, string text) =>
        DateOnly.TryParseExact($"2024-{text}", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? day
            : throw ProblemException.Invalid($"'{name}' must be a month and a day such as 02-01.");
}
