using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MiniMes.Web.Domain;

namespace MiniMes.Web.Data;

// The demo data from PLAN.md section 6. It writes finished history directly instead of replaying
// it through the business rules, because the events need fixed times in the past.
public static class SeedData
{
    private const string Operator = "op.lim";
    private const string Engineer = "eng.tan";

    // The last seeded event is at 08:40. Before 09:00 the demo data is dated yesterday, so no
    // event is in the future.
    public static DateOnly SeedDateFor(DateTime localNow)
    {
        var today = DateOnly.FromDateTime(localNow);
        return localNow.Hour < 9 ? today.AddDays(-1) : today;
    }

    // seedDate is a parameter so that tests can use a fixed date.
    public static async Task SeedAsync(MesDbContext db, DateOnly seedDate)
    {
        if (await db.Products.AnyAsync())
        {
            return;
        }

        var machines = CreateMachines();
        var route = CreateRoute(ToUtc(seedDate, 5, 0));
        Qualify(route, machines);

        // Two saves, because the lot events need the Ids that the first save gives the recipe
        // versions. One transaction around both: the database gets all of the demo data or none.
        await using var transaction = await db.Database.BeginTransactionAsync();
        db.Routes.Add(route);
        db.Equipment.AddRange(machines.Values);
        await db.SaveChangesAsync();

        var l0001 = CreateLot("L0001", 25, ToUtc(seedDate, 6, 0), route, machines,
            (10, "SPT-01", 200.5m), (20, "SPT-02", 1004m), (30, "LTH-01", 2.01m), (40, "TRM-01", 2600.4m), (50, "PRB-01", 97.2m));
        var l0002 = CreateLot("L0002", 25, ToUtc(seedDate, 6, 20), route, machines,
            (10, "SPT-01", 199.1m), (20, "SPT-03", 1001m), (30, "LTH-01", 1.99m), (40, "TRM-01", 2599.6m), (50, "PRB-01", 96.8m));
        var l0003 = CreateLot("L0003", 25, ToUtc(seedDate, 7, 30), route, machines,
            (10, "SPT-01", 201.2m), (20, "SPT-02", 1006m));
        var l0004 = CreateLot("L0004", 25, ToUtc(seedDate, 7, 0), route, machines,
            (10, "SPT-01", 198.7m), (20, "SPT-02", 1005m), (30, "LTH-01", 2.02m));
        var l0005 = CreateLot("L0005", 24, ToUtc(seedDate, 8, 40), route, machines);

        // L0004 is the one lot that is still running.
        AddTrackIn(l0004, route.Steps.Single(s => s.Sequence == 40), machines["TRM-01"], ToUtc(seedDate, 8, 40));

        Lot[] lots = [l0001, l0002, l0003, l0004, l0005];
        db.Lots.AddRange(lots);
        db.EquipmentMessages.AddRange(CreateMessages(lots));
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    private static DateTime ToUtc(DateOnly localDate, int hour, int minute)
    {
        return TimeZoneInfo.ConvertTimeToUtc(localDate.ToDateTime(new TimeOnly(hour, minute)), TimeZoneInfo.Local);
    }

    private static Dictionary<string, Domain.Equipment> CreateMachines()
    {
        Domain.Equipment[] machines =
        [
            new() { Code = "SPT-01", Name = "Sputter 1" },
            new() { Code = "SPT-02", Name = "Sputter 2", IsSimulated = true },
            new() { Code = "SPT-03", Name = "Sputter 3" },
            new() { Code = "LTH-01", Name = "Lithography 1" },
            new() { Code = "TRM-01", Name = "Trimmer 1" },
            new() { Code = "PRB-01", Name = "Prober 1" }
        ];
        return machines.ToDictionary(machine => machine.Code);
    }

    private static Domain.Route CreateRoute(DateTime createdAt)
    {
        return new Domain.Route
        {
            Name = "BAW-2600A",
            Version = 1,
            Product = new Product { Code = "BAW-2600A", Name = "BAW filter die" },
            Steps =
            {
                // Limits are always in the order LSL, LCL, target, UCL, USL.
                CreateStep(10, "Bottom electrode deposition", "Bottom electrode", "MO-BE",
                    CreateVersion(1, true, "Mo thickness", "nm", 190m, 194m, 200m, 206m, 210m, """{"powerKw":3,"pressureMtorr":4}""", createdAt)),
                CreateStep(20, "Piezo AlN deposition", "Piezo AlN", "ALN-1000",
                    CreateVersion(1, false, "AlN thickness", "nm", 980m, 990m, 1000m, 1010m, 1020m, """{"powerKw":6,"n2FlowSccm":40}""", createdAt),
                    CreateVersion(2, true, "AlN thickness", "nm", 985m, 992m, 1000m, 1008m, 1015m, """{"powerKw":6,"n2FlowSccm":45}""", createdAt)),
                CreateStep(30, "Top electrode patterning", "Top electrode", "TE-PATTERN",
                    CreateVersion(1, true, "Line width", "µm", 1.90m, 1.94m, 2.00m, 2.06m, 2.10m, """{"doseMjCm2":120,"focusUm":0.1}""", createdAt)),
                CreateStep(40, "Frequency trimming", "Freq. trimming", "TRIM-2600",
                    CreateVersion(1, true, "Resonant frequency", "MHz", 2595m, 2597m, 2600m, 2603m, 2605m, """{"beamEnergyEv":800,"passes":2}""", createdAt)),
                CreateStep(50, "Wafer probe test", "Probe test", "PROBE-STD",
                    CreateVersion(1, true, "Probe yield", "%", 90m, 93m, 97m, 100m, 100m, """{"touchdowns":1,"temperatureC":25}""", createdAt))
            }
        };
    }

    private static RouteStep CreateStep(int sequence, string name, string shortName, string recipeName, params RecipeVersion[] versions)
    {
        var recipe = new Recipe { Name = recipeName };
        recipe.Versions.AddRange(versions);
        return new RouteStep { Sequence = sequence, Name = name, ShortName = shortName, Recipe = recipe };
    }

    private static RecipeVersion CreateVersion(
        int version, bool isActive, string measurementName, string unit,
        decimal lsl, decimal lcl, decimal target, decimal ucl, decimal usl,
        string parameters, DateTime createdAt)
    {
        return new RecipeVersion
        {
            Version = version,
            IsActive = isActive,
            MeasurementName = measurementName,
            Unit = unit,
            Lsl = lsl,
            Lcl = lcl,
            Target = target,
            Ucl = ucl,
            Usl = usl,
            Parameters = parameters,
            CreatedAt = createdAt,
            CreatedBy = Engineer
        };
    }

    private static void Qualify(Domain.Route route, Dictionary<string, Domain.Equipment> machines)
    {
        (int Sequence, string MachineCode)[] pairs =
        [
            (10, "SPT-01"), (20, "SPT-02"), (20, "SPT-03"), (30, "LTH-01"), (40, "TRM-01"), (50, "PRB-01")
        ];

        foreach (var pair in pairs)
        {
            var step = route.Steps.Single(s => s.Sequence == pair.Sequence);
            step.Qualifications.Add(new EquipmentQualification { Equipment = machines[pair.MachineCode] });
        }
    }

    // Creates a lot and the history of the steps it has finished.
    private static Lot CreateLot(
        string lotNumber, int waferCount, DateTime createdAt,
        Domain.Route route, Dictionary<string, Domain.Equipment> machines,
        params (int Sequence, string MachineCode, decimal Measurement)[] finishedRuns)
    {
        var lot = new Lot
        {
            LotNumber = lotNumber,
            Product = route.Product,
            WaferCount = waferCount,
            Status = LotStatus.Waiting,
            CurrentStep = route.Steps[0],
            CreatedAt = createdAt
        };
        lot.Events.Add(new LotEvent
        {
            Type = LotEventType.Created,
            Timestamp = createdAt,
            UserName = Operator,
            Source = EventSource.Web,
            RouteStep = route.Steps[0]
        });

        var time = createdAt;
        foreach (var run in finishedRuns)
        {
            var stepIndex = route.Steps.FindIndex(s => s.Sequence == run.Sequence);

            var step = route.Steps[stepIndex];
            var nextStep = route.Steps.ElementAtOrDefault(stepIndex + 1);
            var machine = machines[run.MachineCode];

            time = time.AddMinutes(4);
            AddTrackIn(lot, step, machine, time);

            time = time.AddMinutes(18);
            AddTrackOut(lot, step, machine, run.Measurement, nextStep, time);
        }

        return lot;
    }

    private static void AddTrackIn(Lot lot, RouteStep step, Domain.Equipment machine, DateTime time)
    {
        var version = step.Recipe.Versions.Single(v => v.IsActive);

        lot.Status = LotStatus.InProcess;
        lot.CurrentEquipment = machine;
        lot.CurrentRecipeVersion = version;

        lot.Events.Add(new LotEvent
        {
            Type = LotEventType.TrackIn,
            Timestamp = time,
            UserName = Operator,
            Source = EventSource.Web,
            RouteStep = step,
            Equipment = machine,
            RecipeVersionId = version.Id,
            RecipeName = step.Recipe.Name,
            RecipeVersion = version.Version
        });
    }

    private static void AddTrackOut(
        Lot lot, RouteStep step, Domain.Equipment machine, decimal measurement, RouteStep? nextStep, DateTime time)
    {
        var version = step.Recipe.Versions.Single(v => v.IsActive);

        lot.Events.Add(new LotEvent
        {
            Type = LotEventType.TrackOut,
            Timestamp = time,

            // R3: a simulated machine reports its own result, so no operator is involved.
            UserName = machine.IsSimulated ? machine.Code : Operator,
            Source = machine.IsSimulated ? EventSource.Equipment : EventSource.Web,
            RouteStep = step,
            Equipment = machine,
            RecipeVersionId = version.Id,
            RecipeName = step.Recipe.Name,
            RecipeVersion = version.Version,
            Measurement = measurement,

            // Every seeded measurement is inside its control limits.
            Result = MeasurementResult.Pass,
            LslAtTime = version.Lsl,
            LclAtTime = version.Lcl,
            UclAtTime = version.Ucl,
            UslAtTime = version.Usl
        });

        lot.CurrentEquipment = null;
        lot.CurrentRecipeVersion = null;
        lot.CurrentStep = nextStep;
        lot.Status = LotStatus.Waiting;

        // R4: after the last step the lot is complete.
        if (nextStep is null)
        {
            lot.Status = LotStatus.Completed;
            lot.Events.Add(new LotEvent
            {
                Type = LotEventType.Completed,
                Timestamp = time,
                UserName = "system",
                Source = EventSource.System
            });
        }
    }

    // R13: each run on a simulated machine is a conversation of four messages. The MES starts
    // the run (S2F41) and the machine accepts (S2F42). Later the machine reports the result
    // (S6F11) and the MES acknowledges it (S6F12).
    private static List<EquipmentMessage> CreateMessages(Lot[] lots)
    {
        var messages = new List<EquipmentMessage>();

        foreach (var lot in lots)
        {
            foreach (var lotEvent in lot.Events)
            {
                // Events such as Created have no machine, and only simulated machines send messages.
                var machine = lotEvent.Equipment;
                if (machine is null || !machine.IsSimulated)
                {
                    continue;
                }

                if (lotEvent.Type == LotEventType.TrackIn)
                {
                    messages.Add(CreateMessage(machine, lot, lotEvent.Timestamp, MessageDirection.HostToEquipment, 2, 41, "Start",
                        new { lot = lot.LotNumber, recipe = lotEvent.RecipeName, version = lotEvent.RecipeVersion }));
                    messages.Add(CreateMessage(machine, lot, lotEvent.Timestamp, MessageDirection.EquipmentToHost, 2, 42, "Accepted",
                        new { lot = lot.LotNumber }));
                }
                else if (lotEvent.Type == LotEventType.TrackOut)
                {
                    messages.Add(CreateMessage(machine, lot, lotEvent.Timestamp, MessageDirection.EquipmentToHost, 6, 11, "ProcessComplete",
                        new { lot = lot.LotNumber, measurement = lotEvent.Measurement }));
                    messages.Add(CreateMessage(machine, lot, lotEvent.Timestamp, MessageDirection.HostToEquipment, 6, 12, "Acknowledged",
                        new { lot = lot.LotNumber }));
                }
            }
        }

        // The log reads in time order. OrderBy keeps messages with equal times in their order.
        return messages.OrderBy(m => m.Timestamp).ToList();
    }

    private static EquipmentMessage CreateMessage(
        Domain.Equipment machine, Lot lot, DateTime time,
        MessageDirection direction, int stream, int function, string name, object body)
    {
        return new EquipmentMessage
        {
            Equipment = machine,
            Lot = lot,
            Timestamp = time,
            Direction = direction,
            Stream = stream,
            Function = function,
            Name = name,
            Body = JsonSerializer.Serialize(body)
        };
    }
}
