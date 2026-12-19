namespace MiniMes.Web.Domain;

// A machine on the line, e.g. SPT-02.
public class Equipment
{
    public int Id { get; set; }
    public required string Code { get; set; }
    public required string Name { get; set; }

    // True for the machine that the built-in simulator plays (R13).
    public bool IsSimulated { get; set; }

    // True while the machine is blocked after a failed measurement (R5) or an alarm (R14).
    public bool NeedsCheck { get; set; }

    public List<EquipmentQualification> Qualifications { get; } = [];
    public List<EquipmentEvent> Events { get; } = [];
}
