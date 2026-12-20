using Microsoft.EntityFrameworkCore;
using MiniMes.Web.Data;
using MiniMes.Web.Domain;
using MiniMes.Web.Services;

namespace MiniMes.Tests;

// Short calls for the tests of decisions, requests and clearing a machine. Like LotServiceCalls,
// every call has its own DbContext, and every read uses a fresh one.
public class DispositionCalls(MesTestDatabase database)
{
    public const string ChangedBySomeoneElse = "This lot was changed by someone else. Reload and try again.";

    public static readonly Actor Engineer = new("eng.tan", UserRole.Engineer, EventSource.Web);
    public static readonly Actor Assistant = new("ai-assistant", UserRole.Assistant, EventSource.Mcp);

    private readonly LotServiceCalls _calls = new(database);

    // Puts a seeded lot on hold without running it there. Manual and alarm holds have no service
    // method before Tasks 06 and 07, but their decisions (R6) must already work.
    public async Task HoldAsync(string lotNumber, HoldKind kind, int stepSequence, int reworkCount = 0)
    {
        await using var db = database.CreateContext();
        var lot = await db.Lots.SingleAsync(l => l.LotNumber == lotNumber);
        lot.Status = LotStatus.OnHold;
        lot.HoldKind = kind;
        lot.HoldReason = "Set by the test";
        lot.CurrentStepId = (await db.RouteSteps.SingleAsync(s => s.Sequence == stepSequence)).Id;
        lot.CurrentEquipmentId = null;
        lot.CurrentRecipeVersionId = null;
        lot.ReworkCount = reworkCount;
        await db.SaveChangesAsync();
    }

    // A request that the service itself would refuse to create.
    public async Task<int> InsertPendingRequestAsync(string lotNumber, DispositionAction action)
    {
        await using var db = database.CreateContext();
        var request = new DispositionRequest
        {
            Lot = await db.Lots.SingleAsync(l => l.LotNumber == lotNumber),
            RequestedAction = action,
            Reason = "Inserted by the test",
            RequestedBy = "ai-assistant",
            Source = EventSource.Mcp,
            Status = RequestStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };
        db.DispositionRequests.Add(request);
        await db.SaveChangesAsync();
        return request.Id;
    }

    // Without a rowVersion these use the current one, like a page that was just loaded.
    public async Task DecideAsync(
        string lotNumber, DispositionAction action, string reason,
        Actor? actor = null, byte[]? rowVersion = null, SaveProbe? probe = null)
    {
        rowVersion ??= await GetRowVersionAsync(lotNumber);
        await using var db = CreateContext(probe);
        await new LotService(db, new RecordingGateway()).DecideAsync(lotNumber, action, reason, rowVersion, actor ?? Engineer);
    }

    public async Task<int> RequestAsync(
        string lotNumber, DispositionAction action, string reason = "Looks fine",
        Actor? actor = null, SaveProbe? probe = null)
    {
        await using var db = CreateContext(probe);
        var request = await new LotService(db, new RecordingGateway()).RequestDispositionAsync(lotNumber, action, reason, actor ?? Assistant);
        return request.Id;
    }

    public async Task ApproveAsync(int requestId, string lotNumber, Actor? actor = null, SaveProbe? probe = null)
    {
        var rowVersion = await GetRowVersionAsync(lotNumber);
        await using var db = CreateContext(probe);
        await new LotService(db, new RecordingGateway()).ApproveRequestAsync(requestId, rowVersion, actor ?? Engineer);
    }

    public async Task RejectAsync(int requestId, string lotNumber, Actor? actor = null, SaveProbe? probe = null)
    {
        var rowVersion = await GetRowVersionAsync(lotNumber);
        await using var db = CreateContext(probe);
        await new LotService(db, new RecordingGateway()).RejectRequestAsync(requestId, rowVersion, actor ?? Engineer);
    }

    public async Task ClearAsync(string machineCode, string comment, Actor? actor = null, SaveProbe? probe = null)
    {
        await using var db = CreateContext(probe);
        await new LotService(db, new RecordingGateway()).ClearMachineAsync(machineCode, comment, actor ?? Engineer);
    }

    public async Task<DispositionRequest> LoadRequestAsync(int requestId)
    {
        await using var db = database.CreateContext();
        return await db.DispositionRequests.SingleAsync(r => r.Id == requestId);
    }

    private async Task<byte[]> GetRowVersionAsync(string lotNumber)
    {
        return (await _calls.LoadLotAsync(lotNumber)).RowVersion;
    }

    private MesDbContext CreateContext(SaveProbe? probe)
    {
        return probe is null ? database.CreateContext() : _calls.CreateContext(probe);
    }
}
