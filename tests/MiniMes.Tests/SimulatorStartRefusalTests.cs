using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using MiniMes.Web.Equipment;
using MiniMes.Web.Services;
using MiniMes.Web.Domain;

namespace MiniMes.Tests;

// R13, PLAN section 9: the simulator answers S2F42 and plans a run only for a start command it can
// run. A command it cannot run gets no S2F42, leaves nothing in its pending runs, and does not use up
// the next-result setting (no run happened). The whole app runs (TestApp) against MiniMes_Tests.
//
// Order is the barrier: the simulator reads commands one at a time. The bad command is sent first,
// then L0005 is tracked in on SPT-02. When L0005's S2F42 is stored, the bad command was handled.
// The lots in the bad commands (L0003 Waiting, L0004 InProcess on TRM-01) do not change meanwhile.
[Collection(DatabaseCollection.Name)]
public class SimulatorStartRefusalTests(MesTestDatabase database) : IAsyncLifetime
{
    // A run that does not finish during the test, so the planned run stays in the pending list.
    private const double EndlessRun = 600;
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

    [Theory]
    [InlineData("unknown lot")]
    [InlineData("no lot id")]
    [InlineData("lot number does not match the id")]
    [InlineData("lot is not in process")]
    [InlineData("recipe of another step")]
    [InlineData("version the lot did not start with")]
    [InlineData("no version in the body")]
    [InlineData("body is not JSON")]
    public async Task R13_StartCommandTheSimulatorCannotRun_GetsNoS2F42_AndPlansNoRun(string badCase)
    {
        var l0003 = await _lots.LoadLotAsync("L0003");
        var l0004 = await _lots.LoadLotAsync("L0004");
        var bad = badCase switch
        {
            "unknown lot" => SecsMessage.Start("SPT-02", 999_999, "L9999", "TRIM-2600", 1),
            "no lot id" => new SecsMessage(2, 41, "Start", "SPT-02", null, """{"lot":"L0004","recipe":"TRIM-2600","version":1}"""),
            "lot number does not match the id" => SecsMessage.Start("SPT-02", l0004.Id, "L0003", "TRIM-2600", 1),
            "lot is not in process" => SecsMessage.Start("SPT-02", l0003.Id, "L0003", "TE-PATTERN", 1),
            "recipe of another step" => SecsMessage.Start("SPT-02", l0004.Id, "L0004", "ALN-1000", 2),
            "version the lot did not start with" => SecsMessage.Start("SPT-02", l0004.Id, "L0004", "TRIM-2600", 2),
            "no version in the body" => new SecsMessage(2, 41, "Start", "SPT-02", l0004.Id, """{"lot":"L0004","recipe":"TRIM-2600"}"""),
            "body is not JSON" => new SecsMessage(2, 41, "Start", "SPT-02", l0004.Id, "not json"),
            _ => throw new ArgumentOutOfRangeException(nameof(badCase))
        };

        await RefusedCommandLeavesOnlyL0005sRunAsync(bad);
    }

    // R13, R3: L0004 really is in process with TRIM-2600 v1, but on TRM-01, not on SPT-02. SPT-02
    // cannot run a lot that is on another machine.
    [Fact]
    public async Task R13_StartCommandForALotThatRunsOnAnotherMachine_GetsNoS2F42_AndPlansNoRun()
    {
        var l0004 = await _lots.LoadLotAsync("L0004");

        await RefusedCommandLeavesOnlyL0005sRunAsync(SecsMessage.Start("SPT-02", l0004.Id, "L0004", "TRIM-2600", 1));
    }

    private async Task RefusedCommandLeavesOnlyL0005sRunAsync(SecsMessage bad)
    {
        await using var app = TestApp.Start(database, EndlessRun);
        var gateway = app.Services.GetRequiredService<SimulatedEquipmentGateway>();
        var state = app.Services.GetRequiredService<SimulatorState>();
        await using (var scope = app.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<EquipmentService>().SetNextResultAsync("SPT-02", SimulatedResult.OutOfSpec, Engineer);
        }

        await _lots.RunStepAsync("L0005", 10, "SPT-01", 200m);
        var firstNewId = await TestApp.NextMessageIdAsync(database);

        await gateway.SendAsync(bad);
        var lotId = await TrackInOnSpt02Async(app, "L0005");
        await TestApp.WaitUntilAsync(
            async () => (await TestApp.ReadMessagesAsync(database, firstNewId)).Any(m => TestApp.Code(m) == "S2F42" && m.LotId == lotId),
            "S2F42 for L0005 logged");

        var messages = await TestApp.ReadMessagesAsync(database, firstNewId);
        Assert.Equal(["S2F41", "S2F42"], messages.Select(TestApp.Code));
        Assert.All(messages, m => Assert.Equal(lotId, m.LotId));

        // Only L0005's run is planned, and it got the Out of spec setting: the bad command did not use it.
        var run = Assert.Single(state.GetPendingRuns());
        Assert.Equal(("SPT-02", lotId, "L0005", 1030m), (run.MachineCode, run.LotId, run.LotNumber, run.Measurement));
        Assert.Equal(SimulatedResult.Normal, state.GetNextResult("SPT-02"));

        // The lots in the bad commands are untouched.
        Assert.Equal(LotStatus.Waiting, (await _lots.LoadLotAsync("L0003")).Status);
        Assert.Equal(LotStatus.InProcess, (await _lots.LoadLotAsync("L0004")).Status);
    }

    // The track-in at step 20 goes through the app's own LotService, so the S2F41 reaches the app's
    // simulator. Returns the lot's Id.
    private async Task<int> TrackInOnSpt02Async(WebApplicationFactory<Program> app, string lotNumber)
    {
        var lot = await _lots.LoadLotAsync(lotNumber);
        await using var scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<LotService>()
            .TrackInAsync(lotNumber, 20, "SPT-02", lot.RowVersion, LotServiceCalls.Operator);
        return lot.Id;
    }
}
