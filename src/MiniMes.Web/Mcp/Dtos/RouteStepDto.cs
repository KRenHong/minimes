using MiniMes.Web.Domain;

namespace MiniMes.Web.Mcp.Dtos;

// One step of the route with its recipe, all of its versions (newest first) and the machines that are
// qualified for it (R16).
public record RouteStepDto(
    int Sequence, string Name, string ShortName, string RecipeName,
    List<string> QualifiedMachines, List<RecipeVersionDto> Versions)
{
    // Needs the step's Recipe.Versions and Qualifications with their Equipment.
    public static RouteStepDto From(RouteStep step)
    {
        return new RouteStepDto(
            step.Sequence, step.Name, step.ShortName, step.Recipe.Name,
            step.Qualifications.Select(q => q.Equipment.Code).Order().ToList(),
            step.Recipe.Versions.OrderByDescending(v => v.Version).Select(RecipeVersionDto.From).ToList());
    }
}
