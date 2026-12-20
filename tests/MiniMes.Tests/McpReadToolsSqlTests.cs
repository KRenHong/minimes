using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using MiniMes.Web.Domain;
using MiniMes.Web.Equipment;
using MiniMes.Web.Services;

namespace MiniMes.Tests;

// Tester, Task 07 (PLAN.md section 10, R10, Q34): every read tool, called through the real /mcp
// endpoint after demo steps 1-5, gives the same data as plain SQL on the test database. Times are
// local time with the local offset and the same instant as the UTC value stored.
//
// Demo steps 1-5 (PLAN.md section 1): L0006 is created and passes step 10 on SPT-01 (201), step 30
// is refused, SPT-02 is set to "Out of spec", L0006 runs step 20 on SPT-02 through the simulator
// (S6F11 1030 nm): L0006 Fail hold, L0003 and L0004 held for containment, SPT-02 blocked. Then the
// engineer reworks L0006.
[Collection(DatabaseCollection.Name)]
public class McpReadToolsSqlTests(MesTestDatabase database) : IAsyncLifetime
{
    private const double ShortRun = 0.3;
    private static readonly Actor Engineer = new("eng.tan", UserRole.Engineer, EventSource.Web);
    private static readonly Dictionary<string, object?> Spt02 = new() { ["machineCode"] = "SPT-02" };

    private readonly LotServiceCalls _calls = new(database);

    public Task InitializeAsync()
    {
        return database.ResetAsync();
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    // R5 + R10: the held lots after the demo, as SQL has them, with the AI's pending request.
    [Fact]
    public async Task R10_GetLotsOnHold_AfterDemoSteps1To5_MatchesSql()
    {
        await using var app = TestApp.Start(database, ShortRun);
        await RunDemoStepsOneToFiveAsync(app);
        await using var client = await McpTestClient.ConnectAsync(app);
        McpTestClient.Json(await McpTestClient.CallAsync(client, "request_disposition", new()
        {
            ["lotNumber"] = "L0003", ["action"] = "Release", ["reason"] = "L0003 measured 1006 on SPT-02, inside control limits."
        }));

        var lots = McpTestClient.Json(await McpTestClient.CallAsync(client, "get_lots_on_hold")).EnumerateArray().ToList();

        // PLAN.md demo step 4: L0003 and L0004 contained; L0006 was reworked in step 5.
        Assert.Equal(["L0003", "L0004"], lots.Select(l => l.GetProperty("lotNumber").GetString()));
        var sql = await SqlRows.ReadAsync(database, """
            SELECT l.LotNumber, s.Sequence, l.HoldKind, l.HoldReason, l.WaferCount, l.ReworkCount
            FROM Lots l LEFT JOIN RouteSteps s ON s.Id = l.CurrentStepId
            WHERE l.Status = 'OnHold' ORDER BY l.LotNumber
            """);
        Assert.Equal(sql, lots.Select(l => SqlRows.Line(l, "lotNumber", "stepSequence", "holdKind", "holdReason", "waferCount", "reworkCount")));

        var requestSql = Assert.Single(await SqlRows.ReadAsync(database, """
            SELECT r.Id, l.LotNumber, r.RequestedAction, r.Status, r.Reason, r.RequestedBy, r.Source, r.CreatedAt
            FROM DispositionRequests r JOIN Lots l ON l.Id = r.LotId
            """));
        var pending = lots[0].GetProperty("pendingRequest");
        Assert.Equal(requestSql, SqlRows.Line(pending, "requestId", "lotNumber", "action", "status", "reason", "requestedBy", "source", "createdAt"));
        Assert.Contains("| L0003 | Release | Pending | L0003 measured 1006 on SPT-02, inside control limits. | ai-assistant | Mcp |", requestSql);
        Assert.Equal(JsonValueKind.Null, lots[1].GetProperty("pendingRequest").ValueKind);
    }

    // R3, R5, R6, R8, R13: the whole history of L0006 with the limits copied at the time.
    [Fact]
    public async Task R8_GetLotHistory_L0006_AfterDemoSteps1To5_MatchesSqlEventByEvent()
    {
        await using var app = TestApp.Start(database, ShortRun);
        await RunDemoStepsOneToFiveAsync(app);
        await using var client = await McpTestClient.ConnectAsync(app);

        var history = McpTestClient.Json(await McpTestClient.CallAsync(client, "get_lot_history", new() { ["lotNumber"] = "L0006" }));

        // R6 rework: Waiting at the same step, rework count 1.
        Assert.Equal(("Waiting", "None", 20, 1),
            (history.GetProperty("status").GetString(), history.GetProperty("holdKind").GetString(),
             history.GetProperty("currentStepSequence").GetInt32(), history.GetProperty("reworkCount").GetInt32()));
        var lotSql = Assert.Single(await SqlRows.ReadAsync(database, "SELECT LotNumber, Status, WaferCount, ReworkCount, CreatedAt FROM Lots WHERE LotNumber = 'L0006'"));
        Assert.Equal(lotSql, SqlRows.Line(history, "lotNumber", "status", "waferCount", "reworkCount", "createdAt"));

        var events = history.GetProperty("events").EnumerateArray().ToList();
        Assert.Equal(["Created", "TrackIn", "TrackOut", "TrackIn", "TrackOut", "Hold", "Rework"], events.Select(e => e.GetProperty("type").GetString()));

        var sql = await SqlRows.ReadAsync(database, """
            SELECT e.Timestamp, e.Type, s.Sequence, m.Code, e.RecipeName, e.RecipeVersion, e.Measurement, e.Result,
                   e.LslAtTime, e.LclAtTime, e.UclAtTime, e.UslAtTime, e.UserName, e.Source, e.Comment
            FROM LotEvents e JOIN Lots l ON l.Id = e.LotId
            LEFT JOIN RouteSteps s ON s.Id = e.RouteStepId LEFT JOIN Equipment m ON m.Id = e.EquipmentId
            WHERE l.LotNumber = 'L0006' ORDER BY e.Id
            """);
        Assert.Equal(sql, events.Select(e => SqlRows.Line(e,
            "time", "type", "stepSequence", "machineCode", "recipeName", "recipeVersion", "measurement", "result",
            "lsl", "lcl", "ucl", "usl", "userName", "source", "comment")));

        // R3/R13: SPT-02 reported its own result; R5: the hold is by system; R6: the rework by the engineer.
        var fail = events[4];
        Assert.Equal("SPT-02 | Equipment | 20 | ALN-1000 | 2 | 1030 | Fail | 985 | 992 | 1008 | 1015 | nm",
            SqlRows.Line(fail, "userName", "source", "stepSequence", "recipeName", "recipeVersion", "measurement", "result", "lsl", "lcl", "ucl", "usl", "unit"));
        Assert.Equal("system | System", SqlRows.Line(events[5], "userName", "source"));
        Assert.Equal("eng.tan | Web", SqlRows.Line(events[6], "userName", "source"));
        Assert.Equal("nm", SqlRows.Json(events[2], "unit"));
    }

    // R15: active version, every other version and the qualified machines, as stored. A new version
    // is "other" until it is activated; then v2 becomes "other".
    [Fact]
    public async Task R15_GetStepSpec_Step20_MatchesSql_BeforeAndAfterV3IsActivated()
    {
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);
        await using (var db = database.CreateContext())
        {
            await new MasterDataService(db).CreateVersionAsync(20, 988m, 994m, 1000m, 1006m, 1012m, Engineer);
        }

        var before = McpTestClient.Json(await McpTestClient.CallAsync(client, "get_step_spec", new() { ["stepSequence"] = 20 }));
        Assert.Equal(2, before.GetProperty("activeVersion").GetProperty("version").GetInt32());
        Assert.Equal([3, 1], before.GetProperty("otherVersions").EnumerateArray().Select(v => v.GetProperty("version").GetInt32()));
        await AssertStepSpecMatchesSqlAsync(before);

        await using (var db = database.CreateContext())
        {
            await new MasterDataService(db).ActivateVersionAsync(20, 3, Engineer);
        }

        var after = McpTestClient.Json(await McpTestClient.CallAsync(client, "get_step_spec", new() { ["stepSequence"] = 20 }));
        Assert.Equal("3 | 1 | 988 | 1012", SqlRows.Line(after.GetProperty("activeVersion"), "version", "isActive", "lsl", "usl"));
        Assert.Equal([2, 1], after.GetProperty("otherVersions").EnumerateArray().Select(v => v.GetProperty("version").GetInt32()));
        await AssertStepSpecMatchesSqlAsync(after);
    }

    // vw_SpcByTool, one row per step and recipe version (Q23).
    [Fact]
    public async Task R5_GetSpcSummary_Spt02_AfterDemoSteps1To5_MatchesTheView()
    {
        await using var app = TestApp.Start(database, ShortRun);
        await RunDemoStepsOneToFiveAsync(app);
        await using var client = await McpTestClient.ConnectAsync(app);

        var rows = McpTestClient.Json(await McpTestClient.CallAsync(client, "get_spc_summary", Spt02)).EnumerateArray().ToList();

        var sql = await SqlRows.ReadAsync(database, """
            SELECT MachineCode, StepSequence, RecipeName, RecipeVersion, Runs, Mean, StandardDeviation, Lsl, Usl, Cpk
            FROM vw_SpcByTool WHERE MachineCode = 'SPT-02' ORDER BY StepSequence, RecipeVersion
            """);
        Assert.Equal(sql, rows
            .Select(r => SqlRows.Line(r, "machineCode", "stepSequence", "recipeName", "recipeVersion", "runs", "mean", "standardDeviation", "lsl", "usl", "cpk"))
            .Order());

        // Seeded 1004, 1006, 1005 and the demo's 1030: four runs, mean 1011.25.
        var row = Assert.Single(rows);
        Assert.Equal("4 | 1011.25", SqlRows.Line(row, "runs", "mean"));
        Assert.True(row.GetProperty("cpk").GetDecimal() < 1m);
    }

    [Fact]
    public async Task R5_GetYieldByTool_AfterDemoSteps1To5_MatchesTheView()
    {
        await using var app = TestApp.Start(database, ShortRun);
        await RunDemoStepsOneToFiveAsync(app);
        await using var client = await McpTestClient.ConnectAsync(app);

        var rows = McpTestClient.Json(await McpTestClient.CallAsync(client, "get_yield_by_tool")).EnumerateArray().ToList();

        var sql = await SqlRows.ReadAsync(database, """
            SELECT MachineCode, StepSequence, StepName, Runs, Pass, Warning, Fail, CAST(ROUND(YieldPercent, 2) AS decimal(18,2))
            FROM vw_YieldByTool ORDER BY MachineCode, StepSequence
            """);
        Assert.Equal(sql, rows
            .Select(r => SqlRows.Line(r, "machineCode", "stepSequence", "stepName", "runs", "pass", "warning", "fail", "yieldPercent"))
            .Order(StringComparer.Ordinal));
        Assert.Equal("4 | 3 | 0 | 1 | 75", SqlRows.Line(rows.Single(r => r.GetProperty("machineCode").GetString() == "SPT-02"), "runs", "pass", "warning", "fail", "yieldPercent"));
    }

    // Q34 after the demo: the one Fail, the three holds it caused (one save, R7, so one time), and
    // L0001 (completed, ran step 20 on SPT-02) to review.
    [Fact]
    public async Task Q34_GetToolExcursions_Spt02_AfterDemoSteps1To5_MatchesSql()
    {
        await using var app = TestApp.Start(database, ShortRun);
        await RunDemoStepsOneToFiveAsync(app);
        await using var client = await McpTestClient.ConnectAsync(app);

        var excursions = McpTestClient.Json(await McpTestClient.CallAsync(client, "get_tool_excursions", Spt02));

        Assert.Equal("SPT-02 | 1", SqlRows.Line(excursions, "machineCode", "needsCheck"));
        var trackOutSql = await SqlRows.ReadAsync(database, """
            SELECT e.Timestamp, l.LotNumber, s.Sequence, e.RecipeName, e.RecipeVersion, e.Measurement, e.Result,
                   e.LslAtTime, e.LclAtTime, e.UclAtTime, e.UslAtTime, e.UserName
            FROM LotEvents e JOIN Lots l ON l.Id = e.LotId JOIN RouteSteps s ON s.Id = e.RouteStepId
            JOIN Equipment m ON m.Id = e.EquipmentId
            WHERE e.Type = 'TrackOut' AND m.Code = 'SPT-02' AND e.Result IN ('Fail', 'Warning')
            ORDER BY e.Timestamp DESC, e.Id DESC
            """);
        var trackOuts = excursions.GetProperty("outOfLimitTrackOuts").EnumerateArray().ToList();
        Assert.Equal(trackOutSql, trackOuts.Select(t => SqlRows.Line(t,
            "time", "lotNumber", "stepSequence", "recipeName", "recipeVersion", "measurement", "result", "lsl", "lcl", "ucl", "usl", "userName")));
        Assert.Equal("L0006 | 1030 | Fail", SqlRows.Line(Assert.Single(trackOuts), "lotNumber", "measurement", "result"));

        var holdSql = await SqlRows.ReadAsync(database, """
            SELECT h.Timestamp, l.LotNumber, h.Comment, l.Status
            FROM LotEvents h JOIN Lots l ON l.Id = h.LotId
            WHERE h.Type = 'Hold' AND l.LotNumber IN ('L0003', 'L0004', 'L0006')
            ORDER BY l.LotNumber
            """);
        var holds = excursions.GetProperty("holdsCaused").EnumerateArray().ToList();
        // The three holds share one time, so their order among themselves is free: compare by lot.
        Assert.Equal(holdSql, holds
            .OrderBy(h => h.GetProperty("lotNumber").GetString(), StringComparer.Ordinal)
            .Select(h => SqlRows.Line(h, "time", "lotNumber", "comment", "lotStatusNow")));
        Assert.All(holds, h => Assert.Equal(SqlRows.Json(trackOuts[0], "time"), SqlRows.Json(h, "time")));

        // R5: completed lots that ran on SPT-02.
        Assert.Equal(["L0001"], excursions.GetProperty("completedLotsToReview").EnumerateArray().Select(l => l.GetString()));
    }

    // Section 10: state, blocked reason, last 20 messages (newest first) and last alarm, as stored.
    [Fact]
    public async Task R13_GetEquipmentStatus_Spt02_AfterDemoSteps1To5_MatchesSql()
    {
        await using var app = TestApp.Start(database, ShortRun);
        await RunDemoStepsOneToFiveAsync(app);
        await using var client = await McpTestClient.ConnectAsync(app);

        var status = McpTestClient.Json(await McpTestClient.CallAsync(client, "get_equipment_status", Spt02));

        Assert.Equal("SPT-02 | Blocked | 1 | 1", SqlRows.Line(status, "machineCode", "state", "needsCheck", "isSimulated"));
        Assert.Empty(status.GetProperty("runningLots").EnumerateArray());
        var blockedSql = Assert.Single(await SqlRows.ReadAsync(database, """
            SELECT ev.Comment FROM EquipmentEvents ev JOIN Equipment m ON m.Id = ev.EquipmentId
            WHERE m.Code = 'SPT-02' AND ev.Type = 'Blocked'
            """));
        Assert.Equal(blockedSql, SqlRows.Json(status, "failReason"));
        Assert.StartsWith("L0006: AlN thickness 1030 nm is outside spec", blockedSql);
        Assert.Equal(JsonValueKind.Null, status.GetProperty("lastAlarm").ValueKind);

        var messageSql = await SqlRows.ReadAsync(database, """
            SELECT TOP 20 m.Timestamp, m.Direction, CONCAT('S', m.Stream, 'F', m.[Function]), m.Name, l.LotNumber, m.Body
            FROM EquipmentMessages m JOIN Equipment e ON e.Id = m.EquipmentId LEFT JOIN Lots l ON l.Id = m.LotId
            WHERE e.Code = 'SPT-02' ORDER BY m.Id DESC
            """);
        var messages = status.GetProperty("lastMessages").EnumerateArray().ToList();
        Assert.Equal(messageSql, messages.Select(m => SqlRows.Line(m, "time", "direction", "code", "name", "lotNumber", "body")));

        // Seeded: 3 runs x 4 messages; the demo run adds S2F41, S2F42, S6F11, S6F12 (R13).
        Assert.Equal(16, messages.Count);
        Assert.Equal(["S6F12", "S6F11", "S2F42", "S2F41"], messages.Take(4).Select(m => m.GetProperty("code").GetString()));
        Assert.Equal("L0006", messages[0].GetProperty("lotNumber").GetString());
    }

    // R14: after an alarm, the status names the alarm reason and the last alarm, as stored.
    [Fact]
    public async Task R14_GetEquipmentStatus_AfterAnAlarm_ShowsTheAlarm_AsStored()
    {
        await using var app = TestApp.Start(database, ShortRun);
        await using (var scope = app.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<EquipmentService>().SendAlarmAsync("SPT-02", Engineer);
        }

        await TestApp.WaitUntilAsync(async () => (await _calls.LoadMachineAsync("SPT-02")).NeedsCheck, "SPT-02 blocked by the alarm");
        await using var client = await McpTestClient.ConnectAsync(app);

        var status = McpTestClient.Json(await McpTestClient.CallAsync(client, "get_equipment_status", Spt02));

        var alarmSql = Assert.Single(await SqlRows.ReadAsync(database, """
            SELECT ev.Timestamp, ev.Comment FROM EquipmentEvents ev JOIN Equipment m ON m.Id = ev.EquipmentId
            WHERE m.Code = 'SPT-02' AND ev.Type = 'Alarm'
            """));
        Assert.Equal(alarmSql, SqlRows.Line(status.GetProperty("lastAlarm"), "time", "text"));
        Assert.Equal("Blocked", status.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, status.GetProperty("failReason").ValueKind);
        Assert.False(string.IsNullOrWhiteSpace(status.GetProperty("alarmReason").GetString()));
    }

    // R10: the read tools read only. Calling all seven changes no row of any table.
    [Fact]
    public async Task R10_EveryReadTool_ChangesNothing()
    {
        await using var app = TestApp.Start(database, ShortRun);
        await RunDemoStepsOneToFiveAsync(app);
        await using var client = await McpTestClient.ConnectAsync(app);
        var before = await _calls.ReadEverythingAsync();

        McpTestClient.Json(await McpTestClient.CallAsync(client, "get_lots_on_hold"));
        McpTestClient.Json(await McpTestClient.CallAsync(client, "get_lot_history", new() { ["lotNumber"] = "L0006" }));
        McpTestClient.Json(await McpTestClient.CallAsync(client, "get_step_spec", new() { ["stepSequence"] = 20 }));
        McpTestClient.Json(await McpTestClient.CallAsync(client, "get_spc_summary", Spt02));
        McpTestClient.Json(await McpTestClient.CallAsync(client, "get_yield_by_tool"));
        McpTestClient.Json(await McpTestClient.CallAsync(client, "get_tool_excursions", Spt02));
        McpTestClient.Json(await McpTestClient.CallAsync(client, "get_equipment_status", Spt02));
        await client.ReadResourceAsync("mes://route/BAW-2600A");
        await client.GetPromptAsync("investigate_hold", new Dictionary<string, object?> { ["lotNumber"] = "L0003" });

        Assert.Equal(before, await _calls.ReadEverythingAsync());
    }

    private async Task AssertStepSpecMatchesSqlAsync(JsonElement spec)
    {
        string[] columns = ["version", "isActive", "measurementName", "unit", "lsl", "lcl", "target", "ucl", "usl", "createdAt", "createdBy"];
        var sql = await SqlRows.ReadAsync(database, """
            SELECT v.Version, v.IsActive, v.MeasurementName, v.Unit, v.Lsl, v.Lcl, v.Target, v.Ucl, v.Usl, v.CreatedAt, v.CreatedBy
            FROM RecipeVersions v JOIN Recipes r ON r.Id = v.RecipeId JOIN RouteSteps s ON s.Id = r.RouteStepId
            WHERE s.Sequence = 20 ORDER BY v.IsActive DESC, v.Version DESC
            """);
        var fromTool = new List<string> { SqlRows.Line(spec.GetProperty("activeVersion"), columns) };
        fromTool.AddRange(spec.GetProperty("otherVersions").EnumerateArray().Select(v => SqlRows.Line(v, columns)));
        Assert.Equal(sql, fromTool);

        var machinesSql = await SqlRows.ReadAsync(database, """
            SELECT e.Code FROM EquipmentQualifications q JOIN Equipment e ON e.Id = q.EquipmentId
            JOIN RouteSteps s ON s.Id = q.RouteStepId WHERE s.Sequence = 20 ORDER BY e.Code
            """);
        Assert.Equal(machinesSql, spec.GetProperty("qualifiedMachines").EnumerateArray().Select(m => m.GetString() ?? "null"));
        Assert.Equal("ALN-1000", spec.GetProperty("recipeName").GetString());
    }

    // PLAN.md section 1, demo steps 1 to 5, with the real gateway, simulator and handler.
    private async Task RunDemoStepsOneToFiveAsync(WebApplicationFactory<Program> app)
    {
        var firstNewId = await TestApp.NextMessageIdAsync(database);

        // 1: create a lot, step 10 on SPT-01 with 201.
        Assert.Equal("L0006", await _calls.CreateLotAsync(25));
        await _calls.RunStepAsync("L0006", 10, "SPT-01", 201m);

        // 2: step 30 is refused (R2 skip).
        await Assert.ThrowsAsync<DomainException>(() => _calls.TrackInAsync("L0006", 30, "LTH-01"));

        // 3 and 4: SPT-02 measures out of spec; track in at step 20 and wait for its S6F12.
        await using (var scope = app.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<EquipmentService>().SetNextResultAsync("SPT-02", SimulatedResult.OutOfSpec, Engineer);
            var lot = await _calls.LoadLotAsync("L0006");
            await scope.ServiceProvider.GetRequiredService<LotService>()
                .TrackInAsync("L0006", 20, "SPT-02", lot.RowVersion, LotServiceCalls.Operator);
        }

        await TestApp.WaitForMessageAsync(database, firstNewId, "S6F12");
        var held = await _calls.LoadLotAsync("L0006");
        Assert.Equal((LotStatus.OnHold, HoldKind.Fail), (held.Status, held.HoldKind));
        Assert.Equal(HoldKind.Containment, (await _calls.LoadLotAsync("L0003")).HoldKind);
        Assert.Equal(HoldKind.Containment, (await _calls.LoadLotAsync("L0004")).HoldKind);
        Assert.True((await _calls.LoadMachineAsync("SPT-02")).NeedsCheck);

        // 5: the engineer chooses rework.
        await using (var db = database.CreateContext())
        {
            await new LotService(db, new RecordingGateway())
                .DecideAsync("L0006", DispositionAction.Rework, "Rework after 1030 nm on SPT-02.", held.RowVersion, Engineer);
        }
    }
}
