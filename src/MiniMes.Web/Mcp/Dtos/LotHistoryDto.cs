namespace MiniMes.Web.Mcp.Dtos;

// A lot as it is now, and its history oldest first (R8), for get_lot_history.
public record LotHistoryDto(
    string LotNumber, string Status, string HoldKind, string? HoldReason, int? CurrentStepSequence,
    int WaferCount, int ReworkCount, DateTimeOffset CreatedAt, List<LotEventDto> Events);
