using MiniMes.Web.Domain;
using MiniMes.Web.Equipment;
using MiniMes.Web.Services;

namespace MiniMes.Tests;

// R10 (Q13): the role Assistant, which every MCP tool acts as, may only place a manual hold and
// create a disposition request. Every other write method of every service refuses it, and the
// refusal saves nothing. The services check this, not the MCP layer, so no tool can go around it.
[Collection(DatabaseCollection.Name)]
public class AssistantRoleTests(MesTestDatabase database) : IAsyncLifetime
{
    private static readonly Actor Assistant = new("ai-assistant", UserRole.Assistant, EventSource.Mcp);

    private readonly LotServiceCalls _calls = new(database);

    public Task InitializeAsync()
    {
        return database.ResetAsync();
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    [Theory]
    [InlineData("create lot", "The role Assistant is not allowed to create a lot.")]
    [InlineData("track in", "The role Assistant is not allowed to track a lot in.")]
    [InlineData("track out", "The role Assistant is not allowed to track a lot out.")]
    [InlineData("report process complete", "The role Assistant is not allowed to report the end of a run.")]
    [InlineData("report alarm", "The role Assistant is not allowed to report an alarm.")]
    [InlineData("log message", "The role Assistant is not allowed to log an equipment message.")]
    [InlineData("decide", "Only an engineer can release, rework or scrap a held lot.")]
    [InlineData("approve", "Only an engineer can approve an AI request.")]
    [InlineData("reject", "Only an engineer can reject an AI request.")]
    [InlineData("clear machine", "Only an engineer can clear a machine.")]
    [InlineData("add step", "Only an engineer can add a step.")]
    [InlineData("rename step", "Only an engineer can rename a step.")]
    [InlineData("create version", "Only an engineer can create a recipe version.")]
    [InlineData("activate version", "Only an engineer can activate a recipe version.")]
    [InlineData("qualification", "Only an engineer can change the machine qualification.")]
    [InlineData("next result", "Only an engineer can change what the simulated machine measures next.")]
    [InlineData("alarm", "Only an engineer can make the simulated machine send an alarm.")]
    public async Task R10_Assistant_IsRefusedForEverythingElse_AndNothingIsSaved(string action, string message)
    {
        // A failed lot and a pending request, so each action has something real to act on.
        await _calls.RunStepAsync("L0005", 10, "SPT-01", 200m);
        await _calls.RunStepAsync("L0005", 20, "SPT-02", 1030m);
        var requestId = await RequestAsync("L0005");
        var before = await _calls.ReadEverythingAsync();
        var simulator = new SimulatorState();

        var exception = await Assert.ThrowsAsync<DomainException>(() => DoAsync(action, requestId, simulator));

        // No hint about the role switch: the AI has none (EngineerCheck).
        Assert.Equal(message, exception.Message);
        Assert.Equal(before, await _calls.ReadEverythingAsync());
        Assert.Equal(SimulatedResult.Normal, simulator.GetNextResult("SPT-02"));
        Assert.Empty(simulator.TakeAlarmRequests());
    }

    // The two things the assistant may do, saved under its own name and source.
    [Fact]
    public async Task R10_Assistant_MayHoldALot_AndRequestADisposition()
    {
        await using (var db = database.CreateContext())
        {
            await new LotService(db, new RecordingGateway()).HoldLotAsync("L0003", "Check SPT-02 first.", Assistant);
        }

        var requestId = await RequestAsync("L0003");

        var lot = await _calls.LoadLotAsync("L0003");
        Assert.Equal((LotStatus.OnHold, HoldKind.Manual, "Check SPT-02 first."), (lot.Status, lot.HoldKind, lot.HoldReason));
        Assert.Equal(
            [(LotEventType.Hold, "ai-assistant", EventSource.Mcp), (LotEventType.DispositionRequested, "ai-assistant", EventSource.Mcp)],
            lot.Events.TakeLast(2).Select(e => (e.Type, e.UserName, e.Source)));
        Assert.True(requestId > 0);
    }

    // R9: an engineer may do everything, so a manual hold too. An operator and a machine may not.
    [Theory]
    [InlineData(UserRole.Engineer, true)]
    [InlineData(UserRole.Operator, false)]
    [InlineData(UserRole.Equipment, false)]
    public async Task R9_ManualHold_OnlyAssistantAndEngineer(UserRole role, bool allowed)
    {
        var actor = role switch
        {
            UserRole.Engineer => new Actor("eng.tan", role, EventSource.Web),
            UserRole.Operator => new Actor("op.lim", role, EventSource.Web),
            _ => new Actor("SPT-02", role, EventSource.Equipment)
        };
        var before = await _calls.ReadEverythingAsync();
        await using var db = database.CreateContext();
        var service = new LotService(db, new RecordingGateway());

        if (allowed)
        {
            await service.HoldLotAsync("L0003", "Engineer stops it.", actor);
            var hold = (await _calls.LoadLotAsync("L0003")).Events.Last();
            Assert.Equal((LotEventType.Hold, "eng.tan", EventSource.Web), (hold.Type, hold.UserName, hold.Source));
            return;
        }

        var exception = await Assert.ThrowsAsync<DomainException>(() => service.HoldLotAsync("L0003", "No.", actor));
        Assert.Equal($"The role {role} is not allowed to put a lot on hold.", exception.Message);
        Assert.Equal(before, await _calls.ReadEverythingAsync());
    }

    private async Task<int> RequestAsync(string lotNumber)
    {
        await using var db = database.CreateContext();
        var request = await new LotService(db, new RecordingGateway())
            .RequestDispositionAsync(lotNumber, DispositionAction.Release, "Please check.", Assistant);
        return request.Id;
    }

    // Each call would work for the role that is allowed to do it.
    private async Task DoAsync(string action, int requestId, SimulatorState simulator)
    {
        var lot = await _calls.LoadLotAsync("L0005");
        await using var db = database.CreateContext();
        var lots = new LotService(db, new RecordingGateway());
        var masterData = new MasterDataService(db);
        var equipment = new EquipmentService(db, simulator);

        switch (action)
        {
            case "create lot":
                await lots.CreateLotAsync(25, Assistant);
                break;
            case "track in":
                await lots.TrackInAsync("L0003", 30, "LTH-01", (await _calls.LoadLotAsync("L0003")).RowVersion, Assistant);
                break;
            case "track out":
                await lots.TrackOutAsync("L0004", 2600m, (await _calls.LoadLotAsync("L0004")).RowVersion, Assistant);
                break;
            case "report process complete":
                await lots.ReportProcessCompleteAsync(SecsMessage.ProcessComplete("SPT-02", lot.Id, "L0005", 1000m), Assistant);
                break;
            case "report alarm":
                await lots.ReportAlarmAsync(SecsMessage.AlarmReport("SPT-02", "Chamber pressure high"), Assistant);
                break;
            case "log message":
                await lots.LogMessageAsync(SecsMessage.ProcessComplete("SPT-02", lot.Id, "L0005", 1000m), MessageDirection.EquipmentToHost, Assistant);
                break;
            case "decide":
                await lots.DecideAsync("L0005", DispositionAction.Release, "Fine", lot.RowVersion, Assistant);
                break;
            case "approve":
                await lots.ApproveRequestAsync(requestId, lot.RowVersion, Assistant);
                break;
            case "reject":
                await lots.RejectRequestAsync(requestId, lot.RowVersion, Assistant);
                break;
            case "clear machine":
                await lots.ClearMachineAsync("SPT-02", "Checked", Assistant);
                break;
            case "add step":
                await masterData.AddStepAsync(new NewStep(60, "Dicing", "Dicing", "DICE-1", "Kerf width", "µm", 1m, 2m, 3m, 4m, 5m), Assistant);
                break;
            case "rename step":
                await masterData.RenameStepAsync(20, "Renamed", "Renamed", Assistant);
                break;
            case "create version":
                await masterData.CreateVersionAsync(20, 988m, 994m, 1000m, 1006m, 1012m, Assistant);
                break;
            case "activate version":
                await masterData.ActivateVersionAsync(20, 1, Assistant);
                break;
            case "qualification":
                await masterData.SaveQualificationsAsync([new MachineStep("SPT-01", 20)], Assistant);
                break;
            case "next result":
                await equipment.SetNextResultAsync("SPT-02", SimulatedResult.OutOfSpec, Assistant);
                break;
            case "alarm":
                await equipment.SendAlarmAsync("SPT-02", Assistant);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(action));
        }
    }
}
