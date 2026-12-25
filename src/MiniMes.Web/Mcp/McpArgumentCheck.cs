using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace MiniMes.Web.Mcp;

// Checks a tool call's arguments against the tool's own schema before the MCP SDK reads them.
//
// Why: when the AI leaves out an argument, or sends a number where a text is expected, the SDK throws
// and logs that at Error. Sentry then shows a caller's mistake as if it were a bug in this code. A
// Sentry filter cannot tell the two apart, because a real bug in a tool can throw the same exception
// type. So the call is refused here, before anything throws, and the AI is told what to correct.
//
// null and "" are let through for a text: the tool's own checks (McpInput) already answer those.
public static class McpArgumentCheck
{
    // Gets the next handler in the chain and returns a new handler that does the check first.
    public static McpRequestHandler<CallToolRequestParams, CallToolResult> Wrap(
        McpRequestHandler<CallToolRequestParams, CallToolResult> next)
    {
        return async (context, cancellationToken) =>
        {
            // No matching tool (an unknown name): the SDK answers that itself with a JSON-RPC error.
            if (context.MatchedPrimitive is McpServerTool tool)
            {
                var problem = FindProblem(tool.ProtocolTool.InputSchema, context.Params?.Arguments);
                if (problem is not null)
                {
                    return Refuse(tool.ProtocolTool.Name, problem);
                }
            }

            return await next(context, cancellationToken);
        };
    }

    // Returns what is wrong with the first bad argument, or null when all are fine.
    private static string? FindProblem(JsonElement schema, IDictionary<string, JsonElement>? arguments)
    {
        // A tool without parameters has no "required" list.
        if (!schema.TryGetProperty("required", out var requiredNames))
        {
            return null;
        }

        foreach (var requiredName in requiredNames.EnumerateArray())
        {
            var name = requiredName.GetString() ?? "";
            var parameter = schema.GetProperty("properties").GetProperty(name);
            var description = parameter.GetProperty("description").GetString();

            if (arguments is null || !arguments.TryGetValue(name, out var value))
            {
                return $"The argument {name} is missing. {description}";
            }

            var type = parameter.GetProperty("type").ToString();
            if (type == "integer" && !IsWholeNumber(value))
            {
                return $"The argument {name} must be a whole number. {description}";
            }

            if (type == "string" && value.ValueKind != JsonValueKind.String && value.ValueKind != JsonValueKind.Null)
            {
                return $"The argument {name} must be a text. {description}";
            }
        }

        return null;
    }

    // The SDK also reads a number sent as text ("20"), so that stays allowed.
    private static bool IsWholeNumber(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Number)
        {
            return value.TryGetInt32(out _);
        }

        return value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out _);
    }

    // A tool error (not a protocol error), so the AI reads the message and can try again. It starts
    // with the same words the SDK writes for an McpException, so all refusals look alike.
    private static CallToolResult Refuse(string toolName, string problem)
    {
        return new CallToolResult
        {
            IsError = true,
            Content = [new TextContentBlock { Text = $"An error occurred invoking '{toolName}': {problem}" }]
        };
    }
}
