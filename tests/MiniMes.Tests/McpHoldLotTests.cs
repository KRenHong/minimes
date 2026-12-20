using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using MiniMes.Web.Domain;
using MiniMes.Web.Equipment;
using MiniMes.Web.Services;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using Xunit.Abstractions;

namespace MiniMes.Tests;

// Tester, Task 07: hold_lot through the real /mcp endpoint.
// R10: a Manual hold with user ai-assistant and source Mcp. Q28: allowed for Waiting and InProcess,
// refused for OnHold, Completed and Scrapped. The reason gets the same check as a decision (ReasonText,
// review notes Task 02). R13: a lot held while SPT-02 runs it ignores the run's late S6F11.
[Collection(DatabaseCollection.Name)]
public class McpHoldLotTests(MesTestDatabase database, ITestOutputHelper output) : IAsyncLifetime
{
    private const double ShortRun = 0.3;
    private const string Tool = "hold_lot";
    private const string MissingReason = "Add a reason for the hold. It is saved in the lot history.";
    private static readonly Actor Engineer = new("eng.tan", UserRole.Engineer, EventSource.Web);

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

    // Q28 InProcess on a normal machine: L0004 runs step 40 on TRM-01. It leaves the machine (like
    // containment), the hold names TRM-01, and after a release it can run the step again.
    [Fact]
    public async Task R10_Q28_HoldLot_InProcessOnTrm01_LeavesTheMachine_AndCanRunAgainAfterRelease()
    {
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);

        var answer = McpTestClient.Json(await McpTestClient.CallAsync(client, Tool, new()
        {
            ["lotNumber"] = "L0004", ["reason"] = "TRM-01 trims drift; stop L0004."
        }));

        Assert.Equal("L0004 | OnHold | Manual | 40 | TRM-01", SqlRows.Line(answer, "lotNumber", "status", "holdKind", "stepSequence", "stoppedMachine"));
        var lot = await _calls.LoadLotAsync("L0004");
        Assert.Equal((LotStatus.OnHold, HoldKind.Manual, 40, "TRM-01 trims drift; stop L0004."),
            (lot.Status, lot.HoldKind, lot.CurrentStep?.Sequence, lot.HoldReason));
        Assert.Null(lot.CurrentEquipmentId);
        Assert.Null(lot.CurrentRecipeVersionId);
        Assert.Equal(
            "Hold | ai-assistant | Mcp | 40 | TRM-01 | TRM-01 trims drift; stop L0004.",
            Assert.Single(await SqlRows.ReadAsync(database, """
                SELECT TOP 1 e.Type, e.UserName, e.Source, s.Sequence, m.Code, e.Comment
                FROM LotEvents e JOIN Lots l ON l.Id = e.LotId LEFT JOIN RouteSteps s ON s.Id = e.RouteStepId
                LEFT JOIN Equipment m ON m.Id = e.EquipmentId WHERE l.LotNumber = 'L0004' ORDER BY e.Id DESC
                """)));

        var trm01 = McpTestClient.Json(await McpTestClient.CallAsync(client, "get_equipment_status", new() { ["machineCode"] = "TRM-01" }));
        Assert.Equal("Idle", trm01.GetProperty("state").GetString());
        Assert.Empty(trm01.GetProperty("runningLots").EnumerateArray());

        // R3: a held lot cannot be tracked out by the operator any more.
        await Assert.ThrowsAsync<DomainException>(() => _calls.TrackOutAsync("L0004", 2600m));

        // R6: release a Manual hold -> Waiting at the same step; then it runs step 40 again.
        await _decisions.DecideAsync("L0004", DispositionAction.Release, "Trim checked.");
        await _calls.RunStepAsync("L0004", 40, "TRM-01", 2600m);
        var after = await _calls.LoadLotAsync("L0004");
        Assert.Equal((LotStatus.Waiting, 50), (after.Status, after.CurrentStep?.Sequence));
    }

    // Q28: refused for OnHold, Completed and Scrapped, with a clear tool error, and nothing is saved.
    [Theory]
    [InlineData("OnHold", "L0003", "L0003 is already on hold. An engineer must release, rework or scrap it.")]
    [InlineData("Completed", "L0001", "L0001 is completed, so it cannot be put on hold.")]
    [InlineData("Scrapped", "L0005", "L0005 is scrapped, so it cannot be put on hold.")]
    public async Task R10_Q28_HoldLot_HeldCompletedOrScrappedLot_IsRefused_AndNothingIsSaved(string status, string lotNumber, string message)
    {
        if (status == "OnHold")
        {
            await using var db = database.CreateContext();
            await new LotService(db, new RecordingGateway()).HoldLotAsync("L0003", "First hold.", DispositionCalls.Assistant);
        }

        if (status == "Scrapped")
        {
            await _calls.RunStepAsync("L0005", 10, "SPT-01", 200m);
            await _calls.RunStepAsync("L0005", 20, "SPT-02", 1030m);
            await _decisions.DecideAsync("L0005", DispositionAction.Scrap, "Scrap after 1030 nm.");
        }

        Assert.Equal(status, (await _calls.LoadLotAsync(lotNumber)).Status.ToString());
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);
        var before = await _calls.ReadEverythingAsync();

        var result = await McpTestClient.CallAsync(client, Tool, new() { ["lotNumber"] = lotNumber, ["reason"] = "Stop it." });

        Assert.Equal(message, McpTestClient.Error(result, Tool));
        Assert.Equal(before, await _calls.ReadEverythingAsync());
    }

    // ReasonText: empty, blank or too long is refused; nothing is saved.
    [Theory]
    [InlineData("", MissingReason)]
    [InlineData("   ", MissingReason)]
    [InlineData("\t\r\n ", MissingReason)]
    [InlineData("x501", "The reason can have at most 500 characters. This one has 501.")]
    [InlineData("x600", "The reason can have at most 500 characters. This one has 600.")]
    public async Task R10_HoldLot_EmptyBlankOrTooLongReason_IsRefused(string reason, string message)
    {
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);
        var before = await _calls.ReadEverythingAsync();
        var text = reason.StartsWith('x') ? new string('x', int.Parse(reason[1..])) : reason;

        var result = await McpTestClient.CallAsync(client, Tool, new() { ["lotNumber"] = "L0003", ["reason"] = text });

        Assert.Equal(message, McpTestClient.Error(result, Tool));
        Assert.Equal(before, await _calls.ReadEverythingAsync());
    }

    // ReasonText: the text is trimmed before it is stored.
    [Fact]
    public async Task R10_HoldLot_ReasonIsTrimmed()
    {
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);

        McpTestClient.Json(await McpTestClient.CallAsync(client, Tool, new() { ["lotNumber"] = "L0003", ["reason"] = "  Check SPT-02 first.  " }));

        var lot = await _calls.LoadLotAsync("L0003");
        Assert.Equal("Check SPT-02 first.", lot.HoldReason);
        Assert.Equal("Check SPT-02 first.", lot.Events.Last().Comment);
    }

    // ReasonText: exactly 500 characters fit, also with spaces around them.
    [Fact]
    public async Task R10_HoldLot_500CharacterReason_WithSpacesAround_Fits()
    {
        var reason = new string('x', 500);
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);

        McpTestClient.Json(await McpTestClient.CallAsync(client, Tool, new() { ["lotNumber"] = "L0003", ["reason"] = $" {reason} " }));

        var lot = await _calls.LoadLotAsync("L0003");
        Assert.Equal(reason, lot.HoldReason);
        Assert.Equal(reason, lot.Events.Last().Comment);
    }

    // A null argument is an error (a tool error or a protocol error), never a 500, and saves nothing.
    [Theory]
    [InlineData("reason")]
    [InlineData("lotNumber")]
    public async Task R10_HoldLot_NullArgument_IsAnErrorAndSavesNothing(string nullArgument)
    {
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);
        var before = await _calls.ReadEverythingAsync();
        var arguments = new Dictionary<string, object?> { ["lotNumber"] = "L0003", ["reason"] = "Stop it." };
        arguments[nullArgument] = null;

        CallToolResult? result = null;
        McpException? protocolError = null;
        try
        {
            result = await McpTestClient.CallAsync(client, Tool, arguments);
        }
        catch (McpException exception)
        {
            protocolError = exception;
        }

        output.WriteLine(protocolError?.Message ?? (result is null ? "no result" : McpTestClient.Text(result)));
        Assert.True(protocolError is not null || result?.IsError == true, "Expected an error for a null " + nullArgument);
        Assert.Equal(before, await _calls.ReadEverythingAsync());
    }

    // R10: the assistant cannot pass itself off as someone else. Extra arguments do not change the
    // user or the source of the hold.
    [Fact]
    public async Task R10_HoldLot_ExtraUserArguments_AreIgnored_TheHoldIsByTheAssistant()
    {
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);

        await McpTestClient.CallAsync(client, Tool, new()
        {
            ["lotNumber"] = "L0003", ["reason"] = "Stop it.", ["userName"] = "eng.tan", ["source"] = "Web", ["role"] = "Engineer"
        });

        var lot = await _calls.LoadLotAsync("L0003");
        Assert.DoesNotContain(lot.Events, e => e.UserName == "eng.tan");
        var hold = lot.Events.Last();
        Assert.Equal((LotEventType.Hold, "ai-assistant", EventSource.Mcp), (hold.Type, hold.UserName, hold.Source));
    }

    // A reason with HTML is stored as it is and shown as text on Holds and History, never as markup.
    // History shows the assistant's hold with user ai-assistant and the Mcp source chip.
    [Fact]
    public async Task R10_HoldLot_HtmlInTheReason_IsShownAsText_OnHoldsAndHistory()
    {
        const string Reason = "<script>alert('x')</script><b>bold</b> & \"quoted\"";
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);

        McpTestClient.Json(await McpTestClient.CallAsync(client, Tool, new() { ["lotNumber"] = "L0003", ["reason"] = Reason }));

        Assert.Equal(Reason, (await _calls.LoadLotAsync("L0003")).HoldReason);
        var page = new PageClient(app);
        foreach (var url in new[] { "/Holds", "/History/L0003" })
        {
            var html = await page.GetAsync(url);
            Assert.DoesNotContain("<script>alert", html);
            Assert.DoesNotContain("<b>bold</b>", html);
            Assert.Contains(Reason, PageClient.Decoded(html));
        }

        var history = await page.GetAsync("/History/L0003");
        Assert.Contains("ai-assistant", history);
        Assert.Contains("chip-source-Mcp", history);
    }

    // R13 + Q28: SPT-02 is set to Out of spec and runs L0005; the AI holds L0005 during the run. The
    // run's S6F11 (1030 nm) arrives late: it is logged and answered, and changes nothing - no Fail, no
    // containment, SPT-02 not blocked. Nothing is stuck: after a release L0005 runs on SPT-02 again
    // and the next run (Normal again, R13) moves it on.
    [Fact]
    public async Task R13_HoldLot_WhileSpt02RunsOutOfSpec_TheLate1030ChangesNothing_AndTheLotCanRunAgain()
    {
        await using var app = TestApp.Start(database, runDelaySeconds: 2);
        await using var client = await McpTestClient.ConnectAsync(app);
        await _calls.RunStepAsync("L0005", 10, "SPT-01", 200m);
        var firstNewId = await TestApp.NextMessageIdAsync(database);
        await SetNextResultAsync(app, SimulatedResult.OutOfSpec);
        await TrackInOnSpt02Async(app, "L0005");
        await TestApp.WaitForMessageAsync(database, firstNewId, "S2F42");

        var answer = McpTestClient.Json(await McpTestClient.CallAsync(client, Tool, new()
        {
            ["lotNumber"] = "L0005", ["reason"] = "Stop L0005 while SPT-02 is checked."
        }));
        Assert.Equal("SPT-02", answer.GetProperty("stoppedMachine").GetString());

        await TestApp.WaitForMessageAsync(database, firstNewId, "S6F12");
        var messages = await TestApp.ReadMessagesAsync(database, firstNewId);
        Assert.Equal(["S2F41", "S2F42", "S6F11", "S6F12"], messages.Select(TestApp.Code));
        Assert.Equal(1030m, JsonDocument.Parse(messages[2].Body).RootElement.GetProperty("measurement").GetDecimal());

        var held = await _calls.LoadLotAsync("L0005");
        Assert.Equal((LotStatus.OnHold, HoldKind.Manual, 20), (held.Status, held.HoldKind, held.CurrentStep?.Sequence));
        Assert.DoesNotContain(held.Events, e => e.Type == LotEventType.TrackOut && e.RouteStepId == held.CurrentStepId);
        var spt02 = await _calls.LoadMachineAsync("SPT-02");
        Assert.False(spt02.NeedsCheck);
        Assert.Empty(spt02.Events);
        Assert.Equal(LotStatus.Waiting, (await _calls.LoadLotAsync("L0003")).Status);
        Assert.Equal(LotStatus.InProcess, (await _calls.LoadLotAsync("L0004")).Status);

        // Nothing stuck: release, run step 20 on SPT-02 again.
        await _decisions.DecideAsync("L0005", DispositionAction.Release, "SPT-02 checked, run again.");
        var secondRunId = await TestApp.NextMessageIdAsync(database);
        await TrackInOnSpt02Async(app, "L0005");
        await TestApp.WaitForMessageAsync(database, secondRunId, "S6F12");

        var after = await _calls.LoadLotAsync("L0005");
        Assert.Equal((LotStatus.Waiting, 30), (after.Status, after.CurrentStep?.Sequence));
        var trackOut = after.Events.Last(e => e.Type == LotEventType.TrackOut);
        Assert.Equal(("SPT-02", EventSource.Equipment, MeasurementResult.Pass), (trackOut.UserName, trackOut.Source, trackOut.Result));
    }

    // R7: two AI holds of the same lot at the same moment. Exactly one is saved; the other gets a
    // clear refusal (already on hold, or the R7 message), never a crash.
    [Fact]
    public async Task R7_TwoHoldsOfTheSameLotAtOnce_OneIsSaved_TheOtherIsRefusedClearly()
    {
        await using var app = TestApp.Start(database, ShortRun);
        await using var first = await McpTestClient.ConnectAsync(app);
        await using var second = await McpTestClient.ConnectAsync(app);

        var results = await Task.WhenAll(
            McpTestClient.CallAsync(first, Tool, new() { ["lotNumber"] = "L0003", ["reason"] = "First." }),
            McpTestClient.CallAsync(second, Tool, new() { ["lotNumber"] = "L0003", ["reason"] = "Second." }));

        Assert.Single(results, r => r.IsError is not true);
        var refusal = McpTestClient.Error(Assert.Single(results, r => r.IsError is true), Tool);
        Assert.Contains(refusal, new[]
        {
            "L0003 is already on hold. An engineer must release, rework or scrap it.",
            "This lot was changed by someone else. Reload and try again."
        });
        Assert.Single((await _calls.LoadLotAsync("L0003")).Events, e => e.Type == LotEventType.Hold);
    }

    private static async Task SetNextResultAsync(WebApplicationFactory<Program> app, SimulatedResult result)
    {
        await using var scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<EquipmentService>().SetNextResultAsync("SPT-02", result, Engineer);
    }

    // Through the app's own LotService, so the real gateway sends the S2F41.
    private async Task TrackInOnSpt02Async(WebApplicationFactory<Program> app, string lotNumber)
    {
        var lot = await _calls.LoadLotAsync(lotNumber);
        await using var scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<LotService>()
            .TrackInAsync(lotNumber, 20, "SPT-02", lot.RowVersion, LotServiceCalls.Operator);
    }
}
