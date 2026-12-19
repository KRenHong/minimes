namespace MiniMes.Web.Domain;

// R15: a version is never edited. New limits mean a new version.
public class RecipeVersion
{
    public int Id { get; set; }
    public int RecipeId { get; set; }
    public int Version { get; set; }

    // Machine settings as a short JSON text. The MES stores them but does not interpret them.
    public required string Parameters { get; set; }
    public required string MeasurementName { get; set; }
    public required string Unit { get; set; }

    // Spec limits (Lsl, Usl) decide Fail, control limits (Lcl, Ucl) decide Warning (R3).
    public decimal Lsl { get; set; }
    public decimal Lcl { get; set; }
    public decimal Target { get; set; }
    public decimal Ucl { get; set; }
    public decimal Usl { get; set; }

    public bool IsActive { get; set; }
    public DateTime CreatedAt { get; set; }
    public required string CreatedBy { get; set; }

    public Recipe Recipe { get; set; } = null!;

    // R15: the same rule as the database check constraint. Checking it here as well gives the
    // user a readable message instead of a SQL error.
    public static void CheckLimits(decimal lsl, decimal lcl, decimal target, decimal ucl, decimal usl)
    {
        var inOrder = lsl <= lcl && lcl <= target && target <= ucl && ucl <= usl;
        if (!inOrder)
        {
            throw new DomainException("The limits must be in this order: LSL ≤ LCL ≤ target ≤ UCL ≤ USL.");
        }
    }
}
