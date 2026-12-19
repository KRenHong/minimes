namespace MiniMes.Web.Domain;

// A group of wafers that moves through the route together.
public class Lot
{
    public int Id { get; set; }
    public required string LotNumber { get; set; }
    public int ProductId { get; set; }
    public int WaferCount { get; set; }
    public LotStatus Status { get; set; }
    public HoldKind HoldKind { get; set; }
    public string? HoldReason { get; set; }

    // Null once the lot is Completed or Scrapped.
    public int? CurrentStepId { get; set; }

    // Both are set only while the lot is InProcess. The recipe version is the one the lot
    // started with, so activating a new version does not affect a running lot (R3, R15).
    public int? CurrentEquipmentId { get; set; }
    public int? CurrentRecipeVersionId { get; set; }

    public int ReworkCount { get; set; }
    public DateTime CreatedAt { get; set; }

    // R7: SQL Server changes this value on every update. EF Core compares it when saving, so
    // two people cannot silently overwrite each other's change.
    public byte[] RowVersion { get; set; } = [];

    public Product Product { get; set; } = null!;
    public RouteStep? CurrentStep { get; set; }
    public Equipment? CurrentEquipment { get; set; }
    public RecipeVersion? CurrentRecipeVersion { get; set; }
    public List<LotEvent> Events { get; } = [];
    public List<DispositionRequest> DispositionRequests { get; } = [];
}
