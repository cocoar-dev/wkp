using GeoTimeZone;

namespace Wkp.Platform.Climate;

internal static class PlaceTime
{
    public static string Zone(double lat, double lon) => TimeZoneLookup.GetTimeZone(lat, lon).Result;

    /// <summary>The day it is at the place.</summary>
    public static DateOnly Today(string zone, DateTimeOffset now) => DateOnly.FromDateTime(At(zone, now).DateTime);

    /// <summary>The time on the clocks of the place. Without data for its zone in the system it is the one of UTC.</summary>
    public static DateTimeOffset At(string zone, DateTimeOffset time) =>
        TimeZoneInfo.TryFindSystemTimeZoneById(zone, out var found) ? TimeZoneInfo.ConvertTime(time, found) : time.ToUniversalTime();
}
