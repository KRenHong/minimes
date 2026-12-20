using MiniMes.Web.Domain;

namespace MiniMes.Web.Mcp.Dtos;

// A hold that a failed measurement caused (R5): the failed lot itself ("Auto hold: ...") or a lot held
// for containment ("Containment: ..."). LotStatusNow shows whether an engineer has decided since.
public record ExcursionHoldDto(DateTimeOffset Time, string LotNumber, string? Comment, string LotStatusNow)
{
    // Needs the event's Lot.
    public static ExcursionHoldDto From(LotEvent hold)
    {
        return new ExcursionHoldDto(McpTime.ToLocal(hold.Timestamp), hold.Lot.LotNumber, hold.Comment, hold.Lot.Status.ToString());
    }
}
