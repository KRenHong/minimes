using Microsoft.EntityFrameworkCore;
using MiniMes.Web.Data;
using MiniMes.Web.Domain;

namespace MiniMes.Web.Services;

// Numbers for the charts and tables. It only reads, so it has no role check: everyone may look.
// Task 05 moves several of these queries into SQL views. The result types stay the same.
public class ReportingService(MesDbContext db)
{
    public async Task<KpiCounts> GetKpiCountsAsync()
    {
        // A status without lots has no group, so it is missing here and counts as 0 below.
        var lots = await db.Lots
            .GroupBy(l => l.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Status, g => g.Count);

        return new KpiCounts(
            Wip: lots.GetValueOrDefault(LotStatus.Waiting) + lots.GetValueOrDefault(LotStatus.InProcess),
            OnHold: lots.GetValueOrDefault(LotStatus.OnHold),
            Completed: lots.GetValueOrDefault(LotStatus.Completed),
            MachinesToCheck: await db.Equipment.CountAsync(e => e.NeedsCheck));
    }

    // Starts from the steps, so a step without lots is in the list with zeros.
    public async Task<List<WipCount>> GetWipByStepAsync()
    {
        return await db.RouteSteps
            .OrderBy(s => s.Sequence)
            .Select(s => new WipCount(
                s.Sequence,
                s.ShortName,
                db.Lots.Count(l => l.CurrentStepId == s.Id && l.Status == LotStatus.Waiting),
                db.Lots.Count(l => l.CurrentStepId == s.Id && l.Status == LotStatus.InProcess),
                db.Lots.Count(l => l.CurrentStepId == s.Id && l.Status == LotStatus.OnHold)))
            .ToListAsync();
    }

    public async Task<List<MachineYield>> GetYieldByMachineAsync()
    {
        var used = await db.LotEvents
            .Where(e => e.Type == LotEventType.TrackOut)
            .GroupBy(e => new { e.Equipment!.Code, e.RouteStep!.Sequence, e.RouteStep.ShortName })
            .Select(g => new MachineYield(
                g.Key.Code,
                g.Key.Sequence,
                g.Key.ShortName,
                g.Count(),
                g.Count(e => e.Result == MeasurementResult.Pass),
                g.Count(e => e.Result == MeasurementResult.Warning),
                g.Count(e => e.Result == MeasurementResult.Fail)))
            .ToListAsync();

        // A machine that is qualified for a step but has not run yet is shown with zeros.
        var qualified = await db.EquipmentQualifications
            .Select(q => new MachineYield(q.Equipment.Code, q.RouteStep.Sequence, q.RouteStep.ShortName, 0, 0, 0, 0))
            .ToListAsync();
        var unused = qualified.Where(
            q => !used.Any(u => u.MachineCode == q.MachineCode && u.StepSequence == q.StepSequence));

        return used.Concat(unused)
            .OrderBy(y => y.StepSequence)
            .ThenBy(y => y.MachineCode)
            .ToList();
    }

    // From the first hour with a track-out today up to the current hour. Empty when there was none.
    // localNow is a parameter so that tests can use a fixed time.
    public async Task<List<HourCount>> GetTrackOutsPerHourAsync(DateTime localNow)
    {
        // "Today" starts at local midnight, but the database holds UTC.
        var utcStart = localNow.Date.ToUniversalTime();
        var utcEnd = localNow.Date.AddDays(1).ToUniversalTime();

        var timestamps = await db.LotEvents
            .Where(e => e.Type == LotEventType.TrackOut && e.Timestamp >= utcStart && e.Timestamp < utcEnd)
            .Select(e => e.Timestamp)
            .ToListAsync();

        // Grouped here and not in SQL: the local hour depends on this computer's time zone.
        var counts = timestamps.CountBy(t => t.ToLocalTime().Hour).ToDictionary();
        if (counts.Count == 0)
        {
            return [];
        }

        var firstHour = counts.Keys.Min();
        return Enumerable.Range(firstHour, Math.Max(localNow.Hour - firstHour + 1, 1))
            .Select(hour => new HourCount(hour, counts.GetValueOrDefault(hour)))
            .ToList();
    }

    // R5: the machines that wait for a check, with the completed lots to review. The lots are a
    // query, not stored state, so they disappear from the page when the machine is cleared.
    public async Task<List<BlockedMachine>> GetBlockedMachinesAsync()
    {
        return await db.Equipment
            .Where(machine => machine.NeedsCheck)
            .OrderBy(machine => machine.Code)
            .Select(machine => new BlockedMachine(
                machine.Code,
                machine.Events
                    .Where(e => e.Type != EquipmentEventType.Cleared)
                    .OrderByDescending(e => e.Id)
                    .Select(e => e.Comment)
                    .FirstOrDefault(),
                db.Lots
                    .Where(l => l.Status == LotStatus.Completed
                        && l.Events.Any(e => e.Type == LotEventType.TrackOut && e.EquipmentId == machine.Id))
                    .OrderBy(l => l.LotNumber)
                    .Select(l => l.LotNumber)
                    .ToList()))
            .ToListAsync();
    }

    // R4: a Warning does not stop the lot, so this list is how an engineer hears about it.
    public async Task<List<ControlLimitWarning>> GetLatestWarningsAsync(int count)
    {
        return await db.LotEvents
            .Where(e => e.Type == LotEventType.TrackOut && e.Result == MeasurementResult.Warning)
            .OrderByDescending(e => e.Timestamp).ThenByDescending(e => e.Id)
            .Take(count)
            .Join(db.RecipeVersions, e => e.RecipeVersionId, v => v.Id, (e, v) => new ControlLimitWarning(
                e.Timestamp, e.Equipment!.Code, e.Lot.LotNumber,
                v.MeasurementName, e.Measurement!.Value, v.Unit, e.LclAtTime!.Value, e.UclAtTime!.Value))
            .ToListAsync();
    }

    // One summary per step and recipe version that the machine has run, newest version first.
    public async Task<List<SpcSummary>> GetSpcSummariesAsync(string machineCode)
    {
        // "!": a TrackOut event always has a step, a measurement and limits (R3).
        var runs = await db.LotEvents
            .Where(e => e.Type == LotEventType.TrackOut && e.Equipment!.Code == machineCode)
            .Select(e => new
            {
                StepSequence = e.RouteStep!.Sequence,
                RecipeName = e.RecipeName!,
                RecipeVersion = e.RecipeVersion!.Value,
                Lsl = e.LslAtTime!.Value,
                Usl = e.UslAtTime!.Value,
                Measurement = e.Measurement!.Value
            })
            .ToListAsync();

        // Lsl and Usl do not split a group further: all runs of one version have the same limits
        // (R15). They are in the key so that the summary can read them, like a column in GROUP BY.
        return runs
            .GroupBy(r => new { r.StepSequence, r.RecipeName, r.RecipeVersion, r.Lsl, r.Usl })
            .Select(g =>
            {
                var measurements = g.Select(r => r.Measurement).ToList();
                var mean = SpcStatistics.Mean(measurements);
                var standardDeviation = SpcStatistics.SampleStandardDeviation(measurements);
                return new SpcSummary(
                    machineCode, g.Key.StepSequence, g.Key.RecipeName, g.Key.RecipeVersion,
                    measurements.Count, mean, standardDeviation, g.Key.Lsl, g.Key.Usl,
                    SpcStatistics.Cpk(mean, standardDeviation, g.Key.Lsl, g.Key.Usl));
            })
            .OrderBy(s => s.StepSequence)
            .ThenByDescending(s => s.RecipeVersion)
            .ToList();
    }

    public async Task<ControlChart> GetControlChartAsync(SpcSummary summary)
    {
        // R15: a version is never edited, so its limits are still the ones copied to the events.
        var version = await db.RecipeVersions
            .AsNoTracking()
            .SingleAsync(v => v.Recipe.RouteStep.Sequence == summary.StepSequence && v.Version == summary.RecipeVersion);

        var points = await db.LotEvents
            .Where(e => e.Type == LotEventType.TrackOut
                && e.Equipment!.Code == summary.MachineCode
                && e.RecipeVersionId == version.Id)
            .OrderBy(e => e.Timestamp).ThenBy(e => e.Id)
            .Select(e => new SpcPoint(e.Lot.LotNumber, e.Timestamp, e.Measurement!.Value, e.Result!.Value))
            .ToListAsync();

        return new ControlChart(summary, version, points);
    }
}
