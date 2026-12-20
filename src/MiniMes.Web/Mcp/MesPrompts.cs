using System.ComponentModel;
using ModelContextProtocol.Server;

namespace MiniMes.Web.Mcp;

// An MCP prompt is a ready-made instruction that a person picks in the AI client (e.g. as a slash
// command). The server only returns the text; the AI then calls the tools itself.
[McpServerPromptType]
public static class MesPrompts
{
    [McpServerPrompt(Name = "investigate_hold", Title = "Investigate a held lot")]
    [Description("Investigates why a lot is on hold: its history, then the SPC summary and status of the machine, "
        + "then the machine's excursions, and suggests a likely cause. It never releases the lot.")]
    public static string InvestigateHold(
        [Description("The lot on hold, e.g. L0003.")] string lotNumber)
    {
        // R10: the AI may suggest and ask, never decide.
        return $"""
            Investigate why lot {lotNumber} is on hold in the Mini MES. Use the MES tools in this order:
            1. get_lot_history for {lotNumber}: find the hold, its kind and reason, and the machine of the
               track-out that caused it (for a containment hold, the machine named in the reason).
            2. get_spc_summary and get_equipment_status for that machine.
            3. get_tool_excursions for that machine.
            Then suggest the most likely cause in a few sentences: say which facts support it and how sure
            you are.
            You cannot release, rework or scrap a lot, and you must never say that the lot was released.
            If a decision is needed, you may only ask for one with request_disposition; an engineer approves
            or rejects it on the Holds page.
            """;
    }
}
