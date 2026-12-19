namespace MiniMes.Web.Domain;

public class RouteStep
{
    public int Id { get; set; }
    public int RouteId { get; set; }

    // 10, 20, 30...: the gaps leave room to insert a step later (R17).
    public int Sequence { get; set; }
    public required string Name { get; set; }
    public required string ShortName { get; set; }

    public Route Route { get; set; } = null!;
    public Recipe Recipe { get; set; } = null!;
    public List<EquipmentQualification> Qualifications { get; } = [];
}
