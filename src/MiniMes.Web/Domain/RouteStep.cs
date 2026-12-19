namespace MiniMes.Web.Domain;

public class RouteStep
{
    public int Id { get; set; }
    public int RouteId { get; set; }

    // 10, 20, 30...: the gaps leave room to insert a step later (R17).
    public int Sequence { get; set; }
    public required string Name { get; set; }
    public required string ShortName { get; set; }

    public Route Route { get; set; } = null!;
    public Recipe Recipe { get; set; } = null!;
    public List<EquipmentQualification> Qualifications { get; } = [];

    // R17: renaming is always allowed. Events point to the step by its Id, so the history of
    // every lot shows the new name.
    // Both names are checked before either is set, so a refused rename changes nothing.
    public void Rename(string name, string shortName)
    {
        var cleanName = NameText.Clean(name, "step name");
        var cleanShortName = NameText.Clean(shortName, "short name");
        Name = cleanName;
        ShortName = cleanShortName;
    }
}
