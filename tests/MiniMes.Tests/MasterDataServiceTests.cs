using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MiniMes.Web.Domain;
using MiniMes.Web.Services;

namespace MiniMes.Tests;

// R15, R16, R17 and R9 through MasterDataService and a real database (Q21).
[Collection(DatabaseCollection.Name)]
public class MasterDataServiceTests(MesTestDatabase database) : IAsyncLifetime
{
    private static readonly Actor Engineer = DispositionCalls.Engineer;
    private static readonly Actor Operator = LotServiceCalls.Operator;

    private readonly LotServiceCalls _lots = new(database);

    public Task InitializeAsync()
    {
        return database.ResetAsync();
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    private static NewStep Inspection(int sequence = 60, string recipeName = "INSPECT-STD")
    {
        return new NewStep(sequence, "Final inspection", "Inspection", recipeName, "Defect count", "defects", 0m, 0m, 0m, 3m, 5m);
    }

    // ---- R15

    [Fact]
    public async Task R15_CreateVersion_CopiesTheActiveVersion_WithNewLimits_Inactive()
    {
        var v3 = await CallAsync(s => s.CreateVersionAsync(20, 988m, 994m, 1000m, 1006m, 1012m, Engineer));

        Assert.Equal(3, v3.Version);
        var versions = await LoadAlnVersionsAsync();
        Assert.Equal([(1, false), (2, true), (3, false)], versions.Select(v => (v.Version, v.IsActive)));
        var stored = versions[2];
        var v2 = versions[1];
        Assert.Equal((988m, 994m, 1000m, 1006m, 1012m), (stored.Lsl, stored.Lcl, stored.Target, stored.Ucl, stored.Usl));
        Assert.Equal((v2.Parameters, v2.MeasurementName, v2.Unit), (stored.Parameters, stored.MeasurementName, stored.Unit));
        Assert.Equal("eng.tan", stored.CreatedBy);
        Assert.InRange(stored.CreatedAt, DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddSeconds(1));
    }

    // R15: v2 is not edited, only made inactive. Activation saves twice, in one transaction.
    [Fact]
    public async Task R15_Activate_MakesTheNewVersionActive_AndLeavesTheOldOneUnchangedButInactive()
    {
        await CallAsync(s => s.CreateVersionAsync(20, 988m, 994m, 1000m, 1006m, 1012m, Engineer));
        var v2Before = (await LoadAlnVersionsAsync())[1];
        var probe = new SaveProbe();

        await using (var db = _lots.CreateContext(probe))
        {
            await new MasterDataService(db).ActivateVersionAsync(20, 3, Engineer);
        }

        Assert.Equal(2, probe.SaveCount);
        var versions = await LoadAlnVersionsAsync();
        Assert.Equal([(1, false), (2, false), (3, true)], versions.Select(v => (v.Version, v.IsActive)));
        var v2 = versions[1];
        Assert.Equal(
            (v2Before.Lsl, v2Before.Lcl, v2Before.Target, v2Before.Ucl, v2Before.Usl, v2Before.CreatedAt, v2Before.CreatedBy),
            (v2.Lsl, v2.Lcl, v2.Target, v2.Ucl, v2.Usl, v2.CreatedAt, v2.CreatedBy));
    }

    // R15: if the second save fails, the first one is undone too.
    [Fact]
    public async Task R15_Activate_SecondSaveFails_UndoesTheFirstSave()
    {
        await CallAsync(s => s.CreateVersionAsync(20, 988m, 994m, 1000m, 1006m, 1012m, Engineer));
        var saves = 0;
        var probe = new SaveProbe(beforeSave: () =>
            ++saves == 2 ? throw new InvalidOperationException("The database went away") : Task.CompletedTask);

        await using (var db = _lots.CreateContext(probe))
        {
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => new MasterDataService(db).ActivateVersionAsync(20, 3, Engineer));
        }

        Assert.Equal([(1, false), (2, true), (3, false)], (await LoadAlnVersionsAsync()).Select(v => (v.Version, v.IsActive)));
    }

    // R15 and R2: a lot tracked in after the activation records v3; the history of L0001 keeps v2.
    [Fact]
    public async Task R15_AfterActivation_ANewTrackInRecordsV3_AndOldHistoryKeepsV2()
    {
        await CallAsync(s => s.CreateVersionAsync(20, 988m, 994m, 1000m, 1006m, 1012m, Engineer));
        await CallAsync(s => s.ActivateVersionAsync(20, 3, Engineer));
        await _lots.RunStepAsync("L0005", 10, "SPT-01", 200m);

        await _lots.TrackInAsync("L0005", 20, "SPT-03");

        var trackIn = (await _lots.LoadLotAsync("L0005")).Events.Last();
        Assert.Equal((LotEventType.TrackIn, "ALN-1000", 3), (trackIn.Type, trackIn.RecipeName, trackIn.RecipeVersion));
        var l0001 = (await _lots.LoadLotAsync("L0001")).Events.Where(e => e.RecipeName == "ALN-1000");
        Assert.All(l0001, e => Assert.Equal(2, e.RecipeVersion));
    }

    [Theory]
    [InlineData(2, "ALN-1000 v2 is already the active version.")]
    [InlineData(9, "ALN-1000 has no v9.")]
    public async Task R15_Activate_ActiveOrMissingVersion_IsRefused(int version, string expected)
    {
        var exception = await Assert.ThrowsAsync<DomainException>(() => CallAsync(s => s.ActivateVersionAsync(20, version, Engineer)));

        Assert.Equal(expected, exception.Message);
    }

    [Theory]
    [InlineData(1012, 994, 1000, 1006, 988, "The limits must be in this order: LSL ≤ LCL ≤ target ≤ UCL ≤ USL.")]
    [InlineData(988, 994, 1000, 1006, 1012.00001, "A limit can have at most 4 decimals.")]
    public async Task R15_CreateVersion_InvalidLimits_SaveNothing(
        decimal lsl, decimal lcl, decimal target, decimal ucl, decimal usl, string expected)
    {
        var before = await ReadMasterDataAsync();

        var exception = await Assert.ThrowsAsync<DomainException>(
            () => CallAsync(s => s.CreateVersionAsync(20, lsl, lcl, target, ucl, usl, Engineer)));

        Assert.Equal(expected, exception.Message);
        Assert.Equal(before, await ReadMasterDataAsync());
    }

    // Two engineers both read v2 as the highest number. The unique index (RecipeId, Version) stops
    // the second v3, and the second engineer gets a message instead of an error page.
    [Fact]
    public async Task R15_TwoEngineersCreateAVersionAtTheSameMoment_TheSecondGetsAClearMessage()
    {
        var probe = new SaveProbe(beforeSave: () => CallAsync(s => s.CreateVersionAsync(20, 980m, 990m, 1000m, 1010m, 1020m, Engineer)));

        await using var db = _lots.CreateContext(probe);
        var exception = await Assert.ThrowsAsync<DomainException>(
            () => new MasterDataService(db).CreateVersionAsync(20, 988m, 994m, 1000m, 1006m, 1012m, Engineer));

        Assert.Equal("Another engineer created ALN-1000 v3 at the same moment. Reload the page and try again.", exception.Message);
        var v3 = (await LoadAlnVersionsAsync()).Single(v => v.Version == 3);
        Assert.Equal(1020m, v3.Usl);
    }

    // The other engineer activates v1 between our read and our first save. Our activation of v3
    // would make two active versions, so the filtered unique index refuses it.
    [Fact]
    public async Task R15_TwoEngineersActivateAtTheSameMoment_TheSecondGetsAClearMessage()
    {
        await CallAsync(s => s.CreateVersionAsync(20, 988m, 994m, 1000m, 1006m, 1012m, Engineer));
        var saves = 0;
        var probe = new SaveProbe(beforeSave: () =>
            ++saves == 1 ? CallAsync(s => s.ActivateVersionAsync(20, 1, Engineer)) : Task.CompletedTask);

        await using var db = _lots.CreateContext(probe);
        var exception = await Assert.ThrowsAsync<DomainException>(
            () => new MasterDataService(db).ActivateVersionAsync(20, 3, Engineer));

        Assert.Equal("Another engineer changed the active version of ALN-1000 at the same moment. Reload the page to see which version is active.", exception.Message);
        Assert.Equal([(1, true), (2, false), (3, false)], (await LoadAlnVersionsAsync()).Select(v => (v.Version, v.IsActive)));
    }

    // ---- R9

    [Fact]
    public async Task R9_Operator_CannotChangeAnyMasterData()
    {
        var before = await ReadMasterDataAsync();

        string[] messages =
        [
            (await Assert.ThrowsAsync<DomainException>(() => CallAsync(s => s.CreateVersionAsync(20, 988m, 994m, 1000m, 1006m, 1012m, Operator)))).Message,
            (await Assert.ThrowsAsync<DomainException>(() => CallAsync(s => s.ActivateVersionAsync(20, 1, Operator)))).Message,
            (await Assert.ThrowsAsync<DomainException>(() => CallAsync(s => s.AddStepAsync(Inspection(), Operator)))).Message,
            (await Assert.ThrowsAsync<DomainException>(() => CallAsync(s => s.RenameStepAsync(20, "x", "x", Operator)))).Message,
            (await Assert.ThrowsAsync<DomainException>(() => CallAsync(s => s.SaveQualificationsAsync([], Operator)))).Message
        ];

        Assert.Equal(
        [
            "Only an engineer can create a recipe version. Switch the role at the top right.",
            "Only an engineer can activate a recipe version. Switch the role at the top right.",
            "Only an engineer can add a step. Switch the role at the top right.",
            "Only an engineer can rename a step. Switch the role at the top right.",
            "Only an engineer can change the machine qualification. Switch the role at the top right."
        ], messages);
        Assert.Equal(before, await ReadMasterDataAsync());
    }

    // R9: a machine or the AI assistant has no role switch, so its message has no hint about one.
    [Fact]
    public async Task R9_MachineAndAssistant_GetTheMessageWithoutTheRoleSwitchHint()
    {
        var machine = new Actor("SPT-02", UserRole.Equipment, EventSource.Equipment);
        var assistant = new Actor("ai-assistant", UserRole.Assistant, EventSource.Mcp);

        var machineRefused = await Assert.ThrowsAsync<DomainException>(() => CallAsync(s => s.RenameStepAsync(20, "x", "x", machine)));
        var assistantRefused = await Assert.ThrowsAsync<DomainException>(() => CallAsync(s => s.ActivateVersionAsync(20, 1, assistant)));

        Assert.Equal("Only an engineer can rename a step.", machineRefused.Message);
        Assert.Equal("Only an engineer can activate a recipe version.", assistantRefused.Message);
    }

    // ---- R16

    // The seed qualifies SPT-01 10, SPT-02 20, SPT-03 20, LTH-01 30, TRM-01 40, PRB-01 50.
    private static List<MachineStep> SeededGrid()
    {
        return
        [
            new("SPT-01", 10), new("SPT-02", 20), new("SPT-03", 20), new("LTH-01", 30), new("TRM-01", 40), new("PRB-01", 50)
        ];
    }

    [Fact]
    public async Task R16_UnqualifyAndRequalify_SavesTheWholeGridInOneSave()
    {
        var grid = SeededGrid().Where(c => c != new MachineStep("SPT-03", 20)).Append(new MachineStep("SPT-03", 30)).ToList();
        var probe = new SaveProbe();

        QualificationChanges changes;
        await using (var db = _lots.CreateContext(probe))
        {
            changes = await new MasterDataService(db).SaveQualificationsAsync(grid, Engineer);
        }

        Assert.Equal(1, probe.SaveCount);
        Assert.Equal([new MachineStep("SPT-03", 30)], changes.Added);
        Assert.Equal([new MachineStep("SPT-03", 20)], changes.Removed);
        Assert.Equal(Sorted(grid), Sorted(await LoadGridAsync()));

        var back = await CallAsync(s => s.SaveQualificationsAsync(SeededGrid(), Engineer));

        Assert.Equal([new MachineStep("SPT-03", 20)], back.Added);
        Assert.Equal([new MachineStep("SPT-03", 30)], back.Removed);
        Assert.Equal(Sorted(SeededGrid()), Sorted(await LoadGridAsync()));
        await _lots.RunStepAsync("L0005", 10, "SPT-01", 200m);
        await _lots.TrackInAsync("L0005", 20, "SPT-03");
    }

    // R16: L0005 runs on SPT-03 at step 20. Nothing of the grid is saved, not even the other change.
    [Fact]
    public async Task R16_Unqualify_WhileALotRunsThere_IsRefusedAndSavesNothing()
    {
        await _lots.RunStepAsync("L0005", 10, "SPT-01", 200m);
        await _lots.TrackInAsync("L0005", 20, "SPT-03");
        var before = await ReadMasterDataAsync();
        var grid = SeededGrid().Where(c => c != new MachineStep("SPT-03", 20)).Append(new MachineStep("LTH-01", 40)).ToList();

        var exception = await Assert.ThrowsAsync<DomainException>(() => CallAsync(s => s.SaveQualificationsAsync(grid, Engineer)));

        Assert.Equal("Rejected: L0005 is in process on SPT-03 at step 20. Track it out before unqualifying SPT-03.", exception.Message);
        Assert.Equal(before, await ReadMasterDataAsync());

        // R16: L0004 is in process on TRM-01 at step 40, which does not stop SPT-03 at step 30.
        await _lots.TrackOutAsync("L0005", 1000m);
        await CallAsync(s => s.SaveQualificationsAsync(grid, Engineer));
        Assert.Equal(Sorted(grid), Sorted(await LoadGridAsync()));
    }

    [Theory]
    [InlineData("SPT-99", 20, "There is no machine SPT-99.")]
    [InlineData("SPT-03", 25, "There is no step 25.")]
    public async Task R16_UnknownMachineOrStep_IsRefused(string machineCode, int step, string expected)
    {
        var grid = SeededGrid().Append(new MachineStep(machineCode, step)).ToList();

        var exception = await Assert.ThrowsAsync<DomainException>(() => CallAsync(s => s.SaveQualificationsAsync(grid, Engineer)));

        Assert.Equal(expected, exception.Message);
    }

    // The primary key (EquipmentId, RouteStepId) stops the second insert of the same pair.
    [Fact]
    public async Task R16_TwoEngineersQualifyTheSamePairAtTheSameMoment_TheSecondGetsAClearMessage()
    {
        var grid = SeededGrid().Append(new MachineStep("SPT-03", 30)).ToList();
        var probe = new SaveProbe(beforeSave: () => CallAsync(s => s.SaveQualificationsAsync(grid, Engineer)));

        await using var db = _lots.CreateContext(probe);
        var exception = await Assert.ThrowsAsync<DomainException>(() => new MasterDataService(db).SaveQualificationsAsync(grid, Engineer));

        Assert.Equal("Another engineer changed the qualification at the same moment. Reload the page and try again.", exception.Message);
        Assert.Equal(Sorted(grid), Sorted(await LoadGridAsync()));
    }

    // ---- R17

    // L0003 and L0005 wait, L0004 is in process.
    [Fact]
    public async Task R17_AddStep_WhileLotsAreOnTheLine_IsRefusedWithThePlanMessage()
    {
        var before = await ReadMasterDataAsync();

        var exception = await Assert.ThrowsAsync<DomainException>(() => CallAsync(s => s.AddStepAsync(Inspection(), Engineer)));

        Assert.Equal("Route changes need an empty line in this demo. A real MES uses route versions for this.", exception.Message);
        Assert.Equal(before, await ReadMasterDataAsync());
    }

    // A held lot counts too: it will continue on the route later.
    [Fact]
    public async Task R17_AddStep_WithOnlyAHeldLot_IsRefused()
    {
        await EmptyTheLineAsync();
        await new DispositionCalls(database).HoldAsync("L0003", HoldKind.Manual, 30);

        var exception = await Assert.ThrowsAsync<DomainException>(() => CallAsync(s => s.AddStepAsync(Inspection(), Engineer)));

        Assert.StartsWith("Route changes need an empty line", exception.Message);
    }

    // After step 50: completed lots stay completed, and a new lot needs the new step and a
    // qualified machine for it before it is complete.
    [Fact]
    public async Task R17_AddStep_AfterTheLastStep_OnAnEmptyLine_NewLotsRunIt()
    {
        await EmptyTheLineAsync();
        var completedBefore = await _lots.LoadLotAsync("L0001");

        var step = await CallAsync(s => s.AddStepAsync(Inspection(), Engineer));

        Assert.Equal(60, step.Sequence);
        var lot = await _lots.CreateLotAsync(25);
        await _lots.RunStepAsync(lot, 10, "SPT-01", 200m);
        await _lots.RunStepAsync(lot, 20, "SPT-03", 1000m);
        await _lots.RunStepAsync(lot, 30, "LTH-01", 2m);
        await _lots.RunStepAsync(lot, 40, "TRM-01", 2600m);
        await _lots.RunStepAsync(lot, 50, "PRB-01", 97m);
        var waiting = await _lots.LoadLotAsync(lot);
        Assert.Equal((LotStatus.Waiting, 60), (waiting.Status, waiting.CurrentStep?.Sequence));

        // A new step has no machine yet (R16), so the track-in is refused until one is qualified.
        var refused = await Assert.ThrowsAsync<DomainException>(() => _lots.TrackInAsync(lot, 60, "PRB-01"));
        Assert.Equal("Rejected: PRB-01 is not qualified for step 60.", refused.Message);
        await CallAsync(s => s.SaveQualificationsAsync(SeededGrid().Append(new MachineStep("PRB-01", 60)).ToList(), Engineer));

        await _lots.TrackInAsync(lot, 60, "PRB-01");
        var trackIn = (await _lots.LoadLotAsync(lot)).Events.Last();
        Assert.Equal(("INSPECT-STD", 1), (trackIn.RecipeName, trackIn.RecipeVersion));
        await _lots.TrackOutAsync(lot, 1m);
        Assert.Equal(LotStatus.Completed, (await _lots.LoadLotAsync(lot)).Status);

        var completedAfter = await _lots.LoadLotAsync("L0001");
        Assert.Equal(StateText.Of(completedBefore), StateText.Of(completedAfter));
    }

    // Before step 10: new lots start there; finished lots do not change.
    [Fact]
    public async Task R17_AddStep_BeforeTheFirstStep_IsWhereNewLotsStart()
    {
        await EmptyTheLineAsync();

        await CallAsync(s => s.AddStepAsync(Inspection(5, "PRE-CLEAN"), Engineer));
        var lot = await _lots.CreateLotAsync(25);

        Assert.Equal(5, (await _lots.LoadLotAsync(lot)).CurrentStep?.Sequence);
        Assert.Equal(LotStatus.Completed, (await _lots.LoadLotAsync("L0002")).Status);
    }

    [Fact]
    public async Task R17_TwoEngineersAddTheSameSequenceAtTheSameMoment_TheSecondGetsAClearMessage()
    {
        await EmptyTheLineAsync();
        var probe = new SaveProbe(beforeSave: () => CallAsync(s => s.AddStepAsync(Inspection(60, "OTHER"), Engineer)));

        await using var db = _lots.CreateContext(probe);
        var exception = await Assert.ThrowsAsync<DomainException>(() => new MasterDataService(db).AddStepAsync(Inspection(), Engineer));

        Assert.Equal("Another engineer added step 60 at the same moment. Reload the page and try again.", exception.Message);
        await using var check = database.CreateContext();
        Assert.Equal("OTHER", (await check.Recipes.SingleAsync(r => r.RouteStep.Sequence == 60)).Name);
    }

    // R17: renaming is always allowed, also with lots on the line. The history shows the new name.
    [Fact]
    public async Task R17_Rename_WithLotsOnTheLine_Works()
    {
        await CallAsync(s => s.RenameStepAsync(20, "  AlN piezo layer  ", "AlN layer", Engineer));

        await using var db = database.CreateContext();
        var step = await db.RouteSteps.SingleAsync(s => s.Sequence == 20);
        Assert.Equal(("AlN piezo layer", "AlN layer"), (step.Name, step.ShortName));
        var missing = await Assert.ThrowsAsync<DomainException>(() => CallAsync(s => s.RenameStepAsync(25, "x", "x", Engineer)));
        Assert.Equal("There is no step 25.", missing.Message);
    }

    // A record has no natural order, so the grid is sorted by machine and step before comparing.
    private static List<MachineStep> Sorted(IEnumerable<MachineStep> cells)
    {
        return cells.OrderBy(c => c.MachineCode).ThenBy(c => c.StepSequence).ToList();
    }

    private async Task<T> CallAsync<T>(Func<MasterDataService, Task<T>> call)
    {
        await using var db = database.CreateContext();
        return await call(new MasterDataService(db));
    }

    private async Task<List<RecipeVersion>> LoadAlnVersionsAsync()
    {
        await using var db = database.CreateContext();
        return await db.RecipeVersions.Where(v => v.Recipe.Name == "ALN-1000").OrderBy(v => v.Version).ToListAsync();
    }

    private async Task<List<MachineStep>> LoadGridAsync()
    {
        await using var db = database.CreateContext();
        return await db.EquipmentQualifications
            .Select(q => new MachineStep(q.Equipment.Code, q.RouteStep.Sequence))
            .ToListAsync();
    }

    // Every row that a master data change can touch. Two equal texts mean nothing was saved.
    private async Task<string> ReadMasterDataAsync()
    {
        await using var db = database.CreateContext();
        return string.Join(Environment.NewLine,
            JsonSerializer.Serialize(await db.RouteSteps.AsNoTracking().OrderBy(s => s.Id).ToListAsync()),
            JsonSerializer.Serialize(await db.Recipes.AsNoTracking().OrderBy(r => r.Id).ToListAsync()),
            JsonSerializer.Serialize(await db.RecipeVersions.AsNoTracking().OrderBy(v => v.Id).ToListAsync()),
            JsonSerializer.Serialize(await LoadGridAsync()));
    }

    // Test code only: finishes every lot on the line without running its steps, so R17 allows a
    // route change. L0003 and L0005 are scrapped, L0004 is completed.
    private async Task EmptyTheLineAsync()
    {
        await using var db = database.CreateContext();
        var lots = await db.Lots
            .Where(l => l.Status == LotStatus.Waiting || l.Status == LotStatus.InProcess || l.Status == LotStatus.OnHold)
            .ToListAsync();
        foreach (var lot in lots)
        {
            lot.Status = lot.LotNumber == "L0004" ? LotStatus.Completed : LotStatus.Scrapped;
            lot.CurrentStepId = null;
            lot.CurrentEquipmentId = null;
            lot.CurrentRecipeVersionId = null;
        }

        await db.SaveChangesAsync();
    }
}
