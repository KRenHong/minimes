namespace MiniMes.Web.Domain;

// The log of SECS/GEM-style messages between the MES and a machine.
// R8: append-only. Rows are added, never changed or deleted.
public class EquipmentMessage
{
    public long Id { get; set; }
    public int EquipmentId { get; set; }
    public DateTime Timestamp { get; set; }
    public MessageDirection Direction { get; set; }

    // Stream 2, Function 41 is written "S2F41" on the screen.
    public int Stream { get; set; }
    public int Function { get; set; }
    public required string Name { get; set; }

    // Null for messages that are not about a lot, such as an alarm (R14).
    public int? LotId { get; set; }
    public required string Body { get; set; }

    public Equipment Equipment { get; set; } = null!;
    public Lot? Lot { get; set; }
}
