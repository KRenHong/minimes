using MiniMes.Web.Domain;

namespace MiniMes.Tests;

// Edge cases of R5 (fail and containment) and R6 (release, rework, scrap).
// Expected values come from PLAN.md section 5. No database.
public class LotHoldEdgeCaseTests
{
    // Later than TestLine.Now, so a test can see that an event got the time of its own action.
    private static readonly DateTime Later = TestLine.Now.AddMinutes(18);

    private readonly TestLine _line = new();

    // ---- R5: fail ----

    [Fact]
    public void R5_Fail_RecordsTrackOutThenHold_WithStepMachineAndTime()
    {
        // R3, Q13: only a simulated machine reports its own value, as SPT-02 is in the seed data.
        _line.Spt02.IsSimulated = true;
        var lot = _line.CreateLotAtStep20("L0006");
        _line.TrackIn(lot, 20, _line.Spt02);

        lot.TrackOut(1030m, _line.Route, "SPT-02", EventSource.Equipment, Later);

        Assert.Equal([LotEventType.TrackOut, LotEventType.Hold], lot.Events.TakeLast(2).Select(e => e.Type));

        // The machine reported the value, but the MES itself decided to hold the lot.
        var hold = lot.Events.Last();
        Assert.Equal("system", hold.UserName);
        Assert.Equal(EventSource.System, hold.Source);
        Assert.Equal(Later, hold.Timestamp);
        Assert.Equal(DateTimeKind.Utc, hold.Timestamp.Kind);
        Assert.Equal(_line.Step20.Id, hold.RouteStepId);
        Assert.Equal(_line.Spt02.Id, hold.EquipmentId);
    }

    [Fact]
    public void R5_Fail_BlocksOnlyTheMachineThatFailed()
    {
        _line.CreateFailedLot("L0006");

        Assert.True(_line.Spt02.NeedsCheck);
        Assert.False(_line.Spt01.NeedsCheck);
        Assert.False(_line.Spt03.NeedsCheck);
        Assert.Empty(_line.Spt01.Events);
        Assert.Empty(_line.Spt03.Events);
    }

    // ---- R5: containment ----

    // Like L0003 and L0004 in the demo: both passed step 20 on SPT-02 and are now at step 30.
    [Theory]
    [InlineData(LotStatus.Waiting)]
    [InlineData(LotStatus.InProcess)]
    public void R5_Containment_ActiveLot_IsHeldAtItsOwnStepWithAFullEvent(LotStatus status)
    {
        var lot = CreateLotThatRanOn(_line.Spt02, status);

        var held = lot.HoldForContainment(_line.Spt02, "L0006", Later);

        Assert.True(held);
        Assert.Equal(LotStatus.OnHold, lot.Status);
        Assert.Equal(HoldKind.Containment, lot.HoldKind);
        Assert.Equal(_line.Step30.Id, lot.CurrentStepId);
        Assert.Null(lot.CurrentEquipmentId);
        Assert.Null(lot.CurrentRecipeVersionId);

        var hold = lot.Events.Last();
        Assert.Equal(LotEventType.Hold, hold.Type);
        Assert.Equal("system", hold.UserName);
        Assert.Equal(EventSource.System, hold.Source);
        Assert.Equal(Later, hold.Timestamp);
        Assert.Equal(_line.Step30.Id, hold.RouteStepId);
        Assert.Equal("Containment: this lot also ran on SPT-02, which just failed L0006. Check it before it continues.", hold.Comment);
    }

    [Theory]
    [InlineData(LotStatus.Completed)]
    [InlineData(LotStatus.Scrapped)]
    public void R5_Containment_FinishedLot_IsNotChangedAtAll(LotStatus status)
    {
        AssertContainmentChangesNothing(CreateLotThatRanOn(_line.Spt02, status), _line.Spt02);
    }

    [Theory]
    [InlineData(HoldKind.Fail)]
    [InlineData(HoldKind.Containment)]
    [InlineData(HoldKind.Manual)]
    [InlineData(HoldKind.EquipmentAlarm)]
    public void R5_Containment_LotAlreadyOnHold_KeepsItsFirstHold(HoldKind kind)
    {
        var lot = CreateLotThatRanOn(_line.Spt02, LotStatus.Waiting);
        PutOnHold(lot, kind);

        AssertContainmentChangesNothing(lot, _line.Spt02);
    }

    // Same step, other machine: SPT-03 did not cause the problem.
    [Theory]
    [InlineData(LotStatus.Waiting)]
    [InlineData(LotStatus.InProcess)]
    public void R5_Containment_LotThatRanOnAnotherMachine_IsNotChanged(LotStatus status)
    {
        AssertContainmentChangesNothing(CreateLotThatRanOn(_line.Spt03, status), _line.Spt02);
    }

    // The run on SPT-02 was stopped by an alarm, so the lot has a TrackIn there but no TrackOut.
    [Fact]
    public void R5_Containment_WaitingLotThatOnlyTrackedInOnTheMachine_IsNotChanged()
    {
        var lot = _line.CreateLotAtStep20("L0003");
        _line.TrackIn(lot, 20, _line.Spt02);
        PutOnHold(lot, HoldKind.EquipmentAlarm);
        lot.Release("Alarm checked", _line.Route, "eng.tan", EventSource.Web, TestLine.Now);

        Assert.Equal(LotStatus.Waiting, lot.Status);
        AssertContainmentChangesNothing(lot, _line.Spt02);
    }

    // A reworked lot can be on the same machine again. Its first run counts, so it is held.
    [Fact]
    public void R5_Containment_LotRunningAgainOnTheSameMachine_IsHeld()
    {
        var lot = _line.CreateFailedLot("L0003");
        lot.Rework("Strip and deposit again", "eng.tan", EventSource.Web, TestLine.Now);
        _line.Spt02.NeedsCheck = false;
        _line.TrackIn(lot, 20, _line.Spt02);

        var held = lot.HoldForContainment(_line.Spt02, "L0006", Later);

        Assert.True(held);
        Assert.Equal(HoldKind.Containment, lot.HoldKind);
        Assert.Equal(_line.Step20.Id, lot.CurrentStepId);
        Assert.Null(lot.CurrentEquipmentId);
    }

    // ---- R6: release ----

    [Theory]
    [InlineData(HoldKind.Containment)]
    [InlineData(HoldKind.Manual)]
    [InlineData(HoldKind.EquipmentAlarm)]
    public void R6_Release_NotAFailHold_WaitsAtTheSameStep(HoldKind kind)
    {
        var lot = _line.CreateLotAtStep20("L0003");
        PutOnHold(lot, kind);

        lot.Release("Checked", _line.Route, "eng.tan", EventSource.Web, TestLine.Now);

        Assert.Equal(LotStatus.Waiting, lot.Status);
        Assert.Equal(_line.Step20.Id, lot.CurrentStepId);
        Assert.Equal(HoldKind.None, lot.HoldKind);
        Assert.Null(lot.HoldReason);
    }

    // The last step was not run yet, so the lot must not be completed.
    [Theory]
    [InlineData(HoldKind.Containment)]
    [InlineData(HoldKind.Manual)]
    [InlineData(HoldKind.EquipmentAlarm)]
    public void R6_Release_NotAFailHoldAtTheLastStep_DoesNotComplete(HoldKind kind)
    {
        var lot = CreateLotThatRanOn(_line.Spt02, LotStatus.Waiting);
        PutOnHold(lot, kind);

        lot.Release("Checked", _line.Route, "eng.tan", EventSource.Web, TestLine.Now);

        Assert.Equal(LotStatus.Waiting, lot.Status);
        Assert.Equal(_line.Step30.Id, lot.CurrentStepId);
        Assert.DoesNotContain(lot.Events, e => e.Type == LotEventType.Completed);
    }

    [Fact]
    public void R6_Release_AfterFailAtTheLastStep_EngineerReleasesAndSystemCompletes()
    {
        var lot = CreateLotThatRanOn(_line.Spt02, LotStatus.InProcess);
        _line.TrackOut(lot, 2.50m);

        lot.Release("Customer accepts it", _line.Route, "eng.tan", EventSource.Web, Later);

        var release = lot.Events[^2];
        Assert.Equal(LotEventType.Release, release.Type);
        Assert.Equal("eng.tan", release.UserName);
        Assert.Equal(_line.Step30.Id, release.RouteStepId);

        var completed = lot.Events[^1];
        Assert.Equal(LotEventType.Completed, completed.Type);
        Assert.Equal("system", completed.UserName);
        Assert.Equal(EventSource.System, completed.Source);
        Assert.Equal(Later, completed.Timestamp);
    }

    // ---- R6: rework ----

    [Theory]
    [InlineData(HoldKind.Containment)]
    [InlineData(HoldKind.Manual)]
    [InlineData(HoldKind.EquipmentAlarm)]
    public void R6_Rework_NotAFailHold_IsRejectedAndChangesNothing(HoldKind kind)
    {
        var lot = _line.CreateLotAtStep20("L0003");
        PutOnHold(lot, kind);
        AddPendingRequest(lot);
        var before = StateText.Of(lot);

        var error = Assert.Throws<DomainException>(
            () => lot.Rework("Just in case", "eng.tan", EventSource.Web, TestLine.Now));

        Assert.Equal("L0003 cannot be reworked. Rework is only for a lot with a failed measurement.", error.Message);
        Assert.Equal(before, StateText.Of(lot));
    }

    // R6 says ReworkCount == 0 for the whole lot, not once per step.
    [Fact]
    public void R6_Rework_SecondTimeAtALaterStep_IsRejectedAndChangesNothing()
    {
        var lot = _line.CreateFailedLot("L0006");
        lot.Rework("Strip and deposit again", "eng.tan", EventSource.Web, TestLine.Now);
        _line.TrackIn(lot, 20, _line.Spt03);
        _line.TrackOut(lot, 1000m);
        _line.TrackIn(lot, 30, _line.Lth01);
        _line.TrackOut(lot, 2.50m);
        AddPendingRequest(lot);
        var before = StateText.Of(lot);

        var error = Assert.Throws<DomainException>(
            () => lot.Rework("Try again", "eng.tan", EventSource.Web, TestLine.Now));

        Assert.Equal("L0006 was already reworked once. Release or scrap it.", error.Message);
        Assert.Equal(before, StateText.Of(lot));
    }

    [Fact]
    public void R6_AfterASecondFail_ReleaseIsStillPossible()
    {
        var lot = CreateLotThatFailedAgainAfterRework();

        lot.Release("Accepted after the second run", _line.Route, "eng.tan", EventSource.Web, TestLine.Now);

        Assert.Equal(LotStatus.Waiting, lot.Status);
        Assert.Equal(_line.Step30.Id, lot.CurrentStepId);
        Assert.Equal(1, lot.ReworkCount);
    }

    [Fact]
    public void R6_AfterASecondFail_ScrapIsStillPossible()
    {
        var lot = CreateLotThatFailedAgainAfterRework();

        lot.Scrap("Failed twice", "eng.tan", EventSource.Web, TestLine.Now);

        Assert.Equal(LotStatus.Scrapped, lot.Status);
        Assert.Null(lot.CurrentStepId);
    }

    // ---- R6: scrap ----

    [Theory]
    [InlineData(HoldKind.Containment)]
    [InlineData(HoldKind.Manual)]
    [InlineData(HoldKind.EquipmentAlarm)]
    public void R6_Scrap_IsAllowedForEveryHoldKind(HoldKind kind)
    {
        var lot = _line.CreateLotAtStep20("L0003");
        PutOnHold(lot, kind);

        lot.Scrap("Film is peeling", "eng.tan", EventSource.Web, TestLine.Now);

        Assert.Equal(LotStatus.Scrapped, lot.Status);
        Assert.Null(lot.CurrentStep);
        Assert.Null(lot.CurrentStepId);
        Assert.Equal(HoldKind.None, lot.HoldKind);
        Assert.Equal(0, lot.ReworkCount);
    }

    // ---- R6: all decisions ----

    [Theory]
    [InlineData(DispositionAction.Release, LotEventType.Release)]
    [InlineData(DispositionAction.Rework, LotEventType.Rework)]
    [InlineData(DispositionAction.Scrap, LotEventType.Scrap)]
    public void R6_Decision_AddsOneEventWithUserSourceTimeStepAndReason(DispositionAction action, LotEventType expectedType)
    {
        var lot = _line.CreateFailedLot("L0006");
        var eventsBefore = lot.Events.Count;

        Decide(lot, action, "Looked at it under the microscope", Later);

        Assert.Equal(eventsBefore + 1, lot.Events.Count);
        var decision = lot.Events.Last();
        Assert.Equal(expectedType, decision.Type);
        Assert.Equal("eng.tan", decision.UserName);
        Assert.Equal(EventSource.Web, decision.Source);
        Assert.Equal(Later, decision.Timestamp);
        Assert.Equal(DateTimeKind.Utc, decision.Timestamp.Kind);
        Assert.Equal(_line.Step20.Id, decision.RouteStepId);
        Assert.Equal("Looked at it under the microscope", decision.Comment);
    }

    [Theory]
    [InlineData(DispositionAction.Release)]
    [InlineData(DispositionAction.Rework)]
    [InlineData(DispositionAction.Scrap)]
    public void R6_Decision_WithABlankReason_ChangesNothing(DispositionAction action)
    {
        var lot = _line.CreateFailedLot("L0006");
        AddPendingRequest(lot);
        var before = StateText.Of(lot);

        foreach (var reason in new[] { "", " ", "\t", "\r\n" })
        {
            var error = Assert.Throws<DomainException>(() => Decide(lot, action, reason, TestLine.Now));

            Assert.Equal("Add a reason for the decision. It is saved in the lot history.", error.Message);
            Assert.Equal(before, StateText.Of(lot));
        }
    }

    [Theory]
    [InlineData(LotStatus.Waiting)]
    [InlineData(LotStatus.InProcess)]
    [InlineData(LotStatus.Completed)]
    [InlineData(LotStatus.Scrapped)]
    public void R6_Decision_OnALotThatIsNotHeld_IsRejectedAndChangesNothing(LotStatus status)
    {
        var lot = CreateLotThatRanOn(_line.Spt02, status);
        var before = StateText.Of(lot);

        Assert.Throws<DomainException>(() => Decide(lot, DispositionAction.Release, "Reason", TestLine.Now));
        Assert.Throws<DomainException>(() => Decide(lot, DispositionAction.Rework, "Reason", TestLine.Now));
        Assert.Throws<DomainException>(() => Decide(lot, DispositionAction.Scrap, "Reason", TestLine.Now));

        Assert.Equal(before, StateText.Of(lot));
    }

    // Q18: even when the engineer does what the AI asked for, a direct decision is not an approval.
    [Theory]
    [InlineData(DispositionAction.Release)]
    [InlineData(DispositionAction.Rework)]
    [InlineData(DispositionAction.Scrap)]
    public void R6_DirectDecision_ClosesThePendingRequestAsRejected_ForEveryAction(DispositionAction action)
    {
        var lot = _line.CreateFailedLot("L0006");
        var request = AddPendingRequest(lot);
        request.RequestedAction = action;

        Decide(lot, action, "Decided on the line", Later);

        Assert.Equal(RequestStatus.Rejected, request.Status);
        Assert.Equal("eng.tan", request.DecidedBy);
        Assert.Equal(Later, request.DecidedAt);
    }

    [Fact]
    public void R6_DirectDecision_DoesNotChangeARequestThatWasRejectedBefore()
    {
        var lot = _line.CreateFailedLot("L0006");
        var oldRequest = AddPendingRequest(lot);
        oldRequest.Status = RequestStatus.Rejected;
        oldRequest.DecidedBy = "eng.lee";
        oldRequest.DecidedAt = TestLine.Now;

        lot.Scrap("Film is peeling", "eng.tan", EventSource.Web, Later);

        Assert.Equal("eng.lee", oldRequest.DecidedBy);
        Assert.Equal(TestLine.Now, oldRequest.DecidedAt);
    }

    // ---- helpers ----

    private void Decide(Lot lot, DispositionAction action, string reason, DateTime utcNow)
    {
        if (action == DispositionAction.Release)
        {
            lot.Release(reason, _line.Route, "eng.tan", EventSource.Web, utcNow);
        }
        else if (action == DispositionAction.Rework)
        {
            lot.Rework(reason, "eng.tan", EventSource.Web, utcNow);
        }
        else
        {
            lot.Scrap(reason, "eng.tan", EventSource.Web, utcNow);
        }
    }

    private static void AssertContainmentChangesNothing(Lot lot, Equipment machine)
    {
        var before = StateText.Of(lot);

        var held = lot.HoldForContainment(machine, "L0006", Later);

        Assert.False(held);
        Assert.Equal(before, StateText.Of(lot));
    }

    // Manual and alarm holds get their own methods in later tasks, so the state is set directly.
    private static void PutOnHold(Lot lot, HoldKind kind)
    {
        lot.Status = LotStatus.OnHold;
        lot.HoldKind = kind;
        lot.HoldReason = "Held for a test";
        lot.CurrentEquipment = null;
        lot.CurrentEquipmentId = null;
        lot.CurrentRecipeVersion = null;
        lot.CurrentRecipeVersionId = null;
    }

    private static DispositionRequest AddPendingRequest(Lot lot)
    {
        var request = new DispositionRequest
        {
            RequestedAction = DispositionAction.Release,
            Reason = "Looks fine",
            RequestedBy = "ai-assistant",
            Source = EventSource.Mcp,
            Status = RequestStatus.Pending
        };
        lot.DispositionRequests.Add(request);
        return request;
    }

    // The lot passed step 20 on the given machine and then got the given status at step 30.
    private Lot CreateLotThatRanOn(Equipment step20Machine, LotStatus status)
    {
        var lot = _line.CreateLotAtStep20("L0003");
        _line.TrackIn(lot, 20, step20Machine);
        _line.TrackOut(lot, 1000m);

        if (status == LotStatus.InProcess || status == LotStatus.Completed)
        {
            _line.TrackIn(lot, 30, _line.Lth01);
        }

        if (status == LotStatus.Completed)
        {
            _line.TrackOut(lot, 2.00m);
        }

        if (status == LotStatus.Scrapped)
        {
            PutOnHold(lot, HoldKind.Manual);
            lot.Scrap("Film is peeling", "eng.tan", EventSource.Web, TestLine.Now);
        }

        return lot;
    }

    private Lot CreateLotThatFailedAgainAfterRework()
    {
        var lot = _line.CreateFailedLot("L0006");
        lot.Rework("Strip and deposit again", "eng.tan", EventSource.Web, TestLine.Now);
        _line.TrackIn(lot, 20, _line.Spt03);
        _line.TrackOut(lot, 1030m);
        return lot;
    }
}
