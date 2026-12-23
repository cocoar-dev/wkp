namespace Wkp.Platform.Climate;

/// <summary>How long the sun is above the horizon. It follows from the latitude and the day alone.</summary>
internal static class DayLength
{
    /// <summary>The center of the sun at sunrise: half its diameter and the refraction of the air below the horizon.</summary>
    private const double Horizon = -0.833;

    private const double Tilt = 23.44;

    /// <returns>Hours, from 0 in the polar night to 24.</returns>
    public static double Of(double lat, DateOnly day)
    {
        var latitude = double.DegreesToRadians(lat);
        // Days since the winter solstice, on a circle.
        var declination = -double.DegreesToRadians(Tilt) * Math.Cos(2 * Math.PI / 365.24 * (day.DayOfYear + 10));
        var angle = (Math.Sin(double.DegreesToRadians(Horizon)) - Math.Sin(latitude) * Math.Sin(declination)) / (Math.Cos(latitude) * Math.Cos(declination));
        return Math.Acos(Math.Clamp(angle, -1, 1)) * 24 / Math.PI;
    }

    public static double Average(double lat, DateOnly from, DateOnly until) =>
        Enumerable.Range(0, until.DayNumber - from.DayNumber + 1).Average(i => Of(lat, from.AddDays(i)));
}
