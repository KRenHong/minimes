namespace MiniMes.Web.Equipment;

// R13: a run that the simulated machine has started and will report (S6F11) at DueAtUtc. The
// measurement is decided at the start, from the next-result setting of that moment.
public record PendingRun(string MachineCode, int? LotId, string LotNumber, decimal Measurement, DateTime DueAtUtc);
