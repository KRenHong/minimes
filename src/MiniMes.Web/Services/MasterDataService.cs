using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using MiniMes.Web.Data;
using MiniMes.Web.Domain;

namespace MiniMes.Web.Services;

// Changes to the route, the recipe versions and the machine qualification. Like LotService: check
// the role, load, let the domain apply its rules, save. The rules are in the Domain folder.
public class MasterDataService(MesDbContext db)
{
    // SQL Server's error numbers for a duplicate in a unique index (2601) and in a primary key (2627).
    private const int DuplicateIndexKeyError = 2601;
    private const int DuplicatePrimaryKeyError = 2627;

    // R17: a new step with its recipe and an active v1 (Q2).
    public async Task<RouteStep> AddStepAsync(NewStep newStep, Actor actor)
    {
        EngineerCheck.Require(actor, "add a step");

        // The demo has one product, so it has one route. Recipes are needed to compare names.
        var route = await db.Routes.Include(r => r.Steps).ThenInclude(s => s.Recipe).SingleAsync();
        var activeLotCount = await db.Lots.CountAsync(l => l.ProductId == route.ProductId
            && (l.Status == LotStatus.Waiting || l.Status == LotStatus.InProcess || l.Status == LotStatus.OnHold));

        var step = route.AddStep(newStep, activeLotCount, actor.UserName, DateTime.UtcNow);

        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException exception) when (IsDuplicateKey(exception))
        {
            // The unique index on (RouteId, Sequence) stops a second engineer with the same number.
            throw new DomainException($"Another engineer added step {newStep.Sequence} at the same moment. Reload the page and try again.");
        }

        return step;
    }

    // R17: always allowed, even with lots on the line.
    public async Task<RouteStep> RenameStepAsync(int stepSequence, string name, string shortName, Actor actor)
    {
        EngineerCheck.Require(actor, "rename a step");

        var step = await db.RouteSteps.SingleOrDefaultAsync(s => s.Sequence == stepSequence)
            ?? throw new DomainException($"There is no step {stepSequence}.");

        step.Rename(name, shortName);
        await db.SaveChangesAsync();
        return step;
    }

    // R15: "editing" a recipe makes a new, inactive version with the next number.
    public async Task<RecipeVersion> CreateVersionAsync(
        int stepSequence, decimal lsl, decimal lcl, decimal target, decimal ucl, decimal usl, Actor actor)
    {
        EngineerCheck.Require(actor, "create a recipe version");

        var recipe = await LoadRecipeAsync(stepSequence);
        var version = recipe.AddNewVersion(lsl, lcl, target, ucl, usl, actor.UserName, DateTime.UtcNow);

        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException exception) when (IsDuplicateKey(exception))
        {
            // Two engineers read the same highest number. The unique index on (RecipeId, Version)
            // lets only the first one save it.
            throw new DomainException($"Another engineer created {recipe.Name} v{version.Version} at the same moment. Reload the page and try again.");
        }

        return version;
    }

    // R15: the chosen version becomes the active one and the active one becomes inactive. A lot
    // that is in process keeps the version it started with (R3).
    public async Task<RecipeVersion> ActivateVersionAsync(int stepSequence, int versionNumber, Actor actor)
    {
        EngineerCheck.Require(actor, "activate a recipe version");

        var recipe = await LoadRecipeAsync(stepSequence);
        var version = recipe.Versions.SingleOrDefault(v => v.Version == versionNumber)
            ?? throw new DomainException($"{recipe.Name} has no v{versionNumber}.");
        if (version.IsActive)
        {
            throw new DomainException($"{recipe.Name} v{versionNumber} is already the active version.");
        }

        // R15: two saves, because the filtered unique index allows only one active version at any
        // moment, and EF Core does not promise the order of two updates in one save. The
        // transaction makes both saves count as one: without CommitAsync, both are undone.
        await using var transaction = await db.Database.BeginTransactionAsync();
        try
        {
            recipe.DeactivateActiveVersion();
            await db.SaveChangesAsync();

            recipe.Activate(version);
            await db.SaveChangesAsync();

            await transaction.CommitAsync();
        }
        catch (DbUpdateException exception) when (IsDuplicateKey(exception))
        {
            // Another engineer activated a version between our read and our save.
            throw new DomainException($"Another engineer changed the active version of {recipe.Name} at the same moment. Reload the page to see which version is active.");
        }

        return version;
    }

    // R16: the whole grid at once. "wanted" holds every ticked box; a box that is not in it means
    // "not qualified". All changes are saved in one SaveChanges, so either all or none are stored.
    public async Task<QualificationChanges> SaveQualificationsAsync(IReadOnlyCollection<MachineStep> wanted, Actor actor)
    {
        EngineerCheck.Require(actor, "change the machine qualification");

        var machines = await db.Equipment.Include(e => e.Qualifications).OrderBy(e => e.Code).ToListAsync();
        var steps = await db.RouteSteps.OrderBy(s => s.Sequence).ToListAsync();
        var lotsInProcess = await db.Lots.Where(l => l.Status == LotStatus.InProcess).ToListAsync();

        // A form sent by hand could name a machine or a step that does not exist.
        foreach (var cell in wanted)
        {
            if (!machines.Any(m => m.Code == cell.MachineCode))
            {
                throw new DomainException($"There is no machine {cell.MachineCode}.");
            }

            if (!steps.Any(s => s.Sequence == cell.StepSequence))
            {
                throw new DomainException($"There is no step {cell.StepSequence}.");
            }
        }

        var changes = new QualificationChanges([], []);
        foreach (var machine in machines)
        {
            foreach (var step in steps)
            {
                var cell = new MachineStep(machine.Code, step.Sequence);
                var isWanted = wanted.Contains(cell);
                var isQualified = machine.IsQualifiedFor(step);

                if (isWanted && !isQualified)
                {
                    machine.Qualify(step);
                    changes.Added.Add(cell);
                }
                else if (!isWanted && isQualified)
                {
                    // The table has no cascade deletes (R8), so EF Core does not delete a row just
                    // because it left the list. It is removed explicitly.
                    var qualification = machine.Unqualify(step, lotsInProcess);
                    db.EquipmentQualifications.Remove(qualification);
                    changes.Removed.Add(cell);
                }
            }
        }

        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException exception) when (exception is DbUpdateConcurrencyException || IsDuplicateKey(exception))
        {
            // A row we add was just added by someone else, or a row we delete was just deleted.
            throw new DomainException("Another engineer changed the qualification at the same moment. Reload the page and try again.");
        }

        return changes;
    }

    // Read methods have no role check: everyone may look (R9), including the AI assistant (R10).

    // One step with its recipe, every version of it, and the machines qualified for it. Null when
    // there is no such step.
    public async Task<RouteStep?> GetStepAsync(int stepSequence)
    {
        return await db.RouteSteps
            .AsNoTracking()
            .Include(s => s.Recipe.Versions)
            .Include(s => s.Qualifications).ThenInclude(q => q.Equipment)
            .SingleOrDefaultAsync(s => s.Sequence == stepSequence);
    }

    // The route of a product: its steps, their recipes with every version, and the qualification.
    // Null when there is no such product. AsSplitQuery: one query per list, as in LotService.GetRouteAsync.
    public async Task<Domain.Route?> GetRouteAsync(string productCode)
    {
        return await db.Routes
            .AsNoTracking()
            .AsSplitQuery()
            .Include(r => r.Product)
            .Include(r => r.Steps).ThenInclude(s => s.Recipe.Versions)
            .Include(r => r.Steps).ThenInclude(s => s.Qualifications).ThenInclude(q => q.Equipment)
            .SingleOrDefaultAsync(r => r.Product.Code == productCode);
    }

    private static bool IsDuplicateKey(DbUpdateException exception)
    {
        return exception.InnerException is SqlException { Number: DuplicateIndexKeyError or DuplicatePrimaryKeyError };
    }

    // With every version, because the domain looks for the active one and the highest number.
    private async Task<Recipe> LoadRecipeAsync(int stepSequence)
    {
        return await db.Recipes
            .Include(r => r.Versions)
            .SingleOrDefaultAsync(r => r.RouteStep.Sequence == stepSequence)
            ?? throw new DomainException($"There is no step {stepSequence}.");
    }
}
