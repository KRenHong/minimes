using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;

namespace MiniMes.Tests;

// Tester, Task 08b fix round 1: Lots, Master data and the Dashboard got a handler without a name
// (OnPost) that catches every POST no named handler fits. These tests show that it does not swallow a
// real form: every Master data form still runs its own handler and shows its own banner (success, or
// the rule's message for a refused, stale or wrong post), and the database changes only when the
// banner says so. The Lots forms are covered the same way in LotsPageWorkflowTests.
[Collection(DatabaseCollection.Name)]
public class HandlerRoutingTests(MesTestDatabase database) : IAsyncLifetime
{
    private const double ShortRun = 0.3;

    private static readonly Regex BannerPattern = new(
        "<div class=\"alert alert-(\\w+) alert-dismissible\" role=\"alert\" id=\"banner\">\\s*<div>(.*?)</div>", RegexOptions.Singleline);

    private static readonly string[] SeedQualifications = ["SPT-01:10", "SPT-02:20", "SPT-03:20", "LTH-01:30", "TRM-01:40", "PRB-01:50"];

    private readonly LotServiceCalls _lots = new(database);

    public Task InitializeAsync()
    {
        return database.ResetAsync();
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    // R17: renaming is always allowed; the Rename handler runs, not the nameless one.
    [Fact]
    public async Task R17_MasterData_Rename_RunsItsHandler()
    {
        await using var app = TestApp.Start(database, ShortRun);
        var page = await EngineerOnMasterDataAsync(app);

        var answer = await page.PostAsync("/MasterData?handler=Rename", new Dictionary<string, string>
        {
            ["sequence"] = "30", ["name"] = "Top electrode litho", ["shortName"] = "Top litho"
        });

        Assert.Equal(("success", "Step 30 is now called Top electrode litho (Top litho)."), Banner(answer));
        await using var db = database.CreateContext();
        var step = await db.RouteSteps.SingleAsync(s => s.Sequence == 30);
        Assert.Equal(("Top electrode litho", "Top litho"), (step.Name, step.ShortName));
    }

    // R17: adding a step while lots are on the line is refused with the rule's message (the seed has
    // waiting and running lots), and a limit that is not a number gets the number message.
    [Theory]
    [InlineData("1000", "Route changes need an empty line in this demo. A real MES uses route versions for this.")]
    [InlineData("1,5", "Enter each limit as a number. Use a point for decimals, e.g. 1.94.")]
    public async Task R17_MasterData_AddStep_RunsItsHandler_AndShowsTheRefusal(string usl, string message)
    {
        await using var app = TestApp.Start(database, ShortRun);
        var page = await EngineerOnMasterDataAsync(app);
        var steps = await CountAsync(db => db.RouteSteps.CountAsync());

        var answer = await page.PostAsync("/MasterData?handler=AddStep", new Dictionary<string, string>
        {
            ["sequence"] = "60", ["name"] = "Final inspection", ["shortName"] = "Inspection", ["recipeName"] = "INSP-1",
            ["measurementName"] = "Defects", ["unit"] = "count", ["lsl"] = "0", ["lcl"] = "0", ["target"] = "0", ["ucl"] = "1", ["usl"] = usl
        });

        Assert.Equal(("danger", message), Banner(answer));
        Assert.Equal(steps, await CountAsync(db => db.RouteSteps.CountAsync()));
    }

    // R15: a new version, then activating it; activating it again (a stale page) gets the message.
    [Fact]
    public async Task R15_MasterData_CreateVersion_Then_Activate_Then_ActivateAgain()
    {
        await using var app = TestApp.Start(database, ShortRun);
        var page = await EngineerOnMasterDataAsync(app);

        var created = await page.PostAsync("/MasterData?handler=CreateVersion", new Dictionary<string, string>
        {
            ["sequence"] = "20", ["lsl"] = "988", ["lcl"] = "994", ["target"] = "1000", ["ucl"] = "1006", ["usl"] = "1012"
        });
        Assert.Equal(("success", "ALN-1000 v3 created. It stays inactive until you activate it."), Banner(created));
        Assert.Equal("1:0 2:1 3:0", await Aln1000VersionsAsync());

        var activated = await page.PostAsync("/MasterData?handler=Activate", new Dictionary<string, string> { ["sequence"] = "20", ["version"] = "3" });
        Assert.Equal(("success", "ALN-1000 v3 is now the active version; the one before is inactive. Lots that are already in process keep the version they started with."), Banner(activated));
        Assert.Equal("1:0 2:0 3:1", await Aln1000VersionsAsync());

        var again = await page.PostAsync("/MasterData?handler=Activate", new Dictionary<string, string> { ["sequence"] = "20", ["version"] = "3" });
        Assert.Equal(("danger", "ALN-1000 v3 is already the active version."), Banner(again));
        Assert.Equal("1:0 2:0 3:1", await Aln1000VersionsAsync());
    }

    // R16: the qualification form, with one box added.
    [Fact]
    public async Task R16_MasterData_SaveQualifications_RunsItsHandler()
    {
        await using var app = TestApp.Start(database, ShortRun);
        var page = await EngineerOnMasterDataAsync(app);
        var fields = SeedQualifications.Append("SPT-03:30").Select(v => new KeyValuePair<string, string>("qualified", v)).ToList();

        var answer = await page.PostPairsAsync("/MasterData?handler=SaveQualifications", fields);

        Assert.Equal(("success", "Qualification saved. Qualified: SPT-03 for step 30."), Banner(answer));
        Assert.Equal(7, await CountAsync(db => db.EquipmentQualifications.CountAsync()));
    }

    // R9: an operator's post reaches the named handler and gets the engineer-only message, not a
    // silent redirect, and changes nothing.
    [Theory]
    [InlineData("Rename")]
    [InlineData("CreateVersion")]
    [InlineData("Activate")]
    [InlineData("SaveQualifications")]
    public async Task R9_MasterData_OperatorPost_ShowsTheEngineerOnlyMessage(string handler)
    {
        await using var app = TestApp.Start(database, ShortRun);
        var page = new PageClient(app);
        await page.GetAsync("/MasterData");
        var before = await _lots.ReadEverythingAsync() + await Aln1000VersionsAsync() + await CountAsync(db => db.EquipmentQualifications.CountAsync());

        var answer = await page.PostAsync($"/MasterData?handler={handler}", new Dictionary<string, string>
        {
            ["sequence"] = "20", ["version"] = "1", ["name"] = "X", ["shortName"] = "X", ["qualified"] = "SPT-03:30",
            ["lsl"] = "988", ["lcl"] = "994", ["target"] = "1000", ["ucl"] = "1006", ["usl"] = "1012"
        });

        var (kind, text) = Banner(answer);
        Assert.Equal("danger", kind);
        Assert.StartsWith("Only an engineer can ", text);
        Assert.EndsWith(" Switch the role at the top right.", text);
        Assert.Equal(before, await _lots.ReadEverythingAsync() + await Aln1000VersionsAsync() + await CountAsync(db => db.EquipmentQualifications.CountAsync()));
    }

    // A handler name the page does not have goes to the nameless handler: back to the page, no banner,
    // nothing changed. (A typo in a hand-made post; the real forms always name their handler.)
    [Theory]
    [InlineData("/Lots", "TrackInn")]
    [InlineData("/MasterData", "Renamed")]
    public async Task Task08b_MisspelledHandler_ChangesNothing_AndShowsNoBanner(string url, string handler)
    {
        await using var app = TestApp.Start(database, ShortRun);
        var page = new PageClient(app);
        await page.SwitchRoleAsync("Engineer");
        await page.GetAsync(url);
        var before = await _lots.ReadEverythingAsync();

        var answer = await page.PostAsync($"{url}?handler={handler}", new Dictionary<string, string>
        {
            ["lotNumber"] = "L0005", ["step"] = "10", ["machine"] = "SPT-01", ["sequence"] = "30", ["name"] = "X", ["shortName"] = "X"
        });

        Assert.DoesNotContain("id=\"banner\"", answer);
        Assert.Equal(before, await _lots.ReadEverythingAsync());
        await using var db = database.CreateContext();
        Assert.Equal("Top electrode patterning", (await db.RouteSteps.SingleAsync(s => s.Sequence == 30)).Name);
    }

    private static async Task<PageClient> EngineerOnMasterDataAsync(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> app)
    {
        var page = new PageClient(app);
        await page.SwitchRoleAsync("Engineer");
        await page.GetAsync("/MasterData");
        return page;
    }

    // "version:active" for every ALN-1000 version, e.g. "1:0 2:1".
    private async Task<string> Aln1000VersionsAsync()
    {
        await using var db = database.CreateContext();
        var versions = await db.RecipeVersions.Where(v => v.Recipe.Name == "ALN-1000").OrderBy(v => v.Version).ToListAsync();
        return string.Join(" ", versions.Select(v => $"{v.Version}:{(v.IsActive ? 1 : 0)}"));
    }

    private async Task<int> CountAsync(Func<MiniMes.Web.Data.MesDbContext, Task<int>> count)
    {
        await using var db = database.CreateContext();
        return await count(db);
    }

    private static (string Kind, string Text) Banner(string html)
    {
        var matches = BannerPattern.Matches(WebUtility.HtmlDecode(html));
        Assert.True(matches.Count == 1, $"expected one banner, found {matches.Count}");
        return (matches[0].Groups[1].Value, matches[0].Groups[2].Value.Trim());
    }
}
