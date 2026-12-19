namespace MiniMes.Web.Domain;

// R16: one row means "this machine may run this step". No row means it may not.
public class EquipmentQualification
{
    public int EquipmentId { get; set; }
    public int RouteStepId { get; set; }

    public Equipment Equipment { get; set; } = null!;
    public RouteStep RouteStep { get; set; } = null!;
}
