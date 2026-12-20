using Microsoft.Extensions.DependencyInjection;
using MiniMes.Web.Domain;
using MiniMes.Web.Equipment;
using MiniMes.Web.Services;

namespace MiniMes.Tests;

// Tester's page tests for fix round 1 of Task 06: the blocked-machine notice on Tools & SPC after a
// fail (R5) and after an alarm (R14), and the reload time of the Lots and Equipment pages (R13).
// The whole app runs (TestApp) against MiniMes_Tests; the pages are read as HTML.
[Collection(DatabaseCollection.Name)]
public class ToolsAlarmAndRefreshPageTests(MesTestDatabase database) : IAsyncLifetime
{
    private const double ShortRun = 0.3;

    // A run that does not finish during the test.
    private const double EndlessRun = 600;

    private const string ReviewList = "Completed lots that also ran on it need a review:";
    private const string NoReview = "No completed lots need a review.";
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

    // R5: after a failed measurement on SPT-02 the notice lists L0001 (completed, ran on SPT-02) for
    // review. This is the contrast for the alarm tests below.
    [Fact]
    public async Task R5_ToolsPage_FailBlock_ListsTheCompletedLotsToReview()
    {
        await FailL0005OnSpt02Async();
        await using var app = TestApp.Start(database, ShortRun);

        var notice = await ReadSpt02NoticeAsync(new PageClient(app));

        Assert.Contains("is blocked after an out-of-spec result", notice);
        Assert.Contains(ReviewList, notice);
        Assert.Contains("href=\"/History/L0001\"", notice);
    }

    // R14: an alarm holds only the running lot (R5's review belongs to a failed measurement). The notice
    // gives the alarm and shows neither the list nor the "no lots" line.
    [Fact]
    public async Task R14_ToolsPage_AlarmBlock_ShowsTheAlarm_WithoutTheLotsToReview()
    {
        await RaiseAlarmAsync();
        await using var app = TestApp.Start(database, ShortRun);

        var notice = await ReadSpt02NoticeAsync(new PageClient(app));

        Assert.Contains("is blocked after an equipment alarm (S5F1).", notice);
        Assert.Contains("Alarm (S5F1): Chamber pressure high", notice);
        Assert.DoesNotContain(ReviewList, notice);
        Assert.DoesNotContain(NoReview, notice);
        Assert.DoesNotContain("/History/L0001", notice);
    }

    // R5 + R14: SPT-02 failed L0005 and is not cleared yet; then it also reports an alarm. The failed
    // measurement still stands, so the completed lots that ran on SPT-02 must still be listed for
    // review (R5: listed until the machine is cleared).
    [Fact]
    public async Task R5_ToolsPage_FailThenAlarmBeforeClearing_StillListsTheCompletedLotsToReview()
    {
        await FailL0005OnSpt02Async();
        await RaiseAlarmAsync();
        await using var app = TestApp.Start(database, ShortRun);

        var notice = await ReadSpt02NoticeAsync(new PageClient(app));

        Assert.Contains(ReviewList, notice);
        Assert.Contains("href=\"/History/L0001\"", notice);
    }

    // R14 + R12: after the alarm is cleared, a new fail lists the lots to review again.
    [Fact]
    public async Task R5_ToolsPage_AlarmClearedThenFail_ListsTheCompletedLotsToReview()
    {
        await RaiseAlarmAsync();
        await using (var db = database.CreateContext())
        {
            var engineer = new Actor("eng.tan", UserRole.Engineer, EventSource.Web);
            await new LotService(db, new RecordingGateway()).ClearMachineAsync("SPT-02", "Pressure sensor replaced", engineer);
        }

        await FailL0005OnSpt02Async();
        await using var app = TestApp.Start(database, ShortRun);

        var notice = await ReadSpt02NoticeAsync(new PageClient(app));

        Assert.Contains("is blocked after an out-of-spec result", notice);
        Assert.Contains("href=\"/History/L0001\"", notice);
    }

    // R5 + R14 (round 2): fail, then an alarm before clearing. The notice names both causes and gives
    // both reasons, the failed measurement first.
    [Fact]
    public async Task R5_R14_ToolsPage_FailThenAlarm_ShowsBothReasons()
    {
        await FailL0005OnSpt02Async();
        await RaiseAlarmAsync();
        await using var app = TestApp.Start(database, ShortRun);

        var notice = await ReadSpt02NoticeAsync(new PageClient(app));

        Assert.Contains("is blocked after an out-of-spec result and an equipment alarm (S5F1).", notice);
        var fail = notice.IndexOf("L0005: AlN thickness 1030 nm is outside spec 985–1015 nm on SPT-02.", StringComparison.Ordinal);
        var alarm = notice.IndexOf("Alarm (S5F1): Chamber pressure high", StringComparison.Ordinal);
        Assert.True(fail >= 0 && alarm > fail, notice);
    }

    // R12 + R14: a fail that was cleared is over. A later alarm alone shows only the alarm: no old fail
    // reason and no review list.
    [Fact]
    public async Task R14_ToolsPage_FailClearedThenAlarm_ShowsOnlyTheAlarm()
    {
        await FailL0005OnSpt02Async();
        await ClearSpt02Async();
        await RaiseAlarmAsync();
        await using var app = TestApp.Start(database, ShortRun);

        var notice = await ReadSpt02NoticeAsync(new PageClient(app));

        Assert.Contains("is blocked after an equipment alarm (S5F1).", notice);
        Assert.Contains("Alarm (S5F1): Chamber pressure high", notice);
        Assert.DoesNotContain("outside spec", notice);
        Assert.DoesNotContain(ReviewList, notice);
        Assert.DoesNotContain(NoReview, notice);
    }

    // R5 + R12 + R14: alarm, cleared, then a fail, then a new alarm: both open reasons, the list, and
    // not the first (cleared) alarm twice.
    [Fact]
    public async Task R5_R14_ToolsPage_AlarmClearedFailThenAlarm_ShowsBothOpenReasonsAndTheList()
    {
        await RaiseAlarmAsync("Gas flow low");
        await ClearSpt02Async();
        await FailL0005OnSpt02Async();
        await RaiseAlarmAsync();
        await using var app = TestApp.Start(database, ShortRun);

        var notice = await ReadSpt02NoticeAsync(new PageClient(app));

        Assert.Contains("is blocked after an out-of-spec result and an equipment alarm (S5F1).", notice);
        Assert.Contains("Alarm (S5F1): Chamber pressure high", notice);
        Assert.DoesNotContain("Gas flow low", notice);
        Assert.Contains("href=\"/History/L0001\"", notice);
    }

    // R13 (round 2): while L0005 runs on SPT-02, the Lots page reloads (2 s, no banner) with no panel
    // and with L0005's own panel (it has no form, only "Waiting for SPT-02"). It does not reload while a
    // form is open: the track-in panel of L0003, or the track-out panel of L0004 on TRM-01.
    [Theory]
    [InlineData("/Lots", true)]
    [InlineData("/Lots?lot=L0005&panel=out", true)]
    [InlineData("/Lots?lot=L0003&panel=in", false)]
    [InlineData("/Lots?lot=L0004&panel=out", false)]
    public async Task R13_LotsPage_WhileSpt02Runs_ReloadsOnlyWithoutAnOpenForm(string url, bool reloads)
    {
        await using var app = TestApp.Start(database, EndlessRun);
        await _lots.RunStepAsync("L0005", 10, "SPT-01", 200m);
        var lot = await _lots.LoadLotAsync("L0005");
        await using (var scope = app.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<LotService>()
                .TrackInAsync("L0005", 20, "SPT-02", lot.RowVersion, LotServiceCalls.Operator);
        }

        var html = await new PageClient(app).GetAsync(url);

        Assert.DoesNotContain("http-equiv=\"refresh\" content=\"6\"", html);
        if (reloads)
        {
            Assert.Contains("<meta http-equiv=\"refresh\" content=\"2\" />", html);
        }
        else
        {
            Assert.DoesNotContain("http-equiv=\"refresh\"", html);
        }
    }

    // R13: with no lot on a simulated machine, the Lots page never reloads, whatever the panel.
    [Theory]
    [InlineData("/Lots")]
    [InlineData("/Lots?lot=L0005&panel=in")]
    [InlineData("/Lots?lot=L0004&panel=out")]
    public async Task R13_LotsPage_NoLotOnASimulatedMachine_NeverReloads(string url)
    {
        await using var app = TestApp.Start(database, ShortRun);

        Assert.DoesNotContain("http-equiv=\"refresh\"", await new PageClient(app).GetAsync(url));
    }

    // R13: the Lots page reloads while L0005 runs on SPT-02. Right after the track-in it shows the
    // banner and waits 6 s; the next load has no banner and waits 2 s.
    [Fact]
    public async Task R13_LotsPage_AfterATrackInOnSpt02_Waits6sWithTheBanner_Then2s()
    {
        await using var app = TestApp.Start(database, EndlessRun);
        await _lots.RunStepAsync("L0005", 10, "SPT-01", 200m);
        var page = new PageClient(app);
        await page.GetAsync("/Lots?lot=L0005&panel=in");

        var answer = await page.PostAsync("/Lots?handler=TrackIn", new Dictionary<string, string>
        {
            ["lotNumber"] = "L0005",
            ["step"] = "20",
            ["machine"] = "SPT-02",
            ["rowVersion"] = Convert.ToBase64String((await _lots.LoadLotAsync("L0005")).RowVersion)
        });

        Assert.Contains("L0005 tracked in at step 20 on SPT-02.", PageClient.Decoded(answer));
        Assert.Contains("<meta http-equiv=\"refresh\" content=\"6\" />", answer);

        var next = await page.GetAsync("/Lots");
        Assert.DoesNotContain("L0005 tracked in at step 20 on SPT-02.", PageClient.Decoded(next));
        Assert.Contains("<meta http-equiv=\"refresh\" content=\"2\" />", next);
    }

    // R13 + R14: the Equipment page after "Send alarm" shows the warning banner and waits 6 s; an
    // error banner (operator, R9) also gets 6 s; the next load waits 2 s.
    [Fact]
    public async Task R14_EquipmentPage_AlarmOrErrorBanner_Waits6s_ThenBackTo2s()
    {
        await using var app = TestApp.Start(database, ShortRun);
        var page = new PageClient(app);

        await page.GetAsync("/Equipment");
        var refused = await page.PostAsync("/Equipment?handler=Alarm", new Dictionary<string, string> { ["machineCode"] = "SPT-02" });
        Assert.Contains("Only an engineer can make the simulated machine send an alarm.", PageClient.Decoded(refused));
        Assert.Contains("<meta http-equiv=\"refresh\" content=\"6\" />", refused);

        await page.SwitchRoleAsync("Engineer");
        await page.GetAsync("/Equipment");
        var alarm = await page.PostAsync("/Equipment?handler=Alarm", new Dictionary<string, string> { ["machineCode"] = "SPT-02" });
        Assert.Contains("SPT-02 sends an alarm (S5F1)", PageClient.Decoded(alarm));
        Assert.Contains("<meta http-equiv=\"refresh\" content=\"6\" />", alarm);

        Assert.Contains("<meta http-equiv=\"refresh\" content=\"2\" />", await page.GetAsync("/Equipment"));
    }

    // L0005: step 10 on SPT-01, then SPT-02 reports 1030 nm at step 20 (S6F11): Fail, SPT-02 blocked.
    private async Task FailL0005OnSpt02Async()
    {
        await _lots.RunStepAsync("L0005", 10, "SPT-01", 200m);
        await _lots.TrackInAsync("L0005", 20, "SPT-02");
        var outcome = await _lots.TrackOutAsync("L0005", 1030m);
        Assert.Equal(MeasurementResult.Fail, outcome.Result);
    }

    private async Task RaiseAlarmAsync(string alarmText = "Chamber pressure high")
    {
        await using var db = database.CreateContext();
        await new LotService(db, new RecordingGateway()).ReportAlarmAsync(SecsMessage.AlarmReport("SPT-02", alarmText), Spt02);
    }

    private async Task ClearSpt02Async()
    {
        await using var db = database.CreateContext();
        var engineer = new Actor("eng.tan", UserRole.Engineer, EventSource.Web);
        await new LotService(db, new RecordingGateway()).ClearMachineAsync("SPT-02", "Checked and fixed", engineer);
    }

    // The SPT-02 notice, from its first tag up to its "Mark tool checked" form.
    private static async Task<string> ReadSpt02NoticeAsync(PageClient page)
    {
        var html = PageClient.Decoded(await page.GetAsync("/Tools"));
        var start = html.IndexOf("id=\"blocked-SPT-02\"", StringComparison.Ordinal);
        Assert.True(start >= 0, "Tools & SPC shows no notice for SPT-02.");
        var end = html.IndexOf("<form", start, StringComparison.Ordinal);
        return html[start..end];
    }
}
