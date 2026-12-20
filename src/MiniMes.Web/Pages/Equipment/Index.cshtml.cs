using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MiniMes.Web.Domain;
using MiniMes.Web.Equipment;
using MiniMes.Web.Services;

namespace MiniMes.Web.Pages.Equipment;

// The machines and the SECS/GEM message log. Inside this namespace a plain "Equipment" means the
// namespace MiniMes.Web.Pages.Equipment, so the entity is written Domain.Equipment.
public class IndexModel(
    LotService lotService,
    ReportingService reportingService,
    EquipmentService equipmentService,
    CurrentUser currentUser) : PageModel
{
    private const int MessageCount = 50;

    public List<Domain.Equipment> Machines { get; private set; } = [];
    public List<BlockedMachine> BlockedMachines { get; private set; } = [];
    public List<Lot> RunningLots { get; private set; } = [];
    public List<PendingRun> PendingRuns { get; private set; } = [];
    public List<EquipmentMessage> Messages { get; private set; } = [];

    public bool IsEngineer => currentUser.Role == UserRole.Engineer;

    public async Task OnGetAsync()
    {
        Machines = await lotService.GetMachinesAsync();
        BlockedMachines = await reportingService.GetBlockedMachinesAsync();
        RunningLots = (await lotService.GetLotsAsync()).Where(l => l.Status == LotStatus.InProcess).ToList();
        PendingRuns = equipmentService.GetPendingRuns();
        Messages = await equipmentService.GetMessagesAsync(MessageCount);
    }

    public SimulatedResult NextResult(string machineCode)
    {
        return equipmentService.GetNextResult(machineCode);
    }

    // R9, R13: the service checks the role and the machine.
    public async Task<IActionResult> OnPostNextResultAsync(string machineCode, SimulatedResult result)
    {
        try
        {
            await equipmentService.SetNextResultAsync(machineCode, result, currentUser.ToActor());
            TempData["Success"] = $"The next run on {machineCode} will give: {DisplayText.NextResult(result)}. After that run it is Normal again.";
        }
        catch (DomainException exception)
        {
            TempData["Error"] = exception.Message;
        }

        return RedirectToPage();
    }

    // R9, R14: the simulator sends S5F1 on its next tick, a fraction of a second later.
    public async Task<IActionResult> OnPostAlarmAsync(string machineCode)
    {
        try
        {
            await equipmentService.SendAlarmAsync(machineCode, currentUser.ToActor());
            TempData["Warning"] = $"{machineCode} sends an alarm (S5F1): {EquipmentSimulator.AlarmText}. The MES blocks it and holds any lot running on it.";
        }
        catch (DomainException exception)
        {
            TempData["Error"] = exception.Message;
        }

        return RedirectToPage();
    }
}
