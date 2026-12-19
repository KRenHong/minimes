namespace MiniMes.Web.Domain;

// A request to decide what happens to a held lot. The AI assistant can only create one (R10);
// an engineer approves or rejects it (R11).
public class DispositionRequest
{
    public int Id { get; set; }
    public int LotId { get; set; }
    public DispositionAction RequestedAction { get; set; }
    public required string Reason { get; set; }
    public required string RequestedBy { get; set; }
    public EventSource Source { get; set; }
    public RequestStatus Status { get; set; }
    public DateTime CreatedAt { get; set; }

    // Both are null while the request is Pending.
    public string? DecidedBy { get; set; }
    public DateTime? DecidedAt { get; set; }

    public Lot Lot { get; set; } = null!;

    // R11: a request is answered once.
    public void CheckPending()
    {
        if (Status != RequestStatus.Pending)
        {
            throw new DomainException($"Request #{Id} was already {Status.ToString().ToLowerInvariant()} by {DecidedBy}.");
        }
    }

    public void Approve(string userName, DateTime utcNow)
    {
        Close(RequestStatus.Approved, userName, utcNow);
    }

    public void Reject(string userName, DateTime utcNow)
    {
        Close(RequestStatus.Rejected, userName, utcNow);
    }

    private void Close(RequestStatus answer, string userName, DateTime utcNow)
    {
        CheckPending();
        Status = answer;
        DecidedBy = userName;
        DecidedAt = utcNow;
    }
}
