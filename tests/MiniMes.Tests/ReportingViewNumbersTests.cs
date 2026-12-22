using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using MiniMes.Web.Data;
using MiniMes.Web.Domain;
using MiniMes.Web.Services;
using DashboardPage = MiniMes.Web.Pages.Dashboard.IndexModel;
using ToolsPage = MiniMes.Web.Pages.Tools.IndexModel;

namespace MiniMes.Tests;

// PLAN.md section 8: the four views, read from a database built by the migrations. Every expected
// number below is worked out by hand from the seed (PLAN.md section 6) and the runs of the test.
// The Dashboard and Tools pages must show the same numbers as the views (Task 05: "the Tools page and
// ReportingService read from the views"). Task 08b moved the charts from the Lots page to the
// Dashboard, so these assertions moved with them.
[Collection(DatabaseCollection.Name)]
public class ReportingViewNumbersTests(MesTestDatabase database) : IAsyncLifetime
{
    private static readonly DateTime Day = new(2026, 5, 21, 0, 0, 0, DateTimeKind.Utc);

    private readonly LotServiceCalls _lots = new(database);

    public Task InitializeAsync()
    {
        return database.ResetAsync();
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    // ---- vw_WipByStep: step, status, lot count

    // Seed: L0005 waits at 10, L0003 waits at 30, L0004 runs at 40. Completed lots have no step.
    // Then L0005 fails at 10 on SPT-01 (189 < LSL 190): R5 holds it, and holds L0003 and L0004
    // for containment because both ran on SPT-01.
    [Fact]
    public async Task Section8_WipByStep_SeedThenFailWithContainment_HandCounted()
    {
        Assert.Equal(
            ["10 Bottom electrode Waiting 1", "30 Top electrode Waiting 1", "40 Freq. trimming InProcess 1"],
            await ReadWipViewAsync());
        await AssertPagesShowWipAsync([(10, 1, 0, 0), (20, 0, 0, 0), (30, 1, 0, 0), (40, 0, 1, 0), (50, 0, 0, 0)]);

        await _lots.RunStepAsync("L0005", 10, "SPT-01", 189m);

        Assert.Equal(
            ["10 Bottom electrode OnHold 1", "30 Top electrode OnHold 1", "40 Freq. trimming OnHold 1"],
            await ReadWipViewAsync());
        await AssertPagesShowWipAsync([(10, 0, 0, 1), (20, 0, 0, 0), (30, 0, 0, 1), (40, 0, 0, 1), (50, 0, 0, 0)]);
    }

    // ---- vw_YieldByTool: machine, step, runs, pass, warning, fail, yield %

    // Seed track-outs (all Pass): SPT-01 4, SPT-02 3, SPT-03 1, LTH-01 3, TRM-01 2, PRB-01 2.
    // Added: L0005 207 on SPT-01 (Warning: UCL 206, USL 210), L0005 1010 on SPT-03 (Warning: UCL
    // 1008, USL 1015), a new lot 189 on SPT-01 (Fail: LSL 190).
    // SPT-01: 6 runs, 4 pass, 1 warning, 1 fail, yield (4 + 1) / 6 = 83.3333 %.
    // SPT-03 is qualified for step 30 without runs: a row with zeros and no yield.
    [Fact]
    public async Task Section8_YieldByTool_HandCounted_AndPagesShowTheSame()
    {
        await _lots.RunStepAsync("L0005", 10, "SPT-01", 207m);
        await _lots.RunStepAsync("L0005", 20, "SPT-03", 1010m);
        var failed = await _lots.CreateLotAsync(25);
        await _lots.RunStepAsync(failed, 10, "SPT-01", 189m);
        await SaveGridAsync(new MachineStep("SPT-03", 30));

        string[] expected =
        [
            "LTH-01 30 3 3 0 0 100.0000",
            "PRB-01 50 2 2 0 0 100.0000",
            "SPT-01 10 6 4 1 1 83.3333",
            "SPT-02 20 3 3 0 0 100.0000",
            "SPT-03 20 2 1 1 0 100.0000",
            "SPT-03 30 0 0 0 0 null",
            "TRM-01 40 2 2 0 0 100.0000"
        ];

        await using var db = database.CreateContext();
        var view = (await db.YieldByTool.ToListAsync())
            .Select(y => $"{y.MachineCode} {y.StepSequence} {y.Runs} {y.Pass} {y.Warning} {y.Fail} {Text(y.YieldPercent)}")
            .Order();
        Assert.Equal(expected, view);

        var service = (await new ReportingService(db).GetYieldByMachineAsync()).Select(Describe).Order();
        var tools = NewToolsPage(db);
        await tools.OnGetAsync(null, null, null);
        var dashboard = NewDashboardPage(db);
        await dashboard.OnGetAsync();

        Assert.Equal(expected, service);
        Assert.Equal(expected, tools.Yields.Select(Describe).Order());
        Assert.Equal(expected, dashboard.Yields.Select(Describe).Order());
    }

    // A machine that ran a step keeps its runs in the view after it is unqualified for that step.
    [Fact]
    public async Task Section8_YieldByTool_UnqualifiedMachine_KeepsItsRuns()
    {
        List<MachineStep> withoutSpt03 =
        [
            new("SPT-01", 10), new("SPT-02", 20), new("LTH-01", 30), new("TRM-01", 40), new("PRB-01", 50)
        ];
        await using (var save = database.CreateContext())
        {
            await new MasterDataService(save).SaveQualificationsAsync(withoutSpt03, DispositionCalls.Engineer);
        }

        await using var db = database.CreateContext();
        var row = await db.YieldByTool.SingleAsync(y => y.MachineCode == "SPT-03");
        Assert.Equal((20, 1, 1, 100m), (row.StepSequence, row.Runs, row.Pass, row.YieldPercent));
    }

    // ---- vw_CycleTime: per lot and step, minutes between a TrackIn and its TrackOut

    // A history written with exact times (test code only, so the minutes can be worked out):
    //   step 10 SPT-01: in 06:00:00, out 06:18:30                         -> 18.5
    //   step 20 SPT-03: in 07:00, out 07:12 (Fail), hold, rework 07:30,
    //                   in 07:40:00, out 08:05:15                         -> 12 and 25.25 (R6 rework)
    //   step 30 LTH-01: in 09:00, hold 09:05 while running, release 09:20,
    //                   in 09:30, out 09:47                               -> only 17 (09:30 to 09:47)
    //   step 40 TRM-01: in 10:00, no track-out yet                        -> no row
    [Fact]
    public async Task Section8_CycleTime_HandCalculated_ReworkHoldAndOpenRun()
    {
        var lotNumber = await _lots.CreateLotAsync(25);
        await AddEventsAsync(lotNumber,
        [
            (LotEventType.TrackIn, At(6, 0, 0), 10, "SPT-01"),
            (LotEventType.TrackOut, At(6, 18, 30), 10, "SPT-01"),
            (LotEventType.TrackIn, At(7, 0, 0), 20, "SPT-03"),
            (LotEventType.TrackOut, At(7, 12, 0), 20, "SPT-03"),
            (LotEventType.Hold, At(7, 12, 0), 20, null),
            (LotEventType.Rework, At(7, 30, 0), 20, null),
            (LotEventType.TrackIn, At(7, 40, 0), 20, "SPT-03"),
            (LotEventType.TrackOut, At(8, 5, 15), 20, "SPT-03"),
            (LotEventType.TrackIn, At(9, 0, 0), 30, "LTH-01"),
            (LotEventType.Hold, At(9, 5, 0), 30, null),
            (LotEventType.Release, At(9, 20, 0), 30, null),
            (LotEventType.TrackIn, At(9, 30, 0), 30, "LTH-01"),
            (LotEventType.TrackOut, At(9, 47, 0), 30, "LTH-01"),
            (LotEventType.TrackIn, At(10, 0, 0), 40, "TRM-01")
        ]);

        await using var db = database.CreateContext();
        var rows = (await db.CycleTimes.Where(c => c.LotNumber == lotNumber).ToListAsync())
            .OrderBy(c => c.TrackInAt)
            .Select(c => $"{c.StepSequence} {c.MachineCode} {c.TrackInAt:HH:mm:ss}-{c.TrackOutAt:HH:mm:ss} {c.Minutes}");

        Assert.Equal(
        [
            "10 SPT-01 06:00:00-06:18:30 18.5000",
            "20 SPT-03 07:00:00-07:12:00 12.0000",
            "20 SPT-03 07:40:00-08:05:15 25.2500",
            "30 LTH-01 09:30:00-09:47:00 17.0000"
        ], rows);
    }

    // "Minutes between TrackIn and its TrackOut": the app saves DateTime.UtcNow, which has
    // fractions of a second. 11:00:00.750 to 11:10:01.250 is 10 minutes 0.5 seconds = 10.0083.
    [Fact]
    public async Task Section8_CycleTime_FractionsOfASecondCount()
    {
        var lotNumber = await _lots.CreateLotAsync(25);
        await AddEventsAsync(lotNumber,
        [
            (LotEventType.TrackIn, At(11, 0, 0).AddMilliseconds(750), 10, "SPT-01"),
            (LotEventType.TrackOut, At(11, 10, 1).AddMilliseconds(250), 10, "SPT-01")
        ]);

        await using var db = database.CreateContext();
        var row = await db.CycleTimes.SingleAsync(c => c.LotNumber == lotNumber);

        Assert.Equal(10.0083m, row.Minutes);
    }

    // ---- vw_SpcByTool: machine, step, runs, mean, sample std dev, LSL, USL, Cpk (Q23: per version)

    // SPT-03 at step 20 with ALN-1000 v2 (LSL 985, USL 1015). The seed has one run: 1001.
    //   1001, 1003, 1005: mean 1003, s = sqrt((4 + 0 + 4) / 2) = 2,
    //                     Cpk = min(1015 - 1003, 1003 - 985) / (3 * 2) = 12 / 6 = 2
    //   1001,  997,  993: mean 997,  s = sqrt((16 + 0 + 16) / 2) = 4,
    //                     Cpk = min(1015 - 997, 997 - 985) / (3 * 4) = 12 / 12 = 1
    [Theory]
    [InlineData(1003, 1005, 1003, 2, 2)]
    [InlineData(997, 993, 997, 4, 1)]
    public async Task Section8_SpcByTool_ThreeRuns_HandCalculated_AndToolsPageShowsTheSame(
        int second, int third, int mean, int standardDeviation, int cpk)
    {
        await _lots.RunStepAsync("L0005", 10, "SPT-01", 200m);
        await _lots.RunStepAsync("L0005", 20, "SPT-03", second);
        var lot = await _lots.CreateLotAsync(25);
        await _lots.RunStepAsync(lot, 10, "SPT-01", 200m);
        await _lots.RunStepAsync(lot, 20, "SPT-03", third);

        await using var db = database.CreateContext();
        var row = await db.SpcByTool.SingleAsync(s => s.MachineCode == "SPT-03" && s.StepSequence == 20);
        Assert.Equal(("ALN-1000", 2, 3), (row.RecipeName, row.RecipeVersion, row.Runs));
        Assert.Equal((985m, 1015m), (row.Lsl, row.Usl));
        Assert.Equal((decimal)mean, row.Mean);
        Assert.Equal((decimal)standardDeviation, row.StandardDeviation);
        Assert.Equal((decimal)cpk, row.Cpk);

        var page = NewToolsPage(db);
        await page.OnGetAsync("SPT-03", 20, 2);
        var summary = Assert.Single(page.Summaries);
        Assert.Equal(
            new SpcSummary("SPT-03", 20, "ALN-1000", 2, 3, mean, standardDeviation, 985m, 1015m, cpk),
            summary);
        Assert.NotNull(page.Chart);
        decimal[] expectedPoints = [1001m, second, third];
        Assert.Equal(expectedPoints.Order(), page.Chart.Points.Select(p => p.Measurement).Order());
    }

    // Q23: after v3 (988/994/1000/1006/1012) is active, SPT-03 at step 20 has one row per version,
    // each with its own limits. One run: no standard deviation and no Cpk. Two equal runs:
    // standard deviation 0 and still no Cpk (it would divide by 0).
    [Fact]
    public async Task Section8_SpcByTool_OneRowPerVersion_OneRunAndEqualRuns()
    {
        await using (var master = database.CreateContext())
        {
            await new MasterDataService(master).CreateVersionAsync(20, 988m, 994m, 1000m, 1006m, 1012m, DispositionCalls.Engineer);
        }

        await using (var master = database.CreateContext())
        {
            await new MasterDataService(master).ActivateVersionAsync(20, 3, DispositionCalls.Engineer);
        }

        await _lots.RunStepAsync("L0005", 10, "SPT-01", 200m);
        await _lots.RunStepAsync("L0005", 20, "SPT-03", 1000m);

        Assert.Equal(
            ["v2 runs 1 mean 1001 sd null lsl 985 usl 1015 cpk null", "v3 runs 1 mean 1000 sd null lsl 988 usl 1012 cpk null"],
            await ReadSpt03Step20Async());

        var lot = await _lots.CreateLotAsync(25);
        await _lots.RunStepAsync(lot, 10, "SPT-01", 200m);
        await _lots.RunStepAsync(lot, 20, "SPT-03", 1000m);

        Assert.Equal(
            ["v2 runs 1 mean 1001 sd null lsl 985 usl 1015 cpk null", "v3 runs 2 mean 1000 sd 0 lsl 988 usl 1012 cpk null"],
            await ReadSpt03Step20Async());

        // The Tools page: newest version first; the chart of v2 has the one seeded point.
        await using var db = database.CreateContext();
        var page = NewToolsPage(db);
        await page.OnGetAsync("SPT-03", 20, 2);
        Assert.Equal([3, 2], page.Summaries.Where(s => s.StepSequence == 20).Select(s => s.RecipeVersion));
        Assert.Equal((2, 1), (page.Chart?.Summary.RecipeVersion, page.Chart?.Points.Count));
        Assert.Equal((985m, 1015m), (page.Chart?.Version.Lsl, page.Chart?.Version.Usl));
    }

    private static DateTime At(int hour, int minute, int second)
    {
        return Day.AddHours(hour).AddMinutes(minute).AddSeconds(second);
    }

    private static string Text(decimal? value)
    {
        return value is decimal number ? number.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture) : "null";
    }

    private static string Describe(MachineYield y)
    {
        var percent = y.YieldPercent is decimal p ? Math.Round(p, 4) : (decimal?)null;
        return $"{y.MachineCode} {y.StepSequence} {y.Runs} {y.Pass} {y.Warning} {y.Fail} {Text(percent)}";
    }

    private static ToolsPage NewToolsPage(MesDbContext db)
    {
        return new ToolsPage(new ReportingService(db), new LotService(db, new RecordingGateway()), new CurrentUser(new HttpContextAccessor()));
    }

    private static DashboardPage NewDashboardPage(MesDbContext db)
    {
        return new DashboardPage(new ReportingService(db));
    }

    private async Task<List<string>> ReadWipViewAsync()
    {
        await using var db = database.CreateContext();
        return (await db.WipByStep.ToListAsync())
            .Select(w => $"{w.StepSequence} {w.StepName} {w.Status} {w.LotCount}")
            .Order()
            .ToList();
    }

    // The Dashboard chart and ReportingService: (step, waiting, in process, on hold) for every step.
    private async Task AssertPagesShowWipAsync(List<(int, int, int, int)> expected)
    {
        await using var db = database.CreateContext();
        var service = await new ReportingService(db).GetWipByStepAsync();
        var page = NewDashboardPage(db);
        await page.OnGetAsync();

        Assert.Equal(expected, service.Select(w => (w.StepSequence, w.Waiting, w.InProcess, w.OnHold)).ToList());
        Assert.Equal(expected, page.WipByStep.Select(w => (w.StepSequence, w.Waiting, w.InProcess, w.OnHold)).ToList());
    }

    private async Task<List<string>> ReadSpt03Step20Async()
    {
        await using var db = database.CreateContext();
        return (await db.SpcByTool.Where(s => s.MachineCode == "SPT-03" && s.StepSequence == 20).ToListAsync())
            .OrderBy(s => s.RecipeVersion)
            .Select(s => $"v{s.RecipeVersion} runs {s.Runs} mean {s.Mean:0.####} sd {(s.StandardDeviation is decimal d ? d.ToString("0.####") : "null")} "
                + $"lsl {s.Lsl:0.####} usl {s.Usl:0.####} cpk {(s.Cpk is decimal c ? c.ToString("0.####") : "null")}")
            .ToList();
    }

    private async Task SaveGridAsync(MachineStep extra)
    {
        List<MachineStep> grid =
        [
            new("SPT-01", 10), new("SPT-02", 20), new("SPT-03", 20), new("LTH-01", 30), new("TRM-01", 40), new("PRB-01", 50), extra
        ];
        await using var db = database.CreateContext();
        await new MasterDataService(db).SaveQualificationsAsync(grid, DispositionCalls.Engineer);
    }

    // Test code only: history rows with exact times, so the minutes can be worked out by hand.
    private async Task AddEventsAsync(string lotNumber, List<(LotEventType Type, DateTime At, int Step, string? Machine)> events)
    {
        await using var db = database.CreateContext();
        var lot = await db.Lots.SingleAsync(l => l.LotNumber == lotNumber);
        var steps = await db.RouteSteps.ToDictionaryAsync(s => s.Sequence, s => s.Id);
        var machines = await db.Equipment.ToDictionaryAsync(e => e.Code, e => e.Id);
        foreach (var e in events)
        {
            db.LotEvents.Add(new LotEvent
            {
                LotId = lot.Id,
                Type = e.Type,
                Timestamp = e.At,
                UserName = "op.lim",
                Source = EventSource.Web,
                RouteStepId = steps[e.Step],
                EquipmentId = e.Machine is null ? null : machines[e.Machine]
            });
        }

        await db.SaveChangesAsync();
    }
}
