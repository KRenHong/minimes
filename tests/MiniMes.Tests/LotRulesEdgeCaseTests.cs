using System.Globalization;
using MiniMes.Web.Domain;

namespace MiniMes.Tests;

// Edge cases of R1 (create), R2 (track in), R3 (track out) and R4 (pass / warning).
// Expected values come from PLAN.md section 5. No database.
public class LotRulesEdgeCaseTests
{
    // Later than TestLine.Now, so a test can see that an event got the time of its own action.
    private static readonly DateTime Later = TestLine.Now.AddMinutes(18);

    private readonly TestLine _line = new();

    // ---- R1: create ----

    [Fact]
    public void R1_Create_NewLotHasNoMachineNoHoldAndNoRework()
    {
        var lot = Lot.Create("L0006", 1, _line.Route, "eng.tan", EventSource.Web, Later);

        Assert.Equal(HoldKind.None, lot.HoldKind);
        Assert.Null(lot.HoldReason);
        Assert.Null(lot.CurrentEquipmentId);
        Assert.Null(lot.CurrentRecipeVersionId);
        Assert.Equal(0, lot.ReworkCount);
        Assert.Equal(Later, lot.CreatedAt);
        Assert.Equal(DateTimeKind.Utc, lot.CreatedAt.Kind);
    }

    [Fact]
    public void R1_Create_EventHasTheFirstStepAndTheCallersUserAndTime()
    {
        var lot = Lot.Create("L0006", 1, _line.Route, "eng.tan", EventSource.Web, Later);

        var created = Assert.Single(lot.Events);
        Assert.Equal(_line.Step10.Id, created.RouteStepId);
        Assert.Equal("eng.tan", created.UserName);
        Assert.Equal(Later, created.Timestamp);
        Assert.Equal(DateTimeKind.Utc, created.Timestamp.Kind);
        Assert.Null(created.EquipmentId);
        Assert.Null(created.Measurement);
        Assert.Null(created.Result);
    }

    [Theory]
    [InlineData("L0009", "L0010")]
    [InlineData("L0999", "L1000")]
    public void R1_GetNextLotNumber_CarriesIntoTheNextDigit(string last, string expected)
    {
        Assert.Equal(expected, Lot.GetNextLotNumber(last));
    }

    // ---- R2: track in ----

    // The status explains the rejection best, so it wins over a wrong step and a bad machine.
    [Theory]
    [InlineData(LotStatus.InProcess, "L0006 is already in process on SPT-02. Track it out first.")]
    [InlineData(LotStatus.OnHold, "L0006 is on hold. An engineer must release, rework or scrap it first.")]
    [InlineData(LotStatus.Completed, "L0006 is completed, so it cannot be tracked in.")]
    [InlineData(LotStatus.Scrapped, "L0006 is scrapped, so it cannot be tracked in.")]
    public void R2_TrackIn_NotWaiting_IsRejectedForEveryStepAndChangesNothing(LotStatus status, string expectedMessage)
    {
        var lot = CreateLotWithStatus(status);
        _line.Spt01.NeedsCheck = true;
        var lotBefore = StateText.Of(lot);
        var machineBefore = StateText.Of(_line.Spt01);

        foreach (var stepSequence in new[] { 10, 20, 30 })
        {
            var error = Assert.Throws<DomainException>(() => _line.TrackIn(lot, stepSequence, _line.Spt01));

            Assert.Equal(expectedMessage, error.Message);
            Assert.Equal(lotBefore, StateText.Of(lot));
            Assert.Equal(machineBefore, StateText.Of(_line.Spt01));
        }
    }

    [Theory]
    [InlineData(HoldKind.Containment)]
    [InlineData(HoldKind.Manual)]
    [InlineData(HoldKind.EquipmentAlarm)]
    public void R2_TrackIn_OnHoldOfAnyKind_IsRejected(HoldKind kind)
    {
        var lot = CreateLotHeldAtStep20(kind);
        var before = StateText.Of(lot);

        var error = Assert.Throws<DomainException>(() => _line.TrackIn(lot, 20, _line.Spt03));

        Assert.Equal("L0006 is on hold. An engineer must release, rework or scrap it first.", error.Message);
        Assert.Equal(before, StateText.Of(lot));
    }

    [Fact]
    public void R2_TrackIn_RepeatAndSkip_ChangeNothing()
    {
        var lot = _line.CreateLotAtStep20("L0006");
        var lotBefore = StateText.Of(lot);

        Assert.Throws<DomainException>(() => _line.TrackIn(lot, 10, _line.Spt01));
        Assert.Throws<DomainException>(() => _line.TrackIn(lot, 30, _line.Lth01));

        Assert.Equal(lotBefore, StateText.Of(lot));
    }

    [Fact]
    public void R2_TrackIn_UnqualifiedAndBlockedMachines_ChangeNothing()
    {
        var lot = _line.CreateLotAtStep20("L0006");
        _line.Spt02.NeedsCheck = true;
        var lotBefore = StateText.Of(lot);
        var lth01Before = StateText.Of(_line.Lth01);
        var spt02Before = StateText.Of(_line.Spt02);

        Assert.Throws<DomainException>(() => _line.TrackIn(lot, 20, _line.Lth01));
        Assert.Throws<DomainException>(() => _line.TrackIn(lot, 20, _line.Spt02));

        Assert.Equal(lotBefore, StateText.Of(lot));
        Assert.Equal(lth01Before, StateText.Of(_line.Lth01));
        Assert.Equal(spt02Before, StateText.Of(_line.Spt02));
    }

    [Fact]
    public void R2_TrackIn_WrongStepOnABlockedUnqualifiedMachine_ReportsTheStep()
    {
        var lot = _line.CreateLotAtStep20("L0006");
        _line.Spt01.NeedsCheck = true;

        var error = Assert.Throws<DomainException>(() => _line.TrackIn(lot, 30, _line.Spt01));

        Assert.Equal("Rejected: L0006 is at step 20. Skipping to step 30 is not allowed.", error.Message);
    }

    [Fact]
    public void R2_TrackIn_BlockedUnqualifiedMachine_ReportsTheQualification()
    {
        var lot = _line.CreateLotAtStep20("L0006");
        _line.Lth01.NeedsCheck = true;

        var error = Assert.Throws<DomainException>(() => _line.TrackIn(lot, 20, _line.Lth01));

        Assert.Equal("Rejected: LTH-01 is not qualified for step 20.", error.Message);
    }

    // One blocked machine must not stop the step: another qualified machine can run it.
    [Fact]
    public void R2_TrackIn_OtherQualifiedMachine_IsAcceptedWhileOneIsBlocked()
    {
        var lot = _line.CreateLotAtStep20("L0006");
        _line.Spt02.NeedsCheck = true;

        _line.TrackIn(lot, 20, _line.Spt03);

        Assert.Equal(LotStatus.InProcess, lot.Status);
        Assert.Equal(_line.Spt03.Id, lot.CurrentEquipmentId);
    }

    [Fact]
    public void R2_TrackIn_StaysAtTheStepAndAddsOneEventWithoutAResult()
    {
        var lot = _line.CreateLotAtStep20("L0006");
        var eventsBefore = lot.Events.Count;

        lot.TrackIn(20, _line.Spt02, "eng.tan", EventSource.Web, Later);

        Assert.Equal(_line.Step20.Id, lot.CurrentStepId);
        Assert.Equal(eventsBefore + 1, lot.Events.Count);
        var trackIn = lot.Events.Last();
        Assert.Equal("eng.tan", trackIn.UserName);
        Assert.Equal(EventSource.Web, trackIn.Source);
        Assert.Equal(Later, trackIn.Timestamp);
        Assert.Equal(DateTimeKind.Utc, trackIn.Timestamp.Kind);
        Assert.Null(trackIn.Measurement);
        Assert.Null(trackIn.Result);
    }

    // ---- R3: track out ----

    [Theory]
    [InlineData(LotStatus.Waiting)]
    [InlineData(LotStatus.OnHold)]
    [InlineData(LotStatus.Completed)]
    [InlineData(LotStatus.Scrapped)]
    public void R3_TrackOut_NotInProcess_IsRejectedAndChangesNothing(LotStatus status)
    {
        var lot = CreateLotWithStatus(status);
        var lotBefore = StateText.Of(lot);
        var machineBefore = StateText.Of(_line.Spt02);

        // 1030 would fail the lot and block the machine if it were accepted.
        var error = Assert.Throws<DomainException>(() => _line.TrackOut(lot, 1030m));

        Assert.Equal("Only a lot that is in process can be tracked out.", error.Message);
        Assert.Equal(lotBefore, StateText.Of(lot));
        Assert.Equal(machineBefore, StateText.Of(_line.Spt02));
    }

    // ALN-1000 v2: LSL 985, LCL 992, UCL 1008, USL 1015. Here the whole track-out runs, not only
    // the classification: only a Fail may hold the lot and block the machine.
    [Theory]
    [InlineData("984.9999", MeasurementResult.Fail)]
    [InlineData("985", MeasurementResult.Warning)]
    [InlineData("991.9999", MeasurementResult.Warning)]
    [InlineData("992", MeasurementResult.Pass)]
    [InlineData("1008", MeasurementResult.Pass)]
    [InlineData("1008.0001", MeasurementResult.Warning)]
    [InlineData("1015", MeasurementResult.Warning)]
    [InlineData("1015.0001", MeasurementResult.Fail)]
    public void R3_TrackOut_AtTheLimits_OnlyAFailHolds(string measurement, MeasurementResult expected)
    {
        var lot = _line.CreateLotAtStep20("L0006");
        _line.TrackIn(lot, 20, _line.Spt02);
        var value = decimal.Parse(measurement, CultureInfo.InvariantCulture);

        var result = _line.TrackOut(lot, value);

        var isFail = expected == MeasurementResult.Fail;
        Assert.Equal(expected, result);
        Assert.Equal(isFail ? LotStatus.OnHold : LotStatus.Waiting, lot.Status);
        Assert.Equal(isFail ? _line.Step20.Id : _line.Step30.Id, lot.CurrentStepId);
        Assert.Equal(isFail, _line.Spt02.NeedsCheck);

        var trackOut = Assert.Single(lot.Events, e => e.Type == LotEventType.TrackOut && e.RouteStepId == _line.Step20.Id);
        Assert.Equal(value, trackOut.Measurement);
        Assert.Equal(expected, trackOut.Result);
    }

    // PROBE-STD has UCL = USL = 100 (PLAN.md section 6), so there is no Warning band at the top.
    [Theory]
    [InlineData("89.9999", MeasurementResult.Fail)]
    [InlineData("90", MeasurementResult.Warning)]
    [InlineData("93", MeasurementResult.Pass)]
    [InlineData("100", MeasurementResult.Pass)]
    [InlineData("100.0001", MeasurementResult.Fail)]
    public void R3_Classify_WhenUclEqualsUsl(string measurement, MeasurementResult expected)
    {
        var probe = _line.Step20.Recipe.AddNewVersion(90m, 93m, 97m, 100m, 100m, "eng.tan", TestLine.Now);

        Assert.Equal(expected, MeasurementClassifier.Classify(decimal.Parse(measurement, CultureInfo.InvariantCulture), probe));
    }

    [Theory]
    [InlineData(1010, MeasurementResult.Warning)]
    [InlineData(1030, MeasurementResult.Fail)]
    public void R3_TrackOut_WarningAndFailEvents_AlsoCarryRecipeLimitsUserAndTime(int measurement, MeasurementResult expected)
    {
        // R3, Q13: only a simulated machine reports its own value, as SPT-02 is in the seed data.
        _line.Spt02.IsSimulated = true;
        var lot = _line.CreateLotAtStep20("L0006");
        _line.TrackIn(lot, 20, _line.Spt02);

        lot.TrackOut(measurement, _line.Route, "SPT-02", EventSource.Equipment, Later);

        var trackOut = lot.Events.Last(e => e.Type == LotEventType.TrackOut);
        Assert.Equal(expected, trackOut.Result);
        Assert.Equal("SPT-02", trackOut.UserName);
        Assert.Equal(EventSource.Equipment, trackOut.Source);
        Assert.Equal(Later, trackOut.Timestamp);
        Assert.Equal(DateTimeKind.Utc, trackOut.Timestamp.Kind);
        Assert.Equal(22, trackOut.RecipeVersionId);
        Assert.Equal("ALN-1000", trackOut.RecipeName);
        Assert.Equal(2, trackOut.RecipeVersion);
        Assert.Equal(985m, trackOut.LslAtTime);
        Assert.Equal(992m, trackOut.LclAtTime);
        Assert.Equal(1008m, trackOut.UclAtTime);
        Assert.Equal(1015m, trackOut.UslAtTime);
    }

    // 1013 is a Warning in v2 but a Fail in v3. The running lot keeps v2, the next lot gets v3.
    [Fact]
    public void R3_R15_V3ActivatedWhileV2IsInProcess_OnlyTheNextLotUsesV3()
    {
        var running = _line.CreateLotAtStep20("L0006");
        _line.TrackIn(running, 20, _line.Spt02);
        ActivateV3();
        var next = _line.CreateLotAtStep20("L0007");
        _line.TrackIn(next, 20, _line.Spt03);

        var runningResult = _line.TrackOut(running, 1013m);
        var nextResult = _line.TrackOut(next, 1013m);

        Assert.Equal(MeasurementResult.Warning, runningResult);
        Assert.Equal(LotStatus.Waiting, running.Status);
        var runningEvent = running.Events.Last(e => e.Type == LotEventType.TrackOut);
        Assert.Equal(2, runningEvent.RecipeVersion);
        Assert.Equal(985m, runningEvent.LslAtTime);
        Assert.Equal(1015m, runningEvent.UslAtTime);

        Assert.Equal(MeasurementResult.Fail, nextResult);
        Assert.Equal(LotStatus.OnHold, next.Status);
        Assert.Equal(3, next.Events.Last(e => e.Type == LotEventType.TrackIn).RecipeVersion);
        var nextEvent = next.Events.Last(e => e.Type == LotEventType.TrackOut);
        Assert.Equal(3, nextEvent.RecipeVersion);
        Assert.Equal(988m, nextEvent.LslAtTime);
        Assert.Equal(1012m, nextEvent.UslAtTime);
    }

    // The rework is a new track-in, so it takes the version that is active by then. The first
    // run's events still show v2.
    [Fact]
    public void R2_R15_TrackInAfterRework_UsesTheVersionThatIsActiveThen()
    {
        var lot = _line.CreateFailedLot("L0006");
        ActivateV3();
        lot.Rework("Strip and deposit again", "eng.tan", EventSource.Web, TestLine.Now);

        _line.TrackIn(lot, 20, _line.Spt03);

        var step20TrackIns = lot.Events.Where(e => e.Type == LotEventType.TrackIn && e.RouteStepId == _line.Step20.Id);
        Assert.Equal([2, 3], step20TrackIns.Select(e => e.RecipeVersion));
    }

    // ---- R4: pass and warning ----

    // TE-PATTERN v1: LSL 1.90, LCL 1.94, UCL 2.06, USL 2.10.
    [Theory]
    [InlineData("2.00", MeasurementResult.Pass)]
    [InlineData("2.10", MeasurementResult.Warning)]
    public void R4_PassOrWarningAtTheLastStep_CompletesTheLot(string measurement, MeasurementResult expected)
    {
        var lot = CreateLotInProcessAtStep30();

        var result = lot.TrackOut(
            decimal.Parse(measurement, CultureInfo.InvariantCulture), _line.Route, "op.lim", EventSource.Web, Later);

        Assert.Equal(expected, result);
        Assert.Equal(LotStatus.Completed, lot.Status);
        Assert.Equal(HoldKind.None, lot.HoldKind);
        Assert.Null(lot.CurrentStepId);
        Assert.Null(lot.CurrentEquipmentId);
        Assert.Null(lot.CurrentRecipeVersionId);
        Assert.False(_line.Lth01.NeedsCheck);

        Assert.Equal([LotEventType.TrackOut, LotEventType.Completed], lot.Events.TakeLast(2).Select(e => e.Type));
        Assert.Equal("system", lot.Events.Last().UserName);
        Assert.Equal(EventSource.System, lot.Events.Last().Source);
        Assert.Equal(Later, lot.Events.Last().Timestamp);
    }

    [Fact]
    public void R4_R5_FailAtTheLastStep_HoldsInsteadOfCompleting()
    {
        var lot = CreateLotInProcessAtStep30();

        var result = _line.TrackOut(lot, 2.1001m);

        Assert.Equal(MeasurementResult.Fail, result);
        Assert.Equal(LotStatus.OnHold, lot.Status);
        Assert.Equal(_line.Step30.Id, lot.CurrentStepId);
        Assert.True(_line.Lth01.NeedsCheck);
        Assert.DoesNotContain(lot.Events, e => e.Type == LotEventType.Completed);
    }

    [Fact]
    public void R4_TrackOut_BeforeTheLastStep_AddsNoCompletedEvent()
    {
        var lot = _line.CreateLotAtStep20("L0006");

        Assert.Equal([LotEventType.Created, LotEventType.TrackIn, LotEventType.TrackOut], lot.Events.Select(e => e.Type));
    }

    // ---- helpers ----

    private void ActivateV3()
    {
        var recipe = _line.Step20.Recipe;
        var v3 = recipe.AddNewVersion(988m, 994m, 1000m, 1006m, 1012m, "eng.tan", TestLine.Now);
        recipe.DeactivateActiveVersion();
        recipe.Activate(v3);
    }

    private Lot CreateLotInProcessAtStep30()
    {
        var lot = _line.CreateLotAtStep20("L0006");
        _line.TrackIn(lot, 20, _line.Spt02);
        _line.TrackOut(lot, 1000m);
        _line.TrackIn(lot, 30, _line.Lth01);
        return lot;
    }

    // Manual and alarm holds get their own methods in later tasks, so the state is set directly.
    private Lot CreateLotHeldAtStep20(HoldKind kind)
    {
        var lot = _line.CreateLotAtStep20("L0006");
        lot.Status = LotStatus.OnHold;
        lot.HoldKind = kind;
        lot.HoldReason = "Held for a test";
        return lot;
    }

    private Lot CreateLotWithStatus(LotStatus status)
    {
        if (status == LotStatus.Completed)
        {
            var completed = CreateLotInProcessAtStep30();
            _line.TrackOut(completed, 2.00m);
            return completed;
        }

        if (status == LotStatus.OnHold || status == LotStatus.Scrapped)
        {
            var failed = _line.CreateFailedLot("L0006");
            if (status == LotStatus.Scrapped)
            {
                failed.Scrap("Film is peeling", "eng.tan", EventSource.Web, TestLine.Now);
            }

            return failed;
        }

        var lot = _line.CreateLotAtStep20("L0006");
        if (status == LotStatus.InProcess)
        {
            _line.TrackIn(lot, 20, _line.Spt02);
        }

        return lot;
    }
}
