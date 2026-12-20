using MiniMes.Web.Domain;

namespace MiniMes.Web.Mcp.Dtos;

// One lot on hold, for get_lots_on_hold. PendingRequest is null when no request waits for an engineer.
public record HeldLotDto(
    string LotNumber, int? StepSequence, string? StepName, string HoldKind, string? HoldReason,
    int WaferCount, int ReworkCount, DispositionRequestDto? PendingRequest)
{
    // Needs CurrentStep and the lot's pending requests (LotService.GetHeldLotsAsync loads only those).
    public static HeldLotDto From(Lot lot)
    {
        var pending = lot.DispositionRequests.SingleOrDefault(r => r.Status == RequestStatus.Pending);

        return new HeldLotDto(
            lot.LotNumber, lot.CurrentStep?.Sequence, lot.CurrentStep?.Name, lot.HoldKind.ToString(), lot.HoldReason,
            lot.WaferCount, lot.ReworkCount,
            pending is null ? null : DispositionRequestDto.From(pending, lot.LotNumber));
    }
}
