namespace MiniMes.Web.Services;

// R4: a measurement inside spec but outside the control limits. The limits are those of that time.
public record ControlLimitWarning(
    DateTime Timestamp, string MachineCode, string LotNumber,
    string MeasurementName, decimal Measurement, string Unit, decimal Lcl, decimal Ucl);
