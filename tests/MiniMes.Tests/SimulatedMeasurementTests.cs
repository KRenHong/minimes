using MiniMes.Web.Domain;
using MiniMes.Web.Equipment;

namespace MiniMes.Tests;

// R13: what the simulated machine measures for each next-result setting, for the limits of every
// seeded step. MeasurementClassifier is the same rule the track-out uses (R3).
public class SimulatedMeasurementTests
{
    // Step, LSL, LCL, target, UCL, USL: the seeded active versions (PLAN.md section 6).
    public static TheoryData<int, decimal, decimal, decimal, decimal, decimal> SeededSteps => new()
    {
        { 10, 190m, 194m, 200m, 206m, 210m },
        { 20, 985m, 992m, 1000m, 1008m, 1015m },
        { 30, 1.90m, 1.94m, 2.00m, 2.06m, 2.10m },
        { 40, 2595m, 2597m, 2600m, 2603m, 2605m },
        { 50, 90m, 93m, 97m, 100m, 100m }
    };

    [Theory]
    [MemberData(nameof(SeededSteps))]
    public void R13_Normal_StaysWithin60PercentOfTheControlBand_SoItIsAPass(
        int step, decimal lsl, decimal lcl, decimal target, decimal ucl, decimal usl)
    {
        var limits = Limits(lsl, lcl, target, ucl, usl);

        for (var percent = -100; percent <= 100; percent++)
        {
            var value = SimulatedMeasurement.For(SimulatedResult.Normal, step, limits, percent);

            var room = value >= target ? ucl - target : target - lcl;
            Assert.True(Math.Abs(value - target) <= room * 0.6m, $"{value} at {percent} %");
            Assert.Equal(MeasurementResult.Pass, MeasurementClassifier.Classify(value, limits));
            Assert.Equal(value, Math.Round(value, 4));
        }
    }

    [Theory]
    [MemberData(nameof(SeededSteps))]
    public void R13_Drift_IsJustOutsideAControlLimit_SoItIsAWarning(
        int step, decimal lsl, decimal lcl, decimal target, decimal ucl, decimal usl)
    {
        var limits = Limits(lsl, lcl, target, ucl, usl);

        var value = SimulatedMeasurement.For(SimulatedResult.Drift, step, limits, randomPercent: 0);

        Assert.Equal(MeasurementResult.Warning, MeasurementClassifier.Classify(value, limits));
    }

    [Theory]
    [MemberData(nameof(SeededSteps))]
    public void R13_OutOfSpec_IsOutsideSpec_SoItIsAFail(
        int step, decimal lsl, decimal lcl, decimal target, decimal ucl, decimal usl)
    {
        var limits = Limits(lsl, lcl, target, ucl, usl);

        var value = SimulatedMeasurement.For(SimulatedResult.OutOfSpec, step, limits, randomPercent: 0);

        Assert.Equal(MeasurementResult.Fail, MeasurementClassifier.Classify(value, limits));
        Assert.True(value > usl);
    }

    [Fact]
    public void R13_ValuesForStep20_AreTheOnesTheDemoShows()
    {
        var v2 = Limits(985m, 992m, 1000m, 1008m, 1015m);

        Assert.Equal(1030m, SimulatedMeasurement.For(SimulatedResult.OutOfSpec, 20, v2, 0));
        Assert.Equal(1009.75m, SimulatedMeasurement.For(SimulatedResult.Drift, 20, v2, 0));
        Assert.Equal(1004.8m, SimulatedMeasurement.For(SimulatedResult.Normal, 20, v2, 100));
        Assert.Equal(995.2m, SimulatedMeasurement.For(SimulatedResult.Normal, 20, v2, -100));
        Assert.Equal(1000m, SimulatedMeasurement.For(SimulatedResult.Normal, 20, v2, 0));

        // Other steps go just above their USL: 5 % of the spec width.
        Assert.Equal(211m, SimulatedMeasurement.For(SimulatedResult.OutOfSpec, 10, Limits(190m, 194m, 200m, 206m, 210m), 0));
    }

    // R13: a seeded Random gives the same numbers every time, so tests are repeatable.
    [Fact]
    public void R13_SimulatorState_GivesTheSameRandomNumbersEveryTime()
    {
        var first = new SimulatorState();
        var second = new SimulatorState();

        var firstNumbers = Enumerable.Range(0, 20).Select(_ => first.NextRandomPercent()).ToList();
        var secondNumbers = Enumerable.Range(0, 20).Select(_ => second.NextRandomPercent()).ToList();

        Assert.Equal(firstNumbers, secondNumbers);
        Assert.All(firstNumbers, n => Assert.InRange(n, -100, 100));
    }

    // R13: after one run the setting goes back to Normal.
    [Fact]
    public void R13_NextResult_IsUsedForOneRunOnly()
    {
        var state = new SimulatorState();
        Assert.Equal(SimulatedResult.Normal, state.GetNextResult("SPT-02"));

        state.SetNextResult("SPT-02", SimulatedResult.OutOfSpec);

        Assert.Equal(SimulatedResult.OutOfSpec, state.GetNextResult("SPT-02"));
        Assert.Equal(SimulatedResult.OutOfSpec, state.TakeNextResult("SPT-02"));
        Assert.Equal(SimulatedResult.Normal, state.GetNextResult("SPT-02"));
        Assert.Equal(SimulatedResult.Normal, state.TakeNextResult("SPT-02"));
    }

    [Fact]
    public void R13_PendingRuns_AreTakenOnceWhenTheyAreDue()
    {
        var state = new SimulatorState();
        var now = new DateTime(2026, 5, 20, 8, 0, 0, DateTimeKind.Utc);
        state.AddPendingRun(new PendingRun("SPT-02", 6, "L0006", 1030m, now.AddSeconds(5)));

        Assert.Empty(state.TakeDueRuns(now));
        Assert.Single(state.GetPendingRuns());

        var due = Assert.Single(state.TakeDueRuns(now.AddSeconds(5)));
        Assert.Equal("L0006", due.LotNumber);
        Assert.Empty(state.TakeDueRuns(now.AddSeconds(6)));
        Assert.Empty(state.GetPendingRuns());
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
