namespace MiniMes.Web.Domain;

// The recipe itself is only a name. The limits live on its versions (R15).
public class Recipe
{
    public int Id { get; set; }
    public int RouteStepId { get; set; }
    public required string Name { get; set; }

    public RouteStep RouteStep { get; set; } = null!;
    public List<RecipeVersion> Versions { get; } = [];

    // R17 and Q2: a new step's recipe starts with v1, and v1 is active at once. Otherwise the step
    // could not run until an engineer activated it as well.
    public static Recipe CreateWithFirstVersion(
        string name, string measurementName, string unit,
        decimal lsl, decimal lcl, decimal target, decimal ucl, decimal usl,
        string createdBy, DateTime utcNow)
    {
        RecipeVersion.CheckLimits(lsl, lcl, target, ucl, usl);

        var recipe = new Recipe { Name = NameText.Clean(name, "recipe name") };
        recipe.Versions.Add(new RecipeVersion
        {
            Version = 1,

            // The MES stores machine settings but does not use them. A new recipe has none yet.
            Parameters = "{}",
            MeasurementName = NameText.Clean(measurementName, "measurement name"),
            Unit = NameText.Clean(unit, "unit"),
            Lsl = lsl,
            Lcl = lcl,
            Target = target,
            Ucl = ucl,
            Usl = usl,
            IsActive = true,
            CreatedAt = utcNow,
            CreatedBy = createdBy
        });
        return recipe;
    }

    // All methods below need every version of the recipe to be loaded.

    // Single() throws when there is not exactly one, so a lot can never start on a guess.
    public RecipeVersion GetActiveVersion()
    {
        return Versions.Single(v => v.IsActive);
    }

    // R15: "editing" a recipe copies the active version, with new limits and the next number.
    // The copy stays inactive until an engineer activates it.
    public RecipeVersion AddNewVersion(
        decimal lsl, decimal lcl, decimal target, decimal ucl, decimal usl,
        string createdBy, DateTime utcNow)
    {
        RecipeVersion.CheckLimits(lsl, lcl, target, ucl, usl);

        var active = GetActiveVersion();
        var newVersion = new RecipeVersion
        {
            // Max, not the active number: v3 may exist while v2 is still the active one.
            Version = Versions.Max(v => v.Version) + 1,
            Parameters = active.Parameters,
            MeasurementName = active.MeasurementName,
            Unit = active.Unit,
            Lsl = lsl,
            Lcl = lcl,
            Target = target,
            Ucl = ucl,
            Usl = usl,
            IsActive = false,
            CreatedAt = utcNow,
            CreatedBy = createdBy
        };
        Versions.Add(newVersion);
        return newVersion;
    }

    // R15: changing the active version takes two steps, DeactivateActiveVersion and then
    // Activate. The database allows only one active row at any moment, so the service saves
    // after each step, with both saves in one transaction.
    public void DeactivateActiveVersion()
    {
        GetActiveVersion().IsActive = false;
    }

    public void Activate(RecipeVersion version)
    {
        // Not DomainExceptions: these are mistakes in the calling code, not a user's choice.
        if (!Versions.Contains(version))
        {
            throw new InvalidOperationException($"This version does not belong to {Name}.");
        }

        if (Versions.Any(v => v.IsActive))
        {
            throw new InvalidOperationException($"Deactivate the active version of {Name} first.");
        }

        version.IsActive = true;
    }
}
