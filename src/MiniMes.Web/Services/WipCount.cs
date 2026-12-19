namespace MiniMes.Web.Services;

// How many lots are at one step of the route, by status.
public record WipCount(int StepSequence, string StepName, int Waiting, int InProcess, int OnHold)
{
    public int Total => Waiting + InProcess + OnHold;
}
