using GeoTimeZone;

namespace Wkp.Platform.Climate;

internal static class PlaceTime
{
    public static string Zone(double lat, double lon) => TimeZoneLookup.GetTimeZone(lat, lon).Result;

    /// <summary>The day it is at the place. Without data for its zone in the system it is the one of UTC.</summary>
    public static DateOnly Today(string zone, DateTimeOffset now) => DateOnly.FromDateTime(
        TimeZoneInfo.TryFindSystemTimeZoneById(zone, out var found) ? TimeZoneInfo.ConvertTime(now, found).DateTime : now.UtcDateTime);
}
