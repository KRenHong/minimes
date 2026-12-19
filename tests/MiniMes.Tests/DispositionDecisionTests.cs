using MiniMes.Web.Domain;

namespace MiniMes.Tests;

// R6 through LotService: every action for every kind of hold, at a middle step and at the last
// step, read back in a fresh DbContext.
[Collection(DatabaseCollection.Name)]
public class DispositionDecisionTests(MesTestDatabase database) : IAsyncLifetime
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

    // R6: step 20 is in the middle of the route, 50 is the last step. No expected step means null.
    [Theory]
    [InlineData(DispositionAction.Release, HoldKind.Fail, 20, LotStatus.Waiting, 30)]
    [InlineData(DispositionAction.Release, HoldKind.Fail, 50, LotStatus.Completed, null)]
    [InlineData(DispositionAction.Release, HoldKind.Containment, 20, LotStatus.Waiting, 20)]
    [InlineData(DispositionAction.Release, HoldKind.Containment, 50, LotStatus.Waiting, 50)]
    [InlineData(DispositionAction.Release, HoldKind.Manual, 20, LotStatus.Waiting, 20)]
    [InlineData(DispositionAction.Release, HoldKind.Manual, 50, LotStatus.Waiting, 50)]
    [InlineData(DispositionAction.Release, HoldKind.EquipmentAlarm, 20, LotStatus.Waiting, 20)]
    [InlineData(DispositionAction.Release, HoldKind.EquipmentAlarm, 50, LotStatus.Waiting, 50)]
    [InlineData(DispositionAction.Rework, HoldKind.Fail, 20, LotStatus.Waiting, 20)]
    [InlineData(DispositionAction.Rework, HoldKind.Fail, 50, LotStatus.Waiting, 50)]
    [InlineData(DispositionAction.Scrap, HoldKind.Fail, 20, LotStatus.Scrapped, null)]
    [InlineData(DispositionAction.Scrap, HoldKind.Fail, 50, LotStatus.Scrapped, null)]
    [InlineData(DispositionAction.Scrap, HoldKind.Containment, 20, LotStatus.Scrapped, null)]
    [InlineData(DispositionAction.Scrap, HoldKind.Containment, 50, LotStatus.Scrapped, null)]
    [InlineData(DispositionAction.Scrap, HoldKind.Manual, 20, LotStatus.Scrapped, null)]
    [InlineData(DispositionAction.Scrap, HoldKind.Manual, 50, LotStatus.Scrapped, null)]
    [InlineData(DispositionAction.Scrap, HoldKind.EquipmentAlarm, 20, LotStatus.Scrapped, null)]
    [InlineData(DispositionAction.Scrap, HoldKind.EquipmentAlarm, 50, LotStatus.Scrapped, null)]
    public async Task R6_Decide_SavesTheNewStateAndOneDecisionEvent(
        DispositionAction action, HoldKind kind, int holdStep, LotStatus expectedStatus, int? expectedStep)
    {
        await _calls.HoldAsync("L0005", kind, holdStep);
        var eventsBefore = (await _lots.LoadLotAsync("L0005")).Events.Count;
        var start = DateTime.UtcNow;

        await _calls.DecideAsync("L0005", action, "  Checked by hand  ");

        var lot = await _lots.LoadLotAsync("L0005");
        Assert.Equal(expectedStatus, lot.Status);
        Assert.Equal(expectedStep, lot.CurrentStep?.Sequence);
        Assert.Equal(HoldKind.None, lot.HoldKind);
        Assert.Null(lot.HoldReason);
        Assert.Null(lot.CurrentEquipmentId);
        Assert.Null(lot.CurrentRecipeVersionId);
        Assert.Equal(action == DispositionAction.Rework ? 1 : 0, lot.ReworkCount);

        // The decision, and after it only the Completed event when the lot is finished (R4).
        var newEvents = lot.Events.Skip(eventsBefore).ToList();
        Assert.Equal(expectedStatus == LotStatus.Completed ? 2 : 1, newEvents.Count);

        var decision = newEvents[0];
        Assert.Equal(action.ToString(), decision.Type.ToString());
        Assert.Equal("Checked by hand", decision.Comment);
        Assert.Equal("eng.tan", decision.UserName);
        Assert.Equal(EventSource.Web, decision.Source);
        Assert.InRange(decision.Timestamp, start, DateTime.UtcNow);
        Assert.Equal(holdStep, await GetSequenceAsync(decision.RouteStepId));

        if (expectedStatus == LotStatus.Completed)
        {
            Assert.Equal(LotEventType.Completed, newEvents[1].Type);
            Assert.Equal("system", newEvents[1].UserName);
            Assert.Equal(EventSource.System, newEvents[1].Source);
        }
    }

    // R6: rework is only for a Fail hold.
    [Theory]
    [InlineData(HoldKind.Containment, 20)]
    [InlineData(HoldKind.Manual, 20)]
    [InlineData(HoldKind.EquipmentAlarm, 50)]
    public async Task R6_Rework_OfAnyOtherHold_IsRefusedAndSavesNothing(HoldKind kind, int step)
    {
        await _calls.HoldAsync("L0005", kind, step);

        await AssertRefusedAsync("L0005", DispositionAction.Rework, "Again",
            "L0005 cannot be reworked. Rework is only for a lot with a failed measurement.");
    }

    // R6: one rework per lot, through the real steps: fail, rework, fail again.
    [Fact]
    public async Task R6_Rework_AfterASecondFail_IsRefused_ButReleaseStillWorks()
    {
        await _lots.RunStepAsync("L0005", 10, "SPT-01", 200m);
        await _lots.RunStepAsync("L0005", 20, "SPT-02", 1030m);
        await _calls.DecideAsync("L0005", DispositionAction.Rework, "Strip and deposit again");
        await _lots.RunStepAsync("L0005", 20, "SPT-03", 970m);

        await AssertRefusedAsync("L0005", DispositionAction.Rework, "Once more",
            "L0005 was already reworked once. Release or scrap it.");

        await _calls.DecideAsync("L0005", DispositionAction.Release, "Accepted");
        var lot = await _lots.LoadLotAsync("L0005");
        Assert.Equal(LotStatus.Waiting, lot.Status);
        Assert.Equal(30, lot.CurrentStep?.Sequence);
        Assert.Equal(1, lot.ReworkCount);
    }

    [Theory]
    [InlineData(DispositionAction.Release, "")]
    [InlineData(DispositionAction.Rework, "   ")]
    [InlineData(DispositionAction.Scrap, " \t\r\n ")]
    public async Task R6_BlankReason_IsRefusedAndSavesNothing(DispositionAction action, string reason)
    {
        await _calls.HoldAsync("L0005", HoldKind.Fail, 20);

        await AssertRefusedAsync("L0005", action, reason,
            "Add a reason for the decision. It is saved in the lot history.");
    }

    // R6: 500 characters fit, 501 do not. The spaces around the text are not stored, so they do
    // not count.
    [Theory]
    [InlineData(DispositionAction.Release)]
    [InlineData(DispositionAction.Rework)]
    public async Task R6_ReasonLength_500IsSaved_501IsRefused(DispositionAction action)
    {
        await _calls.HoldAsync("L0005", HoldKind.Fail, 20);

        await AssertRefusedAsync("L0005", action, new string('x', 501),
            "The reason can have at most 500 characters. This one has 501.");

        var reason = new string('x', 500);
        await _calls.DecideAsync("L0005", action, $"  {reason}  ");
        Assert.Equal(reason, (await _lots.LoadLotAsync("L0005")).Events.Last().Comment);
    }

    // L0001 is Completed, L0004 is InProcess, L0005 is Waiting.
    [Theory]
    [InlineData("L0001", DispositionAction.Scrap)]
    [InlineData("L0004", DispositionAction.Release)]
    [InlineData("L0005", DispositionAction.Scrap)]
    public async Task R6_LotThatIsNotOnHold_IsRefusedAndSavesNothing(string lotNumber, DispositionAction action)
    {
        await AssertRefusedAsync(lotNumber, action, "Checked",
            $"{lotNumber} is not on hold, so there is nothing to decide.");
    }

    // R6: what is scrapped stays scrapped.
    [Fact]
    public async Task R6_ScrappedLot_CannotBeDecidedAgain()
    {
        await _calls.HoldAsync("L0005", HoldKind.Fail, 20);
        await _calls.DecideAsync("L0005", DispositionAction.Scrap, "Film is peeling");

        await AssertRefusedAsync("L0005", DispositionAction.Release, "Changed my mind",
            "L0005 is not on hold, so there is nothing to decide.");
    }

    [Fact]
    public async Task R6_UnknownLot_IsRefused()
    {
        var exception = await Assert.ThrowsAsync<DomainException>(
            () => _calls.DecideAsync("L9999", DispositionAction.Release, "Checked", rowVersion: []));

        Assert.Equal("There is no lot L9999.", exception.Message);
    }

    // R6, Q18: rework is tested in DispositionServiceTests. Only the pending request of this lot is
    // closed, not the one of another lot.
    [Theory]
    [InlineData(DispositionAction.Release)]
    [InlineData(DispositionAction.Scrap)]
    public async Task R6_Q18_DirectDecision_RejectsOnlyThePendingRequestOfThisLot(DispositionAction action)
    {
        await _calls.HoldAsync("L0005", HoldKind.Fail, 20);
        await _calls.HoldAsync("L0003", HoldKind.Containment, 30);
        var ownRequest = await _calls.RequestAsync("L0005", DispositionAction.Release);
        var otherRequest = await _calls.RequestAsync("L0003", DispositionAction.Release);
        var start = DateTime.UtcNow;

        await _calls.DecideAsync("L0005", action, "Decided directly");

        var closed = await _calls.LoadRequestAsync(ownRequest);
        Assert.Equal(RequestStatus.Rejected, closed.Status);
        Assert.Equal("eng.tan", closed.DecidedBy);
        Assert.InRange(closed.DecidedAt!.Value, start, DateTime.UtcNow);

        var open = await _calls.LoadRequestAsync(otherRequest);
        Assert.Equal(RequestStatus.Pending, open.Status);
        Assert.Null(open.DecidedBy);
        Assert.Null(open.DecidedAt);
    }

    // R6, R7: a refused decision does not even try to save.
    private async Task AssertRefusedAsync(string lotNumber, DispositionAction action, string reason, string message)
    {
        var before = await _lots.ReadEverythingAsync();
        var probe = new SaveProbe();

        var exception = await Assert.ThrowsAsync<DomainException>(
            () => _calls.DecideAsync(lotNumber, action, reason, probe: probe));

        Assert.Equal(message, exception.Message);
        Assert.Equal(0, probe.SaveCount);
        Assert.Equal(before, await _lots.ReadEverythingAsync());
    }

    private async Task<int> GetSequenceAsync(int? routeStepId)
    {
        await using var db = database.CreateContext();
        return (await db.RouteSteps.FindAsync(routeStepId))!.Sequence;
    }
}
