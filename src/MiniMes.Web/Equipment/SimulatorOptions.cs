namespace MiniMes.Web.Equipment;

// The "Simulator" section of appsettings.json. Program.cs binds it, and the simulator receives it as
// IOptions<SimulatorOptions>.
public class SimulatorOptions
{
    public const string SectionName = "Simulator";

    // R13: how long a run takes, from S2F42 to S6F11. 5 seconds in the demo; the tests use a fraction
    // of a second. A double, because DateTime.AddSeconds takes one; it is a duration, not a
    // measurement.
    public double RunDelaySeconds { get; set; } = 5;
}
