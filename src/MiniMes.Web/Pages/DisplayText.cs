using System.Globalization;
using MiniMes.Web.Domain;
using MiniMes.Web.Equipment;

namespace MiniMes.Web.Pages;

// How values are written on the pages.
public static class DisplayText
{
    // The database returns 985.0000; people expect 985. The invariant culture always writes a
    // decimal point, whatever the Windows language setting is.
    public static string Number(decimal value)
    {
        return value.ToString("0.####", CultureInfo.InvariantCulture);
    }

    // Always two decimals, as people write a Cpk: 0.10, not 0.1.
    public static string Cpk(decimal value)
    {
        return value.ToString("0.00", CultureInfo.InvariantCulture);
    }

    // The database holds UTC and the pages show local time. A DateTime read from SQL Server does
    // not say which of the two it is; ToLocalTime then takes it as UTC.
    public static string Time(DateTime utc)
    {
        return utc.ToLocalTime().ToString("dd MMM HH:mm", CultureInfo.InvariantCulture);
    }

    // For the message log, where messages are seconds apart.
    public static string TimeWithSeconds(DateTime utc)
    {
        return utc.ToLocalTime().ToString("dd MMM HH:mm:ss", CultureInfo.InvariantCulture);
    }

    public static string EventType(LotEventType type)
    {
        return type switch
        {
            LotEventType.TrackIn => "Track in",
            LotEventType.TrackOut => "Track out",
            LotEventType.DispositionRequested => "AI request",
            LotEventType.DispositionRejected => "AI request rejected",
            _ => type.ToString()
        };
    }

    public static string HoldKind(HoldKind kind)
    {
        return kind switch
        {
            Domain.HoldKind.Fail => "Failed measurement",
            Domain.HoldKind.Containment => "Tool containment",
            Domain.HoldKind.EquipmentAlarm => "Equipment alarm",
            _ => kind.ToString()
        };
    }

    public static string NextResult(SimulatedResult result)
    {
        return result == SimulatedResult.OutOfSpec ? "Out of spec" : result.ToString();
    }

    public static string Status(LotStatus status)
    {
        return status switch
        {
            LotStatus.InProcess => "In process",
            LotStatus.OnHold => "On hold",
            _ => status.ToString()
        };
    }
}
