using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MiniMes.Web.Domain;
using MiniMes.Web.Services;

namespace MiniMes.Web.Pages.MasterData;

// Everyone may look at the master data; only an engineer may change it (R9). The service checks
// the role, so the forms are shown to operators too and the service refuses them.
public class IndexModel(MasterDataService masterDataService, LotService lotService, CurrentUser currentUser) : PageModel
{
    private const string NumberMessage = "Enter each limit as a number. Use a point for decimals, e.g. 1.94.";

    // "null!": OnGetAsync always fills this in before the page is drawn.
    public Domain.Route Route { get; private set; } = null!;
    public List<Domain.Equipment> Machines { get; private set; } = [];

    // R16: the grid shows which lot is running where, because that cell cannot be unticked.
    public List<Lot> LotsInProcess { get; private set; } = [];

    // The step whose row shows the rename form, from /MasterData?rename=20.
    public int? RenameStep { get; private set; }

    public bool IsEngineer => currentUser.Role == UserRole.Engineer;

    public async Task OnGetAsync(int? rename)
    {
        Route = await lotService.GetRouteAsync();
        Machines = await lotService.GetMachinesAsync();
        LotsInProcess = (await lotService.GetLotsAsync()).Where(l => l.Status == LotStatus.InProcess).ToList();
        RenameStep = rename;
    }

    // A POST that fits no named handler (no "?handler=", or an unknown one, from a hand-made form)
    // lands here: a handler without a name is used for every POST that no named handler fits. Without
    // it, Razor Pages would draw the page without running OnGetAsync, Route would be null and the answer
    // a 500. Like after every POST, redirect to the page itself. It changes nothing.
    public IActionResult OnPost()
    {
        return RedirectToPage();
    }

    // R17
    public async Task<IActionResult> OnPostAddStepAsync(
        int? sequence, string? name, string? shortName, string? recipeName, string? measurementName, string? unit,
        string? lsl, string? lcl, string? target, string? ucl, string? usl)
    {
        if (!TryParseLimits([lsl, lcl, target, ucl, usl], out var limits))
        {
            TempData["Error"] = NumberMessage;
            return RedirectToPage();
        }

        // A sequence that is empty or not a whole number arrives as null. 0 makes the domain give
        // its normal message. An empty text field becomes "", so the domain says what is missing.
        var newStep = new NewStep(sequence ?? 0, name ?? "", shortName ?? "", recipeName ?? "", measurementName ?? "", unit ?? "",
            limits[0], limits[1], limits[2], limits[3], limits[4]);

        try
        {
            var step = await masterDataService.AddStepAsync(newStep, currentUser.ToActor());
            TempData["Success"] = $"Step {step.Sequence} ({step.Name}) added with recipe {step.Recipe.Name} v1, which is active at once. "
                + "Qualify a machine for it below before a lot can be tracked in there.";
        }
        catch (DomainException exception)
        {
            TempData["Error"] = exception.Message;
        }

        return RedirectToPage();
    }

    // R17
    public async Task<IActionResult> OnPostRenameAsync(int sequence, string? name, string? shortName)
    {
        try
        {
            var step = await masterDataService.RenameStepAsync(sequence, name ?? "", shortName ?? "", currentUser.ToActor());
            TempData["Success"] = $"Step {step.Sequence} is now called {step.Name} ({step.ShortName}).";
            return RedirectToPage();
        }
        catch (DomainException exception)
        {
            TempData["Error"] = exception.Message;
            return RedirectToPage(new { rename = sequence });
        }
    }

    // R15
    public async Task<IActionResult> OnPostCreateVersionAsync(
        int sequence, string? lsl, string? lcl, string? target, string? ucl, string? usl)
    {
        if (!TryParseLimits([lsl, lcl, target, ucl, usl], out var limits))
        {
            TempData["Error"] = NumberMessage;
            return RedirectToPage();
        }

        try
        {
            var version = await masterDataService.CreateVersionAsync(
                sequence, limits[0], limits[1], limits[2], limits[3], limits[4], currentUser.ToActor());
            TempData["Success"] = $"{version.Recipe.Name} v{version.Version} created. It stays inactive until you activate it.";
        }
        catch (DomainException exception)
        {
            TempData["Error"] = exception.Message;
        }

        return RedirectToPage();
    }

    // R15
    public async Task<IActionResult> OnPostActivateAsync(int sequence, int version)
    {
        try
        {
            var activated = await masterDataService.ActivateVersionAsync(sequence, version, currentUser.ToActor());
            TempData["Success"] = $"{activated.Recipe.Name} v{activated.Version} is now the active version; the one before is inactive. "
                + "Lots that are already in process keep the version they started with.";
        }
        catch (DomainException exception)
        {
            TempData["Error"] = exception.Message;
        }

        return RedirectToPage();
    }

    // R16: every ticked box arrives as one "qualified" value, e.g. "SPT-03:20".
    public async Task<IActionResult> OnPostSaveQualificationsAsync(List<string> qualified)
    {
        var cells = new List<MachineStep>();
        foreach (var value in qualified)
        {
            var colon = value.LastIndexOf(':');
            if (colon < 1 || !int.TryParse(value[(colon + 1)..], out var stepSequence))
            {
                TempData["Error"] = "The qualification form was not understood. Reload the page and try again.";
                return RedirectToPage();
            }

            cells.Add(new MachineStep(value[..colon], stepSequence));
        }

        try
        {
            var changes = await masterDataService.SaveQualificationsAsync(cells, currentUser.ToActor());
            TempData["Success"] = Describe(changes);
        }
        catch (DomainException exception)
        {
            TempData["Error"] = exception.Message;
        }

        return RedirectToPage();
    }

    // The five limits in the order LSL, LCL, target, UCL, USL. False if any is not a number.
    private static bool TryParseLimits(string?[] texts, out decimal[] limits)
    {
        limits = new decimal[texts.Length];
        for (var i = 0; i < texts.Length; i++)
        {
            if (!NumberInput.TryParse(texts[i], out limits[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static string Describe(QualificationChanges changes)
    {
        if (changes.Added.Count == 0 && changes.Removed.Count == 0)
        {
            return "Qualification saved. Nothing changed.";
        }

        static string List(List<MachineStep> cells) =>
            string.Join(", ", cells.Select(c => $"{c.MachineCode} for step {c.StepSequence}"));

        var parts = new List<string>();
        if (changes.Added.Count > 0)
        {
            parts.Add($"Qualified: {List(changes.Added)}.");
        }

        if (changes.Removed.Count > 0)
        {
            parts.Add($"No longer qualified: {List(changes.Removed)}.");
        }

        return "Qualification saved. " + string.Join(" ", parts);
    }
}
