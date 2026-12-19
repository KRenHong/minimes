namespace MiniMes.Web.Domain;

// The ordered list of steps a product goes through. One route per product in this demo.
public class Route
{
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
}
