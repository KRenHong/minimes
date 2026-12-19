using MiniMes.Web.Domain;

namespace MiniMes.Tests;

// R6, R10, R11 and R12 on the domain classes, without a database.
public class DispositionRulesTests
{
    private readonly TestLine _line = new();

    [Fact]
    public void R6_Decide_ReasonOf500Characters_IsAccepted()
    {
        var lot = _line.CreateFailedLot("L0006");

        Decide(lot, DispositionAction.Scrap, new string('x', 500));

        Assert.Equal(500, lot.Events.Last().Comment?.Length);
    }

    [Theory]
    [InlineData(DispositionAction.Release)]
    [InlineData(DispositionAction.Rework)]
    [InlineData(DispositionAction.Scrap)]
    public void R6_Decide_ReasonOver500Characters_IsRejectedAndChangesNothing(DispositionAction action)
    {
        var lot = _line.CreateFailedLot("L0006");
        var before = StateText.Of(lot);

        var error = Assert.Throws<DomainException>(() => Decide(lot, action, new string('x', 501)));

        Assert.Equal("The reason can have at most 500 characters. This one has 501.", error.Message);
        Assert.Equal(before, StateText.Of(lot));
    }

    // A browser counts a line break as one character and sends two.
    [Fact]
    public void R6_Decide_LineBreaksCountAsOneCharacter()
    {
        var lot = _line.CreateFailedLot("L0006");

        Decide(lot, DispositionAction.Scrap, new string('x', 249) + "\r\n" + new string('y', 250));

        Assert.Equal(new string('x', 249) + "\n" + new string('y', 250), lot.Events.Last().Comment);
    }

    [Fact]
    public void R10_RequestDisposition_AddsAPendingRequestAndKeepsTheHold()
    {
        var lot = _line.CreateContainedLot("L0003");

        var request = Request(lot, DispositionAction.Release);

        Assert.Same(request, Assert.Single(lot.DispositionRequests));
        Assert.Equal(RequestStatus.Pending, request.Status);
        Assert.Equal("ai-assistant", request.RequestedBy);
        Assert.Equal(EventSource.Mcp, request.Source);
        Assert.Equal(LotStatus.OnHold, lot.Status);
        Assert.Equal(HoldKind.Containment, lot.HoldKind);

        var lotEvent = lot.Events.Last();
        Assert.Equal(LotEventType.DispositionRequested, lotEvent.Type);
        Assert.Equal("Asked to release; waiting for an engineer", lotEvent.Comment);
    }

    [Fact]
    public void R10_RequestDisposition_WhatR6WouldRefuse_CannotBeAskedFor()
    {
        var contained = _line.CreateContainedLot("L0003");
        var waiting = _line.CreateLot("L0007");

        var rework = Assert.Throws<DomainException>(() => Request(contained, DispositionAction.Rework));
        var notHeld = Assert.Throws<DomainException>(() => Request(waiting, DispositionAction.Release));

        Assert.Equal("L0003 cannot be reworked. Rework is only for a lot with a failed measurement.", rework.Message);
        Assert.Equal("L0007 is not on hold, so there is nothing to decide.", notHeld.Message);
        Assert.Empty(contained.DispositionRequests);
        Assert.Empty(waiting.DispositionRequests);
    }

    [Fact]
    public void R10_RequestDisposition_SecondWhilePending_IsRejected()
    {
        var lot = _line.CreateFailedLot("L0006");
        Request(lot, DispositionAction.Release);

        var error = Assert.Throws<DomainException>(() => Request(lot, DispositionAction.Scrap));

        Assert.Equal("L0006 already has a request that waits for an engineer.", error.Message);
        Assert.Single(lot.DispositionRequests);
    }

    [Fact]
    public void R11_Approve_MarksTheRequestApprovedAndRunsTheRequestedAction()
    {
        var lot = _line.CreateFailedLot("L0006");
        var request = Request(lot, DispositionAction.Rework);
        request.Id = 7;

        lot.ApproveRequest(request, _line.Route, "eng.tan", EventSource.Web, TestLine.Now);

        Assert.Equal(RequestStatus.Approved, request.Status);
        Assert.Equal("eng.tan", request.DecidedBy);
        Assert.Equal(LotStatus.Waiting, lot.Status);
        Assert.Equal(20, lot.CurrentStep?.Sequence);
        Assert.Equal(1, lot.ReworkCount);

        var rework = lot.Events.Last();
        Assert.Equal(LotEventType.Rework, rework.Type);
        Assert.Equal("Approved AI request #7", rework.Comment);
    }

    [Fact]
    public void R11_AnsweredRequest_CannotBeAnsweredAgain()
    {
        var lot = _line.CreateFailedLot("L0006");
        var request = Request(lot, DispositionAction.Release);
        request.Id = 7;
        lot.RejectRequest(request, "eng.tan", EventSource.Web, TestLine.Now);
        var before = StateText.Of(lot);

        var approve = Assert.Throws<DomainException>(
            () => lot.ApproveRequest(request, _line.Route, "eng.tan", EventSource.Web, TestLine.Now));
        var reject = Assert.Throws<DomainException>(
            () => lot.RejectRequest(request, "eng.tan", EventSource.Web, TestLine.Now));

        Assert.Equal("Request #7 was already rejected by eng.tan.", approve.Message);
        Assert.Equal("Request #7 was already rejected by eng.tan.", reject.Message);
        Assert.Equal(before, StateText.Of(lot));
    }

    [Fact]
    public void R12_Clear_UnblocksTheMachineAndRecordsTheComment()
    {
        _line.CreateFailedLot("L0006");

        _line.Spt02.Clear("  Target replaced  ", "eng.tan", TestLine.Now);

        Assert.False(_line.Spt02.NeedsCheck);
        var cleared = _line.Spt02.Events.Last();
        Assert.Equal(EquipmentEventType.Cleared, cleared.Type);
        Assert.Equal("eng.tan", cleared.UserName);
        Assert.Equal("Target replaced", cleared.Comment);
    }

    [Fact]
    public void R12_Clear_WithoutACommentOrWhenNotBlocked_IsRejected()
    {
        _line.CreateFailedLot("L0006");

        var noComment = Assert.Throws<DomainException>(() => _line.Spt02.Clear(" ", "eng.tan", TestLine.Now));
        var notBlocked = Assert.Throws<DomainException>(() => _line.Spt03.Clear("Checked", "eng.tan", TestLine.Now));

        Assert.Equal("Add a comment about the check. It is saved in the machine's history.", noComment.Message);
        Assert.Equal("SPT-03 is not blocked, so there is nothing to clear.", notBlocked.Message);
        Assert.True(_line.Spt02.NeedsCheck);
    }

    private void Decide(Lot lot, DispositionAction action, string reason)
    {
        lot.Decide(action, reason, _line.Route, "eng.tan", EventSource.Web, TestLine.Now);
    }

    private static DispositionRequest Request(Lot lot, DispositionAction action)
    {
        return lot.RequestDisposition(action, "Looks fine", "ai-assistant", EventSource.Mcp, TestLine.Now);
    }
}
