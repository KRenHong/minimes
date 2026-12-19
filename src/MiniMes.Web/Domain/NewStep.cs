namespace MiniMes.Web.Domain;

// R17: everything an engineer types to add a step: the step, its recipe, and the limits of the
// recipe's first version. The limits are in the order LSL, LCL, target, UCL, USL.
public record NewStep(
    int Sequence, string Name, string ShortName,
    string RecipeName, string MeasurementName, string Unit,
    decimal Lsl, decimal Lcl, decimal Target, decimal Ucl, decimal Usl);
