using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MiniMes.Web.Domain;
using MiniMes.Web.Services;

namespace MiniMes.Web.Pages.Lots;

// Every POST ends with a redirect (Post/Redirect/Get), so reloading the page never repeats it.
// The message for the user travels to the next page in TempData, and _Layout shows it.
public class IndexModel(LotService lotService, ReportingService reportingService, CurrentUser currentUser) : PageModel
{
    private const string TrackInPanel = "in";
    private const string TrackOutPanel = "out";

    public List<Lot> Lots { get; private set; } = [];
    public List<Domain.Equipment> Machines { get; private set; } = [];

    // "null!": OnGetAsync always fills this in before the page is drawn.
    public Domain.Route Route { get; private set; } = null!;

    // The cards and the three charts at the top.
    public KpiCounts Kpis { get; private set; } = null!;
    public List<WipCount> WipByStep { get; private set; } = [];
    public List<MachineYield> Yields { get; private set; } = [];
    public List<HourCount> TrackOutsPerHour { get; private set; } = [];

    // The lot in the side panel. At most one of these two is set.
    public Lot? TrackInLot { get; private set; }
    public Lot? TrackOutLot { get; private set; }

    // /Lots?lot=L0006&panel=in opens the track-in panel for L0006.
    public async Task OnGetAsync(string? lot, string? panel)
    {
        Lots = await lotService.GetLotsAsync();
        Machines = await lotService.GetMachinesAsync();
        Route = await lotService.GetRouteAsync();

        Kpis = await reportingService.GetKpiCountsAsync();
        WipByStep = await reportingService.GetWipByStepAsync();
        Yields = await reportingService.GetYieldByMachineAsync();
        TrackOutsPerHour = await reportingService.GetTrackOutsPerHourAsync(DateTime.Now);

        // The status is checked too, because an old link may no longer fit the lot.
        var selectedLot = Lots.SingleOrDefault(l => l.LotNumber == lot);
        if (panel == TrackInPanel && selectedLot?.Status == LotStatus.Waiting)
        {
            TrackInLot = selectedLot;
        }
        else if (panel == TrackOutPanel && selectedLot?.Status == LotStatus.InProcess)
        {
            TrackOutLot = selectedLot;
        }
    }

    public async Task<IActionResult> OnPostCreateAsync(int? waferCount)
    {
        try
        {
            // Empty or not a number arrives as null. 0 makes the domain give its normal message (R1).
            var lot = await lotService.CreateLotAsync(waferCount ?? 0, currentUser.ToActor());

            // "CurrentStep!": a new lot always waits at the first step (R1), so it is not null.
            TempData["Success"] = $"Created {lot.LotNumber} with {lot.WaferCount} wafers. "
                + $"It is waiting at step {lot.CurrentStep!.Sequence} ({lot.CurrentStep.Name}).";
            return RedirectToPanel(lot.LotNumber, TrackInPanel);
        }
        catch (DomainException exception)
        {
            TempData["Error"] = exception.Message;
            return RedirectToPage();
        }
    }

    public async Task<IActionResult> OnPostTrackInAsync(string lotNumber, int step, string machine, byte[]? rowVersion)
    {
        try
        {
            await lotService.TrackInAsync(lotNumber, step, machine, rowVersion ?? [], currentUser.ToActor());
            TempData["Success"] = $"{lotNumber} tracked in at step {step} on {machine}. Enter the measurement when the run finishes.";
            return RedirectToPanel(lotNumber, TrackOutPanel);
        }
        catch (DomainException exception)
        {
            TempData["Error"] = exception.Message;
            return RedirectToPanel(lotNumber, TrackInPanel);
        }
    }

    public async Task<IActionResult> OnPostTrackOutAsync(string lotNumber, string? measurement, byte[]? rowVersion)
    {
        if (!TryParseMeasurement(measurement, out var value))
        {
            TempData["Error"] = "Enter the measurement as a number. Use a point for decimals, e.g. 200.5.";
            return RedirectToPanel(lotNumber, TrackOutPanel);
        }

        try
        {
            var outcome = await lotService.TrackOutAsync(lotNumber, value, rowVersion ?? [], currentUser.ToActor());
            ShowOutcome(outcome);
            return RedirectToPage();
        }
        catch (DomainException exception)
        {
            TempData["Error"] = exception.Message;
            return RedirectToPanel(lotNumber, TrackOutPanel);
        }
    }

    // The measurement is posted as text and read here. ASP.NET Core would read a decimal with the
    // computer's language setting, and on German Windows "200.5" would become 2005. A comma is
    // refused, because "1,015" can mean two different numbers.
    public static bool TryParseMeasurement(string? text, out decimal value)
    {
        const NumberStyles allowed = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint
            | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite;
        return decimal.TryParse(text, allowed, CultureInfo.InvariantCulture, out value);
    }

    private void ShowOutcome(TrackOutOutcome outcome)
    {
        var lotNumber = outcome.Lot.LotNumber;

        // Null when the lot has finished its last step (R4).
        var nextStep = outcome.Lot.CurrentStep;

        switch (outcome.Result)
        {
            case MeasurementResult.Pass:
                TempData["Success"] = nextStep is null
                    ? $"Pass. {lotNumber} completed all steps."
                    : $"Pass. {lotNumber} moved to step {nextStep.Sequence} ({nextStep.Name}).";
                break;

            case MeasurementResult.Warning:
                var progress = nextStep is null ? "is completed" : $"moves on to step {nextStep.Sequence}";
                TempData["Warning"] = $"Inside spec but outside control limits. {lotNumber} {progress}, "
                    + $"and an engineer is alerted to check {outcome.MachineCode}.";
                break;

            case MeasurementResult.Fail:
                var containment = outcome.HeldLotNumbers.Count == 0
                    ? ""
                    : $"{string.Join(" and ", outcome.HeldLotNumbers)} also held for containment. ";
                TempData["Error"] = $"Out of spec. {lotNumber} is on hold. {containment}"
                    + $"{outcome.MachineCode} is blocked until an engineer checks it.";
                break;
        }
    }

    private RedirectToPageResult RedirectToPanel(string lotNumber, string panel)
    {
        return RedirectToPage(new { lot = lotNumber, panel });
    }
}
