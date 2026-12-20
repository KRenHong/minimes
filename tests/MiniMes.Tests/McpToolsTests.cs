using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using MiniMes.Web.Domain;
using MiniMes.Web.Services;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace MiniMes.Tests;

// Task 07 end to end: the official C# SDK client talks to the app's /mcp endpoint (the real Program.cs,
// started by TestApp), lists and calls every tool, reads the resource and gets the prompt. R10: the
// assistant has exactly two write tools, and a rule's refusal comes back as a readable tool error.
[Collection(DatabaseCollection.Name)]
public class McpToolsTests(MesTestDatabase database) : IAsyncLifetime
{
    private const double ShortRun = 0.3;

    private static readonly string[] ReadTools =
    [
        "get_equipment_status", "get_lot_history", "get_lots_on_hold", "get_spc_summary",
        "get_step_spec", "get_tool_excursions", "get_yield_by_tool"
    ];

    private readonly LotServiceCalls _calls = new(database);

    public Task InitializeAsync()
    {
        return database.ResetAsync();
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    // PLAN.md Task 07: 7 read tools, 2 write tools, the resource and the prompt.
    [Fact]
    public async Task Lists_SevenReadTools_TwoWriteTools_TheResource_AndThePrompt()
    {
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);

        var tools = await client.ListToolsAsync();

        Assert.Equal([.. ReadTools, "hold_lot", "request_disposition"], tools.Select(t => t.Name).Order());
        foreach (var tool in tools)
        {
            Assert.False(string.IsNullOrWhiteSpace(tool.ProtocolTool.Description), tool.Name);
            Assert.Equal(false, tool.ProtocolTool.Annotations?.OpenWorldHint);
        }

        Assert.All(tools.Where(t => ReadTools.Contains(t.Name)), t => Assert.Equal(true, t.ProtocolTool.Annotations?.ReadOnlyHint));
        var hold = tools.Single(t => t.Name == "hold_lot").ProtocolTool.Annotations;
        var request = tools.Single(t => t.Name == "request_disposition").ProtocolTool.Annotations;
        Assert.Equal(((bool?)false, (bool?)true), (hold?.ReadOnlyHint, hold?.DestructiveHint));
        Assert.Equal(((bool?)false, (bool?)false), (request?.ReadOnlyHint, request?.DestructiveHint));

        // Every parameter has a description, so the AI knows what to send.
        var schema = tools.Single(t => t.Name == "request_disposition").ProtocolTool.InputSchema;
        foreach (var parameter in new[] { "lotNumber", "action", "reason" })
        {
            Assert.False(string.IsNullOrWhiteSpace(schema.GetProperty("properties").GetProperty(parameter).GetProperty("description").GetString()));
        }

        var resource = Assert.Single(await client.ListResourcesAsync());
        Assert.Equal(("mes://route/BAW-2600A", "application/json"), (resource.Uri, resource.ProtocolResource.MimeType));

        var prompt = Assert.Single(await client.ListPromptsAsync());
        Assert.Equal("investigate_hold", prompt.Name);
        var argument = Assert.Single(prompt.ProtocolPrompt.Arguments ?? []);
        Assert.Equal(("lotNumber", (bool?)true), (argument.Name, argument.Required));
    }

    // R10: there is no tool for anything else. Asking for one is refused by the protocol.
    [Theory]
    [InlineData("release_lot")]
    [InlineData("track_in")]
    [InlineData("clear_machine")]
    public async Task R10_ToolsThatDoNotExist_AreRefused(string tool)
    {
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);
        var before = await _calls.ReadEverythingAsync();

        var exception = await Assert.ThrowsAnyAsync<McpException>(() => McpTestClient.CallAsync(client, tool));

        Assert.Contains(tool, exception.Message);
        Assert.Equal(before, await _calls.ReadEverythingAsync());
    }

    // After demo step 4 (L0005 fails 1030 on SPT-02): the three held lots.
    [Fact]
    public async Task GetLotsOnHold_AfterAFailOnSpt02_ListsTheFailedAndTheContainedLots()
    {
        await FailL0005OnSpt02Async();
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);

        var lots = McpTestClient.Json(await McpTestClient.CallAsync(client, "get_lots_on_hold")).EnumerateArray().ToList();

        Assert.Equal(
            ["L0003 30 Containment", "L0004 40 Containment", "L0005 20 Fail"],
            lots.Select(l => $"{l.GetProperty("lotNumber").GetString()} {l.GetProperty("stepSequence").GetInt32()} {l.GetProperty("holdKind").GetString()}"));
        Assert.Contains("which just failed L0005", lots[0].GetProperty("holdReason").GetString());
        Assert.Equal(JsonValueKind.Null, lots[0].GetProperty("pendingRequest").ValueKind);
    }

    [Fact]
    public async Task GetLotHistory_ShowsEveryEvent_WithTheLimitsOfThatTime_AndTheSource()
    {
        await FailL0005OnSpt02Async();
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);

        var history = McpTestClient.Json(await McpTestClient.CallAsync(client, "get_lot_history", new() { ["lotNumber"] = "L0005" }));

        Assert.Equal(("OnHold", "Fail", 20), (history.GetProperty("status").GetString(), history.GetProperty("holdKind").GetString(), history.GetProperty("currentStepSequence").GetInt32()));
        var events = history.GetProperty("events").EnumerateArray().ToList();
        Assert.Equal(["Created", "TrackIn", "TrackOut", "TrackIn", "TrackOut", "Hold"], events.Select(e => e.GetProperty("type").GetString()));

        var fail = events[4];
        Assert.Equal((1030m, "nm", "Fail"), (fail.GetProperty("measurement").GetDecimal(), fail.GetProperty("unit").GetString(), fail.GetProperty("result").GetString()));
        Assert.Equal(("SPT-02", "Equipment", "SPT-02"), (fail.GetProperty("userName").GetString(), fail.GetProperty("source").GetString(), fail.GetProperty("machineCode").GetString()));
        Assert.Equal(("ALN-1000", 2, 985m, 1015m), (fail.GetProperty("recipeName").GetString(), fail.GetProperty("recipeVersion").GetInt32(), fail.GetProperty("lsl").GetDecimal(), fail.GetProperty("usl").GetDecimal()));

        // Local time with its offset, so the time is exact and readable.
        var time = fail.GetProperty("time").GetDateTimeOffset();
        Assert.Equal(TimeZoneInfo.Local.GetUtcOffset(time.UtcDateTime), time.Offset);
        Assert.Equal(JsonValueKind.Null, events[5].GetProperty("unit").ValueKind);
    }

    [Fact]
    public async Task GetStepSpec_GivesTheActiveVersion_TheOtherVersions_AndTheQualifiedMachines()
    {
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);

        var spec = McpTestClient.Json(await McpTestClient.CallAsync(client, "get_step_spec", new() { ["stepSequence"] = 20 }));

        Assert.Equal("ALN-1000", spec.GetProperty("recipeName").GetString());
        Assert.Equal(["SPT-02", "SPT-03"], spec.GetProperty("qualifiedMachines").EnumerateArray().Select(m => m.GetString()));
        var active = spec.GetProperty("activeVersion");
        Assert.Equal((2, true, 985m, 992m, 1000m, 1008m, 1015m),
            (active.GetProperty("version").GetInt32(), active.GetProperty("isActive").GetBoolean(), active.GetProperty("lsl").GetDecimal(),
             active.GetProperty("lcl").GetDecimal(), active.GetProperty("target").GetDecimal(), active.GetProperty("ucl").GetDecimal(), active.GetProperty("usl").GetDecimal()));
        var older = Assert.Single(spec.GetProperty("otherVersions").EnumerateArray());
        Assert.Equal((1, false, 980m, 1020m), (older.GetProperty("version").GetInt32(), older.GetProperty("isActive").GetBoolean(), older.GetProperty("lsl").GetDecimal(), older.GetProperty("usl").GetDecimal()));
    }

    // "Is SPT-02 the problem?": SPC, yield, excursions and status all point at SPT-02 after demo step 4.
    [Fact]
    public async Task IsSpt02TheProblem_SpcYieldExcursionsAndStatus_AllShowTheFail()
    {
        await FailL0005OnSpt02Async();
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);
        var spt02 = new Dictionary<string, object?> { ["machineCode"] = "SPT-02" };

        var spc = Assert.Single(McpTestClient.Json(await McpTestClient.CallAsync(client, "get_spc_summary", spt02)).EnumerateArray());
        Assert.Equal((20, "ALN-1000", 2, 4, 1011.25m),
            (spc.GetProperty("stepSequence").GetInt32(), spc.GetProperty("recipeName").GetString(), spc.GetProperty("recipeVersion").GetInt32(),
             spc.GetProperty("runs").GetInt32(), spc.GetProperty("mean").GetDecimal()));
        Assert.True(spc.GetProperty("cpk").GetDecimal() < 1m);

        var yields = McpTestClient.Json(await McpTestClient.CallAsync(client, "get_yield_by_tool")).EnumerateArray().ToList();
        var spt02Yield = yields.Single(y => y.GetProperty("machineCode").GetString() == "SPT-02");
        Assert.Equal((4, 3, 1, 75m),
            (spt02Yield.GetProperty("runs").GetInt32(), spt02Yield.GetProperty("pass").GetInt32(), spt02Yield.GetProperty("fail").GetInt32(), spt02Yield.GetProperty("yieldPercent").GetDecimal()));
        Assert.Equal(100m, yields.Single(y => y.GetProperty("machineCode").GetString() == "SPT-03").GetProperty("yieldPercent").GetDecimal());

        var excursions = McpTestClient.Json(await McpTestClient.CallAsync(client, "get_tool_excursions", spt02));
        Assert.True(excursions.GetProperty("needsCheck").GetBoolean());
        var trackOut = Assert.Single(excursions.GetProperty("outOfLimitTrackOuts").EnumerateArray());
        Assert.Equal(("L0005", 1030m, "Fail"), (trackOut.GetProperty("lotNumber").GetString(), trackOut.GetProperty("measurement").GetDecimal(), trackOut.GetProperty("result").GetString()));
        // The three holds have the same time (one save), so their order among themselves is not fixed.
        var holds = excursions.GetProperty("holdsCaused").EnumerateArray().ToList();
        Assert.Equal(["L0003", "L0004", "L0005"], holds.Select(h => h.GetProperty("lotNumber").GetString()).Order());
        Assert.StartsWith("Auto hold:", holds.Single(h => h.GetProperty("lotNumber").GetString() == "L0005").GetProperty("comment").GetString());
        Assert.All(holds.Where(h => h.GetProperty("lotNumber").GetString() != "L0005"),
            h => Assert.StartsWith("Containment:", h.GetProperty("comment").GetString()));
        Assert.Equal(["L0001"], excursions.GetProperty("completedLotsToReview").EnumerateArray().Select(l => l.GetString()));

        var status = McpTestClient.Json(await McpTestClient.CallAsync(client, "get_equipment_status", spt02));
        Assert.Equal(("Blocked", true, true), (status.GetProperty("state").GetString(), status.GetProperty("needsCheck").GetBoolean(), status.GetProperty("isSimulated").GetBoolean()));
        Assert.Equal("L0005: AlN thickness 1030 nm is outside spec 985–1015 nm on SPT-02.", status.GetProperty("failReason").GetString());
        Assert.Equal(JsonValueKind.Null, status.GetProperty("lastAlarm").ValueKind);
        Assert.Equal([20], status.GetProperty("qualifiedSteps").EnumerateArray().Select(s => s.GetInt32()));
        var messages = status.GetProperty("lastMessages").EnumerateArray().ToList();
        Assert.InRange(messages.Count, 1, 20);
        Assert.Equal(("S6F11", "L0005", "EquipmentToHost"), (messages[0].GetProperty("code").GetString(), messages[0].GetProperty("lotNumber").GetString(), messages[0].GetProperty("direction").GetString()));
    }

    // Excursions only count holds that a Fail caused: an alarm hold (R14) is not one, and the review
    // list is empty while no failed measurement keeps the machine blocked.
    [Fact]
    public async Task GetToolExcursions_FreshSeed_HasNoExcursions_AndStatusIsIdle()
    {
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);
        var spt02 = new Dictionary<string, object?> { ["machineCode"] = "SPT-02" };

        var excursions = McpTestClient.Json(await McpTestClient.CallAsync(client, "get_tool_excursions", spt02));
        Assert.Empty(excursions.GetProperty("outOfLimitTrackOuts").EnumerateArray());
        Assert.Empty(excursions.GetProperty("holdsCaused").EnumerateArray());
        Assert.Empty(excursions.GetProperty("completedLotsToReview").EnumerateArray());

        var status = McpTestClient.Json(await McpTestClient.CallAsync(client, "get_equipment_status", spt02));
        Assert.Equal("Idle", status.GetProperty("state").GetString());
        Assert.Equal(12, status.GetProperty("lastMessages").GetArrayLength());

        var trm01 = McpTestClient.Json(await McpTestClient.CallAsync(client, "get_equipment_status", new() { ["machineCode"] = "TRM-01" }));
        Assert.Equal(("Processing L0004", false), (trm01.GetProperty("state").GetString(), trm01.GetProperty("isSimulated").GetBoolean()));
    }

    [Fact]
    public async Task Resource_Route_HasEveryStep_EveryVersion_AndTheQualification()
    {
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);

        var result = await client.ReadResourceAsync("mes://route/BAW-2600A");

        var contents = Assert.IsType<TextResourceContents>(Assert.Single(result.Contents));
        Assert.Equal("application/json", contents.MimeType);
        var route = JsonDocument.Parse(contents.Text).RootElement;
        Assert.Equal("BAW-2600A", route.GetProperty("productCode").GetString());
        var steps = route.GetProperty("steps").EnumerateArray().ToList();
        Assert.Equal([10, 20, 30, 40, 50], steps.Select(s => s.GetProperty("sequence").GetInt32()));
        Assert.Equal(["SPT-02", "SPT-03"], steps[1].GetProperty("qualifiedMachines").EnumerateArray().Select(m => m.GetString()));
        Assert.Equal(["2 True", "1 False"], steps[1].GetProperty("versions").EnumerateArray()
            .Select(v => $"{v.GetProperty("version").GetInt32()} {v.GetProperty("isActive").GetBoolean()}"));
    }

    [Fact]
    public async Task Prompt_InvestigateHold_NamesTheLot_TheToolsInOrder_AndNeverReleases()
    {
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);

        var result = await client.GetPromptAsync("investigate_hold", new Dictionary<string, object?> { ["lotNumber"] = "L0003" });

        var message = Assert.Single(result.Messages);
        Assert.Equal(Role.User, message.Role);
        var text = Assert.IsType<TextContentBlock>(message.Content).Text;
        Assert.Contains("lot L0003", text);
        var order = new[] { "get_lot_history", "get_spc_summary", "get_equipment_status", "get_tool_excursions", "request_disposition" }
            .Select(tool => text.IndexOf(tool, StringComparison.Ordinal)).ToList();
        Assert.DoesNotContain(-1, order);
        Assert.Equal(order.Order(), order);
        Assert.Contains("never say that the lot was released", text);
    }

    // Demo step 7: "Release L0003" only creates a pending request. The engineer sees it on Holds with
    // the source Mcp, the history has it, and approving it runs R6 (R11).
    [Fact]
    public async Task DemoStep7_ReleaseL0003_OnlyCreatesAPendingRequest_ThatAnEngineerApproves()
    {
        await FailL0005OnSpt02Async();
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);

        var answer = McpTestClient.Json(await McpTestClient.CallAsync(client, "request_disposition", new()
        {
            ["lotNumber"] = "L0003", ["action"] = "release", ["reason"] = "SPT-02 failed L0005 only; L0003 measured 1006 there."
        }));

        Assert.Equal(("L0003", "Release", "Pending", "ai-assistant", "Mcp"),
            (answer.GetProperty("lotNumber").GetString(), answer.GetProperty("action").GetString(), answer.GetProperty("status").GetString(),
             answer.GetProperty("requestedBy").GetString(), answer.GetProperty("source").GetString()));
        var lot = await _calls.LoadLotAsync("L0003");
        Assert.Equal((LotStatus.OnHold, HoldKind.Containment), (lot.Status, lot.HoldKind));
        Assert.Equal((LotEventType.DispositionRequested, "ai-assistant", EventSource.Mcp), (lot.Events.Last().Type, lot.Events.Last().UserName, lot.Events.Last().Source));

        var held = McpTestClient.Json(await McpTestClient.CallAsync(client, "get_lots_on_hold")).EnumerateArray()
            .Single(l => l.GetProperty("lotNumber").GetString() == "L0003");
        Assert.Equal("Pending", held.GetProperty("pendingRequest").GetProperty("status").GetString());

        var page = new PageClient(app);
        var holds = PageClient.Decoded(await page.GetAsync("/Holds"));
        Assert.Contains("chip chip-source-Mcp\">Mcp</span>", holds);
        Assert.Contains("ai-assistant: SPT-02 failed L0005 only; L0003 measured 1006 there.", holds);
        Assert.DoesNotContain("Simulate AI request", holds);
        Assert.Contains("chip-source-Mcp", await page.GetAsync("/History/L0003"));

        var requestId = answer.GetProperty("requestId").GetInt32();
        await using (var scope = app.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<LotService>()
                .ApproveRequestAsync(requestId, lot.RowVersion, new Actor("eng.tan", UserRole.Engineer, EventSource.Web));
        }

        var released = await _calls.LoadLotAsync("L0003");
        Assert.Equal((LotStatus.Waiting, 30), (released.Status, released.CurrentStep?.Sequence));
        Assert.Equal($"Approved AI request #{requestId}", released.Events.Last().Comment);
    }

    [Fact]
    public async Task HoldLot_WaitingLot_IsHeldManually_AsTheAssistant()
    {
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);

        var answer = McpTestClient.Json(await McpTestClient.CallAsync(client, "hold_lot", new()
        {
            ["lotNumber"] = "L0003", ["reason"] = "Check the SPT-02 data before step 30."
        }));

        Assert.Equal(("OnHold", "Manual", 30), (answer.GetProperty("status").GetString(), answer.GetProperty("holdKind").GetString(), answer.GetProperty("stepSequence").GetInt32()));
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("stoppedMachine").ValueKind);
        Assert.Contains("Only an engineer can release or scrap it", answer.GetProperty("message").GetString());

        var lot = await _calls.LoadLotAsync("L0003");
        Assert.Equal((LotStatus.OnHold, HoldKind.Manual, "Check the SPT-02 data before step 30."), (lot.Status, lot.HoldKind, lot.HoldReason));
        var hold = lot.Events.Last();
        Assert.Equal((LotEventType.Hold, "ai-assistant", EventSource.Mcp), (hold.Type, hold.UserName, hold.Source));
    }

    // Q28 with the real simulator: L0005 is held while SPT-02 runs it. The run's S6F11 still arrives
    // and is answered, but it is the "late S6F11" of R13: logged, nothing else changes.
    [Fact]
    public async Task HoldLot_WhileSpt02RunsTheLot_TheLateS6F11IsLoggedAndChangesNothing()
    {
        await using var app = TestApp.Start(database, runDelaySeconds: 2);
        await using var client = await McpTestClient.ConnectAsync(app);
        var firstNewId = await TestApp.NextMessageIdAsync(database);
        await _calls.RunStepAsync("L0005", 10, "SPT-01", 200m);
        var lot = await _calls.LoadLotAsync("L0005");
        await using (var scope = app.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<LotService>()
                .TrackInAsync("L0005", 20, "SPT-02", lot.RowVersion, LotServiceCalls.Operator);
        }

        await TestApp.WaitForMessageAsync(database, firstNewId, "S2F42");
        var answer = McpTestClient.Json(await McpTestClient.CallAsync(client, "hold_lot", new()
        {
            ["lotNumber"] = "L0005", ["reason"] = "Stop L0005, SPT-02 needs a look first."
        }));
        Assert.Equal("SPT-02", answer.GetProperty("stoppedMachine").GetString());
        Assert.Contains("the report of that run will be logged and change nothing", answer.GetProperty("message").GetString());

        await TestApp.WaitForMessageAsync(database, firstNewId, "S6F12");

        var messages = await TestApp.ReadMessagesAsync(database, firstNewId);
        Assert.Equal(["S2F41", "S2F42", "S6F11", "S6F12"], messages.Select(TestApp.Code));
        Assert.All(messages, m => Assert.Equal(lot.Id, m.LotId));

        var after = await _calls.LoadLotAsync("L0005");
        Assert.Equal((LotStatus.OnHold, HoldKind.Manual, 20), (after.Status, after.HoldKind, after.CurrentStep?.Sequence));
        Assert.Equal(LotEventType.Hold, after.Events.Last().Type);
        Assert.DoesNotContain(after.Events, e => e.Type == LotEventType.TrackOut && e.RouteStepId == after.CurrentStepId);
        Assert.False((await _calls.LoadMachineAsync("SPT-02")).NeedsCheck);
        Assert.Equal(LotStatus.Waiting, (await _calls.LoadLotAsync("L0003")).Status);
    }

    // Every refusal is a tool error with the rule's message, not a protocol error or an HTTP 500, and
    // saves nothing.
    [Theory]
    [InlineData("hold_lot", "L9999", "Stop it.", "There is no lot L9999.")]
    [InlineData("hold_lot", "L0001", "Stop it.", "L0001 is completed, so it cannot be put on hold.")]
    [InlineData("hold_lot", "L0003", "  ", "Add a reason for the hold. It is saved in the lot history.")]
    [InlineData("hold_lot", "L0003", "x501", "The reason can have at most 500 characters. This one has 501.")]
    [InlineData("request_disposition", "L0003", "Please release.", "L0003 is not on hold, so there is nothing to decide.")]
    [InlineData("request_disposition", "L9999", "Please release.", "There is no lot L9999.")]
    public async Task WriteTools_RefusedByARule_AnswerWithTheRuleMessage_AndSaveNothing(
        string tool, string lotNumber, string reason, string message)
    {
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);
        var before = await _calls.ReadEverythingAsync();
        var arguments = new Dictionary<string, object?>
        {
            ["lotNumber"] = lotNumber,
            ["reason"] = reason == "x501" ? new string('x', 501) : reason
        };
        if (tool == "request_disposition")
        {
            arguments["action"] = "Release";
        }

        var result = await McpTestClient.CallAsync(client, tool, arguments);

        Assert.Equal(message, McpTestClient.Error(result, tool));
        Assert.Equal(before, await _calls.ReadEverythingAsync());
    }

    [Fact]
    public async Task WriteTools_OnALotAlreadyHeldOrRequested_AreRefused()
    {
        await FailL0005OnSpt02Async();
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);

        const string Hold = "hold_lot";
        const string Request = "request_disposition";

        Assert.Equal("L0005 is already on hold. An engineer must release, rework or scrap it.", McpTestClient.Error(
            await McpTestClient.CallAsync(client, Hold, new() { ["lotNumber"] = "L0005", ["reason"] = "Stop it." }), Hold));

        Assert.Equal("'Approve' is not a decision. Choose Release, Rework or Scrap.", McpTestClient.Error(
            await McpTestClient.CallAsync(client, Request, new() { ["lotNumber"] = "L0005", ["action"] = "Approve", ["reason"] = "Fine." }), Request));
        Assert.Equal("'1' is not a decision. Choose Release, Rework or Scrap.", McpTestClient.Error(
            await McpTestClient.CallAsync(client, Request, new() { ["lotNumber"] = "L0005", ["action"] = "1", ["reason"] = "Fine." }), Request));
        Assert.Equal("L0003 cannot be reworked. Rework is only for a lot with a failed measurement.", McpTestClient.Error(
            await McpTestClient.CallAsync(client, Request, new() { ["lotNumber"] = "L0003", ["action"] = "Rework", ["reason"] = "Redo it." }), Request));

        McpTestClient.Json(await McpTestClient.CallAsync(client, Request, new() { ["lotNumber"] = "L0005", ["action"] = "Rework", ["reason"] = "Redo step 20." }));
        Assert.Equal("L0005 already has a request that waits for an engineer.", McpTestClient.Error(
            await McpTestClient.CallAsync(client, Request, new() { ["lotNumber"] = "L0005", ["action"] = "Scrap", ["reason"] = "Or scrap." }), Request));
    }

    [Theory]
    [InlineData("get_lot_history", "lotNumber", "L9999", "There is no lot L9999. Lot numbers look like L0003; get_lots_on_hold lists the held ones.")]
    [InlineData("get_step_spec", "stepSequence", 25, "There is no step 25. The resource mes://route/BAW-2600A lists the steps.")]
    [InlineData("get_spc_summary", "machineCode", "XYZ-99", "There is no machine XYZ-99. The machines are listed in the resource mes://route/BAW-2600A.")]
    [InlineData("get_tool_excursions", "machineCode", "XYZ-99", "There is no machine XYZ-99. The machines are listed in the resource mes://route/BAW-2600A.")]
    [InlineData("get_equipment_status", "machineCode", "XYZ-99", "There is no machine XYZ-99. The machines are listed in the resource mes://route/BAW-2600A.")]
    public async Task ReadTools_UnknownLotStepOrMachine_AnswerWithAClearMessage(string tool, string parameter, object value, string message)
    {
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);

        var result = await McpTestClient.CallAsync(client, tool, new() { [parameter] = value });

        Assert.Equal(message, McpTestClient.Error(result, tool));
    }

    // Q34 "newest first" for the completed lots to review: the lot that completed last comes first. L0001
    // completed on the seed date; L0003 (step 20 on SPT-02 in the seed) completes now. By lot number the
    // order would be the other way round, and Tools & SPC keeps that order.
    [Fact]
    public async Task GetToolExcursions_CompletedLotsToReview_TheLastCompletedComesFirst()
    {
        await _calls.RunStepAsync("L0003", 30, "LTH-01", 2.00m);
        await _calls.RunStepAsync("L0003", 40, "TRM-01", 2600m);
        await _calls.RunStepAsync("L0003", 50, "PRB-01", 97m);
        Assert.Equal(LotStatus.Completed, (await _calls.LoadLotAsync("L0003")).Status);
        await FailL0005OnSpt02Async();
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);

        var excursions = McpTestClient.Json(await McpTestClient.CallAsync(client, "get_tool_excursions", new() { ["machineCode"] = "SPT-02" }));

        Assert.Equal(["L0003", "L0001"], excursions.GetProperty("completedLotsToReview").EnumerateArray().Select(l => l.GetString()));
        await using var scope = app.Services.CreateAsyncScope();
        var tools = await scope.ServiceProvider.GetRequiredService<ReportingService>().GetBlockedMachinesAsync();
        Assert.Equal(["L0001", "L0003"], tools.Single(b => b.Code == "SPT-02").LotsToReview);
    }

    // A lot number or machine code that the AI left empty gets a message that says what is missing,
    // not "There is no lot .". Nothing is saved.
    [Theory]
    [InlineData("get_lot_history", "lotNumber", null, "Give a lot number, e.g. L0003.")]
    [InlineData("get_lot_history", "lotNumber", "", "Give a lot number, e.g. L0003.")]
    [InlineData("hold_lot", "lotNumber", null, "Give a lot number, e.g. L0003.")]
    [InlineData("hold_lot", "lotNumber", " ", "Give a lot number, e.g. L0003.")]
    [InlineData("request_disposition", "lotNumber", null, "Give a lot number, e.g. L0003.")]
    [InlineData("get_equipment_status", "machineCode", null, "Give a machine code, e.g. SPT-02.")]
    [InlineData("get_spc_summary", "machineCode", "", "Give a machine code, e.g. SPT-02.")]
    [InlineData("get_tool_excursions", "machineCode", null, "Give a machine code, e.g. SPT-02.")]
    public async Task MissingLotNumberOrMachineCode_SaysWhatIsMissing(string tool, string parameter, string? value, string message)
    {
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);
        var before = await _calls.ReadEverythingAsync();

        // The write tools also get their other arguments, so only the missing one can be the reason.
        var arguments = new Dictionary<string, object?> { [parameter] = value, ["reason"] = "Stop it.", ["action"] = "Release" };

        var result = await McpTestClient.CallAsync(client, tool, arguments);

        Assert.Equal(message, McpTestClient.Error(result, tool));
        Assert.Equal(before, await _calls.ReadEverythingAsync());
    }

    [Fact]
    public async Task RequestDisposition_WithoutAnAction_SaysWhatToChoose()
    {
        await FailL0005OnSpt02Async();
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);

        var result = await McpTestClient.CallAsync(client, "request_disposition", new() { ["lotNumber"] = "L0005", ["action"] = null, ["reason"] = "Fine." });

        Assert.Equal("'' is not a decision. Choose Release, Rework or Scrap.", McpTestClient.Error(result, "request_disposition"));
    }

    // Demo step 4 without the simulator: L0005 runs step 10, then SPT-02 reports 1030 at step 20.
    // L0005 is held (Fail), L0003 and L0004 are contained, SPT-02 is blocked (R5).
    private async Task FailL0005OnSpt02Async()
    {
        await _calls.RunStepAsync("L0005", 10, "SPT-01", 200m);
        await _calls.RunStepAsync("L0005", 20, "SPT-02", 1030m);
    }
}
