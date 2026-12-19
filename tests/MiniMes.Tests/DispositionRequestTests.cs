using MiniMes.Web.Domain;
using MiniMes.Web.Services;

namespace MiniMes.Tests;

// R9, R10 and R11 through LotService: who may ask, and what an answer does.
[Collection(DatabaseCollection.Name)]
public class DispositionRequestTests(MesTestDatabase database) : IAsyncLifetime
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

    // R10: the assistant can ask for every action. Asking changes nothing but the history.
    [Theory]
    [InlineData(DispositionAction.Release)]
    [InlineData(DispositionAction.Rework)]
    [InlineData(DispositionAction.Scrap)]
    public async Task R10_Assistant_CanRequestEachAction_AndTheLotStaysOnHold(DispositionAction action)
    {
        await _calls.HoldAsync("L0005", HoldKind.Fail, 20);

        var requestId = await _calls.RequestAsync("L0005", action, "  The film looks fine  ");

        var request = await _calls.LoadRequestAsync(requestId);
        Assert.Equal(action, request.RequestedAction);
        Assert.Equal("The film looks fine", request.Reason);
        Assert.Equal("ai-assistant", request.RequestedBy);
        Assert.Equal(EventSource.Mcp, request.Source);
        Assert.Equal(RequestStatus.Pending, request.Status);
        Assert.Null(request.DecidedBy);
        Assert.Null(request.DecidedAt);

        var lot = await _lots.LoadLotAsync("L0005");
        Assert.Equal(LotStatus.OnHold, lot.Status);
        Assert.Equal(HoldKind.Fail, lot.HoldKind);
        Assert.Equal("Set by the test", lot.HoldReason);
        Assert.Equal(20, lot.CurrentStep?.Sequence);

        var lotEvent = lot.Events.Last();
        Assert.Equal(LotEventType.DispositionRequested, lotEvent.Type);
        Assert.Equal("ai-assistant", lotEvent.UserName);
        Assert.Equal(EventSource.Mcp, lotEvent.Source);
    }

    // R9: PLAN.md gives an operator only create and track in/out. Q13 gives a machine only the
    // track-out and the alarm.
    [Theory]
    [InlineData(UserRole.Operator)]
    [InlineData(UserRole.Equipment)]
    public async Task R9_OperatorAndEquipment_CannotCreateARequest(UserRole role)
    {
        await _calls.HoldAsync("L0005", HoldKind.Fail, 20);
        var before = await _lots.ReadEverythingAsync();

        await Assert.ThrowsAsync<DomainException>(() => _calls.RequestAsync(
            "L0005", DispositionAction.Release, actor: new Actor("someone", role, EventSource.Web)));

        Assert.Equal(before, await _lots.ReadEverythingAsync());
    }

    // R10: the assistant as it really arrives (source Mcp), also for actions that R6 would allow.
    [Theory]
    [InlineData(DispositionAction.Release)]
    [InlineData(DispositionAction.Rework)]
    [InlineData(DispositionAction.Scrap)]
    public async Task R10_Assistant_CannotDecideOrAnswerItsOwnRequest(DispositionAction action)
    {
        await _calls.HoldAsync("L0005", HoldKind.Fail, 20);
        var requestId = await _calls.RequestAsync("L0005", action);
        var before = await _lots.ReadEverythingAsync();

        await Assert.ThrowsAsync<DomainException>(
            () => _calls.DecideAsync("L0005", action, "I am sure", DispositionCalls.Assistant));
        await Assert.ThrowsAsync<DomainException>(
            () => _calls.ApproveAsync(requestId, "L0005", DispositionCalls.Assistant));
        await Assert.ThrowsAsync<DomainException>(
            () => _calls.RejectAsync(requestId, "L0005", DispositionCalls.Assistant));

        Assert.Equal(before, await _lots.ReadEverythingAsync());
    }

    // R11: one pending request per lot, whatever the second one asks for. Another lot is free.
    [Fact]
    public async Task R10_R11_SecondRequestForTheSameLot_IsRefused_AnotherLotIsNot()
    {
        await _calls.HoldAsync("L0005", HoldKind.Fail, 20);
        await _calls.HoldAsync("L0003", HoldKind.Containment, 30);
        await _calls.RequestAsync("L0005", DispositionAction.Release);
        var before = await _lots.ReadEverythingAsync();

        var exception = await Assert.ThrowsAsync<DomainException>(
            () => _calls.RequestAsync("L0005", DispositionAction.Scrap));

        Assert.Equal("L0005 already has a request that waits for an engineer.", exception.Message);
        Assert.Equal(before, await _lots.ReadEverythingAsync());
        await _calls.RequestAsync("L0003", DispositionAction.Release);
    }

    // R10: the request has the same limits for its reason as a decision (the column holds 500).
    [Theory]
    [InlineData(0, "Add a reason for the decision. It is saved in the lot history.")]
    [InlineData(501, "The reason can have at most 500 characters. This one has 501.")]
    public async Task R10_Request_WithABlankOrTooLongReason_SavesNothing(int length, string message)
    {
        await _calls.HoldAsync("L0005", HoldKind.Fail, 20);
        var before = await _lots.ReadEverythingAsync();

        var exception = await Assert.ThrowsAsync<DomainException>(
            () => _calls.RequestAsync("L0005", DispositionAction.Release, new string('x', length)));

        Assert.Equal(message, exception.Message);
        Assert.Equal(before, await _lots.ReadEverythingAsync());

        await _calls.RequestAsync("L0005", DispositionAction.Release, new string('x', 500));
    }

    // R11: approving runs R6 with the requested action.
    [Theory]
    [InlineData(DispositionAction.Release, HoldKind.Fail, 20, LotStatus.Waiting, 30)]
    [InlineData(DispositionAction.Release, HoldKind.Fail, 50, LotStatus.Completed, null)]
    [InlineData(DispositionAction.Release, HoldKind.Manual, 50, LotStatus.Waiting, 50)]
    [InlineData(DispositionAction.Rework, HoldKind.Fail, 20, LotStatus.Waiting, 20)]
    [InlineData(DispositionAction.Scrap, HoldKind.Containment, 20, LotStatus.Scrapped, null)]
    public async Task R11_Approve_RunsTheRequestedActionAndRecordsTheAnswer(
        DispositionAction action, HoldKind kind, int holdStep, LotStatus expectedStatus, int? expectedStep)
    {
        await _calls.HoldAsync("L0005", kind, holdStep);
        var requestId = await _calls.RequestAsync("L0005", action, "Looks fine");
        var start = DateTime.UtcNow;

        await _calls.ApproveAsync(requestId, "L0005");

        var lot = await _lots.LoadLotAsync("L0005");
        Assert.Equal(expectedStatus, lot.Status);
        Assert.Equal(expectedStep, lot.CurrentStep?.Sequence);
        Assert.Equal(HoldKind.None, lot.HoldKind);
        Assert.Equal(action == DispositionAction.Rework ? 1 : 0, lot.ReworkCount);

        var decision = Assert.Single(lot.Events, e => e.Type.ToString() == action.ToString());
        Assert.Equal($"Approved AI request #{requestId}", decision.Comment);
        Assert.Equal("eng.tan", decision.UserName);
        Assert.Equal(EventSource.Web, decision.Source);

        var request = await _calls.LoadRequestAsync(requestId);
        Assert.Equal(RequestStatus.Approved, request.Status);
        Assert.Equal("eng.tan", request.DecidedBy);
        Assert.InRange(request.DecidedAt!.Value, start, DateTime.UtcNow);
        Assert.Equal("Looks fine", request.Reason);
        Assert.Equal("ai-assistant", request.RequestedBy);
    }

    // R11: the hold is exactly as before, and the history says who rejected.
    [Fact]
    public async Task R11_Reject_KeepsTheHoldAndRecordsWhoAndWhen()
    {
        await _calls.HoldAsync("L0005", HoldKind.Fail, 20);
        var requestId = await _calls.RequestAsync("L0005", DispositionAction.Scrap);
        var start = DateTime.UtcNow;

        await _calls.RejectAsync(requestId, "L0005");

        var request = await _calls.LoadRequestAsync(requestId);
        Assert.Equal(RequestStatus.Rejected, request.Status);
        Assert.Equal("eng.tan", request.DecidedBy);
        Assert.InRange(request.DecidedAt!.Value, start, DateTime.UtcNow);

        var lot = await _lots.LoadLotAsync("L0005");
        Assert.Equal(LotStatus.OnHold, lot.Status);
        Assert.Equal(HoldKind.Fail, lot.HoldKind);
        Assert.Equal("Set by the test", lot.HoldReason);
        Assert.Equal(20, lot.CurrentStep?.Sequence);
        Assert.Equal(0, lot.ReworkCount);

        var lotEvent = lot.Events.Last();
        Assert.Equal(LotEventType.DispositionRejected, lotEvent.Type);
        Assert.Equal("eng.tan", lotEvent.UserName);
        Assert.Equal(EventSource.Web, lotEvent.Source);
        Assert.Equal(lot.CurrentStepId, lotEvent.RouteStepId);
    }

    // R11: a request is answered once. The lot may be on hold again by then, so the status of the
    // request itself must decide.
    [Theory]
    [InlineData(true, "approved")]
    [InlineData(false, "rejected")]
    public async Task R11_AnsweredRequest_CannotBeAnsweredAgain(bool approvedFirst, string answer)
    {
        await _calls.HoldAsync("L0005", HoldKind.Containment, 20);
        var requestId = await _calls.RequestAsync("L0005", DispositionAction.Release);
        if (approvedFirst)
        {
            await _calls.ApproveAsync(requestId, "L0005");
            await _calls.HoldAsync("L0005", HoldKind.Containment, 20);
        }
        else
        {
            await _calls.RejectAsync(requestId, "L0005");
        }

        var before = await _lots.ReadEverythingAsync();

        var approve = await Assert.ThrowsAsync<DomainException>(() => _calls.ApproveAsync(requestId, "L0005"));
        var reject = await Assert.ThrowsAsync<DomainException>(() => _calls.RejectAsync(requestId, "L0005"));

        Assert.Equal($"Request #{requestId} was already {answer} by eng.tan.", approve.Message);
        Assert.Equal($"Request #{requestId} was already {answer} by eng.tan.", reject.Message);
        Assert.Equal(before, await _lots.ReadEverythingAsync());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MaxValue)]
    public async Task R11_UnknownRequest_IsRefusedAndSavesNothing(int requestId)
    {
        await _calls.HoldAsync("L0005", HoldKind.Fail, 20);
        var before = await _lots.ReadEverythingAsync();

        var approve = await Assert.ThrowsAsync<DomainException>(() => _calls.ApproveAsync(requestId, "L0005"));
        var reject = await Assert.ThrowsAsync<DomainException>(() => _calls.RejectAsync(requestId, "L0005"));

        Assert.Equal($"There is no request #{requestId}.", approve.Message);
        Assert.Equal($"There is no request #{requestId}.", reject.Message);
        Assert.Equal(before, await _lots.ReadEverythingAsync());
    }

    // R11 runs R6, so R6 can still refuse. The request stays open, and the engineer can reject it.
    [Theory]
    [InlineData(HoldKind.Containment, 0, "L0005 cannot be reworked. Rework is only for a lot with a failed measurement.")]
    [InlineData(HoldKind.Fail, 1, "L0005 was already reworked once. Release or scrap it.")]
    public async Task R11_Approve_OfAReworkThatR6Refuses_ChangesNothing_AndCanStillBeRejected(
        HoldKind kind, int reworkCount, string message)
    {
        await _calls.HoldAsync("L0005", kind, 20, reworkCount);
        var requestId = await _calls.InsertPendingRequestAsync("L0005", DispositionAction.Rework);
        var before = await _lots.ReadEverythingAsync();

        var exception = await Assert.ThrowsAsync<DomainException>(() => _calls.ApproveAsync(requestId, "L0005"));

        Assert.Equal(message, exception.Message);
        Assert.Equal(before, await _lots.ReadEverythingAsync());

        await _calls.RejectAsync(requestId, "L0005");
        Assert.Equal(RequestStatus.Rejected, (await _calls.LoadRequestAsync(requestId)).Status);
    }

    // R6, R11: L0005 is Waiting in the seed data.
    [Fact]
    public async Task R11_Approve_ForALotThatIsNotOnHold_ChangesNothing()
    {
        var requestId = await _calls.InsertPendingRequestAsync("L0005", DispositionAction.Scrap);
        var before = await _lots.ReadEverythingAsync();

        var exception = await Assert.ThrowsAsync<DomainException>(() => _calls.ApproveAsync(requestId, "L0005"));

        Assert.Equal("L0005 is not on hold, so there is nothing to decide.", exception.Message);
        Assert.Equal(before, await _lots.ReadEverythingAsync());
    }
}
