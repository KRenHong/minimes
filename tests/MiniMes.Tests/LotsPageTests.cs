using System.Net;
using System.Text.RegularExpressions;
using MiniMes.Web.Domain;
using MiniMes.Web.Services;

namespace MiniMes.Tests;

// Task 08b: the Lots page is the work page. It has no KPI cards, charts or route table any more
// (they are on the Dashboard and Master data); every row of the lots table has the same two action
// slots; the track-in or track-out panel is there only for a chosen lot. The whole app runs (TestApp)
// against MiniMes_Tests; the page is read as HTML.
[Collection(DatabaseCollection.Name)]
public class LotsPageTests(MesTestDatabase database) : IAsyncLifetime
{
    private static readonly Regex Row = new("<tr id=\"(L\\d{4})\"[^>]*>(.*?)</tr>", RegexOptions.Singleline);
    private static readonly Regex Slot = new("<div class=\"action-slot\">(.*?)</div>", RegexOptions.Singleline);
    private static readonly Regex Link = new("<a class=\"([^\"]+)\" href=\"([^\"]+)\">([^<]*)</a>");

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
    public async Task Task08b_LotsPage_HasNoKpisChartsOrRouteTable_OnlyTheFormAndTheLots()
    {
        await using var app = TestApp.Start(database, 5);

        var html = await new PageClient(app).GetAsync("/Lots");

        Assert.DoesNotContain("id=\"kpis\"", html);
        Assert.DoesNotContain("id=\"kpi-", html);
        Assert.DoesNotContain("id=\"charts\"", html);
        Assert.DoesNotContain("id=\"wip-chart\"", html);
        Assert.DoesNotContain("id=\"results-chart\"", html);
        Assert.DoesNotContain("id=\"hour-chart\"", html);
        Assert.DoesNotContain("id=\"route\"", html);
        Assert.Contains("id=\"create-lot\"", html);
        Assert.Contains("id=\"lots\"", html);
    }

    // Every status once. Seed: L0001 and L0002 Completed, L0003 Waiting, L0004 InProcess. The test puts
    // L0005 on a manual hold, and creates L0006, holds it and scraps it. Slot 1 is the status action
    // (empty for Completed and Scrapped); slot 2 is always History. Every button has the same size
    // classes (btn-sm, w-100: it fills its slot).
    [Fact]
    public async Task Task08b_LotsTable_EveryRowHasTwoActionSlots_WithTheActionOfItsStatus()
    {
        await HoldAsync("L0005");
        var scrapped = await _lots.CreateLotAsync(25);
        await HoldAsync(scrapped);
        await new DispositionCalls(database).DecideAsync(scrapped, DispositionAction.Scrap, "Wafers broken in handling");
        Assert.Equal("L0006", scrapped);
        await using var app = TestApp.Start(database, 5);

        var html = await new PageClient(app).GetAsync("/Lots");

        // Lot number -> the descriptions of its slots.
        var rows = new Dictionary<string, List<string>>();
        foreach (Match row in Row.Matches(html))
        {
            var lotNumber = row.Groups[1].Value;
            var rowHtml = row.Groups[2].Value;
            rows[lotNumber] = Slots(rowHtml);
        }

        Assert.Equal(["L0001", "L0002", "L0003", "L0004", "L0005", "L0006"], rows.Keys.Order());
        Assert.Equal(["", History("L0001")], rows["L0001"]);
        Assert.Equal(["", History("L0002")], rows["L0002"]);
        Assert.Equal(["Track in | /Lots?lot=L0003&panel=in | btn btn-sm btn-primary w-100", History("L0003")], rows["L0003"]);
        Assert.Equal(["Track out | /Lots?lot=L0004&panel=out | btn btn-sm btn-primary w-100", History("L0004")], rows["L0004"]);
        Assert.Equal(["Decide hold | /Holds?lot=L0005 | btn btn-sm btn-danger w-100", History("L0005")], rows["L0005"]);
        Assert.Equal(["", History("L0006")], rows["L0006"]);
    }

    // No panel and no empty placeholder card unless a lot is chosen with a panel that fits its status
    // (an old link may no longer fit the lot).
    [Theory]
    [InlineData("/Lots")]
    [InlineData("/Lots?panel=in")]
    [InlineData("/Lots?lot=L0003")]
    [InlineData("/Lots?lot=L0003&panel=out")]
    [InlineData("/Lots?lot=L0004&panel=in")]
    [InlineData("/Lots?lot=L0001&panel=in")]
    [InlineData("/Lots?lot=L9999&panel=in")]
    public async Task Task08b_LotsPage_WithoutAFittingChosenLot_HasNoPanel(string url)
    {
        await using var app = TestApp.Start(database, 5);

        var html = await new PageClient(app).GetAsync(url);

        Assert.DoesNotContain("id=\"panel\"", html);
        Assert.DoesNotContain("id=\"track-in\"", html);
        Assert.DoesNotContain("id=\"track-out\"", html);
        Assert.DoesNotContain("name=\"rowVersion\"", html);
        Assert.DoesNotContain("Choose Track in or Track out on a lot", html);
        Assert.DoesNotContain("table-active", html);
    }

    // The panel for a chosen lot: one panel with its form, the R7 RowVersion, Close, and the lot's row
    // marked in the table.
    [Theory]
    [InlineData("/Lots?lot=L0003&panel=in", "L0003", "track-in", "Track in")]
    [InlineData("/Lots?lot=L0005&panel=in", "L0005", "track-in", "Track in")]
    [InlineData("/Lots?lot=L0004&panel=out", "L0004", "track-out", "Track out")]
    public async Task Task08b_LotsPage_WithAChosenLot_ShowsItsPanel(string url, string lotNumber, string form, string title)
    {
        await using var app = TestApp.Start(database, 5);

        var html = PageClient.Decoded(await new PageClient(app).GetAsync(url));

        Assert.Single(Regex.Matches(html, "id=\"panel\""));
        Assert.Contains($"id=\"{form}\"", html);
        Assert.Contains($"<h2 class=\"card-title\">{title} <span class=\"font-monospace\">{lotNumber}</span></h2>", html);
        Assert.Single(Regex.Matches(html, "name=\"rowVersion\""));
        Assert.Contains($"<input type=\"hidden\" name=\"lotNumber\" value=\"{lotNumber}\" />", html);
        Assert.Contains(">Close</a>", html);
        Assert.Contains($"<tr id=\"{lotNumber}\" class=\"table-active\">", html);
    }

    // L0004 runs at step 40 on TRM-01 with TRIM-2600 v1 (PLAN.md section 6): the track-out panel shows
    // the four facts and the measurement input.
    [Fact]
    public async Task Task08b_TrackOutPanel_ShowsTheFactsAndTheInput()
    {
        await using var app = TestApp.Start(database, 5);

        var html = WebUtility.HtmlDecode(await new PageClient(app).GetAsync("/Lots?lot=L0004&panel=out"));

        Assert.Contains("<div>Step</div><strong>40 · ", html);
        Assert.Contains("<div>Machine · recipe</div><strong>TRM-01 · ", html);
        Assert.Contains("<div>Spec limits (hold if outside)</div><strong>2595–2605 MHz</strong>", html);
        Assert.Contains("<div>Control limits (warn if outside)</div><strong>2597–2603 MHz</strong>", html);
        Assert.Contains("id=\"measurement\"", html);
        Assert.DoesNotContain("id=\"waiting-report\"", html);
    }

    private async Task HoldAsync(string lotNumber)
    {
        await using var db = database.CreateContext();
        await new LotService(db, new RecordingGateway()).HoldLotAsync(lotNumber, "Held by the test", DispositionCalls.Engineer);
    }

    // "text | href | class" for each slot of a row. A slot without a link gives its content as it is,
    // so an empty slot gives "" and anything unexpected in it shows up in the failure message.
    private static List<string> Slots(string rowHtml)
    {
        var slots = new List<string>();
        foreach (Match slot in Slot.Matches(rowHtml))
        {
            var content = slot.Groups[1].Value.Trim();
            var link = Link.Match(content);
            if (link.Success)
            {
                var cssClass = link.Groups[1].Value;
                var href = WebUtility.HtmlDecode(link.Groups[2].Value);
                var text = link.Groups[3].Value;
                slots.Add($"{text} | {href} | {cssClass}");
            }
            else
            {
                slots.Add(content);
            }
        }

        return slots;
    }

    private static string History(string lotNumber)
    {
        return $"History | /History/{lotNumber} | btn btn-sm w-100";
    }
}
