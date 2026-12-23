namespace PVForecast.Backtest;

public readonly record struct Pair(DateTimeOffset Time, double Forecast, double Actual)
{
    public double Error => Forecast - Actual;
}

/// <summary>Errors in W; energy error in percent of measured energy.</summary>
public sealed record Score(int Count, double Mae, double Rmse, double Bias, double EnergyErrorPercent)
{
    public static Score Of(IReadOnlyCollection<Pair> pairs) => new(pairs.Count,
        pairs.Average(p => Math.Abs(p.Error)), Math.Sqrt(pairs.Average(p => p.Error * p.Error)),
        pairs.Average(p => p.Error), 100 * pairs.Sum(p => p.Error) / pairs.Sum(p => p.Actual));

    /// <summary>
    /// 95 % interval for the difference in mean absolute error, a minus b. Whole days are resampled, because errors
    /// within a day are related.
    /// </summary>
    public static (double Low, double High) CompareMae(IReadOnlyList<Pair> a, IReadOnlyList<Pair> b)
    {
        var days = a.Zip(b, (x, y) => (x.Time, Difference: Math.Abs(x.Error) - Math.Abs(y.Error)))
            .GroupBy(x => x.Time.UtcDateTime.Date)
            .Select(g => (Sum: g.Sum(x => x.Difference), Count: g.Count())).ToArray();
        var random = new Random(1);
        var samples = Enumerable.Range(0, 5000).Select(_ =>
        {
            var (sum, count) = (0.0, 0);
            for (var i = 0; i < days.Length; i++)
            {
                var day = days[random.Next(days.Length)];
                sum += day.Sum;
                count += day.Count;
            }

            return sum / count;
        }).Order().ToArray();
        return (samples[125], samples[4874]);
    }
}
