using MiniMes.Web.Domain;

namespace MiniMes.Web.Services;

// What happened after a decision (R6), so the page can tell the user. HoldKind is the kind that
// the lot had: after a Fail a released lot moves on, after any other hold it continues.
public record DispositionOutcome(DispositionAction Action, HoldKind HoldKind, Lot Lot);
