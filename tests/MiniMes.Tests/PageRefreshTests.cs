using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using MiniMes.Web.Pages;

namespace MiniMes.Tests;

// R13 pages: a page that reloads itself waits 2 s, but 6 s while it shows a banner from the last
// action (Success, Warning or Error), so people can read it. No database.
public class PageRefreshTests
{
    [Fact]
    public void R13_NoBanner_ReloadsAfter2Seconds()
    {
        var tempData = new TempDataDictionary(new DefaultHttpContext(), new EmptyTempDataProvider());

        Assert.Equal(2, PageRefresh.SecondsFor(tempData));
    }

    [Theory]
    [InlineData("Success")]
    [InlineData("Warning")]
    [InlineData("Error")]
    public void R13_WithABanner_ReloadsAfter6Seconds(string kind)
    {
        var tempData = new TempDataDictionary(new DefaultHttpContext(), new EmptyTempDataProvider());
        tempData[kind] = "L0005 tracked in at step 20 on SPT-02.";

        Assert.Equal(6, PageRefresh.SecondsFor(tempData));
    }

    // Another TempData value is not a banner.
    [Fact]
    public void R13_OtherTempData_IsNotABanner()
    {
        var tempData = new TempDataDictionary(new DefaultHttpContext(), new EmptyTempDataProvider());
        tempData["SomethingElse"] = "x";

        Assert.Equal(2, PageRefresh.SecondsFor(tempData));
    }

    // Reading the banner for the refresh time must not use it up: the layout still shows it.
    [Fact]
    public void R13_AskingForTheTime_KeepsTheBannerForTheLayout()
    {
        var tempData = new TempDataDictionary(new DefaultHttpContext(), new EmptyTempDataProvider());
        tempData["Warning"] = "SPT-02 sends an alarm (S5F1).";

        PageRefresh.SecondsFor(tempData);

        Assert.Equal("SPT-02 sends an alarm (S5F1).", tempData["Warning"]);
        Assert.Equal(6, PageRefresh.SecondsFor(tempData));
    }
}
