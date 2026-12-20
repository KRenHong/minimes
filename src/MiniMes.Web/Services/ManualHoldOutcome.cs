using MiniMes.Web.Domain;

namespace MiniMes.Web.Services;

// What a manual hold did (R10). StoppedMachineCode is the machine the lot was running on, or null
// when the lot was waiting.
public record ManualHoldOutcome(Lot Lot, string? StoppedMachineCode);
