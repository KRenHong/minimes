using System.Globalization;

namespace MiniMes.Web.Domain;

// A group of wafers that moves through the route together.
public class Lot
{
    // The user name on events that the MES writes by itself. Public, because reports look for
    // such events (ReportingService.GetToolExcursionsAsync).
    public const string SystemUser = "system";

    // The measurement column is decimal(18,4): 14 digits before the point and 4 after it.
    private const int MeasurementDecimals = 4;
    private const decimal MaxMeasurement = 99_999_999_999_999.9999m;

    public int Id { get; set; }
    public required string LotNumber { get; set; }
    public int ProductId { get; set; }
    public int WaferCount { get; set; }
    public LotStatus Status { get; set; }
    public HoldKind HoldKind { get; set; }
    public string? HoldReason { get; set; }

    // Null once the lot is Completed or Scrapped.
    public int? CurrentStepId { get; set; }

    // Both are set only while the lot is InProcess. The recipe version is the one the lot
    // started with, so activating a new version does not affect a running lot (R3, R15).
    public int? CurrentEquipmentId { get; set; }
    public int? CurrentRecipeVersionId { get; set; }

    public int ReworkCount { get; set; }
    public DateTime CreatedAt { get; set; }

    // R7: SQL Server changes this value on every update. EF Core compares it when saving, so
    // two people cannot silently overwrite each other's change.
    public byte[] RowVersion { get; set; } = [];

    public Product Product { get; set; } = null!;
    public RouteStep? CurrentStep { get; set; }
    public Equipment? CurrentEquipment { get; set; }
    public RecipeVersion? CurrentRecipeVersion { get; set; }
    public List<LotEvent> Events { get; } = [];
    public List<DispositionRequest> DispositionRequests { get; } = [];

    // R1: the next "L" + 4 digits. lastLotNumber is the highest existing number, or null when
    // there are no lots yet.
    public static string GetNextLotNumber(string? lastLotNumber)
    {
        var last = lastLotNumber is null ? 0 : int.Parse(lastLotNumber[1..], CultureInfo.InvariantCulture);
        return $"L{last + 1:D4}";
    }

    // R1: 1 to 25 wafers; the lot starts Waiting at the first step of the route.
    public static Lot Create(
        string lotNumber, int waferCount, Route route,
        string userName, EventSource source, DateTime utcNow)
    {
        if (waferCount < 1 || waferCount > 25)
        {
            throw new DomainException("Wafer count must be a whole number from 1 to 25.");
        }

        var firstStep = route.GetFirstStep();
        var lot = new Lot
        {
            LotNumber = lotNumber,
            ProductId = route.ProductId,
            WaferCount = waferCount,
            Status = LotStatus.Waiting,
            CreatedAt = utcNow
        };
        lot.SetCurrentStep(firstStep);
        lot.Events.Add(new LotEvent
        {
            Type = LotEventType.Created,
            Timestamp = utcNow,
            UserName = userName,
            Source = source,
            RouteStepId = firstStep.Id
        });
        return lot;
    }

    // R2: needs CurrentStep with its recipe and versions, CurrentEquipment, and the chosen
    // machine with its qualifications. The order of the checks decides which message wins.
    public void TrackIn(int stepSequence, Equipment machine, string userName, EventSource source, DateTime utcNow)
    {
        if (Status == LotStatus.OnHold)
        {
            throw new DomainException($"{LotNumber} is on hold. An engineer must release, rework or scrap it first.");
        }

        if (Status == LotStatus.Completed || Status == LotStatus.Scrapped)
        {
            throw new DomainException($"{LotNumber} is {Status.ToString().ToLowerInvariant()}, so it cannot be tracked in.");
        }

        if (Status == LotStatus.InProcess)
        {
            throw new DomainException($"{LotNumber} is already in process on {GetLoaded(CurrentEquipment).Code}. Track it out first.");
        }

        var step = GetLoaded(CurrentStep);

        // R2: a lot can only be tracked in at its current step.
        if (stepSequence < step.Sequence)
        {
            throw new DomainException($"Rejected: step {stepSequence} is already done for {LotNumber}. Repeating a step needs an engineer’s rework decision.");
        }

        if (stepSequence > step.Sequence)
        {
            throw new DomainException($"Rejected: {LotNumber} is at step {step.Sequence}. Skipping to step {stepSequence} is not allowed.");
        }

        if (!machine.IsQualifiedFor(step))
        {
            throw new DomainException($"Rejected: {machine.Code} is not qualified for step {step.Sequence}.");
        }

        if (machine.NeedsCheck)
        {
            throw new DomainException($"Rejected: {machine.Code} is blocked until an engineer checks it (Tools & SPC page).");
        }

        // R2: the lot keeps this version until it is tracked out, whatever is activated meanwhile.
        var version = step.Recipe.GetActiveVersion();

        Status = LotStatus.InProcess;
        CurrentEquipment = machine;
        CurrentEquipmentId = machine.Id;
        CurrentRecipeVersion = version;
        CurrentRecipeVersionId = version.Id;

        Events.Add(new LotEvent
        {
            Type = LotEventType.TrackIn,
            Timestamp = utcNow,
            UserName = userName,
            Source = source,
            RouteStepId = step.Id,
            EquipmentId = machine.Id,
            RecipeVersionId = version.Id,
            RecipeName = step.Recipe.Name,
            RecipeVersion = version.Version
        });
    }

    // R3: needs CurrentStep with its recipe, CurrentEquipment, CurrentRecipeVersion, and the
    // route with all its steps. After a Fail, the caller also asks every other lot to
    // HoldForContainment (R5), because one lot cannot see the others.
    public MeasurementResult TrackOut(
        decimal measurement, Route route,
        string userName, EventSource source, DateTime utcNow)
    {
        if (Status != LotStatus.InProcess)
        {
            throw new DomainException("Only a lot that is in process can be tracked out.");
        }

        var machine = GetLoaded(CurrentEquipment);

        // R3: a simulated machine reports its own measurement (S6F11), under its own code. Nobody may
        // type one in for it.
        if (machine.IsSimulated && (source != EventSource.Equipment || userName != machine.Code))
        {
            throw new DomainException(
                $"{machine.Code} reports the measurement itself (S6F11). It cannot be entered by hand. Wait for the machine to report.");
        }

        // R3, Q13: the other way round, only a simulated machine reports at all. On a simulated
        // machine the check above already refuses any code but its own, so a machine reports only its
        // own runs.
        if (source == EventSource.Equipment && !machine.IsSimulated)
        {
            throw new DomainException(
                $"{userName} cannot report a measurement for {LotNumber}. The lot runs on {machine.Code}, and only a simulated machine reports its own runs.");
        }

        // R3: SQL Server would round 1015.00004 to 1015.0000. The history would then show a value
        // inside spec with the result Fail.
        if (decimal.Round(measurement, MeasurementDecimals) != measurement)
        {
            throw new DomainException($"The measurement can have at most {MeasurementDecimals} decimals.");
        }

        if (Math.Abs(measurement) > MaxMeasurement)
        {
            throw new DomainException("The measurement is too large.");
        }

        var step = GetLoaded(CurrentStep);

        // R3: the version the lot started with, not the one that is active now.
        var version = GetLoaded(CurrentRecipeVersion);
        var result = MeasurementClassifier.Classify(measurement, version);

        Events.Add(new LotEvent
        {
            Type = LotEventType.TrackOut,
            Timestamp = utcNow,
            UserName = userName,
            Source = source,
            RouteStepId = step.Id,
            EquipmentId = machine.Id,
            RecipeVersionId = version.Id,
            RecipeName = step.Recipe.Name,
            RecipeVersion = version.Version,
            Measurement = measurement,
            Result = result,
            LslAtTime = version.Lsl,
            LclAtTime = version.Lcl,
            UclAtTime = version.Ucl,
            UslAtTime = version.Usl
        });

        if (result == MeasurementResult.Fail)
        {
            // R5: the lot stays at the same step, on hold, and the machine is blocked.
            var reason = $"{version.MeasurementName} {FormatNumber(measurement)} {version.Unit} is outside spec "
                + $"{FormatNumber(version.Lsl)}–{FormatNumber(version.Usl)} {version.Unit} on {machine.Code}.";
            PutOnHold(HoldKind.Fail, reason, $"Auto hold: {reason}", machine, SystemUser, EventSource.System, utcNow);
            machine.Block(SystemUser, $"{LotNumber}: {reason}", utcNow);
        }
        else
        {
            // R4: a Warning never holds the lot.
            LeaveMachine();
            MoveToNextStep(route, utcNow);
        }

        return result;
    }

    // R5: needs Events. Returns true when the lot was held, so the caller can list the held
    // lots. The failed lot itself is already OnHold, so asking it changes nothing.
    public bool HoldForContainment(Equipment machine, string failedLotNumber, DateTime utcNow)
    {
        // Every lot has at least its Created event (R1), so no events means they were not loaded.
        // Without this check the lot would look as if it never ran on the machine.
        if (Events.Count == 0)
        {
            throw new InvalidOperationException($"{LotNumber} was loaded without its Events.");
        }

        var isActive = Status == LotStatus.Waiting || Status == LotStatus.InProcess;
        var ranOnMachine = Events.Any(e => e.Type == LotEventType.TrackOut && e.EquipmentId == machine.Id);
        if (!isActive || !ranOnMachine)
        {
            return false;
        }

        var reason = $"Containment: this lot also ran on {machine.Code}, which just failed {failedLotNumber}. Check it before it continues.";
        PutOnHold(HoldKind.Containment, reason, reason, machine, SystemUser, EventSource.System, utcNow);
        return true;
    }

    // R13: a machine's report (S6F11) only counts while the lot is still running on that machine.
    // After an alarm (R14) or any other change the lot is no longer InProcess there, and the late
    // report changes nothing.
    public bool IsInProcessOn(Equipment machine)
    {
        return Status == LotStatus.InProcess && CurrentEquipmentId == machine.Id;
    }

    // R14: a lot that is running on a machine with an alarm is held, because its run cannot be
    // trusted. It stays at the same step. Returns true when the lot was held.
    public bool HoldForAlarm(Equipment machine, string alarmText, DateTime utcNow)
    {
        if (!IsInProcessOn(machine))
        {
            return false;
        }

        var reason = $"Equipment alarm on {machine.Code}: {alarmText}. The run was interrupted.";
        PutOnHold(HoldKind.EquipmentAlarm, reason, reason, machine, SystemUser, EventSource.System, utcNow);
        return true;
    }

    // R10, Q28: a manual hold, which the AI assistant may place. Allowed for a lot that is Waiting or
    // InProcess. Returns the machine the lot was running on, or null when it was waiting.
    // Needs CurrentEquipment for a lot in process.
    public Equipment? HoldManually(string reason, string userName, EventSource source, DateTime utcNow)
    {
        if (Status == LotStatus.OnHold)
        {
            throw new DomainException($"{LotNumber} is already on hold. An engineer must release, rework or scrap it.");
        }

        if (Status == LotStatus.Completed || Status == LotStatus.Scrapped)
        {
            throw new DomainException($"{LotNumber} is {Status.ToString().ToLowerInvariant()}, so it cannot be put on hold.");
        }

        // The same check as a decision (R6), so the reason always fits its column.
        var cleanReason = ReasonText.Clean(reason, "Add a reason for the hold. It is saved in the lot history.");

        // R13: a lot held while in process leaves its machine, as with containment (R5). The machine's
        // report for this run (S6F11) then arrives late: it is logged and changes nothing.
        var machine = Status == LotStatus.InProcess ? GetLoaded(CurrentEquipment) : null;

        PutOnHold(HoldKind.Manual, cleanReason, cleanReason, machine, userName, source, utcNow);
        return machine;
    }

    // R6: runs the chosen decision. Needs what Release needs.
    public void Decide(
        DispositionAction action, string reason, Route route,
        string userName, EventSource source, DateTime utcNow)
    {
        switch (action)
        {
            case DispositionAction.Release:
                Release(reason, route, userName, source, utcNow);
                break;

            case DispositionAction.Rework:
                Rework(reason, userName, source, utcNow);
                break;

            case DispositionAction.Scrap:
                Scrap(reason, userName, source, utcNow);
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(action));
        }
    }

    // R6: needs CurrentStep, DispositionRequests, and the route with all its steps.
    public void Release(string reason, Route route, string userName, EventSource source, DateTime utcNow)
    {
        var cleanReason = CheckDecision(DispositionAction.Release, reason);

        // Read before EndHold clears it.
        var wasFail = HoldKind == HoldKind.Fail;
        EndHold(LotEventType.Release, cleanReason, userName, source, utcNow);

        if (wasFail)
        {
            // R6: the step was finished, and the engineer accepts its result.
            MoveToNextStep(route, utcNow);
        }
        else
        {
            // R6: the current step still has to run, so the lot continues where it was.
            Status = LotStatus.Waiting;
        }
    }

    // R6: needs DispositionRequests.
    public void Rework(string reason, string userName, EventSource source, DateTime utcNow)
    {
        var cleanReason = CheckDecision(DispositionAction.Rework, reason);

        EndHold(LotEventType.Rework, cleanReason, userName, source, utcNow);
        Status = LotStatus.Waiting;
        ReworkCount++;
    }

    // R6: needs DispositionRequests.
    public void Scrap(string reason, string userName, EventSource source, DateTime utcNow)
    {
        var cleanReason = CheckDecision(DispositionAction.Scrap, reason);

        EndHold(LotEventType.Scrap, cleanReason, userName, source, utcNow);
        Status = LotStatus.Scrapped;
        SetCurrentStep(null);
    }

    // R6: rework is the one decision that is not always possible. The page asks this too, so it
    // does not offer a choice that would be refused.
    public bool CanRework()
    {
        return Status == LotStatus.OnHold && HoldKind == HoldKind.Fail && ReworkCount == 0;
    }

    // R10: asks an engineer for a decision. The lot itself does not change. Needs
    // DispositionRequests. A decision that R6 would refuse cannot be asked for either.
    public DispositionRequest RequestDisposition(
        DispositionAction action, string reason,
        string userName, EventSource source, DateTime utcNow)
    {
        var cleanReason = CheckDecision(action, reason);

        if (DispositionRequests.Any(r => r.Status == RequestStatus.Pending))
        {
            throw new DomainException($"{LotNumber} already has a request that waits for an engineer.");
        }

        var request = new DispositionRequest
        {
            RequestedAction = action,
            Reason = cleanReason,
            RequestedBy = userName,
            Source = source,
            Status = RequestStatus.Pending,
            CreatedAt = utcNow
        };
        DispositionRequests.Add(request);
        Events.Add(new LotEvent
        {
            Type = LotEventType.DispositionRequested,
            Timestamp = utcNow,
            UserName = userName,
            Source = source,
            RouteStepId = CurrentStepId,
            Comment = $"Asked to {action.ToString().ToLowerInvariant()}; waiting for an engineer"
        });
        return request;
    }

    // R11: approving runs R6 with the requested action. Needs what Release needs.
    public void ApproveRequest(
        DispositionRequest request, Route route,
        string userName, EventSource source, DateTime utcNow)
    {
        var comment = $"Approved AI request #{request.Id}";

        // Both checks come before the first change, so a refused approval changes nothing.
        request.CheckPending();
        CheckDecision(request.RequestedAction, comment);

        // Approved first: the decision below rejects every request that is still Pending (R6).
        request.Approve(userName, utcNow);
        Decide(request.RequestedAction, comment, route, userName, source, utcNow);
    }

    // R11: the lot stays on hold. Only the answer is recorded.
    public void RejectRequest(DispositionRequest request, string userName, EventSource source, DateTime utcNow)
    {
        request.Reject(userName, utcNow);
        Events.Add(new LotEvent
        {
            Type = LotEventType.DispositionRejected,
            Timestamp = utcNow,
            UserName = userName,
            Source = source,
            RouteStepId = CurrentStepId,
            Comment = $"Request #{request.Id} rejected"
        });
    }

    // R6: everything that can make a decision impossible. Returns the reason as it will be stored.
    private string CheckDecision(DispositionAction action, string reason)
    {
        if (Status != LotStatus.OnHold)
        {
            throw new DomainException($"{LotNumber} is not on hold, so there is nothing to decide.");
        }

        var cleanReason = ReasonText.Clean(reason, "Add a reason for the decision. It is saved in the lot history.");

        if (action == DispositionAction.Rework && !CanRework())
        {
            // It is on hold, so either the hold is not a Fail or the one rework is used up.
            throw new DomainException(HoldKind == HoldKind.Fail
                ? $"{LotNumber} was already reworked once. Release or scrap it."
                : $"{LotNumber} cannot be reworked. Rework is only for a lot with a failed measurement.");
        }

        return cleanReason;
    }

    // R6: the part that all three decisions share.
    private void EndHold(LotEventType decision, string reason, string userName, EventSource source, DateTime utcNow)
    {
        Events.Add(new LotEvent
        {
            Type = decision,
            Timestamp = utcNow,
            UserName = userName,
            Source = source,
            RouteStepId = CurrentStepId,
            Comment = reason
        });

        HoldKind = HoldKind.None;
        HoldReason = null;

        // R6: a direct decision answers any open request with Rejected. Approving a request
        // (R11) marks it Approved first, so it is no longer Pending here.
        foreach (var request in DispositionRequests.Where(r => r.Status == RequestStatus.Pending))
        {
            request.Reject(userName, utcNow);
        }
    }

    // machine is the machine the hold is about. It is null only for a manual hold of a waiting lot.
    private void PutOnHold(
        HoldKind kind, string reason, string comment, Equipment? machine,
        string userName, EventSource source, DateTime utcNow)
    {
        Status = LotStatus.OnHold;
        HoldKind = kind;
        HoldReason = reason;
        LeaveMachine();

        Events.Add(new LotEvent
        {
            Type = LotEventType.Hold,
            Timestamp = utcNow,
            UserName = userName,
            Source = source,
            RouteStepId = CurrentStepId,
            EquipmentId = machine?.Id,
            Comment = comment
        });
    }

    // R4: on to the next step, or Completed after the last one.
    private void MoveToNextStep(Route route, DateTime utcNow)
    {
        var nextStep = route.GetNextStep(GetLoaded(CurrentStep));
        SetCurrentStep(nextStep);

        if (nextStep is not null)
        {
            Status = LotStatus.Waiting;
            return;
        }

        Status = LotStatus.Completed;
        Events.Add(new LotEvent
        {
            Type = LotEventType.Completed,
            Timestamp = utcNow,
            UserName = SystemUser,
            Source = EventSource.System
        });
    }

    // The two methods below set the object and its Id together. If only the object became null,
    // and it had never been loaded, EF Core would see no change and keep the old Id.
    private void SetCurrentStep(RouteStep? step)
    {
        CurrentStep = step;
        CurrentStepId = step?.Id;
    }

    private void LeaveMachine()
    {
        CurrentEquipment = null;
        CurrentEquipmentId = null;
        CurrentRecipeVersion = null;
        CurrentRecipeVersionId = null;
    }

    // Stops with a clear error when a query forgot an Include().
    private static T GetLoaded<T>(T? related) where T : class
    {
        return related ?? throw new InvalidOperationException($"The lot was loaded without its current {typeof(T).Name}.");
    }

    // The database returns 985.0000; people expect 985. The invariant culture keeps the decimal
    // point a point on every machine.
    private static string FormatNumber(decimal value)
    {
        return value.ToString("0.####", CultureInfo.InvariantCulture);
    }
}
