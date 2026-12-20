using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using MiniMes.Web.Domain;
using MiniMes.Web.Services;
using ModelContextProtocol.Protocol;
using Xunit.Abstractions;

namespace MiniMes.Tests;

// Tester, Task 07 (PLAN.md section 10, R10): what the AI client sees at /mcp.
// - tools/list: exactly the 7 read tools and the 2 write tools, with descriptions and hints.
// - Errors: an unknown tool or method, bad arguments, an unknown resource or prompt give a JSON-RPC
//   error or a tool error, never an HTTP 500, and save nothing. These tests post raw JSON-RPC.
// - The resource mes://route/BAW-2600A is the stored route; the prompt investigate_hold is sensible.
[Collection(DatabaseCollection.Name)]
public class McpProtocolTests(MesTestDatabase database, ITestOutputHelper output) : IAsyncLifetime
{
    private const double ShortRun = 0.3;
    private static readonly Actor Engineer = new("eng.tan", UserRole.Engineer, EventSource.Web);

    private static readonly string[] ReadTools =
    [
        "get_lots_on_hold", "get_lot_history", "get_step_spec", "get_spc_summary",
        "get_yield_by_tool", "get_tool_excursions", "get_equipment_status"
    ];

    private readonly LotServiceCalls _calls = new(database);

    public Task InitializeAsync()
    {
        return database.ResetAsync();
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    // Section 10 + R10: 7 read tools marked read-only, and exactly two tools that write: hold_lot and
    // request_disposition. Every tool and every parameter has a description; every parameter is required.
    [Fact]
    public async Task R10_ToolsList_HasTheSevenReadTools_AndOnlyHoldLotAndRequestDispositionWrite()
    {
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);

        var tools = (await client.ListToolsAsync()).Select(t => t.ProtocolTool).ToList();

        Assert.Equal(ReadTools.Concat(["hold_lot", "request_disposition"]).Order(), tools.Select(t => t.Name).Order());
        Assert.Equal(["hold_lot", "request_disposition"], tools.Where(t => t.Annotations?.ReadOnlyHint != true).Select(t => t.Name).Order());
        foreach (var tool in tools.Where(t => ReadTools.Contains(t.Name)))
        {
            Assert.Equal((true, false), (tool.Annotations?.ReadOnlyHint, tool.Annotations?.DestructiveHint));
        }

        // A request changes nothing about the lot, so it is not destructive.
        Assert.Equal(false, tools.Single(t => t.Name == "request_disposition").Annotations?.DestructiveHint);
        Assert.NotNull(tools.Single(t => t.Name == "hold_lot").Annotations?.DestructiveHint);

        foreach (var tool in tools)
        {
            Assert.True((tool.Description ?? "").Length >= 40, $"{tool.Name} has too short a description");
            var schema = tool.InputSchema;
            var properties = schema.GetProperty("properties").EnumerateObject().ToList();
            foreach (var property in properties)
            {
                Assert.False(string.IsNullOrWhiteSpace(property.Value.GetProperty("description").GetString()), $"{tool.Name}.{property.Name}");
            }

            var required = schema.TryGetProperty("required", out var list) ? list.EnumerateArray().Select(r => r.GetString()).ToList() : [];
            Assert.Equal(properties.Select(p => p.Name).Order(), required.Order());
        }

        // The parameters PLAN.md names, with the right JSON types.
        Assert.Equal(["lotNumber", "reason"], Parameters(tools, "hold_lot"));
        Assert.Equal(["action", "lotNumber", "reason"], Parameters(tools, "request_disposition"));
        Assert.Equal(["lotNumber"], Parameters(tools, "get_lot_history"));
        Assert.Equal(["stepSequence"], Parameters(tools, "get_step_spec"));
        Assert.Equal(["machineCode"], Parameters(tools, "get_spc_summary"));
        Assert.Equal(["machineCode"], Parameters(tools, "get_tool_excursions"));
        Assert.Equal(["machineCode"], Parameters(tools, "get_equipment_status"));
        Assert.Empty(Parameters(tools, "get_lots_on_hold"));
        Assert.Empty(Parameters(tools, "get_yield_by_tool"));
        Assert.Equal("integer", tools.Single(t => t.Name == "get_step_spec").InputSchema
            .GetProperty("properties").GetProperty("stepSequence").GetProperty("type").GetString());

        // R10 in words: the write tools say that the AI cannot release.
        Assert.Contains("cannot release", tools.Single(t => t.Name == "hold_lot").Description);
        Assert.Contains("does NOT change the lot", tools.Single(t => t.Name == "request_disposition").Description);
    }

    // Raw JSON-RPC that a client could send. Each gets a JSON-RPC error or a tool error, never a 500,
    // and nothing is saved. Unknown tools and methods must be JSON-RPC errors (not tool results).
    [Theory]
    [InlineData("unknown tool", """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"release_lot","arguments":{"lotNumber":"L0003"}}}""", true)]
    [InlineData("unknown write tool", """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"track_out","arguments":{"lotNumber":"L0004","measurement":2600}}}""", true)]
    [InlineData("unknown method", """{"jsonrpc":"2.0","id":2,"method":"lots/release","params":{"lotNumber":"L0003"}}""", true)]
    [InlineData("tool without name", """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"arguments":{}}}""", true)]
    [InlineData("text for an integer", """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"get_step_spec","arguments":{"stepSequence":"abc"}}}""", false)]
    [InlineData("missing argument", """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"hold_lot","arguments":{"lotNumber":"L0003"}}}""", false)]
    [InlineData("no arguments", """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"request_disposition"}}""", false)]
    [InlineData("number for a text", """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"request_disposition","arguments":{"lotNumber":"L0003","action":1,"reason":"x"}}}""", false)]
    [InlineData("unknown resource", """{"jsonrpc":"2.0","id":2,"method":"resources/read","params":{"uri":"mes://route/OTHER-1"}}""", true)]
    [InlineData("unknown prompt", """{"jsonrpc":"2.0","id":2,"method":"prompts/get","params":{"name":"release_everything"}}""", true)]
    [InlineData("prompt without lot", """{"jsonrpc":"2.0","id":2,"method":"prompts/get","params":{"name":"investigate_hold","arguments":{}}}""", false)]
    public async Task R10_BadJsonRpcCalls_GetAnError_NeverA500_AndSaveNothing(string what, string request, bool mustBeJsonRpcError)
    {
        await using var app = TestApp.Start(database, ShortRun);
        var http = app.CreateClient();
        var sessionId = await InitializeAsync(http);
        var before = await _calls.ReadEverythingAsync();

        var (status, body, _) = await PostAsync(http, sessionId, request);

        output.WriteLine($"{what}: HTTP {(int)status} {body}");
        Assert.True(status == HttpStatusCode.OK, $"{what}: HTTP {(int)status} {body}");
        var answer = RpcAnswer(body);
        Assert.Equal(2, answer.GetProperty("id").GetInt32());
        var isJsonRpcError = answer.TryGetProperty("error", out var error);
        var isToolError = answer.TryGetProperty("result", out var result)
            && result.TryGetProperty("isError", out var isError) && isError.GetBoolean();
        Assert.True(isJsonRpcError || (!mustBeJsonRpcError && isToolError), $"{what}: {body}");
        if (isJsonRpcError)
        {
            Assert.True(error.GetProperty("code").GetInt32() < 0, body);
            Assert.False(string.IsNullOrWhiteSpace(error.GetProperty("message").GetString()), body);
            Assert.DoesNotContain("   at ", error.GetProperty("message").GetString());
        }

        Assert.Equal(before, await _calls.ReadEverythingAsync());
    }

    // A body that is not JSON is a client error (4xx), not a server error.
    [Fact]
    public async Task BrokenJson_IsAClientError_NotA500()
    {
        await using var app = TestApp.Start(database, ShortRun);
        var http = app.CreateClient();
        var sessionId = await InitializeAsync(http);

        var (status, body, _) = await PostAsync(http, sessionId, "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":");

        output.WriteLine($"broken JSON: HTTP {(int)status} {body}");
        Assert.True((int)status < 500, $"HTTP {(int)status} {body}");
        if (status == HttpStatusCode.OK)
        {
            Assert.True(RpcAnswer(body).TryGetProperty("error", out _), body);
        }
    }

    // The resource is the stored route: product, steps, every recipe version with limits and the active
    // one marked, and the qualification. Checked after ALN-1000 v3 was created and activated (R15).
    [Fact]
    public async Task R15_Resource_Route_MatchesSql_AfterV3IsActivated()
    {
        await using (var db = database.CreateContext())
        {
            await new MasterDataService(db).CreateVersionAsync(20, 988m, 994m, 1000m, 1006m, 1012m, Engineer);
        }

        await using (var db = database.CreateContext())
        {
            await new MasterDataService(db).ActivateVersionAsync(20, 3, Engineer);
        }

        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);

        var contents = Assert.IsType<TextResourceContents>(Assert.Single((await client.ReadResourceAsync("mes://route/BAW-2600A")).Contents));
        var route = JsonDocument.Parse(contents.Text).RootElement;

        Assert.Equal(
            Assert.Single(await SqlRows.ReadAsync(database, "SELECT p.Code, p.Name, r.Name, r.Version FROM Routes r JOIN Products p ON p.Id = r.ProductId")),
            SqlRows.Line(route, "productCode", "productName", "routeName", "routeVersion"));

        var steps = route.GetProperty("steps").EnumerateArray().ToList();
        Assert.Equal(
            await SqlRows.ReadAsync(database, "SELECT s.Sequence, s.Name, s.ShortName, c.Name FROM RouteSteps s JOIN Recipes c ON c.RouteStepId = s.Id ORDER BY s.Sequence"),
            steps.Select(s => SqlRows.Line(s, "sequence", "name", "shortName", "recipeName")));

        var versions = new List<string>();
        foreach (var step in steps)
        {
            foreach (var version in step.GetProperty("versions").EnumerateArray())
            {
                versions.Add(SqlRows.Json(step, "sequence") + " | " + SqlRows.Line(version,
                    "version", "isActive", "measurementName", "unit", "lsl", "lcl", "target", "ucl", "usl", "createdAt", "createdBy"));
            }
        }

        Assert.Equal(await SqlRows.ReadAsync(database, """
            SELECT s.Sequence, v.Version, v.IsActive, v.MeasurementName, v.Unit, v.Lsl, v.Lcl, v.Target, v.Ucl, v.Usl, v.CreatedAt, v.CreatedBy
            FROM RecipeVersions v JOIN Recipes c ON c.Id = v.RecipeId JOIN RouteSteps s ON s.Id = c.RouteStepId
            ORDER BY s.Sequence, v.Version DESC
            """), versions);
        Assert.Contains("20 | 3 | 1 | AlN thickness | nm | 988 | 994 | 1000 | 1006 | 1012", versions.Single(v => v.StartsWith("20 | 3 |")));
        Assert.StartsWith("20 | 2 | 0 |", versions.Single(v => v.StartsWith("20 | 2 |")));

        var qualification = steps.SelectMany(s => s.GetProperty("qualifiedMachines").EnumerateArray()
            .Select(m => SqlRows.Json(s, "sequence") + " | " + m.GetString())).ToList();
        Assert.Equal(await SqlRows.ReadAsync(database, """
            SELECT s.Sequence, e.Code FROM EquipmentQualifications q JOIN Equipment e ON e.Id = q.EquipmentId
            JOIN RouteSteps s ON s.Id = q.RouteStepId ORDER BY s.Sequence, e.Code
            """), qualification);
    }

    // The prompt for an unknown lot still gives the instructions (it reads nothing itself); the first
    // tool it names then says clearly that there is no such lot. It never claims a release.
    [Fact]
    public async Task R10_Prompt_InvestigateHold_UnknownLot_GivesTheSteps_AndTheHistoryToolSaysThereIsNoSuchLot()
    {
        await using var app = TestApp.Start(database, ShortRun);
        await using var client = await McpTestClient.ConnectAsync(app);

        var prompt = await client.GetPromptAsync("investigate_hold", new Dictionary<string, object?> { ["lotNumber"] = "L9999" });

        var text = Assert.IsType<TextContentBlock>(Assert.Single(prompt.Messages).Content).Text;
        Assert.Contains("L9999", text);
        Assert.Contains("get_lot_history", text);
        Assert.Contains("never say that the lot was released", text);
        Assert.DoesNotContain("was released.", text.Replace("never say that the lot was released.", ""));
        var history = await McpTestClient.CallAsync(client, "get_lot_history", new() { ["lotNumber"] = "L9999" });
        Assert.StartsWith("There is no lot L9999.", McpTestClient.Error(history, "get_lot_history"));
    }

    private static List<string> Parameters(List<Tool> tools, string name)
    {
        return tools.Single(t => t.Name == name).InputSchema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order().ToList();
    }

    // The MCP handshake by hand: initialize, then the "initialized" notification. Returns the session
    // id, or null when the server runs without sessions.
    private static async Task<string?> InitializeAsync(HttpClient http)
    {
        var (status, body, sessionId) = await PostAsync(http, null, """
            {"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"tester","version":"1.0"}}}
            """);
        Assert.True(status == HttpStatusCode.OK, $"initialize: HTTP {(int)status} {body}");
        Assert.True(RpcAnswer(body).TryGetProperty("result", out _), body);

        var (notified, notifiedBody, _) = await PostAsync(http, sessionId, """{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        Assert.True((int)notified < 300, $"initialized: HTTP {(int)notified} {notifiedBody}");
        return sessionId;
    }

    private static async Task<(HttpStatusCode Status, string Body, string? SessionId)> PostAsync(HttpClient http, string? sessionId, string json)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        if (sessionId is not null)
        {
            request.Headers.Add("Mcp-Session-Id", sessionId);
            request.Headers.Add("MCP-Protocol-Version", "2025-06-18");
        }

        using var response = await http.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        var newSessionId = response.Headers.TryGetValues("Mcp-Session-Id", out var values) ? values.First() : sessionId;
        return (response.StatusCode, body, newSessionId);
    }

    // The answer is plain JSON, or an event stream whose "data:" line holds the JSON.
    private static JsonElement RpcAnswer(string body)
    {
        var json = body.TrimStart().StartsWith('{')
            ? body
            : body.Split('\n').Last(line => line.StartsWith("data:"))["data:".Length..];
        return JsonDocument.Parse(json).RootElement;
    }
}
