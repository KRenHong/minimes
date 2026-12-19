namespace MiniMes.Web.Data.Views;

// One row of the SQL view vw_SpcByTool: the statistics of one machine at one step with one recipe
// version (Q23). Each version has its own limits, so its runs are never mixed with another one.
// StandardDeviation is null under 2 runs. Cpk is null then too, and when the standard deviation
// is 0, as in SpcStatistics.
public class SpcByToolRow
{
    public required string MachineCode { get; set; }
    public int StepSequence { get; set; }
    public required string RecipeName { get; set; }
    public int RecipeVersion { get; set; }
    public int Runs { get; set; }
    public decimal Mean { get; set; }
    public decimal? StandardDeviation { get; set; }
    public decimal Lsl { get; set; }
    public decimal Usl { get; set; }
    public decimal? Cpk { get; set; }
}
