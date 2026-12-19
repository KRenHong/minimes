namespace MiniMes.Web.Domain;

public static class MeasurementClassifier
{
    // R3: a value exactly on a limit is still inside it. Spec is checked first, because a value
    // outside the spec limits is also outside the control limits.
    public static MeasurementResult Classify(decimal measurement, RecipeVersion version)
    {
        if (measurement < version.Lsl || measurement > version.Usl)
        {
            return MeasurementResult.Fail;
        }

        if (measurement < version.Lcl || measurement > version.Ucl)
        {
            return MeasurementResult.Warning;
        }

        return MeasurementResult.Pass;
    }
}
