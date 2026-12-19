using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MiniMes.Web.Domain;
using MiniMes.Web.Services;

namespace MiniMes.Web.Pages.Holds;

public class IndexModel(LotService lotService, CurrentUser currentUser, IWebHostEnvironment environment) : PageModel
{
    // R10: how the AI assistant appears in the history.
    private static readonly Actor Assistant = new("ai-assistant", UserRole.Assistant, EventSource.Mcp);

    // Each held lot also has its pending request, if there is one.
    public List<Lot> HeldLots { get; private set; } = [];

    // "null!": OnGetAsync always fills this in before the page is drawn.
    public Domain.Route Route { get; private set; } = null!;

    // The lot in the side panel.
    public Lot? SelectedLot { get; private set; }

    public bool IsEngineer => currentUser.Role == UserRole.Engineer;

    // The button stands in for the AI assistant until Task 07, so it exists in Development only.
    public bool CanSimulateAiRequest => environment.IsDevelopment();

    // /Holds?lot=L0006 opens the decision panel for L0006.
    public async Task OnGetAsync(string? lot)
    {
        HeldLots = await lotService.GetHeldLotsAsync();
        Route = await lotService.GetRouteAsync();
        SelectedLot = HeldLots.SingleOrDefault(l => l.LotNumber == lot);
    }

    public async Task<IActionResult> OnPostDecideAsync(
        string lotNumber, DispositionAction? decision, string? reason, byte[]? rowVersion)
    {
        // Null when nothing was chosen, or when a crafted form sent another word.
        if (decision is null)
        {
            TempData["Error"] = "Choose Release, Rework or Scrap.";
            return RedirectToPage(new { lot = lotNumber });
        }

        try
        {
            var outcome = await lotService.DecideAsync(
                lotNumber, decision.Value, reason ?? "", rowVersion ?? [], currentUser.ToActor());
            TempData["Success"] = Describe(outcome);
            return RedirectToPage();
        }
        catch (DomainException exception)
        {
            TempData["Error"] = exception.Message;
            return RedirectToPage(new { lot = lotNumber });
        }
    }

    public async Task<IActionResult> OnPostApproveAsync(int requestId, byte[]? rowVersion)
    {
        try
        {
            var outcome = await lotService.ApproveRequestAsync(requestId, rowVersion ?? [], currentUser.ToActor());
            TempData["Success"] = Describe(outcome);
        }
        catch (DomainException exception)
        {
            TempData["Error"] = exception.Message;
        }

        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRejectAsync(int requestId, byte[]? rowVersion)
    {
        try
        {
            var request = await lotService.RejectRequestAsync(requestId, rowVersion ?? [], currentUser.ToActor());
            TempData["Success"] = $"AI request #{request.Id} rejected. {request.Lot.LotNumber} stays on hold.";
        }
        catch (DomainException exception)
        {
            TempData["Error"] = exception.Message;
        }

        return RedirectToPage();
    }

    // Asks to release the first held lot that has no request yet.
    public async Task<IActionResult> OnPostSimulateAiRequestAsync()
    {
        // Checked here too: hiding the button does not stop a form that is sent by hand.
        if (!CanSimulateAiRequest)
        {
            return NotFound();
        }

        var heldLots = await lotService.GetHeldLotsAsync();
        var lot = heldLots.FirstOrDefault(l => l.DispositionRequests.Count == 0);
        if (lot is null)
        {
            TempData["Error"] = "There is no held lot for the AI to ask about. Fail a measurement first.";
            return RedirectToPage();
        }

        try
        {
            await lotService.RequestDispositionAsync(
                lot.LotNumber, DispositionAction.Release, "Simulated request. The AI cannot release lots itself.", Assistant);
            TempData["Warning"] = $"The AI assistant asked to release {lot.LotNumber}. The request waits for an engineer below.";
        }
        catch (DomainException exception)
        {
            TempData["Error"] = exception.Message;
        }

        return RedirectToPage();
    }

    private static string Describe(DispositionOutcome outcome)
    {
        var lotNumber = outcome.Lot.LotNumber;

        // Null when the lot is completed or scrapped.
        var step = outcome.Lot.CurrentStep?.Sequence;

        switch (outcome.Action)
        {
            case DispositionAction.Scrap:
                return $"{lotNumber} scrapped and removed from production.";

            case DispositionAction.Rework:
                return $"{lotNumber} sent to rework. It is waiting to redo step {step}.";

            default:
                // R6: after a Fail a released lot moves on, after any other hold it continues.
                if (outcome.HoldKind != HoldKind.Fail)
                {
                    return $"{lotNumber} released. It continues at step {step}.";
                }

                return step is null
                    ? $"{lotNumber} released as is and completed."
                    : $"{lotNumber} released as is and moved to step {step}.";
        }
    }
}
