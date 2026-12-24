using System.Diagnostics;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace MiniMes.Web.Observability;

// Task 09: one span, one count and one log line per MCP tool call, written once here instead of in
// each of the nine tools. The MCP SDK lets the app wrap its "call tool" handler with a filter (like
// a middleware, but only for tool calls); Program.cs adds this one with AddCallToolFilter.
public static class McpToolTelemetry
{
    // The AI can send any text as a lot number, so only something as short as a lot number (L0003)
    // is put on the span and in the log.
    private const int MaxLotNumberLength = 10;

    // Gets the next handler in the chain and returns a new handler that does the timing around it.
    public static McpRequestHandler<CallToolRequestParams, CallToolResult> Wrap(
        McpRequestHandler<CallToolRequestParams, CallToolResult> next)
    {
        return async (context, cancellationToken) =>
        {
            var toolName = context.Params?.Name ?? "unknown";
            var lotNumber = ReadLotNumber(context.Params);

            using var span = MesTelemetry.ActivitySource.StartActivity("mcp tool call");
            MesTelemetry.Tag(span, "mcp_tool", toolName);
            MesTelemetry.Tag(span, "source", "Mcp");
            MesTelemetry.Tag(span, "lot", lotNumber);

            // The tool's rule errors come back as a result with IsError (the AI must read them), so
            // "error" here is a refused or failed call, not necessarily a code error.
            var outcome = "error";
            try
            {
                var result = await next(context, cancellationToken);
                outcome = result.IsError == true ? "error" : "ok";
                return result;
            }
            finally
            {
                span?.SetTag("outcome", outcome);
                MesTelemetry.McpToolCalls.Add(1,
                    new KeyValuePair<string, object?>("tool", toolName),
                    new KeyValuePair<string, object?>("outcome", outcome));

                // The lot number is a structured property, so Grafana can filter on it. The tool's
                // other arguments (such as a reason) are free text and are not logged.
                // A static class cannot be a type argument (ILogger<T>), so the category is made from its Type.
                var logger = context.Services?.GetService<ILoggerFactory>()?.CreateLogger(typeof(McpToolTelemetry));
                logger?.LogInformation("MCP tool {McpTool} for lot {LotNumber} ended: {Outcome}",
                    toolName, lotNumber ?? "-", outcome);
            }
        };
    }

    // Most tools take a lotNumber argument. The SDK keeps the arguments as raw JSON values.
    private static string? ReadLotNumber(CallToolRequestParams? parameters)
    {
        if (parameters?.Arguments is null)
        {
            return null;
        }

        if (!parameters.Arguments.TryGetValue("lotNumber", out var value) || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var lotNumber = value.GetString();
        if (string.IsNullOrEmpty(lotNumber) || lotNumber.Length > MaxLotNumberLength)
        {
            return null;
        }

        return lotNumber;
    }
}