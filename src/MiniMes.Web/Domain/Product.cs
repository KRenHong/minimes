namespace MiniMes.Web.Domain;

public class Product
{
    public int Id { get; set; }
    public required string Code { get; set; }
    public required string Name { get; set; }

    // "= null!" on a navigation property means: EF Core fills this in when the query asks for
    // it with Include(). The same pattern is used in all entities.
    public Route Route { get; set; } = null!;
}
