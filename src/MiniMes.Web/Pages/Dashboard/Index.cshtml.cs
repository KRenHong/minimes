using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MiniMes.Web.Services;

namespace MiniMes.Web.Pages.Dashboard;

// The home page: the line at a glance. It only reads: it has no form, and its one POST handler only
// redirects back. So every role sees the same page. The numbers come from ReportingService, exactly
// as they did on the Lots page before Task 08b.
public class IndexModel(ReportingService reportingService) : PageModel
{
    // "null!": OnGetAsync always fills this in before the page is drawn.
    public KpiCounts Kpis { get; private set; } = null!;

    public List<WipCount> WipByStep { get; private set; } = [];
    public List<MachineYield> Yields { get; private set; } = [];
    public List<HourCount> TrackOutsPerHour { get; private set; } = [];

    public async Task OnGetAsync()
    {
        Kpis = await reportingService.GetKpiCountsAsync();
        WipByStep = await reportingService.GetWipByStepAsync();
        Yields = await reportingService.GetYieldByMachineAsync();

        // The local time of this computer: "today" and the hours on the chart are local.
        TrackOutsPerHour = await reportingService.GetTrackOutsPerHourAsync(DateTime.Now);
    }

    // A hand-made POST (this page has no form) lands here: a handler without a name is used for every
    // POST that no named handler fits, also "?handler=Create". Without it, Razor Pages would draw the
    // page without running OnGetAsync, Kpis would be null and the answer a 500. Like after every POST,
    // redirect to the page itself (Post/Redirect/Get). It changes nothing.
    public IActionResult OnPost()
    {
        return RedirectToPage();
    }
}
