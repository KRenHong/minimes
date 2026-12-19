using Microsoft.AspNetCore.Mvc.RazorPages;
using MiniMes.Web.Domain;
using MiniMes.Web.Services;

namespace MiniMes.Web.Pages.History;

// R8: there is no OnPost method here. History can be read, never changed.
public class IndexModel(LotService lotService) : PageModel
{
    // For the lot picker, newest first.
    public List<Lot> Lots { get; private set; } = [];

    // The lot that was asked for, or the newest lot.
    public string? LotNumber { get; private set; }

    // Null when there is no lot with that number.
    public LotHistory? History { get; private set; }

    // lotNumber comes from the address (/History/L0001) or from the picker (/History?lotNumber=L0001).
    public async Task OnGetAsync(string? lotNumber)
    {
        Lots = await lotService.GetLotsAsync();
        LotNumber = lotNumber ?? Lots.FirstOrDefault()?.LotNumber;

        if (LotNumber is not null)
        {
            History = await lotService.GetLotHistoryAsync(LotNumber);
        }
    }

    // The unit of a measurement, e.g. "nm". The page asks only for TrackOut events, which always
    // have a recipe version (R3).
    public string Unit(LotEvent trackOut)
    {
        return History!.Units[trackOut.RecipeVersionId!.Value];
    }
}
