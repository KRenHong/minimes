using MiniMes.Web.Domain;
using MiniMes.Web.Services;

namespace MiniMes.Web.Mcp;

// How the AI assistant appears in the MES. Every MCP tool acts as this actor, so the services' role
// checks decide what the assistant may do (R10: only a manual hold and a disposition request).
public static class AiAssistant
{
    // R10: MCP actions use user ai-assistant, source Mcp.
    public static readonly Actor Actor = new("ai-assistant", UserRole.Assistant, EventSource.Mcp);

    // PLAN.md section 10: result lists are capped at 50 rows.
    public const int MaxRows = 50;

    // get_equipment_status shows the last 20 messages (PLAN.md section 10).
    public const int MessageCount = 20;
}
