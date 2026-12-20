using System.ComponentModel;
using MiniMes.Web.Domain;
using MiniMes.Web.Mcp.Dtos;
using MiniMes.Web.Services;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace MiniMes.Web.Mcp;

// R10, R11: the AI may only ask for a decision; an engineer approves or rejects it on the Holds page.
// See LotTools for how the SDK creates this class and why a DomainException becomes an McpException.
[McpServerToolType]
public class DispositionTools(LotService lotService)
{
    // Destructive = false: a request only adds a row and an event; nothing about the lot changes.
    [McpServerTool(Name = "request_disposition", Title = "Ask an engineer for a decision", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Asks an engineer to Release, Rework or Scrap a lot that is on hold. This does NOT change the lot: "
        + "it creates a pending request that an engineer approves or rejects on the Holds page, and the lot stays "
        + "on hold until then. Rework is only possible after a failed measurement, once. A lot can have one "
        + "pending request at a time.")]
    public async Task<DispositionRequestDto> RequestDispositionAsync(
        [Description("The lot number of a lot on hold, e.g. L0003.")] string lotNumber,
        [Description("Release, Rework or Scrap.")] string action,
        [Description("Why, in one or two sentences (at most 500 characters). The engineer reads it.")] string reason)
    {
        McpInput.CheckLotNumber(lotNumber);

        // The AI sends text. Only the three names count (any case); a number such as "1" does not.
        // A client can send null although the schema says the field is required: it counts as "".
        var actionText = action ?? "";
        var requestedAction = actionText.Trim().ToLowerInvariant() switch
        {
            "release" => DispositionAction.Release,
            "rework" => DispositionAction.Rework,
            "scrap" => DispositionAction.Scrap,
            _ => throw new McpException($"'{actionText}' is not a decision. Choose Release, Rework or Scrap.")
        };

        try
        {
            var request = await lotService.RequestDispositionAsync(lotNumber, requestedAction, reason, AiAssistant.Actor);
            return DispositionRequestDto.From(request, request.Lot.LotNumber);
        }
        catch (DomainException exception)
        {
            throw new McpException(exception.Message);
        }
    }
}
