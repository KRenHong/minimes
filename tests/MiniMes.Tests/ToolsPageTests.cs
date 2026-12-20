using Microsoft.AspNetCore.Http;
using MiniMes.Web.Pages.Tools;
using MiniMes.Web.Services;

namespace MiniMes.Tests;

// Which control chart the Tools page chooses. The page model is a normal class, so a test can call
// it without a browser.
[Collection(DatabaseCollection.Name)]
public class ToolsPageTests(MesTestDatabase database) : IAsyncLifetime
{
    public Task InitializeAsync()
    {
        return database.ResetAsync();
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    // SPT-03 has run step 20 in the seed data, and never step 30.
    [Theory]
    [InlineData(null, 20)]
    [InlineData(20, 20)]
    [InlineData(30, null)]
    public async Task Chart_IsOfTheChosenStep_NeverOfAnotherOne(int? chosenStep, int? expectedStep)
    {
        await using var db = database.CreateContext();
        var page = new IndexModel(
            new ReportingService(db), new LotService(db, new RecordingGateway()), new CurrentUser(new HttpContextAccessor()));

        await page.OnGetAsync("SPT-03", chosenStep, version: null);

        Assert.Equal("SPT-03", page.SelectedMachine);
        Assert.Equal(expectedStep, page.Chart?.Summary.StepSequence);
    }
}
