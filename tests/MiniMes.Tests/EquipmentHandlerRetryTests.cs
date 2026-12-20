using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MiniMes.Web.Data;
using MiniMes.Web.Domain;
using MiniMes.Web.Equipment;
using MiniMes.Web.Services;

namespace MiniMes.Tests;

// R13, R14 with R7: what the message handler does when saving a report fails. The real handler runs
// with a small DI container whose DbContexts carry a SaveProbe, so a test can make a save fail.
[Collection(DatabaseCollection.Name)]
public class EquipmentHandlerRetryTests(MesTestDatabase database) : IAsyncLifetime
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

    // R14 + R7: the first save of the alarm meets a change to the running lot and is refused. The
    // second try reads the lot again and applies the alarm: SPT-02 blocked, the lot held, the other
    // person's change kept, and the S5F1 stored once.
    [Fact]
    public async Task R14_AlarmSave_HitsAConflict_TheSecondTryBlocksTheMachineAndHoldsTheLot()
    {
        await TrackInOnSpt02Async("L0005");
        var probe = new SaveProbe(ChangeL0005OnTheFirstSave());

        var messages = await RunHandlerAsync(probe, SecsMessage.AlarmReport("SPT-02", "Chamber pressure high"), "S5F2");

        Assert.Equal(["S5F1", "S5F2"], messages.Select(TestApp.Code));
        var lot = await _lots.LoadLotAsync("L0005");
        Assert.Equal((LotStatus.OnHold, HoldKind.EquipmentAlarm, 23), (lot.Status, lot.HoldKind, lot.WaferCount));
        var machine = await _lots.LoadMachineAsync("SPT-02");
        Assert.True(machine.NeedsCheck);
        Assert.Equal(EquipmentEventType.Alarm, Assert.Single(machine.Events).Type);
    }

    // R13 + R7: the same for the S6F11. The second try tracks the lot out as SPT-02.
    [Fact]
    public async Task R13_ProcessCompleteSave_HitsAConflict_TheSecondTryTracksTheLotOut()
    {
        var lotId = await TrackInOnSpt02Async("L0005");
        var probe = new SaveProbe(ChangeL0005OnTheFirstSave());

        var messages = await RunHandlerAsync(probe, SecsMessage.ProcessComplete("SPT-02", lotId, "L0005", 1000m), "S6F12");

        Assert.Equal(["S6F11", "S6F12"], messages.Select(TestApp.Code));
        var lot = await _lots.LoadLotAsync("L0005");
        Assert.Equal((LotStatus.Waiting, 30, 23), (lot.Status, lot.CurrentStep?.Sequence, lot.WaferCount));
        var trackOut = lot.Events.Last(e => e.Type == LotEventType.TrackOut);
        Assert.Equal(("SPT-02", EventSource.Equipment, 1000m), (trackOut.UserName, trackOut.Source, trackOut.Measurement));
    }

    // R8, PLAN section 9: an error that is not a conflict (here: before the first save, like a database
    // timeout) is not tried again, because such an error may also come after the commit. The message
    // is checked, found not stored, then stored alone and answered. Nothing else changes.
    [Fact]
    public async Task R8_ReportWhoseSaveFailsWithoutAConflict_IsNotRetried_StoredAloneAndAnswered()
    {
        await TrackInOnSpt02Async("L0005");
        var failed = false;
        var probe = new SaveProbe(() =>
        {
            if (!failed)
            {
                failed = true;
                throw new InvalidOperationException("The database did not answer in time.");
            }

            return Task.CompletedTask;
        });
        var lotsBefore = await _lots.ReadEverythingAsync();

        var messages = await RunHandlerAsync(probe, SecsMessage.AlarmReport("SPT-02", "Chamber pressure high"), "S5F2");

        Assert.Equal(["S5F1", "S5F2"], messages.Select(TestApp.Code));
        Assert.Equal(LotStatus.InProcess, (await _lots.LoadLotAsync("L0005")).Status);
        Assert.False((await _lots.LoadMachineAsync("SPT-02")).NeedsCheck);

        // Three saves: the failed report, the S5F1 alone, the S5F2. A second try would be a fourth.
        Assert.Equal(3, probe.SaveCount);

        // Only the message log grew. ReadEverythingAsync has one line per table, in this order: Lots,
        // LotEvents, Equipment, EquipmentEvents, EquipmentMessages, DispositionRequests. The
        // EquipmentMessages line (index 4) is removed before comparing.
        var before = lotsBefore.Split(Environment.NewLine).ToList();
        var after = (await _lots.ReadEverythingAsync()).Split(Environment.NewLine).ToList();
        before.RemoveAt(4);
        after.RemoveAt(4);
        Assert.Equal(before, after);
    }

    // R8: the first save of the S5F1 commits, then an error comes (ThrowAfterFirstCommitProbe, the
    // tester's). The handler finds the message already stored and neither tries again nor stores it
    // alone: one S5F1 row, one Alarm event, one hold.
    [Fact]
    public async Task R8_AlarmSaveCommitsThenThrows_IsFoundStored_AndNotAppliedAgain()
    {
        await TrackInOnSpt02Async("L0005");
        var probe = new ThrowAfterFirstCommitProbe();

        var messages = await RunHandlerAsync(probe, SecsMessage.AlarmReport("SPT-02", "Chamber pressure high"), "S5F2");

        Assert.Equal(["S5F1", "S5F2"], messages.Select(TestApp.Code));

        // Two committed saves: the alarm (then the error) and the S5F2.
        Assert.Equal(2, probe.CommittedSaves);
        Assert.Equal(EquipmentEventType.Alarm, Assert.Single((await _lots.LoadMachineAsync("SPT-02")).Events).Type);
        Assert.Single((await _lots.LoadLotAsync("L0005")).Events, e => e.Type == LotEventType.Hold);
    }

    // Someone else changes L0005 just before the first save, and only then.
    private Func<Task> ChangeL0005OnTheFirstSave()
    {
        var changed = false;
        return async () =>
        {
            if (changed)
            {
                return;
            }

            changed = true;
            await using var other = database.CreateContext();

            // L0005 has 24 wafers in the seed; the value must really change to give a new RowVersion.
            var sameLot = await other.Lots.SingleAsync(l => l.LotNumber == "L0005");
            sameLot.WaferCount = 23;
            await other.SaveChangesAsync();
        };
    }

    // Starts the real handler, lets the machine send one message, waits for the MES's answer to be
    // stored, stops the handler, and returns the messages stored during the run.
    // The interceptor is a SaveProbe (before the save) or a ThrowAfterFirstCommitProbe (after the commit).
    private async Task<List<EquipmentMessage>> RunHandlerAsync(SaveChangesInterceptor probe, SecsMessage message, string answerCode)
    {
        var gateway = new SimulatedEquipmentGateway();
        string connection;
        await using (var db = database.CreateContext())
        {
            connection = db.Database.GetConnectionString() ?? throw new InvalidOperationException("The test database has no connection string.");
        }

        // The same registrations as Program.cs, except that each DbContext carries the probe.
        await using var services = new ServiceCollection()
            .AddScoped<MesDbContext>(_ => new MesDbContext(
                new DbContextOptionsBuilder<MesDbContext>().UseSqlServer(connection).AddInterceptors(probe).Options))
            .AddScoped<LotService>()
            .AddSingleton<IEquipmentGateway>(gateway)
            .BuildServiceProvider();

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

    private async Task<int> TrackInOnSpt02Async(string lotNumber)
    {
        await _lots.RunStepAsync(lotNumber, 10, "SPT-01", 200m);
        await _lots.TrackInAsync(lotNumber, 20, "SPT-02");
        return (await _lots.LoadLotAsync(lotNumber)).Id;
    }
}
