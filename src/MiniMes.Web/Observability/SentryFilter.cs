using MiniMes.Web.Domain;
using ModelContextProtocol;
using Sentry;

namespace MiniMes.Web.Observability;

// PLAN.md section 11: Sentry is for code errors only. A rule that says no (DomainException), a hold
// and an equipment alarm are normal business events: they are in the lot history and the logs, and
// must never become a Sentry issue. Holds and alarms are never exceptions, and the app logs them at
// Information or Warning, below the Error level that makes a Sentry event (see Program.cs). This
// filter catches the rest: any event whose exception is a rule's "no".
public static class SentryFilter
{
    // Sentry calls this just before it sends an event. Returning null drops the event.
    public static SentryEvent? DropBusinessEvents(SentryEvent sentryEvent, SentryHint hint)
    {
        if (IsBusinessEvent(sentryEvent.Exception))
        {
            return null;
        }

        return sentryEvent;
    }

    // EF Core's category for the SQL commands it runs.
    public const string DatabaseCommandCategory = "Microsoft.EntityFrameworkCore.Database.Command";

    // Sentry calls this for every log line before it becomes a Sentry event or breadcrumb. Returning
    // true drops the line (for Sentry only; the console and Grafana still get it).
    //
    // Why: R1 (two lots created at the same moment), R10 (two AI requests at once) and the master data
    // rules let the database's unique index say no. EF Core logs such a failure at Error BEFORE the
    // service turns it into a DomainException, so the log line could become a Sentry issue for a normal
    // rule rejection. Sentry's own EF Core filter drops SaveChangesFailed, QueryIterationFailed and
    // InvalidIncludePathError, but not EF's CommandError line (category Database.Command). In a
    // duplicate-key race with EF Core 10.0.16 only SaveChangesFailed appeared, so this filter is a
    // safety net in case EF also logs the failed command.
    // A real database error is still reported: unhandled, Sentry's middleware captures the exception
    // itself; in the equipment handler, its own LogError (category MiniMes...) still becomes an event.
    // Only Error and above are dropped, so the Information lines stay as breadcrumbs.
    public static bool DropDatabaseCommandErrors(string category, LogLevel level, EventId eventId, Exception? exception)
    {
        return category == DatabaseCommandCategory && level >= LogLevel.Error;
    }

    // The MCP tools turn a DomainException into an McpException, whose message goes back to the AI
    // as a tool error (see LotTools). That is the same rule's "no", so it is dropped too. The loop
    // follows InnerException, so a rule's "no" wrapped in another exception is found as well.
    private static bool IsBusinessEvent(Exception? exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is DomainException or McpException)
            {
                return true;
            }
        }

        return false;
    }
}
