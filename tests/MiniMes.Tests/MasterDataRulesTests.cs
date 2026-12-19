using MiniMes.Web.Domain;

namespace MiniMes.Tests;

// R15, R16 and R17 on the domain classes, without a database.
public class MasterDataRulesTests
{
    private const string EmptyLineMessage =
        "Route changes need an empty line in this demo. A real MES uses route versions for this.";

    private readonly TestLine _line = new();

    private static NewStep Step(int sequence, string recipeName = "INSPECT-STD", string name = "Final inspection")
    {
        return new NewStep(sequence, name, "Inspection", recipeName, "Defect count", "defects", 0m, 0m, 0m, 3m, 5m);
    }

    [Fact]
    public void R17_AddStep_WhileLotsAreOnTheLine_IsRefusedWithThePlanMessage()
    {
        var exception = Assert.Throws<DomainException>(() => _line.Route.AddStep(Step(60), 1, "eng.tan", TestLine.Now));

        Assert.Equal(EmptyLineMessage, exception.Message);
        Assert.Equal(3, _line.Route.Steps.Count);
    }

    // Q2: v1 is active at once, so a lot can be tracked in as soon as a machine is qualified.
    [Fact]
    public void R17_AddStep_OnAnEmptyLine_AddsTheStepWithAnActiveV1()
    {
        var step = _line.Route.AddStep(Step(60), 0, "eng.tan", TestLine.Now);

        Assert.Contains(step, _line.Route.Steps);
        Assert.Equal((60, "Final inspection", "Inspection", "INSPECT-STD"), (step.Sequence, step.Name, step.ShortName, step.Recipe.Name));
        var v1 = step.Recipe.GetActiveVersion();
        Assert.Equal((1, true, "Defect count", "defects", "eng.tan", TestLine.Now), (v1.Version, v1.IsActive, v1.MeasurementName, v1.Unit, v1.CreatedBy, v1.CreatedAt));
        Assert.Equal((0m, 0m, 0m, 3m, 5m), (v1.Lsl, v1.Lcl, v1.Target, v1.Ucl, v1.Usl));
        Assert.Equal("{}", v1.Parameters);
    }

    // A step before the first one becomes the first step of new lots; one in between becomes the next step.
    [Fact]
    public void R17_AddStep_BeforeOrBetween_ChangesWhereNewLotsStartAndGo()
    {
        var first = _line.Route.AddStep(Step(5, "PRE-CLEAN"), 0, "eng.tan", TestLine.Now);
        var between = _line.Route.AddStep(Step(15, "CHECK-15"), 0, "eng.tan", TestLine.Now);

        Assert.Same(first, _line.Route.GetFirstStep());
        Assert.Same(between, _line.Route.GetNextStep(_line.Step10));
        Assert.Same(_line.Step20, _line.Route.GetNextStep(between));
    }

    [Theory]
    [InlineData(20, "Step 20 already exists (Step 20). Choose a free sequence number.")]
    [InlineData(0, "The sequence must be a whole number above 0, e.g. 60.")]
    [InlineData(-10, "The sequence must be a whole number above 0, e.g. 60.")]
    public void R17_AddStep_SequenceTakenOrNotPositive_IsRefused(int sequence, string expected)
    {
        var exception = Assert.Throws<DomainException>(() => _line.Route.AddStep(Step(sequence), 0, "eng.tan", TestLine.Now));

        Assert.Equal(expected, exception.Message);
        Assert.Equal(3, _line.Route.Steps.Count);
    }

    [Fact]
    public void R17_AddStep_RecipeNameOfAnotherStep_IsRefused()
    {
        var exception = Assert.Throws<DomainException>(() => _line.Route.AddStep(Step(60, " aln-1000 "), 0, "eng.tan", TestLine.Now));

        Assert.Equal("Step 20 already uses the recipe name ALN-1000.", exception.Message);
    }

    [Fact]
    public void R17_AddStep_LimitsOutOfOrder_AreRefused()
    {
        var newStep = Step(60) with { Lsl = 6m };

        var exception = Assert.Throws<DomainException>(() => _line.Route.AddStep(newStep, 0, "eng.tan", TestLine.Now));

        Assert.Equal("The limits must be in this order: LSL ≤ LCL ≤ target ≤ UCL ≤ USL.", exception.Message);
    }

    // The columns are nvarchar(100). Spaces around a name are not stored and not counted.
    [Fact]
    public void R17_AddStep_NamesAreCheckedAgainstTheColumnLength()
    {
        var exactly100 = new string('x', 100);
        var step = _line.Route.AddStep(Step(60, name: $"  {exactly100}  "), 0, "eng.tan", TestLine.Now);
        Assert.Equal(exactly100, step.Name);

        var tooLong = Assert.Throws<DomainException>(
            () => _line.Route.AddStep(Step(70, "R-70", new string('x', 101)), 0, "eng.tan", TestLine.Now));
        var empty = Assert.Throws<DomainException>(
            () => _line.Route.AddStep(Step(80, "R-80") with { Unit = "  " }, 0, "eng.tan", TestLine.Now));

        Assert.Equal("The step name can have at most 100 characters. This one has 101.", tooLong.Message);
        Assert.Equal("Enter the unit.", empty.Message);
    }

    // R17: renaming is always allowed, also with lots on the line.
    [Fact]
    public void R17_Rename_ChangesBothNames_AndRefusesAnEmptyOne()
    {
        _line.Step20.Rename(" AlN deposition ", "AlN");

        Assert.Equal(("AlN deposition", "AlN"), (_line.Step20.Name, _line.Step20.ShortName));
        // A valid new name with an empty short name: neither name may change.
        var exception = Assert.Throws<DomainException>(() => _line.Step20.Rename("Piezo layer", ""));
        Assert.Equal("Enter the short name.", exception.Message);
        Assert.Equal(("AlN deposition", "AlN"), (_line.Step20.Name, _line.Step20.ShortName));
    }

    // R16: L0006 runs on SPT-03 at step 20, so that pair must stay.
    [Fact]
    public void R16_Unqualify_WhileALotRunsThereOnTheMachine_IsRefused()
    {
        var lot = _line.CreateLotAtStep20("L0006");
        _line.TrackIn(lot, 20, _line.Spt03);

        var exception = Assert.Throws<DomainException>(() => _line.Spt03.Unqualify(_line.Step20, [lot]));

        Assert.Equal("Rejected: L0006 is in process on SPT-03 at step 20. Track it out before unqualifying SPT-03.", exception.Message);
        Assert.True(_line.Spt03.IsQualifiedFor(_line.Step20));
    }

    // R16: a lot on another machine, or a waiting lot, does not stop it.
    [Fact]
    public void R16_Unqualify_WithLotsElsewhere_RemovesTheQualification()
    {
        var running = _line.CreateLotAtStep20("L0006");
        _line.TrackIn(running, 20, _line.Spt02);
        var waiting = _line.CreateLotAtStep20("L0007");

        var removed = _line.Spt03.Unqualify(_line.Step20, [running, waiting]);

        Assert.Equal(_line.Step20.Id, removed.RouteStepId);
        Assert.False(_line.Spt03.IsQualifiedFor(_line.Step20));
    }

    [Fact]
    public void R16_Qualify_AddsThePairOnce()
    {
        _line.Spt03.Qualify(_line.Step30);
        _line.Spt03.Qualify(_line.Step30);

        Assert.True(_line.Spt03.IsQualifiedFor(_line.Step30));
        Assert.Equal(2, _line.Spt03.Qualifications.Count);
    }

    // R15: the limit columns are decimal(18,4).
    [Theory]
    [InlineData("1012.00001", "A limit can have at most 4 decimals.")]
    [InlineData("100000000000000", "A limit is too large. It can have at most 14 digits before the decimal point.")]
    public void R15_NewVersion_LimitThatDoesNotFitTheColumn_IsRefused(string usl, string expected)
    {
        var recipe = _line.Step20.Recipe;
        var value = decimal.Parse(usl, System.Globalization.CultureInfo.InvariantCulture);

        var exception = Assert.Throws<DomainException>(
            () => recipe.AddNewVersion(988m, 994m, 1000m, 1006m, value, "eng.tan", TestLine.Now));

        Assert.Equal(expected, exception.Message);
        Assert.Equal(2, recipe.Versions.Count);
    }

    [Fact]
    public void R15_NewVersion_FourDecimalsAndTheLargestValue_AreAccepted()
    {
        var recipe = _line.Step20.Recipe;

        var version = recipe.AddNewVersion(-99_999_999_999_999.9999m, 994.0001m, 1000m, 1006m, 99_999_999_999_999.9999m, "eng.tan", TestLine.Now);

        Assert.Equal(3, version.Version);
        Assert.False(version.IsActive);
    }
}
