namespace MiniMes.Web.Domain;

// The recipe itself is only a name. The limits live on its versions (R15).
public class Recipe
{
    public int Id { get; set; }
    public int RouteStepId { get; set; }
    public required string Name { get; set; }

    public RouteStep RouteStep { get; set; } = null!;
    public List<RecipeVersion> Versions { get; } = [];
}
