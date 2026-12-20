using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MiniMes.Web.Data;
using MiniMes.Web.Domain;
using MiniMes.Web.Equipment;
using MiniMes.Web.Services;

namespace MiniMes.Tests;

// Tester's edge cases for the message handler's second try (R7, R8, R13, R14). The real handler runs
// with a small DI container whose DbContexts carry the test's interceptors, against MiniMes_Tests.
[Collection(DatabaseCollection.Name)]
public class EquipmentHandlerRetryEdgeTests(MesTestDatabase database) : IAsyncLifetime
{
    private static readonly Actor Spt02 = new("SPT-02", UserRole.Equipment, EventSource.Equipment);

    private readonly LotServiceCalls _lots = new(database);

    // How many DbContexts (= DI scopes that used the database) the handler made during one run.
    private int _contextsCreated;

    public Task InitializeAsync()
    {
        return database.ResetAsync();
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    // R13 + R7: the first save of a Fail report meets a change to L0003, a lot it must contain. The
    // second try reads everything again: L0005 held (Fail), L0003 and L0004 contained, SPT-02 blocked
    // once, the other person's change to L0003 kept, the S6F11 stored once.
    [Fact]
    public async Task R13_FailReport_ContainedLotChangesOnTheFirstSave_SecondTryHoldsContainsAndBlocksOnce()
    {
        var lotId = await TrackInOnSpt02Async("L0005");
        var changed = false;
        var probe = new SaveProbe(async () =>
        {
            if (changed)
            {
                return;
            }

            changed = true;
            await using var other = database.CreateContext();
            var l0003 = await other.Lots.SingleAsync(l => l.LotNumber == "L0003");
            l0003.WaferCount = 24;
            await other.SaveChangesAsync();
        });

        var messages = await RunHandlerAsync([probe], SecsMessage.ProcessComplete("SPT-02", lotId, "L0005", 1030m), "S6F12");

        Assert.Equal(["S6F11", "S6F12"], messages.Select(TestApp.Code));

        var failed = await _lots.LoadLotAsync("L0005");
        Assert.Equal((LotStatus.OnHold, HoldKind.Fail, 20), (failed.Status, failed.HoldKind, failed.CurrentStep?.Sequence));
        Assert.Single(failed.Events, e => e.Type == LotEventType.TrackOut && e.RouteStepId == failed.CurrentStepId);

        var l0003 = await _lots.LoadLotAsync("L0003");
        Assert.Equal((LotStatus.OnHold, HoldKind.Containment, 24), (l0003.Status, l0003.HoldKind, l0003.WaferCount));
        Assert.Equal(HoldKind.Containment, (await _lots.LoadLotAsync("L0004")).HoldKind);

        var machine = await _lots.LoadMachineAsync("SPT-02");
        Assert.True(machine.NeedsCheck);
        Assert.Equal(EquipmentEventType.Blocked, Assert.Single(machine.Events).Type);
    }

    // R13: the first save of the S6F11 is committed, then an error comes. The lot must not be tracked
    // out twice: one TrackOut at step 20, and L0005 waits at step 30 (not 40).
    [Fact]
    public async Task R13_ProcessComplete_FirstSaveCommitsThenThrows_TheLotIsTrackedOutOnlyOnce()
    {
        var lotId = await TrackInOnSpt02Async("L0005");
        var probe = new ThrowAfterFirstCommitProbe();

        await RunHandlerAsync([probe], SecsMessage.ProcessComplete("SPT-02", lotId, "L0005", 1000m), "S6F12");

        var lot = await _lots.LoadLotAsync("L0005");
        Assert.Equal((LotStatus.Waiting, 30), (lot.Status, lot.CurrentStep?.Sequence));
        Assert.Equal(2, lot.Events.Count(e => e.Type == LotEventType.TrackOut)); // step 10 by hand, step 20 by SPT-02
        Assert.Equal(1, lot.Events.Count(e => e.Type == LotEventType.TrackOut && e.Source == EventSource.Equipment));
    }

    // R8 + R13: same failure. The machine sent one S6F11, so the log has one S6F11 row, not one per try.
    [Fact]
    public async Task R8_ProcessComplete_FirstSaveCommitsThenThrows_TheS6F11IsStoredOnce()
    {
        var lotId = await TrackInOnSpt02Async("L0005");
        var probe = new ThrowAfterFirstCommitProbe();

        var messages = await RunHandlerAsync([probe], SecsMessage.ProcessComplete("SPT-02", lotId, "L0005", 1000m), "S6F12");

        Assert.Equal(["S6F11", "S6F12"], messages.Select(TestApp.Code));
    }

    // R14 + R8: the first save of the S5F1 is committed, then an error comes. One alarm from the
    // machine is one Alarm event and one S5F1 row; the second try must not add another of each.
    [Fact]
    public async Task R14_Alarm_FirstSaveCommitsThenThrows_OneAlarmEventAndOneS5F1()
    {
        await TrackInOnSpt02Async("L0005");
        var probe = new ThrowAfterFirstCommitProbe();

        var messages = await RunHandlerAsync([probe], SecsMessage.AlarmReport("SPT-02", "Chamber pressure high"), "S5F2");

        var lot = await _lots.LoadLotAsync("L0005");
        Assert.Equal((LotStatus.OnHold, HoldKind.EquipmentAlarm), (lot.Status, lot.HoldKind));
        Assert.Single(lot.Events, e => e.Type == LotEventType.Hold);

        var machine = await _lots.LoadMachineAsync("SPT-02");
        Assert.Equal(EquipmentEventType.Alarm, Assert.Single(machine.Events).Type);
        Assert.Equal(["S5F1", "S5F2"], messages.Select(TestApp.Code));
    }

    // R13 last sentence: a late S6F11 (the lot is held after an alarm) is a normal outcome, not an
    // error. It is stored in one save and answered, with no second try, and nothing else changes.
    // Two DbContexts: one for the report, one for the S6F12.
    [Fact]
    public async Task R13_LateS6F11_IsStoredInOneTry_Answered_AndChangesNothingElse()
    {
        var lotId = await TrackInOnSpt02Async("L0005");
        await using (var db = database.CreateContext())
        {
            await new LotService(db, new RecordingGateway()).ReportAlarmAsync(SecsMessage.AlarmReport("SPT-02", "Chamber pressure high"), Spt02);
        }

        var before = (await _lots.ReadEverythingAsync()).Split(Environment.NewLine);
        var probe = new SaveProbe();

        var messages = await RunHandlerAsync([probe], SecsMessage.ProcessComplete("SPT-02", lotId, "L0005", 1000m), "S6F12");

        Assert.Equal(["S6F11", "S6F12"], messages.Select(TestApp.Code));
        Assert.All(messages, m => Assert.Equal(lotId, m.LotId));
        Assert.Equal(2, probe.SaveCount);
        Assert.Equal(2, _contextsCreated);

        // ReadEverythingAsync has one line per table; line 4 is the message log.
        var after = (await _lots.ReadEverythingAsync()).Split(Environment.NewLine);
        Assert.Equal(before.Where((_, index) => index != 4), after.Where((_, index) => index != 4));
    }

    // R3 + R8: a report that a rule refuses (5 decimals cannot be stored, see R3 tests) changes no
    // lot, no machine and no event, but the S6F11 is still stored once and answered.
    [Fact]
    public async Task R8_ReportRefusedByARule_IsStoredOnceAndAnswered_AndChangesNothingElse()
    {
        var lotId = await TrackInOnSpt02Async("L0005");
        var before = (await _lots.ReadEverythingAsync()).Split(Environment.NewLine);

        var messages = await RunHandlerAsync([new SaveProbe()], SecsMessage.ProcessComplete("SPT-02", lotId, "L0005", 1000.00001m), "S6F12");

        Assert.Equal(["S6F11", "S6F12"], messages.Select(TestApp.Code));
        Assert.Contains("1000.00001", messages[0].Body);
        Assert.Equal(LotStatus.InProcess, (await _lots.LoadLotAsync("L0005")).Status);

        var after = (await _lots.ReadEverythingAsync()).Split(Environment.NewLine);
        Assert.Equal(before.Where((_, index) => index != 4), after.Where((_, index) => index != 4));
    }

    // R3 + R8 (round 2): a rule refusal would refuse again, so the report is tried once. DbContexts:
    // the one try, the "already stored?" check, the S6F11 stored alone, the S6F12. Saves: the last two.
    [Fact]
    public async Task R8_ReportRefusedByARule_IsTriedOnlyOnce()
    {
        var lotId = await TrackInOnSpt02Async("L0005");
        var probe = new SaveProbe();

        var messages = await RunHandlerAsync([probe], SecsMessage.ProcessComplete("SPT-02", lotId, "L0005", 1000.00001m), "S6F12");

        Assert.Equal(["S6F11", "S6F12"], messages.Select(TestApp.Code));
        Assert.Equal(2, probe.SaveCount);
        Assert.Equal(4, _contextsCreated);
    }

    // R7 + R8: every try of the S6F11 meets a change by someone else. Nothing of the report is
    // applied, but the S6F11 is still stored once (alone) and answered once.
    [Fact]
    public async Task R13_ConflictOnBothTries_TheS6F11IsStoredAloneOnce_AnsweredOnce_AndNothingApplied()
    {
        var lotId = await TrackInOnSpt02Async("L0005");
        var probe = new ConflictOnFirstReportSaveProbe(database.CreateContext, conflictEveryTime: true);

        var messages = await RunHandlerAsync([probe], SecsMessage.ProcessComplete("SPT-02", lotId, "L0005", 1030m), "S6F12");

        Assert.Equal(["S6F11", "S6F12"], messages.Select(TestApp.Code));
        Assert.All(messages, m => Assert.Equal(lotId, m.LotId));

        // Two tries, then the message alone.
        Assert.Equal(3, probe.ReportSaveAttempts[lotId]);

        var lot = await _lots.LoadLotAsync("L0005");
        Assert.Equal((LotStatus.InProcess, 20), (lot.Status, lot.CurrentStep?.Sequence));
        Assert.DoesNotContain(lot.Events, e => e.Type == LotEventType.TrackOut && e.Source == EventSource.Equipment);
        Assert.Equal(LotStatus.Waiting, (await _lots.LoadLotAsync("L0003")).Status);
        Assert.False((await _lots.LoadMachineAsync("SPT-02")).NeedsCheck);
    }

    // R8 + R13: two S6F11 from SPT-02 for two different lots, sent right after each other, each meeting
    // a conflict on its first save. The receipt-time check must not mix them up: each report is applied
    // exactly once, each S6F11 is stored once with its own lot, and each is answered.
    [Fact]
    public async Task R13_TwoReportsForTwoLotsOnSpt02_BackToBack_WithConflicts_AreBothAppliedOnce()
    {
        var l0006 = await _lots.CreateLotAsync(25);
        var firstId = await TrackInOnSpt02Async("L0005");
        var secondId = await TrackInOnSpt02Async(l0006);
        var probe = new ConflictOnFirstReportSaveProbe(database.CreateContext);

        var gateway = new SimulatedEquipmentGateway();
        var firstNewId = await TestApp.NextMessageIdAsync(database);
        await using var services = BuildServices([probe], gateway);
        using var handler = new EquipmentMessageHandler(
            gateway, services.GetRequiredService<IServiceScopeFactory>(), NullLogger<EquipmentMessageHandler>.Instance);
        await handler.StartAsync(CancellationToken.None);
        try
        {
            await gateway.SendToHostAsync(SecsMessage.ProcessComplete("SPT-02", firstId, "L0005", 1000m));
            await gateway.SendToHostAsync(SecsMessage.ProcessComplete("SPT-02", secondId, l0006, 1001m));
            await TestApp.WaitForMessageAsync(database, firstNewId, "S6F12", count: 2);
        }
        finally
        {
            await handler.StopAsync(CancellationToken.None);
        }

        var messages = await TestApp.ReadMessagesAsync(database, firstNewId);
        Assert.Equal(
            [("S6F11", firstId), ("S6F12", firstId), ("S6F11", secondId), ("S6F12", secondId)],
            messages.Select(m => (TestApp.Code(m), m.LotId ?? 0)));
        Assert.Equal(2, probe.ReportSaveAttempts[firstId]);
        Assert.Equal(2, probe.ReportSaveAttempts[secondId]);

        foreach (var (lotNumber, measurement) in new[] { ("L0005", 1000m), (l0006, 1001m) })
        {
            var lot = await _lots.LoadLotAsync(lotNumber);
            Assert.Equal((LotStatus.Waiting, 30), (lot.Status, lot.CurrentStep?.Sequence));
            var byMachine = Assert.Single(lot.Events, e => e.Type == LotEventType.TrackOut && e.Source == EventSource.Equipment);
            Assert.Equal(("SPT-02", measurement), (byMachine.UserName, byMachine.Measurement));
        }
    }

    // Starts the real handler, lets the machine send one message, waits until the MES's answer is
    // stored, stops the handler, and returns the messages stored during the run.
    private async Task<List<EquipmentMessage>> RunHandlerAsync(IInterceptor[] interceptors, SecsMessage message, string answerCode)
    {
        var gateway = new SimulatedEquipmentGateway();
        await using var services = BuildServices(interceptors, gateway);

        var firstNewId = await TestApp.NextMessageIdAsync(database);
        using var handler = new EquipmentMessageHandler(
            gateway, services.GetRequiredService<IServiceScopeFactory>(), NullLogger<EquipmentMessageHandler>.Instance);

        await handler.StartAsync(CancellationToken.None);
        try
        {
            await gateway.SendToHostAsync(message);
            await TestApp.WaitForMessageAsync(database, firstNewId, answerCode);
        }
        finally
        {
            await handler.StopAsync(CancellationToken.None);
        }

        return await TestApp.ReadMessagesAsync(database, firstNewId);
    }

    // The same registrations as Program.cs, except that each DbContext carries the interceptors and
    // is counted in _contextsCreated.
    private ServiceProvider BuildServices(IInterceptor[] interceptors, SimulatedEquipmentGateway gateway)
    {
        string connection;
        using (var db = database.CreateContext())
        {
            connection = db.Database.GetConnectionString()!;
        }

        return new ServiceCollection()
            .AddScoped<MesDbContext>(_ =>
            {
                _contextsCreated++;
                var options = new DbContextOptionsBuilder<MesDbContext>()
                    .UseSqlServer(connection)
                    .AddInterceptors(interceptors)
                    .Options;
                return new MesDbContext(options);
            })
            .AddScoped<LotService>()
            .AddSingleton<IEquipmentGateway>(gateway)
            .BuildServiceProvider();
    }

    private async Task<int> TrackInOnSpt02Async(string lotNumber)
    {
        await _lots.RunStepAsync(lotNumber, 10, "SPT-01", 200m);
        await _lots.TrackInAsync(lotNumber, 20, "SPT-02");
        return (await _lots.LoadLotAsync(lotNumber)).Id;
    }
}
