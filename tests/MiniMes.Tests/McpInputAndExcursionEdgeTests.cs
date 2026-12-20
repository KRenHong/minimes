using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MiniMes.Web.Domain;
using MiniMes.Web.Equipment;
using MiniMes.Web.Services;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using Xunit.Abstractions;

namespace MiniMes.Tests;

// Tester, Task 07 fix round 1:
// - Q34 + R14: an alarm hold (also written by "system") and a later Fail on the same machine: only the
//   Fail's holds are "holds they caused".
// - Q34: completed lots to review, newest first (by when each lot completed), capped at 50.
// - Missing lot numbers and machine codes (null, empty, blank) give a clear message on every tool
//   that takes one, through the real /mcp endpoint, and save nothing.
[Collection(DatabaseCollection.Name)]
public class McpInputAndExcursionEdgeTests(MesTestDatabase database, ITestOutputHelper output) : IAsyncLifetime
{
    private const double ShortRun = 0.3;
    private const string GiveLotNumber = "Give a lot number, e.g. L0003.";
    private const string GiveMachineCode = "Give a machine code, e.g. SPT-02.";
    private static readonly Actor Engineer = new("eng.tan", UserRole.Engineer, EventSource.Web);
    private static readonly Dictionary<string, object?> Spt02 = new() { ["machineCode"] = "SPT-02" };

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

    // R14 then R5 on SPT-02, with the real simulator: an alarm interrupts L0005's run (EquipmentAlarm
    // hold by system), the engineer clears SPT-02 and releases L0005, then L0005 runs again Out of spec
    // (Fail hold, L0003 and L0004 contained). Only the three holds of the Fail are listed.
    [Fact]
    public async Task R14_Q34_AlarmHoldThenAFailOnSpt02_OnlyTheFailsHoldsAreListed()
    {
        await using var app = TestApp.Start(database, runDelaySeconds: 2);
        await _calls.RunStepAsync("L0005", 10, "SPT-01", 200m);
        var firstRunId = await TestApp.NextMessageIdAsync(database);
        await TrackInOnSpt02Async(app, "L0005");
        await TestApp.WaitForMessageAsync(database, firstRunId, "S2F42");

        await using (var scope = app.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<EquipmentService>().SendAlarmAsync("SPT-02", Engineer);
        }

        await TestApp.WaitUntilAsync(async () => (await _calls.LoadLotAsync("L0005")).HoldKind == HoldKind.EquipmentAlarm, "L0005 held by the alarm");
        await TestApp.WaitForMessageAsync(database, firstRunId, "S6F12");    // the interrupted run's late report
        await _decisions.ClearAsync("SPT-02", "Chamber pressure checked.");
        await _decisions.DecideAsync("L0005", DispositionAction.Release, "Run step 20 again.");

        await using (var scope = app.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<EquipmentService>().SetNextResultAsync("SPT-02", SimulatedResult.OutOfSpec, Engineer);
        }

        var secondRunId = await TestApp.NextMessageIdAsync(database);
        await TrackInOnSpt02Async(app, "L0005");
        await TestApp.WaitForMessageAsync(database, secondRunId, "S6F12");
        Assert.Equal(HoldKind.Fail, (await _calls.LoadLotAsync("L0005")).HoldKind);

        // Four holds about SPT-02 by system: the alarm hold and the three holds of the Fail.
        Assert.Equal(4, (await SqlRows.ReadAsync(database, """
            SELECT h.Id FROM LotEvents h JOIN Equipment m ON m.Id = h.EquipmentId
            WHERE h.Type = 'Hold' AND m.Code = 'SPT-02' AND h.UserName = 'system' AND h.Source = 'System'
            """)).Count);
        await using var client = await McpTestClient.ConnectAsync(app);

        var excursions = McpTestClient.Json(await McpTestClient.CallAsync(client, "get_tool_excursions", Spt02));

        var fail = Assert.Single(excursions.GetProperty("outOfLimitTrackOuts").EnumerateArray());
        Assert.Equal("L0005 | 1030 | Fail", SqlRows.Line(fail, "lotNumber", "measurement", "result"));
        var holds = excursions.GetProperty("holdsCaused").EnumerateArray().ToList();
        Assert.Equal(["L0003", "L0004", "L0005"], holds.Select(h => h.GetProperty("lotNumber").GetString()).Order());
        Assert.All(holds, h => Assert.Equal(SqlRows.Json(fail, "time"), SqlRows.Json(h, "time")));
        Assert.DoesNotContain(holds, h => (h.GetProperty("comment").GetString() ?? "").StartsWith("Equipment alarm"));
        Assert.Equal(["L0001"], excursions.GetProperty("completedLotsToReview").EnumerateArray().Select(l => l.GetString()));

        // The status: blocked by the Fail; the alarm was cleared, but it is still the last alarm.
        var status = McpTestClient.Json(await McpTestClient.CallAsync(client, "get_equipment_status", Spt02));
        Assert.StartsWith("L0005: AlN thickness 1030 nm", status.GetProperty("failReason").GetString());
        Assert.Equal(JsonValueKind.Null, status.GetProperty("alarmReason").ValueKind);
        Assert.Equal(JsonValueKind.Object, status.GetProperty("lastAlarm").ValueKind);
    }

    // Q34 "newest first": L0007 completes before L0006, both after the seeded L0001. The lot that
    // completed last comes first, not the highest or lowest lot number. L0002 ran step 20 on SPT-03.
    [Fact]
    public async Task Q34_CompletedLotsToReview_TheLastCompletedComesFirst_NotByLotNumber()
    {
        Assert.Equal("L0006", await _calls.CreateLotAsync(25));
        Assert.Equal("L0007", await _calls.CreateLotAsync(25));
        await RunWholeRouteAsync("L0007");
        await RunWholeRouteAsync("L0006");
        await _calls.RunStepAsync("L0005", 10, "SPT-01", 200m);
        await _calls.RunStepAsync("L0005", 20, "SPT-02", 1030m);
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);

        var excursions = McpTestClient.Json(await McpTestClient.CallAsync(client, "get_tool_excursions", Spt02));

        var lots = excursions.GetProperty("completedLotsToReview").EnumerateArray().Select(l => l.GetString() ?? "").ToList();
        Assert.Equal(["L0006", "L0007", "L0001"], lots);
        Assert.Equal(await SqlRows.ReadAsync(database, """
            SELECT l.LotNumber FROM Lots l
            WHERE l.Status = 'Completed' AND EXISTS (SELECT 1 FROM LotEvents t JOIN Equipment m ON m.Id = t.EquipmentId
                WHERE t.LotId = l.Id AND t.Type = 'TrackOut' AND m.Code = 'SPT-02')
            ORDER BY (SELECT MAX(c.Timestamp) FROM LotEvents c WHERE c.LotId = l.Id AND c.Type = 'Completed') DESC
            """), lots);
    }

    // Q34: at most 50 lots to review, the 50 that completed last. The completion times run the other
    // way from the lot numbers, so ordering by lot number would give a different list.
    [Fact]
    public async Task Q34_CompletedLotsToReview_MoreThan50_AreCappedAt50_LastCompletedFirst()
    {
        var start = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        await using (var db = database.CreateContext())
        {
            var product = await db.Products.SingleAsync();
            var spt02 = await db.Equipment.SingleAsync(e => e.Code == "SPT-02");
            var step20 = await db.RouteSteps.SingleAsync(s => s.Sequence == 20);
            for (var i = 1; i <= 55; i++)
            {
                // L0101 completes last (newest), L0155 first.
                var completedAt = start.AddMinutes(100 - i);
                var lot = new Lot { LotNumber = $"L{100 + i:0000}", ProductId = product.Id, WaferCount = 25, Status = LotStatus.Completed, CreatedAt = start };
                lot.Events.Add(new LotEvent
                {
                    Type = LotEventType.TrackOut, Timestamp = completedAt.AddMinutes(-30), UserName = "SPT-02", Source = EventSource.Equipment,
                    RouteStepId = step20.Id, EquipmentId = spt02.Id, RecipeName = "ALN-1000", RecipeVersion = 2,
                    Measurement = 1000m, Result = MeasurementResult.Pass, LslAtTime = 985m, LclAtTime = 992m, UclAtTime = 1008m, UslAtTime = 1015m
                });
                lot.Events.Add(new LotEvent { Type = LotEventType.Completed, Timestamp = completedAt, UserName = "system", Source = EventSource.System });
                db.Lots.Add(lot);
            }

            await db.SaveChangesAsync();
        }

        await _calls.RunStepAsync("L0005", 10, "SPT-01", 200m);
        await _calls.RunStepAsync("L0005", 20, "SPT-02", 1030m);
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);

        var excursions = McpTestClient.Json(await McpTestClient.CallAsync(client, "get_tool_excursions", Spt02));

        Assert.Equal(Enumerable.Range(101, 50).Select(n => $"L{n:0000}"),
            excursions.GetProperty("completedLotsToReview").EnumerateArray().Select(l => l.GetString()));
    }

    // The McpInput checks on every tool that takes a lot number or a machine code: null, empty and
    // blank all say what is missing, as a tool error, and save nothing.
    [Theory]
    [InlineData("get_lot_history", "lotNumber", null)]
    [InlineData("get_lot_history", "lotNumber", "")]
    [InlineData("get_lot_history", "lotNumber", "   ")]
    [InlineData("get_lot_history", "lotNumber", "\t\r\n")]
    [InlineData("hold_lot", "lotNumber", null)]
    [InlineData("hold_lot", "lotNumber", "")]
    [InlineData("hold_lot", "lotNumber", "   ")]
    [InlineData("hold_lot", "lotNumber", "\t\r\n")]
    [InlineData("request_disposition", "lotNumber", null)]
    [InlineData("request_disposition", "lotNumber", "")]
    [InlineData("request_disposition", "lotNumber", "   ")]
    [InlineData("request_disposition", "lotNumber", "\t\r\n")]
    [InlineData("get_spc_summary", "machineCode", null)]
    [InlineData("get_spc_summary", "machineCode", "")]
    [InlineData("get_spc_summary", "machineCode", "   ")]
    [InlineData("get_spc_summary", "machineCode", "\t\r\n")]
    [InlineData("get_tool_excursions", "machineCode", null)]
    [InlineData("get_tool_excursions", "machineCode", "")]
    [InlineData("get_tool_excursions", "machineCode", "   ")]
    [InlineData("get_tool_excursions", "machineCode", "\t\r\n")]
    [InlineData("get_equipment_status", "machineCode", null)]
    [InlineData("get_equipment_status", "machineCode", "")]
    [InlineData("get_equipment_status", "machineCode", "   ")]
    [InlineData("get_equipment_status", "machineCode", "\t\r\n")]
    public async Task MissingLotNumberOrMachineCode_NullEmptyOrBlank_SaysWhatIsMissing_AndSavesNothing(string tool, string parameter, string? value)
    {
        await FailL0005OnSpt02Async();
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);
        var before = await _calls.ReadEverythingAsync();
        var arguments = ValidArguments(tool);
        arguments[parameter] = value;

        var result = await McpTestClient.CallAsync(client, tool, arguments);

        Assert.Equal(parameter == "lotNumber" ? GiveLotNumber : GiveMachineCode, McpTestClient.Error(result, tool));
        Assert.Equal(before, await _calls.ReadEverythingAsync());
    }

    // An argument that is not sent at all: an error (tool error or protocol error), never a crash,
    // and nothing is saved. The text is logged for the report.
    [Theory]
    [InlineData("get_lot_history", "lotNumber")]
    [InlineData("hold_lot", "lotNumber")]
    [InlineData("request_disposition", "lotNumber")]
    [InlineData("request_disposition", "action")]
    [InlineData("get_spc_summary", "machineCode")]
    [InlineData("get_tool_excursions", "machineCode")]
    [InlineData("get_equipment_status", "machineCode")]
    public async Task ArgumentNotSentAtAll_IsAnError_AndSavesNothing(string tool, string parameter)
    {
        await FailL0005OnSpt02Async();
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);
        var before = await _calls.ReadEverythingAsync();
        var arguments = ValidArguments(tool);
        arguments.Remove(parameter);

        CallToolResult? result = null;
        McpException? protocolError = null;
        try
        {
            result = await McpTestClient.CallAsync(client, tool, arguments);
        }
        catch (McpException exception)
        {
            protocolError = exception;
        }

        output.WriteLine($"{tool} without {parameter}: " + (protocolError?.Message ?? (result is null ? "no result" : McpTestClient.Text(result))));
        Assert.True(protocolError is not null || result?.IsError == true, $"{tool} without {parameter} was accepted");
        Assert.Equal(before, await _calls.ReadEverythingAsync());
    }

    // A null action is "" (developer, fix round 1): the usual "not a decision" message. A null reason
    // gets the ReasonText message of a decision.
    [Theory]
    [InlineData("action", "'' is not a decision. Choose Release, Rework or Scrap.")]
    [InlineData("reason", "Add a reason for the decision. It is saved in the lot history.")]
    public async Task RequestDisposition_NullActionOrReason_SaysWhatIsMissing(string parameter, string message)
    {
        await FailL0005OnSpt02Async();
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);
        var before = await _calls.ReadEverythingAsync();
        var arguments = ValidArguments("request_disposition");
        arguments[parameter] = null;

        var result = await McpTestClient.CallAsync(client, "request_disposition", arguments);

        Assert.Equal(message, McpTestClient.Error(result, "request_disposition"));
        Assert.Equal(before, await _calls.ReadEverythingAsync());
    }

    // A lot number in another case or with spaces around: the tool either works on L0003 (and says
    // L0003) or refuses with the "no lot" message. It never touches another lot. Logged for the report.
    [Theory]
    [InlineData("l0003")]
    [InlineData("L0003 ")]
    [InlineData(" L0003")]
    public async Task HoldLot_LotNumberInOtherCaseOrWithSpaces_HoldsL0003OrRefusesClearly(string lotNumber)
    {
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);

        var result = await McpTestClient.CallAsync(client, "hold_lot", new() { ["lotNumber"] = lotNumber, ["reason"] = "Check first." });

        output.WriteLine($"hold_lot '{lotNumber}': " + McpTestClient.Text(result));
        var heldLots = await SqlRows.ReadAsync(database, "SELECT LotNumber FROM Lots WHERE HoldKind = 'Manual'");
        if (result.IsError is true)
        {
            Assert.StartsWith("There is no lot", McpTestClient.Error(result, "hold_lot"));
            Assert.Empty(heldLots);
        }
        else
        {
            Assert.Equal("L0003", McpTestClient.Json(result).GetProperty("lotNumber").GetString());
            Assert.Equal(["L0003"], heldLots);
        }
    }

    private static Dictionary<string, object?> ValidArguments(string tool)
    {
        return tool switch
        {
            "get_lot_history" => new() { ["lotNumber"] = "L0005" },
            "hold_lot" => new() { ["lotNumber"] = "L0003", ["reason"] = "Check first." },
            "request_disposition" => new() { ["lotNumber"] = "L0005", ["action"] = "Release", ["reason"] = "Please check." },
            _ => new() { ["machineCode"] = "SPT-02" }
        };
    }

    // Demo step 4 without the simulator: L0005 fails 1030 on SPT-02 (R5).
    private async Task FailL0005OnSpt02Async()
    {
        await _calls.RunStepAsync("L0005", 10, "SPT-01", 200m);
        await _calls.RunStepAsync("L0005", 20, "SPT-02", 1030m);
    }

    // The whole route with Pass results; step 20 on SPT-02 is reported by the machine (S6F11 path).
    private async Task RunWholeRouteAsync(string lotNumber)
    {
        await _calls.RunStepAsync(lotNumber, 10, "SPT-01", 200m);
        await _calls.RunStepAsync(lotNumber, 20, "SPT-02", 1000m);
        await _calls.RunStepAsync(lotNumber, 30, "LTH-01", 2.00m);
        await _calls.RunStepAsync(lotNumber, 40, "TRM-01", 2600m);
        await _calls.RunStepAsync(lotNumber, 50, "PRB-01", 97m);
        Assert.Equal(LotStatus.Completed, (await _calls.LoadLotAsync(lotNumber)).Status);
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
