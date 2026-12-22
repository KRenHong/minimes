using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;

namespace MiniMes.Tests;

// Task 08b fix round 1: a hand-made POST to a page, with a valid antiforgery token but with no handler
// or a handler name the page does not have. Razor Pages then finds no method to run and draws the page
// without OnGetAsync, so the page's data is missing (it was a 500 on the Dashboard, Lots and Master data
// pages; the other pages still drew something). Such a POST must change nothing and must not be a
// server error.
[Collection(DatabaseCollection.Name)]
public class HandMadePostTests(MesTestDatabase database) : IAsyncLifetime
{
    private static readonly Regex Token = new("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"");

    private readonly LotServiceCalls _lots = new(database);

    public Task InitializeAsync()
    {
        return database.ResetAsync();
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    [Theory]
    [InlineData("/Dashboard", "")]
    [InlineData("/Dashboard", "?handler=Create")]
    [InlineData("/Lots", "")]
    [InlineData("/Lots", "?handler=Nothing")]
    [InlineData("/Holds", "")]
    [InlineData("/Holds", "?handler=Nothing")]
    [InlineData("/History/L0001", "")]
    [InlineData("/Tools", "")]
    [InlineData("/Equipment", "")]
    [InlineData("/MasterData", "")]
    [InlineData("/MasterData", "?handler=Nothing")]
    public async Task Task08b_PostWithoutAMatchingHandler_IsNoServerError_AndChangesNothing(string page, string query)
    {
        await using var app = TestApp.Start(database, 5);
        var client = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });

        // Every page with the layout has the role switch form, so it has a token.
        var html = await client.GetStringAsync(page);
        var token = WebUtility.HtmlDecode(Token.Match(html).Groups[1].Value);
        var before = await _lots.ReadEverythingAsync();

        var answer = await client.PostAsync(page + query, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["waferCount"] = "25"
        }));

        Assert.True((int)answer.StatusCode < 500, $"POST {page}{query} answered {(int)answer.StatusCode}");
        Assert.Equal(before, await _lots.ReadEverythingAsync());
    }

    // The three pages that gave a 500 now have a handler without a name (OnPost), which redirects to the
    // page itself, like the end of every other POST. A named handler still wins when its name is given
    // (the other page tests post to Create, TrackIn, AddStep, ...).
    [Theory]
    [InlineData("/Dashboard", "")]
    [InlineData("/Dashboard", "?handler=Create")]
    [InlineData("/Lots", "")]
    [InlineData("/Lots", "?handler=Nothing")]
    [InlineData("/MasterData", "")]
    [InlineData("/MasterData", "?handler=Nothing")]
    public async Task Task08b_PostWithoutAMatchingHandler_RedirectsToThePage(string page, string query)
    {
        await using var app = TestApp.Start(database, 5);
        var client = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        var token = WebUtility.HtmlDecode(Token.Match(await client.GetStringAsync(page)).Groups[1].Value);

        var answer = await client.PostAsync(page + query, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token
        }));

        Assert.Equal(HttpStatusCode.Redirect, answer.StatusCode);
        Assert.Equal(page, answer.Headers.Location?.OriginalString);
    }
}
