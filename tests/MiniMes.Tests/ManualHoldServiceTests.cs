using Microsoft.EntityFrameworkCore;
using MiniMes.Web.Domain;
using MiniMes.Web.Equipment;
using MiniMes.Web.Services;

namespace MiniMes.Tests;

// R10 and Q28 through LotService against the test database: the manual hold is saved in one save (R7),
// and a lot held while it runs on SPT-02 ignores the machine's late report (R13).
[Collection(DatabaseCollection.Name)]
public class ManualHoldServiceTests(MesTestDatabase database) : IAsyncLifetime
{
    private static readonly Actor Assistant = new("ai-assistant", UserRole.Assistant, EventSource.Mcp);
    private static readonly Actor Engineer = new("eng.tan", UserRole.Engineer, EventSource.Web);

    private readonly LotServiceCalls _calls = new(database);

    public Task InitializeAsync()
    {
        return database.ResetAsync();
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    // Q28 + R13: hold L0005 while it runs on SPT-02. The S6F11 that SPT-02 sends afterwards is stored
    // with the lot (R8) and changes nothing else.
    [Fact]
    public async Task R13_ManualHoldWhileRunningOnSpt02_TheLateS6F11IsLoggedAndChangesNothing()
    {
        await _calls.RunStepAsync("L0005", 10, "SPT-01", 200m);
        await _calls.TrackInAsync("L0005", 20, "SPT-02");

        ManualHoldOutcome outcome;
        await using (var db = database.CreateContext())
        {
            outcome = await new LotService(db, new RecordingGateway()).HoldLotAsync("L0005", "Stop it, SPT-02 is suspect.", Assistant);
        }

        Assert.Equal("SPT-02", outcome.StoppedMachineCode);
        var held = await _calls.LoadLotAsync("L0005");
        Assert.Equal((LotStatus.OnHold, HoldKind.Manual, 20), (held.Status, held.HoldKind, held.CurrentStep?.Sequence));
        Assert.Null(held.CurrentEquipmentId);
        Assert.Null(held.CurrentRecipeVersionId);

        TrackOutOutcome? reported;
        await using (var db = database.CreateContext())
        {
            var report = SecsMessage.ProcessComplete("SPT-02", held.Id, "L0005", 1001m);
            reported = await new LotService(db, new RecordingGateway())
                .ReportProcessCompleteAsync(report, new Actor("SPT-02", UserRole.Equipment, EventSource.Equipment));
        }

        Assert.Null(reported);
        var after = await _calls.LoadLotAsync("L0005");
        Assert.Equal((LotStatus.OnHold, HoldKind.Manual, 20), (after.Status, after.HoldKind, after.CurrentStep?.Sequence));
        Assert.DoesNotContain(after.Events, e => e.Type == LotEventType.TrackOut && e.RouteStepId == after.CurrentStepId);
        Assert.Equal(held.Events.Count, after.Events.Count);
        Assert.False((await _calls.LoadMachineAsync("SPT-02")).NeedsCheck);

        // Only the message log grew: one S6F11 row for L0005.
        await using (var db = database.CreateContext())
        {
            var newest = await db.EquipmentMessages.OrderByDescending(m => m.Id).FirstAsync();
            Assert.Equal((6, 11, (int?)held.Id), (newest.Stream, newest.Function, newest.LotId));
        }
    }

    // R6 after a manual hold: release goes back to Waiting at the same step.
    [Fact]
    public async Task R6_EngineerReleasesAManualHold_TheLotWaitsAtTheSameStep()
    {
        await using (var db = database.CreateContext())
        {
            await new LotService(db, new RecordingGateway()).HoldLotAsync("L0003", "Check first.", Assistant);
        }

        var held = await _calls.LoadLotAsync("L0003");
        await using (var db = database.CreateContext())
        {
            await new LotService(db, new RecordingGateway())
                .DecideAsync("L0003", DispositionAction.Release, "Checked.", held.RowVersion, Engineer);
        }

        var lot = await _calls.LoadLotAsync("L0003");
        Assert.Equal((LotStatus.Waiting, HoldKind.None, 30), (lot.Status, lot.HoldKind, lot.CurrentStep?.Sequence));
    }

    // R7: if someone else changes the lot between the read and the save, the hold saves nothing.
    [Fact]
    public async Task R7_ManualHold_WhenTheLotChangesMeanwhile_SavesNothing()
    {
        var probe = new SaveProbe(async () =>
        {
            await using var other = database.CreateContext();
            await other.Lots.Where(l => l.LotNumber == "L0003")
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.WaferCount, 23));
        });
        await using var db = _calls.CreateContext(probe);

        var exception = await Assert.ThrowsAsync<DomainException>(
            () => new LotService(db, new RecordingGateway()).HoldLotAsync("L0003", "Check first.", Assistant));

        Assert.Equal("This lot was changed by someone else. Reload and try again.", exception.Message);
        var lot = await _calls.LoadLotAsync("L0003");
        Assert.Equal((LotStatus.Waiting, 23), (lot.Status, lot.WaferCount));
        Assert.DoesNotContain(lot.Events, e => e.Type == LotEventType.Hold);
    }

    [Fact]
    public async Task R10_ManualHold_UnknownLot_IsRefused()
    {
        await using var db = database.CreateContext();

        var exception = await Assert.ThrowsAsync<DomainException>(
            () => new LotService(db, new RecordingGateway()).HoldLotAsync("L9999", "Check first.", Assistant));

        Assert.Equal("There is no lot L9999.", exception.Message);
    }
}
