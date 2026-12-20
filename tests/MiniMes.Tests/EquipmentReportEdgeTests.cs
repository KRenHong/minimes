using Microsoft.EntityFrameworkCore;
using MiniMes.Web.Domain;
using MiniMes.Web.Equipment;
using MiniMes.Web.Services;

namespace MiniMes.Tests;

// Tester's edge cases for the MES side of R13/R14 and the R3 ban, through LotService against the
// real test database, without the simulator.
[Collection(DatabaseCollection.Name)]
public class EquipmentReportEdgeTests(MesTestDatabase database) : IAsyncLifetime
{
    private const string ChangedBySomeoneElse = "This lot was changed by someone else. Reload and try again.";
    private static readonly Actor Spt02 = new("SPT-02", UserRole.Equipment, EventSource.Equipment);

    private readonly LotServiceCalls _lots = new(database);

    public Task InitializeAsync()
    {
        return database.ResetAsync();
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    // R7 on the S6F11 path: the report's track-out holds L0005 and contains L0003. If L0003 is changed
    // by someone else at the last moment, nothing of the report is saved: no track-out, no hold, no
    // block and no S6F11 row (the handler logs it afterwards, in its own save).
    [Fact]
    public async Task R7_ProcessComplete_WhenAContainedLotChangesMeanwhile_SavesNothing()
    {
        var lotId = await TrackInOnSpt02Async("L0005");
        var before = "";
        var probe = new SaveProbe(beforeSave: async () =>
        {
            await using (var other = database.CreateContext())
            {
                var l0003 = await other.Lots.SingleAsync(l => l.LotNumber == "L0003");
                l0003.WaferCount = 24;
                await other.SaveChangesAsync();
            }

            before = await _lots.ReadEverythingAsync();
        });

        await using var db = _lots.CreateContext(probe);
        var exception = await Assert.ThrowsAsync<DomainException>(() => new LotService(db, new RecordingGateway())
            .ReportProcessCompleteAsync(SecsMessage.ProcessComplete("SPT-02", lotId, "L0005", 1030m), Spt02));

        Assert.Equal(ChangedBySomeoneElse, exception.Message);
        Assert.Equal(before, await _lots.ReadEverythingAsync());
        Assert.Equal(LotStatus.InProcess, (await _lots.LoadLotAsync("L0005")).Status);
    }

    // R2 + R13 + R7: a track-in that a rule refuses saves nothing and sends no S2F41.
    [Fact]
    public async Task R13_TrackInOnSpt02_RefusedAsASkip_SendsAndStoresNothing()
    {
        var gateway = new RecordingGateway();
        var before = await _lots.ReadEverythingAsync();
        var rowVersion = (await _lots.LoadLotAsync("L0005")).RowVersion;

        await using var db = database.CreateContext();
        await Assert.ThrowsAsync<DomainException>(
            () => new LotService(db, gateway).TrackInAsync("L0005", 20, "SPT-02", rowVersion, LotServiceCalls.Operator));

        Assert.Empty(gateway.Sent);
        Assert.Equal(before, await _lots.ReadEverythingAsync());
    }

    // R2 + R14: after an alarm SPT-02 is blocked. The next track-in is refused and nothing is sent.
    [Fact]
    public async Task R13_TrackInOnSpt02_AfterAnAlarm_IsRefusedAndSendsNothing()
    {
        await _lots.RunStepAsync("L0005", 10, "SPT-01", 200m);
        await using (var db = database.CreateContext())
        {
            await new LotService(db, new RecordingGateway())
                .ReportAlarmAsync(SecsMessage.AlarmReport("SPT-02", "Chamber pressure high"), Spt02);
        }

        var gateway = new RecordingGateway();
        var before = await _lots.ReadEverythingAsync();
        var rowVersion = (await _lots.LoadLotAsync("L0005")).RowVersion;

        await using (var db = database.CreateContext())
        {
            var exception = await Assert.ThrowsAsync<DomainException>(
                () => new LotService(db, gateway).TrackInAsync("L0005", 20, "SPT-02", rowVersion, LotServiceCalls.Operator));
            Assert.Contains("SPT-02 is blocked", exception.Message);
        }

        Assert.Empty(gateway.Sent);
        Assert.Equal(before, await _lots.ReadEverythingAsync());
    }

    // R14 + R8: a second alarm adds a second Alarm event and a second S5F1 row; nothing is replaced.
    [Fact]
    public async Task R14_SecondAlarm_AddsASecondAlarmEvent_AndKeepsTheFirst()
    {
        await using (var db = database.CreateContext())
        {
            await new LotService(db, new RecordingGateway()).ReportAlarmAsync(SecsMessage.AlarmReport("SPT-02", "Chamber pressure high"), Spt02);
        }

        var first = Assert.Single((await _lots.LoadMachineAsync("SPT-02")).Events);

        await using (var db = database.CreateContext())
        {
            var held = await new LotService(db, new RecordingGateway()).ReportAlarmAsync(SecsMessage.AlarmReport("SPT-02", "Gas flow low"), Spt02);
            Assert.Empty(held);
        }

        var machine = await _lots.LoadMachineAsync("SPT-02");
        Assert.True(machine.NeedsCheck);
        var events = machine.Events.OrderBy(e => e.Id).ToList();
        Assert.Equal(2, events.Count);
        Assert.Equal((first.Id, first.Comment, first.Timestamp), (events[0].Id, events[0].Comment, events[0].Timestamp));
        Assert.Equal((EquipmentEventType.Alarm, "Alarm (S5F1): Gas flow low"), (events[1].Type, events[1].Comment));

        await using var readDb = database.CreateContext();
        Assert.Equal(2, await readDb.EquipmentMessages.CountAsync(m => m.Stream == 5 && m.Function == 1));
    }

    // R3: "source Equipment, user = machine code". SPT-02 may report only its own runs: it cannot
    // track out L0004, which runs on TRM-01. Through LotService the role check stops it first (Q13);
    // EquipmentWrongMachineRulesTests checks the same rule on Lot.TrackOut itself.
    [Fact]
    public async Task R3_TrackOut_OfALotOnTrm01_ByTheMachineSpt02_IsRefusedAndSavesNothing()
    {
        var before = await _lots.ReadEverythingAsync();

        await Assert.ThrowsAsync<DomainException>(() => _lots.TrackOutAsync("L0004", 2600m, Spt02));

        Assert.Equal(before, await _lots.ReadEverythingAsync());
    }

    // R3: the machine's own code is not enough with the wrong source. A typed value that claims to be
    // SPT-02 but comes from the web is refused.
    [Fact]
    public async Task R3_TrackOut_OnSpt02_AsUserSpt02ButSourceWeb_IsRefused()
    {
        await TrackInOnSpt02Async("L0005");
        var before = await _lots.ReadEverythingAsync();

        var exception = await Assert.ThrowsAsync<DomainException>(
            () => _lots.TrackOutAsync("L0005", 1000m, new Actor("SPT-02", UserRole.Operator, EventSource.Web)));

        Assert.Equal("SPT-02 reports the measurement itself (S6F11). It cannot be entered by hand. Wait for the machine to report.", exception.Message);
        Assert.Equal(before, await _lots.ReadEverythingAsync());
    }

    private async Task<int> TrackInOnSpt02Async(string lotNumber)
    {
        await _lots.RunStepAsync(lotNumber, 10, "SPT-01", 200m);
        await _lots.TrackInAsync(lotNumber, 20, "SPT-02");
        return (await _lots.LoadLotAsync(lotNumber)).Id;
    }
}
