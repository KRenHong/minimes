using System.Diagnostics;
using System.Diagnostics.Metrics;
using Sentry;

namespace MiniMes.Web.Observability;

// Task 09 (PLAN.md section 11): the app's own spans and metrics, all under the name "MiniMes".
// ActivitySource and Meter are part of .NET itself (System.Diagnostics), not of OpenTelemetry:
// the code below only records. OpenTelemetry, set up in Program.cs, listens to the name "MiniMes"
// and exports what it hears. With no OTLP endpoint nobody listens, StartActivity returns null and
// a counter's Add does nothing, so the same code runs in the tests at almost no cost.
public static class MesTelemetry
{
    public const string Name = "MiniMes";

    // Traces: one span per track-out, per equipment message and per MCP tool call.
    public static readonly ActivitySource ActivitySource = new(Name);

    public static readonly Meter Meter = new(Name);

    // PLAN.md section 11: never a lot number as a metric label. Every distinct label value makes
    // a new time series in Grafana, and lot numbers never stop growing. The lot number goes on the
    // span instead (a span is one event, so a unique value there costs nothing extra).
    public static readonly Counter<long> TrackOuts =
        Meter.CreateCounter<long>("mes_trackouts_total", description: "Track-outs by step, machine, result and source.");

    // OpenTelemetry exports histograms of long or double only, so the decimal measurement is turned
    // into a double here, at the edge. The MES itself keeps decimal for every measurement and limit.
    public static readonly Histogram<double> Measurements =
        Meter.CreateHistogram<double>("mes_measurement", description: "Measured values at track-out, by step and machine.");

    public static readonly Counter<long> EquipmentMessages =
        Meter.CreateCounter<long>("mes_equipment_messages_total", description: "SECS/GEM messages received from machines.");

    public static readonly Counter<long> McpToolCalls =
        Meter.CreateCounter<long>("mes_mcp_tool_calls_total", description: "MCP tool calls by tool and outcome.");

    // Puts one fact (lot, step, tool, source, mcp_tool) in two places: on the span, for Grafana, and
    // on the Sentry scope, so an error that happens later in the same request or message carries it
    // as a tag. Both calls do nothing when their tool is off (span is null, Sentry not started).
    public static void Tag(Activity? span, string name, string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        span?.SetTag(name, value);
        SentrySdk.ConfigureScope(scope => scope.SetTag(name, value));
    }
}
