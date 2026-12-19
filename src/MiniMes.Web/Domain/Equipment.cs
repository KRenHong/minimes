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

    // R2: needs Qualifications to be loaded.
    public bool IsQualifiedFor(RouteStep step)
    {
        return Qualifications.Any(q => q.RouteStepId == step.Id);
    }

    // R5: a machine that gave a failed measurement runs nothing until an engineer checks it.
    public void Block(string userName, string comment, DateTime utcNow)
    {
        NeedsCheck = true;
        Events.Add(new EquipmentEvent
        {
            Type = EquipmentEventType.Blocked,
            Timestamp = utcNow,
            UserName = userName,
            Comment = comment
        });
    }

    // R12: an engineer checked the machine, so it may run lots again.
    public void Clear(string comment, string userName, DateTime utcNow)
    {
        if (!NeedsCheck)
        {
            throw new DomainException($"{Code} is not blocked, so there is nothing to clear.");
        }

        var cleanComment = ReasonText.Clean(comment, "Add a comment about the check. It is saved in the machine's history.");

        NeedsCheck = false;
        Events.Add(new EquipmentEvent
        {
            Type = EquipmentEventType.Cleared,
            Timestamp = utcNow,
            UserName = userName,
            Comment = cleanComment
        });
    }
}
