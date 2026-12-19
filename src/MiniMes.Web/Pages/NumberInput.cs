using System.Globalization;

namespace MiniMes.Web.Pages;

// Numbers typed in a form: a measurement (R3) or a recipe limit (R15).
public static class NumberInput
{
    // The number is posted as text and read here. ASP.NET Core would read a decimal with the
    // computer's language setting, and on German Windows "200.5" would become 2005. A comma is
    // refused, because "1,015" can mean two different numbers. Exponents such as 1e3 are refused.
    public static bool TryParse(string? text, out decimal value)
    {
        const NumberStyles allowed = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint
            | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite;
        return decimal.TryParse(text, allowed, CultureInfo.InvariantCulture, out value);
    }
}
