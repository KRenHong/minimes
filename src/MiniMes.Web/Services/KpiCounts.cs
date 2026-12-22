namespace MiniMes.Web.Services;

// The four numbers at the top of the Dashboard. Wip is Waiting plus InProcess.
public record KpiCounts(int Wip, int OnHold, int Completed, int MachinesToCheck);
