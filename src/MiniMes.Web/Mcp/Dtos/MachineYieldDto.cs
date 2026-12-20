using MiniMes.Web.Services;

namespace MiniMes.Web.Mcp.Dtos;

// The track-outs of one machine at one step, counted by result (from the view vw_YieldByTool).
// YieldPercent counts Pass and Warning as good (R4), rounded to 2 decimals; null without runs.
public record MachineYieldDto(
    string MachineCode, int StepSequence, string StepName,
    int Runs, int Pass, int Warning, int Fail, decimal? YieldPercent)
{
    public static MachineYieldDto From(MachineYield machineYield)
    {
        // "is { } percent" is true only when YieldPercent has a value, and names that value.
        var yieldPercent = machineYield.YieldPercent is { } percent ? Math.Round(percent, 2) : (decimal?)null;

        return new MachineYieldDto(
            machineYield.MachineCode, machineYield.StepSequence, machineYield.StepName,
            machineYield.Runs, machineYield.Pass, machineYield.Warning, machineYield.Fail, yieldPercent);
    }
}
