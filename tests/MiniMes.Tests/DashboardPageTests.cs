using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using MiniMes.Web.Domain;
using MiniMes.Web.Services;

namespace MiniMes.Tests;

// Task 08b: the Dashboard is the home page. It shows the four KPI cards and the three charts that were
// on the Lots page before, with the same numbers (the same ReportingService). It only reads, for every
// role. The whole app runs (TestApp) against MiniMes_Tests; the pages are read as HTML.
[Collection(DatabaseCollection.Name)]
public class DashboardPageTests(MesTestDatabase database) : IAsyncLifetime
{
    private readonly LotServiceCalls _lots = new(database);

    public Task InitializeAsync()
    {
        return database.ResetAsync();
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Task08b_Home_RedirectsToTheDashboard()
    {
        await using var app = TestApp.Start(database, 5);
        var client = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var response = await client.GetAsync("/");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Dashboard", response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task Task08b_Navigation_DashboardIsTheFirstItem()
    {
        await using var app = TestApp.Start(database, 5);

        var html = await new PageClient(app).GetAsync("/Lots");

        var links = Regex.Matches(html, "<a class=\"nav-link\"[^>]*href=\"([^\"]+)\"").Select(m => m.Groups[1].Value);
        Assert.Equal(["/Dashboard", "/Lots", "/Holds", "/History", "/Tools", "/Equipment", "/MasterData"], links);
    }

    // The seed (PLAN.md section 6): L0003 and L0005 waiting, L0004 in process, L0001 and L0002
    // completed, no machine blocked. The seed's track-outs are on a fixed past day, so the hour chart
    // has nothing for today. The page is the same for both roles and has no form of its own.
    [Theory]
    [InlineData("Operator")]
    [InlineData("Engineer")]
    public async Task Task08b_Dashboard_Seed_ShowsTheFourKpisAndTheCharts_ReadOnly_ForEveryRole(string role)
    {
        await using var app = TestApp.Start(database, 5);
        var page = new PageClient(app);
        await page.SwitchRoleAsync(role);

        var html = PageClient.Decoded(await page.GetAsync("/Dashboard"));

        Assert.Equal((3, 0, 2, 0), Kpis(html));
        Assert.Contains("id=\"wip-chart\"", html);
        Assert.Contains("id=\"results-chart\"", html);
        Assert.Contains("Track-outs per hour", html);
        Assert.Contains("No track-outs yet today.", html);

        // The only form is the role switch in the header (layout).
        Assert.Single(Regex.Matches(html, "<form "));
        Assert.Contains("id=\"switch-role\"", html);
    }

    // L0005 fails at step 10 on SPT-01 (189 < LSL 190): R5 holds it, holds L0003 and L0004 for
    // containment (both ran on SPT-01) and blocks SPT-01. Every number below is counted by hand, and
    // the KPI cards must equal ReportingService's answer.
    [Fact]
    public async Task Task08b_Dashboard_AfterAFail_ShowsTheHandCountedNumbers_LikeReportingService()
    {
        await _lots.RunStepAsync("L0005", 10, "SPT-01", 189m);
        var trackOut = (await _lots.LoadLotAsync("L0005")).Events.Last(e => e.Type == LotEventType.TrackOut);
        await using var app = TestApp.Start(database, 5);

        var dayBefore = DateTime.Now.Date;
        var html = PageClient.Decoded(await new PageClient(app).GetAsync("/Dashboard"));
        var dayAfter = DateTime.Now.Date;

        Assert.Equal((0, 3, 2, 1), Kpis(html));
        await using (var db = database.CreateContext())
        {
            var service = await new ReportingService(db).GetKpiCountsAsync();
            Assert.Equal((service.Wip, service.OnHold, service.Completed, service.MachinesToCheck), Kpis(html));
        }

        Assert.Contains("<title id=\"wip-title\">Lots at each step. "
            + "Step 10: 0 waiting, 0 in process, 1 on hold. Step 20: 0 waiting, 0 in process, 0 on hold. "
            + "Step 30: 0 waiting, 0 in process, 1 on hold. Step 40: 0 waiting, 0 in process, 1 on hold. "
            + "Step 50: 0 waiting, 0 in process, 0 on hold.</title>", html);

        // Seed track-outs (all Pass): SPT-01 4, SPT-02 3, SPT-03 1, LTH-01 3, TRM-01 2, PRB-01 2; plus the fail.
        Assert.Contains("<title id=\"results-title\">Track-out results by machine. "
            + "SPT-01: 4 pass, 0 warning, 1 fail. SPT-02: 3 pass, 0 warning, 0 fail. SPT-03: 1 pass, 0 warning, 0 fail. "
            + "LTH-01: 3 pass, 0 warning, 0 fail. TRM-01: 2 pass, 0 warning, 0 fail. PRB-01: 2 pass, 0 warning, 0 fail.</title>", html);

        // The hour chart shows "today" (local). If the request ran across midnight, which day the page
        // used is unknown, so the hour chart is not checked then.
        if (dayBefore != dayAfter)
        {
            return;
        }

        var localTrackOut = trackOut.Timestamp.ToLocalTime();
        if (localTrackOut.Date == dayBefore)
        {
            // The one track-out today is the first hour of the chart.
            Assert.Contains("id=\"hour-chart\"", html);
            Assert.Contains($"<title id=\"hour-title\">Track-outs per hour. {localTrackOut.Hour:00}:00 1", html);
        }
        else
        {
            // The track-out was yesterday (just before midnight), so today has none yet.
            Assert.Contains("No track-outs yet today.", html);
        }
    }

    // (work in progress, on hold, completed, tools needing a check) as the cards show them.
    private static (int, int, int, int) Kpis(string html)
    {
        int Card(string id) => int.Parse(Regex.Match(html, $"id=\"{id}\">(\\d+)<").Groups[1].Value);

        return (Card("kpi-wip"), Card("kpi-hold"), Card("kpi-completed"), Card("kpi-check"));
    }
}
