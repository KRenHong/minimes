using MiniMes.Web.Domain;

namespace MiniMes.Web.Services;

// Q34: everything that went wrong on one machine, newest first.
// OutOfLimitTrackOuts: its Fail and Warning track-outs (R3), each with its Lot and RouteStep.
// HoldsCaused: the Hold events its Fail results caused (R5: the failed lot and the contained lots),
// each with its Lot.
// CompletedLotsToReview: the completed lots that ran on it, while a failed measurement keeps it
// blocked (R5, the same lots as on Tools & SPC), the one that completed last first.
public record ToolExcursions(
    List<LotEvent> OutOfLimitTrackOuts, List<LotEvent> HoldsCaused, List<string> CompletedLotsToReview);
