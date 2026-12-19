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

    // The limit columns are decimal(18,4): 14 digits before the point and 4 after it.
    private const int LimitDecimals = 4;
    private const decimal MaxLimit = 99_999_999_999_999.9999m;

    // R15: the same rule as the database check constraint. Checking it here as well gives the
    // user a readable message instead of a SQL error.
    public static void CheckLimits(decimal lsl, decimal lcl, decimal target, decimal ucl, decimal usl)
    {
        decimal[] limits = [lsl, lcl, target, ucl, usl];

        // R15: SQL Server would round 1012.00004 to 1012.0000, so the stored version would not be
        // the one the engineer typed. A number that is too large would fail as a database error.
        if (limits.Any(limit => decimal.Round(limit, LimitDecimals) != limit))
        {
            throw new DomainException($"A limit can have at most {LimitDecimals} decimals.");
        }

        if (limits.Any(limit => Math.Abs(limit) > MaxLimit))
        {
            throw new DomainException("A limit is too large. It can have at most 14 digits before the decimal point.");
        }

        var inOrder = lsl <= lcl && lcl <= target && target <= ucl && ucl <= usl;
        if (!inOrder)
        {
            throw new DomainException("The limits must be in this order: LSL ≤ LCL ≤ target ≤ UCL ≤ USL.");
        }
    }
}
