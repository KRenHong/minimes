namespace MiniMes.Web.Mcp.Dtos;

// The answer of hold_lot (R10). StoppedMachine is the machine the lot was running on, or null when it
// was waiting. Message says in words what happened and what comes next.
public record ManualHoldDto(
    string LotNumber, string Status, string HoldKind, string? HoldReason, int? StepSequence,
    string? StoppedMachine, string Message);
