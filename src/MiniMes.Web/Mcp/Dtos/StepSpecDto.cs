using MiniMes.Web.Domain;

namespace MiniMes.Web.Mcp.Dtos;

// The spec of one step, for get_step_spec. OtherVersions are all versions that are not active, newest
// first: the older ones, and a new one that an engineer has not activated yet (R15).
public record StepSpecDto(
    int StepSequence, string StepName, string RecipeName, List<string> QualifiedMachines,
    RecipeVersionDto ActiveVersion, List<RecipeVersionDto> OtherVersions)
{
    // Needs the step's Recipe.Versions and Qualifications with their Equipment.
    public static StepSpecDto From(RouteStep step)
    {
        return new StepSpecDto(
            step.Sequence, step.Name, step.Recipe.Name,
            step.Qualifications.Select(q => q.Equipment.Code).Order().ToList(),
            RecipeVersionDto.From(step.Recipe.GetActiveVersion()),
            step.Recipe.Versions
                .Where(v => !v.IsActive)
                .OrderByDescending(v => v.Version)
                .Select(RecipeVersionDto.From)
                .ToList());
    }
}
