using MiniMes.Web.Domain;

namespace MiniMes.Web.Equipment;

// R13: what the simulated machine "measures". Plain arithmetic on the recipe's limits, so it is
// tested without a database or a clock. The random part comes in as a parameter.
public static class SimulatedMeasurement
{
    // Demo step 4: an out-of-spec run at step 20 always gives this value.
    public const decimal Step20OutOfSpec = 1030m;

    // randomPercent is a whole number from -100 to 100 (SimulatorState.NextRandomPercent).
    // The result has at most 4 decimals, like the measurement column.
    public static decimal For(SimulatedResult result, int stepSequence, RecipeVersion limits, int randomPercent)
    {
        return result switch
        {
            SimulatedResult.Normal => Normal(limits, randomPercent),
            SimulatedResult.Drift => Drift(limits),
            SimulatedResult.OutOfSpec => OutOfSpec(stepSequence, limits),
            _ => throw new ArgumentOutOfRangeException(nameof(result))
        };
    }

    // Near the target: at most 60 % of the way to the control limit on that side, so always a Pass.
    private static decimal Normal(RecipeVersion limits, int randomPercent)
    {
        var room = randomPercent >= 0 ? limits.Ucl - limits.Target : limits.Target - limits.Lcl;
        var offset = room * 0.6m * randomPercent / 100m;
        return Math.Round(limits.Target + offset, 4);
    }

    // Just outside a control limit, still inside spec: a quarter of the way from the control limit to
    // the spec limit, so a Warning. Above the UCL, unless there is no room between UCL and USL
    // (step 50 has UCL = USL = 100); then below the LCL.
    private static decimal Drift(RecipeVersion limits)
    {
        var value = limits.Usl > limits.Ucl
            ? limits.Ucl + (limits.Usl - limits.Ucl) / 4
            : limits.Lcl - (limits.Lcl - limits.Lsl) / 4;
        return Math.Round(value, 4);
    }

    // Just above the USL: 5 % of the spec width, at least 0.0001 so that even a spec without width
    // gives a value outside it. Step 20 gives the demo's 1030, as long as that is really outside spec.
    private static decimal OutOfSpec(int stepSequence, RecipeVersion limits)
    {
        if (stepSequence == 20 && Step20OutOfSpec > limits.Usl)
        {
            return Step20OutOfSpec;
        }

        var step = Math.Max((limits.Usl - limits.Lsl) / 20, 0.0001m);
        return Math.Round(limits.Usl + step, 4);
    }
}
