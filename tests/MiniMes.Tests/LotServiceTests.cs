using Microsoft.EntityFrameworkCore;
using MiniMes.Web.Domain;
using MiniMes.Web.Services;

namespace MiniMes.Tests;

// LotService against a real SQL Server database. Every call uses its own DbContext, like separate
// web requests, so a test fails when the service forgets to load something.
[Collection(DatabaseCollection.Name)]
public class LotServiceTests(MesTestDatabase database) : IAsyncLifetime
{
    private static readonly Actor Operator = new("op.lim", UserRole.Operator, EventSource.Web);
    private static readonly Actor Engineer = new("eng.tan", UserRole.Engineer, EventSource.Web);
    private static readonly Actor Machine = new("SPT-02", UserRole.Equipment, EventSource.Equipment);
    private static readonly Actor Assistant = new("ai-assistant", UserRole.Assistant, EventSource.Mcp);

    public Task InitializeAsync()
    {
        return database.ResetAsync();
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    [Fact]
    public async Task R1_CreateLot_SavesTheNextNumberAndTheCreatedEvent()
    {
        await using (var db = database.CreateContext())
        {
            await new LotService(db).CreateLotAsync(12, Engineer);
        }

        var lot = await LoadLotAsync("L0006");
        Assert.Equal(12, lot.WaferCount);
        Assert.Equal(LotStatus.Waiting, lot.Status);
        Assert.Equal(10, lot.CurrentStep?.Sequence);

        var created = Assert.Single(lot.Events);
        Assert.Equal(LotEventType.Created, created.Type);
        Assert.Equal("eng.tan", created.UserName);
        Assert.Equal(EventSource.Web, created.Source);
    }

    [Fact]
    public async Task R2_TrackIn_SavesTheMachineAndTheActiveRecipeVersion()
    {
        await MoveL0005ToStep20Async();

        await TrackInAsync("L0005", 20, "SPT-03");

        var lot = await LoadLotAsync("L0005");
        Assert.Equal(LotStatus.InProcess, lot.Status);
        Assert.Equal("SPT-03", lot.CurrentEquipment?.Code);
        Assert.Equal(2, lot.CurrentRecipeVersion?.Version);
    }

    [Fact]
    public async Task R2_TrackIn_UnknownLotOrMachine_IsRejected()
    {
        var noLot = await Assert.ThrowsAsync<DomainException>(() => TrackInAsync("L9999", 10, "SPT-01", Operator, []));
        var noMachine = await Assert.ThrowsAsync<DomainException>(() => TrackInAsync("L0005", 10, "SPT-99"));

        Assert.Equal("There is no lot L9999.", noLot.Message);
        Assert.Equal("There is no machine SPT-99.", noMachine.Message);
    }

    // If the service did not load all route steps, the lot would be Completed here.
    [Fact]
    public async Task R4_TrackOut_PassAtStep10_WaitsAtStep20()
    {
        await TrackInAsync("L0005", 10, "SPT-01");

        var outcome = await TrackOutAsync("L0005", 201m);

        Assert.Equal(MeasurementResult.Pass, outcome.Result);
        var lot = await LoadLotAsync("L0005");
        Assert.Equal(LotStatus.Waiting, lot.Status);
        Assert.Equal(20, lot.CurrentStep?.Sequence);
        Assert.Null(lot.CurrentEquipmentId);
        Assert.Null(lot.CurrentRecipeVersionId);
    }

    // L0003 (Waiting) and L0004 (InProcess on TRM-01) both ran on SPT-02 before.
    [Fact]
    public async Task R5_TrackOut_Fail_HoldsTheOtherLotsAndBlocksTheMachine()
    {
        await MoveL0005ToStep20Async();
        await TrackInAsync("L0005", 20, "SPT-02");

        var outcome = await TrackOutAsync("L0005", 1030m);

        Assert.Equal(MeasurementResult.Fail, outcome.Result);
        Assert.Equal(["L0003", "L0004"], outcome.HeldLotNumbers);

        var failed = await LoadLotAsync("L0005");
        Assert.Equal(LotStatus.OnHold, failed.Status);
        Assert.Equal(HoldKind.Fail, failed.HoldKind);
        Assert.Equal(20, failed.CurrentStep?.Sequence);

        foreach (var lotNumber in outcome.HeldLotNumbers)
        {
            var held = await LoadLotAsync(lotNumber);
            Assert.Equal(LotStatus.OnHold, held.Status);
            Assert.Equal(HoldKind.Containment, held.HoldKind);
            Assert.Null(held.CurrentEquipmentId);
            Assert.Single(held.Events, e => e.Type == LotEventType.Hold);
        }

        // L0001 also ran on SPT-02, but it is finished.
        Assert.Equal(LotStatus.Completed, (await LoadLotAsync("L0001")).Status);

        var machine = await LoadMachineAsync("SPT-02");
        Assert.True(machine.NeedsCheck);
        Assert.Equal(EquipmentEventType.Blocked, Assert.Single(machine.Events).Type);
    }

    // R7: the failed lot, the contained lots and the machine are one save. When the lot's part is
    // refused, nothing else may be stored either.
    [Fact]
    public async Task R7_TrackOut_FailWithAnOldRowVersion_SavesNothing()
    {
        await MoveL0005ToStep20Async();
        var oldRowVersion = (await LoadLotAsync("L0005")).RowVersion;
        await TrackInAsync("L0005", 20, "SPT-02");

        var exception = await Assert.ThrowsAsync<DomainException>(
            () => TrackOutAsync("L0005", 1030m, Operator, oldRowVersion));

        Assert.Equal("This lot was changed by someone else. Reload and try again.", exception.Message);
        Assert.Equal(LotStatus.InProcess, (await LoadLotAsync("L0005")).Status);
        Assert.Equal(LotStatus.Waiting, (await LoadLotAsync("L0003")).Status);
        Assert.Equal(LotStatus.InProcess, (await LoadLotAsync("L0004")).Status);

        var machine = await LoadMachineAsync("SPT-02");
        Assert.False(machine.NeedsCheck);
        Assert.Empty(machine.Events);
    }

    [Fact]
    public async Task R7_TrackIn_WithAnOldRowVersion_IsRejected()
    {
        var oldRowVersion = (await LoadLotAsync("L0005")).RowVersion;
        await MoveL0005ToStep20Async();

        var exception = await Assert.ThrowsAsync<DomainException>(
            () => TrackInAsync("L0005", 20, "SPT-03", Operator, oldRowVersion));

        Assert.Equal("This lot was changed by someone else. Reload and try again.", exception.Message);
        Assert.Equal(LotStatus.Waiting, (await LoadLotAsync("L0005")).Status);
    }

    [Theory]
    [InlineData("190.00001", "The measurement can have at most 4 decimals.")]
    [InlineData("100000000000000", "The measurement is too large.")]
    public async Task R3_TrackOut_MeasurementThatDoesNotFitTheColumn_IsRejected(string text, string expectedMessage)
    {
        await TrackInAsync("L0005", 10, "SPT-01");
        var measurement = decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

        var exception = await Assert.ThrowsAsync<DomainException>(() => TrackOutAsync("L0005", measurement));

        Assert.Equal(expectedMessage, exception.Message);
        Assert.Equal(LotStatus.InProcess, (await LoadLotAsync("L0005")).Status);
    }

    [Fact]
    public async Task R3_TrackOut_FourDecimals_AreStoredExactly()
    {
        await TrackInAsync("L0005", 10, "SPT-01");

        await TrackOutAsync("L0005", 200.1234m);

        var lot = await LoadLotAsync("L0005");
        Assert.Equal(200.1234m, Assert.Single(lot.Events, e => e.Type == LotEventType.TrackOut).Measurement);
    }

    [Fact]
    public async Task R9_Assistant_CannotCreateOrTrack()
    {
        await using var db = database.CreateContext();
        var service = new LotService(db);

        var create = await Assert.ThrowsAsync<DomainException>(() => service.CreateLotAsync(25, Assistant));
        var trackIn = await Assert.ThrowsAsync<DomainException>(() => TrackInAsync("L0005", 10, "SPT-01", Assistant));
        var trackOut = await Assert.ThrowsAsync<DomainException>(() => TrackOutAsync("L0004", 2600m, Assistant));

        Assert.Equal("The role Assistant is not allowed to create a lot.", create.Message);
        Assert.Equal("The role Assistant is not allowed to track a lot in.", trackIn.Message);
        Assert.Equal("The role Assistant is not allowed to track a lot out.", trackOut.Message);
    }

    [Fact]
    public async Task R9_Equipment_CanOnlyTrackOut()
    {
        await using var db = database.CreateContext();
        await Assert.ThrowsAsync<DomainException>(() => new LotService(db).CreateLotAsync(25, Machine));
        await Assert.ThrowsAsync<DomainException>(() => TrackInAsync("L0005", 10, "SPT-01", Machine));

        await TrackOutAsync("L0004", 2600m, Machine);

        var lot = await LoadLotAsync("L0004");
        var trackOut = lot.Events.OrderBy(e => e.Id).Last(e => e.Type == LotEventType.TrackOut);
        Assert.Equal("SPT-02", trackOut.UserName);
        Assert.Equal(EventSource.Equipment, trackOut.Source);
    }

    [Fact]
    public async Task R9_Engineer_CanTrackInAndOut()
    {
        await TrackInAsync("L0005", 10, "SPT-01", Engineer);
        await TrackOutAsync("L0005", 200m, Engineer);

        Assert.Equal(20, (await LoadLotAsync("L0005")).CurrentStep?.Sequence);
    }

    [Fact]
    public async Task BadgeCounts_AfterAFail_CountHeldLotsAndBlockedMachines()
    {
        await MoveL0005ToStep20Async();
        await TrackInAsync("L0005", 20, "SPT-02");
        await TrackOutAsync("L0005", 1030m);

        await using var db = database.CreateContext();
        var badges = await new LotService(db).GetBadgeCountsAsync();

        Assert.Equal(new BadgeCounts(HeldLots: 3, BlockedMachines: 1), badges);
    }

    private async Task MoveL0005ToStep20Async()
    {
        await TrackInAsync("L0005", 10, "SPT-01");
        await TrackOutAsync("L0005", 200m);
    }

    // Without a rowVersion the two methods below use the current one, like a page that was just
    // loaded.
    private async Task TrackInAsync(
        string lotNumber, int stepSequence, string machineCode, Actor? actor = null, byte[]? rowVersion = null)
    {
        rowVersion ??= (await LoadLotAsync(lotNumber)).RowVersion;
        await using var db = database.CreateContext();
        await new LotService(db).TrackInAsync(lotNumber, stepSequence, machineCode, rowVersion, actor ?? Operator);
    }

    private async Task<TrackOutOutcome> TrackOutAsync(
        string lotNumber, decimal measurement, Actor? actor = null, byte[]? rowVersion = null)
    {
        rowVersion ??= (await LoadLotAsync(lotNumber)).RowVersion;
        await using var db = database.CreateContext();
        return await new LotService(db).TrackOutAsync(lotNumber, measurement, rowVersion, actor ?? Operator);
    }

    private async Task<Lot> LoadLotAsync(string lotNumber)
    {
        await using var db = database.CreateContext();
        return await db.Lots
            .Include(l => l.CurrentStep)
            .Include(l => l.CurrentEquipment)
            .Include(l => l.CurrentRecipeVersion)
            .Include(l => l.Events)
            .SingleAsync(l => l.LotNumber == lotNumber);
    }

    private async Task<Equipment> LoadMachineAsync(string code)
    {
        await using var db = database.CreateContext();
        return await db.Equipment.Include(e => e.Events).SingleAsync(e => e.Code == code);
    }
}
