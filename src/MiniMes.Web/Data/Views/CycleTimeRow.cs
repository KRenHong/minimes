namespace MiniMes.Web.Data.Views;

// One row of the SQL view vw_CycleTime: one run of a lot at a step, from its TrackIn to its own
// TrackOut. A TrackIn without a TrackOut (the lot is still running, or was held while running)
// has no row. A reworked step has one row per run, so TrackInEventId is what makes a row unique.
public class CycleTimeRow
{
    public required string LotNumber { get; set; }
    public int StepSequence { get; set; }
    public required string StepName { get; set; }
    public required string MachineCode { get; set; }
    public long TrackInEventId { get; set; }
    public DateTime TrackInAt { get; set; }
    public DateTime TrackOutAt { get; set; }
    public decimal Minutes { get; set; }
}
