using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace MiniMes.Tests;

// TempData without a cookie: it starts empty and forgets what is saved. Enough for a test that only
// puts values into a TempDataDictionary and reads them back in the same request.
public class EmptyTempDataProvider : ITempDataProvider
{
    public IDictionary<string, object> LoadTempData(HttpContext context)
    {
        return new Dictionary<string, object>();
    }

    public void SaveTempData(HttpContext context, IDictionary<string, object> values)
    {
    }
}
