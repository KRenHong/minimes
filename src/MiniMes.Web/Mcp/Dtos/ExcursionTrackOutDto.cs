using MiniMes.Web.Domain;

namespace MiniMes.Web.Mcp.Dtos;

// A track-out with a Fail or a Warning (R3), with the limits it was judged against at the time.
public record ExcursionTrackOutDto(
    DateTimeOffset Time, string LotNumber, int? StepSequence, string? RecipeName, int? RecipeVersion,
    decimal? Measurement, string? Result, decimal? Lsl, decimal? Lcl, decimal? Ucl, decimal? Usl, string UserName)
{
    // Needs the event's Lot and RouteStep.
    public static ExcursionTrackOutDto From(LotEvent trackOut)
    {
        return new ExcursionTrackOutDto(
            McpTime.ToLocal(trackOut.Timestamp), trackOut.Lot.LotNumber, trackOut.RouteStep?.Sequence,
            trackOut.RecipeName, trackOut.RecipeVersion, trackOut.Measurement, trackOut.Result?.ToString(),
            trackOut.LslAtTime, trackOut.LclAtTime, trackOut.UclAtTime, trackOut.UslAtTime, trackOut.UserName);
    }
}
