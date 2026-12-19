namespace MiniMes.Web.Services;

// A machine that an engineer must check (R5), why it was blocked, and the completed lots that ran
// on it. Those lots have left the line, so they cannot be held, only reviewed.
public record BlockedMachine(string Code, string? Reason, List<string> LotsToReview);
