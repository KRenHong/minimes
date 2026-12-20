using MiniMes.Web.Domain;
using MiniMes.Web.Equipment;

namespace MiniMes.Tests;

// Tester's R13 cases for limits other than the seeded ones: the demo's ALN-1000 v3 (step 6 of the
// demo flow) and a version whose spec is wider than 1030. Pure C#, no database.
public class SimulatedMeasurementEdgeTests
{
    // R13: OutOfSpec at step 20 gives exactly 1030 (demo step 4), also with the tighter v3.
    [Fact]
    public void R13_OutOfSpec_Step20_WithAln1000V3_IsExactly1030_AndAFail()
    {
        var v3 = Limits(988m, 994m, 1000m, 1006m, 1012m);

        var value = SimulatedMeasurement.For(SimulatedResult.OutOfSpec, 20, v3, randomPercent: 0);

        Assert.Equal(1030m, value);
        Assert.Equal(MeasurementResult.Fail, MeasurementClassifier.Classify(value, v3));
    }

    // R13: "OutOfSpec = outside spec" wins: if 1030 were inside spec, the value must still be a Fail.
    [Fact]
    public void R13_OutOfSpec_Step20_WhenTheSpecReachesPast1030_IsStillOutsideSpec()
    {
        var wide = Limits(900m, 950m, 1000m, 1050m, 1100m);

        var value = SimulatedMeasurement.For(SimulatedResult.OutOfSpec, 20, wide, randomPercent: 0);

        Assert.True(value > 1100m, $"{value}");
        Assert.Equal(MeasurementResult.Fail, MeasurementClassifier.Classify(value, wide));
    }

    // R13 + R3 boundaries: with USL exactly 1030, 1030 is inside spec (R3: outside [Lsl, Usl] fails),
    // so the simulator must give something else.
    [Fact]
    public void R13_OutOfSpec_Step20_WhenUslIsExactly1030_IsStillAFail()
    {
        var edge = Limits(970m, 990m, 1000m, 1010m, 1030m);

        var value = SimulatedMeasurement.For(SimulatedResult.OutOfSpec, 20, edge, randomPercent: 0);

        Assert.Equal(MeasurementResult.Fail, MeasurementClassifier.Classify(value, edge));
    }

    // R13 with v3 and the inactive v1: Normal is a Pass for every random number, Drift a Warning.
    [Theory]
    [InlineData(988, 994, 1000, 1006, 1012)]
    [InlineData(980, 990, 1000, 1010, 1020)]
    public void R13_NormalIsAPass_AndDriftAWarning_ForOtherAln1000Versions(
        decimal lsl, decimal lcl, decimal target, decimal ucl, decimal usl)
    {
        var limits = Limits(lsl, lcl, target, ucl, usl);

        for (var percent = -100; percent <= 100; percent++)
        {
            var normal = SimulatedMeasurement.For(SimulatedResult.Normal, 20, limits, percent);
            Assert.Equal(MeasurementResult.Pass, MeasurementClassifier.Classify(normal, limits));
        }

        var drift = SimulatedMeasurement.For(SimulatedResult.Drift, 20, limits, randomPercent: 0);
        Assert.Equal(MeasurementResult.Warning, MeasurementClassifier.Classify(drift, limits));
    }

    // R13: Drift when there is no room above the UCL goes below the LCL, still inside spec.
    [Fact]
    public void R13_Drift_WithUclEqualToUsl_GoesBelowTheLcl_InsideSpec()
    {
        var limits = Limits(1.90m, 1.94m, 2.00m, 2.10m, 2.10m);

        var value = SimulatedMeasurement.For(SimulatedResult.Drift, 30, limits, randomPercent: 0);

        Assert.InRange(value, 1.90m, 1.9399m);
        Assert.Equal(MeasurementResult.Warning, MeasurementClassifier.Classify(value, limits));
    }

    private static RecipeVersion Limits(decimal lsl, decimal lcl, decimal target, decimal ucl, decimal usl)
    {
        return new RecipeVersion
        {
            Parameters = "{}",
            MeasurementName = "Test",
            Unit = "nm",
            CreatedBy = "eng.tan",
            Lsl = lsl,
            Lcl = lcl,
            Target = target,
            Ucl = ucl,
            Usl = usl
        };
    }
}
