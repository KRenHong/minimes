namespace MiniMes.Web.Domain;

// The ordered list of steps a product goes through. One route per product in this demo.
public class Route
{
    // R17: the exact text from PLAN.md.
    public const string EmptyLineNeeded =
        "Route changes need an empty line in this demo. A real MES uses route versions for this.";

    public int Id { get; set; }
    public int ProductId { get; set; }
    public required string Name { get; set; }
    public int Version { get; set; }

    public Product Product { get; set; } = null!;
    public List<RouteStep> Steps { get; } = [];

    // Both methods need all steps of the route to be loaded. They sort, because a database
    // query does not promise any order.

    // R1: a new lot starts at the step with the lowest sequence.
    public RouteStep GetFirstStep()
    {
        return Steps.OrderBy(s => s.Sequence).First();
    }

    // R4: null means the given step is the last one.
    public RouteStep? GetNextStep(RouteStep step)
    {
        return Steps.OrderBy(s => s.Sequence).FirstOrDefault(s => s.Sequence > step.Sequence);
    }

    // R17: needs all steps with their recipes. activeLotCount is the number of lots of this route
    // that are Waiting, InProcess or OnHold. A lot in the middle of the route would otherwise find
    // a step before it that it never ran, or a next step that did not exist when it started.
    public RouteStep AddStep(NewStep newStep, int activeLotCount, string createdBy, DateTime utcNow)
    {
        if (activeLotCount > 0)
        {
            throw new DomainException(EmptyLineNeeded);
        }

        if (newStep.Sequence < 1)
        {
            throw new DomainException("The sequence must be a whole number above 0, e.g. 60.");
        }

        var taken = Steps.FirstOrDefault(s => s.Sequence == newStep.Sequence);
        if (taken is not null)
        {
            throw new DomainException($"Step {newStep.Sequence} already exists ({taken.Name}). Choose a free sequence number.");
        }

        var recipe = Recipe.CreateWithFirstVersion(
            newStep.RecipeName, newStep.MeasurementName, newStep.Unit,
            newStep.Lsl, newStep.Lcl, newStep.Target, newStep.Ucl, newStep.Usl,
            createdBy, utcNow);

        // A recipe name must say which step it belongs to, so two steps cannot share one.
        var sameName = Steps.FirstOrDefault(s => string.Equals(s.Recipe.Name, recipe.Name, StringComparison.OrdinalIgnoreCase));
        if (sameName is not null)
        {
            throw new DomainException($"Step {sameName.Sequence} already uses the recipe name {sameName.Recipe.Name}.");
        }

        var step = new RouteStep
        {
            Sequence = newStep.Sequence,
            Name = NameText.Clean(newStep.Name, "step name"),
            ShortName = NameText.Clean(newStep.ShortName, "short name"),
            Recipe = recipe
        };
        Steps.Add(step);
        return step;
    }
}
