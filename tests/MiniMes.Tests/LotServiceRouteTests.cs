using System.Globalization;
using Microsoft.EntityFrameworkCore;
using MiniMes.Web.Domain;
using MiniMes.Web.Services;

namespace MiniMes.Tests;

// R1 to R4 through LotService and a real database: what is stored after each step of the route.
[Collection(DatabaseCollection.Name)]
public class LotServiceRouteTests(MesTestDatabase database) : IAsyncLifetime
{
    private readonly LotServiceCalls _calls = new(database);

    public Task InitializeAsync()
    {
        return database.ResetAsync();
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    // R1: wafer count 1 and 25 are the limits; the number goes up by one each time.
    [Fact]
    public async Task R1_CreateLot_Twice_GivesTheNextTwoNumbers()
    {
        var before = DateTime.UtcNow;

        var first = await _calls.CreateLotAsync(1);
        var second = await _calls.CreateLotAsync(25);

        Assert.Equal("L0006", first);
        Assert.Equal("L0007", second);

        var lot = await _calls.LoadLotAsync("L0007");
        Assert.Equal(25, lot.WaferCount);
        Assert.Equal(LotStatus.Waiting, lot.Status);
        Assert.Equal(HoldKind.None, lot.HoldKind);

        var created = Assert.Single(lot.Events);
        Assert.Equal(LotEventType.Created, created.Type);
        Assert.Equal("op.lim", created.UserName);
        Assert.Equal(lot.CurrentStepId, created.RouteStepId);

        // Stored as UTC, not as local time.
        Assert.InRange(created.Timestamp, before.AddSeconds(-1), DateTime.UtcNow.AddSeconds(1));
    }

    // R1: 0 and 26 are refused, and nothing is stored.
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(26)]
    public async Task R1_CreateLot_WaferCountOutside1To25_SavesNothing(int waferCount)
    {
        var before = await _calls.ReadEverythingAsync();

        await Assert.ThrowsAsync<DomainException>(() => _calls.CreateLotAsync(waferCount));

        Assert.Equal(before, await _calls.ReadEverythingAsync());
    }

    // R1: two people press "Create lot" together, so both read L0005 as the last number.
    [Fact]
    public async Task R1_CreateLot_TwoAtTheSameMoment_NeverShareANumber()
    {
        var probe = new SaveProbe(beforeSave: () => _calls.CreateLotAsync(11));
        await using var db = _calls.CreateContext(probe);

        await Assert.ThrowsAsync<DomainException>(
            () => new LotService(db, new RecordingGateway()).CreateLotAsync(22, LotServiceCalls.Operator));

        var lot = await _calls.LoadLotAsync("L0006");
        Assert.Equal(11, lot.WaferCount);
        Assert.Single(lot.Events);
        await using var check = database.CreateContext();
        Assert.Equal(6, await check.Lots.CountAsync());
    }

    // R2: ALN-1000 has v1 (inactive) and v2 (active). The lot and its event keep the Id of v2.
    [Fact]
    public async Task R2_TrackIn_StoresTheIdOfTheActiveVersionOnTheLotAndTheEvent()
    {
        var active = await LoadAlnVersionAsync(2);
        await _calls.RunStepAsync("L0005", 10, "SPT-01", 200m);

        await _calls.TrackInAsync("L0005", 20, "SPT-03");

        var lot = await _calls.LoadLotAsync("L0005");
        Assert.Equal(active.Id, lot.CurrentRecipeVersionId);

        var trackIn = lot.Events.Last();
        Assert.Equal(LotEventType.TrackIn, trackIn.Type);
        Assert.Equal(active.Id, trackIn.RecipeVersionId);
        Assert.Equal("ALN-1000", trackIn.RecipeName);
        Assert.Equal(2, trackIn.RecipeVersion);
        Assert.Equal(lot.CurrentEquipmentId, trackIn.EquipmentId);
        Assert.Equal(lot.CurrentStepId, trackIn.RouteStepId);
        Assert.Equal("op.lim", trackIn.UserName);
        Assert.Equal(EventSource.Web, trackIn.Source);
    }

    // R2: every reason to refuse a track-in, with the data loaded from the database.
    [Theory]
    [InlineData("L0003", 20, "SPT-03", "Rejected: step 20 is already done for L0003. Repeating a step needs an engineer’s rework decision.")]
    [InlineData("L0003", 40, "TRM-01", "Rejected: L0003 is at step 30. Skipping to step 40 is not allowed.")]
    [InlineData("L0005", 10, "LTH-01", "Rejected: LTH-01 is not qualified for step 10.")]
    [InlineData("L0004", 40, "TRM-01", "L0004 is already in process on TRM-01. Track it out first.")]
    [InlineData("L0001", 10, "SPT-01", "L0001 is completed, so it cannot be tracked in.")]
    public async Task R2_TrackIn_Refused_GivesTheReasonAndSavesNothing(
        string lotNumber, int stepSequence, string machineCode, string expectedMessage)
    {
        var before = await _calls.ReadEverythingAsync();

        var exception = await Assert.ThrowsAsync<DomainException>(
            () => _calls.TrackInAsync(lotNumber, stepSequence, machineCode));

        Assert.Equal(expectedMessage, exception.Message);
        Assert.Equal(before, await _calls.ReadEverythingAsync());
    }

    // R2: after a Fail on SPT-03 the machine is blocked and the lot is on hold.
    [Fact]
    public async Task R2_TrackIn_BlockedMachineOrHeldLot_IsRefused()
    {
        await _calls.RunStepAsync("L0005", 10, "SPT-01", 200m);
        await _calls.RunStepAsync("L0005", 20, "SPT-03", 1030m);
        var waiting = await _calls.CreateLotAsync(25);
        await _calls.RunStepAsync(waiting, 10, "SPT-01", 200m);
        var before = await _calls.ReadEverythingAsync();

        var blocked = await Assert.ThrowsAsync<DomainException>(() => _calls.TrackInAsync(waiting, 20, "SPT-03"));
        var held = await Assert.ThrowsAsync<DomainException>(() => _calls.TrackInAsync("L0005", 20, "SPT-02"));

        Assert.Equal("Rejected: SPT-03 is blocked until an engineer checks it (Tools & SPC page).", blocked.Message);
        Assert.Equal("L0005 is on hold. An engineer must release, rework or scrap it first.", held.Message);
        Assert.Equal(before, await _calls.ReadEverythingAsync());
    }

    // R3: the lot started with v2, where 1013 is a Warning. In v3, activated during the run, it
    // would be a Fail.
    [Fact]
    public async Task R3_TrackOut_AfterAnotherVersionWasActivated_UsesTheVersionTheLotStartedWith()
    {
        await _calls.RunStepAsync("L0005", 10, "SPT-01", 200m);
        await _calls.TrackInAsync("L0005", 20, "SPT-03");
        var v2 = await LoadAlnVersionAsync(2);
        await ActivateAlnV3Async();

        var outcome = await _calls.TrackOutAsync("L0005", 1013m);

        Assert.Equal(MeasurementResult.Warning, outcome.Result);
        var trackOut = (await _calls.LoadLotAsync("L0005")).Events.Last();
        Assert.Equal(LotEventType.TrackOut, trackOut.Type);
        Assert.Equal(1013m, trackOut.Measurement);
        Assert.Equal(MeasurementResult.Warning, trackOut.Result);
        Assert.Equal(v2.Id, trackOut.RecipeVersionId);
        Assert.Equal("ALN-1000", trackOut.RecipeName);
        Assert.Equal(2, trackOut.RecipeVersion);
        Assert.Equal(985m, trackOut.LslAtTime);
        Assert.Equal(992m, trackOut.LclAtTime);
        Assert.Equal(1008m, trackOut.UclAtTime);
        Assert.Equal(1015m, trackOut.UslAtTime);
    }

    // R2 and R3: a lot that starts after the activation gets v3, so 1013 is now a Fail.
    [Fact]
    public async Task R2_TrackIn_AfterAnotherVersionWasActivated_UsesTheNewVersion()
    {
        await _calls.RunStepAsync("L0005", 10, "SPT-01", 200m);
        await ActivateAlnV3Async();

        await _calls.TrackInAsync("L0005", 20, "SPT-03");
        var outcome = await _calls.TrackOutAsync("L0005", 1013m);

        Assert.Equal(MeasurementResult.Fail, outcome.Result);
        var trackOut = (await _calls.LoadLotAsync("L0005")).Events.Single(
            e => e.Type == LotEventType.TrackOut && e.RecipeName == "ALN-1000");
        Assert.Equal(3, trackOut.RecipeVersion);
        Assert.Equal(1012m, trackOut.UslAtTime);
    }

    // R3: each limit itself still belongs to the better result. Limits of ALN-1000 v2.
    [Theory]
    [InlineData("984.9999", MeasurementResult.Fail)]
    [InlineData("985", MeasurementResult.Warning)]
    [InlineData("991.9999", MeasurementResult.Warning)]
    [InlineData("992", MeasurementResult.Pass)]
    [InlineData("1008", MeasurementResult.Pass)]
    [InlineData("1008.0001", MeasurementResult.Warning)]
    [InlineData("1015", MeasurementResult.Warning)]
    [InlineData("1015.0001", MeasurementResult.Fail)]
    public async Task R3_TrackOut_OnAndJustOutsideEachLimit_StoresTheRightResult(string text, MeasurementResult expected)
    {
        await _calls.RunStepAsync("L0005", 10, "SPT-01", 200m);
        var measurement = decimal.Parse(text, CultureInfo.InvariantCulture);

        await _calls.RunStepAsync("L0005", 20, "SPT-03", measurement);

        var trackOut = (await _calls.LoadLotAsync("L0005")).Events.Last(e => e.Type == LotEventType.TrackOut);
        Assert.Equal(measurement, trackOut.Measurement);
        Assert.Equal(expected, trackOut.Result);
    }

    // R3: only a lot that is in process can be tracked out.
    [Theory]
    [InlineData("L0001")]
    [InlineData("L0003")]
    public async Task R3_TrackOut_LotThatIsNotInProcess_SavesNothing(string lotNumber)
    {
        var before = await _calls.ReadEverythingAsync();

        var exception = await Assert.ThrowsAsync<DomainException>(() => _calls.TrackOutAsync(lotNumber, 200m));

        Assert.Equal("Only a lot that is in process can be tracked out.", exception.Message);
        Assert.Equal(before, await _calls.ReadEverythingAsync());
    }

    [Fact]
    public async Task R3_TrackOut_UnknownLot_GivesAClearMessage()
    {
        await using var db = database.CreateContext();

        var exception = await Assert.ThrowsAsync<DomainException>(
            () => new LotService(db, new RecordingGateway()).TrackOutAsync("L9999", 200m, [], LotServiceCalls.Operator));

        Assert.Equal("There is no lot L9999.", exception.Message);
    }

    // R4: L0004 runs step 40 and has only step 50 left after it.
    [Fact]
    public async Task R4_TrackOut_LastStep_CompletesTheLot()
    {
        await _calls.TrackOutAsync("L0004", 2600m);
        Assert.Equal(50, (await _calls.LoadLotAsync("L0004")).CurrentStep?.Sequence);

        await _calls.RunStepAsync("L0004", 50, "PRB-01", 97m);

        var lot = await _calls.LoadLotAsync("L0004");
        Assert.Equal(LotStatus.Completed, lot.Status);
        Assert.Null(lot.CurrentStepId);
        Assert.Null(lot.CurrentEquipmentId);
        Assert.Null(lot.CurrentRecipeVersionId);

        Assert.Equal(LotEventType.TrackOut, lot.Events[^2].Type);
        Assert.Equal(LotEventType.Completed, lot.Events[^1].Type);
        Assert.Equal("system", lot.Events[^1].UserName);
        Assert.Equal(EventSource.System, lot.Events[^1].Source);
    }

    // R4: a Warning moves the lot on, holds nothing and does not block the machine.
    [Fact]
    public async Task R4_TrackOut_Warning_AdvancesWithoutAnyHold()
    {
        await _calls.RunStepAsync("L0005", 10, "SPT-01", 200m);
        await _calls.TrackInAsync("L0005", 20, "SPT-02");

        var outcome = await _calls.TrackOutAsync("L0005", 1010m);

        Assert.Equal(MeasurementResult.Warning, outcome.Result);
        Assert.Empty(outcome.HeldLotNumbers);
        var lot = await _calls.LoadLotAsync("L0005");
        Assert.Equal(LotStatus.Waiting, lot.Status);
        Assert.Equal(30, lot.CurrentStep?.Sequence);
        Assert.Equal(LotStatus.Waiting, (await _calls.LoadLotAsync("L0003")).Status);
        Assert.False((await _calls.LoadMachineAsync("SPT-02")).NeedsCheck);
    }

    private async Task<RecipeVersion> LoadAlnVersionAsync(int version)
    {
        await using var db = database.CreateContext();
        return await db.RecipeVersions.SingleAsync(v => v.Recipe.Name == "ALN-1000" && v.Version == version);
    }

    // MasterDataService comes in Task 05, so the test changes the rows itself. Two saves, because
    // the filtered unique index allows only one active version at any moment (R15).
    private async Task ActivateAlnV3Async()
    {
        await using var db = database.CreateContext();
        var v2 = await db.RecipeVersions.SingleAsync(v => v.Recipe.Name == "ALN-1000" && v.IsActive);
        v2.IsActive = false;
        await db.SaveChangesAsync();

        db.RecipeVersions.Add(new RecipeVersion
        {
            RecipeId = v2.RecipeId,
            Version = 3,
            IsActive = true,
            Parameters = v2.Parameters,
            MeasurementName = v2.MeasurementName,
            Unit = v2.Unit,
            Lsl = 988m,
            Lcl = 994m,
            Target = 1000m,
            Ucl = 1006m,
            Usl = 1012m,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = "eng.tan"
        });
        await db.SaveChangesAsync();
    }
}
