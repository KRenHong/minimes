using MiniMes.Web.Domain;

namespace MiniMes.Web.Services;

// R9: the one place that refuses engineer-only actions, used by LotService (R6 dispositions,
// R11 AI requests, R12 clearing a machine) and MasterDataService (R15, R16, R17).
// It is checked in the services and not only in the pages, so no caller can go around it.
public static class EngineerCheck
{
    public static void Require(Actor actor, string action)
    {
        if (actor.Role == UserRole.Engineer)
        {
            return;
        }

        // Only a person in the web app has the role switch at the top right. A machine or the AI
        // assistant cannot switch roles, so the hint would be wrong for them.
        var message = $"Only an engineer can {action}.";
        if (actor.Source == EventSource.Web)
        {
            message += " Switch the role at the top right.";
        }

        throw new DomainException(message);
    }
}
