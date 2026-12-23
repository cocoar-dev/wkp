using System.Globalization;
using System.Text.Json;

namespace Wkp.Import;

/// <summary>
/// Forecasts of the European Centre for Medium-Range Weather Forecasts for the whole world, on a grid of a quarter of a degree. An
/// index says where in a file each field is, so that only the fields that are needed are read.
/// </summary>
internal sealed class EcmwfOpenData(Web web, TimeProvider clock) : IForecastSource
{
    public const string Key = "ecmwf-open-data";

    /// <summary>One of the places where ECMWF puts its open data itself. The others refuse several requests at once.</summary>
    private const string Root = "https://storage.googleapis.com/ecmwf-open-data";
    private const int Parallel = 6;

    /// <summary>Enough for ten days in every time zone, until the next run has arrived.</summary>
    internal const int LastStep = 264;
    private const int Days = 11;
    private const float Zero = 273.15f;
    private const float Gravity = 9.80665f;

    /// <summary>From here on there is rain.</summary>
    private const float Wet = 1;

    /// <summary>Hours since the run: three apart, and six from the sixth day on.</summary>
    private static readonly int[] Steps = [.. Enumerable.Range(1, 48).Select(i => i * 3), .. Enumerable.Range(1, (LastStep - 144) / 6).Select(i => 144 + i * 6)];

    /// <summary>The runs of 6 and 18 o'clock are too short.</summary>
    public async Task<DateTimeOffset> Newest()
    {
        var now = clock.GetUtcNow();
        var run = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour / 12 * 12, 0, 0, TimeSpan.Zero);
        for (var attempt = 0; attempt < 5; attempt++, run = run.AddHours(-12))
        {
            // The probabilities come last.
            if (await web.Exists($"{Probabilities(run, 360)}.index") && await web.Exists($"{Values(run, LastStep)}.index"))
            {
                return run;
            }
        }

        throw new InvalidDataException("The source has no forecast of the last two days.");
    }

    public async Task<IReadOnlyList<ForecastPoint>> Read(DateTimeOffset issued)
    {
        var start = await Fields($"{Values(issued, 0)}", f => f.Param is "z" or "lsm");
        var cells = Cells(start.Single(f => f.Field.Param == "lsm").Values);
        var heights = start.Single(f => f.Field.Param == "z").Values;
        var grid = new Grid(cells, issued.UtcDateTime);
        var options = new ParallelOptions { MaxDegreeOfParallelism = Parallel };
        await System.Threading.Tasks.Parallel.ForAsync(0, Steps.Length, options, async (i, _) =>
        {
            foreach (var (field, values) in await Fields(Values(issued, Steps[i]), f => f.Param is "mx2t3" or "mx2t6" or "mn2t3" or "mn2t6" or "10fg" or "10fg3" or "tp" or "sf" or "tcc", 6))
            {
                grid.Add(field.Param[..2], i, values);
            }
        });

        var windows = new List<(Window Window, float[] Values)>();
        foreach (var step in new[] { 240, 360 })
        {
            foreach (var (field, values) in await Fields(Probabilities(issued, step), f => f.Param == "tpg1" && int.Parse(f.Step.Split('-')[1], CultureInfo.InvariantCulture) <= LastStep))
            {
                var hours = Array.ConvertAll(field.Step.Split('-'), h => int.Parse(h, CultureInfo.InvariantCulture));
                windows.Add((new(issued.UtcDateTime.AddHours(hours[0]), issued.UtcDateTime.AddHours(hours[1])), [.. cells.Select(c => values[c])]));
            }
        }

        return grid.Points(heights, windows);
    }

    private static string Folder(DateTimeOffset run) => $"{Root}/{run:yyyyMMdd}/{run:HH}z/ifs/0p25";

    private static string Values(DateTimeOffset run, int step) => $"{Folder(run)}/oper/{run:yyyyMMddHH}0000-{step}h-oper-fc";

    private static string Probabilities(DateTimeOffset run, int step) => $"{Folder(run)}/enfo/{run:yyyyMMddHH}0000-{step}h-enfo-ep";

    private async Task<List<(Field Field, float[] Values)>> Fields(string file, Func<Field, bool> wanted, int? count = null)
    {
        var index = System.Text.Encoding.UTF8.GetString(await web.Bytes($"{file}.index"));
        var fields = index.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => JsonSerializer.Deserialize<Field>(line)!)
            .Where(f => f.Levtype == "sfc" && wanted(f)).ToList();
        if (fields.Count == 0 || (count is { } expected && fields.Count != expected))
        {
            throw new InvalidDataException($"{file} has not the expected fields.");
        }

        var read = new List<(Field, float[])>();
        foreach (var field in fields)
        {
            read.Add((field, Grib.Read(await web.Bytes($"{file}.grib2", field.Offset, field.Length))));
        }

        return read;
    }

    /// <summary>
    /// Every cell with land in it or beside it. The sea is smooth and has only every fourth one, which is still within 50 km of every place.
    /// Towards the poles the cells come closer to each other, and some are left out. Antarctica has none.
    /// </summary>
    internal static int[] Cells(float[] land)
    {
        var cells = new List<int>();
        for (var row = 1; row < Grib.Rows - 1; row++)
        {
            var lat = 90 - row * Grib.Step;
            if (lat < -60)
            {
                break;
            }

            var every = Math.Abs(lat) > 75.5 ? 4 : Math.Abs(lat) > 60 ? 2 : 1;
            for (var column = 0; column < Grib.Columns; column += every)
            {
                if ((row % 2 == 0 && column % (2 * every) == 0) || HasLand(land, row, column))
                {
                    cells.Add(row * Grib.Columns + column);
                }
            }
        }

        return [.. cells];
    }

    private static bool HasLand(float[] land, int row, int column)
    {
        for (var y = -1; y <= 1; y++)
        {
            for (var x = -1; x <= 1; x++)
            {
                if (land[(row + y) * Grib.Columns + (column + x + Grib.Columns) % Grib.Columns] > 0.01f)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>A line of the index.</summary>
    private sealed record Field(
        [property: System.Text.Json.Serialization.JsonPropertyName("param")] string Param,
        [property: System.Text.Json.Serialization.JsonPropertyName("levtype")] string Levtype,
        [property: System.Text.Json.Serialization.JsonPropertyName("step")] string Step,
        [property: System.Text.Json.Serialization.JsonPropertyName("_offset")] long Offset,
        [property: System.Text.Json.Serialization.JsonPropertyName("_length")] int Length);

    /// <summary>Puts the steps together to days while they arrive, in any order. All steps at once would need several GB of memory.</summary>
    internal sealed class Grid
    {
        private readonly int[] _cells;
        private readonly int[] _zoneOf;
        private readonly Zone[] _zones;
        private readonly float[] _max;
        private readonly float[] _min;
        private readonly float[] _gust;
        private readonly float[] _amount;
        private readonly float[] _daytimeAmount;
        private readonly float[] _daytimeSnow;
        private readonly float[] _clouds;

        public Grid(int[] cells, DateTime issued)
        {
            _cells = cells;
            var names = new string[cells.Length];
            System.Threading.Tasks.Parallel.For(0, cells.Length, i => names[i] = LocalDays.ZoneOf(Lat(cells[i]), Lon(cells[i])));
            var zones = names.Distinct().ToList();
            var numbers = zones.Select((name, i) => (name, i)).ToDictionary(z => z.name, z => z.i);
            _zoneOf = Array.ConvertAll(names, name => numbers[name]);
            _zones = [.. zones.Select(name => new Zone(new(name, issued, Days), issued))];
            _max = Filled(float.MinValue);
            _min = Filled(float.MaxValue);
            _gust = Filled(0);
            _amount = Filled(0);
            _daytimeAmount = Filled(0);
            _daytimeSnow = Filled(0);
            _clouds = Filled(0);
        }

        /// <param name="kind">The first two letters of the parameter.</param>
        public void Add(string kind, int step, float[] values)
        {
            switch (kind)
            {
                case "mx":
                    Each(_max, z => z.Day.DayOf[step], values, Math.Max);
                    break;
                case "mn":
                    Each(_min, z => z.Day.DayOf[step], values, Math.Min);
                    break;
                case "10":
                    Each(_gust, z => z.Day.DayOf[step], values, Math.Max);
                    break;
                case "tc":
                    Each(_clouds, z => z.Daytime.DayOf[step], values, (sum, value) => sum + value);
                    break;
                case "tp":
                    Since(_amount, z => z.Day, step, values);
                    Since(_daytimeAmount, z => z.Daytime, step, values);
                    break;
                case "sf":
                    Since(_daytimeSnow, z => z.Daytime, step, values);
                    break;
            }
        }

        /// <summary>The amounts are since the run. So a step ends its own window and begins the next one.</summary>
        private void Since(float[] sums, Func<Zone, DayPlan> plan, int step, float[] values)
        {
            Each(sums, z => plan(z).DayOf[step], values, (sum, value) => sum + value);
            if (step + 1 < Steps.Length)
            {
                Each(sums, z => plan(z).DayOf[step + 1], values, (sum, value) => sum - value);
            }
        }

        private void Each(float[] into, Func<Zone, int> dayOf, float[] values, Func<float, float, float> together)
        {
            var days = Array.ConvertAll(_zones, z => dayOf(z));
            lock (into)
            {
                for (var i = 0; i < _cells.Length; i++)
                {
                    if (days[_zoneOf[i]] is >= 0 and var day)
                    {
                        ref var one = ref into[i * Days + day];
                        one = together(one, values[_cells[i]]);
                    }
                }
            }
        }

        public IReadOnlyList<ForecastPoint> Points(float[] heights, List<(Window Window, float[] Values)> probabilities)
        {
            var windows = probabilities.ConvertAll(p => p.Window);
            var best = Array.ConvertAll(_zones, z => z.Days.Best(windows));
            var points = new ForecastPoint[_cells.Length];
            System.Threading.Tasks.Parallel.For(0, _cells.Length, i =>
            {
                var zone = _zones[_zoneOf[i]];
                float?[] Values(bool[] known, Func<int, float> value) => [.. known.Select((k, day) => k ? value(i * Days + day) : (float?)null)];
                var (lat, lon) = (Lat(_cells[i]), Lon(_cells[i]));
                points[i] = new(
                    string.Create(CultureInfo.InvariantCulture, $"{lat:0.00},{lon:0.00}"), "grid_cell", null, lat, lon, heights[_cells[i]] / Gravity, zone.Days.First,
                    [.. zone.KnowsDaytime.Select((known, day) => known ? Weather(i * Days + day, zone.DaytimeSteps[day]) : null)],
                    Values(zone.KnowsAfternoon, k => _max[k] - Zero),
                    Values(zone.KnowsDay, k => _min[k] - Zero),
                    [.. best[_zoneOf[i]].Select(w => w < 0 ? null : (float?)Math.Clamp(probabilities[w].Values[i] / 100, 0, 1))],
                    // Differences of rounded numbers can be a little below zero.
                    Values(zone.KnowsDay, k => Math.Max(0, _amount[k] * 1000)),
                    Values(zone.KnowsDay, k => _gust[k]));
            });
            return points;
        }

        /// <summary>The model has no word for the weather. Fog and thunderstorms stay unknown to it.</summary>
        private string Weather(int at, int steps) =>
            _daytimeAmount[at] * 1000 < Wet ? Condition.Of(_clouds[at] / steps)
            : (_daytimeSnow[at] / _daytimeAmount[at]) switch { >= 0.7f => Condition.Snow, >= 0.3f => Condition.Sleet, _ => Condition.Rain };

        private float[] Filled(float value)
        {
            var values = new float[_cells.Length * Days];
            Array.Fill(values, value);
            return values;
        }

        private static double Lat(int cell) => 90 - cell / Grib.Columns * Grib.Step;

        private static double Lon(int cell) => -180 + cell % Grib.Columns * Grib.Step;

        private sealed class Zone
        {
            public Zone(LocalDays days, DateTime issued)
            {
                Days = days;
                var windows = Steps.Select((step, i) => new Window(issued.AddHours(i == 0 ? 0 : Steps[i - 1]), issued.AddHours(step))).ToList();
                Day = days.Plan(windows, Needs.Day);
                Daytime = days.Plan(windows, Needs.Daytime);
                (KnowsDay, KnowsDaytime, KnowsAfternoon) = (Day.Complete(), Daytime.Complete(), days.Plan(windows, Needs.Afternoon).Complete());
                DaytimeSteps = [.. Enumerable.Range(0, days.Count).Select(day => Daytime.DayOf.Count(d => d == day))];
            }

            public LocalDays Days { get; }

            public DayPlan Day { get; }

            public DayPlan Daytime { get; }

            public bool[] KnowsDay { get; }

            public bool[] KnowsDaytime { get; }

            public bool[] KnowsAfternoon { get; }

            public int[] DaytimeSteps { get; }
        }
    }
}
