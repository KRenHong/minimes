namespace MiniMes.Web.Mcp.Dtos;

// One machine now, for get_equipment_status. State is "Idle", "Processing L0006" or "Blocked", as on
// the Equipment page. FailReason and AlarmReason are the open reasons for a block (R5, R14), null when
// there is none. LastAlarm is the newest alarm, also when it was cleared since.
public record EquipmentStatusDto(
    string MachineCode, string Name, bool IsSimulated, string State, bool NeedsCheck,
    List<string> RunningLots, List<int> QualifiedSteps,
    string? FailReason, string? AlarmReason, AlarmDto? LastAlarm,
    List<EquipmentMessageDto> LastMessages);
