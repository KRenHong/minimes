using Microsoft.EntityFrameworkCore;
using MiniMes.Web.Data;
using MiniMes.Web.Domain;
using MiniMes.Web.Services;

namespace MiniMes.Tests;

// R7 for the actions of Task 04: two people with the same held lot, and one save per action.
[Collection(DatabaseCollection.Name)]
public class DispositionConflictTests(MesTestDatabase database) : IAsyncLifetime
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

    // R7, the test from PLAN.md for two decisions: load in two DbContexts, save one, then the other.
    [Fact]
    public async Task R7_TwoDecisionsInTwoDbContexts_TheSecondGivesTheMessageAndSavesNothing()
    {
        await _calls.HoldAsync("L0005", HoldKind.Fail, 20);
        await using var first = database.CreateContext();
        await using var second = database.CreateContext();
        var lotInFirst = await first.Lots.SingleAsync(l => l.LotNumber == "L0005");
        var lotInSecond = await second.Lots.SingleAsync(l => l.LotNumber == "L0005");

        await new LotService(first, new RecordingGateway()).DecideAsync(
            "L0005", DispositionAction.Release, "First", lotInFirst.RowVersion, DispositionCalls.Engineer);
        var afterFirst = await _lots.ReadEverythingAsync();
        var exception = await Assert.ThrowsAsync<DomainException>(() => new LotService(second, new RecordingGateway()).DecideAsync(
            "L0005", DispositionAction.Scrap, "Second", lotInSecond.RowVersion, DispositionCalls.Engineer));

        Assert.Equal(DispositionCalls.ChangedBySomeoneElse, exception.Message);
        Assert.Equal(afterFirst, await _lots.ReadEverythingAsync());
    }

    // R7: the engineer's page was drawn before the AI asked. The request does not change the
    // status, so without a new RowVersion the engineer would reject a request he never saw.
    [Fact]
    public async Task R7_RequestSavedFirst_ADecisionFromTheOldDbContextGivesTheMessage()
    {
        await _calls.HoldAsync("L0005", HoldKind.Fail, 20);
        await using var first = database.CreateContext();
        await using var second = database.CreateContext();
        await first.Lots.SingleAsync(l => l.LotNumber == "L0005");
        var lotInSecond = await second.Lots.SingleAsync(l => l.LotNumber == "L0005");

        var request = await new LotService(first, new RecordingGateway()).RequestDispositionAsync(
            "L0005", DispositionAction.Release, "Looks fine", DispositionCalls.Assistant);
        var exception = await Assert.ThrowsAsync<DomainException>(() => new LotService(second, new RecordingGateway()).DecideAsync(
            "L0005", DispositionAction.Scrap, "Second", lotInSecond.RowVersion, DispositionCalls.Engineer));

        Assert.Equal(DispositionCalls.ChangedBySomeoneElse, exception.Message);
        Assert.Equal(LotStatus.OnHold, (await _lots.LoadLotAsync("L0005")).Status);
        Assert.Equal(RequestStatus.Pending, (await _calls.LoadRequestAsync(request.Id)).Status);
    }

    // R7, the other way round: the request was loaded before the decision was saved.
    [Fact]
    public async Task R7_DecisionSavedFirst_ARequestFromTheOldDbContextGivesTheMessage()
    {
        await _calls.HoldAsync("L0005", HoldKind.Fail, 20);
        await using var second = database.CreateContext();
        await second.Lots.SingleAsync(l => l.LotNumber == "L0005");

        await _calls.DecideAsync("L0005", DispositionAction.Scrap, "First");
        var afterFirst = await _lots.ReadEverythingAsync();
        var exception = await Assert.ThrowsAsync<DomainException>(() => new LotService(second, new RecordingGateway()).RequestDispositionAsync(
            "L0005", DispositionAction.Release, "Looks fine", DispositionCalls.Assistant));

        Assert.Equal(DispositionCalls.ChangedBySomeoneElse, exception.Message);
        Assert.Equal(afterFirst, await _lots.ReadEverythingAsync());
    }

    // R7: two engineers answer the same request at the same moment, so it is still pending for both.
    [Theory]
    [InlineData("approve")]
    [InlineData("reject")]
    public async Task R7_TwoAnswersAtTheSameMoment_OnlyTheFirstIsSaved(string secondAnswer)
    {
        await _calls.HoldAsync("L0005", HoldKind.Fail, 20);
        var requestId = await _calls.RequestAsync("L0005", DispositionAction.Release);
        var afterFirst = "";
        var probe = new SaveProbe(beforeSave: async () =>
        {
            // The other engineer does the opposite.
            if (secondAnswer == "approve")
            {
                await _calls.RejectAsync(requestId, "L0005");
            }
            else
            {
                await _calls.ApproveAsync(requestId, "L0005");
            }

            afterFirst = await _lots.ReadEverythingAsync();
        });

        var exception = await Assert.ThrowsAsync<DomainException>(() => secondAnswer == "approve"
            ? _calls.ApproveAsync(requestId, "L0005", probe: probe)
            : _calls.RejectAsync(requestId, "L0005", probe: probe));

        Assert.Equal(DispositionCalls.ChangedBySomeoneElse, exception.Message);
        Assert.Equal(afterFirst, await _lots.ReadEverythingAsync());
    }

    // R7: the lot, its events, the request and the machine event go into the database together.
    [Fact]
    public async Task R7_EachActionOfTask04_IsOneSave()
    {
        await _lots.RunStepAsync("L0005", 10, "SPT-01", 200m);
        await _lots.RunStepAsync("L0005", 20, "SPT-02", 1030m);

        var request = new SaveProbe();
        var requestId = await _calls.RequestAsync("L0003", DispositionAction.Release, probe: request);
        var reject = new SaveProbe();
        await _calls.RejectAsync(requestId, "L0003", probe: reject);

        var secondRequestId = await _calls.RequestAsync("L0003", DispositionAction.Release);
        var approve = new SaveProbe();
        await _calls.ApproveAsync(secondRequestId, "L0003", probe: approve);

        // This decision also closes a pending request.
        await _calls.RequestAsync("L0005", DispositionAction.Release);
        var decide = new SaveProbe();
        await _calls.DecideAsync("L0005", DispositionAction.Scrap, "Film is peeling", probe: decide);

        var clear = new SaveProbe();
        await _calls.ClearAsync("SPT-02", "Target replaced", probe: clear);

        Assert.Equal((1, 1, 1, 1, 1),
            (request.SaveCount, reject.SaveCount, approve.SaveCount, decide.SaveCount, clear.SaveCount));
    }

    // R8: after every action, all earlier rows of the three history tables are still the same.
    [Fact]
    public async Task R8_DecisionsRequestsAndClearing_OnlyAddHistory()
    {
        await _lots.RunStepAsync("L0005", 10, "SPT-01", 200m);
        await _lots.RunStepAsync("L0005", 20, "SPT-02", 1030m);
        var history = await ReadHistoryAsync();

        var requestId = await _calls.RequestAsync("L0005", DispositionAction.Release);
        history = await AssertOnlyAddedAsync(history, added: 1);

        await _calls.RejectAsync(requestId, "L0005");
        history = await AssertOnlyAddedAsync(history, added: 1);

        requestId = await _calls.RequestAsync("L0003", DispositionAction.Release);
        history = await AssertOnlyAddedAsync(history, added: 1);

        await _calls.ApproveAsync(requestId, "L0003");
        history = await AssertOnlyAddedAsync(history, added: 1);

        await _calls.DecideAsync("L0005", DispositionAction.Rework, "Strip and deposit again");
        history = await AssertOnlyAddedAsync(history, added: 1);

        await _calls.DecideAsync("L0004", DispositionAction.Scrap, "Film is peeling");
        history = await AssertOnlyAddedAsync(history, added: 1);

        await _calls.ClearAsync("SPT-02", "Target replaced");
        await AssertOnlyAddedAsync(history, added: 1);
    }

    private async Task<HashSet<string>> AssertOnlyAddedAsync(HashSet<string> before, int added)
    {
        var now = await ReadHistoryAsync();
        Assert.Empty(before.Except(now));
        Assert.Equal(before.Count + added, now.Count);
        return now;
    }

    // One text per row, with every column.
    private async Task<HashSet<string>> ReadHistoryAsync()
    {
        await using MesDbContext db = database.CreateContext();
        var lotEvents = await db.LotEvents.AsNoTracking().ToListAsync();
        var machineEvents = await db.EquipmentEvents.AsNoTracking().ToListAsync();
        var messages = await db.EquipmentMessages.AsNoTracking().ToListAsync();

        return lotEvents.Select(e => "lot " + System.Text.Json.JsonSerializer.Serialize(e))
            .Concat(machineEvents.Select(e => "machine " + System.Text.Json.JsonSerializer.Serialize(e)))
            .Concat(messages.Select(m => "message " + System.Text.Json.JsonSerializer.Serialize(m)))
            .ToHashSet();
    }
}
