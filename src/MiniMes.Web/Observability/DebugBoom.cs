using System.Diagnostics;

namespace MiniMes.Web.Observability;

// PLAN.md section 11: /debug/boom throws a test exception, so the owner can see one real error in
// Sentry, with its stack trace (this file and line) and its tags. Program.cs maps it only in
// Development; in any other environment the address does not exist (404).
public static class DebugBoom
{
    public static IResult Throw()
    {
        // Activity.Current is the span ASP.NET Core opened for this request (null without Grafana).
        MesTelemetry.Tag(Activity.Current, "source", "Web");

        // Not a DomainException: this must reach Sentry, like a real programming mistake would.
        throw new InvalidOperationException("Test exception from /debug/boom (Task 09). Not a real error.");
    }
}
