using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MiniMes.Web.Domain;
using MiniMes.Web.Services;

namespace MiniMes.Tests;

// Tester, Task 08b: the Lots page lost its KPI cards, charts and route table and got a new layout. Every
// thing the old page did with its forms must still work through real HTTP requests (cookies, antiforgery,
// Post/Redirect/Get, the banner in the layout): create a lot (R1), track in with the step and machine
// selects (R2), track out with a typed value (R3, R4, R5), the R7 message for a stale panel, and the
// roles (R9). The whole app runs (TestApp) against MiniMes_Tests. Expected texts come from PLAN.md and
// the messages the old page showed (git show a9106e7:src/MiniMes.Web/Pages/Lots/Index.cshtml.cs).
[Collection(DatabaseCollection.Name)]
public class LotsPageWorkflowTests(MesTestDatabase database) : IAsyncLifetime
{
    private const double ShortRun = 0.3;
    private const string ChangedBySomeoneElse = "This lot was changed by someone else. Reload and try again.";
    private const string WaferCountMessage = "Wafer count must be a whole number from 1 to 25.";
    private const string NotANumber = "Enter the measurement as a number. Use a point for decimals, e.g. 200.5.";

    private static readonly Regex BannerPattern = new(
        "<div class=\"alert alert-(\\w+) alert-dismissible\" role=\"alert\" id=\"banner\">\\s*<div>(.*?)</div>", RegexOptions.Singleline);

    private static readonly Regex RowVersionPattern = new("name=\"rowVersion\" value=\"([^\"]+)\"");

    private readonly LotServiceCalls _lots = new(database);

    public Task InitializeAsync()
    {
        return database.ResetAsync();
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    // R1: "Create lot" makes L0006 waiting at step 10, shows the green banner and opens L0006's
    // track-in panel. The banner is shown once.
    [Fact]
    public async Task R1_LotsPage_CreateLot_ShowsTheBanner_AndOpensTheTrackInPanelOfTheNewLot()
    {
        await using var app = TestApp.Start(database, ShortRun);
        var page = new PageClient(app);
        await page.GetAsync("/Lots");

        var answer = PageClient.Decoded(await page.PostAsync("/Lots?handler=Create", new Dictionary<string, string> { ["waferCount"] = "25" }));

        Assert.Equal(("success", "Created L0006 with 25 wafers. It is waiting at step 10 (Bottom electrode deposition)."), Banner(answer));
        Assert.Contains("<h2 class=\"card-title\">Track in <span class=\"font-monospace\">L0006</span></h2>", answer);
        Assert.Contains("<tr id=\"L0006\" class=\"table-active\">", answer);

        var lot = await _lots.LoadLotAsync("L0006");
        Assert.Equal((LotStatus.Waiting, 10, 25), (lot.Status, lot.CurrentStep?.Sequence, lot.WaferCount));
        Assert.Equal([(LotEventType.Created, "op.lim", EventSource.Web)], lot.Events.Select(e => (e.Type, e.UserName, e.Source)));

        var next = await page.GetAsync("/Lots");
        Assert.DoesNotContain("id=\"banner\"", next);
    }

    // R1 boundaries through the form: 1 and 25 are accepted.
    [Theory]
    [InlineData("1")]
    [InlineData("25")]
    public async Task R1_LotsPage_CreateLot_WaferCountOnTheLimits_IsAccepted(string waferCount)
    {
        await using var app = TestApp.Start(database, ShortRun);
        var page = new PageClient(app);
        await page.GetAsync("/Lots");

        var answer = PageClient.Decoded(await page.PostAsync("/Lots?handler=Create", new Dictionary<string, string> { ["waferCount"] = waferCount }));

        Assert.Equal(("success", $"Created L0006 with {waferCount} wafers. It is waiting at step 10 (Bottom electrode deposition)."), Banner(answer));
        Assert.Equal(int.Parse(waferCount), (await _lots.LoadLotAsync("L0006")).WaferCount);
    }

    // R1: 0, 26, empty, text, a negative and a decimal number are refused with the R1 message (red
    // banner), no lot is created and no panel opens.
    [Theory]
    [InlineData("0")]
    [InlineData("26")]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("-1")]
    [InlineData("2.5")]
    public async Task R1_LotsPage_CreateLot_WrongWaferCount_IsRefused_AndCreatesNothing(string waferCount)
    {
        await using var app = TestApp.Start(database, ShortRun);
        var page = new PageClient(app);
        await page.GetAsync("/Lots");
        var before = await _lots.ReadEverythingAsync();

        var answer = PageClient.Decoded(await page.PostAsync("/Lots?handler=Create", new Dictionary<string, string> { ["waferCount"] = waferCount }));

        Assert.Equal(("danger", WaferCountMessage), Banner(answer));
        Assert.DoesNotContain("id=\"panel\"", answer);
        Assert.Equal(before, await _lots.ReadEverythingAsync());
    }

    // R9: both roles may create a lot; the event carries the person of the role switch. A cookie with
    // any other role counts as the operator (CurrentUser).
    [Theory]
    [InlineData("Operator", "op.lim")]
    [InlineData("Engineer", "eng.tan")]
    [InlineData("Assistant", "op.lim")]
    public async Task R9_LotsPage_CreateLot_IsRecordedForThePersonOfTheRole(string role, string userName)
    {
        await using var app = TestApp.Start(database, ShortRun);
        var page = new PageClient(app);
        await page.SwitchRoleAsync(role);
        await page.GetAsync("/Lots");

        await page.PostAsync("/Lots?handler=Create", new Dictionary<string, string> { ["waferCount"] = "12" });

        var created = (await _lots.LoadLotAsync("L0006")).Events.Single();
        Assert.Equal((LotEventType.Created, userName, EventSource.Web), (created.Type, created.UserName, created.Source));
    }

    // PLAN.md section 7: the track-in panel offers every step and every machine, so a refusal can be
    // shown. The lot's own step and the first qualified machine are chosen; a blocked machine says so.
    [Fact]
    public async Task R2_TrackInPanel_ListsAllStepsAndMachines_WithTheCurrentStepAndAQualifiedMachineChosen()
    {
        await BlockMachineAsync("TRM-01");
        await using var app = TestApp.Start(database, ShortRun);

        var html = PageClient.Decoded(await new PageClient(app).GetAsync("/Lots?lot=L0003&panel=in"));

        var steps = Options(html, "step");
        Assert.Equal(
            ["10 · Bottom electrode deposition", "20 · Piezo AlN deposition", "30 · Top electrode patterning *", "40 · Frequency trimming", "50 · Wafer probe test"],
            steps);
        var machines = Options(html, "machine");
        Assert.Equal(
            ["LTH-01 (step 30) *", "PRB-01 (step 50)", "SPT-01 (step 10)", "SPT-02 (step 20)", "SPT-03 (step 20)", "TRM-01 (step 40) · check required"],
            machines);

        // The panel is above the lots table (Task 08b).
        Assert.True(html.IndexOf("id=\"panel\"", StringComparison.Ordinal) < html.IndexOf("id=\"lots\"", StringComparison.Ordinal));
        Assert.Contains("<a class=\"btn btn-sm\" href=\"/Lots\">Close</a>", html);
    }

    // R2 through the form: a normal track-in moves on to the lot's track-out panel with the banner.
    [Fact]
    public async Task R2_LotsPage_TrackIn_OnANormalMachine_OpensTheTrackOutPanel()
    {
        await using var app = TestApp.Start(database, ShortRun);
        var page = new PageClient(app);
        var panel = await page.GetAsync("/Lots?lot=L0005&panel=in");

        var answer = PageClient.Decoded(await page.PostAsync("/Lots?handler=TrackIn", new Dictionary<string, string>
        {
            ["lotNumber"] = "L0005",
            ["step"] = "10",
            ["machine"] = "SPT-01",
            ["rowVersion"] = RowVersionOf(panel)
        }));

        Assert.Equal(("success", "L0005 tracked in at step 10 on SPT-01. Enter the measurement when the run finishes."), Banner(answer));
        Assert.Contains("<h2 class=\"card-title\">Track out <span class=\"font-monospace\">L0005</span></h2>", answer);
        Assert.Contains("id=\"measurement\"", answer);
        var lot = await _lots.LoadLotAsync("L0005");
        Assert.Equal((LotStatus.InProcess, "SPT-01", "op.lim"), (lot.Status, lot.CurrentEquipment?.Code, lot.Events.Last().UserName));
    }

    // R2 through the form: every refusal shows its own message in the red banner and changes nothing.
    // A waiting lot gets its track-in panel back; the others are hand-made posts (the page offers no
    // Track in for them).
    [Theory]
    [InlineData("L0005", 20, "SPT-02", "Rejected: L0005 is at step 10. Skipping to step 20 is not allowed.", true)]
    [InlineData("L0003", 20, "SPT-02", "Rejected: step 20 is already done for L0003. Repeating a step needs an engineer’s rework decision.", true)]
    [InlineData("L0003", 10, "SPT-01", "Rejected: step 10 is already done for L0003. Repeating a step needs an engineer’s rework decision.", true)]
    [InlineData("L0003", 30, "SPT-01", "Rejected: SPT-01 is not qualified for step 30.", true)]
    [InlineData("L0003", 30, "LTH-01", "Rejected: LTH-01 is blocked until an engineer checks it (Tools & SPC page).", true)]
    [InlineData("L0003", 30, "XX-99", "There is no machine XX-99.", true)]
    [InlineData("L0004", 40, "TRM-01", "L0004 is already in process on TRM-01. Track it out first.", false)]
    [InlineData("L0001", 10, "SPT-01", "L0001 is completed, so it cannot be tracked in.", false)]
    [InlineData("L0002", 50, "PRB-01", "L0002 is completed, so it cannot be tracked in.", false)]
    public async Task R2_LotsPage_TrackIn_Refused_ShowsTheMessage_AndChangesNothing(
        string lotNumber, int step, string machine, string message, bool panelComesBack)
    {
        await BlockMachineAsync("LTH-01");
        await using var app = TestApp.Start(database, ShortRun);
        var page = new PageClient(app);
        await page.GetAsync("/Lots");
        var before = await _lots.ReadEverythingAsync();

        var answer = PageClient.Decoded(await page.PostAsync("/Lots?handler=TrackIn", new Dictionary<string, string>
        {
            ["lotNumber"] = lotNumber,
            ["step"] = step.ToString(),
            ["machine"] = machine,
            ["rowVersion"] = await RowVersionAsync(lotNumber)
        }));

        Assert.Equal(("danger", message), Banner(answer));
        Assert.Equal(panelComesBack, answer.Contains("id=\"track-in\""));
        Assert.Equal(before, await _lots.ReadEverythingAsync());
    }

    // R2: a held lot and a scrapped lot are refused too.
    [Fact]
    public async Task R2_LotsPage_TrackIn_HeldOrScrappedLot_IsRefused_AndChangesNothing()
    {
        await HoldAsync("L0005");
        var scrapped = await _lots.CreateLotAsync(25);
        await HoldAsync(scrapped);
        await new DispositionCalls(database).DecideAsync(scrapped, DispositionAction.Scrap, "Broken in handling");
        await using var app = TestApp.Start(database, ShortRun);
        var page = new PageClient(app);
        await page.GetAsync("/Lots");
        var before = await _lots.ReadEverythingAsync();

        var held = PageClient.Decoded(await page.PostAsync("/Lots?handler=TrackIn", new Dictionary<string, string>
        {
            ["lotNumber"] = "L0005", ["step"] = "10", ["machine"] = "SPT-01", ["rowVersion"] = await RowVersionAsync("L0005")
        }));
        var gone = PageClient.Decoded(await page.PostAsync("/Lots?handler=TrackIn", new Dictionary<string, string>
        {
            ["lotNumber"] = scrapped, ["step"] = "10", ["machine"] = "SPT-01", ["rowVersion"] = await RowVersionAsync(scrapped)
        }));

        Assert.Equal(("danger", "L0005 is on hold. An engineer must release, rework or scrap it first."), Banner(held));
        Assert.Equal(("danger", $"{scrapped} is scrapped, so it cannot be tracked in."), Banner(gone));
        Assert.Equal(before, await _lots.ReadEverythingAsync());
    }

    // R3, R4, R5 through the typed track-out on SPT-01 (step 10: LSL 190, LCL 194, UCL 206, USL 210).
    // Exactly on a limit is inside it. Pass is green, Warning amber, Fail red; Pass and Warning move
    // the lot on, Fail holds it at step 10.
    [Theory]
    [InlineData("200", MeasurementResult.Pass, "success")]
    [InlineData("194", MeasurementResult.Pass, "success")]
    [InlineData("206", MeasurementResult.Pass, "success")]
    [InlineData("193.9", MeasurementResult.Warning, "warning")]
    [InlineData("206.1", MeasurementResult.Warning, "warning")]
    [InlineData("190", MeasurementResult.Warning, "warning")]
    [InlineData("210", MeasurementResult.Warning, "warning")]
    [InlineData("189.9", MeasurementResult.Fail, "danger")]
    [InlineData("210.1", MeasurementResult.Fail, "danger")]
    public async Task R3_LotsPage_TypedTrackOut_ClassifiesOnTheLimits(string measurement, MeasurementResult expected, string bannerKind)
    {
        await using var app = TestApp.Start(database, ShortRun);
        var page = new PageClient(app);
        await TrackInThroughThePageAsync(page, "L0005", 10, "SPT-01");
        var panel = await page.GetAsync("/Lots?lot=L0005&panel=out");

        var answer = PageClient.Decoded(await page.PostAsync("/Lots?handler=TrackOut", new Dictionary<string, string>
        {
            ["lotNumber"] = "L0005",
            ["measurement"] = measurement,
            ["rowVersion"] = RowVersionOf(panel)
        }));

        Assert.Equal(bannerKind, Banner(answer).Kind);
        Assert.DoesNotContain("id=\"panel\"", answer);
        var lot = await _lots.LoadLotAsync("L0005");
        var trackOut = lot.Events.Last(e => e.Type == LotEventType.TrackOut);
        Assert.Equal((decimal.Parse(measurement, System.Globalization.CultureInfo.InvariantCulture), expected, EventSource.Web, "op.lim"),
            (trackOut.Measurement, trackOut.Result, trackOut.Source, trackOut.UserName));
        Assert.Equal((190m, 194m, 206m, 210m), (trackOut.LslAtTime, trackOut.LclAtTime, trackOut.UclAtTime, trackOut.UslAtTime));
        var expectedState = expected == MeasurementResult.Fail ? (LotStatus.OnHold, 10) : (LotStatus.Waiting, 20);
        Assert.Equal(expectedState, (lot.Status, lot.CurrentStep!.Sequence));
    }

    // R4: the Pass and Warning banners as the old page wrote them.
    [Fact]
    public async Task R4_LotsPage_PassAndWarning_Banners()
    {
        await using var app = TestApp.Start(database, ShortRun);
        var page = new PageClient(app);

        await TrackInThroughThePageAsync(page, "L0005", 10, "SPT-01");
        var pass = PageClient.Decoded(await TrackOutThroughThePageAsync(page, "L0005", "201"));
        Assert.Equal(("success", "Pass. L0005 moved to step 20 (Piezo AlN deposition)."), Banner(pass));
        Assert.Contains("href=\"/Lots?lot=L0005&panel=in\">Track in</a>", pass);

        await TrackInThroughThePageAsync(page, "L0005", 20, "SPT-03");
        var warning = PageClient.Decoded(await TrackOutThroughThePageAsync(page, "L0005", "1010"));
        Assert.Equal(("warning", "Inside spec but outside control limits. L0005 moves on to step 30, and an engineer is alerted to check SPT-03."), Banner(warning));
        Assert.False((await _lots.LoadMachineAsync("SPT-03")).NeedsCheck);
    }

    // R4: a Pass at the last step completes the lot (event Completed by system); its row keeps an empty
    // first action slot.
    [Fact]
    public async Task R4_LotsPage_PassAtTheLastStep_CompletesTheLot()
    {
        await _lots.TrackOutAsync("L0004", 2600m);
        await _lots.TrackInAsync("L0004", 50, "PRB-01");
        await using var app = TestApp.Start(database, ShortRun);
        var page = new PageClient(app);

        var answer = PageClient.Decoded(await TrackOutThroughThePageAsync(page, "L0004", "97"));

        Assert.Equal(("success", "Pass. L0004 completed all steps."), Banner(answer));
        var lot = await _lots.LoadLotAsync("L0004");
        Assert.Equal(LotStatus.Completed, lot.Status);
        Assert.Null(lot.CurrentStepId);
        Assert.Equal((LotEventType.Completed, "system", EventSource.System), (lot.Events.Last().Type, lot.Events.Last().UserName, lot.Events.Last().Source));

        var row = Regex.Match(answer, "<tr id=\"L0004\"[^>]*>(.*?)</tr>", RegexOptions.Singleline).Groups[1].Value;
        var slots = Regex.Matches(row, "<div class=\"action-slot\">(.*?)</div>", RegexOptions.Singleline).Select(m => m.Groups[1].Value.Trim()).ToList();
        Assert.Equal(2, slots.Count);
        Assert.Equal("", slots[0]);
    }

    // R5 through the page: 189 on SPT-01 holds L0005, contains L0003 (waiting) and L0004 (in process),
    // both ran on SPT-01, and blocks SPT-01. The completed lots and a new lot that never ran on SPT-01
    // stay as they are. The banner names the contained lots.
    [Fact]
    public async Task R5_LotsPage_Fail_HoldsContainsAndBlocks_AndTheBannerSaysSo()
    {
        await using var app = TestApp.Start(database, ShortRun);
        var page = new PageClient(app);
        var fresh = await _lots.CreateLotAsync(10);
        await TrackInThroughThePageAsync(page, "L0005", 10, "SPT-01");

        var answer = PageClient.Decoded(await TrackOutThroughThePageAsync(page, "L0005", "189"));

        Assert.Equal(("danger", "Out of spec. L0005 is on hold. L0003 and L0004 also held for containment. SPT-01 is blocked until an engineer checks it."), Banner(answer));
        Assert.Equal((LotStatus.OnHold, HoldKind.Fail, 10), await StateAsync("L0005"));
        Assert.Equal((LotStatus.OnHold, HoldKind.Containment, 30), await StateAsync("L0003"));
        Assert.Equal((LotStatus.OnHold, HoldKind.Containment, 40), await StateAsync("L0004"));
        Assert.Equal(LotStatus.Completed, (await _lots.LoadLotAsync("L0001")).Status);
        Assert.Equal(LotStatus.Completed, (await _lots.LoadLotAsync("L0002")).Status);
        Assert.Equal((LotStatus.Waiting, HoldKind.None, 10), await StateAsync(fresh));
        Assert.True((await _lots.LoadMachineAsync("SPT-01")).NeedsCheck);

        // The three held lots now offer "Decide hold", which opens that lot on the Holds page.
        Assert.Contains("href=\"/Holds?lot=L0005\">Decide hold</a>", answer);
        Assert.Contains("href=\"/Holds?lot=L0003\">Decide hold</a>", answer);
        Assert.Contains("href=\"/Holds?lot=L0004\">Decide hold</a>", answer);
        var holds = await page.GetAsync("/Holds?lot=L0005");
        Assert.Contains("<div class=\"card mb-3 border-primary\" id=\"L0005\">", holds);
    }

    // A measurement that is not a number goes back to the track-out panel with the message.
    [Theory]
    [InlineData("200,5")]
    [InlineData("")]
    [InlineData("abc")]
    public async Task R3_LotsPage_TrackOut_NotANumber_IsRefused_AndChangesNothing(string measurement)
    {
        await using var app = TestApp.Start(database, ShortRun);
        var page = new PageClient(app);
        var panel = await page.GetAsync("/Lots?lot=L0004&panel=out");
        var before = await _lots.ReadEverythingAsync();

        var answer = PageClient.Decoded(await page.PostAsync("/Lots?handler=TrackOut", new Dictionary<string, string>
        {
            ["lotNumber"] = "L0004",
            ["measurement"] = measurement,
            ["rowVersion"] = RowVersionOf(panel)
        }));

        Assert.Equal(("danger", NotANumber), Banner(answer));
        Assert.Contains("id=\"track-out\"", answer);
        Assert.Equal(before, await _lots.ReadEverythingAsync());
    }

    // R3: the panel shows the version the lot started with. ALN-1000 v3 (tighter) is activated while
    // L0005 runs on SPT-03 with v2; the panel still shows v2's limits, and 1012 is judged with v2
    // (Warning), not with v3 (where it would be a Fail).
    [Fact]
    public async Task R3_TrackOutPanel_ShowsTheStartedVersion_AfterANewVersionIsActivated()
    {
        await _lots.RunStepAsync("L0005", 10, "SPT-01", 200m);
        await _lots.TrackInAsync("L0005", 20, "SPT-03");
        await using (var db = database.CreateContext())
        {
            var masterData = new MasterDataService(db);
            await masterData.CreateVersionAsync(20, 990m, 994m, 1000m, 1006m, 1010m, DispositionCalls.Engineer);
            await masterData.ActivateVersionAsync(20, 3, DispositionCalls.Engineer);
        }

        await using var app = TestApp.Start(database, ShortRun);
        var page = new PageClient(app);
        var panel = PageClient.Decoded(await page.GetAsync("/Lots?lot=L0005&panel=out"));

        Assert.Contains("<div>Machine · recipe</div><strong>SPT-03 · ALN-1000 v2</strong>", panel);
        Assert.Contains("<div>Spec limits (hold if outside)</div><strong>985–1015 nm</strong>", panel);
        Assert.Contains("<div>Control limits (warn if outside)</div><strong>992–1008 nm</strong>", panel);

        var answer = PageClient.Decoded(await page.PostAsync("/Lots?handler=TrackOut", new Dictionary<string, string>
        {
            ["lotNumber"] = "L0005",
            ["measurement"] = "1012",
            ["rowVersion"] = RowVersionOf(panel)
        }));

        Assert.Equal("warning", Banner(answer).Kind);
        var trackOut = (await _lots.LoadLotAsync("L0005")).Events.Last(e => e.Type == LotEventType.TrackOut);
        Assert.Equal((MeasurementResult.Warning, "ALN-1000", 2, 1015m), (trackOut.Result, trackOut.RecipeName, trackOut.RecipeVersion, trackOut.UslAtTime));
    }

    // R7: a track-in panel drawn before someone else moved the lot. The lot is waiting again (now at
    // step 20), so only the RowVersion tells: the post is refused with the R7 message, nothing is
    // saved, and the panel comes back drawn fresh, so the second try works.
    [Fact]
    public async Task R7_LotsPage_StaleTrackInPanel_GetsTheConflictMessage_ThenTheReloadedPanelWorks()
    {
        await using var app = TestApp.Start(database, ShortRun);
        var page = new PageClient(app);
        var stalePanel = await page.GetAsync("/Lots?lot=L0005&panel=in");
        await _lots.RunStepAsync("L0005", 10, "SPT-01", 200m);
        var before = await _lots.ReadEverythingAsync();

        var refused = PageClient.Decoded(await page.PostAsync("/Lots?handler=TrackIn", new Dictionary<string, string>
        {
            ["lotNumber"] = "L0005", ["step"] = "20", ["machine"] = "SPT-03", ["rowVersion"] = RowVersionOf(stalePanel)
        }));

        Assert.Equal(("danger", ChangedBySomeoneElse), Banner(refused));
        Assert.Equal(before, await _lots.ReadEverythingAsync());
        Assert.Contains("id=\"track-in\"", refused);

        var retried = PageClient.Decoded(await page.PostAsync("/Lots?handler=TrackIn", new Dictionary<string, string>
        {
            ["lotNumber"] = "L0005", ["step"] = "20", ["machine"] = "SPT-03", ["rowVersion"] = RowVersionOf(refused)
        }));
        Assert.Equal("success", Banner(retried).Kind);
        Assert.Equal(LotStatus.InProcess, (await _lots.LoadLotAsync("L0005")).Status);
    }

    // R7: a track-out panel drawn before the lot changed (still in process, new RowVersion).
    [Fact]
    public async Task R7_LotsPage_StaleTrackOutPanel_GetsTheConflictMessage_AndChangesNothing()
    {
        await using var app = TestApp.Start(database, ShortRun);
        var page = new PageClient(app);
        var stalePanel = await page.GetAsync("/Lots?lot=L0004&panel=out");
        await using (var db = database.CreateContext())
        {
            // Any update gives the row a new rowversion; the lot stays in process.
            await db.Lots.Where(l => l.LotNumber == "L0004").ExecuteUpdateAsync(s => s.SetProperty(l => l.WaferCount, l => l.WaferCount));
        }

        var before = await _lots.ReadEverythingAsync();

        var refused = PageClient.Decoded(await page.PostAsync("/Lots?handler=TrackOut", new Dictionary<string, string>
        {
            ["lotNumber"] = "L0004", ["measurement"] = "2600", ["rowVersion"] = RowVersionOf(stalePanel)
        }));

        Assert.Equal(("danger", ChangedBySomeoneElse), Banner(refused));
        Assert.Equal(before, await _lots.ReadEverythingAsync());
    }

    // Two people with the same track-out panel open: the second post is refused and changes nothing.
    [Fact]
    public async Task R7_LotsPage_TwoTabsTrackOutTheSameLot_TheSecondIsRefused()
    {
        await using var app = TestApp.Start(database, ShortRun);
        var first = new PageClient(app);
        var second = new PageClient(app);
        var firstPanel = await first.GetAsync("/Lots?lot=L0004&panel=out");
        var secondPanel = await second.GetAsync("/Lots?lot=L0004&panel=out");

        await first.PostAsync("/Lots?handler=TrackOut", new Dictionary<string, string>
        {
            ["lotNumber"] = "L0004", ["measurement"] = "2600", ["rowVersion"] = RowVersionOf(firstPanel)
        });
        var before = await _lots.ReadEverythingAsync();
        var refused = PageClient.Decoded(await second.PostAsync("/Lots?handler=TrackOut", new Dictionary<string, string>
        {
            ["lotNumber"] = "L0004", ["measurement"] = "2601", ["rowVersion"] = RowVersionOf(secondPanel)
        }));

        Assert.Equal("danger", Banner(refused).Kind);
        Assert.Equal(before, await _lots.ReadEverythingAsync());
        Assert.DoesNotContain((await _lots.LoadLotAsync("L0004")).Events, e => e.Measurement == 2601m);
    }

    // Antiforgery: the three Lots forms refuse a post without the token (400) and change nothing.
    [Theory]
    [InlineData("Create")]
    [InlineData("TrackIn")]
    [InlineData("TrackOut")]
    public async Task LotsPage_PostsWithoutAntiforgeryToken_AreRejected(string handler)
    {
        await using var app = TestApp.Start(database, ShortRun);
        var page = new PageClient(app);
        await page.GetAsync("/Lots");
        var before = await _lots.ReadEverythingAsync();

        var status = await page.PostWithoutTokenAsync($"/Lots?handler={handler}", new Dictionary<string, string>
        {
            ["waferCount"] = "25",
            ["lotNumber"] = handler == "TrackOut" ? "L0004" : "L0005",
            ["step"] = "10",
            ["machine"] = "SPT-01",
            ["measurement"] = "2600",
            ["rowVersion"] = await RowVersionAsync(handler == "TrackOut" ? "L0004" : "L0005")
        });

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(before, await _lots.ReadEverythingAsync());
    }

    // Task 08b table: numbers right-aligned, lot numbers monospace, fixed column widths.
    [Fact]
    public async Task Task08b_LotsTable_NumbersRightAligned_LotNumbersMonospace_FixedColumns()
    {
        await using var app = TestApp.Start(database, ShortRun);

        var html = PageClient.Decoded(await new PageClient(app).GetAsync("/Lots"));

        Assert.Contains("<table class=\"table table-vcenter card-table lots-table\" id=\"lots\">", html);
        Assert.Contains("<th class=\"col-wafers text-end\">Wafers</th>", html);
        foreach (var lotNumber in new[] { "L0001", "L0002", "L0003", "L0004", "L0005" })
        {
            Assert.Matches($"<tr id=\"{lotNumber}\"[^>]*>\\s*<td class=\"font-monospace fw-bold\">{lotNumber}</td>\\s*<td class=\"text-end\">\\d+</td>", html);
        }
    }

    // Each History button opens the lot's history.
    [Fact]
    public async Task LotsPage_HistoryButton_OpensTheLotsHistory()
    {
        await using var app = TestApp.Start(database, ShortRun);
        var page = new PageClient(app);

        var lots = await page.GetAsync("/Lots");
        Assert.Contains("href=\"/History/L0003\">History</a>", lots);
        var history = PageClient.Decoded(await page.GetAsync("/History/L0003"));

        Assert.Contains("L0003", history);
        Assert.Contains("Lot history", history);
    }

    private static (string Kind, string Text) Banner(string decodedHtml)
    {
        var matches = BannerPattern.Matches(decodedHtml);
        Assert.True(matches.Count == 1, $"expected one banner, found {matches.Count}");
        return (matches[0].Groups[1].Value, matches[0].Groups[2].Value.Trim());
    }

    // The RowVersion that the page's own panel carries (R7).
    private static string RowVersionOf(string html)
    {
        var match = RowVersionPattern.Match(html);
        Assert.True(match.Success, "the page has no rowVersion field");
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    // The option texts of a select; the chosen one ends with " *".
    private static List<string> Options(string decodedHtml, string selectId)
    {
        var select = Regex.Match(decodedHtml, $"<select id=\"{selectId}\"[^>]*>(.*?)</select>", RegexOptions.Singleline);
        Assert.True(select.Success, $"no select #{selectId}");
        return Regex.Matches(select.Groups[1].Value, "<option value=\"[^\"]*\"( selected=\"selected\")?>([^<]*)</option>")
            .Select(m => m.Groups[2].Value.Trim() + (m.Groups[1].Success ? " *" : ""))
            .ToList();
    }

    private async Task TrackInThroughThePageAsync(PageClient page, string lotNumber, int step, string machine)
    {
        var panel = await page.GetAsync($"/Lots?lot={lotNumber}&panel=in");
        var answer = await page.PostAsync("/Lots?handler=TrackIn", new Dictionary<string, string>
        {
            ["lotNumber"] = lotNumber,
            ["step"] = step.ToString(),
            ["machine"] = machine,
            ["rowVersion"] = RowVersionOf(panel)
        });
        Assert.Contains($"{lotNumber} tracked in at step {step} on {machine}.", PageClient.Decoded(answer));
    }

    private static async Task<string> TrackOutThroughThePageAsync(PageClient page, string lotNumber, string measurement)
    {
        var panel = await page.GetAsync($"/Lots?lot={lotNumber}&panel=out");
        return await page.PostAsync("/Lots?handler=TrackOut", new Dictionary<string, string>
        {
            ["lotNumber"] = lotNumber,
            ["measurement"] = measurement,
            ["rowVersion"] = RowVersionOf(panel)
        });
    }

    private async Task<string> RowVersionAsync(string lotNumber)
    {
        return Convert.ToBase64String((await _lots.LoadLotAsync(lotNumber)).RowVersion);
    }

    private async Task<(LotStatus, HoldKind, int?)> StateAsync(string lotNumber)
    {
        var lot = await _lots.LoadLotAsync(lotNumber);
        return (lot.Status, lot.HoldKind, lot.CurrentStep?.Sequence);
    }

    private async Task HoldAsync(string lotNumber)
    {
        await using var db = database.CreateContext();
        await new LotService(db, new RecordingGateway()).HoldLotAsync(lotNumber, "Held by the test", DispositionCalls.Engineer);
    }

    // Arrange only: a blocked machine (R2 refuses it), without running a failing lot first.
    private async Task BlockMachineAsync(string code)
    {
        await using var db = database.CreateContext();
        await db.Equipment.Where(e => e.Code == code).ExecuteUpdateAsync(s => s.SetProperty(e => e.NeedsCheck, true));
    }
}
