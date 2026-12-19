using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MiniMes.Web.Domain;
using MiniMes.Web.Services;

namespace MiniMes.Web.Pages.Tools;

public class IndexModel(ReportingService reportingService, LotService lotService, CurrentUser currentUser) : PageModel
{
    private const int WarningCount = 5;

    public List<BlockedMachine> BlockedMachines { get; private set; } = [];
    public List<ControlLimitWarning> Warnings { get; private set; } = [];
    public List<MachineYield> Yields { get; private set; } = [];

    // The machine of the control chart, and one summary per step and recipe version it has run.
    public string? SelectedMachine { get; private set; }
    public List<SpcSummary> Summaries { get; private set; } = [];

    // Null when only a machine was chosen, or nothing at all.
    public int? SelectedStep { get; private set; }

    // Null when the machine, or the chosen step on it, has no track-outs yet.
    public ControlChart? Chart { get; private set; }

    public bool IsEngineer => currentUser.Role == UserRole.Engineer;

    // /Tools?machine=SPT-02&step=20&version=2 charts ALN-1000 v2 on SPT-02.
    public async Task OnGetAsync(string? machine, int? step, int? version)
    {
        BlockedMachines = await reportingService.GetBlockedMachinesAsync();
        Warnings = await reportingService.GetLatestWarningsAsync(WarningCount);
        Yields = await reportingService.GetYieldByMachineAsync();

        // Without a choice, a blocked machine is the most interesting one.
        SelectedMachine = machine
            ?? BlockedMachines.FirstOrDefault()?.Code
            ?? Yields.FirstOrDefault()?.MachineCode;
        if (SelectedMachine is null)
        {
            return;
        }

        Summaries = await reportingService.GetSpcSummariesAsync(SelectedMachine);
        SelectedStep = step;

        // With a step: the version that was asked for, or else the newest one of that step. A step
        // without runs gives no chart, because the chart of another step would be misleading.
        var summary = step is null
            ? Summaries.FirstOrDefault()
            : Summaries.FirstOrDefault(s => s.StepSequence == step && s.RecipeVersion == version)
                ?? Summaries.FirstOrDefault(s => s.StepSequence == step);
        if (summary is not null)
        {
            Chart = await reportingService.GetControlChartAsync(summary);
        }
    }

    // R12: the service checks the role and the comment.
    public async Task<IActionResult> OnPostClearAsync(string machineCode, string? comment)
    {
        try
        {
            await lotService.ClearMachineAsync(machineCode, comment ?? "", currentUser.ToActor());
            TempData["Success"] = $"{machineCode} checked and cleared. It can run lots again.";
        }
        catch (DomainException exception)
        {
            TempData["Error"] = exception.Message;
        }

        return RedirectToPage(new { machine = machineCode });
    }
}
