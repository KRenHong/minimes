using MiniMes.Web.Domain;

namespace MiniMes.Web.Services;

// What happened at a track-out, so the page can tell the user. HeldLotNumbers are the other lots
// that were held for containment (R5); the list is empty unless the result is Fail.
// StepSequence is the step the lot was tracked out of (Task 09 metrics): after the track-out the
// lot's CurrentStep is already the next step.
public record TrackOutOutcome(MeasurementResult Result, Lot Lot, string MachineCode, List<string> HeldLotNumbers, int StepSequence);
