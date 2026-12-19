using MiniMes.Web.Domain;

namespace MiniMes.Web.Data.Views;

// One row of the SQL view vw_WipByStep: how many lots wait, run or are held at one step.
// A view row has no key, so EF Core can read it but never change it.
public class WipByStepRow
{
    public int StepSequence { get; set; }
    public required string StepName { get; set; }
    public LotStatus Status { get; set; }
    public int LotCount { get; set; }
}
