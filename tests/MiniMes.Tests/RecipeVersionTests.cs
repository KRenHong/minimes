using MiniMes.Web.Domain;

namespace MiniMes.Tests;

// R15: recipe versions. No database: these tests call the entities directly.
public class RecipeVersionTests
{
    private readonly TestLine _line = new();

    [Fact]
    public void R15_AddNewVersion_CopiesTheActiveVersionAndIncrementsTheNumber()
    {
        var recipe = _line.Step20.Recipe;
        var active = recipe.GetActiveVersion();

        var v3 = recipe.AddNewVersion(988m, 994m, 1000m, 1006m, 1012m, "eng.tan", TestLine.Now);

        Assert.Contains(v3, recipe.Versions);
        Assert.Equal(3, v3.Version);
        Assert.False(v3.IsActive);
        Assert.Equal(active.Parameters, v3.Parameters);
        Assert.Equal("AlN thickness", v3.MeasurementName);
        Assert.Equal("nm", v3.Unit);
        Assert.Equal([988m, 994m, 1000m, 1006m, 1012m], new[] { v3.Lsl, v3.Lcl, v3.Target, v3.Ucl, v3.Usl });
        Assert.Equal("eng.tan", v3.CreatedBy);
        Assert.Equal(TestLine.Now, v3.CreatedAt);
    }

    [Fact]
    public void R15_AddNewVersion_DoesNotChangeTheActiveVersion()
    {
        var recipe = _line.Step20.Recipe;

        recipe.AddNewVersion(988m, 994m, 1000m, 1006m, 1012m, "eng.tan", TestLine.Now);

        var active = recipe.GetActiveVersion();
        Assert.Equal(2, active.Version);
        Assert.Equal([985m, 992m, 1000m, 1008m, 1015m], new[] { active.Lsl, active.Lcl, active.Target, active.Ucl, active.Usl });
    }

    // v3 exists but v2 is still active: the next number comes from the highest, not the active one.
    [Fact]
    public void R15_AddNewVersion_Twice_GivesTwoDifferentNumbers()
    {
        var recipe = _line.Step20.Recipe;

        recipe.AddNewVersion(988m, 994m, 1000m, 1006m, 1012m, "eng.tan", TestLine.Now);
        var v4 = recipe.AddNewVersion(989m, 995m, 1000m, 1005m, 1011m, "eng.tan", TestLine.Now);

        Assert.Equal(4, v4.Version);
    }

    // One row per broken "<=" in LSL <= LCL <= target <= UCL <= USL.
    [Theory]
    [InlineData(995, 994, 1000, 1006, 1012)]
    [InlineData(988, 1001, 1000, 1006, 1012)]
    [InlineData(988, 994, 1007, 1006, 1012)]
    [InlineData(988, 994, 1000, 1013, 1012)]
    public void R15_AddNewVersion_LimitsNotInOrder_IsRejected(int lsl, int lcl, int target, int ucl, int usl)
    {
        var recipe = _line.Step20.Recipe;

        var error = Assert.Throws<DomainException>(
            () => recipe.AddNewVersion(lsl, lcl, target, ucl, usl, "eng.tan", TestLine.Now));

        Assert.Equal("The limits must be in this order: LSL ≤ LCL ≤ target ≤ UCL ≤ USL.", error.Message);
        Assert.Equal(2, recipe.Versions.Count);
    }

    // PROBE-STD has UCL 100 and USL 100, so equal limits must be allowed.
    [Fact]
    public void R15_AddNewVersion_EqualLimits_AreAllowed()
    {
        var version = _line.Step20.Recipe.AddNewVersion(1000m, 1000m, 1000m, 1000m, 1000m, "eng.tan", TestLine.Now);

        Assert.Equal(3, version.Version);
    }

    [Fact]
    public void R15_Activate_AfterDeactivating_LeavesOnlyTheNewVersionActive()
    {
        var recipe = _line.Step20.Recipe;
        var v3 = recipe.AddNewVersion(988m, 994m, 1000m, 1006m, 1012m, "eng.tan", TestLine.Now);

        recipe.DeactivateActiveVersion();
        recipe.Activate(v3);

        Assert.Same(v3, Assert.Single(recipe.Versions, v => v.IsActive));
    }

    [Fact]
    public void R15_Activate_WhileAnotherVersionIsActive_IsACodingError()
    {
        var recipe = _line.Step20.Recipe;
        var v3 = recipe.AddNewVersion(988m, 994m, 1000m, 1006m, 1012m, "eng.tan", TestLine.Now);

        Assert.Throws<InvalidOperationException>(() => recipe.Activate(v3));

        Assert.False(v3.IsActive);
    }

    [Fact]
    public void R15_Activate_AVersionOfAnotherRecipe_IsACodingError()
    {
        var recipe = _line.Step20.Recipe;
        var otherVersion = _line.Step10.Recipe.AddNewVersion(191m, 195m, 200m, 205m, 209m, "eng.tan", TestLine.Now);
        recipe.DeactivateActiveVersion();

        Assert.Throws<InvalidOperationException>(() => recipe.Activate(otherVersion));

        Assert.False(otherVersion.IsActive);
    }
}
