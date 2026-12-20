using MiniMes.Web.Domain;

namespace MiniMes.Web.Mcp.Dtos;

// A machine's alarm (R14), e.g. "Alarm (S5F1): Chamber pressure high".
public record AlarmDto(DateTimeOffset Time, string Text)
{
    public static AlarmDto From(EquipmentEvent alarm)
    {
        return new AlarmDto(McpTime.ToLocal(alarm.Timestamp), alarm.Comment);
    }
}
