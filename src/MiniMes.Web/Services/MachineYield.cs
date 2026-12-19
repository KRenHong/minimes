namespace MiniMes.Web.Services;

// The track-outs of one machine at one step, counted by result.
public record MachineYield(
    string MachineCode, int StepSequence, string StepName,
    int Runs, int Pass, int Warning, int Fail)
{
    // The share of runs inside spec. A Warning counts as good: the lot moves on (R4).
    // "100m" makes it a decimal division. With whole numbers, 2 / 3 would be 0.
    public decimal? YieldPercent => Runs == 0 ? null : 100m * (Pass + Warning) / Runs;
}
