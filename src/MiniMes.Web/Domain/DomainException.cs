namespace MiniMes.Web.Domain;

// A business rule said no. The message is written for the user and is shown as it is.
// Programming mistakes use other exception types, so they are never shown as a rule.
public class DomainException(string message) : Exception(message)
{
    // R7: true when the "no" is a conflict (someone else changed the lot first), not a rule. The same
    // action may work when it is tried again with fresh data; a rule would say no again. Set with an
    // object initializer: new DomainException("...") { IsConflict = true }.
    public bool IsConflict { get; init; }
}
