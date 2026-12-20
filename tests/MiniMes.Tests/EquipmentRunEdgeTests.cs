using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MiniMes.Web.Domain;
using MiniMes.Web.Equipment;
using MiniMes.Web.Services;

namespace MiniMes.Tests;

// Tester's edge cases for R13 and R14 end to end: the real app, gateway, simulator and handler, with
// a short run. EquipmentFlowTests has the main paths; these are the cases around them.
[Collection(DatabaseCollection.Name)]
public class EquipmentRunEdgeTests(MesTestDatabase database) : IAsyncLifetime
{
    private const double ShortRun = 0.3;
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

    // R13: "After one run the setting goes back to Normal", proven with a second real run, not only
    // by reading the setting. The first run's S6F11 carries exactly 1030 (step 20, OutOfSpec).
    [Fact]
    public async Task R13_OutOfSpecSetting_IsUsedForOneRun_TheNextRealRunIsNormalAgain()
    {
        await using var app = TestApp.Start(database, ShortRun);
        await SetNextResultAsync(app, SimulatedResult.OutOfSpec);
        var firstNewId = await TestApp.NextMessageIdAsync(database);

        var firstLotId = await StartRunOnSpt02Async(app, "L0005");
        await WaitForAcknowledgedReportAsync(firstNewId, firstLotId);

        var firstReport = (await TestApp.ReadMessagesAsync(database, firstNewId)).Single(m => TestApp.Code(m) == "S6F11");
        Assert.Equal(1030m, JsonDocument.Parse(firstReport.Body).RootElement.GetProperty("measurement").GetDecimal());
        Assert.Equal(LotStatus.OnHold, (await _lots.LoadLotAsync("L0005")).Status);

        // R12: an engineer clears SPT-02, then a new lot (it never ran on SPT-02, so it was not contained).
        await using (var scope = app.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<LotService>().ClearMachineAsync("SPT-02", "Target replaced", Engineer);
        }

        var secondLot = await _lots.CreateLotAsync(25);
        var secondNewId = await TestApp.NextMessageIdAsync(database);
        var secondLotId = await StartRunOnSpt02Async(app, secondLot);
        await WaitForAcknowledgedReportAsync(secondNewId, secondLotId);

        var lot = await _lots.LoadLotAsync(secondLot);
        var trackOut = lot.Events.Last(e => e.Type == LotEventType.TrackOut);
        Assert.Equal((MeasurementResult.Pass, "SPT-02", EventSource.Equipment), (trackOut.Result, trackOut.UserName, trackOut.Source));

        // R13 Normal: inside the control limits 992-1008 of ALN-1000 v2.
        Assert.InRange(trackOut.Measurement!.Value, 992m, 1008m);
        Assert.Equal((LotStatus.Waiting, 30), (lot.Status, lot.CurrentStep?.Sequence));
        Assert.False((await _lots.LoadMachineAsync("SPT-02")).NeedsCheck);
        Assert.Equal(SimulatedResult.Normal, app.Services.GetRequiredService<SimulatorState>().GetNextResult("SPT-02"));
    }

    // R14 with no lot running: S5F1 then S5F2, SPT-02 blocked with an Alarm event, no lot touched
    // (L0004 runs on TRM-01 and goes on). R8: older messages and machine events stay as they were.
    // R12: after a check a new run on SPT-02 works again.
    [Fact]
    public async Task R14_AlarmWithNoLotRunning_BlocksSpt02_HoldsNoLot_AndAfterClearingANewRunWorks()
    {
        await using var app = TestApp.Start(database, ShortRun);
        var lotsBefore = await ReadLotsAsync();
        var historyBefore = await ReadMessageAndMachineHistoryAsync();
        var firstNewId = await TestApp.NextMessageIdAsync(database);

        await using (var scope = app.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<EquipmentService>().SendAlarmAsync("SPT-02", Engineer);
        }

        await TestApp.WaitForMessageAsync(database, firstNewId, "S5F2");

        var messages = await TestApp.ReadMessagesAsync(database, firstNewId);
        Assert.Equal(["S5F1", "S5F2"], messages.Select(TestApp.Code));
        Assert.Equal([MessageDirection.EquipmentToHost, MessageDirection.HostToEquipment], messages.Select(m => m.Direction));
        Assert.All(messages, m => Assert.Null(m.LotId));
        Assert.All(messages, m => Assert.Contains("Chamber pressure high", m.Body));

        var machine = await _lots.LoadMachineAsync("SPT-02");
        Assert.True(machine.NeedsCheck);
        var alarm = Assert.Single(machine.Events);
        Assert.Equal((EquipmentEventType.Alarm, "SPT-02"), (alarm.Type, alarm.UserName));
        Assert.Contains("Chamber pressure high", alarm.Comment);

        // No lot changed, not even its RowVersion.
        Assert.Equal(lotsBefore, await ReadLotsAsync());
        var l0004 = await _lots.LoadLotAsync("L0004");
        Assert.Equal((LotStatus.InProcess, "TRM-01"), (l0004.Status, l0004.CurrentEquipment?.Code));

        // R2: a blocked machine takes no lot.
        await _lots.RunStepAsync("L0005", 10, "SPT-01", 200m);
        var refused = await Assert.ThrowsAsync<DomainException>(() => _lots.TrackInAsync("L0005", 20, "SPT-02"));
        Assert.Contains("SPT-02 is blocked", refused.Message);

        await using (var scope = app.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<LotService>().ClearMachineAsync("SPT-02", "Pressure sensor checked", Engineer);
        }

        var runId = await TestApp.NextMessageIdAsync(database);
        var lot = await _lots.LoadLotAsync("L0005");
        await using (var scope = app.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<LotService>()
                .TrackInAsync("L0005", 20, "SPT-02", lot.RowVersion, LotServiceCalls.Operator);
        }

        await WaitForAcknowledgedReportAsync(runId, lot.Id);
        var afterRun = await _lots.LoadLotAsync("L0005");
        Assert.Equal((LotStatus.Waiting, 30), (afterRun.Status, afterRun.CurrentStep?.Sequence));

        // R8: what existed before the alarm is unchanged; the new rows came after it.
        var historyAfter = await ReadMessageAndMachineHistoryAsync();
        Assert.Equal(historyBefore.Messages, historyAfter.Messages.Take(historyBefore.Messages.Count));
        Assert.Equal(historyBefore.MachineEvents, historyAfter.MachineEvents.Take(historyBefore.MachineEvents.Count));
        Assert.Equal(
            [EquipmentEventType.Alarm, EquipmentEventType.Cleared],
            (await _lots.LoadMachineAsync("SPT-02")).Events.OrderBy(e => e.Id).Select(e => e.Type));
    }

    // R14 + R13 last sentence: after the alarm hold, the late S6F11 changes nothing at all. The whole
    // database except the message log is compared between "after S5F2" and "after the late S6F12".
    // Only the lot on SPT-02 is held; L0004 on TRM-01 goes on.
    [Fact]
    public async Task R14_AlarmDuringARun_TheLateS6F11ChangesNoRowAtAll_AndOnlyTheLotOnSpt02IsHeld()
    {
        // Long enough that the alarm surely comes during the run.
        await using var app = TestApp.Start(database, runDelaySeconds: 3);
        var firstNewId = await TestApp.NextMessageIdAsync(database);
        var lotId = await StartRunOnSpt02Async(app, "L0005");
        await TestApp.WaitForMessageAsync(database, firstNewId, "S2F42");
        var l0004Before = await ReadLotAsync("L0004");

        await using (var scope = app.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<EquipmentService>().SendAlarmAsync("SPT-02", Engineer);
        }

        await TestApp.WaitForMessageAsync(database, firstNewId, "S5F2");
        var afterAlarm = await ReadEverythingButMessagesAsync();

        await WaitForAcknowledgedReportAsync(firstNewId, lotId);

        Assert.Equal(afterAlarm, await ReadEverythingButMessagesAsync());

        var messages = await TestApp.ReadMessagesAsync(database, firstNewId);
        Assert.Equal(["S2F41", "S2F42", "S5F1", "S5F2", "S6F11", "S6F12"], messages.Select(TestApp.Code));
        var lateReport = messages[4];
        Assert.Equal((MessageDirection.EquipmentToHost, (int?)lotId), (lateReport.Direction, lateReport.LotId));
        Assert.True(JsonDocument.Parse(lateReport.Body).RootElement.TryGetProperty("measurement", out _));

        var lot = await _lots.LoadLotAsync("L0005");
        Assert.Equal((LotStatus.OnHold, HoldKind.EquipmentAlarm), (lot.Status, lot.HoldKind));
        Assert.Null(lot.CurrentEquipmentId);
        Assert.Equal(l0004Before, await ReadLotAsync("L0004"));
    }

    // R13 last sentence through the handler: an S6F11 from SPT-02 about a lot that is not in process
    // on SPT-02 (L0004 runs on TRM-01; L0001 is Completed) is logged and acknowledged, and changes
    // nothing, even with a measurement that would be a Fail. SPT-02 stays unblocked.
    [Fact]
    public async Task R13_S6F11_ForALotOnAnotherMachineOrACompletedLot_IsLoggedAndChangesNothing()
    {
        await using var app = TestApp.Start(database, ShortRun);
        var gateway = app.Services.GetRequiredService<SimulatedEquipmentGateway>();
        var before = await ReadEverythingButMessagesAsync();
        var firstNewId = await TestApp.NextMessageIdAsync(database);
        var l0004 = await _lots.LoadLotAsync("L0004");
        var l0001 = await _lots.LoadLotAsync("L0001");

        await gateway.SendToHostAsync(SecsMessage.ProcessComplete("SPT-02", l0004.Id, "L0004", 1030m));
        await gateway.SendToHostAsync(SecsMessage.ProcessComplete("SPT-02", l0001.Id, "L0001", 1030m));
        await TestApp.WaitForMessageAsync(database, firstNewId, "S6F12", count: 2);

        Assert.Equal(before, await ReadEverythingButMessagesAsync());
        var messages = await TestApp.ReadMessagesAsync(database, firstNewId);
        Assert.Equal(["S6F11", "S6F12", "S6F11", "S6F12"], messages.Select(TestApp.Code));
        Assert.Equal([l0004.Id, l0004.Id, l0001.Id, l0001.Id], messages.Select(m => m.LotId ?? 0));
        Assert.False((await _lots.LoadMachineAsync("SPT-02")).NeedsCheck);
    }

    // Step 10 on SPT-01 by hand, then the track-in at step 20 on SPT-02 through the app's own
    // LotService, so the start command reaches the app's simulator. Returns the lot's Id.
    private async Task<int> StartRunOnSpt02Async(WebApplicationFactory<Program> app, string lotNumber)
    {
        await _lots.RunStepAsync(lotNumber, 10, "SPT-01", 200m);
        var lot = await _lots.LoadLotAsync(lotNumber);

        await using var scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<LotService>()
            .TrackInAsync(lotNumber, 20, "SPT-02", lot.RowVersion, LotServiceCalls.Operator);
        return lot.Id;
    }

    private static async Task SetNextResultAsync(WebApplicationFactory<Program> app, SimulatedResult result)
    {
        await using var scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<EquipmentService>().SetNextResultAsync("SPT-02", result, Engineer);
    }

    // The handler stores S6F12 last, after the S6F11 and everything it caused.
    private Task WaitForAcknowledgedReportAsync(long firstNewId, int lotId)
    {
        return TestApp.WaitUntilAsync(
            async () => (await TestApp.ReadMessagesAsync(database, firstNewId)).Any(m => TestApp.Code(m) == "S6F12" && m.LotId == lotId),
            "S6F12 for the lot logged");
    }

    private async Task<string> ReadLotsAsync()
    {
        await using var db = database.CreateContext();
        return JsonSerializer.Serialize(await db.Lots.AsNoTracking().OrderBy(l => l.Id).ToListAsync());
    }

    private async Task<string> ReadLotAsync(string lotNumber)
    {
        await using var db = database.CreateContext();
        var lot = await db.Lots.AsNoTracking().SingleAsync(l => l.LotNumber == lotNumber);
        var events = await db.LotEvents.AsNoTracking().Where(e => e.LotId == lot.Id).OrderBy(e => e.Id).ToListAsync();
        return JsonSerializer.Serialize(lot) + JsonSerializer.Serialize(events);
    }

    // Lots, lot events, machines, machine events and requests: everything but the message log.
    private async Task<string> ReadEverythingButMessagesAsync()
    {
        var everything = (await _lots.ReadEverythingAsync()).Split(Environment.NewLine);
        return string.Join(Environment.NewLine, everything[0], everything[1], everything[2], everything[3], everything[5]);
    }

    private async Task<(List<string> Messages, List<string> MachineEvents)> ReadMessageAndMachineHistoryAsync()
    {
        await using var db = database.CreateContext();
        var messages = await db.EquipmentMessages.AsNoTracking().OrderBy(m => m.Id).ToListAsync();
        var machineEvents = await db.EquipmentEvents.AsNoTracking().OrderBy(e => e.Id).ToListAsync();
        return (messages.Select(m => JsonSerializer.Serialize(m)).ToList(), machineEvents.Select(e => JsonSerializer.Serialize(e)).ToList());
    }
}
