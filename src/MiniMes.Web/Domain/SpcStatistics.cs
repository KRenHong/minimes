namespace MiniMes.Web.Domain;

// The statistics of a control chart (SPC: statistical process control).
// The pages read these numbers from the SQL view vw_SpcByTool. This class is the same formulas in
// plain C#: the readable definition, and what the database tests check the view against.
public static class SpcStatistics
{
    // Needs at least one value.
    public static decimal Mean(IReadOnlyCollection<decimal> values)
    {
        return values.Sum() / values.Count;
    }

    // How far the values usually are from their mean. Null under 2 values: one value has no spread.
    public static decimal? SampleStandardDeviation(IReadOnlyCollection<decimal> values)
    {
        if (values.Count < 2)
        {
            return null;
        }

        var mean = Mean(values);
        var sumOfSquares = values.Sum(value => (value - mean) * (value - mean));

        // "Sample": divide by n - 1, because the runs are a sample of everything the machine makes.
        var variance = sumOfSquares / (values.Count - 1);

        // .NET has a square root only for double. The value is converted for this one call and goes
        // straight back to decimal. A double keeps at least 15 digits, more than the page shows.
        return (decimal)Math.Sqrt((double)variance);
    }

    // Cpk = min(USL - mean, mean - LSL) / (3 x standard deviation): how often "3 standard
    // deviations" fits between the mean and the nearest spec limit.
    // Null when there is no standard deviation, or when it is 0: then all runs gave the same value
    // and the formula would divide by zero.
    public static decimal? Cpk(decimal mean, decimal? standardDeviation, decimal lsl, decimal usl)
    {
        if (standardDeviation is null or 0)
        {
            return null;
        }

        return Math.Min(usl - mean, mean - lsl) / (3 * standardDeviation);
    }
}
