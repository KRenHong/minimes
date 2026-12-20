using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace MiniMes.Tests;

// An MCP client from the official C# SDK, connected to the app's real /mcp endpoint over the
// Streamable HTTP transport. The HttpClient comes from WebApplicationFactory, so the requests go
// through the whole ASP.NET Core pipeline in memory, without a network port.
public static class McpTestClient
{
    public static async Task<McpClient> ConnectAsync(WebApplicationFactory<Program> app)
    {
        var http = app.CreateClient();
        var baseAddress = http.BaseAddress ?? throw new InvalidOperationException("The test client has no base address.");
        var options = new HttpClientTransportOptions
        {
            Endpoint = new Uri(baseAddress, "/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp
        };

        // ownsHttpClient: true, so disposing the client also disposes the HttpClient.
        var transport = new HttpClientTransport(options, http, NullLoggerFactory.Instance, ownsHttpClient: true);
        return await McpClient.CreateAsync(transport);
    }

    public static async Task<CallToolResult> CallAsync(McpClient client, string tool, Dictionary<string, object?>? arguments = null)
    {
        return await client.CallToolAsync(tool, arguments ?? []);
    }

    // The tool's answer is one text block with JSON in it.
    public static string Text(CallToolResult result)
    {
        return Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
    }

    public static JsonElement Json(CallToolResult result)
    {
        Assert.True(result.IsError is not true, $"The tool answered with an error: {Text(result)}");
        return JsonDocument.Parse(Text(result)).RootElement;
    }

    // A tool error: isError true, and the text "An error occurred invoking '<tool>': " (written by the
    // SDK for an McpException) followed by the rule's own message, which this returns.
    public static string Error(CallToolResult result, string tool)
    {
        Assert.True(result.IsError is true, $"Expected an error, got: {Text(result)}");
        var text = Text(result);
        var prefix = $"An error occurred invoking '{tool}': ";
        Assert.StartsWith(prefix, text);
        return text[prefix.Length..];
    }
}
