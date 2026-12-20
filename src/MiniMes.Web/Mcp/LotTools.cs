using System.ComponentModel;
using MiniMes.Web.Domain;
using MiniMes.Web.Mcp.Dtos;
using MiniMes.Web.Services;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace MiniMes.Web.Mcp;

// The MCP tools for reading the line, and the manual hold (R10). Like a page model: the tools only
// call the services and turn the result into small DTOs; the rules stay in the services and the
// domain. The SDK makes a new object of this class for every tool call, inside the request's DI scope,
// so the scoped services (and their DbContext) are fresh for each call.
//
// Errors: the SDK sends an McpException to the AI as a tool error ("isError": true) with the text
// "An error occurred invoking 'hold_lot': <the message>". Any other exception gets the same answer
// without the message (it might contain internals), so a rule's DomainException, whose message is
// written for people, is turned into an McpException here.
[McpServerToolType]
public class LotTools(
    LotService lotService,
    ReportingService reportingService,
    MasterDataService masterDataService,
    EquipmentService equipmentService)
{
    [McpServerTool(Name = "get_lots_on_hold", Title = "Lots on hold", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Lists the lots that are on hold now (at most 50): the step they wait at, the hold kind (Fail, "
        + "Containment, Manual or EquipmentAlarm), the hold reason, and any AI request that waits for an engineer.")]
    public async Task<List<HeldLotDto>> GetLotsOnHoldAsync()
    {
        var lots = await lotService.GetHeldLotsAsync();
        return lots.Take(AiAssistant.MaxRows).Select(HeldLotDto.From).ToList();
    }

    [McpServerTool(Name = "get_lot_history", Title = "Lot history", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Returns one lot as it is now and its full history, oldest first (the newest 50 events if there "
        + "are more): every track-in, track-out with measurement, result and the limits of that time, hold, "
        + "decision and AI request, with user and source (Web, Mcp, System, Equipment). Times are local.")]
    public async Task<LotHistoryDto> GetLotHistoryAsync(
        [Description("The lot number, e.g. L0003.")] string lotNumber)
    {
        McpInput.CheckLotNumber(lotNumber);
        var history = await lotService.GetLotHistoryAsync(lotNumber)
            ?? throw new McpException($"There is no lot {lotNumber}. Lot numbers look like L0003; get_lots_on_hold lists the held ones.");
        var lot = history.Lot;

        var events = lot.Events
            .TakeLast(AiAssistant.MaxRows)
            .Select(e => LotEventDto.From(e, UnitOf(e, history)))
            .ToList();

        return new LotHistoryDto(
            lot.LotNumber, lot.Status.ToString(), lot.HoldKind.ToString(), lot.HoldReason, lot.CurrentStep?.Sequence,
            lot.WaferCount, lot.ReworkCount, McpTime.ToLocal(lot.CreatedAt), events);
    }

    [McpServerTool(Name = "get_step_spec", Title = "Step spec", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Returns the spec of one route step: its recipe, the active recipe version with spec limits "
        + "(LSL, USL: outside is a Fail) and control limits (LCL, UCL: outside is a Warning), every other version "
        + "of the recipe, and the machines qualified for the step.")]
    public async Task<StepSpecDto> GetStepSpecAsync(
        [Description("The step's sequence number, e.g. 20 for Piezo AlN deposition.")] int stepSequence)
    {
        var step = await masterDataService.GetStepAsync(stepSequence)
            ?? throw new McpException($"There is no step {stepSequence}. The resource mes://route/BAW-2600A lists the steps.");
        return StepSpecDto.From(step);
    }

    [McpServerTool(Name = "get_spc_summary", Title = "SPC summary of a machine", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Returns the SPC statistics of one machine, one row per step and recipe version it ran: number "
        + "of runs, mean, sample standard deviation, spec limits and Cpk (null under 2 runs). A Cpk under 1.33 "
        + "means the process does not fit its spec well; under 1 it makes out-of-spec results.")]
    public async Task<List<SpcSummaryDto>> GetSpcSummaryAsync(
        [Description("The machine code, e.g. SPT-02.")] string machineCode)
    {
        var machine = await FindMachineAsync(machineCode);
        var summaries = await reportingService.GetSpcSummariesAsync(machine.Code);
        return summaries.Take(AiAssistant.MaxRows).Select(SpcSummaryDto.From).ToList();
    }

    [McpServerTool(Name = "get_yield_by_tool", Title = "Yield by machine", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Returns the track-out results of every qualified machine per step: runs, Pass, Warning, Fail and "
        + "yield percent (Pass and Warning count as good). Use it to compare machines that run the same step.")]
    public async Task<List<MachineYieldDto>> GetYieldByToolAsync()
    {
        var yields = await reportingService.GetYieldByMachineAsync();
        return yields.Take(AiAssistant.MaxRows).Select(MachineYieldDto.From).ToList();
    }

    [McpServerTool(Name = "get_tool_excursions", Title = "Excursions of a machine", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Returns what went wrong on one machine, newest first (at most 50 of each): its Fail and Warning "
        + "track-outs with the limits of that time, the holds its failed measurements caused (the failed lot and "
        + "the lots held for containment), and, while a failed measurement keeps it blocked, the completed lots "
        + "that also ran on it and need a review.")]
    public async Task<ToolExcursionsDto> GetToolExcursionsAsync(
        [Description("The machine code, e.g. SPT-02.")] string machineCode)
    {
        var machine = await FindMachineAsync(machineCode);
        var excursions = await reportingService.GetToolExcursionsAsync(machine, AiAssistant.MaxRows);

        return new ToolExcursionsDto(
            machine.Code, machine.NeedsCheck,
            excursions.OutOfLimitTrackOuts.Select(ExcursionTrackOutDto.From).ToList(),
            excursions.HoldsCaused.Select(ExcursionHoldDto.From).ToList(),
            excursions.CompletedLotsToReview);
    }

    [McpServerTool(Name = "get_equipment_status", Title = "Machine status", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Returns one machine now: state (Idle, Processing <lot> or Blocked), why it is blocked (a failed "
        + "measurement and/or an alarm), the lots running on it, the steps it is qualified for, its last alarm, "
        + "and its last 20 SECS/GEM messages, newest first (S2F41 start, S2F42 accepted, S6F11 process complete "
        + "with the measurement, S6F12 acknowledged, S5F1 alarm, S5F2 acknowledged).")]
    public async Task<EquipmentStatusDto> GetEquipmentStatusAsync(
        [Description("The machine code, e.g. SPT-02.")] string machineCode)
    {
        var machine = await FindMachineAsync(machineCode);
        var blocked = (await reportingService.GetBlockedMachinesAsync()).SingleOrDefault(b => b.Code == machine.Code);
        var runningLots = await equipmentService.GetRunningLotNumbersAsync(machine.Id);
        var lastAlarm = await equipmentService.GetLastAlarmAsync(machine.Code);
        var messages = await equipmentService.GetMessagesAsync(machine.Code, AiAssistant.MessageCount);

        // The same words as the Equipment page. Blocked wins: a blocked machine may run nothing new.
        var state = "Idle";
        if (machine.NeedsCheck)
        {
            state = "Blocked";
        }
        else if (runningLots.Count > 0)
        {
            state = $"Processing {string.Join(", ", runningLots)}";
        }

        return new EquipmentStatusDto(
            machine.Code, machine.Name, machine.IsSimulated, state, machine.NeedsCheck, runningLots,
            machine.Qualifications.Select(q => q.RouteStep.Sequence).Order().ToList(),
            blocked?.FailReason, blocked?.AlarmReason,
            lastAlarm is null ? null : AlarmDto.From(lastAlarm),
            messages.Select(EquipmentMessageDto.From).ToList());
    }

    // R10: the one change to a lot that the AI may make itself. Destructive = true: it stops a lot, and
    // the result of a run in progress is then ignored. An engineer decides what happens next.
    [McpServerTool(Name = "hold_lot", Title = "Put a lot on hold", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Puts a lot that is Waiting or In process on a Manual hold, with a reason. The lot stops at its step. "
        + "A lot in process leaves its machine, and that machine's later report for the run is logged and changes "
        + "nothing. The AI cannot release, rework or scrap a lot; only an engineer can, on the Holds page. "
        + "Refused for a lot that is already on hold, completed or scrapped.")]
    public async Task<ManualHoldDto> HoldLotAsync(
        [Description("The lot number, e.g. L0005.")] string lotNumber,
        [Description("Why the lot must stop, in one or two sentences (at most 500 characters). Saved in the lot history.")] string reason)
    {
        McpInput.CheckLotNumber(lotNumber);

        ManualHoldOutcome outcome;
        try
        {
            outcome = await lotService.HoldLotAsync(lotNumber, reason, AiAssistant.Actor);
        }
        catch (DomainException exception)
        {
            throw new McpException(exception.Message);
        }

        var lot = outcome.Lot;
        var message = $"{lot.LotNumber} is on a Manual hold at step {lot.CurrentStep?.Sequence}. "
            + "Only an engineer can release or scrap it, on the Holds page.";
        if (outcome.StoppedMachineCode is { } machineCode)
        {
            message += $" It was running on {machineCode}; the report of that run will be logged and change nothing.";
        }

        return new ManualHoldDto(
            lot.LotNumber, lot.Status.ToString(), lot.HoldKind.ToString(), lot.HoldReason, lot.CurrentStep?.Sequence,
            outcome.StoppedMachineCode, message);
    }

    // The read tools refuse an unknown machine with a clear message, instead of returning nothing.
    private async Task<Domain.Equipment> FindMachineAsync(string machineCode)
    {
        McpInput.CheckMachineCode(machineCode);
        return await equipmentService.GetMachineAsync(machineCode)
            ?? throw new McpException($"There is no machine {machineCode}. The machines are listed in the resource mes://route/BAW-2600A.");
    }

    // An event only has a unit when it has a measurement. The unit comes from the event's recipe
    // version (LotHistory.Units), because the event itself does not store it.
    private static string? UnitOf(LotEvent lotEvent, LotHistory history)
    {
        if (lotEvent.Measurement is null || lotEvent.RecipeVersionId is null)
        {
            return null;
        }

        return history.Units.GetValueOrDefault(lotEvent.RecipeVersionId.Value);
    }
}
