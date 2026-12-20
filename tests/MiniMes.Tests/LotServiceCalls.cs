using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MiniMes.Web.Data;
using MiniMes.Web.Domain;
using MiniMes.Web.Equipment;
using MiniMes.Web.Services;

namespace MiniMes.Tests;

// Short calls to LotService for the database tests. Every call has its own DbContext, like a
// separate web request, and every read uses a fresh one, so it sees only what was really saved.
public class LotServiceCalls(MesTestDatabase database)
{
    public static readonly Actor Operator = new("op.lim", UserRole.Operator, EventSource.Web);

    public async Task<string> CreateLotAsync(int waferCount, Actor? actor = null)
    {
        await using var db = database.CreateContext();
        var lot = await new LotService(db, new RecordingGateway()).CreateLotAsync(waferCount, actor ?? Operator);
        return lot.LotNumber;
    }

    // Uses the lot's current RowVersion, like a page that was just loaded.
    public async Task TrackInAsync(string lotNumber, int stepSequence, string machineCode, Actor? actor = null)
    {
        var rowVersion = (await LoadLotAsync(lotNumber)).RowVersion;
        await using var db = database.CreateContext();
        await new LotService(db, new RecordingGateway()).TrackInAsync(lotNumber, stepSequence, machineCode, rowVersion, actor ?? Operator);
    }

    // Without an actor, the track-out goes the way production allows (R3, Q13): the operator types the
    // value on a normal machine; a simulated machine (SPT-02) reports it in an S6F11, through the same
    // LotService method that the message handler calls. With an actor, it is always the typed track-out,
    // so a test can show who is refused there.
    public async Task<TrackOutOutcome> TrackOutAsync(
        string lotNumber, decimal measurement, Actor? actor = null, SaveProbe? probe = null)
    {
        var lot = await LoadLotAsync(lotNumber);
        await using var db = probe is null ? database.CreateContext() : CreateContext(probe);
        var service = new LotService(db, new RecordingGateway());

        if (actor is null && lot.CurrentEquipment is { IsSimulated: true } machine)
        {
            var report = SecsMessage.ProcessComplete(machine.Code, lot.Id, lot.LotNumber, measurement);
            var machineActor = new Actor(machine.Code, UserRole.Equipment, EventSource.Equipment);

            // Null would mean the report changed nothing; a test that tracks out expects a track-out.
            return await service.ReportProcessCompleteAsync(report, machineActor)
                ?? throw new InvalidOperationException($"{lotNumber} was not in process on {machine.Code}.");
        }

        return await service.TrackOutAsync(lotNumber, measurement, lot.RowVersion, actor ?? Operator);
    }

    public async Task RunStepAsync(string lotNumber, int stepSequence, string machineCode, decimal measurement)
    {
        await TrackInAsync(lotNumber, stepSequence, machineCode);
        await TrackOutAsync(lotNumber, measurement);
    }

    public async Task<Lot> LoadLotAsync(string lotNumber)
    {
        await using var db = database.CreateContext();
        return await db.Lots
            .Include(l => l.CurrentStep)
            .Include(l => l.CurrentEquipment)
            .Include(l => l.CurrentRecipeVersion)
            .Include(l => l.Events.OrderBy(e => e.Id))
            .SingleAsync(l => l.LotNumber == lotNumber);
    }

    public async Task<Equipment> LoadMachineAsync(string code)
    {
        await using var db = database.CreateContext();
        return await db.Equipment.Include(e => e.Events).SingleAsync(e => e.Code == code);
    }

    public MesDbContext CreateContext(SaveProbe probe)
    {
        using var db = database.CreateContext();
        var options = new DbContextOptionsBuilder<MesDbContext>()
            .UseSqlServer(db.Database.GetConnectionString())
            .AddInterceptors(probe)
            .Options;
        return new MesDbContext(options);
    }

    // Every column of every table that an action on a lot can change. Two equal texts mean that
    // nothing was saved in between, not even a RowVersion.
    public async Task<string> ReadEverythingAsync()
    {
        await using var db = database.CreateContext();
        return string.Join(Environment.NewLine,
            JsonSerializer.Serialize(await db.Lots.AsNoTracking().OrderBy(l => l.Id).ToListAsync()),
            JsonSerializer.Serialize(await db.LotEvents.AsNoTracking().OrderBy(e => e.Id).ToListAsync()),
            JsonSerializer.Serialize(await db.Equipment.AsNoTracking().OrderBy(e => e.Id).ToListAsync()),
            JsonSerializer.Serialize(await db.EquipmentEvents.AsNoTracking().OrderBy(e => e.Id).ToListAsync()),
            JsonSerializer.Serialize(await db.EquipmentMessages.AsNoTracking().OrderBy(m => m.Id).ToListAsync()),
            JsonSerializer.Serialize(await db.DispositionRequests.AsNoTracking().OrderBy(r => r.Id).ToListAsync()));
    }
}
