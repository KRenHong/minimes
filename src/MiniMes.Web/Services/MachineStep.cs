namespace MiniMes.Web.Services;

// One cell of the qualification grid: this machine may run this step (R16).
public record MachineStep(string MachineCode, int StepSequence);
