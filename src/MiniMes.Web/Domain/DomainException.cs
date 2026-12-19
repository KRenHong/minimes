namespace MiniMes.Web.Domain;

// A business rule said no. The message is written for the user and is shown as it is.
// Programming mistakes use other exception types, so they are never shown as a rule.
public class DomainException(string message) : Exception(message);
