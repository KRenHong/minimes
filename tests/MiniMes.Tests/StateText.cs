using MiniMes.Web.Domain;

namespace MiniMes.Tests;

// Writes the whole state of a lot or a machine as text. A test compares the text before and after
// a rejected action, so a change to any field makes it fail, not only a change to the status.
public static class StateText
{
    public static string Of(Lot lot)
    {
        var requests = lot.DispositionRequests.Select(r => $"{r.Status}/{r.DecidedBy}/{r.DecidedAt:O}");

        return $"""
            status {lot.Status}, hold {lot.HoldKind}, reason {lot.HoldReason}
            step {lot.CurrentStepId}/{lot.CurrentStep?.Id}
            machine {lot.CurrentEquipmentId}/{lot.CurrentEquipment?.Id}
            recipe version {lot.CurrentRecipeVersionId}/{lot.CurrentRecipeVersion?.Id}
            wafers {lot.WaferCount}, reworks {lot.ReworkCount}
            events {string.Join(",", lot.Events.Select(e => e.Type))}
            requests {string.Join(",", requests)}
            """;
    }

    public static string Of(Equipment machine)
    {
        return $"{machine.Code}, needs check {machine.NeedsCheck}, events {machine.Events.Count}";
    }
}
