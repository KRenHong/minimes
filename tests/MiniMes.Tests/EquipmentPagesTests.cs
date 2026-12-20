using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using MiniMes.Web.Domain;
using MiniMes.Web.Equipment;
using MiniMes.Web.Services;

namespace MiniMes.Tests;

// Tester's page tests for Task 06: the running app answers real HTTP requests, with cookies and
// antiforgery tokens, like a browser. A "hand-made POST" sends fields that the page does not offer.
[Collection(DatabaseCollection.Name)]
public class EquipmentPagesTests(MesTestDatabase database) : IAsyncLifetime
{
    private const double ShortRun = 0.3;

    // A run that does not finish during the test.
    private const double EndlessRun = 600;

    private const string RefreshMeta = "<meta http-equiv=\"refresh\" content=\"2\" />";
    private const string R3Message = "SPT-02 reports the measurement itself (S6F11). It cannot be entered by hand. Wait for the machine to report.";

    private readonly LotServiceCalls _lots = new(database);

    public Task InitializeAsync()
    {
        return database.ResetAsync();
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    // R3 (Q6): neither an operator nor an engineer can track out a lot on SPT-02 by posting a
    // measurement to the Lots page. The panel shows the waiting text, no input, and the page reloads.
    [Theory]
    [InlineData("Operator")]
    [InlineData("Engineer")]
    public async Task R3_LotsPage_HandMadeTrackOutPost_OnSpt02_IsRefusedAndChangesNothing(string role)
    {
        await using var app = TestApp.Start(database, EndlessRun);
        var page = new PageClient(app);
        await _lots.RunStepAsync("L0005", 10, "SPT-01", 200m);
        var firstNewId = await TestApp.NextMessageIdAsync(database);
        await TrackInThroughThePageAsync(page, "L0005", 20, "SPT-02");
        await TestApp.WaitForMessageAsync(database, firstNewId, "S2F42");
        await page.SwitchRoleAsync(role);

        var panel = await page.GetAsync("/Lots?lot=L0005&panel=out");
        Assert.Contains("Waiting for SPT-02 to report (S6F11)…", PageClient.Decoded(panel));
        Assert.DoesNotContain("id=\"measurement\"", panel);
        Assert.Contains(RefreshMeta, panel);

        var before = await _lots.ReadEverythingAsync();
        var answer = await page.PostAsync("/Lots?handler=TrackOut", new Dictionary<string, string>
        {
            ["lotNumber"] = "L0005",
            ["measurement"] = "1000",
            ["rowVersion"] = await RowVersionAsync("L0005")
        });

        Assert.Contains(R3Message, PageClient.Decoded(answer));
        Assert.Equal(before, await _lots.ReadEverythingAsync());
    }

    // R3: a normal machine still takes a typed measurement. No reload while no lot runs on a
    // simulated machine (fresh seed: L0004 runs on TRM-01, which is not simulated).
    [Fact]
    public async Task R3_LotsPage_NormalMachine_ShowsTheInput_TakesATypedMeasurement_AndDoesNotReload()
    {
        await using var app = TestApp.Start(database, ShortRun);
        var page = new PageClient(app);

        Assert.DoesNotContain(RefreshMeta, await page.GetAsync("/Lots"));

        await TrackInThroughThePageAsync(page, "L0005", 10, "SPT-01");
        var panel = await page.GetAsync("/Lots?lot=L0005&panel=out");
        Assert.Contains("id=\"measurement\"", panel);
        Assert.DoesNotContain("Waiting for", panel);
        Assert.DoesNotContain(RefreshMeta, panel);

        var answer = await page.PostAsync("/Lots?handler=TrackOut", new Dictionary<string, string>
        {
            ["lotNumber"] = "L0005",
            ["measurement"] = "201",
            ["rowVersion"] = await RowVersionAsync("L0005")
        });

        Assert.Contains("Pass. L0005 moved to step 20", PageClient.Decoded(answer));
        var trackOut = (await _lots.LoadLotAsync("L0005")).Events.Last(e => e.Type == LotEventType.TrackOut);
        Assert.Equal(("op.lim", EventSource.Web, 201m), (trackOut.UserName, trackOut.Source, trackOut.Measurement));
    }

    // R9: the next-result setting and the alarm are engineer-only, also for a hand-made POST. A cookie
    // that says Equipment or Assistant counts as Operator. The engineer's alarm afterwards is the
    // barrier: alarm requests are sent in order, so exactly one S5F1 means the refused one never went.
    [Theory]
    [InlineData("Operator")]
    [InlineData("Equipment")]
    [InlineData("Assistant")]
    public async Task R9_EquipmentPage_HandMadePosts_ByNonEngineers_AreRefused(string role)
    {
        await using var app = TestApp.Start(database, ShortRun);
        var state = app.Services.GetRequiredService<SimulatorState>();
        var page = new PageClient(app);
        var firstNewId = await TestApp.NextMessageIdAsync(database);
        await page.SwitchRoleAsync(role);
        await page.GetAsync("/Equipment");

        var setting = await page.PostAsync("/Equipment?handler=NextResult",
            new Dictionary<string, string> { ["machineCode"] = "SPT-02", ["result"] = "OutOfSpec" });
        var alarm = await page.PostAsync("/Equipment?handler=Alarm", new Dictionary<string, string> { ["machineCode"] = "SPT-02" });

        Assert.Contains("Only an engineer can change what the simulated machine measures next.", PageClient.Decoded(setting));
        Assert.Contains("Only an engineer can make the simulated machine send an alarm.", PageClient.Decoded(alarm));
        Assert.Equal(SimulatedResult.Normal, state.GetNextResult("SPT-02"));

        await page.SwitchRoleAsync("Engineer");
        await page.GetAsync("/Equipment");
        await page.PostAsync("/Equipment?handler=Alarm", new Dictionary<string, string> { ["machineCode"] = "SPT-02" });
        await TestApp.WaitForMessageAsync(database, firstNewId, "S5F2");

        Assert.Equal(["S5F1", "S5F2"], (await TestApp.ReadMessagesAsync(database, firstNewId)).Select(TestApp.Code));
    }

    // Antiforgery on the new forms: a POST without the token is refused with 400 and changes nothing.
    [Fact]
    public async Task EquipmentPage_PostsWithoutAntiforgeryToken_AreRejected()
    {
        await using var app = TestApp.Start(database, ShortRun);
        var state = app.Services.GetRequiredService<SimulatorState>();
        var page = new PageClient(app);
        var firstNewId = await TestApp.NextMessageIdAsync(database);
        await page.SwitchRoleAsync("Engineer");

        var setting = await page.PostWithoutTokenAsync("/Equipment?handler=NextResult",
            new Dictionary<string, string> { ["machineCode"] = "SPT-02", ["result"] = "OutOfSpec" });
        var alarm = await page.PostWithoutTokenAsync("/Equipment?handler=Alarm", new Dictionary<string, string> { ["machineCode"] = "SPT-02" });

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest), (setting, alarm));
        Assert.Equal(SimulatedResult.Normal, state.GetNextResult("SPT-02"));

        // Barrier, as above: the engineer's real alarm is the only S5F1.
        await page.GetAsync("/Equipment");
        await page.PostAsync("/Equipment?handler=Alarm", new Dictionary<string, string> { ["machineCode"] = "SPT-02" });
        await TestApp.WaitForMessageAsync(database, firstNewId, "S5F2");
        Assert.Equal(["S5F1", "S5F2"], (await TestApp.ReadMessagesAsync(database, firstNewId)).Select(TestApp.Code));
    }

    // R14 on the pages: an alarm (sent with the Equipment page) during a run holds the lot. Holds
    // offers Release and Scrap but no Rework (R6), and a hand-made Rework is refused. Tools & SPC and
    // the Equipment card give the alarm as the reason. The Lots page stops reloading.
    [Fact]
    public async Task R14_AlarmFromThePage_DuringARun_HoldsTheLot_HoldsOffersNoRework_ToolsShowsTheAlarm()
    {
        await using var app = TestApp.Start(database, EndlessRun);
        var page = new PageClient(app);
        await _lots.RunStepAsync("L0005", 10, "SPT-01", 200m);
        var firstNewId = await TestApp.NextMessageIdAsync(database);
        await TrackInThroughThePageAsync(page, "L0005", 20, "SPT-02");
        await TestApp.WaitForMessageAsync(database, firstNewId, "S2F42");

        await page.SwitchRoleAsync("Engineer");
        await page.GetAsync("/Equipment");
        await page.PostAsync("/Equipment?handler=Alarm", new Dictionary<string, string> { ["machineCode"] = "SPT-02" });
        await TestApp.WaitForMessageAsync(database, firstNewId, "S5F2");

        var lot = await _lots.LoadLotAsync("L0005");
        Assert.Equal((LotStatus.OnHold, HoldKind.EquipmentAlarm), (lot.Status, lot.HoldKind));

        var holds = await page.GetAsync("/Holds?lot=L0005");
        Assert.Contains("value=\"Release\"", holds);
        Assert.Contains("value=\"Scrap\"", holds);
        Assert.DoesNotContain("value=\"Rework\"", holds);

        var before = await _lots.ReadEverythingAsync();
        var rework = await page.PostAsync("/Holds?handler=Decide", new Dictionary<string, string>
        {
            ["lotNumber"] = "L0005",
            ["decision"] = "Rework",
            ["reason"] = "Run it again",
            ["rowVersion"] = await RowVersionAsync("L0005")
        });
        Assert.Contains("L0005 cannot be reworked.", PageClient.Decoded(rework));
        Assert.Equal(before, await _lots.ReadEverythingAsync());

        var tools = PageClient.Decoded(await page.GetAsync("/Tools"));
        Assert.Contains("id=\"blocked-SPT-02\"", tools);
        Assert.Contains("SPT-02</strong> is blocked after an equipment alarm (S5F1).", tools);
        Assert.Contains("Alarm (S5F1): Chamber pressure high", tools);

        var equipment = PageClient.Decoded(await page.GetAsync("/Equipment"));
        Assert.Contains("Alarm (S5F1): Chamber pressure high", equipment);

        Assert.DoesNotContain(RefreshMeta, await page.GetAsync("/Lots"));
    }

    // HTML in an alarm text or a message body is shown as text on every page, never run as markup.
    [Fact]
    public async Task HtmlInAnAlarmTextOrAMessageBody_IsShownAsText()
    {
        const string Html = "<img src=x onerror=alert(1)>";
        const string Encoded = "&lt;img src=x onerror=alert(1)&gt;";

        await using var app = TestApp.Start(database, EndlessRun);
        var gateway = app.Services.GetRequiredService<SimulatedEquipmentGateway>();
        var page = new PageClient(app);
        await _lots.RunStepAsync("L0005", 10, "SPT-01", 200m);
        var firstNewId = await TestApp.NextMessageIdAsync(database);
        await TrackInThroughThePageAsync(page, "L0005", 20, "SPT-02");
        await TestApp.WaitForMessageAsync(database, firstNewId, "S2F42");

        // Written by hand: JsonSerializer would turn "<" into "\u003C" in the body.
        await gateway.SendToHostAsync(new SecsMessage(5, 1, "AlarmReport", "SPT-02", null, "{\"alarm\":\"" + Html + "\"}"));
        await gateway.SendToHostAsync(new SecsMessage(6, 11, "ProcessComplete", "SPT-02", null, "{\"lot\":\"<b>L0005</b>\",\"measurement\":1000}"));
        await TestApp.WaitForMessageAsync(database, firstNewId, "S6F12");
        await page.SwitchRoleAsync("Engineer");

        foreach (var url in new[] { "/Equipment", "/Tools", "/Holds?lot=L0005", "/History/L0005" })
        {
            var html = await page.GetAsync(url);
            Assert.DoesNotContain(Html, html);
            Assert.Contains(Encoded, html);
        }

        var log = await page.GetAsync("/Equipment");
        Assert.DoesNotContain("<b>L0005</b>", log);
        Assert.Contains("&lt;b&gt;L0005&lt;/b&gt;", log);
    }

    // Demo flow steps 3, 4 and 5 through the pages: the engineer sets "Out of spec", the operator
    // tracks in at step 20 on SPT-02, the machine reports 1030, the lot is held, L0003 and L0004 are
    // contained, SPT-02 is blocked; the engineer reworks; History shows source Equipment.
    [Fact]
    public async Task DemoSteps3To5_ThroughThePages()
    {
        await using var app = TestApp.Start(database, ShortRun);
        var page = new PageClient(app);
        var firstNewId = await TestApp.NextMessageIdAsync(database);

        // Step 3.
        await page.SwitchRoleAsync("Engineer");
        var fresh = await page.GetAsync("/Equipment");
        Assert.Contains(RefreshMeta, fresh);
        Assert.DoesNotContain("No messages yet.", fresh); // the seed has the SPT-02 runs of L0001, L0003, L0004
        var set = await page.PostAsync("/Equipment?handler=NextResult",
            new Dictionary<string, string> { ["machineCode"] = "SPT-02", ["result"] = "OutOfSpec" });
        Assert.Contains("value=\"OutOfSpec\" aria-pressed=\"true\"", set);

        // Step 4, by the operator.
        await page.SwitchRoleAsync("Operator");
        await TrackInThroughThePageAsync(page, "L0005", 10, "SPT-01");
        await page.GetAsync("/Lots?lot=L0005&panel=out");
        await page.PostAsync("/Lots?handler=TrackOut", new Dictionary<string, string>
        {
            ["lotNumber"] = "L0005",
            ["measurement"] = "201",
            ["rowVersion"] = await RowVersionAsync("L0005")
        });
        await TrackInThroughThePageAsync(page, "L0005", 20, "SPT-02");
        var lotId = (await _lots.LoadLotAsync("L0005")).Id;
        await TestApp.WaitUntilAsync(
            async () => (await TestApp.ReadMessagesAsync(database, firstNewId)).Any(m => TestApp.Code(m) == "S6F12" && m.LotId == lotId),
            "S6F12 for L0005");

        var lot = await _lots.LoadLotAsync("L0005");
        Assert.Equal((LotStatus.OnHold, HoldKind.Fail, 20), (lot.Status, lot.HoldKind, lot.CurrentStep?.Sequence));
        foreach (var contained in new[] { "L0003", "L0004" })
        {
            Assert.Equal(HoldKind.Containment, (await _lots.LoadLotAsync(contained)).HoldKind);
        }

        Assert.True((await _lots.LoadMachineAsync("SPT-02")).NeedsCheck);
        Assert.DoesNotContain(RefreshMeta, await page.GetAsync("/Lots"));

        // The log, newest first: S6F12, S6F11, S2F42, S2F41, with arrows, names, lot and body.
        var equipment = PageClient.Decoded(await page.GetAsync("/Equipment"));
        var positions = new[] { "<td class=\"font-monospace fw-bold\">S6F12", "<td class=\"font-monospace fw-bold\">S6F11",
            "<td class=\"font-monospace fw-bold\">S2F42", "<td class=\"font-monospace fw-bold\">S2F41" }
            .Select(code => equipment.IndexOf(code, StringComparison.Ordinal)).ToList();
        Assert.All(positions, p => Assert.True(p >= 0));
        Assert.Equal(positions.Order(), positions);
        Assert.Contains("MES → SPT-02", equipment);
        Assert.Contains("SPT-02 → MES", equipment);
        Assert.Contains("{\"lot\":\"L0005\",\"recipe\":\"ALN-1000\",\"version\":2}", equipment);
        Assert.Contains("{\"lot\":\"L0005\",\"measurement\":1030}", equipment);
        Assert.Contains("ProcessComplete", equipment);

        // The cards: SPT-02 blocked and the only simulated one; the other machines idle.
        Assert.Equal(1, CountOf(equipment, "chip chip-simulated"));
        Assert.Equal(1, CountOf(equipment, ">Blocked<"));
        Assert.Equal(5, CountOf(equipment, ">Idle<"));

        // Step 5, by the engineer.
        await page.SwitchRoleAsync("Engineer");
        var holds = await page.GetAsync("/Holds?lot=L0005");
        Assert.Contains("value=\"Rework\"", holds);
        var reworked = await page.PostAsync("/Holds?handler=Decide", new Dictionary<string, string>
        {
            ["lotNumber"] = "L0005",
            ["decision"] = "Rework",
            ["reason"] = "SPT-02 target drifted; rerun step 20",
            ["rowVersion"] = await RowVersionAsync("L0005")
        });
        Assert.DoesNotContain("cannot be reworked", PageClient.Decoded(reworked));

        var history = PageClient.Decoded(await page.GetAsync("/History/L0005"));
        Assert.Contains("chip chip-source-Equipment\">Equipment<", history);

        lot = await _lots.LoadLotAsync("L0005");
        var lastTrackIn = lot.Events.Last(e => e.Type == LotEventType.TrackIn);
        var step20 = lot.Events.SkipWhile(e => e.Id != lastTrackIn.Id).ToList();
        Assert.Equal(
            [
                (LotEventType.TrackIn, "op.lim", EventSource.Web),
                (LotEventType.TrackOut, "SPT-02", EventSource.Equipment),
                (LotEventType.Hold, "system", EventSource.System),
                (LotEventType.Rework, "eng.tan", EventSource.Web)
            ],
            step20.Select(e => (e.Type, e.UserName, e.Source)));
        Assert.Equal((1030m, MeasurementResult.Fail, "ALN-1000", 2), (step20[1].Measurement, step20[1].Result, step20[1].RecipeName, step20[1].RecipeVersion));
        Assert.Equal((LotStatus.Waiting, 1), (lot.Status, lot.ReworkCount));
    }

    private async Task TrackInThroughThePageAsync(PageClient page, string lotNumber, int step, string machine)
    {
        await page.GetAsync($"/Lots?lot={lotNumber}&panel=in");
        var answer = await page.PostAsync("/Lots?handler=TrackIn", new Dictionary<string, string>
        {
            ["lotNumber"] = lotNumber,
            ["step"] = step.ToString(),
            ["machine"] = machine,
            ["rowVersion"] = await RowVersionAsync(lotNumber)
        });
        Assert.Contains($"{lotNumber} tracked in at step {step} on {machine}.", PageClient.Decoded(answer));
    }

    private async Task<string> RowVersionAsync(string lotNumber)
    {
        return Convert.ToBase64String((await _lots.LoadLotAsync(lotNumber)).RowVersion);
    }

    private static int CountOf(string text, string part)
    {
        var count = 0;
        for (var index = text.IndexOf(part, StringComparison.Ordinal); index >= 0; index = text.IndexOf(part, index + part.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
