namespace MiniMes.Web.Domain;

// Why a lot is on hold. The kind decides what an engineer may do with it (R6):
// rework, for example, is only possible after a Fail.
public enum HoldKind
{
    None,
    Fail,
    Containment,
    Manual,
    EquipmentAlarm
}
