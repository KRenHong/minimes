using MiniMes.Web.Domain;

namespace MiniMes.Tests;

// The expected numbers were worked out by hand, not with the code under test.
public class SpcStatisticsTests
{
    [Fact]
    public void Cpk_IsTheDistanceToTheNearestLimitOverThreeStandardDeviations()
    {
        decimal[] runs = [1004m, 1005m, 1006m];

        var mean = SpcStatistics.Mean(runs);
        var standardDeviation = SpcStatistics.SampleStandardDeviation(runs);

        Assert.Equal(1005m, mean);
        Assert.Equal(1m, standardDeviation);

        // min(1015 - 1005, 1005 - 985) / (3 x 1) = 10 / 3
        Assert.Equal(3.3333m, Round(SpcStatistics.Cpk(mean, standardDeviation, 985m, 1015m)));
    }

    // Squares of the distances to the mean 5: 9+1+1+1+0+0+4+16 = 32. Divided by n - 1 = 7, not by 8.
    [Fact]
    public void StandardDeviation_DividesByOneLessThanTheNumberOfRuns()
    {
        Assert.Equal(2.1381m, Round(SpcStatistics.SampleStandardDeviation([2m, 4m, 4m, 4m, 5m, 5m, 7m, 9m])));
    }

    [Fact]
    public void StandardDeviation_OneRun_IsNull_AndSoIsCpk()
    {
        var standardDeviation = SpcStatistics.SampleStandardDeviation([1001m]);

        Assert.Null(standardDeviation);
        Assert.Null(SpcStatistics.Cpk(1001m, standardDeviation, 985m, 1015m));
    }

    [Fact]
    public void Cpk_AllRunsEqual_IsNullInsteadOfADivisionByZero()
    {
        var standardDeviation = SpcStatistics.SampleStandardDeviation([1001m, 1001m, 1001m]);

        Assert.Equal(0m, standardDeviation);
        Assert.Null(SpcStatistics.Cpk(1001m, standardDeviation, 985m, 1015m));
    }

    [Theory]
    [InlineData(990, 0.8333)]  // (990 - 985) / 6: the lower limit is nearer
    [InlineData(1010, 0.8333)] // (1015 - 1010) / 6: the upper limit is nearer
    [InlineData(1021, -1)]     // (1015 - 1021) / 6: the mean itself is out of spec
    public void Cpk_UsesTheNearestSpecLimit(int mean, decimal expected)
    {
        Assert.Equal(expected, Round(SpcStatistics.Cpk(mean, 2m, 985m, 1015m)));
    }

    private static decimal? Round(decimal? value)
    {
        return value is decimal number ? Math.Round(number, 4) : null;
    }
}
