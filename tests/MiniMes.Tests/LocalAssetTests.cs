using System.Net;
using System.Text.RegularExpressions;

namespace MiniMes.Tests;

// Tester, Task 08: the template files were deleted (_ValidationScriptsPartial and the jQuery folders).
// Every page must still load every file it points to from wwwroot, and nothing from the internet
// (CLAUDE.md: "No CDN links ... The core app must work with no internet connection"; PLAN.md section 2:
// Tabler served locally). A layout or page that names a missing wwwroot file fails here.
[Collection(DatabaseCollection.Name)]
public class LocalAssetTests(MesTestDatabase database) : IAsyncLifetime
{
    private static readonly Regex Reference = new("(?:src|href)=\"([^\"]+)\"");

    public Task InitializeAsync()
    {
        return database.ResetAsync();
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    // minimumFiles: a page with the layout loads at least Tabler CSS + JS and site CSS + JS; the
    // Error page has no layout and loads only Tabler's CSS. It keeps the test from passing on an
    // empty list.
    // Task 08b: the Dashboard is a new page and the home page ("/" redirects to it).
    [Theory]
    [InlineData("/", 4)]
    [InlineData("/Dashboard", 4)]
    [InlineData("/Lots", 4)]
    [InlineData("/Lots?lot=L0005&panel=in", 4)]
    [InlineData("/Lots?lot=L0004&panel=out", 4)]
    [InlineData("/Holds", 4)]
    [InlineData("/History/L0001", 4)]
    [InlineData("/Tools", 4)]
    [InlineData("/Equipment", 4)]
    [InlineData("/MasterData", 4)]
    [InlineData("/Error", 1)]
    public async Task Task08_EveryFileAPageReferences_IsServedLocally_AndNothingComesFromTheInternet(string page, int minimumFiles)
    {
        await using var app = TestApp.Start(database, 5);
        var client = app.CreateClient();

        var html = await client.GetStringAsync(page);
        var references = Reference.Matches(html).Select(m => WebUtility.HtmlDecode(m.Groups[1].Value)).Distinct().ToList();

        var external = references.Where(r => r.StartsWith("http:", StringComparison.OrdinalIgnoreCase)
            || r.StartsWith("https:", StringComparison.OrdinalIgnoreCase) || r.StartsWith("//")).ToList();
        Assert.True(external.Count == 0, $"{page} points outside the app: {string.Join(", ", external)}");

        // A file is a local reference whose last path segment has an extension (".css", ".js", ".ico").
        var files = references.Where(r => r.StartsWith('/') && Path.HasExtension(r.Split('?')[0])).ToList();
        Assert.True(files.Count >= minimumFiles, $"{page}: expected at least {minimumFiles} local files, found: {string.Join(", ", files)}");

        var missing = new List<string>();
        foreach (var file in files)
        {
            var response = await client.GetAsync(file);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                missing.Add($"{file} -> {(int)response.StatusCode}");
            }
        }

        Assert.True(missing.Count == 0, $"{page} references files that are not served: {string.Join(", ", missing)}");
    }

    // The deleted template files are really gone from what the app serves.
    [Theory]
    [InlineData("/lib/jquery/dist/jquery.min.js")]
    [InlineData("/lib/jquery-validation/dist/jquery.validate.min.js")]
    [InlineData("/lib/jquery-validation-unobtrusive/dist/jquery.validate.unobtrusive.min.js")]
    public async Task Task08_DeletedTemplateFiles_AreNotServed(string url)
    {
        await using var app = TestApp.Start(database, 5);
        var client = app.CreateClient();

        var response = await client.GetAsync(url);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
