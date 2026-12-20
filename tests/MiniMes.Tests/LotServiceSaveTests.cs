using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MiniMes.Web.Domain;
using MiniMes.Web.Services;

namespace MiniMes.Tests;

// What one action saves: containment (R5), one transaction and the concurrency check (R7), and
// history that never changes (R8).
[Collection(DatabaseCollection.Name)]
public class LotServiceSaveTests(MesTestDatabase database) : IAsyncLifetime
{
    private const string ChangedBySomeoneElse = "This lot was changed by someone else. Reload and try again.";

    private readonly LotServiceCalls _calls = new(database);

    public Task InitializeAsync()
    {
        return database.ResetAsync();
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    // R5: only lots that are Waiting or InProcess AND were tracked out of SPT-02 are contained.
    [Fact]
    public async Task R5_Fail_ContainsOnlyActiveLotsThatRanOnTheMachine_InOneSave()
    {
        // L0007: ran on SPT-02, now InProcess on LTH-01.
        var failsAtStep30 = await CreateLotAfterStep20Async("SPT-02");
        var inProcess = await CreateLotAfterStep20Async("SPT-02");
        await _calls.TrackInAsync(inProcess, 30, "LTH-01");

        // L0008: Waiting, but it ran on SPT-03.
        var ranElsewhere = await CreateLotAfterStep20Async("SPT-03");

        // L0006 fails on LTH-01. That also holds L0004, which ran there. Both ran on SPT-02 too,
        // so they are the OnHold lots that the next failure must not touch.
        await _calls.RunStepAsync(failsAtStep30, 30, "LTH-01", 2.50m);

        await _calls.RunStepAsync("L0005", 10, "SPT-01", 200m);
        await _calls.TrackInAsync("L0005", 20, "SPT-02");

        string[] untouched = ["L0001", "L0002", "L0004", failsAtStep30, ranElsewhere];
        var before = await ReadLotsAsync(untouched);
        var probe = new SaveProbe();

        var outcome = await _calls.TrackOutAsync("L0005", 1030m, probe: probe);

        Assert.Equal(["L0003", inProcess], outcome.HeldLotNumbers);
        Assert.Equal(1, probe.SaveCount);
        Assert.Equal(before, await ReadLotsAsync(untouched));

        var machine = await _calls.LoadMachineAsync("SPT-02");
        Assert.True(machine.NeedsCheck);
        var blocked = Assert.Single(machine.Events);
        Assert.Equal(EquipmentEventType.Blocked, blocked.Type);

        foreach (var lotNumber in outcome.HeldLotNumbers)
        {
            var held = await _calls.LoadLotAsync(lotNumber);
            Assert.Equal(LotStatus.OnHold, held.Status);
            Assert.Equal(HoldKind.Containment, held.HoldKind);
            Assert.Contains("SPT-02", held.HoldReason);
            Assert.Equal(30, held.CurrentStep?.Sequence);
            Assert.Null(held.CurrentEquipmentId);
            Assert.Null(held.CurrentRecipeVersionId);

            var hold = held.Events.Last();
            Assert.Equal(LotEventType.Hold, hold.Type);
            Assert.Equal("system", hold.UserName);
            Assert.Equal(EventSource.System, hold.Source);
            Assert.Equal(machine.Id, hold.EquipmentId);
        }
    }

    // R5: the failed lot stays at its step. Its history shows the measurement, then the hold.
    [Fact]
    public async Task R5_Fail_StoresTheTrackOutAndThenTheHoldOfTheFailedLot()
    {
        await _calls.TrackInAsync("L0005", 10, "SPT-01");

        await _calls.TrackOutAsync("L0005", 230m);

        var lot = await _calls.LoadLotAsync("L0005");
        Assert.Equal(LotStatus.OnHold, lot.Status);
        Assert.Equal(HoldKind.Fail, lot.HoldKind);
        Assert.Equal(10, lot.CurrentStep?.Sequence);
        Assert.Null(lot.CurrentEquipmentId);
        Assert.Null(lot.CurrentRecipeVersionId);

        Assert.Equal(
            [LotEventType.Created, LotEventType.TrackIn, LotEventType.TrackOut, LotEventType.Hold],
            lot.Events.Select(e => e.Type));
        Assert.Equal(MeasurementResult.Fail, lot.Events[2].Result);
        Assert.Equal("op.lim", lot.Events[2].UserName);
        Assert.Equal("system", lot.Events[3].UserName);
    }

    // R7: every action is one SaveChanges, so it is one transaction.
    [Fact]
    public async Task R7_CreateTrackInAndTrackOut_AreOneSaveEach()
    {
        var create = new SaveProbe();
        await using (var db = _calls.CreateContext(create))
        {
            await new LotService(db, new RecordingGateway()).CreateLotAsync(25, LotServiceCalls.Operator);
        }

        var trackIn = new SaveProbe();
        var rowVersion = (await _calls.LoadLotAsync("L0006")).RowVersion;
        await using (var db = _calls.CreateContext(trackIn))
        {
            await new LotService(db, new RecordingGateway()).TrackInAsync("L0006", 10, "SPT-01", rowVersion, LotServiceCalls.Operator);
        }

        var trackOut = new SaveProbe();
        await _calls.TrackOutAsync("L0006", 200m, probe: trackOut);

        Assert.Equal(1, create.SaveCount);
        Assert.Equal(1, trackIn.SaveCount);
        Assert.Equal(1, trackOut.SaveCount);
    }

    // R7: the page was loaded, then someone else changed the lot, then the form was posted.
    // L0005 is still Waiting, so only the RowVersion can stop this.
    [Fact]
    public async Task R7_TrackIn_StaleRowVersion_GivesTheMessageAndSavesNothing()
    {
        var staleRowVersion = (await _calls.LoadLotAsync("L0005")).RowVersion;
        await ChangeWaferCountAsync("L0005");
        var before = await _calls.ReadEverythingAsync();

        await using var db = database.CreateContext();
        var exception = await Assert.ThrowsAsync<DomainException>(() => new LotService(db, new RecordingGateway()).TrackInAsync(
            "L0005", 10, "SPT-01", staleRowVersion, LotServiceCalls.Operator));

        Assert.Equal(ChangedBySomeoneElse, exception.Message);
        Assert.Equal(before, await _calls.ReadEverythingAsync());

        // "Reload and try again" works: the same action with the new RowVersion.
        await _calls.TrackInAsync("L0005", 10, "SPT-01");
        Assert.Equal(LotStatus.InProcess, (await _calls.LoadLotAsync("L0005")).Status);
    }

    // R7: 2600 is a Pass, 2700 a Fail, which would also block TRM-01.
    [Theory]
    [InlineData(2600)]
    [InlineData(2700)]
    public async Task R7_TrackOut_StaleRowVersion_GivesTheMessageAndSavesNothing(int measurement)
    {
        var staleRowVersion = (await _calls.LoadLotAsync("L0004")).RowVersion;
        await ChangeWaferCountAsync("L0004");
        var before = await _calls.ReadEverythingAsync();

        await using var db = database.CreateContext();
        var exception = await Assert.ThrowsAsync<DomainException>(() => new LotService(db, new RecordingGateway()).TrackOutAsync(
            "L0004", measurement, staleRowVersion, LotServiceCalls.Operator));

        Assert.Equal(ChangedBySomeoneElse, exception.Message);
        Assert.Equal(before, await _calls.ReadEverythingAsync());
    }

    // R7: a form without a RowVersion must not get past the check.
    [Fact]
    public async Task R7_TrackIn_EmptyRowVersion_IsRefusedAndSavesNothing()
    {
        var before = await _calls.ReadEverythingAsync();

        await using var db = database.CreateContext();
        var exception = await Assert.ThrowsAsync<DomainException>(() => new LotService(db, new RecordingGateway()).TrackInAsync(
            "L0005", 10, "SPT-01", [], LotServiceCalls.Operator));

        Assert.Equal(ChangedBySomeoneElse, exception.Message);
        Assert.Equal(before, await _calls.ReadEverythingAsync());
    }

    // R5 and R7: L0003 is to be contained, but someone changes it at the last moment. The failed
    // lot itself has no conflict, yet it may not be saved without the containment.
    [Fact]
    public async Task R7_TrackOut_ContainedLotChangedMeanwhile_SavesNothing()
    {
        await _calls.RunStepAsync("L0005", 10, "SPT-01", 200m);
        await _calls.TrackInAsync("L0005", 20, "SPT-02");

        var before = "";
        var probe = new SaveProbe(beforeSave: async () =>
        {
            await ChangeWaferCountAsync("L0003");
            before = await _calls.ReadEverythingAsync();
        });

        var exception = await Assert.ThrowsAsync<DomainException>(
            () => _calls.TrackOutAsync("L0005", 1030m, probe: probe));

        Assert.Equal(ChangedBySomeoneElse, exception.Message);
        Assert.Equal(before, await _calls.ReadEverythingAsync());
    }

    // R8: the events that exist now must be the same, column by column, after more actions.
    [Fact]
    public async Task R8_LaterActions_NeverChangeEarlierEvents()
    {
        await _calls.RunStepAsync("L0005", 10, "SPT-01", 200m);
        var before = await ReadEventsAsync();

        // A hold with containment, a completed lot and a new lot.
        await _calls.RunStepAsync("L0005", 20, "SPT-03", 1000m);
        await _calls.TrackOutAsync("L0004", 2600m);
        await _calls.RunStepAsync("L0004", 50, "PRB-01", 97m);
        await _calls.RunStepAsync("L0003", 30, "LTH-01", 2.50m);
        await _calls.CreateLotAsync(25);

        var after = await ReadEventsAsync();
        Assert.True(after.Count > before.Count);
        foreach (var (id, text) in before)
        {
            Assert.Equal(text, after[id]);
        }
    }

    private async Task<string> CreateLotAfterStep20Async(string machineCode)
    {
        var lotNumber = await _calls.CreateLotAsync(25);
        await _calls.RunStepAsync(lotNumber, 10, "SPT-01", 200m);
        await _calls.RunStepAsync(lotNumber, 20, machineCode, 1000m);
        return lotNumber;
    }

    // Any update gives the row a new RowVersion.
    private async Task ChangeWaferCountAsync(string lotNumber)
    {
        await using var db = database.CreateContext();
        var lot = await db.Lots.SingleAsync(l => l.LotNumber == lotNumber);
        lot.WaferCount--;
        await db.SaveChangesAsync();
    }

    // The lots with all their columns and events, as text.
    private async Task<string> ReadLotsAsync(string[] lotNumbers)
    {
        await using var db = database.CreateContext();
        var lots = await db.Lots.AsNoTracking()
            .Where(l => lotNumbers.Contains(l.LotNumber)).OrderBy(l => l.Id).ToListAsync();
        var events = await db.LotEvents.AsNoTracking()
            .Where(e => lotNumbers.Contains(e.Lot.LotNumber)).OrderBy(e => e.Id).ToListAsync();
        Assert.Equal(lotNumbers.Length, lots.Count);
        return JsonSerializer.Serialize(lots) + JsonSerializer.Serialize(events);
    }

    private async Task<Dictionary<long, string>> ReadEventsAsync()
    {
        await using var db = database.CreateContext();
        var events = await db.LotEvents.AsNoTracking().ToListAsync();
        return events.ToDictionary(e => e.Id, e => JsonSerializer.Serialize(e));
    }
}
