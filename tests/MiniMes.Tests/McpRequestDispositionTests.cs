using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using MiniMes.Web.Domain;
using MiniMes.Web.Services;
using Xunit.Abstractions;

namespace MiniMes.Tests;

// Tester, Task 07: request_disposition through the real /mcp endpoint.
// R10: the AI can only ask; the request is Pending, by ai-assistant with source Mcp, and the lot does not
// change. R6: only a held lot, rework only after a Fail and only once. One pending request per lot.
// R11: an engineer approves (R6 runs, "Approved AI request #<id>") or rejects (DispositionRejected, the
// lot stays on hold) on the Holds page. R7: a stale form or a change in between gives the R7 message.
//
// This also covers what the deleted SimulateAiRequestTests stood for: an AI request is created by the
// real MCP path (not a Development-only button), and the engineer decides it on the Holds page.
[Collection(DatabaseCollection.Name)]
public class McpRequestDispositionTests(MesTestDatabase database, ITestOutputHelper output) : IAsyncLifetime
{
    private const double ShortRun = 0.3;
    private const string Tool = "request_disposition";
    private const string ChangedBySomeoneElse = "This lot was changed by someone else. Reload and try again.";

    private readonly LotServiceCalls _calls = new(database);
    private readonly DispositionCalls _decisions = new(database);

    public Task InitializeAsync()
    {
        return database.ResetAsync();
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    // The three names count, in any case and with spaces around; the stored action is the enum name.
    [Theory]
    [InlineData("Release", "Release")]
    [InlineData("release", "Release")]
    [InlineData("RELEASE", "Release")]
    [InlineData("release ", "Release")]
    [InlineData(" Rework\t", "Rework")]
    [InlineData("scrap", "Scrap")]
    public async Task R10_RequestDisposition_ActionName_IsAccepted(string action, string stored)
    {
        await FailL0005OnSpt02Async();
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);

        var answer = McpTestClient.Json(await McpTestClient.CallAsync(client, Tool, new()
        {
            ["lotNumber"] = "L0005", ["action"] = action, ["reason"] = "SPT-02 measured 1030 nm."
        }));

        Assert.Equal($"{stored} | Pending | ai-assistant | Mcp", SqlRows.Line(answer, "action", "status", "requestedBy", "source"));
        Assert.Equal(
            $"L0005 | {stored} | Pending | SPT-02 measured 1030 nm. | ai-assistant | Mcp | null | null",
            Assert.Single(await SqlRows.ReadAsync(database, """
                SELECT l.LotNumber, r.RequestedAction, r.Status, r.Reason, r.RequestedBy, r.Source, r.DecidedBy, r.DecidedAt
                FROM DispositionRequests r JOIN Lots l ON l.Id = r.LotId
                """)));
    }

    // Anything else is refused with the same message, also a number (an enum would parse "1").
    [Theory]
    [InlineData("1")]
    [InlineData("0")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Approve")]
    [InlineData("Releases")]
    [InlineData("Release L0005")]
    [InlineData("Rel")]
    public async Task R10_RequestDisposition_OtherAction_IsRefused_AndNothingIsSaved(string action)
    {
        await FailL0005OnSpt02Async();
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);
        var before = await _calls.ReadEverythingAsync();

        var result = await McpTestClient.CallAsync(client, Tool, new() { ["lotNumber"] = "L0005", ["action"] = action, ["reason"] = "Please." });

        Assert.Equal($"'{action}' is not a decision. Choose Release, Rework or Scrap.", McpTestClient.Error(result, Tool));
        Assert.Equal(before, await _calls.ReadEverythingAsync());
    }

    // R10: only a lot on hold can get a request: Waiting, InProcess, Completed and Scrapped are refused.
    [Theory]
    [InlineData("L0003")]
    [InlineData("L0004")]
    [InlineData("L0001")]
    [InlineData("Scrapped")]
    public async Task R10_RequestDisposition_LotNotOnHold_IsRefused(string lotNumber)
    {
        if (lotNumber == "Scrapped")
        {
            await FailL0005OnSpt02Async();
            await _decisions.DecideAsync("L0005", DispositionAction.Scrap, "Scrap after 1030 nm.");
            lotNumber = "L0005";
        }

        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);
        var before = await _calls.ReadEverythingAsync();

        var result = await McpTestClient.CallAsync(client, Tool, new() { ["lotNumber"] = lotNumber, ["action"] = "Release", ["reason"] = "Please." });

        Assert.Equal($"{lotNumber} is not on hold, so there is nothing to decide.", McpTestClient.Error(result, Tool));
        Assert.Equal(before, await _calls.ReadEverythingAsync());
    }

    // R6: rework is for a Fail hold only: a Manual or EquipmentAlarm hold cannot ask for it.
    [Theory]
    [InlineData(HoldKind.Manual)]
    [InlineData(HoldKind.EquipmentAlarm)]
    public async Task R6_RequestDisposition_ReworkForANonFailHold_IsRefused(HoldKind kind)
    {
        await _decisions.HoldAsync("L0003", kind, 30);
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);

        var result = await McpTestClient.CallAsync(client, Tool, new() { ["lotNumber"] = "L0003", ["action"] = "Rework", ["reason"] = "Redo." });

        Assert.Equal("L0003 cannot be reworked. Rework is only for a lot with a failed measurement.", McpTestClient.Error(result, Tool));
    }

    // R6: rework once per lot. L0005 fails, is reworked, fails again: a second rework cannot be asked
    // for; release and scrap still can.
    [Fact]
    public async Task R6_RequestDisposition_SecondRework_IsRefused_ScrapCanStillBeAsked()
    {
        await FailL0005OnSpt02Async();
        await _decisions.DecideAsync("L0005", DispositionAction.Rework, "Rework once.");
        await _calls.RunStepAsync("L0005", 20, "SPT-03", 1030m);
        var failedTwice = await _calls.LoadLotAsync("L0005");
        Assert.Equal((LotStatus.OnHold, HoldKind.Fail, 1), (failedTwice.Status, failedTwice.HoldKind, failedTwice.ReworkCount));
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);

        var rework = await McpTestClient.CallAsync(client, Tool, new() { ["lotNumber"] = "L0005", ["action"] = "Rework", ["reason"] = "Again." });
        var scrap = await McpTestClient.CallAsync(client, Tool, new() { ["lotNumber"] = "L0005", ["action"] = "Scrap", ["reason"] = "Failed twice." });

        Assert.Equal("L0005 was already reworked once. Release or scrap it.", McpTestClient.Error(rework, Tool));
        Assert.Equal("Scrap", McpTestClient.Json(scrap).GetProperty("action").GetString());
    }

    // R10 + R11: one pending request per lot. After the engineer rejects it, the AI may ask again.
    [Fact]
    public async Task R11_RequestDisposition_SecondPendingRequestIsRefused_AfterARejectAskingAgainWorks()
    {
        await FailL0005OnSpt02Async();
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);

        var first = McpTestClient.Json(await McpTestClient.CallAsync(client, Tool, new() { ["lotNumber"] = "L0005", ["action"] = "Release", ["reason"] = "One." }));
        var duplicate = await McpTestClient.CallAsync(client, Tool, new() { ["lotNumber"] = "L0005", ["action"] = "Release", ["reason"] = "Two." });
        Assert.Equal("L0005 already has a request that waits for an engineer.", McpTestClient.Error(duplicate, Tool));

        await _decisions.RejectAsync(first.GetProperty("requestId").GetInt32(), "L0005");
        var again = McpTestClient.Json(await McpTestClient.CallAsync(client, Tool, new() { ["lotNumber"] = "L0005", ["action"] = "Scrap", ["reason"] = "Three." }));

        Assert.Equal("Pending", again.GetProperty("status").GetString());
        Assert.Equal(["Release | Rejected | eng.tan", "Scrap | Pending | null"], await SqlRows.ReadAsync(database,
            "SELECT RequestedAction, Status, DecidedBy FROM DispositionRequests ORDER BY Id"));
    }

    // R10: two requests for the same lot at the same moment. Exactly one is saved; the other gets a
    // clear refusal (the duplicate message, or the R7 message), never an unexplained error.
    [Fact]
    public async Task R10_TwoRequestsAtOnce_OneIsSaved_TheOtherIsRefusedClearly()
    {
        await FailL0005OnSpt02Async();
        await using var app = TestApp.Start(database, ShortRun);
        await using var first = await McpTestClient.ConnectAsync(app);
        await using var second = await McpTestClient.ConnectAsync(app);

        var results = await Task.WhenAll(
            McpTestClient.CallAsync(first, Tool, new() { ["lotNumber"] = "L0005", ["action"] = "Release", ["reason"] = "First." }),
            McpTestClient.CallAsync(second, Tool, new() { ["lotNumber"] = "L0005", ["action"] = "Scrap", ["reason"] = "Second." }));

        Assert.Single(results, r => r.IsError is not true);
        var refusal = McpTestClient.Error(Assert.Single(results, r => r.IsError is true), Tool);
        Assert.Contains(refusal, new[] { "L0005 already has a request that waits for an engineer.", ChangedBySomeoneElse });
        Assert.Single(await SqlRows.ReadAsync(database, "SELECT Id FROM DispositionRequests"));
    }

    // R10: the request changes nothing about the lot; R11 approve on the Holds page as the engineer runs
    // R6 (a Fail release moves to the next step) with "Approved AI request #<id>".
    [Fact]
    public async Task R11_EngineerApprovesTheAiRequestOnTheHoldsPage_TheLotIsReleased()
    {
        await FailL0005OnSpt02Async();
        var lotBefore = await _calls.LoadLotAsync("L0005");
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);
        var requestId = McpTestClient.Json(await McpTestClient.CallAsync(client, Tool, new()
        {
            ["lotNumber"] = "L0005", ["action"] = "Release", ["reason"] = "Only L0005 failed; release it."
        })).GetProperty("requestId").GetInt32();

        var lotWithRequest = await _calls.LoadLotAsync("L0005");
        Assert.Equal((lotBefore.Status, lotBefore.HoldKind, lotBefore.HoldReason, lotBefore.CurrentStepId, lotBefore.ReworkCount),
            (lotWithRequest.Status, lotWithRequest.HoldKind, lotWithRequest.HoldReason, lotWithRequest.CurrentStepId, lotWithRequest.ReworkCount));

        var page = new PageClient(app);
        await page.SwitchRoleAsync("Engineer");
        var holds = await page.GetAsync("/Holds");
        Assert.Contains($"id=\"request-{requestId}\"", holds);
        Assert.Contains("chip chip-source-Mcp\">Mcp</span>", holds);
        Assert.DoesNotContain("Simulate AI request", holds);

        var after = PageClient.Decoded(await page.PostAsync("/Holds?handler=Approve", new()
        {
            ["requestId"] = requestId.ToString(), ["rowVersion"] = RowVersionOnPage(holds, requestId)
        }));

        Assert.DoesNotContain(ChangedBySomeoneElse, after);
        var lot = await _calls.LoadLotAsync("L0005");
        Assert.Equal((LotStatus.Waiting, HoldKind.None, 30), (lot.Status, lot.HoldKind, lot.CurrentStep?.Sequence));
        var release = lot.Events.Last();
        Assert.Equal((LotEventType.Release, "eng.tan", EventSource.Web, $"Approved AI request #{requestId}"),
            (release.Type, release.UserName, release.Source, release.Comment));
        Assert.Equal($"Approved | eng.tan", Assert.Single(await SqlRows.ReadAsync(database, "SELECT Status, DecidedBy FROM DispositionRequests")));
    }

    // R11 reject on the Holds page: request Rejected, event DispositionRejected, the lot stays on hold.
    // R9: an operator's approve is refused.
    [Fact]
    public async Task R11_EngineerRejectsTheAiRequestOnTheHoldsPage_TheLotStaysOnHold_AnOperatorCannotApprove()
    {
        await FailL0005OnSpt02Async();
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);
        var requestId = McpTestClient.Json(await McpTestClient.CallAsync(client, Tool, new()
        {
            ["lotNumber"] = "L0005", ["action"] = "Release", ["reason"] = "Release it."
        })).GetProperty("requestId").GetInt32();

        var operatorPage = new PageClient(app);
        var operatorHolds = await operatorPage.GetAsync("/Holds");
        var refused = PageClient.Decoded(await operatorPage.PostAsync("/Holds?handler=Approve", new()
        {
            ["requestId"] = requestId.ToString(), ["rowVersion"] = RowVersionOnPage(operatorHolds, requestId)
        }));
        Assert.Contains("Only an engineer can approve an AI request.", refused);
        Assert.Equal("Pending", Assert.Single(await SqlRows.ReadAsync(database, "SELECT Status FROM DispositionRequests")));

        var page = new PageClient(app);
        await page.SwitchRoleAsync("Engineer");
        var holds = await page.GetAsync("/Holds");
        await page.PostAsync("/Holds?handler=Reject", new()
        {
            ["requestId"] = requestId.ToString(), ["rowVersion"] = RowVersionOnPage(holds, requestId)
        });

        var lot = await _calls.LoadLotAsync("L0005");
        Assert.Equal((LotStatus.OnHold, HoldKind.Fail, 20), (lot.Status, lot.HoldKind, lot.CurrentStep?.Sequence));
        Assert.Equal((LotEventType.DispositionRejected, "eng.tan"), (lot.Events.Last().Type, lot.Events.Last().UserName));
        Assert.Equal("Rejected | eng.tan", Assert.Single(await SqlRows.ReadAsync(database, "SELECT Status, DecidedBy FROM DispositionRequests")));
    }

    // R7 (Q32): the engineer opened the decision form before the AI asked. The request changed the
    // lot's RowVersion, so the old form gets the R7 message and the request stays pending.
    [Fact]
    public async Task R7_EngineerDecidesWithAFormFromBeforeTheAiRequest_GetsTheR7Message()
    {
        await FailL0005OnSpt02Async();
        var formRowVersion = (await _calls.LoadLotAsync("L0005")).RowVersion;
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);
        McpTestClient.Json(await McpTestClient.CallAsync(client, Tool, new() { ["lotNumber"] = "L0005", ["action"] = "Scrap", ["reason"] = "Scrap it." }));

        var exception = await Assert.ThrowsAsync<DomainException>(
            () => _decisions.DecideAsync("L0005", DispositionAction.Release, "Fine.", rowVersion: formRowVersion));

        Assert.Equal(ChangedBySomeoneElse, exception.Message);
        var lot = await _calls.LoadLotAsync("L0005");
        Assert.Equal((LotStatus.OnHold, HoldKind.Fail), (lot.Status, lot.HoldKind));
        Assert.Equal("Pending", Assert.Single(await SqlRows.ReadAsync(database, "SELECT Status FROM DispositionRequests")));
    }

    // R7 on approve: the lot changed after the engineer's Holds page was drawn. The approval gets the
    // R7 message; the request stays pending and the lot on hold.
    [Fact]
    public async Task R7_ApproveWithAStaleRowVersion_GetsTheR7Message_AndChangesNothing()
    {
        await FailL0005OnSpt02Async();
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);
        var requestId = McpTestClient.Json(await McpTestClient.CallAsync(client, Tool, new()
        {
            ["lotNumber"] = "L0005", ["action"] = "Release", ["reason"] = "Release it."
        })).GetProperty("requestId").GetInt32();
        var pageRowVersion = (await _calls.LoadLotAsync("L0005")).RowVersion;

        // Someone else changes the lot in between.
        await using (var db = database.CreateContext())
        {
            await db.Lots.Where(l => l.LotNumber == "L0005").ExecuteUpdateAsync(s => s.SetProperty(l => l.WaferCount, 23));
        }

        var before = await _calls.ReadEverythingAsync();
        await using (var db = database.CreateContext())
        {
            var exception = await Assert.ThrowsAsync<DomainException>(() => new LotService(db, new RecordingGateway())
                .ApproveRequestAsync(requestId, pageRowVersion, DispositionCalls.Engineer));
            Assert.Equal(ChangedBySomeoneElse, exception.Message);
        }

        Assert.Equal(before, await _calls.ReadEverythingAsync());
    }

    // R7 on the request itself: the lot changes between the request's read and its save. The request
    // is not saved and the AI gets the R7 message.
    [Fact]
    public async Task R7_RequestDisposition_WhenTheLotChangesMeanwhile_SavesNothing()
    {
        await FailL0005OnSpt02Async();
        var probe = new SaveProbe(async () =>
        {
            await using var other = database.CreateContext();
            await other.Lots.Where(l => l.LotNumber == "L0005").ExecuteUpdateAsync(s => s.SetProperty(l => l.WaferCount, 23));
        });

        var exception = await Assert.ThrowsAsync<DomainException>(
            () => _decisions.RequestAsync("L0005", DispositionAction.Release, "Release it.", probe: probe));

        Assert.Equal(ChangedBySomeoneElse, exception.Message);
        Assert.Empty(await SqlRows.ReadAsync(database, "SELECT Id FROM DispositionRequests"));
        Assert.DoesNotContain((await _calls.LoadLotAsync("L0005")).Events, e => e.Type == LotEventType.DispositionRequested);
    }

    // PLAN.md section 10: the Development-only "Simulate AI request" button is removed. A hand-made
    // POST to its old handler, with a valid antiforgery token, creates no request.
    [Fact]
    public async Task R10_OldSimulateAiRequestHandler_IsGone_AndCreatesNoRequest()
    {
        await FailL0005OnSpt02Async();
        await using var app = TestApp.Start(database, ShortRun);
        var http = app.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        var holds = await http.GetStringAsync("/Holds");
        Assert.DoesNotContain("SimulateAiRequest", holds);
        Assert.DoesNotContain("Simulate AI request", holds);
        var token = Regex.Match(holds, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;
        Assert.NotEqual("", token);

        var response = await http.PostAsync("/Holds?handler=SimulateAiRequest",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));

        output.WriteLine($"POST /Holds?handler=SimulateAiRequest: HTTP {(int)response.StatusCode}");
        Assert.Empty(await SqlRows.ReadAsync(database, "SELECT Id FROM DispositionRequests"));
    }

    // Demo step 4 without the simulator: L0005 fails 1030 on SPT-02 (R5).
    private async Task FailL0005OnSpt02Async()
    {
        await _calls.RunStepAsync("L0005", 10, "SPT-01", 200m);
        await _calls.RunStepAsync("L0005", 20, "SPT-02", 1030m);
    }

    // The hidden rowVersion field in the request's own form on the Holds page.
    private static string RowVersionOnPage(string html, int requestId)
    {
        var match = Regex.Match(html,
            $"name=\"requestId\" value=\"{requestId}\" />\\s*<input type=\"hidden\" name=\"rowVersion\" value=\"([^\"]+)\"");
        Assert.True(match.Success, $"No form for request #{requestId} on the Holds page.");
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }
}
