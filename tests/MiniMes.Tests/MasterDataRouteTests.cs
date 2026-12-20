using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MiniMes.Web.Domain;
using MiniMes.Web.Services;

namespace MiniMes.Tests;

// R17 (route changes) through MasterDataService on the real test database.
// Seed: steps 10, 20, 30, 40, 50. L0001 and L0002 are completed, L0003 waits at 30, L0004 is in
// process at 40, L0005 waits at 10.
[Collection(DatabaseCollection.Name)]
public class MasterDataRouteTests(MesTestDatabase database) : IAsyncLifetime
{
    // R17: the exact text of PLAN.md.
    private const string EmptyLineNeeded =
        "Route changes need an empty line in this demo. A real MES uses route versions for this.";

    private static readonly Actor Engineer = DispositionCalls.Engineer;

    private readonly LotServiceCalls _lots = new(database);

    public Task InitializeAsync()
    {
        return database.ResetAsync();
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    private static NewStep Check(int sequence, string recipeName)
    {
        return new NewStep(sequence, "Thickness check", "Thickness check", recipeName, "Film stress", "MPa", -100m, -50m, 0m, 50m, 100m);
    }

    // R17: one active lot is enough to refuse. Every other lot is finished first, so only the
    // status of the remaining lot can be the reason.
    [Theory]
    [InlineData("L0003")] // Waiting at 30, after the new step
    [InlineData("L0005")] // Waiting at 10, before the new step
    [InlineData("L0004")] // InProcess at 40
    public async Task R17_AddStep_WithOneWaitingOrInProcessLot_IsRefusedWithThePlanMessage(string remainingLot)
    {
        await FinishEveryLotExceptAsync(remainingLot);
        var before = await ReadRouteAsync();

        var exception = await Assert.ThrowsAsync<DomainException>(() => CallAsync(s => s.AddStepAsync(Check(25, "CHECK-25"), Engineer)));

        Assert.Equal(EmptyLineNeeded, exception.Message);
        Assert.Equal(before, await ReadRouteAsync());
    }

    // R17: "new unique sequence". An existing sequence is refused on an empty line too.
    [Fact]
    public async Task R17_AddStep_ExistingSequence_IsRefusedAndSavesNothing()
    {
        await FinishEveryLotExceptAsync();
        var before = await ReadRouteAsync();

        var exception = await Assert.ThrowsAsync<DomainException>(() => CallAsync(s => s.AddStepAsync(Check(30, "CHECK-30"), Engineer)));

        Assert.Contains("30", exception.Message);
        Assert.Equal(before, await ReadRouteAsync());
    }

    // R17 + Q2: before, between and after the existing steps. The route keeps its sequence order,
    // the new recipe has exactly one version, v1, active at once, and finished lots do not change.
    [Theory]
    [InlineData(5, new[] { 5, 10, 20, 30, 40, 50 })]
    [InlineData(25, new[] { 10, 20, 25, 30, 40, 50 })]
    [InlineData(60, new[] { 10, 20, 30, 40, 50, 60 })]
    public async Task R17_AddStep_KeepsTheRouteInSequenceOrder_AndNewV1IsActive(int sequence, int[] expectedOrder)
    {
        await FinishEveryLotExceptAsync();
        var finishedBefore = await ReadFinishedLotsAsync();

        await CallAsync(s => s.AddStepAsync(Check(sequence, "CHECK-NEW"), Engineer));

        await using var db = database.CreateContext();
        var route = await new LotService(db, new RecordingGateway()).GetRouteAsync();
        var order = new List<int>();
        for (var step = route.GetFirstStep(); step is not null; step = route.GetNextStep(step))
        {
            order.Add(step.Sequence);
        }

        Assert.Equal(expectedOrder, order);
        var versions = await db.RecipeVersions.AsNoTracking().Where(v => v.Recipe.Name == "CHECK-NEW").ToListAsync();
        var v1 = Assert.Single(versions);
        Assert.Equal((1, true, "eng.tan"), (v1.Version, v1.IsActive, v1.CreatedBy));
        Assert.Equal((-100m, -50m, 0m, 50m, 100m), (v1.Lsl, v1.Lcl, v1.Target, v1.Ucl, v1.Usl));
        Assert.Equal(finishedBefore, await ReadFinishedLotsAsync());
    }

    // R17: a step between 20 and 30. A new lot goes 10, 20, 25, 30, ... and skipping 25 is
    // refused like any other skip (R2). The new step runs with its own v1 (Q2).
    [Fact]
    public async Task R17_AddStepBetween20And30_NewLotsMustRunIt()
    {
        await FinishEveryLotExceptAsync();
        await CallAsync(s => s.AddStepAsync(Check(25, "CHECK-25"), Engineer));
        await QualifyAsync(new MachineStep("LTH-01", 25));
        var lot = await _lots.CreateLotAsync(25);
        await _lots.RunStepAsync(lot, 10, "SPT-01", 200m);
        await _lots.RunStepAsync(lot, 20, "SPT-03", 1000m);

        Assert.Equal((LotStatus.Waiting, 25), await StatusAndStepAsync(lot));
        var skip = await Assert.ThrowsAsync<DomainException>(() => _lots.TrackInAsync(lot, 30, "LTH-01"));
        Assert.Contains("Skipping", skip.Message);

        await _lots.TrackInAsync(lot, 25, "LTH-01");
        var trackIn = (await _lots.LoadLotAsync(lot)).Events.Last();
        Assert.Equal(("CHECK-25", 1), (trackIn.RecipeName, trackIn.RecipeVersion));
        var outcome = await _lots.TrackOutAsync(lot, 10m);

        Assert.Equal(MeasurementResult.Pass, outcome.Result);
        Assert.Equal((LotStatus.Waiting, 30), await StatusAndStepAsync(lot));
    }

    // R17: renaming is always allowed, also for the step where L0004 is running. Events point to
    // the step, so the history of every lot shows the new name, and so do the views.
    [Fact]
    public async Task R17_Rename_StepWithALotInProcess_HistoryAndViewsShowTheNewName()
    {
        await CallAsync(s => s.RenameStepAsync(40, "Resonance trimming", "Res. trim", Engineer));

        await _lots.TrackOutAsync("L0004", 2600m);

        await using var db = database.CreateContext();
        var history = await new LotService(db, new RecordingGateway()).GetLotHistoryAsync("L0001");
        Assert.NotNull(history);
        var step40Events = history.Lot.Events.Where(e => e.RouteStep?.Sequence == 40).ToList();
        Assert.NotEmpty(step40Events);
        Assert.All(step40Events, e => Assert.Equal("Resonance trimming", e.RouteStep!.Name));
        var yieldRow = await db.YieldByTool.SingleAsync(y => y.MachineCode == "TRM-01" && y.StepSequence == 40);
        Assert.Equal("Res. trim", yieldRow.StepName);
        Assert.All(await db.CycleTimes.Where(c => c.StepSequence == 40).ToListAsync(), c => Assert.Equal("Res. trim", c.StepName));
        Assert.Equal((LotStatus.Waiting, 50), await StatusAndStepAsync("L0004"));
    }

    // R17: names fit nvarchar(100). Blank or longer names get a clear message and nothing is saved.
    [Theory]
    [InlineData("", "AlN")]
    [InlineData("   ", "AlN")]
    [InlineData("AlN deposition", "")]
    [InlineData("AlN deposition", "   ")]
    [InlineData("101", "AlN")]
    [InlineData("AlN deposition", "101")]
    public async Task R17_Rename_BlankOrTooLongName_IsRefusedAndSavesNothing(string name, string shortName)
    {
        var before = await ReadRouteAsync();

        await Assert.ThrowsAsync<DomainException>(
            () => CallAsync(s => s.RenameStepAsync(20, Expand(name), Expand(shortName), Engineer)));

        Assert.Equal(before, await ReadRouteAsync());
    }

    [Fact]
    public async Task R17_Rename_Exactly100Characters_IsStored()
    {
        var name = new string('n', 100);

        await CallAsync(s => s.RenameStepAsync(20, name, "AlN", Engineer));

        await using var db = database.CreateContext();
        Assert.Equal(name, (await db.RouteSteps.SingleAsync(s => s.Sequence == 20)).Name);
    }

    // "101" in the test data stands for a text of 101 characters.
    private static string Expand(string text)
    {
        return text == "101" ? new string('x', 101) : text;
    }

    private async Task<T> CallAsync<T>(Func<MasterDataService, Task<T>> call)
    {
        await using var db = database.CreateContext();
        return await call(new MasterDataService(db));
    }

    private async Task QualifyAsync(MachineStep extra)
    {
        List<MachineStep> grid =
        [
            new("SPT-01", 10), new("SPT-02", 20), new("SPT-03", 20), new("LTH-01", 30), new("TRM-01", 40), new("PRB-01", 50), extra
        ];
        await CallAsync(s => s.SaveQualificationsAsync(grid, Engineer));
    }

    private async Task<(LotStatus, int?)> StatusAndStepAsync(string lotNumber)
    {
        var lot = await _lots.LoadLotAsync(lotNumber);
        return (lot.Status, lot.CurrentStep?.Sequence);
    }

    // Test code only: every lot on the line except the named ones becomes Scrapped, so R17 sees
    // an empty line (or a line with only the named lots).
    private async Task FinishEveryLotExceptAsync(params string[] keep)
    {
        await using var db = database.CreateContext();
        var lots = await db.Lots
            .Where(l => l.Status == LotStatus.Waiting || l.Status == LotStatus.InProcess || l.Status == LotStatus.OnHold)
            .ToListAsync();
        foreach (var lot in lots.Where(l => !keep.Contains(l.LotNumber)))
        {
            lot.Status = LotStatus.Scrapped;
            lot.CurrentStepId = null;
            lot.CurrentEquipmentId = null;
            lot.CurrentRecipeVersionId = null;
        }

        await db.SaveChangesAsync();
    }

    // Every row a route change can touch.
    private async Task<string> ReadRouteAsync()
    {
        await using var db = database.CreateContext();
        return string.Join(Environment.NewLine,
            JsonSerializer.Serialize(await db.RouteSteps.AsNoTracking().OrderBy(s => s.Id).Select(s => new { s.Id, s.RouteId, s.Sequence, s.Name, s.ShortName }).ToListAsync()),
            JsonSerializer.Serialize(await db.Recipes.AsNoTracking().OrderBy(r => r.Id).Select(r => new { r.Id, r.RouteStepId, r.Name }).ToListAsync()),
            JsonSerializer.Serialize(await db.RecipeVersions.AsNoTracking().OrderBy(v => v.Id).Select(v => new { v.Id, v.RecipeId, v.Version, v.IsActive }).ToListAsync()),
            JsonSerializer.Serialize(await db.EquipmentQualifications.AsNoTracking().OrderBy(q => q.EquipmentId).ThenBy(q => q.RouteStepId).Select(q => new { q.EquipmentId, q.RouteStepId }).ToListAsync()));
    }

    // The completed lots L0001 and L0002, with every event.
    private async Task<string> ReadFinishedLotsAsync()
    {
        var texts = new List<string>();
        foreach (var lotNumber in new[] { "L0001", "L0002" })
        {
            var lot = await _lots.LoadLotAsync(lotNumber);
            texts.Add(StateText.Of(lot));
            texts.Add(JsonSerializer.Serialize(lot.Events.Select(e => new
            {
                e.Id, e.Type, e.Timestamp, e.RouteStepId, e.EquipmentId, e.RecipeVersionId, e.RecipeName, e.RecipeVersion,
                e.Measurement, e.Result, e.LslAtTime, e.LclAtTime, e.UclAtTime, e.UslAtTime
            })));
        }

        return string.Join(Environment.NewLine, texts);
    }
}
