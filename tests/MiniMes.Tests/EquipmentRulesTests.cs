using MiniMes.Web.Domain;

namespace MiniMes.Tests;

// R3, R13, R14 on the domain classes, without a database. In this TestLine, SPT-02 is the simulated
// machine, as in the seed data.
public class EquipmentRulesTests
{
    private readonly TestLine _line = new();

    public EquipmentRulesTests()
    {
        _line.Spt02.IsSimulated = true;
    }

    [Theory]
    [InlineData("op.lim", EventSource.Web)]
    [InlineData("eng.tan", EventSource.Web)]
    [InlineData("ai-assistant", EventSource.Mcp)]
    [InlineData("SPT-03", EventSource.Equipment)]
    public void R3_TrackOut_OnASimulatedMachine_ByAnyoneButTheMachine_IsRefusedAndChangesNothing(string userName, EventSource source)
    {
        var lot = _line.CreateLotAtStep20("L0006");
        _line.TrackIn(lot, 20, _line.Spt02);
        var before = StateText.Of(lot);

        var exception = Assert.Throws<DomainException>(
            () => lot.TrackOut(1000m, _line.Route, userName, source, TestLine.Now));

        Assert.Equal("SPT-02 reports the measurement itself (S6F11). It cannot be entered by hand. Wait for the machine to report.", exception.Message);
        Assert.Equal(before, StateText.Of(lot));
        Assert.Equal("SPT-02, needs check False, events 0", StateText.Of(_line.Spt02));
    }

    [Fact]
    public void R3_TrackOut_OnASimulatedMachine_ByTheMachineItself_RecordsSourceEquipment()
    {
        var lot = _line.CreateLotAtStep20("L0006");
        _line.TrackIn(lot, 20, _line.Spt02);

        var result = lot.TrackOut(1001m, _line.Route, "SPT-02", EventSource.Equipment, TestLine.Now);

        Assert.Equal(MeasurementResult.Pass, result);
        var trackOut = lot.Events.Last(e => e.Type == LotEventType.TrackOut);
        Assert.Equal("SPT-02", trackOut.UserName);
        Assert.Equal(EventSource.Equipment, trackOut.Source);
        Assert.Equal(30, lot.CurrentStep?.Sequence);
    }

    // R3, Q13: on a normal machine nothing reports by itself; neither the machine nor another one
    // may track the lot out with source Equipment.
    [Theory]
    [InlineData("SPT-03")]
    [InlineData("SPT-02")]
    public void R3_TrackOut_OnANormalMachine_WithSourceEquipment_IsRefusedAndChangesNothing(string userName)
    {
        var lot = _line.CreateLotAtStep20("L0006");
        _line.TrackIn(lot, 20, _line.Spt03);
        var before = StateText.Of(lot);

        var exception = Assert.Throws<DomainException>(
            () => lot.TrackOut(1000m, _line.Route, userName, EventSource.Equipment, TestLine.Now));

        Assert.Equal(
            $"{userName} cannot report a measurement for L0006. The lot runs on SPT-03, and only a simulated machine reports its own runs.",
            exception.Message);
        Assert.Equal(before, StateText.Of(lot));
    }

    // A person still types the measurement on a normal machine.
    [Fact]
    public void R3_TrackOut_OnANormalMachine_ByAnOperator_StillWorks()
    {
        var lot = _line.CreateLotAtStep20("L0006");
        _line.TrackIn(lot, 20, _line.Spt03);

        Assert.Equal(MeasurementResult.Pass, _line.TrackOut(lot, 1000m));
    }

    [Fact]
    public void R13_IsInProcessOn_IsTrueOnlyForTheMachineTheLotRunsOn()
    {
        var lot = _line.CreateLotAtStep20("L0006");
        Assert.False(lot.IsInProcessOn(_line.Spt02));

        _line.TrackIn(lot, 20, _line.Spt02);

        Assert.True(lot.IsInProcessOn(_line.Spt02));
        Assert.False(lot.IsInProcessOn(_line.Spt03));
    }

    [Fact]
    public void R14_HoldForAlarm_HoldsTheRunningLotAtTheSameStep()
    {
        var lot = _line.CreateLotAtStep20("L0006");
        _line.TrackIn(lot, 20, _line.Spt02);

        var held = lot.HoldForAlarm(_line.Spt02, "Chamber pressure high", TestLine.Now);

        Assert.True(held);
        Assert.Equal(LotStatus.OnHold, lot.Status);
        Assert.Equal(HoldKind.EquipmentAlarm, lot.HoldKind);
        Assert.Equal("Equipment alarm on SPT-02: Chamber pressure high. The run was interrupted.", lot.HoldReason);
        Assert.Equal(20, lot.CurrentStep?.Sequence);
        Assert.Null(lot.CurrentEquipmentId);
        Assert.Null(lot.CurrentRecipeVersionId);

        var hold = lot.Events.Last();
        Assert.Equal(LotEventType.Hold, hold.Type);
        Assert.Equal("system", hold.UserName);
        Assert.Equal(EventSource.System, hold.Source);
        Assert.Equal(_line.Spt02.Id, hold.EquipmentId);

        // R14: the late report is not a track-out any more.
        Assert.False(lot.IsInProcessOn(_line.Spt02));
    }

    [Fact]
    public void R14_HoldForAlarm_LeavesLotsThatDoNotRunOnThatMachine()
    {
        var waiting = _line.CreateLotAtStep20("L0006");
        var elsewhere = _line.CreateLotAtStep20("L0007");
        _line.TrackIn(elsewhere, 20, _line.Spt03);
        var before = StateText.Of(waiting) + StateText.Of(elsewhere);

        Assert.False(waiting.HoldForAlarm(_line.Spt02, "Chamber pressure high", TestLine.Now));
        Assert.False(elsewhere.HoldForAlarm(_line.Spt02, "Chamber pressure high", TestLine.Now));

        Assert.Equal(before, StateText.Of(waiting) + StateText.Of(elsewhere));
    }

    [Fact]
    public void R14_RaiseAlarm_BlocksTheMachineWithAnAlarmEvent()
    {
        _line.Spt02.RaiseAlarm("Chamber pressure high", "SPT-02", TestLine.Now);

        Assert.True(_line.Spt02.NeedsCheck);
        var alarm = Assert.Single(_line.Spt02.Events);
        Assert.Equal(EquipmentEventType.Alarm, alarm.Type);
        Assert.Equal("SPT-02", alarm.UserName);
        Assert.Equal("Alarm (S5F1): Chamber pressure high", alarm.Comment);

        // R2: a blocked machine takes no new lot.
        var next = _line.CreateLotAtStep20("L0007");
        var exception = Assert.Throws<DomainException>(() => _line.TrackIn(next, 20, _line.Spt02));
        Assert.Contains("SPT-02 is blocked", exception.Message);
    }

    // R6: an EquipmentAlarm hold is released to the same step, because the run did not finish.
    // Rework is only for a failed measurement.
    [Fact]
    public void R6_AfterAnAlarmHold_ReleaseWaitsAtTheSameStep_AndReworkIsRefused()
    {
        var lot = _line.CreateLotAtStep20("L0006");
        _line.TrackIn(lot, 20, _line.Spt02);
        lot.HoldForAlarm(_line.Spt02, "Chamber pressure high", TestLine.Now);

        var rework = Assert.Throws<DomainException>(
            () => lot.Rework("Run it again", "eng.tan", EventSource.Web, TestLine.Now));
        lot.Release("Chamber checked, run again", _line.Route, "eng.tan", EventSource.Web, TestLine.Now);

        Assert.Equal("L0006 cannot be reworked. Rework is only for a lot with a failed measurement.", rework.Message);
        Assert.Equal(LotStatus.Waiting, lot.Status);
        Assert.Equal(20, lot.CurrentStep?.Sequence);
        Assert.Equal(HoldKind.None, lot.HoldKind);
    }
}
