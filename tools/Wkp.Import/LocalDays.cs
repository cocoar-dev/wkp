using GeoTimeZone;

namespace Wkp.Import;

/// <summary>What a value of a source is for: the time from its start until its end, in UTC.</summary>
internal readonly record struct Window(DateTime Start, DateTime End)
{
    public double Hours => (End - Start).TotalHours;

    public DateTime Middle => Start + (End - Start) / 2;
}

/// <summary>The part of a day that has to be known before anybody can say something about the day.</summary>
internal enum Needs
{
    /// <summary>All of it, for a minimum or an amount.</summary>
    Day,

    /// <summary>From 10 o'clock on, for the maximum of a temperature: it does not come before.</summary>
    Afternoon,

    /// <summary>From 7 to 21 o'clock, and nothing else counts: nobody cares for the clouds of the night.</summary>
    Daytime,
}

/// <summary>The days of a forecast in one time zone.</summary>
internal sealed class LocalDays
{
    /// <summary>So much of what is needed may be missing: sources have steps of up to six hours.</summary>
    private const double Tolerance = 3;

    /// <summary>What a window of 24 hours has to share with a day to speak for it.</summary>
    public const double MostOfADay = 16;

    private readonly (DateTime Start, DateTime End)[] _days;
    private readonly TimeZoneInfo _zone;

    /// <param name="issued">The first day is the one on which the forecast begins.</param>
    /// <param name="count">How many days the source reaches at most.</param>
    public LocalDays(string zone, DateTime issued, int count)
    {
        _zone = TimeZoneInfo.TryFindSystemTimeZoneById(zone, out var found) ? found : TimeZoneInfo.Utc;
        First = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(issued, _zone));
        _days = [.. Enumerable.Range(0, count).Select(i => (At(First.AddDays(i), 0), At(First.AddDays(i + 1), 0)))];
    }

    public DateOnly First { get; }

    public int Count => _days.Length;

    public static string ZoneOf(double lat, double lon) => TimeZoneLookup.GetTimeZone(lat, lon).Result;

    /// <summary>Which of the windows count for each day.</summary>
    /// <returns>For each window the day that has its middle, or -1. And for each day which of its windows it needs, with the hours.</returns>
    public DayPlan Plan(IReadOnlyList<Window> windows, Needs needs)
    {
        var days = new int[windows.Count];
        var needed = new bool[windows.Count];
        var hours = new double[Count];
        for (var day = 0; day < Count; day++)
        {
            var (from, until) = needs switch
            {
                Needs.Afternoon => (At(First.AddDays(day), 10), _days[day].End),
                Needs.Daytime => (At(First.AddDays(day), 7), At(First.AddDays(day), 21)),
                _ => _days[day],
            };
            hours[day] = (until - from).TotalHours - Tolerance;
            for (var i = 0; i < windows.Count; i++)
            {
                var middle = windows[i].Middle;
                needed[i] |= middle >= from && middle < until;
            }
        }

        for (var i = 0; i < windows.Count; i++)
        {
            var middle = windows[i].Middle;
            days[i] = needs == Needs.Daytime && !needed[i] ? -1 : Array.FindIndex(_days, d => middle >= d.Start && middle < d.End);
        }

        return new(days, needed, [.. windows.Select(w => w.Hours)], hours);
    }

    /// <summary>For each day the window that shares the most hours with it, or -1 when each has too few of them.</summary>
    public int[] Best(IReadOnlyList<Window> windows) => [.. Enumerable.Range(0, Count).Select(day =>
    {
        var best = Enumerable.Range(0, windows.Count).DefaultIfEmpty(-1).MaxBy(i => i < 0 ? 0 : Overlap(day, windows[i]));
        return best >= 0 && Overlap(day, windows[best]) >= MostOfADay ? best : -1;
    })];

    /// <returns>Hours. Negative when they are apart.</returns>
    public double Overlap(int day, Window window) => (Min(_days[day].End, window.End) - Max(_days[day].Start, window.Start)).TotalHours;

    public bool Contains(int day, Window window) => window.Start >= _days[day].Start && window.End <= _days[day].End;

    private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;

    private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;

    private DateTime At(DateOnly day, int hour)
    {
        var local = day.ToDateTime(new(hour, 0));
        // An hour that the clocks skip: the day begins after it.
        return TimeZoneInfo.ConvertTimeToUtc(_zone.IsInvalidTime(local) ? local.AddHours(1) : local, _zone);
    }
}

/// <param name="DayOf">For each window the index of its day, or -1.</param>
/// <param name="Needed">Whether the window is in the part of the day that has to be known.</param>
/// <param name="Hours">Of each window.</param>
/// <param name="Required">How many hours each day needs.</param>
internal sealed record DayPlan(int[] DayOf, bool[] Needed, double[] Hours, double[] Required)
{
    /// <summary>The days that have enough when no value is missing.</summary>
    public bool[] Complete() => Enough(_ => true);

    public bool[] Enough(Func<int, bool> known)
    {
        var sums = new double[Required.Length];
        for (var i = 0; i < DayOf.Length; i++)
        {
            if (DayOf[i] >= 0 && Needed[i] && known(i))
            {
                sums[DayOf[i]] += Hours[i];
            }
        }

        return [.. sums.Zip(Required, (sum, required) => sum >= required)];
    }

    /// <returns>For each day the values of its windows put together, or null when too many of them are missing.</returns>
    public float?[] Fold(IReadOnlyList<float?> values, Func<float, float, float> together)
    {
        var result = new float?[Required.Length];
        for (var i = 0; i < DayOf.Length; i++)
        {
            if (DayOf[i] is >= 0 and var day && values[i] is { } value)
            {
                result[day] = result[day] is { } before ? together(before, value) : value;
            }
        }

        var enough = Enough(i => values[i] is not null);
        return [.. result.Select((value, day) => enough[day] ? value : null)];
    }
}
