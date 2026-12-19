using Microsoft.EntityFrameworkCore;
using MiniMes.Web.Domain;
using MiniMes.Web.Services;

namespace MiniMes.Tests;

// The SQL views of PLAN.md section 8, read from a database that was built by the migrations.
[Collection(DatabaseCollection.Name)]
public class ReportingViewsTests(MesTestDatabase database) : IAsyncLifetime
{
    private readonly LotServiceCalls _lots = new(database);
    private readonly DispositionCalls _decisions = new(database);

    public Task InitializeAsync()
    {
        return database.ResetAsync();
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    // vw_SpcByTool against SpcStatistics, for every group: several runs, one run, two equal runs
    // (standard deviation 0, no Cpk), small values in micrometres, and two versions of one recipe.
    [Fact]
    public async Task SpcView_MatchesTheCSharpFormulas_ForEveryGroup()
    {
        await _lots.RunStepAsync("L0005", 10, "SPT-01", 207.1234m);
        await _lots.RunStepAsync("L0005", 20, "SPT-03", 1001m);
        await _lots.RunStepAsync("L0005", 30, "LTH-01", 1.9999m);
        var lot = await _lots.CreateLotAsync(25);
        await _lots.RunStepAsync(lot, 10, "SPT-01", 193.0001m);
        await ActivateAlnVersionAsync(1);
        await _lots.RunStepAsync(lot, 20, "SPT-02", 1013.5m);

        await using var db = database.CreateContext();
        var rows = await db.SpcByTool.ToListAsync();
        var runs = await db.LotEvents
            .Where(e => e.Type == LotEventType.TrackOut)
            .Select(e => new { e.Equipment!.Code, e.RouteStep!.Sequence, e.RecipeVersion, Measurement = e.Measurement!.Value, Lsl = e.LslAtTime!.Value, Usl = e.UslAtTime!.Value })
            .ToListAsync();
        var groups = runs.GroupBy(r => (r.Code, r.Sequence, r.RecipeVersion)).ToList();

        Assert.Equal(groups.Count, rows.Count);
        Assert.Contains(rows, r => r.Runs == 1);
        Assert.Contains(rows, r => r.StandardDeviation == 0m);
        Assert.Contains(rows, r => r.MachineCode == "SPT-02" && r.RecipeVersion == 1);
        foreach (var group in groups)
        {
            var row = rows.Single(r => (r.MachineCode, r.StepSequence, r.RecipeVersion) == group.Key);
            var measurements = group.Select(r => r.Measurement).ToList();
            var mean = SpcStatistics.Mean(measurements);
            var standardDeviation = SpcStatistics.SampleStandardDeviation(measurements);
            var cpk = SpcStatistics.Cpk(mean, standardDeviation, group.First().Lsl, group.First().Usl);

            Assert.Equal(measurements.Count, row.Runs);
            Assert.Equal((group.First().Lsl, group.First().Usl), (row.Lsl, row.Usl));
            Assert.Equal(Math.Round(mean, 6), Math.Round(row.Mean, 6));
            Assert.Equal(Round(standardDeviation, 6), Round(row.StandardDeviation, 6));
            Assert.Equal(Round(cpk, 4), Round(row.Cpk, 4));
        }
    }

    // The view's own yield column says the same as MachineYield, which the pages use.
    [Fact]
    public async Task YieldView_PercentMatchesMachineYield()
    {
        await _lots.RunStepAsync("L0005", 10, "SPT-01", 207m);
        await _lots.RunStepAsync("L0005", 20, "SPT-02", 1030m);

        await using var db = database.CreateContext();
        var rows = await db.YieldByTool.ToListAsync();
        var yields = await new ReportingService(db).GetYieldByMachineAsync();

        Assert.Equal(yields.Count, rows.Count);
        foreach (var row in rows)
        {
            var machineYield = yields.Single(y => y.MachineCode == row.MachineCode && y.StepSequence == row.StepSequence);
            Assert.Equal(Round(machineYield.YieldPercent, 4), row.YieldPercent);
        }

        Assert.Equal(75m, rows.Single(r => r.MachineCode == "SPT-02").YieldPercent);
    }

    // The seed: each run takes 18 minutes. L0004 is still running at step 40, so that run has no row.
    [Fact]
    public async Task CycleTimeView_SeededRuns_Take18Minutes_AndARunningLotHasNoRow()
    {
        await using var db = database.CreateContext();

        var rows = await db.CycleTimes.ToListAsync();

        Assert.Equal(5 + 5 + 2 + 3, rows.Count);
        Assert.All(rows, r => Assert.Equal(18m, r.Minutes));
        Assert.Equal([10, 20, 30], rows.Where(r => r.LotNumber == "L0004").Select(r => r.StepSequence).Order());
        Assert.Equal(["SPT-01", "SPT-02", "LTH-01", "TRM-01", "PRB-01"],
            rows.Where(r => r.LotNumber == "L0001").OrderBy(r => r.StepSequence).Select(r => r.MachineCode));
    }

    // R6: a reworked step has two runs, each paired with its own TrackOut.
    [Fact]
    public async Task CycleTimeView_ReworkedStep_HasOneRowPerRun()
    {
        await _lots.RunStepAsync("L0005", 10, "SPT-01", 200m);
        await _lots.RunStepAsync("L0005", 20, "SPT-03", 1030m);
        await _decisions.DecideAsync("L0005", DispositionAction.Rework, "Strip and deposit again");
        await _decisions.ClearAsync("SPT-03", "Target replaced");
        await _lots.RunStepAsync("L0005", 20, "SPT-03", 1000m);

        await using var db = database.CreateContext();
        var step20 = await db.CycleTimes.Where(r => r.LotNumber == "L0005" && r.StepSequence == 20).OrderBy(r => r.TrackInEventId).ToListAsync();
        var events = await db.LotEvents.Where(e => e.Lot.LotNumber == "L0005" && e.RouteStep!.Sequence == 20
            && (e.Type == LotEventType.TrackIn || e.Type == LotEventType.TrackOut)).OrderBy(e => e.Id).ToListAsync();

        Assert.Equal([LotEventType.TrackIn, LotEventType.TrackOut, LotEventType.TrackIn, LotEventType.TrackOut], events.Select(e => e.Type));
        Assert.Equal([events[0].Id, events[2].Id], step20.Select(r => r.TrackInEventId));
        Assert.Equal([events[1].Timestamp, events[3].Timestamp], step20.Select(r => r.TrackOutAt));
    }

    // R5: L0004 is held for containment while it runs at step 40. Its first TrackIn has no TrackOut,
    // so it must not pair with the TrackOut of the run after the release.
    [Fact]
    public async Task CycleTimeView_LotHeldWhileRunning_PairsOnlyTheRunAfterTheRelease()
    {
        var failed = await _lots.CreateLotAsync(25);
        await _lots.RunStepAsync(failed, 10, "SPT-01", 230m);
        Assert.Equal(LotStatus.OnHold, (await _lots.LoadLotAsync("L0004")).Status);
        await _decisions.DecideAsync("L0004", DispositionAction.Release, "Checked, it is fine");
        await _lots.RunStepAsync("L0004", 40, "TRM-01", 2600m);

        await using var db = database.CreateContext();
        var trackIns = await db.LotEvents
            .Where(e => e.Lot.LotNumber == "L0004" && e.Type == LotEventType.TrackIn && e.RouteStep!.Sequence == 40)
            .OrderBy(e => e.Id)
            .ToListAsync();
        var step40 = Assert.Single(await db.CycleTimes.Where(r => r.LotNumber == "L0004" && r.StepSequence == 40).ToListAsync());

        Assert.Equal(2, trackIns.Count);
        Assert.Equal((trackIns[1].Id, trackIns[1].Timestamp), (step40.TrackInEventId, step40.TrackInAt));
        Assert.InRange(step40.Minutes, 0m, 1m);
    }

    private static decimal? Round(decimal? value, int decimals)
    {
        return value is decimal number ? Math.Round(number, decimals) : null;
    }

    private async Task ActivateAlnVersionAsync(int version)
    {
        await using var db = database.CreateContext();
        await new MasterDataService(db).ActivateVersionAsync(20, version, DispositionCalls.Engineer);
    }
}
