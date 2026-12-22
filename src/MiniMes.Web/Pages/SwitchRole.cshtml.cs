using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MiniMes.Web.Services;

namespace MiniMes.Web.Pages;

// The role switch in the header posts here. This page never shows anything itself; without a page
// to go back to, it sends the user to the home page ("/Index" redirects to the Dashboard).
public class SwitchRoleModel : PageModel
{
    public IActionResult OnGet()
    {
        return RedirectToPage("/Index");
    }

    public IActionResult OnPost(UserRole role, string? returnUrl)
    {
        // HttpOnly: page scripts cannot read the cookie. Without an end date it lasts until the
        // browser closes. CurrentUser treats any role other than Engineer as Operator.
        Response.Cookies.Append(CurrentUser.RoleCookie, role.ToString(), new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Lax
        });

        // Only go back to a page of this app. Otherwise a crafted form could send the user to
        // another website (an "open redirect").
        if (Url.IsLocalUrl(returnUrl))
        {
            return LocalRedirect(returnUrl);
        }

        return RedirectToPage("/Index");
    }
}
