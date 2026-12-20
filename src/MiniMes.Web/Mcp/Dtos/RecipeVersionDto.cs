using MiniMes.Web.Domain;

namespace MiniMes.Web.Mcp.Dtos;

// One version of a recipe with its limits (R15). Spec limits (Lsl, Usl) decide Fail, control limits
// (Lcl, Ucl) decide Warning (R3).
public record RecipeVersionDto(
    int Version, bool IsActive, string MeasurementName, string Unit,
    decimal Lsl, decimal Lcl, decimal Target, decimal Ucl, decimal Usl,
    DateTimeOffset CreatedAt, string CreatedBy)
{
    public static RecipeVersionDto From(RecipeVersion version)
    {
        return new RecipeVersionDto(
            version.Version, version.IsActive, version.MeasurementName, version.Unit,
            version.Lsl, version.Lcl, version.Target, version.Ucl, version.Usl,
            McpTime.ToLocal(version.CreatedAt), version.CreatedBy);
    }
}
