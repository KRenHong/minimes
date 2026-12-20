namespace MiniMes.Web.Mcp;

// The database holds UTC. The AI assistant shows times to a person on this computer, so the tools
// give local time with its offset, e.g. 2026-12-20T09:56:26+08:00: readable, and still exact.
public static class McpTime
{
    // A DateTime read from SQL Server does not say that it is UTC, so SpecifyKind says it first.
    public static DateTimeOffset ToLocal(DateTime utc)
    {
        return new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToLocalTime();
    }
}
