using System.Globalization;
using MiniMes.Web.Pages.Lots;

namespace MiniMes.Tests;

// R3: the track-out form must read a number the same way on every computer.
public class MeasurementInputTests
{
    [Theory]
    [InlineData("en-US")]
    [InlineData("de-DE")]
    [InlineData("fr-FR")]
    public void R3_Measurement_IsReadTheSameWayInEveryLanguage(string language)
    {
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo(language);
        try
        {
            Assert.True(IndexModel.TryParseMeasurement("200.5", out var value));
            Assert.Equal(200.5m, value);
            Assert.False(IndexModel.TryParseMeasurement("200,5", out _));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("1,015")]
    [InlineData("1e3")]
    public void R3_Measurement_ThatIsNotAPlainNumber_IsRefused(string? text)
    {
        Assert.False(IndexModel.TryParseMeasurement(text, out _));
    }
}
