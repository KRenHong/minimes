using Microsoft.EntityFrameworkCore;
using MiniMes.Web.Domain;
using MiniMes.Web.Services;

namespace MiniMes.Tests;

// Tester, Task 07: get_tool_excursions per decision Q34 (Fail and Warning track-outs on the machine,
// the holds they caused, completed lots to review; newest first, capped at 50), and the 50-row cap of
// PLAN.md section 10 on the other list tools (20 messages for get_equipment_status).
//
// Some tests add history rows straight to the test database, to get more than 50 of them quickly or
// to put two rows at exactly the same time. They only add rows (R8), like the app does.
[Collection(DatabaseCollection.Name)]
public class McpExcursionsAndCapsTests(MesTestDatabase database) : IAsyncLifetime
{
    private const double ShortRun = 0.3;
    private static readonly Actor Assistant = new("ai-assistant", UserRole.Assistant, EventSource.Mcp);
    private static readonly Actor Engineer = new("eng.tan", UserRole.Engineer, EventSource.Web);
    private static readonly Dictionary<string, object?> Spt03 = new() { ["machineCode"] = "SPT-03" };

    private readonly LotServiceCalls _calls = new(database);

    public Task InitializeAsync()
    {
        return database.ResetAsync();
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    // Q34 with real service calls on SPT-03 (a normal machine, so two lots can be in process on it):
    // a Warning (L0005), then two Fails a few milliseconds apart (L0006, then L0007), and an AI manual
    // hold of L0008 while it runs on SPT-03. Each hold belongs to its own Fail; the manual hold is not
    // caused by a Fail and is not listed.
    [Fact]
    public async Task Q34_TwoFailsCloseTogether_EachHoldIsMatchedToItsFail_AndAManualHoldIsNotListed()
    {
        await _calls.RunStepAsync("L0005", 10, "SPT-01", 200m);
        await _calls.RunStepAsync("L0005", 20, "SPT-03", 1010m);   // R3: inside spec, above UCL 1008: Warning
        foreach (var lotNumber in new[] { "L0006", "L0007", "L0008" })
        {
            Assert.Equal(lotNumber, await _calls.CreateLotAsync(25));
            await _calls.RunStepAsync(lotNumber, 10, "SPT-01", 200m);
            await _calls.TrackInAsync(lotNumber, 20, "SPT-03");
        }

        await _calls.TrackOutAsync("L0006", 1030m);                // Fail 1: holds L0006, contains L0005
        await _calls.TrackOutAsync("L0007", 1031m);                // Fail 2, SPT-03 is already blocked
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);
        McpTestClient.Json(await McpTestClient.CallAsync(client, "hold_lot", new()
        {
            ["lotNumber"] = "L0008", ["reason"] = "SPT-03 failed twice; stop L0008."
        }));

        var excursions = McpTestClient.Json(await McpTestClient.CallAsync(client, "get_tool_excursions", Spt03));

        // Newest first. The seeded L0002 run on SPT-03 (1001) is a Pass and is not an excursion.
        var trackOuts = excursions.GetProperty("outOfLimitTrackOuts").EnumerateArray().ToList();
        Assert.Equal(["L0007 | 1031 | Fail", "L0006 | 1030 | Fail", "L0005 | 1010 | Warning"],
            trackOuts.Select(t => SqlRows.Line(t, "lotNumber", "measurement", "result")));

        var holds = excursions.GetProperty("holdsCaused").EnumerateArray().ToList();
        // Newest first: L0007's hold (Fail 2), then the two holds of Fail 1, which share one time.
        Assert.Equal(3, holds.Count);
        Assert.Equal("L0007", holds[0].GetProperty("lotNumber").GetString());
        Assert.Equal(["L0005", "L0006"], holds.Skip(1).Select(h => h.GetProperty("lotNumber").GetString()).Order());
        Assert.DoesNotContain(holds, h => h.GetProperty("lotNumber").GetString() == "L0008");

        // Each hold has the time of the Fail that caused it (R7: saved together).
        var fail2Time = SqlRows.Json(trackOuts[0], "time");
        var fail1Time = SqlRows.Json(trackOuts[1], "time");
        Assert.NotEqual(fail1Time, fail2Time);
        Assert.Equal(fail2Time, SqlRows.Json(holds[0], "time"));
        Assert.All(holds.Skip(1), h => Assert.Equal(fail1Time, SqlRows.Json(h, "time")));
        Assert.StartsWith("Containment:", holds.Single(h => h.GetProperty("lotNumber").GetString() == "L0005").GetProperty("comment").GetString());

        // R5: L0002 completed after running step 20 on SPT-03.
        Assert.Equal(["L0002"], excursions.GetProperty("completedLotsToReview").EnumerateArray().Select(l => l.GetString()));
    }

    // Q34 "the holds they caused": a manual hold by the AI on the same machine that happens to be
    // saved at exactly the time of a Fail track-out was not caused by that Fail. (Probe: the row is
    // added by the test, because two separate saves at the same 100 ns cannot be forced otherwise.)
    [Fact]
    public async Task Q34_ManualHoldSavedAtTheExactTimeOfAFail_IsNotAHoldTheFailCaused()
    {
        Assert.Equal("L0006", await _calls.CreateLotAsync(25));
        await _calls.RunStepAsync("L0006", 10, "SPT-01", 200m);
        await _calls.RunStepAsync("L0006", 20, "SPT-03", 1030m);
        await using (var db = database.CreateContext())
        {
            var fail = await db.LotEvents.SingleAsync(e => e.Type == LotEventType.TrackOut && e.Result == MeasurementResult.Fail);
            var l0005 = await db.Lots.SingleAsync(l => l.LotNumber == "L0005");
            db.LotEvents.Add(new LotEvent
            {
                LotId = l0005.Id,
                Type = LotEventType.Hold,
                Timestamp = fail.Timestamp,
                UserName = "ai-assistant",
                Source = EventSource.Mcp,
                RouteStepId = l0005.CurrentStepId,
                EquipmentId = fail.EquipmentId,
                Comment = "Manual hold by the AI, saved at the same moment by chance."
            });
            await db.SaveChangesAsync();
        }

        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);

        var excursions = McpTestClient.Json(await McpTestClient.CallAsync(client, "get_tool_excursions", Spt03));

        Assert.Equal(["L0006"], excursions.GetProperty("holdsCaused").EnumerateArray().Select(h => h.GetProperty("lotNumber").GetString()));
    }

    // Q34: newest first by time, at most 50 track-outs and 50 holds. The rows are added with the
    // newest time first, so their Id order is the opposite of their time order.
    [Fact]
    public async Task Q34_MoreThan50Excursions_AreCappedAt50_NewestFirst()
    {
        var start = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        await using (var db = database.CreateContext())
        {
            var lot = await db.Lots.SingleAsync(l => l.LotNumber == "L0002");
            var machine = await db.Equipment.SingleAsync(e => e.Code == "SPT-03");
            var step = await db.RouteSteps.SingleAsync(s => s.Sequence == 20);
            for (var i = 59; i >= 0; i--)
            {
                var time = start.AddMinutes(i);
                var isFail = i % 2 == 0;
                db.LotEvents.Add(new LotEvent
                {
                    LotId = lot.Id, Type = LotEventType.TrackOut, Timestamp = time, UserName = "op.lim", Source = EventSource.Web,
                    RouteStepId = step.Id, EquipmentId = machine.Id, RecipeName = "ALN-1000", RecipeVersion = 2,
                    Measurement = isFail ? 1030m + i : 1010m, Result = isFail ? MeasurementResult.Fail : MeasurementResult.Warning,
                    LslAtTime = 985m, LclAtTime = 992m, UclAtTime = 1008m, UslAtTime = 1015m
                });
                db.LotEvents.Add(new LotEvent
                {
                    LotId = lot.Id, Type = LotEventType.Hold, Timestamp = time, UserName = "system", Source = EventSource.System,
                    RouteStepId = step.Id, EquipmentId = machine.Id, Comment = $"Hold {i}"
                });
            }

            await db.SaveChangesAsync();
        }

        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);

        var excursions = McpTestClient.Json(await McpTestClient.CallAsync(client, "get_tool_excursions", Spt03));

        var trackOutTimes = excursions.GetProperty("outOfLimitTrackOuts").EnumerateArray()
            .Select(t => t.GetProperty("time").GetDateTimeOffset().UtcDateTime).ToList();
        Assert.Equal(Enumerable.Range(10, 50).Reverse().Select(i => start.AddMinutes(i)), trackOutTimes);

        // Only holds at the time of a Fail count (Q34): the 30 even minutes.
        var holdComments = excursions.GetProperty("holdsCaused").EnumerateArray()
            .Select(h => h.GetProperty("comment").GetString()).ToList();
        Assert.Equal(Enumerable.Range(0, 30).Reverse().Select(i => $"Hold {i * 2}"), holdComments);
    }

    // Q34: holds are capped at 50 too.
    [Fact]
    public async Task Q34_MoreThan50HoldsCaused_AreCappedAt50_NewestFirst()
    {
        var start = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        await using (var db = database.CreateContext())
        {
            var lot = await db.Lots.SingleAsync(l => l.LotNumber == "L0002");
            var machine = await db.Equipment.SingleAsync(e => e.Code == "SPT-03");
            var step = await db.RouteSteps.SingleAsync(s => s.Sequence == 20);
            for (var i = 0; i < 60; i++)
            {
                var time = start.AddMinutes(i);
                db.LotEvents.Add(new LotEvent
                {
                    LotId = lot.Id, Type = LotEventType.TrackOut, Timestamp = time, UserName = "op.lim", Source = EventSource.Web,
                    RouteStepId = step.Id, EquipmentId = machine.Id, RecipeName = "ALN-1000", RecipeVersion = 2,
                    Measurement = 1030m, Result = MeasurementResult.Fail,
                    LslAtTime = 985m, LclAtTime = 992m, UclAtTime = 1008m, UslAtTime = 1015m
                });
                db.LotEvents.Add(new LotEvent
                {
                    LotId = lot.Id, Type = LotEventType.Hold, Timestamp = time, UserName = "system", Source = EventSource.System,
                    RouteStepId = step.Id, EquipmentId = machine.Id, Comment = $"Hold {i}"
                });
            }

            await db.SaveChangesAsync();
        }

        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);

        var excursions = McpTestClient.Json(await McpTestClient.CallAsync(client, "get_tool_excursions", Spt03));

        Assert.Equal(50, excursions.GetProperty("outOfLimitTrackOuts").GetArrayLength());
        Assert.Equal(Enumerable.Range(10, 50).Reverse().Select(i => $"Hold {i}"),
            excursions.GetProperty("holdsCaused").EnumerateArray().Select(h => h.GetProperty("comment").GetString()));
    }

    // Section 10: get_equipment_status gives the last 20 messages, newest first, as stored.
    [Fact]
    public async Task Section10_GetEquipmentStatus_GivesTheLast20Messages_NewestFirst()
    {
        await using (var db = database.CreateContext())
        {
            var machine = await db.Equipment.SingleAsync(e => e.Code == "SPT-02");
            for (var i = 0; i < 30; i++)
            {
                db.EquipmentMessages.Add(new EquipmentMessage
                {
                    EquipmentId = machine.Id, Timestamp = DateTime.UtcNow.AddSeconds(i), Direction = MessageDirection.EquipmentToHost,
                    Stream = 1, Function = 13, Name = "Test", Body = $$"""{"n":{{i}}}"""
                });
                await db.SaveChangesAsync();
            }
        }

        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);

        var status = McpTestClient.Json(await McpTestClient.CallAsync(client, "get_equipment_status", new() { ["machineCode"] = "SPT-02" }));

        Assert.Equal(Enumerable.Range(10, 20).Reverse().Select(i => $$"""{"n":{{i}}}"""),
            status.GetProperty("lastMessages").EnumerateArray().Select(m => m.GetProperty("body").GetString()));
    }

    // Section 10: get_lots_on_hold lists at most 50 lots.
    [Fact]
    public async Task Section10_GetLotsOnHold_With55HeldLots_GivesAtMost50()
    {
        for (var i = 0; i < 52; i++)
        {
            var lotNumber = await _calls.CreateLotAsync(25);
            await using var db = database.CreateContext();
            await new LotService(db, new RecordingGateway()).HoldLotAsync(lotNumber, "Cap test.", Assistant);
        }

        foreach (var lotNumber in new[] { "L0003", "L0005", "L0004" })
        {
            await using var db = database.CreateContext();
            await new LotService(db, new RecordingGateway()).HoldLotAsync(lotNumber, "Cap test.", Assistant);
        }

        Assert.Equal(55, (await SqlRows.ReadAsync(database, "SELECT Id FROM Lots WHERE Status = 'OnHold'")).Count);
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);

        var lots = McpTestClient.Json(await McpTestClient.CallAsync(client, "get_lots_on_hold")).EnumerateArray().ToList();

        Assert.Equal(50, lots.Count);
        Assert.Equal(50, lots.Select(l => l.GetProperty("lotNumber").GetString()).Distinct().Count());
    }

    // Section 10: get_lot_history gives at most 50 events: the newest, oldest first.
    [Fact]
    public async Task Section10_GetLotHistory_WithMoreThan50Events_GivesTheNewest50_OldestFirst()
    {
        for (var i = 0; i < 30; i++)
        {
            await using (var db = database.CreateContext())
            {
                await new LotService(db, new RecordingGateway()).HoldLotAsync("L0005", $"Hold {i}.", Assistant);
            }

            var rowVersion = (await _calls.LoadLotAsync("L0005")).RowVersion;
            await using (var db = database.CreateContext())
            {
                await new LotService(db, new RecordingGateway()).DecideAsync("L0005", DispositionAction.Release, $"Release {i}.", rowVersion, Engineer);
            }
        }

        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);

        var events = McpTestClient.Json(await McpTestClient.CallAsync(client, "get_lot_history", new() { ["lotNumber"] = "L0005" }))
            .GetProperty("events").EnumerateArray().ToList();

        var sql = await SqlRows.ReadAsync(database, """
            SELECT x.Type, x.Comment FROM (
                SELECT TOP 50 e.Id, e.Type, e.Comment FROM LotEvents e JOIN Lots l ON l.Id = e.LotId
                WHERE l.LotNumber = 'L0005' ORDER BY e.Id DESC) x
            ORDER BY x.Id
            """);
        Assert.Equal(61, (await SqlRows.ReadAsync(database, "SELECT e.Id FROM LotEvents e JOIN Lots l ON l.Id = e.LotId WHERE l.LotNumber = 'L0005'")).Count);
        Assert.Equal(sql, events.Select(e => SqlRows.Line(e, "type", "comment")));
        Assert.Equal("Release 29.", events[^1].GetProperty("comment").GetString());
    }
}
