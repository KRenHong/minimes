using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MiniMes.Web.Pages;

// The Lots page is the home page of this app.
public class IndexModel : PageModel
{
    public IActionResult OnGet()
    {
        return RedirectToPage("/Lots/Index");
    }
}
