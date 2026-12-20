using MiniMes.Web.Domain;

namespace MiniMes.Tests;

// R1 to R6. No database: these tests call the entities directly.
public class LotRulesTests
{
    private readonly TestLine _line = new();

    // ---- R1: create ----

    [Fact]
    public void R1_Create_StartsWaitingAtTheLowestStep()
    {
        var lot = Lot.Create("L0006", 25, _line.Route, "op.lim", EventSource.Web, TestLine.Now);

        Assert.Equal("L0006", lot.LotNumber);
        Assert.Equal(25, lot.WaferCount);
        Assert.Equal(7, lot.ProductId);
        Assert.Equal(LotStatus.Waiting, lot.Status);
        Assert.Same(_line.Step10, lot.CurrentStep);
        Assert.Equal(_line.Step10.Id, lot.CurrentStepId);

        var created = Assert.Single(lot.Events);
        Assert.Equal(LotEventType.Created, created.Type);
        Assert.Equal("op.lim", created.UserName);
        Assert.Equal(EventSource.Web, created.Source);
        Assert.Equal(TestLine.Now, created.Timestamp);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(25)]
    public void R1_Create_WaferCountAtTheEdge_IsAccepted(int waferCount)
    {
        var lot = Lot.Create("L0006", waferCount, _line.Route, "op.lim", EventSource.Web, TestLine.Now);

        Assert.Equal(waferCount, lot.WaferCount);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(26)]
    public void R1_Create_WaferCountOutsideTheRange_IsRejected(int waferCount)
    {
        var error = Assert.Throws<DomainException>(
            () => Lot.Create("L0006", waferCount, _line.Route, "op.lim", EventSource.Web, TestLine.Now));

        Assert.Equal("Wafer count must be a whole number from 1 to 25.", error.Message);
    }

    [Theory]
    [InlineData(null, "L0001")]
    [InlineData("L0005", "L0006")]
    [InlineData("L0099", "L0100")]
    public void R1_GetNextLotNumber_IsTheNextNumberWithFourDigits(string? last, string expected)
    {
        Assert.Equal(expected, Lot.GetNextLotNumber(last));
    }

    // ---- R2: track in ----

    [Fact]
    public void R2_TrackIn_RecordsMachineAndActiveRecipeVersion()
    {
        var lot = _line.CreateLotAtStep20("L0006");

        _line.TrackIn(lot, 20, _line.Spt02);

        Assert.Equal(LotStatus.InProcess, lot.Status);
        Assert.Equal(_line.Spt02.Id, lot.CurrentEquipmentId);
        Assert.Equal(22, lot.CurrentRecipeVersionId);

        var trackIn = lot.Events.Last();
        Assert.Equal(LotEventType.TrackIn, trackIn.Type);
        Assert.Equal(_line.Step20.Id, trackIn.RouteStepId);
        Assert.Equal(_line.Spt02.Id, trackIn.EquipmentId);
        Assert.Equal(22, trackIn.RecipeVersionId);
        Assert.Equal("ALN-1000", trackIn.RecipeName);
        Assert.Equal(2, trackIn.RecipeVersion);
    }

    [Fact]
    public void R2_TrackIn_LowerStep_IsRejectedAsRepeat()
    {
        var lot = _line.CreateLotAtStep20("L0006");

        AssertTrackInRejected(lot, 10, _line.Spt01,
            "Rejected: step 10 is already done for L0006. Repeating a step needs an engineer’s rework decision.");
    }

    [Fact]
    public void R2_TrackIn_HigherStep_IsRejectedAsSkip()
    {
        var lot = _line.CreateLotAtStep20("L0006");

        AssertTrackInRejected(lot, 30, _line.Lth01,
            "Rejected: L0006 is at step 20. Skipping to step 30 is not allowed.");
    }

    [Fact]
    public void R2_TrackIn_UnqualifiedMachine_IsRejected()
    {
        var lot = _line.CreateLotAtStep20("L0006");

        AssertTrackInRejected(lot, 20, _line.Lth01, "Rejected: LTH-01 is not qualified for step 20.");
    }

    [Fact]
    public void R2_TrackIn_BlockedMachine_IsRejected()
    {
        var lot = _line.CreateLotAtStep20("L0006");
        _line.Spt02.NeedsCheck = true;

        AssertTrackInRejected(lot, 20, _line.Spt02,
            "Rejected: SPT-02 is blocked until an engineer checks it (Tools & SPC page).");
    }

    [Fact]
    public void R2_TrackIn_LotOnHold_IsRejected()
    {
        var lot = _line.CreateFailedLot("L0006");

        AssertTrackInRejected(lot, 20, _line.Spt03,
            "L0006 is on hold. An engineer must release, rework or scrap it first.");
    }

    [Fact]
    public void R2_TrackIn_LotAlreadyInProcess_IsRejected()
    {
        var lot = _line.CreateLotAtStep20("L0006");
        _line.TrackIn(lot, 20, _line.Spt02);

        AssertTrackInRejected(lot, 20, _line.Spt03,
            "L0006 is already in process on SPT-02. Track it out first.");
    }

    [Fact]
    public void R2_TrackIn_CompletedLot_IsRejected()
    {
        var lot = CreateCompletedLot("L0006");

        AssertTrackInRejected(lot, 30, _line.Lth01, "L0006 is completed, so it cannot be tracked in.");
    }

    [Fact]
    public void R2_TrackIn_ScrappedLot_IsRejected()
    {
        var lot = _line.CreateFailedLot("L0006");
        lot.Scrap("Film is peeling", "eng.tan", EventSource.Web, TestLine.Now);

        AssertTrackInRejected(lot, 20, _line.Spt03, "L0006 is scrapped, so it cannot be tracked in.");
    }

    // ---- R3: track out ----

    // ALN-1000 v2: LSL 985, LCL 992, UCL 1008, USL 1015. A value on a limit is inside it.
    [Theory]
    [InlineData("984.9999", MeasurementResult.Fail)]
    [InlineData("985", MeasurementResult.Warning)]
    [InlineData("991.9999", MeasurementResult.Warning)]
    [InlineData("992", MeasurementResult.Pass)]
    [InlineData("1008", MeasurementResult.Pass)]
    [InlineData("1008.0001", MeasurementResult.Warning)]
    [InlineData("1015", MeasurementResult.Warning)]
    [InlineData("1015.0001", MeasurementResult.Fail)]
    public void R3_Classify_AtTheLimits(string measurement, MeasurementResult expected)
    {
        var version = _line.Step20.Recipe.GetActiveVersion();

        // Text, because C# does not allow decimal values in an attribute such as [InlineData].
        var value = decimal.Parse(measurement, System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal(expected, MeasurementClassifier.Classify(value, version));
    }

    [Fact]
    public void R3_TrackOut_LotNotInProcess_IsRejected()
    {
        var lot = _line.CreateLot("L0006");

        var error = Assert.Throws<DomainException>(() => _line.TrackOut(lot, 200m));

        Assert.Equal("Only a lot that is in process can be tracked out.", error.Message);
        Assert.Single(lot.Events);
    }

    [Fact]
    public void R3_TrackOut_CopiesMeasurementRecipeAndLimitsOntoTheEvent()
    {
        // R3, Q13: only a simulated machine reports its own value, as SPT-02 is in the seed data.
        _line.Spt02.IsSimulated = true;
        var lot = _line.CreateLotAtStep20("L0006");
        _line.TrackIn(lot, 20, _line.Spt02);

        lot.TrackOut(1001.5m, _line.Route, "SPT-02", EventSource.Equipment, TestLine.Now);

        var trackOut = lot.Events.Last();
        Assert.Equal(LotEventType.TrackOut, trackOut.Type);
        Assert.Equal("SPT-02", trackOut.UserName);
        Assert.Equal(EventSource.Equipment, trackOut.Source);
        Assert.Equal(_line.Step20.Id, trackOut.RouteStepId);
        Assert.Equal(_line.Spt02.Id, trackOut.EquipmentId);
        Assert.Equal(1001.5m, trackOut.Measurement);
        Assert.Equal(MeasurementResult.Pass, trackOut.Result);
        Assert.Equal("ALN-1000", trackOut.RecipeName);
        Assert.Equal(2, trackOut.RecipeVersion);
        Assert.Equal(985m, trackOut.LslAtTime);
        Assert.Equal(992m, trackOut.LclAtTime);
        Assert.Equal(1008m, trackOut.UclAtTime);
        Assert.Equal(1015m, trackOut.UslAtTime);
    }

    // 1007 is inside v2's control limits but outside v3's. Pass proves that v2 was used.
    [Fact]
    public void R3_R15_TrackOut_UsesTheVersionTheLotStartedWith_AfterANewOneIsActivated()
    {
        var lot = _line.CreateLotAtStep20("L0006");
        _line.TrackIn(lot, 20, _line.Spt02);
        var recipe = _line.Step20.Recipe;
        var v3 = recipe.AddNewVersion(988m, 994m, 1000m, 1006m, 1012m, "eng.tan", TestLine.Now);
        recipe.DeactivateActiveVersion();
        recipe.Activate(v3);

        var result = _line.TrackOut(lot, 1007m);

        Assert.Equal(MeasurementResult.Pass, result);
        var trackOut = lot.Events.Last();
        Assert.Equal(2, trackOut.RecipeVersion);
        Assert.Equal(1008m, trackOut.UclAtTime);
    }

    // ---- R4: pass and warning ----

    [Fact]
    public void R4_TrackOut_Pass_MovesToTheNextStep()
    {
        var lot = _line.CreateLot("L0006");
        _line.TrackIn(lot, 10, _line.Spt01);

        var result = _line.TrackOut(lot, 201m);

        Assert.Equal(MeasurementResult.Pass, result);
        Assert.Equal(LotStatus.Waiting, lot.Status);
        Assert.Same(_line.Step20, lot.CurrentStep);
        Assert.Equal(_line.Step20.Id, lot.CurrentStepId);
        AssertNotOnAnyMachine(lot);
    }

    [Fact]
    public void R4_TrackOut_Warning_MovesOnWithoutAHold()
    {
        var lot = _line.CreateLotAtStep20("L0006");
        _line.TrackIn(lot, 20, _line.Spt02);

        var result = _line.TrackOut(lot, 1010m);

        Assert.Equal(MeasurementResult.Warning, result);
        Assert.Equal(LotStatus.Waiting, lot.Status);
        Assert.Same(_line.Step30, lot.CurrentStep);
        Assert.DoesNotContain(lot.Events, e => e.Type == LotEventType.Hold);
        Assert.False(_line.Spt02.NeedsCheck);
    }

    [Fact]
    public void R4_TrackOut_LastStep_CompletesTheLot()
    {
        var lot = CreateCompletedLot("L0006");

        Assert.Equal(LotStatus.Completed, lot.Status);
        Assert.Null(lot.CurrentStep);
        Assert.Null(lot.CurrentStepId);
        AssertNotOnAnyMachine(lot);

        var completed = lot.Events.Last();
        Assert.Equal(LotEventType.Completed, completed.Type);
        Assert.Equal("system", completed.UserName);
        Assert.Equal(EventSource.System, completed.Source);
    }

    // ---- R5: fail and containment ----

    [Fact]
    public void R5_TrackOut_Fail_HoldsTheLotAtTheSameStep()
    {
        var lot = _line.CreateFailedLot("L0006");

        Assert.Equal(LotStatus.OnHold, lot.Status);
        Assert.Equal(HoldKind.Fail, lot.HoldKind);
        Assert.Equal("AlN thickness 1030 nm is outside spec 985–1015 nm on SPT-02.", lot.HoldReason);
        Assert.Same(_line.Step20, lot.CurrentStep);
        AssertNotOnAnyMachine(lot);

        var hold = lot.Events.Last();
        Assert.Equal(LotEventType.Hold, hold.Type);
        Assert.Equal("system", hold.UserName);
        Assert.Equal(EventSource.System, hold.Source);
        Assert.Equal("Auto hold: AlN thickness 1030 nm is outside spec 985–1015 nm on SPT-02.", hold.Comment);
    }

    // SQL Server returns decimal(18,4) values with four decimals. Users must not see the zeros.
    [Fact]
    public void R5_TrackOut_Fail_ReasonHasNoTrailingZeros()
    {
        var lot = _line.CreateLotAtStep20("L0006");
        var version = _line.Step20.Recipe.GetActiveVersion();
        version.Lsl = 985.0000m;
        version.Usl = 1015.5000m;
        _line.TrackIn(lot, 20, _line.Spt02);

        _line.TrackOut(lot, 1030.2500m);

        Assert.Equal("AlN thickness 1030.25 nm is outside spec 985–1015.5 nm on SPT-02.", lot.HoldReason);
    }

    [Fact]
    public void R5_TrackOut_Fail_BlocksTheMachine()
    {
        _line.CreateFailedLot("L0006");

        Assert.True(_line.Spt02.NeedsCheck);
        var blocked = Assert.Single(_line.Spt02.Events);
        Assert.Equal(EquipmentEventType.Blocked, blocked.Type);
        Assert.Equal("system", blocked.UserName);
        Assert.Equal(TestLine.Now, blocked.Timestamp);
        Assert.Equal("L0006: AlN thickness 1030 nm is outside spec 985–1015 nm on SPT-02.", blocked.Comment);
    }

    [Fact]
    public void R5_Containment_HoldsAWaitingLotThatRanOnTheMachine()
    {
        var lot = _line.CreateLotAtStep20("L0003");

        var held = lot.HoldForContainment(_line.Spt01, "L0006", TestLine.Now);

        Assert.True(held);
        Assert.Equal(LotStatus.OnHold, lot.Status);
        Assert.Equal(HoldKind.Containment, lot.HoldKind);
        Assert.Equal("Containment: this lot also ran on SPT-01, which just failed L0006. Check it before it continues.", lot.HoldReason);
        Assert.Same(_line.Step20, lot.CurrentStep);

        var hold = lot.Events.Last();
        Assert.Equal(LotEventType.Hold, hold.Type);
        Assert.Equal("system", hold.UserName);
        Assert.Equal(_line.Spt01.Id, hold.EquipmentId);
    }

    [Fact]
    public void R5_Containment_HoldsALotThatIsInProcessOnAnotherMachine()
    {
        var lot = _line.CreateLotAtStep20("L0004");
        _line.TrackIn(lot, 20, _line.Spt02);

        var held = lot.HoldForContainment(_line.Spt01, "L0006", TestLine.Now);

        Assert.True(held);
        Assert.Equal(LotStatus.OnHold, lot.Status);
        AssertNotOnAnyMachine(lot);
    }

    // The lot is on SPT-02 for the first time and has no result from it yet.
    [Fact]
    public void R5_Containment_IgnoresALotWithoutATrackOutOnTheMachine()
    {
        var lot = _line.CreateLotAtStep20("L0004");
        _line.TrackIn(lot, 20, _line.Spt02);

        AssertNotContained(lot, _line.Spt02, LotStatus.InProcess);
    }

    [Fact]
    public void R5_Containment_IgnoresACompletedLot()
    {
        AssertNotContained(CreateCompletedLot("L0001"), _line.Spt02, LotStatus.Completed);
    }

    [Fact]
    public void R5_Containment_IgnoresAScrappedLot()
    {
        var lot = _line.CreateFailedLot("L0001");
        lot.Scrap("Film is peeling", "eng.tan", EventSource.Web, TestLine.Now);

        AssertNotContained(lot, _line.Spt02, LotStatus.Scrapped);
    }

    // The failed lot itself also ran on the machine. Its Fail hold must not become Containment.
    [Fact]
    public void R5_Containment_DoesNotChangeALotThatIsAlreadyOnHold()
    {
        var lot = _line.CreateFailedLot("L0006");

        AssertNotContained(lot, _line.Spt02, LotStatus.OnHold);
        Assert.Equal(HoldKind.Fail, lot.HoldKind);
    }

    // ---- Lots that were loaded without their related data ----
    // Clearing the object but not its Id is what a query without Include() gives.

    [Fact]
    public void R5_Containment_LotLoadedWithoutItsEvents_IsACodingError()
    {
        var lot = _line.CreateLotAtStep20("L0003");
        lot.Events.Clear();

        Assert.Throws<InvalidOperationException>(
            () => lot.HoldForContainment(_line.Spt01, "L0006", TestLine.Now));

        Assert.Equal(LotStatus.Waiting, lot.Status);
    }

    [Fact]
    public void R2_TrackIn_LotLoadedWithoutItsStep_IsACodingError()
    {
        var lot = _line.CreateLotAtStep20("L0006");
        lot.CurrentStep = null;

        Assert.Throws<InvalidOperationException>(() => _line.TrackIn(lot, 20, _line.Spt02));

        Assert.Equal(LotStatus.Waiting, lot.Status);
    }

    [Fact]
    public void R3_TrackOut_LotLoadedWithoutItsRecipeVersion_IsACodingError()
    {
        var lot = _line.CreateLotAtStep20("L0006");
        _line.TrackIn(lot, 20, _line.Spt02);
        var eventsBefore = lot.Events.Count;
        lot.CurrentRecipeVersion = null;

        Assert.Throws<InvalidOperationException>(() => _line.TrackOut(lot, 1000m));

        Assert.Equal(LotStatus.InProcess, lot.Status);
        Assert.Equal(eventsBefore, lot.Events.Count);
    }

    // ---- R6: disposition ----

    [Fact]
    public void R6_Release_AfterFail_MovesToTheNextStep()
    {
        var lot = _line.CreateFailedLot("L0006");

        lot.Release("  Measured again, it is fine  ", _line.Route, "eng.tan", EventSource.Web, TestLine.Now);

        Assert.Equal(LotStatus.Waiting, lot.Status);
        Assert.Same(_line.Step30, lot.CurrentStep);
        AssertNoHold(lot);

        var release = lot.Events.Last();
        Assert.Equal(LotEventType.Release, release.Type);
        Assert.Equal("eng.tan", release.UserName);
        Assert.Equal(_line.Step20.Id, release.RouteStepId);
        Assert.Equal("Measured again, it is fine", release.Comment);
    }

    [Fact]
    public void R6_Release_AfterFailAtTheLastStep_CompletesTheLot()
    {
        var lot = CreateLotInProcessAtStep30("L0006");
        _line.TrackOut(lot, 2.5m);

        lot.Release("Customer accepts it", _line.Route, "eng.tan", EventSource.Web, TestLine.Now);

        Assert.Equal(LotStatus.Completed, lot.Status);
        Assert.Null(lot.CurrentStepId);
        Assert.Equal([LotEventType.Release, LotEventType.Completed], lot.Events.TakeLast(2).Select(e => e.Type));
    }

    [Fact]
    public void R6_Release_AfterContainment_StaysAtTheSameStep()
    {
        var lot = _line.CreateContainedLot("L0003");

        lot.Release("Checked, not affected", _line.Route, "eng.tan", EventSource.Web, TestLine.Now);

        Assert.Equal(LotStatus.Waiting, lot.Status);
        Assert.Same(_line.Step30, lot.CurrentStep);
        AssertNoHold(lot);
    }

    [Fact]
    public void R6_Rework_AfterFail_WaitsAtTheSameStep()
    {
        var lot = _line.CreateFailedLot("L0006");

        lot.Rework("Strip and deposit again", "eng.tan", EventSource.Web, TestLine.Now);

        Assert.Equal(LotStatus.Waiting, lot.Status);
        Assert.Same(_line.Step20, lot.CurrentStep);
        Assert.Equal(1, lot.ReworkCount);
        AssertNoHold(lot);
        Assert.Equal(LotEventType.Rework, lot.Events.Last().Type);
        Assert.Equal("Strip and deposit again", lot.Events.Last().Comment);
    }

    [Fact]
    public void R6_Rework_ASecondTime_IsRejected()
    {
        var lot = _line.CreateFailedLot("L0006");
        lot.Rework("Strip and deposit again", "eng.tan", EventSource.Web, TestLine.Now);
        _line.TrackIn(lot, 20, _line.Spt03);
        _line.TrackOut(lot, 1030m);

        var error = Assert.Throws<DomainException>(
            () => lot.Rework("Try again", "eng.tan", EventSource.Web, TestLine.Now));

        Assert.Equal("L0006 was already reworked once. Release or scrap it.", error.Message);
        Assert.Equal(LotStatus.OnHold, lot.Status);
        Assert.Equal(1, lot.ReworkCount);
    }

    [Fact]
    public void R6_Rework_AfterContainment_IsRejected()
    {
        var lot = _line.CreateContainedLot("L0003");

        var error = Assert.Throws<DomainException>(
            () => lot.Rework("Just in case", "eng.tan", EventSource.Web, TestLine.Now));

        Assert.Equal("L0003 cannot be reworked. Rework is only for a lot with a failed measurement.", error.Message);
        Assert.Equal(HoldKind.Containment, lot.HoldKind);
    }

    [Fact]
    public void R6_Scrap_ClearsTheStep()
    {
        var lot = _line.CreateFailedLot("L0006");

        lot.Scrap("Film is peeling", "eng.tan", EventSource.Web, TestLine.Now);

        Assert.Equal(LotStatus.Scrapped, lot.Status);
        Assert.Null(lot.CurrentStep);
        Assert.Null(lot.CurrentStepId);
        AssertNoHold(lot);

        // The event still says where the lot was when it was scrapped.
        Assert.Equal(LotEventType.Scrap, lot.Events.Last().Type);
        Assert.Equal(_line.Step20.Id, lot.Events.Last().RouteStepId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void R6_AnyDecision_WithoutAReason_IsRejected(string reason)
    {
        const string expected = "Add a reason for the decision. It is saved in the lot history.";
        var lot = _line.CreateFailedLot("L0006");

        Assert.Equal(expected, Assert.Throws<DomainException>(
            () => lot.Release(reason, _line.Route, "eng.tan", EventSource.Web, TestLine.Now)).Message);
        Assert.Equal(expected, Assert.Throws<DomainException>(
            () => lot.Rework(reason, "eng.tan", EventSource.Web, TestLine.Now)).Message);
        Assert.Equal(expected, Assert.Throws<DomainException>(
            () => lot.Scrap(reason, "eng.tan", EventSource.Web, TestLine.Now)).Message);
        Assert.Equal(LotStatus.OnHold, lot.Status);
    }

    [Fact]
    public void R6_AnyDecision_LotNotOnHold_IsRejected()
    {
        const string expected = "L0006 is not on hold, so there is nothing to decide.";
        var lot = _line.CreateLot("L0006");

        Assert.Equal(expected, Assert.Throws<DomainException>(
            () => lot.Release("Reason", _line.Route, "eng.tan", EventSource.Web, TestLine.Now)).Message);
        Assert.Equal(expected, Assert.Throws<DomainException>(
            () => lot.Rework("Reason", "eng.tan", EventSource.Web, TestLine.Now)).Message);
        Assert.Equal(expected, Assert.Throws<DomainException>(
            () => lot.Scrap("Reason", "eng.tan", EventSource.Web, TestLine.Now)).Message);
        Assert.Single(lot.Events);
    }

    [Fact]
    public void R6_DirectDecision_ClosesThePendingRequestAsRejected()
    {
        var lot = _line.CreateFailedLot("L0006");
        var approved = AddRequest(lot, RequestStatus.Approved);
        var pending = AddRequest(lot, RequestStatus.Pending);

        lot.Scrap("Film is peeling", "eng.tan", EventSource.Web, TestLine.Now);

        Assert.Equal(RequestStatus.Rejected, pending.Status);
        Assert.Equal("eng.tan", pending.DecidedBy);
        Assert.Equal(TestLine.Now, pending.DecidedAt);

        // A request that was already answered keeps its answer.
        Assert.Equal(RequestStatus.Approved, approved.Status);
        Assert.Null(approved.DecidedBy);
    }

    // ---- helpers ----

    private Lot CreateLotInProcessAtStep30(string lotNumber)
    {
        var lot = _line.CreateLotAtStep20(lotNumber);
        _line.TrackIn(lot, 20, _line.Spt02);
        _line.TrackOut(lot, 1000m);
        _line.TrackIn(lot, 30, _line.Lth01);
        return lot;
    }

    private Lot CreateCompletedLot(string lotNumber)
    {
        var lot = CreateLotInProcessAtStep30(lotNumber);
        _line.TrackOut(lot, 2.01m);
        return lot;
    }

    private static DispositionRequest AddRequest(Lot lot, RequestStatus status)
    {
        var request = new DispositionRequest
        {
            RequestedAction = DispositionAction.Release,
            Reason = "Looks fine",
            RequestedBy = "ai-assistant",
            Source = EventSource.Mcp,
            Status = status
        };
        lot.DispositionRequests.Add(request);
        return request;
    }

    // A rejected track-in must also leave the lot exactly as it was.
    private void AssertTrackInRejected(Lot lot, int stepSequence, Equipment machine, string expectedMessage)
    {
        var statusBefore = lot.Status;
        var machineBefore = lot.CurrentEquipmentId;
        var eventsBefore = lot.Events.Count;

        var error = Assert.Throws<DomainException>(() => _line.TrackIn(lot, stepSequence, machine));

        Assert.Equal(expectedMessage, error.Message);
        Assert.Equal(statusBefore, lot.Status);
        Assert.Equal(machineBefore, lot.CurrentEquipmentId);
        Assert.Equal(eventsBefore, lot.Events.Count);
    }

    private static void AssertNotContained(Lot lot, Equipment machine, LotStatus expectedStatus)
    {
        var eventsBefore = lot.Events.Count;

        var held = lot.HoldForContainment(machine, "L0009", TestLine.Now);

        Assert.False(held);
        Assert.Equal(expectedStatus, lot.Status);
        Assert.Equal(eventsBefore, lot.Events.Count);
    }

    private static void AssertNotOnAnyMachine(Lot lot)
    {
        Assert.Null(lot.CurrentEquipment);
        Assert.Null(lot.CurrentEquipmentId);
        Assert.Null(lot.CurrentRecipeVersion);
        Assert.Null(lot.CurrentRecipeVersionId);
    }

    private static void AssertNoHold(Lot lot)
    {
        Assert.Equal(HoldKind.None, lot.HoldKind);
        Assert.Null(lot.HoldReason);
    }
}
