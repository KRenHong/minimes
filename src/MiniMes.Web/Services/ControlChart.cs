using MiniMes.Web.Domain;

namespace MiniMes.Web.Services;

// Everything that the control chart draws. Version has the limits, the unit and the name of the
// measurement. The points are in the order of the runs.
// Summary has its spec limits from the events and Version has them from the recipe. They are always
// equal, because a recipe version is never edited (R15).
public record ControlChart(SpcSummary Summary, RecipeVersion Version, List<SpcPoint> Points);
