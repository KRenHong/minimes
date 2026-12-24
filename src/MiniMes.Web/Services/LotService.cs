using System.Diagnostics;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using MiniMes.Web.Data;
using MiniMes.Web.Domain;
using MiniMes.Web.Equipment;
using MiniMes.Web.Observability;

namespace MiniMes.Web.Services;

// Every write method works the same way: check the role, load, let the domain apply its rules,
// save once. The rules themselves are in the Domain folder.
// The gateway is how the MES talks to the machines (R13).
// The logger is optional: the app's DI always passes one (Task 09 logs), while tests that build a
// LotService by hand leave it out and get NullLogger, which throws every line away.
public class LotService(MesDbContext db, IEquipmentGateway gateway, ILogger<LotService>? logger = null)
{
    // SQL Server's error number for "Cannot insert duplicate key row ... with unique index".
    private const int DuplicateKeyError = 2601;

    private readonly ILogger _logger = logger ?? NullLogger<LotService>.Instance;

    public async Task<Lot> CreateLotAsync(int waferCount, Actor actor)
    {
        CheckRole(actor, "create a lot", UserRole.Operator, UserRole.Engineer);

        // The demo has one product, so it has one route.
        var route = await db.Routes.Include(r => r.Steps).SingleAsync();

        // R1: the numbers have the same length, so sorting them as text gives the highest one.
        var lastLotNumber = await db.Lots
            .OrderByDescending(l => l.LotNumber)
            .Select(l => l.LotNumber)
            .FirstOrDefaultAsync();

        var lot = Lot.Create(
            Lot.GetNextLotNumber(lastLotNumber), waferCount, route, actor.UserName, actor.Source, DateTime.UtcNow);
        db.Lots.Add(lot);

        try
        {
            await SaveAsync();
        }
        catch (DbUpdateException exception) when (IsDuplicateKey(exception))
        {
            // R1: two people can read the same last number. The unique index stops the second one.
            throw new DomainException("Another lot was created at the same moment. Try again.");
        }

        return lot;
    }

    // Returns the lot, so the page can tell whether a simulated machine now runs it.
    public async Task<Lot> TrackInAsync(string lotNumber, int stepSequence, string machineCode, byte[] rowVersion, Actor actor)
    {
        CheckRole(actor, "track a lot in", UserRole.Operator, UserRole.Engineer);

        var lot = await LoadLotAsync(lotNumber, rowVersion);
        var machine = await db.Equipment
            .Include(e => e.Qualifications)
            .SingleOrDefaultAsync(e => e.Code == machineCode)
            ?? throw new DomainException($"There is no machine {machineCode}.");

        var utcNow = DateTime.UtcNow;
        lot.TrackIn(stepSequence, machine, actor.UserName, actor.Source, utcNow);

        // R2, R13: on a simulated machine the track-in starts a run: the MES sends the start command
        // S2F41 with the recipe version. R7: the message is stored in the same save as the track-in,
        // and sent only after that save worked. If the save fails, nothing was sent.
        SecsMessage? start = null;
        if (machine.IsSimulated)
        {
            // TrackIn has just set the lot's step and recipe version, or it would have thrown. The
            // pattern gives them names and proves to the compiler that they are not null.
            if (lot is not { CurrentStep: { } step, CurrentRecipeVersion: { } version })
            {
                throw new InvalidOperationException($"{lot.LotNumber} has no step or recipe version after its track-in.");
            }

            start = SecsMessage.Start(machine.Code, lot.Id, lot.LotNumber, step.Recipe.Name, version.Version);
            AddMessage(start, MessageDirection.HostToEquipment, machine, lot.Id, utcNow);
        }

        await SaveAsync();

        if (start is not null)
        {
            await gateway.SendAsync(start);
        }

        return lot;
    }

    // R3 with a measurement that a person typed in. A simulated machine refuses this (see Lot.TrackOut).
    // Q13: a machine (role Equipment) never types a value; its only way is its S6F11 report,
    // ReportProcessCompleteAsync below.
    public async Task<TrackOutOutcome> TrackOutAsync(string lotNumber, decimal measurement, byte[] rowVersion, Actor actor)
    {
        CheckRole(actor, "track a lot out", UserRole.Operator, UserRole.Engineer);

        // Task 09: one span per track-out (null when Grafana is off). "using" ends it at the return.
        using var span = MesTelemetry.ActivitySource.StartActivity("track-out");

        var lot = await LoadLotAsync(lotNumber, rowVersion);
        TagTrackOut(span, lot, actor);
        var outcome = await ApplyTrackOutAsync(lot, measurement, actor, DateTime.UtcNow);

        // R7: one save for the lot, its events, the contained lots and the blocked machine.
        await SaveAsync();
        RecordTrackOut(span, outcome, measurement, actor);
        return outcome;
    }

    // R13: the machine reports the end of a run (S6F11) with its measurement, and R3 runs with the
    // machine as the user and the source Equipment.
    // R7: the message is stored in the same save as the track-out it causes.
    // Returns null when the report changed nothing but the log: the lot is unknown, or it is no longer
    // in process on this machine (e.g. held after an alarm, R14).
    public async Task<TrackOutOutcome?> ReportProcessCompleteAsync(SecsMessage report, Actor actor)
    {
        CheckRole(actor, "report the end of a run", UserRole.Equipment);

        var machine = await FindMachineAsync(report.EquipmentCode);
        var measurement = report.ReadDecimal("measurement")
            ?? throw new DomainException($"{report.Code} from {machine.Code} has no measurement.");
        var lotNumber = await FindLotNumberAsync(report.LotId);
        var lot = lotNumber is null ? null : await LoadLotAsync(lotNumber, rowVersion: null);
        var utcNow = ReceivedOrNow(report);

        AddMessage(report, MessageDirection.EquipmentToHost, machine, lot?.Id, utcNow);

        if (lot is null || !lot.IsInProcessOn(machine))
        {
            await SaveAsync();
            return null;
        }

        // Task 09: the track-out's own span, inside the span of the equipment message.
        using var span = MesTelemetry.ActivitySource.StartActivity("track-out");
        TagTrackOut(span, lot, actor);

        var outcome = await ApplyTrackOutAsync(lot, measurement, actor, utcNow);
        await SaveAsync();
        RecordTrackOut(span, outcome, measurement, actor);
        return outcome;
    }

    // R14: the machine reports an alarm (S5F1). The machine is blocked and every lot in process on it
    // is held. R7: the message, the alarm and the holds are one save. Returns the held lot numbers.
    public async Task<List<string>> ReportAlarmAsync(SecsMessage alarm, Actor actor)
    {
        CheckRole(actor, "report an alarm", UserRole.Equipment);

        var machine = await FindMachineAsync(alarm.EquipmentCode);
        var alarmText = alarm.ReadText("alarm") ?? "Unknown alarm";
        var utcNow = ReceivedOrNow(alarm);

        AddMessage(alarm, MessageDirection.EquipmentToHost, machine, lotId: null, utcNow);
        machine.RaiseAlarm(alarmText, actor.UserName, utcNow);

        var runningLots = await db.Lots
            .Where(l => l.Status == LotStatus.InProcess && l.CurrentEquipmentId == machine.Id)
            .OrderBy(l => l.LotNumber)
            .ToListAsync();

        var heldLotNumbers = new List<string>();
        foreach (var lot in runningLots)
        {
            if (lot.HoldForAlarm(machine, alarmText, utcNow))
            {
                heldLotNumbers.Add(lot.LotNumber);
            }
        }

        await SaveAsync();

        // Task 09: a business event, logged at Warning (below Error, so it never becomes a Sentry
        // event). The alarm text comes from the machine, not from a person.
        _logger.LogWarning("R14: alarm {Alarm} on {Tool}; machine blocked, lots held: {HeldLots}",
            alarmText, machine.Code, heldLotNumbers);
        return heldLotNumbers;
    }

    // R8: stores a message that changes nothing else, such as S2F42 or a reply of the MES. A message
    // about a lot that does not exist is stored without the lot.
    public async Task LogMessageAsync(SecsMessage message, MessageDirection direction, Actor actor)
    {
        CheckRole(actor, "log an equipment message", UserRole.Equipment);

        var machine = await FindMachineAsync(message.EquipmentCode);
        var lotNumber = await FindLotNumberAsync(message.LotId);
        var lotId = lotNumber is null ? null : message.LotId;

        AddMessage(message, direction, machine, lotId, ReceivedOrNow(message));
        await SaveAsync();
    }

    // R8: one message from a machine is stored once. After a save that failed, the handler asks this
    // before it tries again or stores the message alone: a save can fail AFTER its commit (e.g. the
    // connection breaks while the answer is on its way), and then the message and its effects are
    // already stored. The receipt time identifies the message (see SecsMessage.ReceivedAtUtc); the
    // index on (EquipmentId, Timestamp) makes this a quick lookup.
    public async Task<bool> IsStoredAsync(SecsMessage message)
    {
        if (message.ReceivedAtUtc is not { } receivedAt)
        {
            return false;
        }

        return await db.EquipmentMessages.AnyAsync(m =>
            m.Equipment.Code == message.EquipmentCode
            && m.Direction == MessageDirection.EquipmentToHost
            && m.Stream == message.Stream
            && m.Function == message.Function
            && m.Timestamp == receivedAt);
    }

    // R6: an engineer releases, reworks or scraps a held lot.
    public async Task<DispositionOutcome> DecideAsync(
        string lotNumber, DispositionAction action, string reason, byte[] rowVersion, Actor actor)
    {
        EngineerCheck.Require(actor, "release, rework or scrap a held lot");

        var lot = await LoadLotWithRequestsAsync(lotNumber, rowVersion);
        var route = await LoadRouteAsync(lot);

        // Read now, because the decision ends the hold.
        var holdKind = lot.HoldKind;

        lot.Decide(action, reason, route, actor.UserName, actor.Source, DateTime.UtcNow);
        await SaveAsync();
        return new DispositionOutcome(action, holdKind, lot);
    }

    // R10: the AI assistant can only ask. Engineers do not need a request: they decide directly.
    // There is no rowVersion parameter, because a request does not come from a page that shows
    // the lot.
    public async Task<DispositionRequest> RequestDispositionAsync(
        string lotNumber, DispositionAction action, string reason, Actor actor)
    {
        CheckRole(actor, "request a disposition", UserRole.Assistant);

        var lot = await LoadLotWithRequestsAsync(lotNumber, rowVersion: null);
        var request = lot.RequestDisposition(action, reason, actor.UserName, actor.Source, DateTime.UtcNow);
        CompareRowVersionOnSave(lot);

        try
        {
            await SaveAsync();
        }
        catch (DbUpdateException exception) when (IsDuplicateKey(exception))
        {
            // R10: two requests at the same moment. The unique index allows one pending per lot.
            throw new DomainException($"{lotNumber} already has a request that waits for an engineer.");
        }

        return request;
    }

    // R10, Q28: a manual hold, the one change besides a request that the AI assistant may make. An
    // engineer may do everything (R9), so an engineer may too. No rowVersion parameter: like a request,
    // it does not come from a page that shows the lot. R7 still applies: the lot's RowVersion is
    // compared on save, so a change by someone else in between gives the R7 message.
    public async Task<ManualHoldOutcome> HoldLotAsync(string lotNumber, string reason, Actor actor)
    {
        CheckRole(actor, "put a lot on hold", UserRole.Assistant, UserRole.Engineer);

        var lot = await LoadLotAsync(lotNumber, rowVersion: null);
        var machine = lot.HoldManually(reason, actor.UserName, actor.Source, DateTime.UtcNow);

        await SaveAsync();

        // Task 09: the reason is free text typed by a person or the AI, so it is not logged.
        _logger.LogWarning("R10: lot {LotNumber} put on a manual hold at step {Step} (source {Source})",
            lot.LotNumber, lot.CurrentStep?.Sequence, actor.Source);
        return new ManualHoldOutcome(lot, machine?.Code);
    }

    // R11: approving does what the request asks for.
    public async Task<DispositionOutcome> ApproveRequestAsync(int requestId, byte[] rowVersion, Actor actor)
    {
        EngineerCheck.Require(actor, "approve an AI request");

        var lot = await LoadLotWithRequestsAsync(await GetLotNumberAsync(requestId), rowVersion);
        var request = lot.DispositionRequests.Single(r => r.Id == requestId);
        var route = await LoadRouteAsync(lot);
        var holdKind = lot.HoldKind;

        lot.ApproveRequest(request, route, actor.UserName, actor.Source, DateTime.UtcNow);
        await SaveAsync();
        return new DispositionOutcome(request.RequestedAction, holdKind, lot);
    }

    // R11: the lot stays on hold.
    public async Task<DispositionRequest> RejectRequestAsync(int requestId, byte[] rowVersion, Actor actor)
    {
        EngineerCheck.Require(actor, "reject an AI request");

        var lot = await LoadLotWithRequestsAsync(await GetLotNumberAsync(requestId), rowVersion);
        var request = lot.DispositionRequests.Single(r => r.Id == requestId);

        lot.RejectRequest(request, actor.UserName, actor.Source, DateTime.UtcNow);
        CompareRowVersionOnSave(lot);
        await SaveAsync();
        return request;
    }

    // R12: an engineer checked the machine.
    public async Task ClearMachineAsync(string machineCode, string comment, Actor actor)
    {
        EngineerCheck.Require(actor, "clear a machine");

        var machine = await db.Equipment.SingleOrDefaultAsync(e => e.Code == machineCode)
            ?? throw new DomainException($"There is no machine {machineCode}.");

        machine.Clear(comment, actor.UserName, DateTime.UtcNow);
        await SaveAsync();
    }

    // For the Lots page. AsNoTracking: these are only shown, so EF Core need not watch them.
    public async Task<List<Lot>> GetLotsAsync()
    {
        return await db.Lots
            .AsNoTracking()
            .Include(l => l.CurrentStep)
            .Include(l => l.CurrentEquipment)
            .Include(l => l.CurrentRecipeVersion!.Recipe)
            .OrderByDescending(l => l.LotNumber)
            .ToListAsync();
    }

    // For the Holds page: the held lots, each with its pending request if it has one. The Where
    // inside Include filters the requests that are loaded, not the lots.
    public async Task<List<Lot>> GetHeldLotsAsync()
    {
        return await db.Lots
            .AsNoTracking()
            .Include(l => l.CurrentStep)
            .Include(l => l.DispositionRequests.Where(r => r.Status == RequestStatus.Pending))
            .Where(l => l.Status == LotStatus.OnHold)
            .OrderBy(l => l.LotNumber)
            .ToListAsync();
    }

    // Null when there is no such lot.
    public async Task<LotHistory?> GetLotHistoryAsync(string lotNumber)
    {
        // R8: events are only ever added, so their Id is their order.
        var lot = await db.Lots
            .AsNoTracking()
            .Include(l => l.CurrentStep)

            // The events are loaded once. The Include is written twice because each ThenInclude
            // follows one path: event to step, and event to machine.
            .Include(l => l.Events.OrderBy(e => e.Id)).ThenInclude(e => e.RouteStep)
            .Include(l => l.Events.OrderBy(e => e.Id)).ThenInclude(e => e.Equipment)
            .SingleOrDefaultAsync(l => l.LotNumber == lotNumber);

        if (lot is null)
        {
            return null;
        }

        var versionIds = lot.Events.Select(e => e.RecipeVersionId).Distinct().ToList();
        var units = await db.RecipeVersions
            .Where(v => versionIds.Contains(v.Id))
            .ToDictionaryAsync(v => v.Id, v => v.Unit);
        return new LotHistory(lot, units);
    }

    // AsSplitQuery: one query per list. A single query would repeat every version for every machine.
    public async Task<Domain.Route> GetRouteAsync()
    {
        return await db.Routes
            .AsNoTracking()
            .AsSplitQuery()
            .Include(r => r.Steps).ThenInclude(s => s.Recipe.Versions)
            .Include(r => r.Steps).ThenInclude(s => s.Qualifications).ThenInclude(q => q.Equipment)
            .SingleAsync();
    }

    public async Task<List<Domain.Equipment>> GetMachinesAsync()
    {
        return await db.Equipment
            .AsNoTracking()
            .Include(e => e.Qualifications).ThenInclude(q => q.RouteStep)
            .OrderBy(e => e.Code)
            .ToListAsync();
    }

    // For the sidebar, so it runs on every page.
    public async Task<BadgeCounts> GetBadgeCountsAsync()
    {
        var heldLots = await db.Lots.CountAsync(l => l.Status == LotStatus.OnHold);
        var blockedMachines = await db.Equipment.CountAsync(e => e.NeedsCheck);
        return new BadgeCounts(heldLots, blockedMachines);
    }

    // R9: checked here and not only in the pages, so no other caller can go around it.
    private static void CheckRole(Actor actor, string action, params UserRole[] allowedRoles)
    {
        if (!allowedRoles.Contains(actor.Role))
        {
            throw new DomainException($"The role {actor.Role} is not allowed to {action}.");
        }
    }

    private static bool IsDuplicateKey(DbUpdateException exception)
    {
        return exception.InnerException is SqlException { Number: DuplicateKeyError };
    }

    // Loads a lot with everything that the domain needs for a track-in or a track-out.
    // rowVersion is null only when the action does not come from a page that shows the lot.
    private async Task<Lot> LoadLotAsync(string lotNumber, byte[]? rowVersion)
    {
        var lot = await db.Lots
            .Include(l => l.CurrentStep!.Recipe.Versions)
            .Include(l => l.CurrentEquipment)
            .Include(l => l.CurrentRecipeVersion)
            .SingleOrDefaultAsync(l => l.LotNumber == lotNumber)
            ?? throw new DomainException($"There is no lot {lotNumber}.");

        // R7: rowVersion is what the user's page was drawn with. As the original value it becomes
        // "WHERE Id = ... AND RowVersion = ..." in the update. If the lot has changed since the
        // page was drawn, no row matches and the save fails.
        if (rowVersion is not null)
        {
            db.Entry(lot).Property(l => l.RowVersion).OriginalValue = rowVersion;
        }

        return lot;
    }

    // R6, R11: a decision also answers the lot's pending request, so the requests are loaded too.
    private async Task<Lot> LoadLotWithRequestsAsync(string lotNumber, byte[]? rowVersion)
    {
        var lot = await LoadLotAsync(lotNumber, rowVersion);
        await db.Entry(lot).Collection(l => l.DispositionRequests).LoadAsync();
        return lot;
    }

    // R4, R6: with all steps. With a step missing, a released lot could look finished too early.
    private async Task<Domain.Route> LoadRouteAsync(Lot lot)
    {
        return await db.Routes.Include(r => r.Steps).SingleAsync(r => r.ProductId == lot.ProductId);
    }

    private async Task<string> GetLotNumberAsync(int requestId)
    {
        return await db.DispositionRequests
            .Where(r => r.Id == requestId)
            .Select(r => r.Lot.LotNumber)
            .SingleOrDefaultAsync()
            ?? throw new DomainException($"There is no request #{requestId}.");
    }

    // R7: used for creating AND for rejecting a request. Neither changes a column of the lot, so
    // EF Core would not update the lot and never compare its RowVersion. Marking one column as
    // changed writes the same value again, with the comparison.
    // The update also gives the lot a new RowVersion, on purpose: an engineer who has an older form
    // open gets the R7 message and sees the new request, or its answer, before deciding.
    private void CompareRowVersionOnSave(Lot lot)
    {
        db.Entry(lot).Property(l => l.Status).IsModified = true;
    }

    // R3-R5: the part of a track-out that a typed measurement and a machine's report share. The
    // caller saves.
    private async Task<TrackOutOutcome> ApplyTrackOutAsync(Lot lot, decimal measurement, Actor actor, DateTime utcNow)
    {
        var route = await LoadRouteAsync(lot);

        // Read now, because tracking out takes the lot off the machine and moves it to the next step.
        var machine = lot.CurrentEquipment;
        var stepSequence = lot.CurrentStep?.Sequence;

        var result = lot.TrackOut(measurement, route, actor.UserName, actor.Source, utcNow);

        // TrackOut has just refused every lot without a machine or a step, so this never happens.
        // The check proves to the compiler that neither is null from here on.
        if (machine is null || stepSequence is null)
        {
            throw new InvalidOperationException($"{lot.LotNumber} was tracked out without a machine or a step.");
        }

        var heldLotNumbers = result == MeasurementResult.Fail
            ? await HoldOtherLotsAsync(lot, machine, utcNow)
            : [];

        return new TrackOutOutcome(result, lot, machine.Code, heldLotNumbers, stepSequence.Value);
    }

    // Task 09: what is known about a track-out before it runs. On the span for Grafana, and on the
    // Sentry scope, so a code error during this track-out shows these tags.
    private static void TagTrackOut(Activity? span, Lot lot, Actor actor)
    {
        MesTelemetry.Tag(span, "lot", lot.LotNumber);
        MesTelemetry.Tag(span, "step", lot.CurrentStep?.Sequence.ToString());
        MesTelemetry.Tag(span, "tool", lot.CurrentEquipment?.Code);
        MesTelemetry.Tag(span, "source", actor.Source.ToString());
    }

    // Task 09: called only after the save worked, so the count matches what is stored.
    // The metric labels are step, tool, result and source, never the lot number (PLAN.md section 11).
    private void RecordTrackOut(Activity? span, TrackOutOutcome outcome, decimal measurement, Actor actor)
    {
        var step = outcome.StepSequence.ToString();
        var result = outcome.Result.ToString();
        var source = actor.Source.ToString();

        span?.SetTag("result", result);
        MesTelemetry.TrackOuts.Add(1,
            new KeyValuePair<string, object?>("step", step),
            new KeyValuePair<string, object?>("tool", outcome.MachineCode),
            new KeyValuePair<string, object?>("result", result),
            new KeyValuePair<string, object?>("source", source));
        MesTelemetry.Measurements.Record((double)measurement,
            new KeyValuePair<string, object?>("step", step),
            new KeyValuePair<string, object?>("tool", outcome.MachineCode));

        // Structured logging: {LotNumber} etc. are named properties, not just text, so Grafana can
        // filter on them. The user name is left out on purpose (no personal data in the logs).
        _logger.LogInformation("R3: lot {LotNumber} tracked out of step {Step} on {Tool}: {Measurement} is {Result} (source {Source})",
            outcome.Lot.LotNumber, outcome.StepSequence, outcome.MachineCode, measurement, result, source);

        if (outcome.Result == MeasurementResult.Fail)
        {
            _logger.LogWarning("R5: lot {LotNumber} on hold after a Fail at step {Step}; {Tool} blocked, lots held for containment: {HeldLots}",
                outcome.Lot.LotNumber, outcome.StepSequence, outcome.MachineCode, outcome.HeldLotNumbers);
        }
    }

    private async Task<Domain.Equipment> FindMachineAsync(string machineCode)
    {
        return await db.Equipment.SingleOrDefaultAsync(e => e.Code == machineCode)
            ?? throw new DomainException($"There is no machine {machineCode}.");
    }

    // Null when the message has no lot, or a lot that does not exist.
    private async Task<string?> FindLotNumberAsync(int? lotId)
    {
        if (lotId is null)
        {
            return null;
        }

        return await db.Lots.Where(l => l.Id == lotId).Select(l => l.LotNumber).SingleOrDefaultAsync();
    }

    // A received message is stored with its receipt time, so a second try stores the same time and
    // IsStoredAsync can find it. A message the MES builds (a reply) gets the time now.
    private static DateTime ReceivedOrNow(SecsMessage message)
    {
        return message.ReceivedAtUtc ?? DateTime.UtcNow;
    }

    // R8: messages are only ever added. The caller saves.
    private void AddMessage(SecsMessage message, MessageDirection direction, Domain.Equipment machine, int? lotId, DateTime utcNow)
    {
        db.EquipmentMessages.Add(new EquipmentMessage
        {
            EquipmentId = machine.Id,
            LotId = lotId,
            Timestamp = utcNow,
            Direction = direction,
            Stream = message.Stream,
            Function = message.Function,
            Name = message.Name,
            Body = message.Body
        });
    }

    // R5: asks every other active lot to hold itself if it ran on the failed machine. The domain
    // decides from the lot's history, so each lot needs all of its events, not a filtered part.
    private async Task<List<string>> HoldOtherLotsAsync(Lot failedLot, Domain.Equipment machine, DateTime utcNow)
    {
        var otherLots = await db.Lots
            .Include(l => l.Events)
            .Where(l => l.Id != failedLot.Id && (l.Status == LotStatus.Waiting || l.Status == LotStatus.InProcess))
            .OrderBy(l => l.LotNumber)
            .ToListAsync();

        var heldLotNumbers = new List<string>();
        foreach (var lot in otherLots)
        {
            if (lot.HoldForContainment(machine, failedLot.LotNumber, utcNow))
            {
                heldLotNumbers.Add(lot.LotNumber);
            }
        }

        return heldLotNumbers;
    }

    // R7: SaveChanges is one transaction, so either everything is stored or nothing.
    private async Task SaveAsync()
    {
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new DomainException("This lot was changed by someone else. Reload and try again.") { IsConflict = true };
        }
    }
}
