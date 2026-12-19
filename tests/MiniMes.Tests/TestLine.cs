using MiniMes.Web.Domain;

namespace MiniMes.Tests;

// A small production line in memory: the first three steps of the demo route and their machines.
// Every test makes its own TestLine, so tests cannot influence each other.
//
// The Ids are set by hand because there is no database to hand them out, and the rules compare
// machines and steps by Id.
public class TestLine
{
    public static readonly DateTime Now = new(2026, 5, 20, 1, 0, 0, DateTimeKind.Utc);

    public Route Route { get; }
    public RouteStep Step10 { get; }
    public RouteStep Step20 { get; }
    public RouteStep Step30 { get; }

    public Equipment Spt01 { get; }
    public Equipment Spt02 { get; }
    public Equipment Spt03 { get; }
    public Equipment Lth01 { get; }

    public TestLine()
    {
        Step10 = CreateStep(1, 10, "MO-BE", CreateVersion(11, 1, true, "Mo thickness", "nm", 190m, 194m, 200m, 206m, 210m));
        Step20 = CreateStep(2, 20, "ALN-1000",
            CreateVersion(21, 1, false, "AlN thickness", "nm", 980m, 990m, 1000m, 1010m, 1020m),
            CreateVersion(22, 2, true, "AlN thickness", "nm", 985m, 992m, 1000m, 1008m, 1015m));
        Step30 = CreateStep(3, 30, "TE-PATTERN", CreateVersion(31, 1, true, "Line width", "µm", 1.90m, 1.94m, 2.00m, 2.06m, 2.10m));

        // Not in order on purpose: the route must sort its steps itself.
        Route = new Route { Id = 1, ProductId = 7, Name = "BAW-2600A", Version = 1, Steps = { Step30, Step10, Step20 } };

        Spt01 = CreateMachine(1, "SPT-01", Step10);
        Spt02 = CreateMachine(2, "SPT-02", Step20);
        Spt03 = CreateMachine(3, "SPT-03", Step20);
        Lth01 = CreateMachine(4, "LTH-01", Step30);
    }

    public Lot CreateLot(string lotNumber)
    {
        return Lot.Create(lotNumber, 25, Route, "op.lim", EventSource.Web, Now);
    }

    // A lot that finished step 10 on SPT-01 and waits at step 20.
    public Lot CreateLotAtStep20(string lotNumber)
    {
        var lot = CreateLot(lotNumber);
        TrackIn(lot, 10, Spt01);
        TrackOut(lot, 200m);
        return lot;
    }

    // A lot on hold at step 20, because SPT-02 measured 1030 nm.
    public Lot CreateFailedLot(string lotNumber)
    {
        var lot = CreateLotAtStep20(lotNumber);
        TrackIn(lot, 20, Spt02);
        TrackOut(lot, 1030m);
        return lot;
    }

    // A lot on hold at step 30, because SPT-02 (which it ran on before) failed L0006.
    public Lot CreateContainedLot(string lotNumber)
    {
        var lot = CreateLotAtStep20(lotNumber);
        TrackIn(lot, 20, Spt02);
        TrackOut(lot, 1000m);
        lot.HoldForContainment(Spt02, "L0006", Now);
        return lot;
    }

    public void TrackIn(Lot lot, int stepSequence, Equipment machine)
    {
        lot.TrackIn(stepSequence, machine, "op.lim", EventSource.Web, Now);
    }

    public MeasurementResult TrackOut(Lot lot, decimal measurement)
    {
        return lot.TrackOut(measurement, Route, "op.lim", EventSource.Web, Now);
    }

    private static RouteStep CreateStep(int id, int sequence, string recipeName, params RecipeVersion[] versions)
    {
        var recipe = new Recipe { Name = recipeName };
        recipe.Versions.AddRange(versions);
        return new RouteStep { Id = id, Sequence = sequence, Name = $"Step {sequence}", ShortName = $"Step {sequence}", Recipe = recipe };
    }

    private static RecipeVersion CreateVersion(
        int id, int version, bool isActive, string measurementName, string unit,
        decimal lsl, decimal lcl, decimal target, decimal ucl, decimal usl)
    {
        return new RecipeVersion
        {
            Id = id,
            Version = version,
            IsActive = isActive,
            MeasurementName = measurementName,
            Unit = unit,
            Parameters = """{"powerKw":6}""",
            Lsl = lsl,
            Lcl = lcl,
            Target = target,
            Ucl = ucl,
            Usl = usl,
            CreatedAt = Now,
            CreatedBy = "eng.tan"
        };
    }

    private static Equipment CreateMachine(int id, string code, RouteStep step)
    {
        return new Equipment
        {
            Id = id,
            Code = code,
            Name = code,
            Qualifications = { new EquipmentQualification { EquipmentId = id, RouteStepId = step.Id } }
        };
    }
}
