namespace MiniMes.Web.Domain;

// One line in a lot's history.
// R8: append-only. Rows are added, never changed or deleted.
public class LotEvent
{
    public long Id { get; set; }
    public int LotId { get; set; }
    public LotEventType Type { get; set; }
    public DateTime Timestamp { get; set; }
    public required string UserName { get; set; }
    public EventSource Source { get; set; }

    public int? RouteStepId { get; set; }
    public int? EquipmentId { get; set; }

    // RecipeVersionId points to the version row. Its name, number and limits are also copied
    // below, so the history shows what was true at the time without looking anything up.
    // There is no navigation property for it: its natural name, RecipeVersion, is already
    // used by the copied version number.
    public int? RecipeVersionId { get; set; }
    public string? RecipeName { get; set; }
    public int? RecipeVersion { get; set; }

    public decimal? Measurement { get; set; }
    public MeasurementResult? Result { get; set; }
    public decimal? LslAtTime { get; set; }
    public decimal? LclAtTime { get; set; }
    public decimal? UclAtTime { get; set; }
    public decimal? UslAtTime { get; set; }

    public string? Comment { get; set; }

    public Lot Lot { get; set; } = null!;
    public RouteStep? RouteStep { get; set; }
    public Equipment? Equipment { get; set; }
}
