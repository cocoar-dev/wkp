namespace Wkp.Platform.Climate;

/// <summary>When the sun is above the horizon. It follows from the position and the day alone. The equations are those of the NOAA solar calculator.</summary>
internal static class Sun
{
    /// <summary>The center of the sun at sunrise: half its diameter and the refraction of the air below the horizon.</summary>
    private const double Horizon = -0.833;

    private static readonly DateTime Epoch = new(2000, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    /// <returns>Hours, from 0 in the polar night to 24.</returns>
    public static double Hours(double lat, DateOnly day) => HalfDay(lat, Position(day.ToDateTime(new(12, 0), DateTimeKind.Utc)).Declination) * 2 / 15;

    public static double AverageHours(double lat, DateOnly from, DateOnly until) =>
        Enumerable.Range(0, until.DayNumber - from.DayNumber + 1).Average(i => Hours(lat, from.AddDays(i)));

    /// <returns>In the time of the place, to the minute. Null when the sun does not rise or does not set on this day.</returns>
    public static (DateTimeOffset Rise, DateTimeOffset Set)? Times(Place place, DateOnly day)
    {
        var noon = new DateTimeOffset(day.ToDateTime(new(12, 0)), TimeSpan.Zero).AddMinutes(-4 * place.Lon);
        // Where the clocks are far ahead of the sun or behind it, the noon of this day of UTC is on another day of the place.
        noon = noon.AddDays(day.DayNumber - PlaceTime.Today(place.TimeZone, noon).DayNumber);
        var (declination, equation) = Position(noon.UtcDateTime);
        var half = HalfDay(place.Lat, declination);
        if (half is <= 0 or >= 180)
        {
            return null;
        }

        noon = noon.AddMinutes(-equation);
        return (Minute(place, noon.AddMinutes(-4 * half)), Minute(place, noon.AddMinutes(4 * half)));
    }

    private static DateTimeOffset Minute(Place place, DateTimeOffset time)
    {
        var rounded = new DateTimeOffset((time.UtcTicks + TimeSpan.TicksPerMinute / 2) / TimeSpan.TicksPerMinute * TimeSpan.TicksPerMinute, TimeSpan.Zero);
        return PlaceTime.At(place.TimeZone, rounded);
    }

    /// <summary>The angle that the earth turns from sunrise to noon, from 0 to 180 degrees.</summary>
    private static double HalfDay(double lat, double declination)
    {
        var (latitude, tilt) = (double.DegreesToRadians(lat), double.DegreesToRadians(declination));
        var cosine = (Math.Sin(double.DegreesToRadians(Horizon)) - Math.Sin(latitude) * Math.Sin(tilt)) / (Math.Cos(latitude) * Math.Cos(tilt));
        return double.RadiansToDegrees(Math.Acos(Math.Clamp(cosine, -1, 1)));
    }

    /// <returns>The declination of the sun in degrees, and how many minutes a sundial is ahead of the clock.</returns>
    private static (double Declination, double Equation) Position(DateTime time)
    {
        var centuries = (time - Epoch).TotalDays / 36525;
        var longitude = (280.46646 + centuries * 36000.76983) % 360;
        var anomaly = double.DegreesToRadians(357.52911 + centuries * 35999.05029);
        var eccentricity = 0.016708634 - centuries * 0.000042037;
        var center = Math.Sin(anomaly) * (1.914602 - centuries * 0.004817) + Math.Sin(2 * anomaly) * 0.019993 + Math.Sin(3 * anomaly) * 0.000289;
        var node = double.DegreesToRadians(125.04 - 1934.136 * centuries);
        var apparent = double.DegreesToRadians(longitude + center - 0.00569 - 0.00478 * Math.Sin(node));
        var tilt = double.DegreesToRadians(23.4393 - 0.0130 * centuries + 0.00256 * Math.Cos(node));
        var y = Math.Pow(Math.Tan(tilt / 2), 2);
        var mean = double.DegreesToRadians(longitude);
        var equation = y * Math.Sin(2 * mean) - 2 * eccentricity * Math.Sin(anomaly) + 4 * eccentricity * y * Math.Sin(anomaly) * Math.Cos(2 * mean)
            - y * y * Math.Sin(4 * mean) / 2 - 1.25 * eccentricity * eccentricity * Math.Sin(2 * anomaly);
        return (double.RadiansToDegrees(Math.Asin(Math.Sin(tilt) * Math.Sin(apparent))), 4 * double.RadiansToDegrees(equation));
    }
}
