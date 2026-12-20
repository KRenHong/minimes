using MiniMes.Web.Services;

namespace MiniMes.Web.Mcp.Dtos;

// The statistics of one machine at one step with one recipe version (from the view vw_SpcByTool).
// StandardDeviation and Cpk are null under 2 runs; Cpk is also null when all runs are equal.
public record SpcSummaryDto(
    string MachineCode, int StepSequence, string RecipeName, int RecipeVersion,
    int Runs, decimal Mean, decimal? StandardDeviation, decimal Lsl, decimal Usl, decimal? Cpk)
{
    public static SpcSummaryDto From(SpcSummary summary)
    {
        return new SpcSummaryDto(
            summary.MachineCode, summary.StepSequence, summary.RecipeName, summary.RecipeVersion,
            summary.Runs, summary.Mean, summary.StandardDeviation, summary.Lsl, summary.Usl, summary.Cpk);
    }
}
