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
}
