using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MiniMes.Web.Domain;
using MiniMes.Web.Services;

namespace MiniMes.Tests;

// R15 (recipe versions) through MasterDataService on the real test database. Written from PLAN.md
// R15 and the decision "activation is two SaveChanges in one explicit transaction".
// Seed: ALN-1000 (step 20) has v1 inactive (980/990/1000/1010/1020) and v2 active
// (985/992/1000/1008/1015).
[Collection(DatabaseCollection.Name)]
public class MasterDataVersionTests(MesTestDatabase database) : IAsyncLifetime
{
    private static readonly Actor Engineer = DispositionCalls.Engineer;

    private readonly LotServiceCalls _lots = new(database);

    public Task InitializeAsync()
    {
        return database.ResetAsync();
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    // R15: "only one active version" must hold at every moment, also inside the transaction. A
    // dirty read (NOLOCK) from another connection sees the uncommitted rows between the two saves.
    [Fact]
    public async Task R15_Activate_NoMomentHasTwoActiveVersions_EvenInsideTheTransaction()
    {
        await CallAsync(s => s.CreateVersionAsync(20, 988m, 994m, 1000m, 1006m, 1012m, Engineer));
        var seen = new List<string>();
        var spy = new SaveSpy(
            beforeSave: async (_, save) => seen.Add($"before save {save}: {await CountActiveAlnVersionsDirtyAsync()}"),
            afterSave: async save => seen.Add($"after save {save}: {await CountActiveAlnVersionsDirtyAsync()}"));

        await using (var db = spy.CreateContext(database))
        {
            await new MasterDataService(db).ActivateVersionAsync(20, 3, Engineer);
        }

        // R15: deactivate first, then activate. Zero active rows for a moment is allowed, two never.
        Assert.Equal(["before save 1: 1", "after save 1: 0", "before save 2: 0", "after save 2: 1"], seen);
        Assert.Equal([(1, false), (2, false), (3, true)], await LoadAlnVersionStatesAsync());
    }

    // R15: the database itself refuses the second save (here: the check constraint). The explicit
    // transaction must undo the first save, so v2 stays the active version.
    [Fact]
    public async Task R15_Activate_DatabaseRefusesTheSecondSave_TheDeactivationIsRolledBack()
    {
        await CallAsync(s => s.CreateVersionAsync(20, 988m, 994m, 1000m, 1006m, 1012m, Engineer));
        var spy = new SaveSpy(beforeSave: (context, save) =>
        {
            if (save == 2)
            {
                // Test only: a USL below the LSL breaks CK on RecipeVersions, so SQL Server refuses the UPDATE.
                var v3 = context.ChangeTracker.Entries<RecipeVersion>().Single(e => e.Entity.Version == 3);
                v3.Property(v => v.Usl).CurrentValue = 0m;
            }

            return Task.CompletedTask;
        });

        await using (var db = spy.CreateContext(database))
        {
            await Assert.ThrowsAsync<DbUpdateException>(() => new MasterDataService(db).ActivateVersionAsync(20, 3, Engineer));
        }

        Assert.Equal(2, spy.SaveCount);
        Assert.Equal([(1, false), (2, true), (3, false)], await LoadAlnVersionStatesAsync());
        Assert.Equal(1012m, (await LoadAlnVersionsAsync()).Single(v => v.Version == 3).Usl);
    }

    // R15 + R3: L0005 starts step 20 with v2. v3 is activated while it runs. 1013 is a Warning
    // with v2 (UCL 1008, USL 1015) but would be a Fail with v3 (USL 1012).
    [Fact]
    public async Task R15_LotInProcess_KeepsTheVersionItStartedWith_WhenANewOneIsActivated()
    {
        await _lots.RunStepAsync("L0005", 10, "SPT-01", 200m);
        await _lots.TrackInAsync("L0005", 20, "SPT-03");
        await CallAsync(s => s.CreateVersionAsync(20, 988m, 994m, 1000m, 1006m, 1012m, Engineer));
        await CallAsync(s => s.ActivateVersionAsync(20, 3, Engineer));

        var running = await _lots.LoadLotAsync("L0005");
        Assert.Equal(2, running.CurrentRecipeVersion?.Version);

        var outcome = await _lots.TrackOutAsync("L0005", 1013m);

        Assert.Equal(MeasurementResult.Warning, outcome.Result);
        var lot = await _lots.LoadLotAsync("L0005");
        var trackOut = lot.Events.Last(e => e.Type == LotEventType.TrackOut);
        Assert.Equal(("ALN-1000", 2), (trackOut.RecipeName, trackOut.RecipeVersion));
        Assert.Equal((985m, 992m, 1008m, 1015m), (trackOut.LslAtTime, trackOut.LclAtTime, trackOut.UclAtTime, trackOut.UslAtTime));
        Assert.Equal((LotStatus.Waiting, 30), (lot.Status, lot.CurrentStep?.Sequence));
        Assert.False((await _lots.LoadMachineAsync("SPT-03")).NeedsCheck);
    }

    // R15: an inactive version has an "Activate" button, so an old version can come back. New
    // lots then use its limits: 1018 is a Warning with v1 (UCL 1010, USL 1020).
    [Fact]
    public async Task R15_ActivateAnOlderVersion_NewTrackInsUseItsLimits()
    {
        await CallAsync(s => s.ActivateVersionAsync(20, 1, Engineer));

        Assert.Equal([(1, true), (2, false)], await LoadAlnVersionStatesAsync());
        await _lots.RunStepAsync("L0005", 10, "SPT-01", 200m);
        await _lots.TrackInAsync("L0005", 20, "SPT-03");
        var trackIn = (await _lots.LoadLotAsync("L0005")).Events.Last();
        Assert.Equal((LotEventType.TrackIn, 1), (trackIn.Type, trackIn.RecipeVersion));

        var outcome = await _lots.TrackOutAsync("L0005", 1018m);

        Assert.Equal(MeasurementResult.Warning, outcome.Result);
    }

    // R15: a version is never edited. Creating and activating v3 changes only IsActive of v2, and
    // nothing at all in the other recipes.
    [Fact]
    public async Task R15_CreateAndActivate_ChangeOnlyIsActiveOfV2_AndNoOtherRecipe()
    {
        var before = await LoadAlnVersionsAsync();
        var otherRecipesBefore = await ReadOtherRecipesAsync();

        await CallAsync(s => s.CreateVersionAsync(20, 988m, 994m, 1000m, 1006m, 1012m, Engineer));
        await CallAsync(s => s.ActivateVersionAsync(20, 3, Engineer));

        var after = await LoadAlnVersionsAsync();
        Assert.Equal(Describe(before[0]), Describe(after[0]));
        Assert.Equal(Describe(before[1]).Replace("\"IsActive\":true", "\"IsActive\":false"), Describe(after[1]));
        Assert.Equal(otherRecipesBefore, await ReadOtherRecipesAsync());
    }

    // R15: equal limits satisfy "<=" in the check constraint, so the database accepts them too.
    [Fact]
    public async Task R15_CreateVersion_AllFiveLimitsEqual_IsStored()
    {
        var version = await CallAsync(s => s.CreateVersionAsync(20, 1000m, 1000m, 1000m, 1000m, 1000m, Engineer));

        var stored = (await LoadAlnVersionsAsync()).Single(v => v.Id == version.Id);
        Assert.Equal((1000m, 1000m, 1000m, 1000m, 1000m, false), (stored.Lsl, stored.Lcl, stored.Target, stored.Ucl, stored.Usl, stored.IsActive));
    }

    // R15: a limit with 15 digits before the point does not fit decimal(18,4). It must be a clear
    // message, not a database error, and nothing is saved.
    [Fact]
    public async Task R15_CreateVersion_TooManyDigits_IsRefusedAndSavesNothing()
    {
        var before = await LoadAlnVersionStatesAsync();

        var exception = await Assert.ThrowsAsync<DomainException>(
            () => CallAsync(s => s.CreateVersionAsync(20, 988m, 994m, 1000m, 1006m, 100_000_000_000_000m, Engineer)));

        Assert.Contains("too large", exception.Message);
        Assert.Equal(before, await LoadAlnVersionStatesAsync());
    }

    [Fact]
    public async Task R15_UnknownStep_IsRefusedForCreateAndActivate()
    {
        var create = await Assert.ThrowsAsync<DomainException>(
            () => CallAsync(s => s.CreateVersionAsync(25, 988m, 994m, 1000m, 1006m, 1012m, Engineer)));
        var activate = await Assert.ThrowsAsync<DomainException>(
            () => CallAsync(s => s.ActivateVersionAsync(25, 1, Engineer)));

        Assert.Equal("There is no step 25.", create.Message);
        Assert.Equal("There is no step 25.", activate.Message);
    }

    // R15: two engineers both read v2 as the highest number. The second one gets a clear message,
    // and after a reload the same request makes v4. The first engineer's v3 is untouched.
    [Fact]
    public async Task R15_TwoEngineersCreateAVersion_TheSecondCanReloadAndGetsV4()
    {
        var probe = new SaveProbe(beforeSave: () => CallAsync(s => s.CreateVersionAsync(20, 980m, 990m, 1000m, 1010m, 1020m, Engineer)));
        await using (var db = _lots.CreateContext(probe))
        {
            var clash = await Assert.ThrowsAsync<DomainException>(
                () => new MasterDataService(db).CreateVersionAsync(20, 988m, 994m, 1000m, 1006m, 1012m, Engineer));
            Assert.Contains("at the same moment", clash.Message);
        }

        var v4 = await CallAsync(s => s.CreateVersionAsync(20, 988m, 994m, 1000m, 1006m, 1012m, Engineer));

        Assert.Equal(4, v4.Version);
        var versions = await LoadAlnVersionsAsync();
        Assert.Equal([(1, false), (2, true), (3, false), (4, false)], versions.Select(v => (v.Version, v.IsActive)));
        Assert.Equal((980m, 1020m), (versions[2].Lsl, versions[2].Usl));
        Assert.Equal((988m, 1012m), (versions[3].Lsl, versions[3].Usl));
    }

    private async Task<T> CallAsync<T>(Func<MasterDataService, Task<T>> call)
    {
        await using var db = database.CreateContext();
        return await call(new MasterDataService(db));
    }

    private async Task<List<RecipeVersion>> LoadAlnVersionsAsync()
    {
        await using var db = database.CreateContext();
        return await db.RecipeVersions.AsNoTracking().Where(v => v.Recipe.Name == "ALN-1000").OrderBy(v => v.Version).ToListAsync();
    }

    private async Task<List<(int, bool)>> LoadAlnVersionStatesAsync()
    {
        return (await LoadAlnVersionsAsync()).Select(v => (v.Version, v.IsActive)).ToList();
    }

    // NOLOCK reads rows that another connection has changed but not committed yet.
    private async Task<int> CountActiveAlnVersionsDirtyAsync()
    {
        await using var db = database.CreateContext();
        var counts = await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS Value
            FROM dbo.RecipeVersions v WITH (NOLOCK)
            JOIN dbo.Recipes r WITH (NOLOCK) ON r.Id = v.RecipeId
            WHERE r.Name = N'ALN-1000' AND v.IsActive = 1
            """).ToListAsync();
        return counts.Single();
    }

    private async Task<string> ReadOtherRecipesAsync()
    {
        await using var db = database.CreateContext();
        var versions = await db.RecipeVersions.AsNoTracking().Where(v => v.Recipe.Name != "ALN-1000").OrderBy(v => v.Id).ToListAsync();
        return string.Join(Environment.NewLine, versions.Select(Describe));
    }

    private static string Describe(RecipeVersion version)
    {
        return JsonSerializer.Serialize(new
        {
            version.Id, version.RecipeId, version.Version, version.Parameters, version.MeasurementName, version.Unit,
            version.Lsl, version.Lcl, version.Target, version.Ucl, version.Usl, version.IsActive, version.CreatedAt, version.CreatedBy
        });
    }
}
