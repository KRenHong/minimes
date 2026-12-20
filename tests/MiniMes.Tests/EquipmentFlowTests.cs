using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MiniMes.Web.Domain;
using MiniMes.Web.Equipment;
using MiniMes.Web.Services;

namespace MiniMes.Tests;

// R13 and R14 end to end: the whole web app runs in the test (WebApplicationFactory, started by
// TestApp), with the real gateway, simulator and message handler, against MiniMes_Tests. A run takes
// a fraction of a second instead of 5. The tests wait for a condition with a time limit, never for a
// fixed time.
[Collection(DatabaseCollection.Name)]
public class EquipmentFlowTests(MesTestDatabase database) : IAsyncLifetime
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

    // R13 Normal: the lot moves on, tracked out by SPT-02 with source Equipment. Every message is
    // logged in order (R8), and the older history is unchanged.
    [Fact]
    public async Task R13_NormalRun_AdvancesTheLot_AsSpt02_WithEveryMessageInOrder()
    {
        await using var app = TestApp.Start(database, ShortRun);
        var historyBefore = await ReadHistoryAsync();
        var firstNewId = await TestApp.NextMessageIdAsync(database);

        var lotId = await StartRunOnSpt02Async(app, "L0005");
        await WaitForAcknowledgedReportAsync(firstNewId, lotId);

        var lot = await _lots.LoadLotAsync("L0005");
        Assert.Equal((LotStatus.Waiting, 30), (lot.Status, lot.CurrentStep?.Sequence));
        var trackOut = lot.Events.Last(e => e.Type == LotEventType.TrackOut);
        Assert.Equal(("SPT-02", EventSource.Equipment, MeasurementResult.Pass), (trackOut.UserName, trackOut.Source, trackOut.Result));
        Assert.NotNull(trackOut.Measurement);
        Assert.InRange(trackOut.Measurement.Value, 995.2m, 1004.8m);

        var messages = await TestApp.ReadMessagesAsync(database, firstNewId);
        Assert.Equal(["S2F41", "S2F42", "S6F11", "S6F12"], messages.Select(TestApp.Code));
        Assert.Equal(
            [MessageDirection.HostToEquipment, MessageDirection.EquipmentToHost, MessageDirection.EquipmentToHost, MessageDirection.HostToEquipment],
            messages.Select(m => m.Direction));
        Assert.All(messages, m => Assert.Equal(lotId, m.LotId));
        Assert.All(messages, m => Assert.Contains("\"lot\":\"L0005\"", m.Body));
        Assert.Equal("""{"lot":"L0005","recipe":"ALN-1000","version":2}""", messages[0].Body);
        Assert.Equal(trackOut.Measurement, JsonDocument.Parse(messages[2].Body).RootElement.GetProperty("measurement").GetDecimal());

        // R8: rows are only added. Everything that existed before is exactly as it was.
        var historyAfter = await ReadHistoryAsync();
        Assert.Equal(historyBefore.Messages, historyAfter.Messages.Take(historyBefore.Messages.Count));
        Assert.Equal(historyBefore.LotEvents, historyAfter.LotEvents.Take(historyBefore.LotEvents.Count));
    }

    // R13 Drift: inside spec but outside control limits, so a Warning without a hold (R4).
    [Fact]
    public async Task R13_DriftRun_GivesAWarningAndTheLotMovesOn()
    {
        await using var app = TestApp.Start(database, ShortRun);
        await SetNextResultAsync(app, SimulatedResult.Drift);
        var firstNewId = await TestApp.NextMessageIdAsync(database);

        var lotId = await StartRunOnSpt02Async(app, "L0005");
        await WaitForAcknowledgedReportAsync(firstNewId, lotId);

        var lot = await _lots.LoadLotAsync("L0005");
        var trackOut = lot.Events.Last(e => e.Type == LotEventType.TrackOut);
        Assert.Equal((MeasurementResult.Warning, 1009.75m), (trackOut.Result, trackOut.Measurement));
        Assert.Equal((LotStatus.Waiting, 30), (lot.Status, lot.CurrentStep?.Sequence));
        Assert.False((await _lots.LoadMachineAsync("SPT-02")).NeedsCheck);
    }

    // R13 OutOfSpec at step 20: 1030 nm, hold, containment of L0003 and L0004, SPT-02 blocked (R5).
    // After that one run the setting is Normal again.
    [Fact]
    public async Task R13_OutOfSpecRun_HoldsTheLot_ContainsL0003AndL0004_AndBlocksSpt02()
    {
        await using var app = TestApp.Start(database, ShortRun);
        await SetNextResultAsync(app, SimulatedResult.OutOfSpec);
        var firstNewId = await TestApp.NextMessageIdAsync(database);

        var lotId = await StartRunOnSpt02Async(app, "L0005");
        await WaitForAcknowledgedReportAsync(firstNewId, lotId);

        var lot = await _lots.LoadLotAsync("L0005");
        var trackOut = lot.Events.Last(e => e.Type == LotEventType.TrackOut);
        Assert.Equal((1030m, MeasurementResult.Fail, "SPT-02", EventSource.Equipment),
            (trackOut.Measurement, trackOut.Result, trackOut.UserName, trackOut.Source));
        Assert.Equal((LotStatus.OnHold, HoldKind.Fail, 20), (lot.Status, lot.HoldKind, lot.CurrentStep?.Sequence));

        foreach (var lotNumber in new[] { "L0003", "L0004" })
        {
            var contained = await _lots.LoadLotAsync(lotNumber);
            Assert.Equal((LotStatus.OnHold, HoldKind.Containment), (contained.Status, contained.HoldKind));
        }

        var machine = await _lots.LoadMachineAsync("SPT-02");
        Assert.True(machine.NeedsCheck);
        Assert.Equal(EquipmentEventType.Blocked, Assert.Single(machine.Events).Type);

        Assert.Equal(["S2F41", "S2F42", "S6F11", "S6F12"], (await TestApp.ReadMessagesAsync(database, firstNewId)).Select(TestApp.Code));
        Assert.Equal(SimulatedResult.Normal, app.Services.GetRequiredService<SimulatorState>().GetNextResult("SPT-02"));
    }

    // R14: an alarm during a run holds the lot (EquipmentAlarm) and blocks SPT-02. The run's late
    // S6F11 is still logged and acknowledged, but changes nothing (R13 last sentence).
    [Fact]
    public async Task R14_AlarmDuringARun_HoldsTheLot_AndTheLateS6F11ChangesNothing()
    {
        // A longer run, so the alarm surely comes while the lot is running.
        await using var app = TestApp.Start(database, runDelaySeconds: 2);
        var firstNewId = await TestApp.NextMessageIdAsync(database);

        var lotId = await StartRunOnSpt02Async(app, "L0005");
        await TestApp.WaitUntilAsync(async () => (await TestApp.ReadMessagesAsync(database, firstNewId)).Any(m => TestApp.Code(m) == "S2F42"), "S2F42 logged");

        await using (var scope = app.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<EquipmentService>().SendAlarmAsync("SPT-02", Engineer);
        }

        await WaitForAcknowledgedReportAsync(firstNewId, lotId);

        var lot = await _lots.LoadLotAsync("L0005");
        Assert.Equal((LotStatus.OnHold, HoldKind.EquipmentAlarm, 20), (lot.Status, lot.HoldKind, lot.CurrentStep?.Sequence));
        Assert.DoesNotContain(lot.Events, e => e.Type == LotEventType.TrackOut && e.RouteStepId == lot.CurrentStepId);
        Assert.Equal(LotEventType.Hold, lot.Events.Last().Type);

        var machine = await _lots.LoadMachineAsync("SPT-02");
        Assert.True(machine.NeedsCheck);
        Assert.Equal(EquipmentEventType.Alarm, Assert.Single(machine.Events).Type);

        var messages = await TestApp.ReadMessagesAsync(database, firstNewId);
        Assert.Equal(["S2F41", "S2F42", "S5F1", "S5F2", "S6F11", "S6F12"], messages.Select(TestApp.Code));
        Assert.Contains("Chamber pressure high", messages[2].Body);
        Assert.Equal(lotId, messages[4].LotId);

        // L0003 and L0004 are not contained: that is only for a failed measurement (R5).
        Assert.Equal(LotStatus.Waiting, (await _lots.LoadLotAsync("L0003")).Status);
    }

    // A message from an unknown machine or about an unknown lot is logged, not thrown, and the
    // handler goes on with the next message.
    [Fact]
    public async Task Handler_UnknownMachineOrLot_IsLogged_AndTheNextRunStillWorks()
    {
        await using var app = TestApp.Start(database, ShortRun);
        var gateway = app.Services.GetRequiredService<SimulatedEquipmentGateway>();
        var firstNewId = await TestApp.NextMessageIdAsync(database);

        await gateway.SendToHostAsync(SecsMessage.ProcessComplete("XYZ-99", null, "L0005", 1000m));
        await gateway.SendToHostAsync(SecsMessage.ProcessComplete("SPT-02", 999_999, "L9999", 1000m));
        await gateway.SendToHostAsync(new SecsMessage(6, 11, "ProcessComplete", "SPT-02", null, "not json"));

        // The handler takes one message at a time; the two acknowledgements mean all three are done.
        await TestApp.WaitUntilAsync(async () => (await TestApp.ReadMessagesAsync(database, firstNewId)).Count(m => TestApp.Code(m) == "S6F12") == 2, "two S6F12 logged");

        var lotId = await StartRunOnSpt02Async(app, "L0005");
        await WaitForAcknowledgedReportAsync(firstNewId, lotId);

        Assert.Equal(LotStatus.Waiting, (await _lots.LoadLotAsync("L0005")).Status);

        // The machine XYZ-99 does not exist, so its message cannot be stored; the app log has it.
        var messages = await TestApp.ReadMessagesAsync(database, firstNewId);
        Assert.Equal(["S6F11", "S6F12", "S6F11", "S6F12", "S2F41", "S2F42", "S6F11", "S6F12"], messages.Select(TestApp.Code));
        Assert.Null(messages[0].LotId);
        Assert.Contains("L9999", messages[0].Body);
        Assert.Equal("not json", messages[2].Body);
    }

    // R13: the simulator accepts only a start command for a lot in process with the recipe version it
    // was started with. Otherwise it sends no S2F42 and plans no run.
    [Fact]
    public async Task Simulator_StartCommandForALotThatDoesNotRunThatRecipe_IsNotAccepted()
    {
        await using var app = TestApp.Start(database, ShortRun);
        var gateway = app.Services.GetRequiredService<SimulatedEquipmentGateway>();
        var firstNewId = await TestApp.NextMessageIdAsync(database);
        var l0004 = await _lots.LoadLotAsync("L0004");

        // L0004 runs at step 30 on TRM-01, with the step 30 recipe, not ALN-1000 v2.
        await gateway.SendAsync(SecsMessage.Start("SPT-02", l0004.Id, "L0004", "ALN-1000", 2));
        var lotId = await StartRunOnSpt02Async(app, "L0005");
        await WaitForAcknowledgedReportAsync(firstNewId, lotId);

        // The simulator takes commands in order, so the first one was handled before L0005's run.
        var messages = await TestApp.ReadMessagesAsync(database, firstNewId);
        Assert.Equal(["S2F41", "S2F42", "S6F11", "S6F12"], messages.Select(TestApp.Code));
        Assert.All(messages, m => Assert.Equal(lotId, m.LotId));
        Assert.Equal(LotStatus.InProcess, (await _lots.LoadLotAsync("L0004")).Status);
        Assert.Empty(app.Services.GetRequiredService<SimulatorState>().GetPendingRuns());
    }

    // R5 vs R14: Tools & SPC lists completed lots to review only after a failed measurement. After
    // an alarm it gives the alarm as the reason and no list (L0001 ran on SPT-02 and would be in it).
    [Fact]
    public async Task ToolsPage_AfterAnAlarm_ListsNoLotsToReview()
    {
        await using var app = TestApp.Start(database, ShortRun);
        var firstNewId = await TestApp.NextMessageIdAsync(database);
        await using (var scope = app.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<EquipmentService>().SendAlarmAsync("SPT-02", Engineer);
        }

        await TestApp.WaitForMessageAsync(database, firstNewId, "S5F2");
        var tools = PageClient.Decoded(await new PageClient(app).GetAsync("/Tools"));

        Assert.Contains("SPT-02</strong> is blocked after an equipment alarm (S5F1).", tools);
        Assert.Contains("Alarm (S5F1): Chamber pressure high", tools);
        Assert.DoesNotContain("need a review", tools);
    }

    // R13: while L0005 runs on SPT-02 the Lots page reloads itself, but not while a form for another lot
    // is open (track-in of L0003, track-out of L0004 on TRM-01), so nothing typed is lost.
    [Fact]
    public async Task LotsPage_WhileSpt02Runs_ReloadsButNotWithAnOpenForm()
    {
        // A run that does not end during the test.
        await using var app = TestApp.Start(database, runDelaySeconds: 600);
        await StartRunOnSpt02Async(app, "L0005");
        var client = app.CreateClient();
        const string Refresh = "<meta http-equiv=\"refresh\"";

        Assert.Contains(Refresh, await client.GetStringAsync("/Lots"));
        Assert.Contains(Refresh, await client.GetStringAsync("/Lots?lot=L0005&panel=out"));

        var trackInPanel = await client.GetStringAsync("/Lots?lot=L0003&panel=in");
        Assert.Contains("id=\"track-in\"", trackInPanel);
        Assert.DoesNotContain(Refresh, trackInPanel);

        var trackOutPanel = await client.GetStringAsync("/Lots?lot=L0004&panel=out");
        Assert.Contains("id=\"track-out\"", trackOutPanel);
        Assert.DoesNotContain(Refresh, trackOutPanel);
    }

    // The banner after an action stays readable: that page waits 6 seconds before it reloads, the
    // next one 2 seconds again.
    [Fact]
    public async Task EquipmentPage_AfterAnAction_ReloadsLater_SoTheBannerCanBeRead()
    {
        await using var app = TestApp.Start(database, ShortRun);
        var page = new PageClient(app);
        await page.SwitchRoleAsync("Engineer");
        await page.GetAsync("/Equipment");

        var answer = await page.PostAsync("/Equipment?handler=NextResult",
            new Dictionary<string, string> { ["machineCode"] = "SPT-02", ["result"] = "Drift" });

        Assert.Contains("The next run on SPT-02 will give: Drift.", PageClient.Decoded(answer));
        Assert.Contains("<meta http-equiv=\"refresh\" content=\"6\" />", answer);
        Assert.Contains("<meta http-equiv=\"refresh\" content=\"2\" />", await page.GetAsync("/Equipment"));
    }

    // R13 on the pages: while SPT-02 runs a lot, the Lots page shows no measurement input and
    // reloads itself; the Equipment page shows the run and the messages.
    [Fact]
    public async Task Pages_WhileSpt02Runs_ShowTheWaitingPanelAndTheMessages()
    {
        // A run that does not end during the test.
        await using var app = TestApp.Start(database, runDelaySeconds: 600);
        var firstNewId = await TestApp.NextMessageIdAsync(database);
        var lotId = await StartRunOnSpt02Async(app, "L0005");
        await TestApp.WaitUntilAsync(async () => (await TestApp.ReadMessagesAsync(database, firstNewId)).Any(m => TestApp.Code(m) == "S2F42"), "S2F42 logged");
        var client = app.CreateClient();

        // Razor writes "→" as "&#x2192;" in the HTML. HtmlDecode turns it back into the text a person sees.
        var lots = WebUtility.HtmlDecode(await client.GetStringAsync("/Lots?lot=L0005&panel=out"));
        var equipment = WebUtility.HtmlDecode(await client.GetStringAsync("/Equipment"));

        Assert.Contains("Waiting for SPT-02 to report (S6F11)…", lots);
        Assert.DoesNotContain("id=\"measurement\"", lots);
        Assert.Contains("<meta http-equiv=\"refresh\" content=\"2\" />", lots);

        Assert.Contains("Processing L0005", equipment);
        Assert.Contains("S2F41", equipment);
        Assert.Contains("SPT-02 → MES", equipment);
        Assert.Contains("Send alarm (S5F1)", equipment);
        Assert.Equal(lotId, (await TestApp.ReadMessagesAsync(database, firstNewId))[0].LotId);
    }

    // Step 10 on SPT-01 by hand, then the track-in at step 20 on SPT-02 through the app's own
    // LotService, so the start command goes to the app's simulator. Returns the lot's Id.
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

    // The handler stores S6F12 last, after the S6F11 and everything it caused were saved.
    private Task WaitForAcknowledgedReportAsync(long firstNewId, int lotId)
    {
        return TestApp.WaitUntilAsync(
            async () => (await TestApp.ReadMessagesAsync(database, firstNewId)).Any(m => TestApp.Code(m) == "S6F12" && m.LotId == lotId),
            "S6F12 for the lot logged");
    }

    // Every message and lot event as JSON text, one per row, in the order they were added.
    private async Task<(List<string> Messages, List<string> LotEvents)> ReadHistoryAsync()
    {
        await using var db = database.CreateContext();
        var messages = await db.EquipmentMessages.AsNoTracking().OrderBy(m => m.Id).ToListAsync();
        var lotEvents = await db.LotEvents.AsNoTracking().OrderBy(e => e.Id).ToListAsync();
        return (messages.Select(m => JsonSerializer.Serialize(m)).ToList(), lotEvents.Select(e => JsonSerializer.Serialize(e)).ToList());
    }
}
