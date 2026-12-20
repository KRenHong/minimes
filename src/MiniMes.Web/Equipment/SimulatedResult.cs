namespace MiniMes.Web.Equipment;

// R13: what the simulated machine will measure in its next run. A setting in memory, not stored.
public enum SimulatedResult
{
    Normal,
    Drift,
    OutOfSpec
}
