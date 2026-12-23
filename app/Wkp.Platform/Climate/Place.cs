using Wkp.Platform.Api;

namespace Wkp.Platform.Climate;

/// <param name="Elevation">In metres. Without it the height of the stations cannot be checked.</param>
public sealed record Place(double Lat, double Lon, double? Elevation, string TimeZone)
{
    /// <summary>Beyond, another point does not speak for the place.</summary>
    internal const double MaxMetres = 50_000;
    internal const double MaxElevationDifference = 300;

    internal static Place Of(double lat, double lon, double? elevation)
    {
        CheckPosition(lat, lon);
        return elevation is null or (>= -500 and <= 9000)
            ? new(lat, lon, elevation, PlaceTime.Zone(lat, lon))
            : throw ProblemException.Invalid("'elevation' must be from -500 to 9000 metres.");
    }

    internal static void CheckPosition(double lat, double lon)
    {
        // Not a number is in no range.
        if (lat is not (>= -90 and <= 90) || lon is not (>= -180 and <= 180))
        {
            throw ProblemException.Invalid("'lat' must be from -90 to 90 and 'lon' from -180 to 180.");
        }
    }
}
