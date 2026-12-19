using Microsoft.EntityFrameworkCore;
using MiniMes.Web.Domain;
using MiniMes.Web.Services;

namespace MiniMes.Tests;

// R16 (machine qualification) through MasterDataService on the real test database.
// Seed grid: SPT-01 10, SPT-02 20, SPT-03 20, LTH-01 30, TRM-01 40, PRB-01 50.
// Seeded lots on the line: L0003 waits at 30, L0004 is in process on TRM-01 at 40, L0005 waits at 10.
[Collection(DatabaseCollection.Name)]
public class MasterDataQualificationTests(MesTestDatabase database) : IAsyncLifetime
{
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

    // R16: the seeded L0004 runs on TRM-01 at step 40, so that pair cannot be unticked.
    [Fact]
    public async Task R16_Unqualify_MachineAndStepOfTheSeededRunningLot_IsRefused()
    {
        var grid = Seed().Where(c => c != new MachineStep("TRM-01", 40)).ToList();

        var exception = await Assert.ThrowsAsync<DomainException>(() => SaveAsync(grid));

        Assert.Contains("L0004", exception.Message);
        Assert.Contains("TRM-01", exception.Message);
        Assert.Equal(Sorted(Seed()), Sorted(await LoadGridAsync()));
    }

    // R16: only "that machine at that step" is blocked. TRM-01 for another step can go.
    [Fact]
    public async Task R16_Unqualify_SameMachineAtAnotherStep_IsAllowedWhileALotRuns()
    {
        await SaveAsync(Seed().Append(new MachineStep("TRM-01", 30)).ToList());

        var changes = await SaveAsync(Seed());

        Assert.Equal([new MachineStep("TRM-01", 30)], changes.Removed);
        Assert.Equal(Sorted(Seed()), Sorted(await LoadGridAsync()));
        Assert.Equal(LotStatus.InProcess, (await _lots.LoadLotAsync("L0004")).Status);
    }

    // R16: another machine at the step where L0004 runs can go.
    [Fact]
    public async Task R16_Unqualify_AnotherMachineAtTheSameStep_IsAllowedWhileALotRuns()
    {
        await SaveAsync(Seed().Append(new MachineStep("PRB-01", 40)).ToList());

        var changes = await SaveAsync(Seed());

        Assert.Equal([new MachineStep("PRB-01", 40)], changes.Removed);
        Assert.Equal(Sorted(Seed()), Sorted(await LoadGridAsync()));
    }

    // R16 blocks only InProcess. L0003 waits at step 30; it is not running on LTH-01.
    [Fact]
    public async Task R16_Unqualify_WithAWaitingLotAtThatStep_IsAllowed()
    {
        var changes = await SaveAsync(Seed().Where(c => c != new MachineStep("LTH-01", 30)).ToList());

        Assert.Equal([new MachineStep("LTH-01", 30)], changes.Removed);
    }

    // R16 blocks only InProcess. L0005 failed on SPT-01 at step 10 and is on hold there (R5); a
    // held lot is not running on the machine.
    [Fact]
    public async Task R16_Unqualify_WithAHeldLotAtThatStep_IsAllowed()
    {
        await _lots.RunStepAsync("L0005", 10, "SPT-01", 189m);
        Assert.Equal(LotStatus.OnHold, (await _lots.LoadLotAsync("L0005")).Status);

        var changes = await SaveAsync(Seed().Where(c => c != new MachineStep("SPT-01", 10)).ToList());

        Assert.Equal([new MachineStep("SPT-01", 10)], changes.Removed);
    }

    // R16 + R2: a track-in follows the stored qualification at once. A pair that was just added
    // is protected like any other while a lot runs there.
    [Fact]
    public async Task R16_TrackIn_FollowsTheNewQualification()
    {
        var grid = Seed().Where(c => c != new MachineStep("LTH-01", 30)).Append(new MachineStep("SPT-03", 30)).ToList();
        await SaveAsync(grid);

        var refused = await Assert.ThrowsAsync<DomainException>(() => _lots.TrackInAsync("L0003", 30, "LTH-01"));
        Assert.Contains("not qualified", refused.Message);

        await _lots.TrackInAsync("L0003", 30, "SPT-03");
        var lot = await _lots.LoadLotAsync("L0003");
        Assert.Equal((LotStatus.InProcess, "SPT-03"), (lot.Status, lot.CurrentEquipment?.Code));

        var unqualify = await Assert.ThrowsAsync<DomainException>(() => SaveAsync(Seed()));
        Assert.Contains("L0003", unqualify.Message);

        await _lots.TrackOutAsync("L0003", 2m);
        await SaveAsync(Seed());
        Assert.Equal(Sorted(Seed()), Sorted(await LoadGridAsync()));
    }

    // R16: the grid is saved at once, with two additions and two removals on different machines.
    [Fact]
    public async Task R16_SeveralChanges_AreOneSave()
    {
        var grid = Seed()
            .Where(c => c != new MachineStep("SPT-03", 20) && c != new MachineStep("PRB-01", 50))
            .Append(new MachineStep("SPT-03", 10))
            .Append(new MachineStep("LTH-01", 50))
            .ToList();
        var probe = new SaveProbe();

        QualificationChanges changes;
        await using (var db = _lots.CreateContext(probe))
        {
            changes = await new MasterDataService(db).SaveQualificationsAsync(grid, Engineer);
        }

        Assert.Equal(1, probe.SaveCount);
        Assert.Equal(Sorted([new("SPT-03", 10), new("LTH-01", 50)]), Sorted(changes.Added));
        Assert.Equal(Sorted([new("SPT-03", 20), new("PRB-01", 50)]), Sorted(changes.Removed));
        Assert.Equal(Sorted(grid), Sorted(await LoadGridAsync()));
    }

    // Saving the grid as it is changes nothing.
    [Fact]
    public async Task R16_SaveTheUnchangedGrid_ReportsNoChange()
    {
        var changes = await SaveAsync(Seed());

        Assert.Empty(changes.Added);
        Assert.Empty(changes.Removed);
        Assert.Equal(Sorted(Seed()), Sorted(await LoadGridAsync()));
    }

    private static List<MachineStep> Seed()
    {
        return
        [
            new("SPT-01", 10), new("SPT-02", 20), new("SPT-03", 20), new("LTH-01", 30), new("TRM-01", 40), new("PRB-01", 50)
        ];
    }

    private static List<MachineStep> Sorted(IEnumerable<MachineStep> cells)
    {
        return cells.OrderBy(c => c.MachineCode).ThenBy(c => c.StepSequence).ToList();
    }

    private async Task<QualificationChanges> SaveAsync(List<MachineStep> grid)
    {
        await using var db = database.CreateContext();
        return await new MasterDataService(db).SaveQualificationsAsync(grid, Engineer);
    }

    private async Task<List<MachineStep>> LoadGridAsync()
    {
        await using var db = database.CreateContext();
        return await db.EquipmentQualifications.Select(q => new MachineStep(q.Equipment.Code, q.RouteStep.Sequence)).ToListAsync();
    }
}
