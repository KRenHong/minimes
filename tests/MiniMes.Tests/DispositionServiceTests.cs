using Microsoft.EntityFrameworkCore;
using MiniMes.Web.Domain;
using MiniMes.Web.Services;

namespace MiniMes.Tests;

// Decisions, requests and clearing a machine through LotService, against the real test database.
// Every call has its own DbContext, like a separate web request.
[Collection(DatabaseCollection.Name)]
public class DispositionServiceTests(MesTestDatabase database) : IAsyncLifetime
{
    private const string ChangedBySomeoneElse = "This lot was changed by someone else. Reload and try again.";

    private static readonly Actor Engineer = new("eng.tan", UserRole.Engineer, EventSource.Web);
    private static readonly Actor Assistant = new("ai-assistant", UserRole.Assistant, EventSource.Mcp);

    private readonly LotServiceCalls _calls = new(database);

    public Task InitializeAsync()
    {
        return database.ResetAsync();
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    // R7, the test from PLAN.md: two people load the same lot, and both save.
    [Fact]
    public async Task R7_SameLotInTwoDbContexts_TheSecondSaveGivesTheMessage()
    {
        await using var first = database.CreateContext();
        await using var second = database.CreateContext();
        var lotInFirst = await first.Lots.SingleAsync(l => l.LotNumber == "L0005");
        var lotInSecond = await second.Lots.SingleAsync(l => l.LotNumber == "L0005");

        await new LotService(first, new RecordingGateway()).TrackInAsync("L0005", 10, "SPT-01", lotInFirst.RowVersion, LotServiceCalls.Operator);
        var exception = await Assert.ThrowsAsync<DomainException>(() => new LotService(second, new RecordingGateway()).TrackInAsync(
            "L0005", 10, "SPT-01", lotInSecond.RowVersion, Engineer));

        Assert.Equal(ChangedBySomeoneElse, exception.Message);
        var lot = await _calls.LoadLotAsync("L0005");
        Assert.Equal("op.lim", Assert.Single(lot.Events, e => e.Type == LotEventType.TrackIn).UserName);
    }

    // If the service did not load all route steps, the lot would be Completed here.
    [Fact]
    public async Task R6_ReleaseAfterAFail_MovesToTheNextStep()
    {
        await FailL0005OnSpt02Async();

        var outcome = await DecideAsync("L0005", DispositionAction.Release, "Customer accepts it");

        Assert.Equal(HoldKind.Fail, outcome.HoldKind);
        var lot = await _calls.LoadLotAsync("L0005");
        Assert.Equal(LotStatus.Waiting, lot.Status);
        Assert.Equal(30, lot.CurrentStep?.Sequence);
        Assert.Equal(HoldKind.None, lot.HoldKind);
        Assert.Null(lot.HoldReason);

        var release = lot.Events.Last();
        Assert.Equal(LotEventType.Release, release.Type);
        Assert.Equal("eng.tan", release.UserName);
        Assert.Equal("Customer accepts it", release.Comment);
    }

    [Fact]
    public async Task R6_ReleaseAfterContainment_StaysAtTheStep_AndReworkIsRefused()
    {
        await FailL0005OnSpt02Async();

        var exception = await Assert.ThrowsAsync<DomainException>(
            () => DecideAsync("L0003", DispositionAction.Rework, "Again"));
        await DecideAsync("L0003", DispositionAction.Release, "Measured again");

        Assert.Equal("L0003 cannot be reworked. Rework is only for a lot with a failed measurement.", exception.Message);
        var lot = await _calls.LoadLotAsync("L0003");
        Assert.Equal(LotStatus.Waiting, lot.Status);
        Assert.Equal(30, lot.CurrentStep?.Sequence);
    }

    [Fact]
    public async Task R6_Scrap_SavesTheLotWithoutAStep()
    {
        await FailL0005OnSpt02Async();

        await DecideAsync("L0005", DispositionAction.Scrap, "Film is peeling");

        var lot = await _calls.LoadLotAsync("L0005");
        Assert.Equal(LotStatus.Scrapped, lot.Status);
        Assert.Null(lot.CurrentStepId);
    }

    // R6: the request was made in another DbContext, so the service must load it itself.
    [Fact]
    public async Task R6_DirectDecision_ClosesThePendingRequestAsRejected()
    {
        await FailL0005OnSpt02Async();
        await RequestAsync("L0005", DispositionAction.Release);

        await DecideAsync("L0005", DispositionAction.Rework, "Strip and deposit again");

        var request = await LoadOnlyRequestAsync();
        Assert.Equal(RequestStatus.Rejected, request.Status);
        Assert.Equal("eng.tan", request.DecidedBy);
        Assert.NotNull(request.DecidedAt);
        Assert.Equal(1, (await _calls.LoadLotAsync("L0005")).ReworkCount);
    }

    [Fact]
    public async Task R6_ReasonOver500Characters_GivesAClearMessageAndSavesNothing()
    {
        await FailL0005OnSpt02Async();
        var before = await _calls.ReadEverythingAsync();

        var exception = await Assert.ThrowsAsync<DomainException>(
            () => DecideAsync("L0005", DispositionAction.Scrap, new string('x', 501)));

        Assert.Equal("The reason can have at most 500 characters. This one has 501.", exception.Message);
        Assert.Equal(before, await _calls.ReadEverythingAsync());

        // 500 fits the column.
        await DecideAsync("L0005", DispositionAction.Scrap, new string('x', 500));
        Assert.Equal(500, (await _calls.LoadLotAsync("L0005")).Events.Last().Comment?.Length);
    }

    [Fact]
    public async Task R11_Approve_RunsTheActionAndRecordsWhoDecided()
    {
        await FailL0005OnSpt02Async();
        var requestId = await RequestAsync("L0003", DispositionAction.Release);

        await ApproveAsync(requestId, await GetRowVersionAsync("L0003"));

        var request = await LoadOnlyRequestAsync();
        Assert.Equal(RequestStatus.Approved, request.Status);
        Assert.Equal("eng.tan", request.DecidedBy);

        var lot = await _calls.LoadLotAsync("L0003");
        Assert.Equal(LotStatus.Waiting, lot.Status);
        Assert.Equal(30, lot.CurrentStep?.Sequence);
        Assert.Equal(LotEventType.DispositionRequested, lot.Events[^2].Type);
        Assert.Equal("ai-assistant", lot.Events[^2].UserName);
        Assert.Equal(EventSource.Mcp, lot.Events[^2].Source);
        Assert.Equal(LotEventType.Release, lot.Events[^1].Type);
        Assert.Equal($"Approved AI request #{requestId}", lot.Events[^1].Comment);
        Assert.Equal(EventSource.Web, lot.Events[^1].Source);
    }

    [Fact]
    public async Task R11_Reject_KeepsTheLotOnHold_AndANewRequestIsPossible()
    {
        await FailL0005OnSpt02Async();
        var requestId = await RequestAsync("L0003", DispositionAction.Release);

        await RejectAsync(requestId, await GetRowVersionAsync("L0003"));

        Assert.Equal(RequestStatus.Rejected, (await LoadOnlyRequestAsync()).Status);
        var lot = await _calls.LoadLotAsync("L0003");
        Assert.Equal(LotStatus.OnHold, lot.Status);
        Assert.Equal(HoldKind.Containment, lot.HoldKind);
        Assert.Equal(LotEventType.DispositionRejected, lot.Events.Last().Type);
        Assert.Equal($"Request #{requestId} rejected", lot.Events.Last().Comment);

        await RequestAsync("L0003", DispositionAction.Release);
    }

    // R7: the lot is still on hold with the same request, so only the RowVersion can stop these.
    // Rejecting changes no column of the lot, which makes it the easiest one to get wrong.
    [Theory]
    [InlineData("decide")]
    [InlineData("approve")]
    [InlineData("reject")]
    public async Task R7_OldRowVersion_GivesTheMessageAndSavesNothing(string action)
    {
        await FailL0005OnSpt02Async();
        var requestId = await RequestAsync("L0003", DispositionAction.Release);
        var oldRowVersion = await GetRowVersionAsync("L0003");
        await ChangeWaferCountAsync("L0003");
        var before = await _calls.ReadEverythingAsync();

        var exception = await Assert.ThrowsAsync<DomainException>(() => action switch
        {
            "decide" => DecideAsync("L0003", DispositionAction.Release, "Checked", rowVersion: oldRowVersion),
            "approve" => ApproveAsync(requestId, oldRowVersion),
            _ => RejectAsync(requestId, oldRowVersion)
        });

        Assert.Equal(ChangedBySomeoneElse, exception.Message);
        Assert.Equal(before, await _calls.ReadEverythingAsync());
    }

    // R10: the engineer decides between the load and the save of the request. Without the check, a
    // lot that is no longer on hold would keep a pending request.
    [Fact]
    public async Task R10_Request_LotReleasedAtTheSameMoment_IsRefused()
    {
        await FailL0005OnSpt02Async();
        var probe = new SaveProbe(beforeSave: () => DecideAsync("L0003", DispositionAction.Release, "Checked"));

        var exception = await Assert.ThrowsAsync<DomainException>(
            () => RequestAsync("L0003", DispositionAction.Release, probe));

        Assert.Equal(ChangedBySomeoneElse, exception.Message);
        await using var db = database.CreateContext();
        Assert.False(await db.DispositionRequests.AnyAsync());
    }

    [Fact]
    public async Task R10_TwoRequestsAtTheSameMoment_OnlyOneIsSaved()
    {
        await FailL0005OnSpt02Async();
        var probe = new SaveProbe(beforeSave: () => RequestAsync("L0003", DispositionAction.Release));

        await Assert.ThrowsAsync<DomainException>(() => RequestAsync("L0003", DispositionAction.Release, probe));

        await LoadOnlyRequestAsync();
    }

    [Fact]
    public async Task R12_Clear_SavesTheEvent_AndTheMachineRunsAgain()
    {
        await FailL0005OnSpt02Async();

        await ClearAsync("SPT-02", "Target replaced", Engineer);

        var machine = await _calls.LoadMachineAsync("SPT-02");
        Assert.False(machine.NeedsCheck);
        var cleared = machine.Events.OrderBy(e => e.Id).Last();
        Assert.Equal(EquipmentEventType.Cleared, cleared.Type);
        Assert.Equal("eng.tan", cleared.UserName);
        Assert.Equal("Target replaced", cleared.Comment);

        await DecideAsync("L0005", DispositionAction.Rework, "Strip and deposit again");
        await _calls.TrackInAsync("L0005", 20, "SPT-02");
    }

    // R9 and R10. The messages for an operator are the ones from the prototype.
    [Theory]
    [InlineData(UserRole.Operator)]
    [InlineData(UserRole.Equipment)]
    [InlineData(UserRole.Assistant)]
    public async Task R9_OnlyAnEngineerMayDecideAnswerOrClear(UserRole role)
    {
        await FailL0005OnSpt02Async();
        var requestId = await RequestAsync("L0003", DispositionAction.Release);
        var rowVersion = await GetRowVersionAsync("L0003");
        var before = await _calls.ReadEverythingAsync();
        var actor = new Actor("someone", role, EventSource.Web);

        var decide = await Assert.ThrowsAsync<DomainException>(
            () => DecideAsync("L0003", DispositionAction.Release, "Checked", actor));
        var approve = await Assert.ThrowsAsync<DomainException>(() => ApproveAsync(requestId, rowVersion, actor));
        var reject = await Assert.ThrowsAsync<DomainException>(() => RejectAsync(requestId, rowVersion, actor));
        var clear = await Assert.ThrowsAsync<DomainException>(() => ClearAsync("SPT-02", "Checked", actor));

        Assert.Equal("Only an engineer can release, rework or scrap a held lot. Switch the role at the top right.", decide.Message);
        Assert.Equal("Only an engineer can approve an AI request. Switch the role at the top right.", approve.Message);
        Assert.Equal("Only an engineer can reject an AI request. Switch the role at the top right.", reject.Message);
        Assert.Equal("Only an engineer can clear a machine. Switch the role at the top right.", clear.Message);
        Assert.Equal(before, await _calls.ReadEverythingAsync());
    }

    private async Task FailL0005OnSpt02Async()
    {
        await _calls.RunStepAsync("L0005", 10, "SPT-01", 200m);
        await _calls.RunStepAsync("L0005", 20, "SPT-02", 1030m);
    }

    // Without a rowVersion it uses the current one, like a page that was just loaded.
    private async Task<DispositionOutcome> DecideAsync(
        string lotNumber, DispositionAction action, string reason, Actor? actor = null, byte[]? rowVersion = null)
    {
        rowVersion ??= await GetRowVersionAsync(lotNumber);
        await using var db = database.CreateContext();
        return await new LotService(db, new RecordingGateway()).DecideAsync(lotNumber, action, reason, rowVersion, actor ?? Engineer);
    }

    private async Task<int> RequestAsync(string lotNumber, DispositionAction action, SaveProbe? probe = null)
    {
        await using var db = probe is null ? database.CreateContext() : _calls.CreateContext(probe);
        var request = await new LotService(db, new RecordingGateway()).RequestDispositionAsync(lotNumber, action, "Looks fine", Assistant);
        return request.Id;
    }

    private async Task ApproveAsync(int requestId, byte[] rowVersion, Actor? actor = null)
    {
        await using var db = database.CreateContext();
        await new LotService(db, new RecordingGateway()).ApproveRequestAsync(requestId, rowVersion, actor ?? Engineer);
    }

    private async Task RejectAsync(int requestId, byte[] rowVersion, Actor? actor = null)
    {
        await using var db = database.CreateContext();
        await new LotService(db, new RecordingGateway()).RejectRequestAsync(requestId, rowVersion, actor ?? Engineer);
    }

    private async Task ClearAsync(string machineCode, string comment, Actor actor)
    {
        await using var db = database.CreateContext();
        await new LotService(db, new RecordingGateway()).ClearMachineAsync(machineCode, comment, actor);
    }

    private async Task<byte[]> GetRowVersionAsync(string lotNumber)
    {
        return (await _calls.LoadLotAsync(lotNumber)).RowVersion;
    }

    private async Task<DispositionRequest> LoadOnlyRequestAsync()
    {
        await using var db = database.CreateContext();
        return await db.DispositionRequests.SingleAsync();
    }

    // Any update gives the row a new RowVersion.
    private async Task ChangeWaferCountAsync(string lotNumber)
    {
        await using var db = database.CreateContext();
        var lot = await db.Lots.SingleAsync(l => l.LotNumber == lotNumber);
        lot.WaferCount--;
        await db.SaveChangesAsync();
    }
}
