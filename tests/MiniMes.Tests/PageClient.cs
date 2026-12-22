using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;

namespace MiniMes.Tests;

// A browser without a screen: it keeps cookies (role, antiforgery, TempData) and follows redirects.
// A POST is "hand-made": it sends exactly the fields the test gives, plus the antiforgery token of
// the last page it loaded, like a form that someone edited before sending.
public class PageClient
{
    private static readonly Regex TokenPattern = new("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"");

    private readonly HttpClient _client;
    private string _lastHtml = "";

    public PageClient(WebApplicationFactory<Program> app)
    {
        _client = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = true, HandleCookies = true });
    }

    // The raw HTML, as the server wrote it (encoded).
    public async Task<string> GetAsync(string url)
    {
        var response = await _client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        _lastHtml = await response.Content.ReadAsStringAsync();
        return _lastHtml;
    }

    // Posts with the antiforgery token of the last loaded page and returns the page after the redirect.
    public async Task<string> PostAsync(string url, Dictionary<string, string> fields)
    {
        var match = TokenPattern.Match(_lastHtml);
        Assert.True(match.Success, "The last page has no antiforgery token. Load a page with a form first.");
        var withToken = new Dictionary<string, string>(fields) { ["__RequestVerificationToken"] = match.Groups[1].Value };

        var response = await _client.PostAsync(url, new FormUrlEncodedContent(withToken));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        _lastHtml = await response.Content.ReadAsStringAsync();
        return _lastHtml;
    }

    // Like PostAsync, for a form that sends one name several times (ticked checkboxes, e.g. "qualified").
    public async Task<string> PostPairsAsync(string url, List<KeyValuePair<string, string>> fields)
    {
        var match = TokenPattern.Match(_lastHtml);
        Assert.True(match.Success, "The last page has no antiforgery token. Load a page with a form first.");
        var withToken = new List<KeyValuePair<string, string>>(fields) { new("__RequestVerificationToken", match.Groups[1].Value) };

        var response = await _client.PostAsync(url, new FormUrlEncodedContent(withToken));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        _lastHtml = await response.Content.ReadAsStringAsync();
        return _lastHtml;
    }

    // Posts without any token. Returns only the status code.
    public async Task<HttpStatusCode> PostWithoutTokenAsync(string url, Dictionary<string, string> fields)
    {
        var response = await _client.PostAsync(url, new FormUrlEncodedContent(fields));
        return response.StatusCode;
    }

    // The role switch in the page header (Q14). Any role other than Engineer counts as Operator.
    public async Task SwitchRoleAsync(string role)
    {
        await GetAsync("/Lots");
        await PostAsync("/SwitchRole", new Dictionary<string, string> { ["role"] = role, ["returnUrl"] = "/Lots" });
    }

    // The page as a person reads it: "&#x2192;" becomes "→", "&lt;" becomes "<".
    public static string Decoded(string html)
    {
        return WebUtility.HtmlDecode(html);
    }
}
