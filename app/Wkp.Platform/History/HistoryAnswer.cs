using Wkp.Platform.Climate;
using Wkp.Platform.Store;

namespace Wkp.Platform.History;

/// <summary>A value and the day it was measured on.</summary>
public sealed record MeasuredValue(DateOnly Date, double Value);

/// <summary>What a station measured on a day, without what it did not report.</summary>
/// <param name="TemperatureMax">Degrees Celsius.</param>
/// <param name="TemperatureMin">Degrees Celsius.</param>
/// <param name="RainAmount">Millimetres, snow as the water it melts to.</param>
/// <param name="SnowDepth">Centimetres of snow on the ground.</param>
public sealed record MeasuredDay(DateOnly Date, double? TemperatureMax, double? TemperatureMin, double? RainAmount, double? SnowDepth);

/// <summary>The days of the question in one year. An average or a sum is missing when too many of the days are.</summary>
/// <param name="Year">The one of the first day. The days can go over the turn of the year.</param>
/// <param name="TemperatureMax">The average of the daily maximum, in degrees Celsius.</param>
/// <param name="TemperatureMin">The average of the daily minimum, in degrees Celsius.</param>
/// <param name="RainAmount">The sum, in millimetres.</param>
/// <param name="RainDays">How many days had at least 1 mm.</param>
/// <param name="SnowDepth">The deepest snow on the ground, in centimetres.</param>
/// <param name="Warmest">The greatest maximum temperature.</param>
/// <param name="Coldest">The least minimum temperature.</param>
/// <param name="Wettest">The most rain on a day. Missing without rain.</param>
/// <param name="Days">Only if the question asks for them.</param>
public sealed record HistoryYear(
    int Year, DateOnly From, DateOnly Until, double? TemperatureMax, double? TemperatureMin, double? RainAmount, int? RainDays, double? SnowDepth,
    MeasuredValue? Warmest, MeasuredValue? Coldest, MeasuredValue? Wettest, IReadOnlyList<MeasuredDay>? Days);

/// <summary>The average of the years, each as in <see cref="HistoryYear"/>.</summary>
public sealed record HistoryAverage(double? TemperatureMax, double? TemperatureMin, double? RainAmount, double? RainDays);

/// <summary>The highest and lowest values of all the years.</summary>
public sealed record HistoryExtremes(MeasuredValue? Warmest, MeasuredValue? Coldest, MeasuredValue? Wettest, MeasuredValue? DeepestSnow);

/// <summary>The station that has a value in all years.</summary>
/// <param name="Source">The key of the source.</param>
/// <param name="StationId">The identifier of the station at the source.</param>
/// <param name="ElevationDifference">How much higher the station is than the place, in metres.</param>
/// <param name="CompleteYears">How many of the years have enough of the days for an average or a sum.</param>
/// <param name="MeasuredUntil">The last day that is known.</param>
public sealed record HistoryOrigin(
    string Source, string Station, string StationId, double Lat, double Lon, double DistanceKm, double? Elevation, double? ElevationDifference, int CompleteYears,
    DateOnly MeasuredUntil);

/// <param name="From">The first day in each year, such as <c>12-24</c>.</param>
/// <param name="FirstYear">There is nothing here about the time before.</param>
/// <param name="Years">The complete years, the earliest first.</param>
/// <param name="RunningYear">The year that is not over yet. It is in neither the average nor the extremes.</param>
/// <param name="Origins">By the name of the value.</param>
public sealed record HistoryAnswer(
    Place Place, string From, string Until, int FirstYear, int LastYear, IReadOnlyList<HistoryYear> Years, HistoryYear? RunningYear, HistoryAverage Average,
    HistoryExtremes Extremes, IReadOnlyDictionary<string, HistoryOrigin> Origins, IReadOnlyList<Note> Notes, IReadOnlyList<SourceInfo> Sources);
