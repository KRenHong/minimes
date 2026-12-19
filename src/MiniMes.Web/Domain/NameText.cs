namespace MiniMes.Web.Domain;

// R17: a name typed on the Master data page, such as a step, recipe or measurement name, or a unit.
// It is checked here, so every caller gets the same message instead of a database error.
public static class NameText
{
    // Also the length of the database columns for names and units.
    public const int MaxLength = 100;

    // Returns the text as it will be stored. "what" names the field in the message, e.g. "step name".
    public static string Clean(string? text, string what)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new DomainException($"Enter the {what}.");
        }

        var clean = text.Trim();

        if (clean.Length > MaxLength)
        {
            throw new DomainException($"The {what} can have at most {MaxLength} characters. This one has {clean.Length}.");
        }

        return clean;
    }
}
