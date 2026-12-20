using MiniMes.Web.Domain;

namespace MiniMes.Web.Mcp.Dtos;

// One SECS/GEM-style message in a machine's log (R8), e.g. "S6F11" "ProcessComplete".
public record EquipmentMessageDto(
    DateTimeOffset Time, string Direction, string Code, string Name, string? LotNumber, string Body)
{
    // Needs the message's Lot.
    public static EquipmentMessageDto From(EquipmentMessage message)
    {
        return new EquipmentMessageDto(
            McpTime.ToLocal(message.Timestamp), message.Direction.ToString(), $"S{message.Stream}F{message.Function}",
            message.Name, message.Lot?.LotNumber, message.Body);
    }
}
