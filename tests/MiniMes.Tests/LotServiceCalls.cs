using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MiniMes.Web.Data;
using MiniMes.Web.Domain;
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
        var lot = await new LotService(db).CreateLotAsync(waferCount, actor ?? Operator);
        return lot.LotNumber;
    }

    // Uses the lot's current RowVersion, like a page that was just loaded.
    public async Task TrackInAsync(string lotNumber, int stepSequence, string machineCode, Actor? actor = null)
    {
        var rowVersion = (await LoadLotAsync(lotNumber)).RowVersion;
        await using var db = database.CreateContext();
        await new LotService(db).TrackInAsync(lotNumber, stepSequence, machineCode, rowVersion, actor ?? Operator);
    }

    public async Task<TrackOutOutcome> TrackOutAsync(
        string lotNumber, decimal measurement, Actor? actor = null, SaveProbe? probe = null)
    {
        var rowVersion = (await LoadLotAsync(lotNumber)).RowVersion;
        await using var db = probe is null ? database.CreateContext() : CreateContext(probe);
        return await new LotService(db).TrackOutAsync(lotNumber, measurement, rowVersion, actor ?? Operator);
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
