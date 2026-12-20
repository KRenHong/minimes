using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MiniMes.Web.Data;
using MiniMes.Web.Pages.Holds;
using MiniMes.Web.Services;

namespace MiniMes.Tests;

// The "Simulate AI request" button is for Development only. Hiding it is not enough, so this calls
// the method behind it directly, like a form that is sent by hand.
public class SimulateAiRequestTests
{
    [Fact]
    public async Task R10_SimulateAiRequest_InProduction_IsNotFound()
    {
        // A context without a connection: the answer must come before any database work.
        await using var db = new MesDbContext(new DbContextOptionsBuilder<MesDbContext>().UseSqlServer().Options);
        var environment = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" }).Environment;
        var page = new IndexModel(new LotService(db, new RecordingGateway()), new CurrentUser(new HttpContextAccessor()), environment);

        var result = await page.OnPostSimulateAiRequestAsync();

        Assert.IsType<NotFoundResult>(result);
        Assert.False(page.CanSimulateAiRequest);
    }
}
