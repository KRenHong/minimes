using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MiniMes.Web.Domain;
using MiniMes.Web.Services;

namespace MiniMes.Web.Pages.Lots;

// The work page: the new-lot form, the lots table and, for one chosen lot, the track-in or track-out
// panel. The numbers and charts are on the Dashboard (Task 08b).
// Every POST ends with a redirect (Post/Redirect/Get), so reloading the page never repeats it.
// The message for the user travels to the next page in TempData, and _Layout shows it.
public class IndexModel(LotService lotService, CurrentUser currentUser) : PageModel
{
    private const string TrackInPanel = "in";
    private const string TrackOutPanel = "out";

    public List<Lot> Lots { get; private set; } = [];

    // Only the track-in panel needs the machines, so they are loaded only when it is shown.
    public List<Domain.Equipment> Machines { get; private set; } = [];

    // "null!": OnGetAsync always fills this in before the page is drawn (a POST that fits no handler
    // is redirected by OnPost, so the page is never drawn without it). The new-lot form names the
    // product and first step, and the track-in panel lists every step.
    public Domain.Route Route { get; private set; } = null!;

    // The lot in the panel above the table. At most one of these two is set; with neither, there is
    // no panel at all.
    public Lot? TrackInLot { get; private set; }
    public Lot? TrackOutLot { get; private set; }

    // R13: while a simulated machine runs a lot, the page reloads itself (PageRefresh), so the
    // automatic track-out (S6F11) shows up without a click. Not while a form for a lot is open (the
    // track-in panel, or the track-out panel of a lot on a normal machine): a reload would throw away
    // what someone is typing. The open track-out panel of the running lot itself has no form, only
    // "Waiting for … to report", so that one does reload.
    public bool RefreshWhileRunning
    {
        get
        {
            if (TrackInLot is not null)
            {
                return false;
            }

            if (TrackOutLot is not null)
            {
                return TrackOutLot.CurrentEquipment is { IsSimulated: true };
            }

            return Lots.Any(l => l.Status == LotStatus.InProcess && l.CurrentEquipment is { IsSimulated: true });
        }
    }

    // /Lots?lot=L0006&panel=in opens the track-in panel for L0006.
    public async Task OnGetAsync(string? lot, string? panel)
    {
        Lots = await lotService.GetLotsAsync();
        Route = await lotService.GetRouteAsync();

        // The status is checked too, because an old link may no longer fit the lot.
        var selectedLot = Lots.SingleOrDefault(l => l.LotNumber == lot);
        if (panel == TrackInPanel && selectedLot?.Status == LotStatus.Waiting)
        {
            TrackInLot = selectedLot;
            Machines = await lotService.GetMachinesAsync();
        }
        else if (panel == TrackOutPanel && selectedLot?.Status == LotStatus.InProcess)
        {
            TrackOutLot = selectedLot;
        }
    }

    // A POST that fits no named handler (no "?handler=", or an unknown one, from a hand-made form)
    // lands here: a handler without a name is used for every POST that no named handler fits. Without
    // it, Razor Pages would draw the page without running OnGetAsync, Route would be null and the answer
    // a 500. Like after every POST, redirect to the page itself. It changes nothing.
    public IActionResult OnPost()
    {
        return RedirectToPage();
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
            var lot = await lotService.TrackInAsync(lotNumber, step, machine, rowVersion ?? [], currentUser.ToActor());

            // R13: a simulated machine reports the measurement itself.
            TempData["Success"] = lot.CurrentEquipment is { IsSimulated: true }
                ? $"{lotNumber} tracked in at step {step} on {machine}. The MES sent the start command (S2F41); {machine} reports the measurement when the run is done."
                : $"{lotNumber} tracked in at step {step} on {machine}. Enter the measurement when the run finishes.";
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

    // The measurement is posted as text. NumberInput reads it the same way on every computer; the
    // Master data page uses it for the recipe limits too.
    public static bool TryParseMeasurement(string? text, out decimal value)
    {
        return NumberInput.TryParse(text, out value);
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
