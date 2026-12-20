using Microsoft.EntityFrameworkCore;
using MiniMes.Web.Data;
using MiniMes.Web.Domain;

namespace MiniMes.Web.Services;

// Numbers for the charts and tables. It only reads, so it has no role check: everyone may look.
// WIP by step, yield by machine and the SPC summaries come from the SQL views of PLAN.md section 8.
// The result types are the same as before the views, so the pages did not change.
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

    // The counts come from the view vw_WipByStep, which only has rows for steps with lots. The
    // steps are read too, so a step without lots is in the list with zeros.
    public async Task<List<WipCount>> GetWipByStepAsync()
    {
        var steps = await db.RouteSteps
            .OrderBy(s => s.Sequence)
            .Select(s => new { s.Sequence, s.ShortName })
            .ToListAsync();
        var counts = await db.WipByStep.ToListAsync();

        int Count(int sequence, LotStatus status) =>
            counts.SingleOrDefault(c => c.StepSequence == sequence && c.Status == status)?.LotCount ?? 0;

        return steps
            .Select(s => new WipCount(
                s.Sequence,
                s.ShortName,
                Count(s.Sequence, LotStatus.Waiting),
                Count(s.Sequence, LotStatus.InProcess),
                Count(s.Sequence, LotStatus.OnHold)))
            .ToList();
    }

    // From the view vw_YieldByTool. It already lists a qualified machine without runs, with zeros.
    // MachineYield works out the yield itself from the counts; the view's YieldPercent column is
    // for people who read the view in SQL, and a test checks that both agree.
    public async Task<List<MachineYield>> GetYieldByMachineAsync()
    {
        return await db.YieldByTool
            .OrderBy(y => y.StepSequence)
            .ThenBy(y => y.MachineCode)
            .Select(y => new MachineYield(y.MachineCode, y.StepSequence, y.StepName, y.Runs, y.Pass, y.Warning, y.Fail))
            .ToListAsync();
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

    // R5, R14: the machines that wait for a check, with the completed lots to review. The lots are a
    // query, not stored state, so they disappear from the page when the machine is cleared.
    // The reasons are the newest Blocked event and the newest Alarm event that no Cleared event came
    // after ("still open"). A machine can have both: it failed a lot, then reported an alarm.
    public async Task<List<BlockedMachine>> GetBlockedMachinesAsync()
    {
        return await db.Equipment
            .Where(machine => machine.NeedsCheck)
            .OrderBy(machine => machine.Code)
            .Select(machine => new BlockedMachine(
                machine.Code,
                machine.Events
                    .Where(e => e.Type == EquipmentEventType.Blocked
                        && !machine.Events.Any(c => c.Type == EquipmentEventType.Cleared && c.Id > e.Id))
                    .OrderByDescending(e => e.Id)
                    .Select(e => e.Comment)
                    .FirstOrDefault(),
                machine.Events
                    .Where(e => e.Type == EquipmentEventType.Alarm
                        && !machine.Events.Any(c => c.Type == EquipmentEventType.Cleared && c.Id > e.Id))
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
    // The view vw_SpcByTool does the statistics in SQL, with the same formulas as SpcStatistics.
    public async Task<List<SpcSummary>> GetSpcSummariesAsync(string machineCode)
    {
        return await db.SpcByTool
            .Where(s => s.MachineCode == machineCode)
            .OrderBy(s => s.StepSequence)
            .ThenByDescending(s => s.RecipeVersion)
            .Select(s => new SpcSummary(
                s.MachineCode, s.StepSequence, s.RecipeName, s.RecipeVersion,
                s.Runs, s.Mean, s.StandardDeviation, s.Lsl, s.Usl, s.Cpk))
            .ToListAsync();
    }

    // Q34: the excursions of one machine, newest first, at most count of each kind. The caller has
    // already found the machine, so the queries filter on its Id.
    public async Task<ToolExcursions> GetToolExcursionsAsync(Domain.Equipment machine, int count)
    {
        var trackOuts = await db.LotEvents
            .AsNoTracking()
            .Include(e => e.Lot)
            .Include(e => e.RouteStep)
            .Where(e => e.Type == LotEventType.TrackOut
                && e.EquipmentId == machine.Id
                && (e.Result == MeasurementResult.Fail || e.Result == MeasurementResult.Warning))
            .OrderByDescending(e => e.Timestamp).ThenByDescending(e => e.Id)
            .Take(count)
            .ToListAsync();

        // R5, R7: a Fail, the hold of its lot and the containment holds are saved together, with the
        // same time, and the MES writes those holds itself (user "system", source System). So "caused
        // by a Fail on this machine" means: a Hold by the system about this machine at the time of a
        // Fail track-out on it. A manual hold (R10, by the AI or an engineer) is never one, even at the
        // same instant. An alarm hold (R14) is also by the system, but it comes from its own message
        // with its own time.
        var holds = await db.LotEvents
            .AsNoTracking()
            .Include(e => e.Lot)
            .Where(e => e.Type == LotEventType.Hold
                && e.EquipmentId == machine.Id
                && e.UserName == Lot.SystemUser
                && e.Source == EventSource.System
                && db.LotEvents.Any(fail => fail.Type == LotEventType.TrackOut
                    && fail.Result == MeasurementResult.Fail
                    && fail.EquipmentId == e.EquipmentId
                    && fail.Timestamp == e.Timestamp))
            .OrderByDescending(e => e.Timestamp).ThenByDescending(e => e.Id)
            .Take(count)
            .ToListAsync();

        // R5: the completed lots that ran on the machine, the same lots as on Tools & SPC, and only
        // while a failed measurement keeps it blocked (as there). Newest first means: the lot that
        // completed last comes first. Tools & SPC lists the same lots by lot number.
        var blocked = (await GetBlockedMachinesAsync()).SingleOrDefault(b => b.Code == machine.Code);
        List<string> lotsToReview = [];
        if (blocked is { HasFail: true })
        {
            lotsToReview = await db.Lots
                .Where(l => l.Status == LotStatus.Completed
                    && l.Events.Any(e => e.Type == LotEventType.TrackOut && e.EquipmentId == machine.Id))
                .OrderByDescending(l => l.Events.Where(e => e.Type == LotEventType.Completed).Max(e => (DateTime?)e.Timestamp))
                .ThenByDescending(l => l.LotNumber)
                .Take(count)
                .Select(l => l.LotNumber)
                .ToListAsync();
        }

        return new ToolExcursions(trackOuts, holds, lotsToReview);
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
