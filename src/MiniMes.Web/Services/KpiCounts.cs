namespace MiniMes.Web.Services;

// The four numbers at the top of the Lots page. Wip is Waiting plus InProcess.
public record KpiCounts(int Wip, int OnHold, int Completed, int MachinesToCheck);
