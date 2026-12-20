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

    // R16: needs Qualifications to be loaded. Qualifying twice changes nothing.
    public void Qualify(RouteStep step)
    {
        if (IsQualifiedFor(step))
        {
            return;
        }

        Qualifications.Add(new EquipmentQualification { EquipmentId = Id, RouteStepId = step.Id, Equipment = this, RouteStep = step });
    }

    // R16: needs Qualifications to be loaded, and every lot that is in process. A lot that runs on
    // this machine at this step must be able to finish there. Returns the removed row, because the
    // caller has to tell EF Core to delete it.
    public EquipmentQualification Unqualify(RouteStep step, IEnumerable<Lot> lotsInProcess)
    {
        var running = lotsInProcess.FirstOrDefault(
            l => l.Status == LotStatus.InProcess && l.CurrentEquipmentId == Id && l.CurrentStepId == step.Id);
        if (running is not null)
        {
            throw new DomainException(
                $"Rejected: {running.LotNumber} is in process on {Code} at step {step.Sequence}. Track it out before unqualifying {Code}.");
        }

        // Single: asking to unqualify a machine that is not qualified is a mistake in the caller.
        var qualification = Qualifications.Single(q => q.RouteStepId == step.Id);
        Qualifications.Remove(qualification);
        return qualification;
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

    // R14: an alarm blocks the machine, like a failed measurement does (R5). userName is the
    // machine's own code, because the machine reported it.
    public void RaiseAlarm(string alarmText, string userName, DateTime utcNow)
    {
        NeedsCheck = true;
        Events.Add(new EquipmentEvent
        {
            Type = EquipmentEventType.Alarm,
            Timestamp = utcNow,
            UserName = userName,
            Comment = $"Alarm (S5F1): {alarmText}"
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
