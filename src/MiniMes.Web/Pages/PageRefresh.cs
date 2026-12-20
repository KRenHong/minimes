using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace MiniMes.Web.Pages;

// R13: the Equipment page, and the Lots page while a simulated machine runs a lot, reload themselves
// so that what the machine reports shows up without a click. A banner from the last action lives
// in TempData and is gone after one reload, so a page that shows one waits longer, giving people
// time to read it.
public static class PageRefresh
{
    public const int Seconds = 2;
    public const int SecondsWithBanner = 6;

    // Peek reads without removing: _Layout still shows the banner on this page.
    public static int SecondsFor(ITempDataDictionary tempData)
    {
        var hasBanner = tempData.Peek("Success") is not null
            || tempData.Peek("Warning") is not null
            || tempData.Peek("Error") is not null;

        if (hasBanner)
        {
            return SecondsWithBanner;
        }

        return Seconds;
    }
}
