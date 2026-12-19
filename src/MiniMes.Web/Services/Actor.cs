using MiniMes.Web.Domain;

namespace MiniMes.Web.Services;

// Who is doing something, and which way it came in. Every write method of a service asks for
// one, so the same method can serve a web page, a machine and the AI assistant.
public record Actor(string UserName, UserRole Role, EventSource Source);
