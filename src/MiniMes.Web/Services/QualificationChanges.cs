namespace MiniMes.Web.Services;

// What a save of the qualification grid changed (R16), so the page can tell the user.
public record QualificationChanges(List<MachineStep> Added, List<MachineStep> Removed);
