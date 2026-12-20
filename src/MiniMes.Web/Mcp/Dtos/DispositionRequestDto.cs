using MiniMes.Web.Domain;

namespace MiniMes.Web.Mcp.Dtos;

// A request for an engineer's decision (R10, R11). Enums are sent as their names, so the AI reads
// "Release" and "Pending", not 0 and 0.
public record DispositionRequestDto(
    int RequestId, string LotNumber, string Action, string Status, string Reason,
    string RequestedBy, string Source, DateTimeOffset CreatedAt)
{
    public static DispositionRequestDto From(DispositionRequest request, string lotNumber)
    {
        return new DispositionRequestDto(
            request.Id, lotNumber, request.RequestedAction.ToString(), request.Status.ToString(), request.Reason,
            request.RequestedBy, request.Source.ToString(), McpTime.ToLocal(request.CreatedAt));
    }
}
