using System.Globalization;
using MiniMes.Web.Domain;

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
