using Microsoft.EntityFrameworkCore;
using MiniMes.Web.Domain;
using MiniMes.Web.Services;

namespace MiniMes.Tests;

// More numbers behind the charts. Every expected value was worked out by hand from the seed data in
// PLAN.md section 6, and the calculation is in the comment.
[Collection(DatabaseCollection.Name)]
public class ReportingNumbersTests(MesTestDatabase database) : IAsyncLifetime
{
    private readonly LotServiceCalls _lots = new(database);
    private readonly DispositionCalls _calls = new(database);

    public Task InitializeAsync()
    {
        return database.ResetAsync();
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    // Runs 200.5, 199.1, 201.2 and 198.7, spec 190 to 210. Mean 799.5 / 4 = 199.875.
    // Squares: 0.390625 + 0.600625 + 1.755625 + 1.380625 = 4.1275. / 3 = 1.375833, root 1.172959.
    // Cpk: the lower limit is nearer: 9.875 / 3.518878 = 2.8063.
    [Fact]
    public async Task Spc_FourSeededRuns_MatchTheHandCalculation()
    {
        var summary = Assert.Single(await ReadAsync(r => r.GetSpcSummariesAsync("SPT-01")));

        Assert.Equal(4, summary.Runs);
        Assert.Equal(199.875m, summary.Mean);
        Assert.Equal(1.172959m, Math.Round(summary.StandardDeviation!.Value, 6));
        Assert.Equal(2.8063m, Math.Round(summary.Cpk!.Value, 4));
    }

    // Small values need exact decimals. Runs 2.01, 1.99 and 2.02, spec 1.90 to 2.10.
    // Mean 6.02 / 3 = 2.006667. Squares 0.000466667 / 2 = 0.000233333, root 0.015275.
    // Cpk: the upper limit is nearer: 0.093333 / 0.045826 = 2.0367.
    [Fact]
    public async Task Spc_SmallMeasurements_MatchTheHandCalculation()
    {
        var summary = Assert.Single(await ReadAsync(r => r.GetSpcSummariesAsync("LTH-01")));

        Assert.Equal((3, 1.90m, 2.10m), (summary.Runs, summary.Lsl, summary.Usl));
        Assert.Equal(2.006667m, Math.Round(summary.Mean, 6));
        Assert.Equal(0.015275m, Math.Round(summary.StandardDeviation!.Value, 6));
        Assert.Equal(2.0367m, Math.Round(summary.Cpk!.Value, 4));
    }

    // SPT-03 has one seeded run: 1001. The second run decides the numbers, spec 985 to 1015.
    // 1007: mean 1004, squares 9 + 9 = 18, / 1, root 4.242641. Cpk 11 / 12.727922 = 0.8642.
    // 1049: mean 1025, squares 576 + 576 = 1152, root 33.941125. Cpk -10 / 101.823376 = -0.0982.
    [Theory]
    [InlineData(1007, 1004, 4.242641, 0.8642)]
    [InlineData(1049, 1025, 33.941125, -0.0982)]
    public async Task Spc_TwoRuns_HaveACpk_AndItIsNegativeWhenTheMeanIsOutsideSpec(
        int secondRun, int mean, decimal standardDeviation, decimal cpk)
    {
        await _lots.RunStepAsync("L0005", 10, "SPT-01", 200m);
        await _lots.RunStepAsync("L0005", 20, "SPT-03", secondRun);

        var summary = Assert.Single(await ReadAsync(r => r.GetSpcSummariesAsync("SPT-03")));

        Assert.Equal(2, summary.Runs);
        Assert.Equal((decimal)mean, summary.Mean);
        Assert.Equal(standardDeviation, Math.Round(summary.StandardDeviation!.Value, 6));
        Assert.Equal(cpk, Math.Round(summary.Cpk!.Value, 4));
    }

    // The formula would divide by zero. "No Cpk" must not become an error on the page.
    [Fact]
    public async Task Spc_TwoEqualRuns_HaveStandardDeviationZeroAndNoCpk()
    {
        await _lots.RunStepAsync("L0005", 10, "SPT-01", 200m);
        await _lots.RunStepAsync("L0005", 20, "SPT-03", 1001m);

        var summary = Assert.Single(await ReadAsync(r => r.GetSpcSummariesAsync("SPT-03")));

        Assert.Equal((2, 1001m, 0m), (summary.Runs, summary.Mean, summary.StandardDeviation));
        Assert.Null(summary.Cpk);
    }

    // Q23: per machine, step and version. Nanometres and micrometres are never in one mean.
    [Fact]
    public async Task Spc_MachineThatRanTwoSteps_HasOneSummaryPerStep()
    {
        await QualifyAsync("SPT-03", 30);
        await _lots.RunStepAsync("L0003", 30, "SPT-03", 2.05m);

        var summaries = await ReadAsync(r => r.GetSpcSummariesAsync("SPT-03"));

        Assert.Equal([(20, 1, 1001m), (30, 1, 2.05m)], summaries.Select(s => (s.StepSequence, s.Runs, s.Mean)));
        var chart = await ReadAsync(r => r.GetControlChartAsync(summaries[1]));
        Assert.Equal("L0003", Assert.Single(chart.Points).LotNumber);
    }

    [Fact]
    public async Task Spc_UnknownMachine_IsEmpty()
    {
        Assert.Empty(await ReadAsync(r => r.GetSpcSummariesAsync("SPT-99")));
    }

    // 2 good runs of 3 is 66.67 %, not 66 and not 0.
    [Theory]
    [InlineData(1, 1, 1, 66.67)]
    [InlineData(0, 0, 2, 0)]
    [InlineData(3, 0, 0, 100)]
    public void Yield_IsTheShareOfRunsInsideSpec(int pass, int warning, int fail, decimal expected)
    {
        var row = new MachineYield("SPT-02", 20, "Piezo AlN", pass + warning + fail, pass, warning, fail);

        Assert.Equal(expected, Math.Round(row.YieldPercent!.Value, 2));
    }

    // L0001 and L0002 are Completed, L0003 is held at 30, L0004 runs at 40, L0005 is scrapped, and a
    // new lot waits at 10. A scrapped lot is in none of the numbers.
    [Fact]
    public async Task KpisAndWip_OneLotPerStatus_CountEachLotOnce()
    {
        await _calls.HoldAsync("L0003", HoldKind.Manual, 30);
        await _calls.HoldAsync("L0005", HoldKind.Fail, 20);
        await _calls.DecideAsync("L0005", DispositionAction.Scrap, "Film is peeling");
        await _lots.CreateLotAsync(25);

        var kpis = await ReadAsync(r => r.GetKpiCountsAsync());
        var steps = await ReadAsync(r => r.GetWipByStepAsync());

        Assert.Equal(new KpiCounts(Wip: 2, OnHold: 1, Completed: 2, MachinesToCheck: 0), kpis);
        Assert.Equal(
            [(10, 1, 0, 0), (20, 0, 0, 0), (30, 0, 0, 1), (40, 0, 1, 0), (50, 0, 0, 0)],
            steps.Select(s => (s.StepSequence, s.Waiting, s.InProcess, s.OnHold)));
        Assert.Equal(kpis.Wip + kpis.OnHold, steps.Sum(s => s.Total));
    }

    // The day starts at local midnight. In Singapore (UTC+8) that is 16:00 UTC of the day before, so
    // counting by the UTC date, or showing the UTC hour, would give other numbers.
    [Fact]
    public async Task TrackOutsPerHour_AroundLocalMidnight_CountsOnlyTheLocalDay()
    {
        var day = MesTestDatabase.SeedDate.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Local);
        await AddEventAsync(LotEventType.TrackOut, day.AddTicks(-1));
        await AddEventAsync(LotEventType.TrackOut, day);
        await AddEventAsync(LotEventType.TrackOut, day.AddMinutes(59));
        await AddEventAsync(LotEventType.TrackIn, day.AddHours(1));
        await AddEventAsync(LotEventType.Hold, day.AddHours(1));
        await AddEventAsync(LotEventType.TrackOut, day.AddHours(7.5));
        await AddEventAsync(LotEventType.TrackOut, day.AddDays(1).AddTicks(-1));
        await AddEventAsync(LotEventType.TrackOut, day.AddDays(1));

        var hours = await ReadAsync(r => r.GetTrackOutsPerHourAsync(day.AddHours(23.75)));

        Assert.Equal(Enumerable.Range(0, 24), hours.Select(h => h.Hour));
        Assert.Equal([new HourCount(0, 2), new HourCount(7, 1), new HourCount(23, 1)], hours.Where(h => h.Count > 0));
    }

    // R5: L0001 and L0002 both completed, but only L0002 ran on SPT-03. L0003 and L0004 are active, so
    // they are never in a review list.
    [Fact]
    public async Task R5_LotsToReview_AreTheCompletedLotsOfExactlyThatMachine()
    {
        await _lots.RunStepAsync("L0005", 10, "SPT-01", 200m);
        await _lots.RunStepAsync("L0005", 20, "SPT-03", 1030m);
        var other = await _lots.CreateLotAsync(25);
        await _lots.RunStepAsync(other, 10, "SPT-01", 230m);

        var blocked = await ReadAsync(r => r.GetBlockedMachinesAsync());

        Assert.Equal(["SPT-01", "SPT-03"], blocked.Select(b => b.Code));
        Assert.Equal(["L0001", "L0002"], blocked[0].LotsToReview);
        Assert.Equal(["L0002"], blocked[1].LotsToReview);
    }

    // R5: the reason of the newest block, not of one that was already cleared.
    [Fact]
    public async Task R5_MachineBlockedTwice_ShowsTheNewestReason()
    {
        await _lots.RunStepAsync("L0005", 10, "SPT-01", 200m);
        await _lots.RunStepAsync("L0005", 20, "SPT-02", 1030m);
        await _calls.DecideAsync("L0005", DispositionAction.Rework, "Strip and deposit again");
        await _calls.ClearAsync("SPT-02", "Target replaced");
        await _lots.RunStepAsync("L0005", 20, "SPT-02", 970m);

        var blocked = Assert.Single(await ReadAsync(r => r.GetBlockedMachinesAsync()));

        Assert.Equal("L0005: AlN thickness 970 nm is outside spec 985–1015 nm on SPT-02.", blocked.Reason);
    }

    // R4: a Pass and a Fail are not warnings. The limits shown are those of the run: with the v1
    // limits that are active later, 1010 would not be a warning at all.
    [Fact]
    public async Task R4_Warnings_KeepTheLimitsOfTheRun_AndLeaveOutPassAndFail()
    {
        await _lots.RunStepAsync("L0005", 10, "SPT-01", 200m);
        await _lots.RunStepAsync("L0005", 20, "SPT-03", 1010m);
        Assert.Equal(LotStatus.Waiting, (await _lots.LoadLotAsync("L0005")).Status);

        // This failure also holds L0005 for containment, because L0005 ran on SPT-01 too (R5).
        var failed = await _lots.CreateLotAsync(25);
        await _lots.RunStepAsync(failed, 10, "SPT-01", 230m);
        await ActivateAlnVersion1Async();

        var warning = Assert.Single(await ReadAsync(r => r.GetLatestWarningsAsync(5)));

        Assert.Equal((1010m, 992m, 1008m), (warning.Measurement, warning.Lcl, warning.Ucl));
    }

    private async Task<T> ReadAsync<T>(Func<ReportingService, Task<T>> read)
    {
        await using var db = database.CreateContext();
        return await read(new ReportingService(db));
    }

    private async Task AddEventAsync(LotEventType type, DateTime localTime)
    {
        await using var db = database.CreateContext();
        db.LotEvents.Add(new LotEvent
        {
            Lot = await db.Lots.SingleAsync(l => l.LotNumber == "L0005"),
            Type = type,
            Timestamp = localTime.ToUniversalTime(),
            UserName = "op.lim",
            Source = EventSource.Web
        });
        await db.SaveChangesAsync();
    }

    private async Task QualifyAsync(string machineCode, int stepSequence)
    {
        await using var db = database.CreateContext();
        db.EquipmentQualifications.Add(new EquipmentQualification
        {
            Equipment = await db.Equipment.SingleAsync(e => e.Code == machineCode),
            RouteStep = await db.RouteSteps.SingleAsync(s => s.Sequence == stepSequence)
        });
        await db.SaveChangesAsync();
    }

    // Two saves, because the database allows only one active version at any moment (R15).
    private async Task ActivateAlnVersion1Async()
    {
        await using var db = database.CreateContext();
        var recipe = await db.Recipes.Include(r => r.Versions).SingleAsync(r => r.Name == "ALN-1000");
        recipe.DeactivateActiveVersion();
        await db.SaveChangesAsync();
        recipe.Activate(recipe.Versions.Single(v => v.Version == 1));
        await db.SaveChangesAsync();
    }
}
