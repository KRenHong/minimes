using System.Globalization;
using MiniMes.Web.Domain;

namespace MiniMes.Tests;

// Edge cases of R15 (recipe versions). Expected values come from PLAN.md section 5. No database.
public class RecipeVersionEdgeCaseTests
{
    private readonly TestLine _line = new();

    // Each row breaks one "<=" by the smallest step that decimal(18,4) can store.
    [Theory]
    [InlineData("994.0001", "994", "1000", "1006", "1012")]
    [InlineData("988", "1000.0001", "1000", "1006", "1012")]
    [InlineData("988", "994", "1006.0001", "1006", "1012")]
    [InlineData("988", "994", "1000", "1012.0001", "1012")]
    public void R15_AddNewVersion_LimitsJustOutOfOrder_IsRejected(string lsl, string lcl, string target, string ucl, string usl)
    {
        var recipe = _line.Step20.Recipe;

        Assert.Throws<DomainException>(() => recipe.AddNewVersion(
            ToDecimal(lsl), ToDecimal(lcl), ToDecimal(target), ToDecimal(ucl), ToDecimal(usl), "eng.tan", TestLine.Now));

        Assert.Equal([1, 2], recipe.Versions.Select(v => v.Version));
        Assert.Equal(2, recipe.GetActiveVersion().Version);
    }

    // Each row makes one pair of neighbours equal, which the "<=" in the rule allows.
    [Theory]
    [InlineData(994, 994, 1000, 1006, 1012)]
    [InlineData(988, 1000, 1000, 1006, 1012)]
    [InlineData(988, 994, 1006, 1006, 1012)]
    [InlineData(988, 994, 1000, 1012, 1012)]
    public void R15_AddNewVersion_OneEqualPair_IsAccepted(int lsl, int lcl, int target, int ucl, int usl)
    {
        var version = _line.Step20.Recipe.AddNewVersion(lsl, lcl, target, ucl, usl, "eng.tan", TestLine.Now);

        Assert.Equal(3, version.Version);
    }

    // PLAN.md section 7: the new version is prefilled from the active one, not from the newest.
    [Fact]
    public void R15_AddNewVersion_CopiesTheParametersOfTheActiveVersion()
    {
        var recipe = _line.Step20.Recipe;
        recipe.Versions.Single(v => v.Version == 1).Parameters = """{"powerKw":5}""";
        recipe.GetActiveVersion().Parameters = """{"powerKw":7}""";

        var v3 = recipe.AddNewVersion(988m, 994m, 1000m, 1006m, 1012m, "eng.tan", TestLine.Now);

        Assert.Equal("""{"powerKw":7}""", v3.Parameters);
    }

    [Fact]
    public void R15_Activate_ChangesNothingElseOnTheOldVersion()
    {
        var recipe = _line.Step20.Recipe;
        var v2 = recipe.GetActiveVersion();
        var v3 = recipe.AddNewVersion(988m, 994m, 1000m, 1006m, 1012m, "eng.lee", TestLine.Now.AddHours(1));

        recipe.DeactivateActiveVersion();
        recipe.Activate(v3);

        Assert.False(v2.IsActive);
        Assert.Equal(2, v2.Version);
        Assert.Equal([985m, 992m, 1000m, 1008m, 1015m], new[] { v2.Lsl, v2.Lcl, v2.Target, v2.Ucl, v2.Usl });
        Assert.Equal("eng.tan", v2.CreatedBy);
        Assert.Equal(TestLine.Now, v2.CreatedAt);
    }

    // Going back to an older version is an activation like any other. It makes no new version.
    [Fact]
    public void R15_Activate_AnOlderVersion_IsPossible()
    {
        var recipe = _line.Step20.Recipe;
        var v1 = recipe.Versions.Single(v => v.Version == 1);

        recipe.DeactivateActiveVersion();
        recipe.Activate(v1);

        Assert.Same(v1, Assert.Single(recipe.Versions, v => v.IsActive));
        Assert.Equal(2, recipe.Versions.Count);
    }

    private static decimal ToDecimal(string value)
    {
        return decimal.Parse(value, CultureInfo.InvariantCulture);
    }
}
