namespace MiniMes.Web.Domain;

// R8: append-only. Rows are added, never changed or deleted.
public class EquipmentEvent
{
    public int Id { get; set; }
    public int EquipmentId { get; set; }
    public EquipmentEventType Type { get; set; }
    public DateTime Timestamp { get; set; }
    public required string UserName { get; set; }
    public required string Comment { get; set; }

    public Equipment Equipment { get; set; } = null!;
}
