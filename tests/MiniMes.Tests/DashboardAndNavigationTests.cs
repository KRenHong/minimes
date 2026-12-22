using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using MiniMes.Web.Domain;
using MiniMes.Web.Services;

namespace MiniMes.Tests;

// Tester, Task 08b: the Dashboard (PLAN.md section 7: home page, "/" redirects there, read-only for every
// role, four KPI cards and three inline-SVG charts) and the links that used to lead to /Lots. The
// expected numbers are counted from the tables with EF Core here, not from ReportingService or the views,
// so the page is compared with the data itself. The whole app runs (TestApp) against MiniMes_Tests.
[Collection(DatabaseCollection.Name)]
public class DashboardAndNavigationTests(MesTestDatabase database) : IAsyncLifetime
{
    private const double ShortRun = 0.3;

    private readonly LotServiceCalls _lots = new(database);

    public Task InitializeAsync()
    {
        return database.ResetAsync();
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    // R5 scenario: L0005 passes step 10 with a Warning (193), then fails at step 20 on SPT-03 (1020 >
    // USL 1015): L0005 held, SPT-03 blocked. Of the other lots only L0002 ran on SPT-03, and it is
    // completed, so nothing is contained. A new lot L0006 waits at step 10. WIP = L0003, L0004, L0006.
    // The cards and the chart labels must equal counts made from the tables.
    [Fact]
    public async Task Task08b_Dashboard_AfterAWarningAndAFail_MatchesCountsFromTheTables()
    {
        await _lots.RunStepAsync("L0005", 10, "SPT-01", 193m);
        await _lots.RunStepAsync("L0005", 20, "SPT-03", 1020m);
        await _lots.CreateLotAsync(7);
        await using var app = TestApp.Start(database, ShortRun);

        var html = PageClient.Decoded(await new PageClient(app).GetAsync("/Dashboard"));

        await using var db = database.CreateContext();
        var lots = await db.Lots.AsNoTracking().Include(l => l.CurrentStep).ToListAsync();
        var wip = lots.Count(l => l.Status is LotStatus.Waiting or LotStatus.InProcess);
        var onHold = lots.Count(l => l.Status == LotStatus.OnHold);
        var completed = lots.Count(l => l.Status == LotStatus.Completed);
        var blocked = await db.Equipment.CountAsync(e => e.NeedsCheck);
        Assert.Equal((wip, onHold, completed, blocked), Kpis(html));
        Assert.Equal((3, 1, 2, 1), (wip, onHold, completed, blocked));

        foreach (var step in await db.RouteSteps.AsNoTracking().OrderBy(s => s.Sequence).ToListAsync())
        {
            var atStep = lots.Where(l => l.CurrentStepId == step.Id).ToList();
            Assert.Contains($"Step {step.Sequence}: {atStep.Count(l => l.Status == LotStatus.Waiting)} waiting, "
                + $"{atStep.Count(l => l.Status == LotStatus.InProcess)} in process, {atStep.Count(l => l.Status == LotStatus.OnHold)} on hold.", html);
        }

        var trackOuts = await db.LotEvents.AsNoTracking().Where(e => e.Type == LotEventType.TrackOut).ToListAsync();
        foreach (var machine in await db.Equipment.AsNoTracking().ToListAsync())
        {
            var mine = trackOuts.Where(e => e.EquipmentId == machine.Id).ToList();
            if (mine.Count == 0)
            {
                continue;
            }

            Assert.Contains($"{machine.Code}: {mine.Count(e => e.Result == MeasurementResult.Pass)} pass, "
                + $"{mine.Count(e => e.Result == MeasurementResult.Warning)} warning, {mine.Count(e => e.Result == MeasurementResult.Fail)} fail.", html);
        }

        // Two track-outs today, both in the hour chart (they may fall in one hour or two).
        var today = trackOuts.Where(e => e.Timestamp.ToLocalTime().Date == DateTime.Now.Date).ToList();
        Assert.Equal(2, today.Count);
        var hourTitle = Regex.Match(html, "<title id=\"hour-title\">(.*?)</title>").Groups[1].Value;
        foreach (var hour in today.GroupBy(e => e.Timestamp.ToLocalTime().Hour))
        {
            Assert.Contains($"{hour.Key:00}:00 {hour.Count()}", hourTitle);
        }

        // The sidebar badges say the same as the cards.
        Assert.Equal((onHold, blocked), Badges(html));
    }

    // PLAN.md section 7: the charts are images with a text alternative. Every SVG on the Dashboard has
    // role="img" and aria-labelledby pointing to a non-empty <title> inside it.
    [Fact]
    public async Task Task08b_Dashboard_EveryChart_HasAnAccessibleLabel()
    {
        await _lots.RunStepAsync("L0005", 10, "SPT-01", 200m);
        await using var app = TestApp.Start(database, ShortRun);

        var html = PageClient.Decoded(await new PageClient(app).GetAsync("/Dashboard"));

        var charts = Regex.Matches(html, "<svg ([^>]*)>(.*?)</svg>", RegexOptions.Singleline);
        Assert.Equal(3, charts.Count);
        foreach (Match chart in charts)
        {
            var attributes = chart.Groups[1].Value;
            Assert.Contains("role=\"img\"", attributes);
            var labelId = Regex.Match(attributes, "aria-labelledby=\"([^\"]+)\"").Groups[1].Value;
            Assert.NotEqual("", labelId);
            var title = Regex.Match(chart.Groups[2].Value, $"<title id=\"{labelId}\">([^<]+)</title>");
            Assert.True(title.Success, $"no <title id=\"{labelId}\"> inside the chart");
            Assert.True(title.Groups[1].Value.Trim().Length > 10, $"title {labelId} is too short: '{title.Groups[1].Value}'");
        }
    }

    // Read-only for every role: a hand-made POST to the Dashboard changes nothing. Without the token it
    // is refused by antiforgery (400). With a valid token (taken from the role switch form) there is no
    // handler to run; the Lots page's "Create" handler name does nothing here either.
    [Theory]
    [InlineData("Operator", "/Dashboard")]
    [InlineData("Engineer", "/Dashboard")]
    [InlineData("Operator", "/Dashboard?handler=Create")]
    [InlineData("Engineer", "/Dashboard?handler=Create")]
    public async Task Task08b_Dashboard_HandMadePost_ChangesNothing(string role, string url)
    {
        await using var app = TestApp.Start(database, ShortRun);
        var page = new PageClient(app);
        await page.SwitchRoleAsync(role);
        await page.GetAsync("/Dashboard");
        var before = await _lots.ReadEverythingAsync();

        var withoutToken = await page.PostWithoutTokenAsync(url, new Dictionary<string, string> { ["waferCount"] = "25" });
        Assert.Equal(HttpStatusCode.BadRequest, withoutToken);

        var client = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        var dashboard = await client.GetStringAsync("/Dashboard");
        var token = WebUtility.HtmlDecode(Regex.Match(dashboard, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value);
        var withToken = await client.PostAsync(url, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["waferCount"] = "25"
        }));

        Assert.Equal(before, await _lots.ReadEverythingAsync());
        Assert.True((int)withToken.StatusCode < 500, $"POST {url} with a token answered {(int)withToken.StatusCode}");
    }

    // The sidebar marks the page you are on: Dashboard on /Dashboard (and on "/" after the redirect),
    // Lots on /Lots. The brand link goes to the home page.
    [Theory]
    [InlineData("/", "/Dashboard")]
    [InlineData("/Dashboard", "/Dashboard")]
    [InlineData("/Lots", "/Lots")]
    [InlineData("/Lots?lot=L0003&panel=in", "/Lots")]
    public async Task Task08b_Sidebar_MarksTheCurrentPage_AndTheBrandGoesHome(string url, string active)
    {
        await using var app = TestApp.Start(database, ShortRun);

        var html = await new PageClient(app).GetAsync(url);

        var current = Regex.Matches(html, "<a class=\"nav-link\"[^>]*>")
            .Select(m => m.Value)
            .Where(tag => tag.Contains("aria-current=\"page\""))
            .Select(tag => Regex.Match(tag, "href=\"([^\"]+)\"").Groups[1].Value);
        Assert.Equal([active], current);
        Assert.Contains("<a class=\"navbar-brand\" href=\"/Dashboard\">Mini MES</a>", html);
    }

    // The role switch brings you back to the page you were on, also the Dashboard and an open panel.
    [Theory]
    [InlineData("/Dashboard")]
    [InlineData("/Lots?lot=L0003&panel=in")]
    public async Task Task08b_RoleSwitch_ReturnsToThePageYouWereOn(string url)
    {
        await using var app = TestApp.Start(database, ShortRun);
        var page = new PageClient(app);
        var client = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var html = await client.GetStringAsync(url);
        var returnUrl = WebUtility.HtmlDecode(Regex.Match(html, "name=\"returnUrl\" value=\"([^\"]*)\"").Groups[1].Value);
        Assert.Equal(url, returnUrl);

        await page.GetAsync(url);
        var answer = PageClient.Decoded(await page.PostAsync("/SwitchRole", new Dictionary<string, string> { ["role"] = "Engineer", ["returnUrl"] = returnUrl }));

        Assert.Contains("aria-pressed=\"true\" class=\"btn btn-primary\">Engineer · eng.tan</button>", answer);
        Assert.Contains(url.StartsWith("/Dashboard") ? "id=\"kpis\"" : "id=\"track-in\"", answer);
    }

    // (work in progress, on hold, completed, tools needing a check) as the cards show them.
    private static (int, int, int, int) Kpis(string html)
    {
        int Card(string id) => int.Parse(Regex.Match(html, $"id=\"{id}\">(\\d+)<").Groups[1].Value);

        return (Card("kpi-wip"), Card("kpi-hold"), Card("kpi-completed"), Card("kpi-check"));
    }

    // (Holds badge, Tools & SPC badge); a missing badge is 0.
    private static (int, int) Badges(string html)
    {
        int Badge(string href)
        {
            var match = Regex.Match(html, $"href=\"{href}\"[^>]*>\\s*<span class=\"nav-link-title\">[^<]*</span>\\s*(?:<span class=\"badge[^\"]*\">(\\d+)</span>)?");
            return match.Groups[1].Success ? int.Parse(match.Groups[1].Value) : 0;
        }

        return (Badge("/Holds"), Badge("/Tools"));
    }
}
