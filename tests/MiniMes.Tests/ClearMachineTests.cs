using MiniMes.Web.Domain;

namespace MiniMes.Tests;

// R12 through LotService. Who may clear a machine is tested in DispositionServiceTests (R9).
[Collection(DatabaseCollection.Name)]
public class ClearMachineTests(MesTestDatabase database) : IAsyncLifetime
{
    private readonly LotServiceCalls _lots = new(database);
    private readonly DispositionCalls _calls = new(database);

    public Task InitializeAsync()
    {
        return database.ResetAsync();
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    [Theory]
    [InlineData("", "Add a comment about the check. It is saved in the machine's history.")]
    [InlineData(" \r\n\t ", "Add a comment about the check. It is saved in the machine's history.")]
    public async Task R12_Clear_WithoutAComment_IsRefusedAndSavesNothing(string comment, string message)
    {
        await FailL0005OnSpt02Async();

        await AssertRefusedAsync("SPT-02", comment, message);
    }

    // R12: the comment column holds 500 characters.
    [Fact]
    public async Task R12_Clear_500CharactersAreSaved_501AreRefused()
    {
        await FailL0005OnSpt02Async();
        await AssertRefusedAsync("SPT-02", new string('x', 501),
            "The reason can have at most 500 characters. This one has 501.");

        await _calls.ClearAsync("SPT-02", new string('x', 500));

        var events = (await _lots.LoadMachineAsync("SPT-02")).Events.OrderBy(e => e.Id).ToList();
        Assert.Equal([EquipmentEventType.Blocked, EquipmentEventType.Cleared], events.Select(e => e.Type));
        Assert.Equal(500, events[1].Comment.Length);
    }

    [Fact]
    public async Task R12_Clear_UnknownOrUnblockedMachine_IsRefusedAndSavesNothing()
    {
        await AssertRefusedAsync("SPT-99", "Checked", "There is no machine SPT-99.");
        await AssertRefusedAsync("SPT-02", "Checked", "SPT-02 is not blocked, so there is nothing to clear.");
    }

    // R12: the machine can run lots again, but the held lots still need their own decisions (R6).
    [Fact]
    public async Task R12_Clear_UnblocksOnlyThisMachine_AndReleasesNoLot()
    {
        await FailL0005OnSpt02Async();
        var other = await _lots.CreateLotAsync(25);
        await _lots.RunStepAsync(other, 10, "SPT-01", 230m);
        var start = DateTime.UtcNow;

        await _calls.ClearAsync("SPT-02", "Target replaced");

        var cleared = await _lots.LoadMachineAsync("SPT-02");
        Assert.False(cleared.NeedsCheck);
        var lastEvent = cleared.Events.OrderBy(e => e.Id).Last();
        Assert.Equal(EquipmentEventType.Cleared, lastEvent.Type);
        Assert.InRange(lastEvent.Timestamp, start, DateTime.UtcNow);
        Assert.True((await _lots.LoadMachineAsync("SPT-01")).NeedsCheck);

        foreach (var lotNumber in new[] { "L0003", "L0004", "L0005", other })
        {
            Assert.Equal(LotStatus.OnHold, (await _lots.LoadLotAsync(lotNumber)).Status);
        }
    }

    // R2 and R12 together: refused before, accepted after. A new failure blocks the machine again.
    [Fact]
    public async Task R12_Clear_AllowsTrackIn_AndANewFailBlocksAgain()
    {
        await FailL0005OnSpt02Async();
        await _calls.DecideAsync("L0005", DispositionAction.Rework, "Strip and deposit again");

        var refused = await Assert.ThrowsAsync<DomainException>(() => _lots.TrackInAsync("L0005", 20, "SPT-02"));
        Assert.Contains("SPT-02 is blocked", refused.Message);

        await _calls.ClearAsync("SPT-02", "Target replaced");
        await _lots.RunStepAsync("L0005", 20, "SPT-02", 1031m);

        var machine = await _lots.LoadMachineAsync("SPT-02");
        Assert.True(machine.NeedsCheck);
        Assert.Equal(
            [EquipmentEventType.Blocked, EquipmentEventType.Cleared, EquipmentEventType.Blocked],
            machine.Events.OrderBy(e => e.Id).Select(e => e.Type));
    }

    private async Task FailL0005OnSpt02Async()
    {
        await _lots.RunStepAsync("L0005", 10, "SPT-01", 200m);
        await _lots.RunStepAsync("L0005", 20, "SPT-02", 1030m);
    }

    private async Task AssertRefusedAsync(string machineCode, string comment, string message)
    {
        var before = await _lots.ReadEverythingAsync();

        var exception = await Assert.ThrowsAsync<DomainException>(() => _calls.ClearAsync(machineCode, comment));

        Assert.Equal(message, exception.Message);
        Assert.Equal(before, await _lots.ReadEverythingAsync());
    }
}
