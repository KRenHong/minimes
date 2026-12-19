using MiniMes.Web.Domain;

namespace MiniMes.Web.Services;

// One measurement on a control chart.
public record SpcPoint(string LotNumber, DateTime Timestamp, decimal Measurement, MeasurementResult Result);
