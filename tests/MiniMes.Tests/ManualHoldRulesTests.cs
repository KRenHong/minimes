using MiniMes.Web.Domain;

namespace MiniMes.Tests;

// R10 and Q28 on the domain, without a database: a manual hold is allowed for a lot that is Waiting
// or InProcess and refused for OnHold, Completed and Scrapped. It uses the same reason check as a
// decision (ReasonText, review notes Task 02). R6 then releases it to the same step.
public class ManualHoldRulesTests
{
    private const string Reason = "SPT-02 looks suspicious. Stop this lot until an engineer has looked.";

    private readonly TestLine _line = new();

    [Fact]
    public void R10_HoldManually_WaitingLot_IsHeldAtItsStep_AsTheAssistant()
    {
        var lot = _line.CreateLotAtStep20("L0006");

        var machine = lot.HoldManually(Reason, "ai-assistant", EventSource.Mcp, TestLine.Now);

        Assert.Null(machine);
        Assert.Equal((LotStatus.OnHold, HoldKind.Manual, Reason, 20), (lot.Status, lot.HoldKind, lot.HoldReason, lot.CurrentStep?.Sequence));

        var hold = lot.Events.Last();
        Assert.Equal((LotEventType.Hold, "ai-assistant", EventSource.Mcp), (hold.Type, hold.UserName, hold.Source));
        Assert.Equal((_line.Step20.Id, (int?)null, Reason, TestLine.Now), (hold.RouteStepId, hold.EquipmentId, hold.Comment, hold.Timestamp));
    }

    // Q28: a lot in process leaves its machine and its recipe version, like a containment hold (R5).
    // R13: a later report from that machine then no longer counts.
    [Fact]
    public void R10_HoldManually_LotInProcess_LeavesTheMachine_AndReturnsIt()
    {
        var lot = _line.CreateLotAtStep20("L0006");
        _line.TrackIn(lot, 20, _line.Spt02);

        var machine = lot.HoldManually(Reason, "ai-assistant", EventSource.Mcp, TestLine.Now);

        Assert.Same(_line.Spt02, machine);
        Assert.Equal((LotStatus.OnHold, HoldKind.Manual, 20), (lot.Status, lot.HoldKind, lot.CurrentStep?.Sequence));
        Assert.Null(lot.CurrentEquipmentId);
        Assert.Null(lot.CurrentEquipment);
        Assert.Null(lot.CurrentRecipeVersionId);
        Assert.False(lot.IsInProcessOn(_line.Spt02));
        Assert.Equal(_line.Spt02.Id, lot.Events.Last().EquipmentId);

        // A manual hold does not block the machine: that is only for a failed measurement or an alarm.
        Assert.False(_line.Spt02.NeedsCheck);
        Assert.Empty(_line.Spt02.Events);
    }

    [Fact]
    public void R10_HoldManually_LotAlreadyOnHold_IsRefusedAndChangesNothing()
    {
        var lot = _line.CreateFailedLot("L0006");
        var eventCount = lot.Events.Count;

        var exception = Assert.Throws<DomainException>(() => lot.HoldManually(Reason, "ai-assistant", EventSource.Mcp, TestLine.Now));

        Assert.Equal("L0006 is already on hold. An engineer must release, rework or scrap it.", exception.Message);
        Assert.Equal((LotStatus.OnHold, HoldKind.Fail, eventCount), (lot.Status, lot.HoldKind, lot.Events.Count));
    }

    [Fact]
    public void R10_HoldManually_CompletedLot_IsRefused()
    {
        var lot = _line.CreateLotAtStep20("L0006");
        _line.TrackIn(lot, 20, _line.Spt03);
        _line.TrackOut(lot, 1000m);
        _line.TrackIn(lot, 30, _line.Lth01);
        _line.TrackOut(lot, 2.00m);
        Assert.Equal(LotStatus.Completed, lot.Status);
        var eventCount = lot.Events.Count;

        var exception = Assert.Throws<DomainException>(() => lot.HoldManually(Reason, "ai-assistant", EventSource.Mcp, TestLine.Now));

        Assert.Equal("L0006 is completed, so it cannot be put on hold.", exception.Message);
        Assert.Equal((LotStatus.Completed, HoldKind.None, eventCount), (lot.Status, lot.HoldKind, lot.Events.Count));
    }

    [Fact]
    public void R10_HoldManually_ScrappedLot_IsRefused()
    {
        var lot = _line.CreateFailedLot("L0006");
        lot.Scrap("Broken wafers", "eng.tan", EventSource.Web, TestLine.Now);
        var eventCount = lot.Events.Count;

        var exception = Assert.Throws<DomainException>(() => lot.HoldManually(Reason, "ai-assistant", EventSource.Mcp, TestLine.Now));

        Assert.Equal("L0006 is scrapped, so it cannot be put on hold.", exception.Message);
        Assert.Equal((LotStatus.Scrapped, eventCount), (lot.Status, lot.Events.Count));
    }

    // Review notes (Task 02): the same ReasonText check as a decision and a request.
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\r\n")]
    public void R10_HoldManually_WithoutAReason_IsRefusedAndChangesNothing(string reason)
    {
        var lot = _line.CreateLotAtStep20("L0006");
        var eventCount = lot.Events.Count;

        var exception = Assert.Throws<DomainException>(() => lot.HoldManually(reason, "ai-assistant", EventSource.Mcp, TestLine.Now));

        Assert.Equal("Add a reason for the hold. It is saved in the lot history.", exception.Message);
        Assert.Equal((LotStatus.Waiting, HoldKind.None, eventCount), (lot.Status, lot.HoldKind, lot.Events.Count));
    }

    [Fact]
    public void R10_HoldManually_ReasonLongerThan500_IsRefused_500IsAccepted()
    {
        var tooLong = _line.CreateLotAtStep20("L0006");
        var exception = Assert.Throws<DomainException>(
            () => tooLong.HoldManually(new string('x', 501), "ai-assistant", EventSource.Mcp, TestLine.Now));
        Assert.Equal("The reason can have at most 500 characters. This one has 501.", exception.Message);
        Assert.Equal(LotStatus.Waiting, tooLong.Status);

        var fits = _line.CreateLotAtStep20("L0007");
        fits.HoldManually("  " + new string('x', 500) + "  ", "ai-assistant", EventSource.Mcp, TestLine.Now);
        Assert.Equal(new string('x', 500), fits.HoldReason);
        Assert.Equal(new string('x', 500), fits.Events.Last().Comment);
    }

    // The status message wins over the reason message, as for a decision (R6).
    [Fact]
    public void R10_HoldManually_HeldLotWithoutReason_GetsTheStatusMessage()
    {
        var lot = _line.CreateFailedLot("L0006");

        var exception = Assert.Throws<DomainException>(() => lot.HoldManually("", "ai-assistant", EventSource.Mcp, TestLine.Now));

        Assert.Equal("L0006 is already on hold. An engineer must release, rework or scrap it.", exception.Message);
    }

    // R6: a Manual hold is released to the same step, and cannot be reworked.
    [Fact]
    public void R6_AfterAManualHoldOfARunningLot_ReleaseGoesBackToWaitingAtTheSameStep_AndItCanRunAgain()
    {
        var lot = _line.CreateLotAtStep20("L0006");
        _line.TrackIn(lot, 20, _line.Spt02);
        lot.HoldManually(Reason, "ai-assistant", EventSource.Mcp, TestLine.Now);

        Assert.False(lot.CanRework());
        var rework = Assert.Throws<DomainException>(() => lot.Rework("Redo it", "eng.tan", EventSource.Web, TestLine.Now));
        Assert.Equal("L0006 cannot be reworked. Rework is only for a lot with a failed measurement.", rework.Message);

        lot.Release("Checked, it is fine", _line.Route, "eng.tan", EventSource.Web, TestLine.Now);
        Assert.Equal((LotStatus.Waiting, HoldKind.None, 20), (lot.Status, lot.HoldKind, lot.CurrentStep?.Sequence));

        _line.TrackIn(lot, 20, _line.Spt02);
        Assert.Equal(LotStatus.InProcess, lot.Status);
    }
}
