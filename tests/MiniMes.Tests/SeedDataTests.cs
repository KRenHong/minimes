using System.Globalization;
using Microsoft.EntityFrameworkCore;
using MiniMes.Web.Data;
using MiniMes.Web.Domain;

namespace MiniMes.Tests;

// The seeded rows against the tables in PLAN.md section 6. The expected values are written out by
// hand from PLAN.md. Times are local, as in PLAN.md.
[Collection(DatabaseCollection.Name)]
public class SeedDataTests(MesTestDatabase database) : IAsyncLifetime
{
    public Task InitializeAsync()
    {
        return database.ResetAsync();
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Seed_RecipeVersions_HaveTheLimitsFromThePlan()
    {
        await using var db = database.CreateContext();
        var versions = await db.RecipeVersions.Include(v => v.Recipe.RouteStep)
            .OrderBy(v => v.Recipe.RouteStep.Sequence).ThenBy(v => v.Version).ToListAsync();

        string[] expected =
        [
            "10 Bottom electrode deposition/Bottom electrode: MO-BE v1 active, Mo thickness nm 190/194/200/206/210",
            "20 Piezo AlN deposition/Piezo AlN: ALN-1000 v1 inactive, AlN thickness nm 980/990/1000/1010/1020",
            "20 Piezo AlN deposition/Piezo AlN: ALN-1000 v2 active, AlN thickness nm 985/992/1000/1008/1015",
            "30 Top electrode patterning/Top electrode: TE-PATTERN v1 active, Line width µm 1.9/1.94/2/2.06/2.1",
            "40 Frequency trimming/Freq. trimming: TRIM-2600 v1 active, Resonant frequency MHz 2595/2597/2600/2603/2605",
            "50 Wafer probe test/Probe test: PROBE-STD v1 active, Probe yield % 90/93/97/100/100"
        ];
        Assert.Equal(expected, versions.Select(v =>
            $"{v.Recipe.RouteStep.Sequence} {v.Recipe.RouteStep.Name}/{v.Recipe.RouteStep.ShortName}: "
            + $"{v.Recipe.Name} v{v.Version} {(v.IsActive ? "active" : "inactive")}, {v.MeasurementName} {v.Unit} "
            + $"{Number(v.Lsl)}/{Number(v.Lcl)}/{Number(v.Target)}/{Number(v.Ucl)}/{Number(v.Usl)}"));
        Assert.All(versions, v => Assert.Equal("eng.tan", v.CreatedBy));
    }

    [Fact]
    public async Task Seed_Machines_AreQualifiedAndOnlySpt02IsSimulated()
    {
        await using var db = database.CreateContext();
        var machines = await db.Equipment
            .Include(e => e.Qualifications).ThenInclude(q => q.RouteStep)
            .OrderBy(e => e.Code).ToListAsync();

        string[] expected =
        [
            "LTH-01 at 30", "PRB-01 at 50", "SPT-01 at 10", "SPT-02 at 20 simulated", "SPT-03 at 20", "TRM-01 at 40"
        ];
        Assert.Equal(expected, machines.Select(m =>
            $"{m.Code} at {string.Join("+", m.Qualifications.Select(q => q.RouteStep.Sequence))}{(m.IsSimulated ? " simulated" : "")}"));
        Assert.All(machines, m => Assert.False(m.NeedsCheck));
        Assert.Empty(await db.EquipmentEvents.ToListAsync());
    }

    [Fact]
    public async Task Seed_Lots_HaveTheFinalStatesFromThePlan()
    {
        await using var db = database.CreateContext();
        var lots = await db.Lots
            .Include(l => l.CurrentStep).Include(l => l.CurrentEquipment).Include(l => l.CurrentRecipeVersion!.Recipe)
            .OrderBy(l => l.LotNumber).ToListAsync();

        string[] expected =
        [
            "L0001 25 Completed step - machine - recipe - created 06:00",
            "L0002 25 Completed step - machine - recipe - created 06:20",
            "L0003 25 Waiting step 30 machine - recipe - created 07:30",
            "L0004 25 InProcess step 40 machine TRM-01 recipe TRIM-2600 v1 created 07:00",
            "L0005 24 Waiting step 10 machine - recipe - created 08:40"
        ];
        Assert.Equal(expected, lots.Select(l =>
            $"{l.LotNumber} {l.WaferCount} {l.Status} step {l.CurrentStep?.Sequence.ToString() ?? "-"} "
            + $"machine {l.CurrentEquipment?.Code ?? "-"} "
            + $"recipe {(l.CurrentRecipeVersion is null ? "-" : $"{l.CurrentRecipeVersion.Recipe.Name} v{l.CurrentRecipeVersion.Version}")} "
            + $"created {LocalTime(l.CreatedAt)}"));
        Assert.All(lots, l => Assert.Equal(HoldKind.None, l.HoldKind));
        Assert.All(lots, l => Assert.Equal(0, l.ReworkCount));
    }

    // Track-in is 4 minutes after the previous event, track-out 18 minutes after the track-in.
    // R3: on SPT-02 the machine reports the result. R4: the system completes a lot.
    [Theory]
    [InlineData("L0001",
        "06:00 Created op.lim Web 10",
        "06:04 TrackIn op.lim Web 10 SPT-01 MO-BE v1",
        "06:22 TrackOut op.lim Web 10 SPT-01 MO-BE v1 200.5 Pass 190/194/206/210",
        "06:26 TrackIn op.lim Web 20 SPT-02 ALN-1000 v2",
        "06:44 TrackOut SPT-02 Equipment 20 SPT-02 ALN-1000 v2 1004 Pass 985/992/1008/1015",
        "06:48 TrackIn op.lim Web 30 LTH-01 TE-PATTERN v1",
        "07:06 TrackOut op.lim Web 30 LTH-01 TE-PATTERN v1 2.01 Pass 1.9/1.94/2.06/2.1",
        "07:10 TrackIn op.lim Web 40 TRM-01 TRIM-2600 v1",
        "07:28 TrackOut op.lim Web 40 TRM-01 TRIM-2600 v1 2600.4 Pass 2595/2597/2603/2605",
        "07:32 TrackIn op.lim Web 50 PRB-01 PROBE-STD v1",
        "07:50 TrackOut op.lim Web 50 PRB-01 PROBE-STD v1 97.2 Pass 90/93/100/100",
        "07:50 Completed system System")]
    [InlineData("L0002",
        "06:20 Created op.lim Web 10",
        "06:24 TrackIn op.lim Web 10 SPT-01 MO-BE v1",
        "06:42 TrackOut op.lim Web 10 SPT-01 MO-BE v1 199.1 Pass 190/194/206/210",
        "06:46 TrackIn op.lim Web 20 SPT-03 ALN-1000 v2",
        "07:04 TrackOut op.lim Web 20 SPT-03 ALN-1000 v2 1001 Pass 985/992/1008/1015",
        "07:08 TrackIn op.lim Web 30 LTH-01 TE-PATTERN v1",
        "07:26 TrackOut op.lim Web 30 LTH-01 TE-PATTERN v1 1.99 Pass 1.9/1.94/2.06/2.1",
        "07:30 TrackIn op.lim Web 40 TRM-01 TRIM-2600 v1",
        "07:48 TrackOut op.lim Web 40 TRM-01 TRIM-2600 v1 2599.6 Pass 2595/2597/2603/2605",
        "07:52 TrackIn op.lim Web 50 PRB-01 PROBE-STD v1",
        "08:10 TrackOut op.lim Web 50 PRB-01 PROBE-STD v1 96.8 Pass 90/93/100/100",
        "08:10 Completed system System")]
    [InlineData("L0003",
        "07:30 Created op.lim Web 10",
        "07:34 TrackIn op.lim Web 10 SPT-01 MO-BE v1",
        "07:52 TrackOut op.lim Web 10 SPT-01 MO-BE v1 201.2 Pass 190/194/206/210",
        "07:56 TrackIn op.lim Web 20 SPT-02 ALN-1000 v2",
        "08:14 TrackOut SPT-02 Equipment 20 SPT-02 ALN-1000 v2 1006 Pass 985/992/1008/1015")]
    [InlineData("L0004",
        "07:00 Created op.lim Web 10",
        "07:04 TrackIn op.lim Web 10 SPT-01 MO-BE v1",
        "07:22 TrackOut op.lim Web 10 SPT-01 MO-BE v1 198.7 Pass 190/194/206/210",
        "07:26 TrackIn op.lim Web 20 SPT-02 ALN-1000 v2",
        "07:44 TrackOut SPT-02 Equipment 20 SPT-02 ALN-1000 v2 1005 Pass 985/992/1008/1015",
        "07:48 TrackIn op.lim Web 30 LTH-01 TE-PATTERN v1",
        "08:06 TrackOut op.lim Web 30 LTH-01 TE-PATTERN v1 2.02 Pass 1.9/1.94/2.06/2.1",
        "08:40 TrackIn op.lim Web 40 TRM-01 TRIM-2600 v1")]
    [InlineData("L0005",
        "08:40 Created op.lim Web 10")]
    public async Task Seed_LotEvents_MatchThePlan(string lotNumber, params string[] expected)
    {
        await using var db = database.CreateContext();
        var events = await db.LotEvents
            .Include(e => e.RouteStep).Include(e => e.Equipment)
            .Where(e => e.Lot.LotNumber == lotNumber).OrderBy(e => e.Id).ToListAsync();

        Assert.Equal(expected, events.Select(EventText));
    }

    // Each run on SPT-02: start and answer at the track-in, report and answer at the track-out.
    [Fact]
    public async Task Seed_Spt02Runs_HaveTheFourMessages()
    {
        await using var db = database.CreateContext();
        var messages = await db.EquipmentMessages
            .Include(m => m.Equipment).Include(m => m.Lot)
            .OrderBy(m => m.Id).ToListAsync();

        Assert.Equal(12, messages.Count);
        Assert.All(messages, m => Assert.Equal("SPT-02", m.Equipment.Code));
        Assert.Equal(MessagesOfOneRun("06:26", "06:44"), MessageTexts(messages, "L0001"));
        Assert.Equal(MessagesOfOneRun("07:56", "08:14"), MessageTexts(messages, "L0003"));
        Assert.Equal(MessagesOfOneRun("07:26", "07:44"), MessageTexts(messages, "L0004"));

        // PLAN.md section 4 gives the name and the body of a start command.
        var start = messages.First(m => m.Function == 41);
        Assert.Equal("Start", start.Name);
        Assert.Equal("""{"lot":"L0001","recipe":"ALN-1000","version":2}""", start.Body);
        Assert.Contains("1004", messages.First(m => m.Function == 11).Body);
        Assert.Equal(messages.Select(m => m.Timestamp).Order(), messages.Select(m => m.Timestamp));
    }

    // The app seeds at every start, so a database with data must stay as it is.
    [Fact]
    public async Task Seed_DatabaseThatHasData_ChangesNothing()
    {
        var calls = new LotServiceCalls(database);
        var before = await calls.ReadEverythingAsync();

        await using (var db = database.CreateContext())
        {
            await SeedData.SeedAsync(db, MesTestDatabase.SeedDate.AddDays(1));
        }

        Assert.Equal(before, await calls.ReadEverythingAsync());
    }

    private static string[] MessagesOfOneRun(string trackIn, string trackOut)
    {
        return
        [
            $"{trackIn} S2F41 HostToEquipment",
            $"{trackIn} S2F42 EquipmentToHost",
            $"{trackOut} S6F11 EquipmentToHost",
            $"{trackOut} S6F12 HostToEquipment"
        ];
    }

    private static IEnumerable<string> MessageTexts(List<EquipmentMessage> messages, string lotNumber)
    {
        return messages.Where(m => m.Lot?.LotNumber == lotNumber)
            .Select(m => $"{LocalTime(m.Timestamp)} S{m.Stream}F{m.Function} {m.Direction}");
    }

    private static string EventText(LotEvent e)
    {
        string?[] parts =
        [
            LocalTime(e.Timestamp), e.Type.ToString(), e.UserName, e.Source.ToString(),
            e.RouteStep?.Sequence.ToString(), e.Equipment?.Code, e.RecipeName,
            e.RecipeVersion is null ? null : $"v{e.RecipeVersion}",
            Number(e.Measurement), e.Result?.ToString(),
            e.LslAtTime is null ? null : $"{Number(e.LslAtTime)}/{Number(e.LclAtTime)}/{Number(e.UclAtTime)}/{Number(e.UslAtTime)}"
        ];
        return string.Join(" ", parts.Where(p => p is not null));
    }

    // The database holds UTC. The date is checked too, because every event is on the seed date.
    private static string LocalTime(DateTime utc)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), TimeZoneInfo.Local);
        Assert.Equal(MesTestDatabase.SeedDate, DateOnly.FromDateTime(local));
        return local.ToString("HH:mm", CultureInfo.InvariantCulture);
    }

    private static string? Number(decimal? value)
    {
        return value?.ToString("0.####", CultureInfo.InvariantCulture);
    }
}
