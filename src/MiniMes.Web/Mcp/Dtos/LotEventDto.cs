using MiniMes.Web.Domain;

namespace MiniMes.Web.Mcp.Dtos;

// One line of a lot's history. The recipe, version and limits are the ones copied onto the event at
// the time (R3), so they are still true after a new version was activated (R15).
public record LotEventDto(
    DateTimeOffset Time, string Type, int? StepSequence, string? MachineCode,
    string? RecipeName, int? RecipeVersion, decimal? Measurement, string? Unit, string? Result,
    decimal? Lsl, decimal? Lcl, decimal? Ucl, decimal? Usl,
    string UserName, string Source, string? Comment)
{
    // Needs the event's RouteStep and Equipment. unit is null for an event without a measurement.
    public static LotEventDto From(LotEvent lotEvent, string? unit)
    {
        return new LotEventDto(
            McpTime.ToLocal(lotEvent.Timestamp), lotEvent.Type.ToString(),
            lotEvent.RouteStep?.Sequence, lotEvent.Equipment?.Code,
            lotEvent.RecipeName, lotEvent.RecipeVersion, lotEvent.Measurement, unit, lotEvent.Result?.ToString(),
            lotEvent.LslAtTime, lotEvent.LclAtTime, lotEvent.UclAtTime, lotEvent.UslAtTime,
            lotEvent.UserName, lotEvent.Source.ToString(), lotEvent.Comment);
    }
}
