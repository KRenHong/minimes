namespace MiniMes.Web.Domain;

// R6, R10, R11, R12: the text a person gives with a decision, a request or a manual hold. It is
// checked here, so every caller gets the same message: the web pages and the AI assistant (MCP).
public static class ReasonText
{
    // Also the length of the database columns. A longer text would fail as a database error.
    public const int MaxLength = 500;

    // Returns the text as it will be stored. missingMessage differs per action.
    public static string Clean(string? text, string missingMessage)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new DomainException(missingMessage);
        }

        // A browser counts a line break as one character but sends two (\r\n). Without this, a
        // text that just fits the form would be refused here.
        var clean = text.Trim().ReplaceLineEndings("\n");

        if (clean.Length > MaxLength)
        {
            throw new DomainException($"The reason can have at most {MaxLength} characters. This one has {clean.Length}.");
        }

        return clean;
    }
}
