using Microsoft.EntityFrameworkCore;
using MiniMes.Web.Domain;
using MiniMes.Web.Equipment;
using MiniMes.Web.Services;

namespace MiniMes.Tests;

// The MES side of R13 and R14 through the services, without the simulator: what one call saves and
// sends. EquipmentFlowTests runs the same rules end to end with the simulator.
[Collection(DatabaseCollection.Name)]
public class EquipmentReportTests(MesTestDatabase database) : IAsyncLifetime
{
    private static readonly Actor Spt02 = new("SPT-02", UserRole.Equipment, EventSource.Equipment);
    private static readonly Actor Engineer = new("eng.tan", UserRole.Engineer, EventSource.Web);

    private readonly LotServiceCalls _lots = new(database);

    public Task InitializeAsync()
    {
        return database.ResetAsync();
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    // R2, R13, R7: the track-in and the S2F41 row are one save, and the message is sent after it.
    [Fact]
    public async Task R13_TrackInOnSpt02_SavesS2F41WithTheTrackIn_InOneSave_ThenSendsIt()
    {
        await _lots.RunStepAsync("L0005", 10, "SPT-01", 200m);
        var gateway = new RecordingGateway();
        var probe = new SaveProbe(() =>
        {
            // Just before the save: nothing may have been sent yet.
            Assert.Empty(gateway.Sent);
            return Task.CompletedTask;
        });
        var rowVersion = (await _lots.LoadLotAsync("L0005")).RowVersion;
        var firstNewId = await NextMessageIdAsync();

        await using (var db = _lots.CreateContext(probe))
        {
            await new LotService(db, gateway).TrackInAsync("L0005", 20, "SPT-02", rowVersion, LotServiceCalls.Operator);
        }

        Assert.Equal(1, probe.SaveCount);
        var sent = Assert.Single(gateway.Sent);
        Assert.Equal("S2F41", sent.Code);
        Assert.Equal("SPT-02", sent.EquipmentCode);
        Assert.Equal("""{"lot":"L0005","recipe":"ALN-1000","version":2}""", sent.Body);

        var lot = await _lots.LoadLotAsync("L0005");
        Assert.Equal(lot.Id, sent.LotId);
        var stored = Assert.Single(await ReadMessagesAsync(firstNewId));
        Assert.Equal(("S2F41", MessageDirection.HostToEquipment, lot.Id, sent.Body), (Code(stored), stored.Direction, stored.LotId, stored.Body));
    }

    // R7: when the save fails, no start command was sent and none is in the log.
    [Fact]
    public async Task R7_TrackInOnSpt02_ThatIsRefused_SendsAndStoresNothing()
    {
        var oldRowVersion = (await _lots.LoadLotAsync("L0005")).RowVersion;
        await _lots.RunStepAsync("L0005", 10, "SPT-01", 200m);
        var gateway = new RecordingGateway();
        var before = await _lots.ReadEverythingAsync();

        await using var db = database.CreateContext();
        var exception = await Assert.ThrowsAsync<DomainException>(
            () => new LotService(db, gateway).TrackInAsync("L0005", 20, "SPT-02", oldRowVersion, LotServiceCalls.Operator));

        Assert.Equal("This lot was changed by someone else. Reload and try again.", exception.Message);
        Assert.Empty(gateway.Sent);
        Assert.Equal(before, await _lots.ReadEverythingAsync());
    }

    // A normal machine has no messages.
    [Fact]
    public async Task R13_TrackInOnANormalMachine_SendsNothing()
    {
        var gateway = new RecordingGateway();
        var rowVersion = (await _lots.LoadLotAsync("L0005")).RowVersion;
        var firstNewId = await NextMessageIdAsync();

        await using (var db = database.CreateContext())
        {
            await new LotService(db, gateway).TrackInAsync("L0005", 10, "SPT-01", rowVersion, LotServiceCalls.Operator);
        }

        Assert.Empty(gateway.Sent);
        Assert.Empty(await ReadMessagesAsync(firstNewId));
    }

    // R3, Q6: an operator or engineer cannot type in SPT-02's measurement.
    [Theory]
    [InlineData(UserRole.Operator)]
    [InlineData(UserRole.Engineer)]
    public async Task R3_ManualTrackOutOnSpt02_IsRefusedAndSavesNothing(UserRole role)
    {
        await TrackInOnSpt02Async("L0005");
        var person = role == UserRole.Engineer ? Engineer : LotServiceCalls.Operator;
        var before = await _lots.ReadEverythingAsync();

        var exception = await Assert.ThrowsAsync<DomainException>(() => _lots.TrackOutAsync("L0005", 1000m, person));

        Assert.Equal("SPT-02 reports the measurement itself (S6F11). It cannot be entered by hand. Wait for the machine to report.", exception.Message);
        Assert.Equal(before, await _lots.ReadEverythingAsync());
    }

    // R13, R3, R7: the S6F11 row and the track-out (with its hold, containment and block) are one save.
    [Fact]
    public async Task R13_ProcessComplete_TracksOutAsTheMachine_WithTheMessage_InOneSave()
    {
        var lotId = await TrackInOnSpt02Async("L0005");
        var firstNewId = await NextMessageIdAsync();
        var probe = new SaveProbe();
        var report = SecsMessage.ProcessComplete("SPT-02", lotId, "L0005", 1030m);

        TrackOutOutcome? outcome;
        await using (var db = _lots.CreateContext(probe))
        {
            outcome = await new LotService(db, new RecordingGateway()).ReportProcessCompleteAsync(report, Spt02);
        }

        Assert.Equal(1, probe.SaveCount);
        Assert.NotNull(outcome);
        Assert.Equal(MeasurementResult.Fail, outcome.Result);
        Assert.Equal(["L0003", "L0004"], outcome.HeldLotNumbers);

        var lot = await _lots.LoadLotAsync("L0005");
        var trackOut = lot.Events.Last(e => e.Type == LotEventType.TrackOut);
        Assert.Equal(("SPT-02", EventSource.Equipment, 1030m), (trackOut.UserName, trackOut.Source, trackOut.Measurement));
        Assert.Equal(HoldKind.Fail, lot.HoldKind);

        var stored = Assert.Single(await ReadMessagesAsync(firstNewId));
        Assert.Equal(("S6F11", MessageDirection.EquipmentToHost, lotId), (Code(stored), stored.Direction, stored.LotId));
        Assert.True((await _lots.LoadMachineAsync("SPT-02")).NeedsCheck);
    }

    // R13 last sentence: a lot that is no longer in process is not touched; the message is logged.
    [Fact]
    public async Task R13_ProcessComplete_ForALotThatIsNotInProcess_OnlyLogsTheMessage()
    {
        var lotId = (await _lots.LoadLotAsync("L0003")).Id;
        var before = await ReadLotsAndMachinesAsync();
        var firstNewId = await NextMessageIdAsync();

        TrackOutOutcome? outcome;
        await using (var db = database.CreateContext())
        {
            outcome = await new LotService(db, new RecordingGateway())
                .ReportProcessCompleteAsync(SecsMessage.ProcessComplete("SPT-02", lotId, "L0003", 1000m), Spt02);
        }

        Assert.Null(outcome);
        Assert.Equal(before, await ReadLotsAndMachinesAsync());
        var stored = Assert.Single(await ReadMessagesAsync(firstNewId));
        Assert.Equal(("S6F11", lotId), (Code(stored), stored.LotId));
    }

    // An unknown lot is logged without the lot. An unknown machine cannot be stored: it is refused
    // with a clear message, which the handler logs.
    [Fact]
    public async Task R13_ProcessComplete_ForAnUnknownLotOrMachine_ChangesNoLot()
    {
        var before = await ReadLotsAndMachinesAsync();
        var firstNewId = await NextMessageIdAsync();

        await using (var db = database.CreateContext())
        {
            var service = new LotService(db, new RecordingGateway());
            Assert.Null(await service.ReportProcessCompleteAsync(SecsMessage.ProcessComplete("SPT-02", 999_999, "L9999", 1000m), Spt02));
        }

        await using (var db = database.CreateContext())
        {
            var unknownMachine = await Assert.ThrowsAsync<DomainException>(() => new LotService(db, new RecordingGateway())
                .ReportProcessCompleteAsync(SecsMessage.ProcessComplete("XYZ-99", null, "L0005", 1000m), Spt02));
            Assert.Equal("There is no machine XYZ-99.", unknownMachine.Message);
        }

        Assert.Equal(before, await ReadLotsAndMachinesAsync());
        var stored = Assert.Single(await ReadMessagesAsync(firstNewId));
        Assert.Null(stored.LotId);
        Assert.Contains("L9999", stored.Body);
    }

    // R14, R7: the S5F1 row, the alarm, the blocked machine and the held lot are one save.
    [Fact]
    public async Task R14_Alarm_HoldsTheRunningLotAndBlocksTheMachine_InOneSave()
    {
        await TrackInOnSpt02Async("L0005");
        var probe = new SaveProbe();
        var firstNewId = await NextMessageIdAsync();

        List<string> held;
        await using (var db = _lots.CreateContext(probe))
        {
            held = await new LotService(db, new RecordingGateway())
                .ReportAlarmAsync(SecsMessage.AlarmReport("SPT-02", "Chamber pressure high"), Spt02);
        }

        Assert.Equal(1, probe.SaveCount);
        Assert.Equal(["L0005"], held);

        var lot = await _lots.LoadLotAsync("L0005");
        Assert.Equal((LotStatus.OnHold, HoldKind.EquipmentAlarm, 20), (lot.Status, lot.HoldKind, lot.CurrentStep?.Sequence));

        // L0003 and L0004 ran on SPT-02 before, but an alarm holds only the running lot.
        Assert.Equal(LotStatus.Waiting, (await _lots.LoadLotAsync("L0003")).Status);
        Assert.Equal(LotStatus.InProcess, (await _lots.LoadLotAsync("L0004")).Status);

        var machine = await _lots.LoadMachineAsync("SPT-02");
        Assert.True(machine.NeedsCheck);
        var alarm = Assert.Single(machine.Events);
        Assert.Equal((EquipmentEventType.Alarm, "SPT-02"), (alarm.Type, alarm.UserName));

        var stored = Assert.Single(await ReadMessagesAsync(firstNewId));
        Assert.Equal(("S5F1", (int?)null), (Code(stored), stored.LotId));

        // R14: Tools & SPC gives the alarm as the reason.
        await using var readDb = database.CreateContext();
        var blocked = Assert.Single(await new ReportingService(readDb).GetBlockedMachinesAsync());
        Assert.Equal((true, false), (blocked.HasAlarm, blocked.HasFail));
        Assert.Equal("Alarm (S5F1): Chamber pressure high", blocked.AlarmReason);
        Assert.Equal("Alarm (S5F1): Chamber pressure high", blocked.Reason);
    }

    // R5 + R14: SPT-02 fails L0005, then reports an alarm before anyone clears it. Both reasons stay,
    // and so do the completed lots to review (R5: listed until the machine is cleared).
    [Fact]
    public async Task R5_R14_FailThenAlarm_KeepsBothReasonsAndTheLotsToReview()
    {
        await TrackInOnSpt02Async("L0005");
        await _lots.TrackOutAsync("L0005", 1030m);
        await using (var db = database.CreateContext())
        {
            await new LotService(db, new RecordingGateway())
                .ReportAlarmAsync(SecsMessage.AlarmReport("SPT-02", "Chamber pressure high"), Spt02);
        }

        await using var readDb = database.CreateContext();
        var blocked = Assert.Single(await new ReportingService(readDb).GetBlockedMachinesAsync());

        Assert.Equal("L0005: AlN thickness 1030 nm is outside spec 985–1015 nm on SPT-02.", blocked.FailReason);
        Assert.Equal("Alarm (S5F1): Chamber pressure high", blocked.AlarmReason);
        Assert.Equal(["L0001"], blocked.LotsToReview);
    }

    // R14 + R7: if the running lot changes at the moment the alarm is saved, nothing of the alarm is
    // saved: no S5F1 row, no Alarm event, no block, no hold. (The handler then tries again:
    // EquipmentHandlerRetryTests.)
    [Fact]
    public async Task R7_Alarm_WhenTheRunningLotChangesMeanwhile_SavesNothing()
    {
        await TrackInOnSpt02Async("L0005");
        var before = "";
        var probe = new SaveProbe(async () =>
        {
            await using (var other = database.CreateContext())
            {
                // L0005 has 24 wafers in the seed; the value must really change.
                var sameLot = await other.Lots.SingleAsync(l => l.LotNumber == "L0005");
                sameLot.WaferCount = 23;
                await other.SaveChangesAsync();
            }

            before = await _lots.ReadEverythingAsync();
        });

        await using var db = _lots.CreateContext(probe);
        var exception = await Assert.ThrowsAsync<DomainException>(() => new LotService(db, new RecordingGateway())
            .ReportAlarmAsync(SecsMessage.AlarmReport("SPT-02", "Chamber pressure high"), Spt02));

        Assert.Equal("This lot was changed by someone else. Reload and try again.", exception.Message);
        Assert.True(exception.IsConflict);
        Assert.Equal(before, await _lots.ReadEverythingAsync());
        Assert.Equal(LotStatus.InProcess, (await _lots.LoadLotAsync("L0005")).Status);
        Assert.False((await _lots.LoadMachineAsync("SPT-02")).NeedsCheck);
    }

    // Q13: the machine's role may report, but not create or track in, and people may not report.
    [Theory]
    [InlineData(UserRole.Operator)]
    [InlineData(UserRole.Engineer)]
    [InlineData(UserRole.Assistant)]
    public async Task R9_OnlyTheEquipmentRole_MayReportOrLog(UserRole role)
    {
        var actor = new Actor("someone", role, EventSource.Web);
        var lotId = await TrackInOnSpt02Async("L0005");
        var before = await _lots.ReadEverythingAsync();

        await using var db = database.CreateContext();
        var service = new LotService(db, new RecordingGateway());
        var report = await Assert.ThrowsAsync<DomainException>(
            () => service.ReportProcessCompleteAsync(SecsMessage.ProcessComplete("SPT-02", lotId, "L0005", 1000m), actor));
        var alarm = await Assert.ThrowsAsync<DomainException>(
            () => service.ReportAlarmAsync(SecsMessage.AlarmReport("SPT-02", "Chamber pressure high"), actor));
        var log = await Assert.ThrowsAsync<DomainException>(
            () => service.LogMessageAsync(SecsMessage.AlarmReport("SPT-02", "x"), MessageDirection.EquipmentToHost, actor));

        Assert.Equal($"The role {role} is not allowed to report the end of a run.", report.Message);
        Assert.Equal($"The role {role} is not allowed to report an alarm.", alarm.Message);
        Assert.Equal($"The role {role} is not allowed to log an equipment message.", log.Message);
        Assert.Equal(before, await _lots.ReadEverythingAsync());
    }

    // R9: simulator settings and alarms are engineer-only, checked in the service.
    [Theory]
    [InlineData(UserRole.Operator, EventSource.Web, " Switch the role at the top right.")]
    [InlineData(UserRole.Equipment, EventSource.Equipment, "")]
    [InlineData(UserRole.Assistant, EventSource.Mcp, "")]
    public async Task R9_SimulatorSettingsAndAlarms_AreRefusedForNonEngineers(UserRole role, EventSource source, string hint)
    {
        var state = new SimulatorState();
        await using var db = database.CreateContext();
        var service = new EquipmentService(db, state);
        var actor = new Actor("someone", role, source);

        var setting = await Assert.ThrowsAsync<DomainException>(
            () => service.SetNextResultAsync("SPT-02", SimulatedResult.OutOfSpec, actor));
        var alarm = await Assert.ThrowsAsync<DomainException>(() => service.SendAlarmAsync("SPT-02", actor));

        Assert.Equal("Only an engineer can change what the simulated machine measures next." + hint, setting.Message);
        Assert.Equal("Only an engineer can make the simulated machine send an alarm." + hint, alarm.Message);
        Assert.Equal(SimulatedResult.Normal, state.GetNextResult("SPT-02"));
        Assert.Empty(state.TakeAlarmRequests());
    }

    [Fact]
    public async Task R9_Engineer_ChangesTheSettingAndRequestsAnAlarm_OnlyOnASimulatedMachine()
    {
        var state = new SimulatorState();
        await using var db = database.CreateContext();
        var service = new EquipmentService(db, state);

        await service.SetNextResultAsync("SPT-02", SimulatedResult.Drift, Engineer);
        await service.SendAlarmAsync("SPT-02", Engineer);
        var realMachine = await Assert.ThrowsAsync<DomainException>(
            () => service.SetNextResultAsync("SPT-03", SimulatedResult.OutOfSpec, Engineer));
        var unknown = await Assert.ThrowsAsync<DomainException>(() => service.SendAlarmAsync("XYZ-99", Engineer));
        var notAResult = await Assert.ThrowsAsync<DomainException>(
            () => service.SetNextResultAsync("SPT-02", (SimulatedResult)7, Engineer));

        Assert.Equal(SimulatedResult.Drift, state.GetNextResult("SPT-02"));
        Assert.Equal(["SPT-02"], state.TakeAlarmRequests());
        Assert.Equal("SPT-03 is a real machine. Only a simulated machine has these controls.", realMachine.Message);
        Assert.Equal("There is no machine XYZ-99.", unknown.Message);
        Assert.Equal("Choose Normal, Drift or Out of spec.", notAResult.Message);
        Assert.Equal(SimulatedResult.Normal, state.GetNextResult("SPT-03"));
    }

    // Runs L0005 through step 10 and tracks it in on SPT-02. Returns the lot's Id.
    private async Task<int> TrackInOnSpt02Async(string lotNumber)
    {
        await _lots.RunStepAsync(lotNumber, 10, "SPT-01", 200m);
        await _lots.TrackInAsync(lotNumber, 20, "SPT-02");
        return (await _lots.LoadLotAsync(lotNumber)).Id;
    }

    private async Task<long> NextMessageIdAsync()
    {
        await using var db = database.CreateContext();
        return (await db.EquipmentMessages.MaxAsync(m => (long?)m.Id) ?? 0) + 1;
    }

    private async Task<List<EquipmentMessage>> ReadMessagesAsync(long firstId)
    {
        await using var db = database.CreateContext();
        return await db.EquipmentMessages.AsNoTracking().Where(m => m.Id >= firstId).OrderBy(m => m.Id).ToListAsync();
    }

    // Everything of ReadEverythingAsync except the message log, which these reports add to.
    private async Task<string> ReadLotsAndMachinesAsync()
    {
        var everything = (await _lots.ReadEverythingAsync()).Split(Environment.NewLine);
        return string.Join(Environment.NewLine, everything[0], everything[1], everything[2], everything[3], everything[5]);
    }

    private static string Code(EquipmentMessage message)
    {
        return $"S{message.Stream}F{message.Function}";
    }
}
