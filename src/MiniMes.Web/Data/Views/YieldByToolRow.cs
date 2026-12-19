namespace MiniMes.Web.Data.Views;

// One row of the SQL view vw_YieldByTool: the track-outs of one machine at one step, by result.
// A machine that is qualified for a step but has not run it yet has a row with zeros.
public class YieldByToolRow
{
    public required string MachineCode { get; set; }
    public int StepSequence { get; set; }
    public required string StepName { get; set; }
    public int Runs { get; set; }
    public int Pass { get; set; }
    public int Warning { get; set; }
    public int Fail { get; set; }

    // Pass and Warning count as good (R4). Null when there are no runs.
    public decimal? YieldPercent { get; set; }
}
