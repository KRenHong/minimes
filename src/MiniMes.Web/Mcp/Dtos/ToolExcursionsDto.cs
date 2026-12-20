namespace MiniMes.Web.Mcp.Dtos;

// Q34: everything that went wrong on one machine, newest first, at most 50 of each kind.
public record ToolExcursionsDto(
    string MachineCode, bool NeedsCheck,
    List<ExcursionTrackOutDto> OutOfLimitTrackOuts, List<ExcursionHoldDto> HoldsCaused,
    List<string> CompletedLotsToReview);
