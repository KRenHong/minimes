using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using MiniMes.Web.Data;
using MiniMes.Web.Domain;

namespace MiniMes.Web.Services;

// Every write method works the same way: check the role, load, let the domain apply its rules,
// save once. The rules themselves are in the Domain folder.
public class LotService(MesDbContext db)
{
    // SQL Server's error number for "Cannot insert duplicate key row ... with unique index".
    private const int DuplicateKeyError = 2601;

    public async Task<Lot> CreateLotAsync(int waferCount, Actor actor)
    {
        CheckRole(actor, "create a lot", UserRole.Operator, UserRole.Engineer);

        // The demo has one product, so it has one route.
        var route = await db.Routes.Include(r => r.Steps).SingleAsync();

        // R1: the numbers have the same length, so sorting them as text gives the highest one.
        var lastLotNumber = await db.Lots
            .OrderByDescending(l => l.LotNumber)
            .Select(l => l.LotNumber)
            .FirstOrDefaultAsync();

        var lot = Lot.Create(
            Lot.GetNextLotNumber(lastLotNumber), waferCount, route, actor.UserName, actor.Source, DateTime.UtcNow);
        db.Lots.Add(lot);

        try
        {
            await SaveAsync();
        }
        catch (DbUpdateException exception) when (IsDuplicateKey(exception))
        {
            // R1: two people can read the same last number. The unique index stops the second one.
            throw new DomainException("Another lot was created at the same moment. Try again.");
        }

        return lot;
    }

    public async Task TrackInAsync(string lotNumber, int stepSequence, string machineCode, byte[] rowVersion, Actor actor)
    {
        CheckRole(actor, "track a lot in", UserRole.Operator, UserRole.Engineer);

        var lot = await LoadLotAsync(lotNumber, rowVersion);
        var machine = await db.Equipment
            .Include(e => e.Qualifications)
            .SingleOrDefaultAsync(e => e.Code == machineCode)
            ?? throw new DomainException($"There is no machine {machineCode}.");

        lot.TrackIn(stepSequence, machine, actor.UserName, actor.Source, DateTime.UtcNow);
        await SaveAsync();
    }

    public async Task<TrackOutOutcome> TrackOutAsync(string lotNumber, decimal measurement, byte[] rowVersion, Actor actor)
    {
        CheckRole(actor, "track a lot out", UserRole.Operator, UserRole.Engineer, UserRole.Equipment);

        var lot = await LoadLotAsync(lotNumber, rowVersion);

        var route = await LoadRouteAsync(lot);

        // Read now, because tracking out takes the lot off the machine.
        var machine = lot.CurrentEquipment;
        var utcNow = DateTime.UtcNow;

        var result = lot.TrackOut(measurement, route, actor.UserName, actor.Source, utcNow);

        // The "!" says machine is not null: TrackOut has just refused every lot without a machine.
        var heldLotNumbers = result == MeasurementResult.Fail
            ? await HoldOtherLotsAsync(lot, machine!, utcNow)
            : [];

        // R7: one save for the lot, its events, the contained lots and the blocked machine.
        await SaveAsync();
        return new TrackOutOutcome(result, lot, machine!.Code, heldLotNumbers);
    }

    // R6: an engineer releases, reworks or scraps a held lot.
    public async Task<DispositionOutcome> DecideAsync(
        string lotNumber, DispositionAction action, string reason, byte[] rowVersion, Actor actor)
    {
        CheckEngineer(actor, "release, rework or scrap a held lot");

        var lot = await LoadLotWithRequestsAsync(lotNumber, rowVersion);
        var route = await LoadRouteAsync(lot);

        // Read now, because the decision ends the hold.
        var holdKind = lot.HoldKind;

        lot.Decide(action, reason, route, actor.UserName, actor.Source, DateTime.UtcNow);
        await SaveAsync();
        return new DispositionOutcome(action, holdKind, lot);
    }

    // R10: the AI assistant can only ask. Engineers do not need a request: they decide directly.
    // There is no rowVersion parameter, because a request does not come from a page that shows
    // the lot.
    public async Task<DispositionRequest> RequestDispositionAsync(
        string lotNumber, DispositionAction action, string reason, Actor actor)
    {
        CheckRole(actor, "request a disposition", UserRole.Assistant);

        var lot = await LoadLotWithRequestsAsync(lotNumber, rowVersion: null);
        var request = lot.RequestDisposition(action, reason, actor.UserName, actor.Source, DateTime.UtcNow);
        CompareRowVersionOnSave(lot);

        try
        {
            await SaveAsync();
        }
        catch (DbUpdateException exception) when (IsDuplicateKey(exception))
        {
            // R10: two requests at the same moment. The unique index allows one pending per lot.
            throw new DomainException($"{lotNumber} already has a request that waits for an engineer.");
        }

        return request;
    }

    // R11: approving does what the request asks for.
    public async Task<DispositionOutcome> ApproveRequestAsync(int requestId, byte[] rowVersion, Actor actor)
    {
        CheckEngineer(actor, "approve an AI request");

        var lot = await LoadLotWithRequestsAsync(await GetLotNumberAsync(requestId), rowVersion);
        var request = lot.DispositionRequests.Single(r => r.Id == requestId);
        var route = await LoadRouteAsync(lot);
        var holdKind = lot.HoldKind;

        lot.ApproveRequest(request, route, actor.UserName, actor.Source, DateTime.UtcNow);
        await SaveAsync();
        return new DispositionOutcome(request.RequestedAction, holdKind, lot);
    }

    // R11: the lot stays on hold.
    public async Task<DispositionRequest> RejectRequestAsync(int requestId, byte[] rowVersion, Actor actor)
    {
        CheckEngineer(actor, "reject an AI request");

        var lot = await LoadLotWithRequestsAsync(await GetLotNumberAsync(requestId), rowVersion);
        var request = lot.DispositionRequests.Single(r => r.Id == requestId);

        lot.RejectRequest(request, actor.UserName, actor.Source, DateTime.UtcNow);
        CompareRowVersionOnSave(lot);
        await SaveAsync();
        return request;
    }

    // R12: an engineer checked the machine.
    public async Task ClearMachineAsync(string machineCode, string comment, Actor actor)
    {
        CheckEngineer(actor, "clear a machine");

        var machine = await db.Equipment.SingleOrDefaultAsync(e => e.Code == machineCode)
            ?? throw new DomainException($"There is no machine {machineCode}.");

        machine.Clear(comment, actor.UserName, DateTime.UtcNow);
        await SaveAsync();
    }

    // For the Lots page. AsNoTracking: these are only shown, so EF Core need not watch them.
    public async Task<List<Lot>> GetLotsAsync()
    {
        return await db.Lots
            .AsNoTracking()
            .Include(l => l.CurrentStep)
            .Include(l => l.CurrentEquipment)
            .Include(l => l.CurrentRecipeVersion!.Recipe)
            .OrderByDescending(l => l.LotNumber)
            .ToListAsync();
    }

    // For the Holds page: the held lots, each with its pending request if it has one. The Where
    // inside Include filters the requests that are loaded, not the lots.
    public async Task<List<Lot>> GetHeldLotsAsync()
    {
        return await db.Lots
            .AsNoTracking()
            .Include(l => l.CurrentStep)
            .Include(l => l.DispositionRequests.Where(r => r.Status == RequestStatus.Pending))
            .Where(l => l.Status == LotStatus.OnHold)
            .OrderBy(l => l.LotNumber)
            .ToListAsync();
    }

    // Null when there is no such lot.
    public async Task<LotHistory?> GetLotHistoryAsync(string lotNumber)
    {
        // R8: events are only ever added, so their Id is their order.
        var lot = await db.Lots
            .AsNoTracking()
            .Include(l => l.CurrentStep)

            // The events are loaded once. The Include is written twice because each ThenInclude
            // follows one path: event to step, and event to machine.
            .Include(l => l.Events.OrderBy(e => e.Id)).ThenInclude(e => e.RouteStep)
            .Include(l => l.Events.OrderBy(e => e.Id)).ThenInclude(e => e.Equipment)
            .SingleOrDefaultAsync(l => l.LotNumber == lotNumber);

        if (lot is null)
        {
            return null;
        }

        var versionIds = lot.Events.Select(e => e.RecipeVersionId).Distinct().ToList();
        var units = await db.RecipeVersions
            .Where(v => versionIds.Contains(v.Id))
            .ToDictionaryAsync(v => v.Id, v => v.Unit);
        return new LotHistory(lot, units);
    }

    // AsSplitQuery: one query per list. A single query would repeat every version for every machine.
    public async Task<Domain.Route> GetRouteAsync()
    {
        return await db.Routes
            .AsNoTracking()
            .AsSplitQuery()
            .Include(r => r.Steps).ThenInclude(s => s.Recipe.Versions)
            .Include(r => r.Steps).ThenInclude(s => s.Qualifications).ThenInclude(q => q.Equipment)
            .SingleAsync();
    }

    public async Task<List<Domain.Equipment>> GetMachinesAsync()
    {
        return await db.Equipment
            .AsNoTracking()
            .Include(e => e.Qualifications).ThenInclude(q => q.RouteStep)
            .OrderBy(e => e.Code)
            .ToListAsync();
    }

    // For the sidebar, so it runs on every page.
    public async Task<BadgeCounts> GetBadgeCountsAsync()
    {
        var heldLots = await db.Lots.CountAsync(l => l.Status == LotStatus.OnHold);
        var blockedMachines = await db.Equipment.CountAsync(e => e.NeedsCheck);
        return new BadgeCounts(heldLots, blockedMachines);
    }

    // R9: checked here and not only in the pages, so no other caller can go around it.
    private static void CheckRole(Actor actor, string action, params UserRole[] allowedRoles)
    {
        if (!allowedRoles.Contains(actor.Role))
        {
            throw new DomainException($"The role {actor.Role} is not allowed to {action}.");
        }
    }

    // R6, R11, R12: the actions that only an engineer may do.
    private static void CheckEngineer(Actor actor, string action)
    {
        if (actor.Role != UserRole.Engineer)
        {
            throw new DomainException($"Only an engineer can {action}. Switch the role at the top right.");
        }
    }

    private static bool IsDuplicateKey(DbUpdateException exception)
    {
        return exception.InnerException is SqlException { Number: DuplicateKeyError };
    }

    // Loads a lot with everything that the domain needs for a track-in or a track-out.
    // rowVersion is null only when the action does not come from a page that shows the lot.
    private async Task<Lot> LoadLotAsync(string lotNumber, byte[]? rowVersion)
    {
        var lot = await db.Lots
            .Include(l => l.CurrentStep!.Recipe.Versions)
            .Include(l => l.CurrentEquipment)
            .Include(l => l.CurrentRecipeVersion)
            .SingleOrDefaultAsync(l => l.LotNumber == lotNumber)
            ?? throw new DomainException($"There is no lot {lotNumber}.");

        // R7: rowVersion is what the user's page was drawn with. As the original value it becomes
        // "WHERE Id = ... AND RowVersion = ..." in the update. If the lot has changed since the
        // page was drawn, no row matches and the save fails.
        if (rowVersion is not null)
        {
            db.Entry(lot).Property(l => l.RowVersion).OriginalValue = rowVersion;
        }

        return lot;
    }

    // R6, R11: a decision also answers the lot's pending request, so the requests are loaded too.
    private async Task<Lot> LoadLotWithRequestsAsync(string lotNumber, byte[]? rowVersion)
    {
        var lot = await LoadLotAsync(lotNumber, rowVersion);
        await db.Entry(lot).Collection(l => l.DispositionRequests).LoadAsync();
        return lot;
    }

    // R4, R6: with all steps. With a step missing, a released lot could look finished too early.
    private async Task<Domain.Route> LoadRouteAsync(Lot lot)
    {
        return await db.Routes.Include(r => r.Steps).SingleAsync(r => r.ProductId == lot.ProductId);
    }

    private async Task<string> GetLotNumberAsync(int requestId)
    {
        return await db.DispositionRequests
            .Where(r => r.Id == requestId)
            .Select(r => r.Lot.LotNumber)
            .SingleOrDefaultAsync()
            ?? throw new DomainException($"There is no request #{requestId}.");
    }

    // R7: used for creating AND for rejecting a request. Neither changes a column of the lot, so
    // EF Core would not update the lot and never compare its RowVersion. Marking one column as
    // changed writes the same value again, with the comparison.
    // The update also gives the lot a new RowVersion, on purpose: an engineer who has an older form
    // open gets the R7 message and sees the new request, or its answer, before deciding.
    private void CompareRowVersionOnSave(Lot lot)
    {
        db.Entry(lot).Property(l => l.Status).IsModified = true;
    }

    // R5: asks every other active lot to hold itself if it ran on the failed machine. The domain
    // decides from the lot's history, so each lot needs all of its events, not a filtered part.
    private async Task<List<string>> HoldOtherLotsAsync(Lot failedLot, Domain.Equipment machine, DateTime utcNow)
    {
        var otherLots = await db.Lots
            .Include(l => l.Events)
            .Where(l => l.Id != failedLot.Id && (l.Status == LotStatus.Waiting || l.Status == LotStatus.InProcess))
            .OrderBy(l => l.LotNumber)
            .ToListAsync();

        var heldLotNumbers = new List<string>();
        foreach (var lot in otherLots)
        {
            if (lot.HoldForContainment(machine, failedLot.LotNumber, utcNow))
            {
                heldLotNumbers.Add(lot.LotNumber);
            }
        }

        return heldLotNumbers;
    }

    // R7: SaveChanges is one transaction, so either everything is stored or nothing.
    private async Task SaveAsync()
    {
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new DomainException("This lot was changed by someone else. Reload and try again.");
        }
    }
}
