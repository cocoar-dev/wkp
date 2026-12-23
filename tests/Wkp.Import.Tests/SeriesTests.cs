namespace Wkp.Import.Tests;

public sealed class SeriesTests
{
    private static readonly Years Years = new(2025);

    private static Series Of(IEnumerable<int> years, Func<int, float> value)
    {
        var series = new Series(Years);
        foreach (var year in years)
        {
            for (var month = 1; month <= 12; month++)
            {
                series.Set(year, month, value(year));
            }
        }

        return series;
    }

    [Fact]
    public void Takes_the_last_ten_years_and_forgets_the_older_ones()
    {
        var typical = Of(Enumerable.Range(1980, 46), year => year < 2016 ? 0 : 20).Average("q")!;
        Assert.Equal(("q", 2016, 2025, 10), (typical.Quantity, typical.FromYear, typical.UntilYear, typical.Count));
        Assert.All(typical.Months, m => Assert.Equal(20, m));
    }

    [Fact]
    public void Eight_of_the_ten_years_are_enough()
    {
        Assert.Equal((2016, 2025, 8), Period(Of(Enumerable.Range(2017, 8), _ => 1)));
        Assert.Null(Of(Enumerable.Range(2017, 7), _ => 1).Average("q"));
    }

    [Fact]
    public void Older_years_fill_in_and_say_which_they_are()
    {
        Assert.Equal((1995, 2004, 10), Period(Of(Enumerable.Range(1995, 10), _ => 1)));
        Assert.Null(Of(Enumerable.Range(1995, 9), _ => 1).Average("q"));
        // What is before 1991 does not count at all.
        Assert.Null(Of(Enumerable.Range(1960, 35), _ => 1).Average("q"));
    }

    [Fact]
    public void One_month_with_too_few_years_makes_the_whole_quantity_unknown()
    {
        var series = Of(Enumerable.Range(2016, 7), _ => 1);
        for (var year = 2023; year <= 2025; year++)
        {
            for (var month = 1; month <= 11; month++)
            {
                series.Set(year, month, 1);
            }
        }

        Assert.Null(series.Average("q"));
    }

    private static (int, int, int) Period(Series series) => series.Average("q") is { } t ? (t.FromYear, t.UntilYear, t.Count) : default;
}
