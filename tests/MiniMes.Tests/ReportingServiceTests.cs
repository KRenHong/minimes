using Microsoft.EntityFrameworkCore;
using MiniMes.Web.Domain;
using MiniMes.Web.Services;

namespace MiniMes.Tests;

// The numbers behind the charts. The expected values are counted by hand from PLAN.md section 6.
[Collection(DatabaseCollection.Name)]
public class ReportingServiceTests(MesTestDatabase database) : IAsyncLifetime
{
    private readonly LotServiceCalls _calls = new(database);

    public Task InitializeAsync()
    {
        return database.ResetAsync();
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Kpis_CountLotsAndBlockedMachines()
    {
        Assert.Equal(new KpiCounts(Wip: 3, OnHold: 0, Completed: 2, MachinesToCheck: 0),
            await ReadAsync(r => r.GetKpiCountsAsync()));

        await FailL0005OnSpt02Async();

        Assert.Equal(new KpiCounts(Wip: 0, OnHold: 3, Completed: 2, MachinesToCheck: 1),
            await ReadAsync(r => r.GetKpiCountsAsync()));
    }

    [Fact]
    public async Task WipByStep_HasEveryStepInOrder()
    {
        var steps = await ReadAsync(r => r.GetWipByStepAsync());

        Assert.Equal(
        [
            new WipCount(10, "Bottom electrode", Waiting: 1, InProcess: 0, OnHold: 0),
            new WipCount(20, "Piezo AlN", 0, 0, 0),
            new WipCount(30, "Top electrode", Waiting: 1, InProcess: 0, OnHold: 0),
            new WipCount(40, "Freq. trimming", Waiting: 0, InProcess: 1, OnHold: 0),
            new WipCount(50, "Probe test", 0, 0, 0)
        ], steps);
    }

    // R4: a Warning counts as inside spec.
    [Fact]
    public async Task YieldByMachine_CountsResults()
    {
        await _calls.RunStepAsync("L0005", 10, "SPT-01", 207m);
        await _calls.RunStepAsync("L0005", 20, "SPT-02", 1030m);

        var yields = await ReadAsync(r => r.GetYieldByMachineAsync());

        Assert.Equal(["SPT-01", "SPT-02", "SPT-03", "LTH-01", "TRM-01", "PRB-01"], yields.Select(y => y.MachineCode));

        var spt01 = yields[0];
        Assert.Equal(new MachineYield("SPT-01", 10, "Bottom electrode", Runs: 5, Pass: 4, Warning: 1, Fail: 0), spt01);
        Assert.Equal(100m, spt01.YieldPercent);

        var spt02 = yields[1];
        Assert.Equal(new MachineYield("SPT-02", 20, "Piezo AlN", Runs: 4, Pass: 3, Warning: 0, Fail: 1), spt02);
        Assert.Equal(75m, spt02.YieldPercent);
    }

    [Fact]
    public async Task YieldByMachine_QualifiedMachineWithoutRuns_IsListedWithZeros()
    {
        await using (var db = database.CreateContext())
        {
            var step = await db.RouteSteps.SingleAsync(s => s.Sequence == 30);
            var machine = await db.Equipment.SingleAsync(e => e.Code == "SPT-03");
            db.EquipmentQualifications.Add(new EquipmentQualification { EquipmentId = machine.Id, RouteStepId = step.Id });
            await db.SaveChangesAsync();
        }

        var yields = await ReadAsync(r => r.GetYieldByMachineAsync());

        var unused = yields.Single(y => y.MachineCode == "SPT-03" && y.StepSequence == 30);
        Assert.Equal(0, unused.Runs);
        Assert.Null(unused.YieldPercent);
        Assert.Equal(1, yields.Single(y => y.MachineCode == "SPT-03" && y.StepSequence == 20).Runs);
    }

    // The seed has its track-outs at local times 06:22 to 08:14.
    [Fact]
    public async Task TrackOutsPerHour_UsesLocalHoursUpToNow()
    {
        var now = MesTestDatabase.SeedDate.ToDateTime(new TimeOnly(10, 15));

        var hours = await ReadAsync(r => r.GetTrackOutsPerHourAsync(now));

        Assert.Equal(
            [new HourCount(6, 3), new HourCount(7, 9), new HourCount(8, 3), new HourCount(9, 0), new HourCount(10, 0)],
            hours);
        Assert.Empty(await ReadAsync(r => r.GetTrackOutsPerHourAsync(now.AddDays(1))));
    }

    // L0004 started before L0003, so the order is by time and not by lot number.
    [Fact]
    public async Task ControlChart_HasStatisticsAndPointsInTimeOrder()
    {
        var summary = Assert.Single(await ReadAsync(r => r.GetSpcSummariesAsync("SPT-02")));
        var chart = await ReadAsync(r => r.GetControlChartAsync(summary));

        Assert.Equal((20, "ALN-1000", 2, 3), (summary.StepSequence, summary.RecipeName, summary.RecipeVersion, summary.Runs));
        Assert.Equal((985m, 1015m), (summary.Lsl, summary.Usl));
        Assert.Equal(1005m, summary.Mean);
        Assert.Equal(1m, summary.StandardDeviation);
        Assert.Equal(3.3333m, Math.Round(summary.Cpk!.Value, 4));

        Assert.Equal(["L0001", "L0004", "L0003"], chart.Points.Select(p => p.LotNumber));
        Assert.Equal([1004m, 1005m, 1006m], chart.Points.Select(p => p.Measurement));
        Assert.Equal((992m, 1008m, "nm"), (chart.Version.Lcl, chart.Version.Ucl, chart.Version.Unit));
    }

    [Fact]
    public async Task Spc_OneRun_HasNoStandardDeviationAndNoCpk()
    {
        var summary = Assert.Single(await ReadAsync(r => r.GetSpcSummariesAsync("SPT-03")));

        Assert.Equal((1, 1001m), (summary.Runs, summary.Mean));
        Assert.Null(summary.StandardDeviation);
        Assert.Null(summary.Cpk);
    }

    // R15: two versions have different limits, so their runs are never mixed.
    [Fact]
    public async Task Spc_EachRecipeVersion_HasItsOwnSummaryAndChart()
    {
        await _calls.RunStepAsync("L0005", 10, "SPT-01", 200m);
        await ActivateAlnVersion1Async();
        await _calls.RunStepAsync("L0005", 20, "SPT-02", 1018m);

        var summaries = await ReadAsync(r => r.GetSpcSummariesAsync("SPT-02"));

        Assert.Equal([(2, 3), (1, 1)], summaries.Select(s => (s.RecipeVersion, s.Runs)));
        Assert.Equal(1005m, summaries[0].Mean);
        Assert.Equal((980m, 1020m), (summaries[1].Lsl, summaries[1].Usl));

        var chart = await ReadAsync(r => r.GetControlChartAsync(summaries[1]));
        Assert.Equal("L0005", Assert.Single(chart.Points).LotNumber);
        Assert.Equal(1010m, chart.Version.Ucl);
    }

    // R5: L0001 is the one completed lot that ran on SPT-02.
    [Fact]
    public async Task R5_BlockedMachine_ShowsTheReasonAndTheCompletedLots_UntilItIsCleared()
    {
        Assert.Empty(await ReadAsync(r => r.GetBlockedMachinesAsync()));
        await FailL0005OnSpt02Async();

        var blocked = Assert.Single(await ReadAsync(r => r.GetBlockedMachinesAsync()));

        Assert.Equal("SPT-02", blocked.Code);
        Assert.Equal("L0005: AlN thickness 1030 nm is outside spec 985–1015 nm on SPT-02.", blocked.Reason);
        Assert.Equal(["L0001"], blocked.LotsToReview);

        await using (var db = database.CreateContext())
        {
            var engineer = new Actor("eng.tan", UserRole.Engineer, EventSource.Web);
            await new LotService(db, new RecordingGateway()).ClearMachineAsync("SPT-02", "Target replaced", engineer);
        }

        Assert.Empty(await ReadAsync(r => r.GetBlockedMachinesAsync()));
    }

    [Fact]
    public async Task R4_Warnings_AreListedNewestFirst()
    {
        await _calls.RunStepAsync("L0005", 10, "SPT-01", 207m);
        await _calls.RunStepAsync("L0005", 20, "SPT-03", 1010m);

        var warnings = await ReadAsync(r => r.GetLatestWarningsAsync(5));

        Assert.Equal([1010m, 207m], warnings.Select(w => w.Measurement));
        var newest = warnings[0];
        Assert.Equal(("SPT-03", "L0005", "AlN thickness", "nm"), (newest.MachineCode, newest.LotNumber, newest.MeasurementName, newest.Unit));
        Assert.Equal((992m, 1008m), (newest.Lcl, newest.Ucl));
        Assert.Single(await ReadAsync(r => r.GetLatestWarningsAsync(1)));
    }

    private async Task<T> ReadAsync<T>(Func<ReportingService, Task<T>> read)
    {
        await using var db = database.CreateContext();
        return await read(new ReportingService(db));
    }

    private async Task FailL0005OnSpt02Async()
    {
        await _calls.RunStepAsync("L0005", 10, "SPT-01", 200m);
        await _calls.RunStepAsync("L0005", 20, "SPT-02", 1030m);
    }

    // Two saves, because the database allows only one active version at any moment.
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
