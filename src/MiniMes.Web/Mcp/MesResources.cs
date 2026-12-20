using System.ComponentModel;
using System.Text.Json;
using MiniMes.Web.Mcp.Dtos;
using MiniMes.Web.Services;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace MiniMes.Web.Mcp;

// An MCP resource is a document the AI can read by its URI, like a file. A tool is an action the AI
// calls with arguments. The route is reference data, so it is a resource.
[McpServerResourceType]
public class MesResources(MasterDataService masterDataService)
{
    private const string ProductCode = "BAW-2600A";

    // A URI without {placeholders} makes this a "direct resource": it is listed by resources/list.
    [McpServerResource(UriTemplate = "mes://route/BAW-2600A", Name = "route-BAW-2600A", Title = "Route of BAW-2600A", MimeType = "application/json")]
    [Description("The route of the product BAW-2600A: its steps in order, each step's recipe with all versions and "
        + "their limits (the active one is marked), and the machines qualified for each step.")]
    public async Task<string> GetRouteAsync()
    {
        var route = await masterDataService.GetRouteAsync(ProductCode)
            ?? throw new McpException($"There is no product {ProductCode}.");

        // The same JSON settings the SDK uses for tool results (camelCase names).
        return JsonSerializer.Serialize(RouteDto.From(route), McpJsonUtilities.DefaultOptions);
    }
}
