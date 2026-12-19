namespace MiniMes.Web.Services;

// The statistics of one machine at one step with one recipe version. The version matters because
// each version has its own limits, and a Cpk across two sets of limits means nothing.
// StandardDeviation is null under 2 runs. Cpk is null then too, and when all runs are equal.
public record SpcSummary(
    string MachineCode, int StepSequence, string RecipeName, int RecipeVersion,
    int Runs, decimal Mean, decimal? StandardDeviation,
    decimal Lsl, decimal Usl, decimal? Cpk);
