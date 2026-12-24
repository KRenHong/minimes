using System.Globalization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MiniMes.Web.Data;
using MiniMes.Web.Domain;

namespace MiniMes.Tests;

// The whole web app inside a test (WebApplicationFactory, Q25), with the real gateway, simulator and
// message handler, against the test database. Used by the tester's equipment and page tests.
// Waiting is always "until a condition is true, at most WaitLimit", never a fixed sleep.
public static class TestApp
{
    public static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(20);

    public static WebApplicationFactory<Program> Start(MesTestDatabase database, double runDelaySeconds)
    {
        string connection;
        using (var db = database.CreateContext())
        {
            connection = db.Database.GetConnectionString()!;
        }

        var app = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:Mes", connection);
            builder.UseSetting("Simulator:RunDelaySeconds", runDelaySeconds.ToString(CultureInfo.InvariantCulture));
            builder.UseSetting("Logging:LogLevel:Microsoft.EntityFrameworkCore", "Warning");

            // Task 09: a test never sends anything to Sentry or Grafana, even on a PC where the owner
            // has set the real values as environment variables. (User-secrets are not read at all
            // here: ASP.NET Core loads them only in the Development environment.) Empty means off.
            builder.UseSetting("Sentry:Dsn", "");
            builder.UseSetting("OTEL_EXPORTER_OTLP_ENDPOINT", "");
        });

        // Reading Services starts the app. Never let a test touch any database but the test one.
        using var scope = app.Services.CreateScope();
        var appDatabase = scope.ServiceProvider.GetRequiredService<MesDbContext>().Database.GetDbConnection().Database;
        Assert.StartsWith("MiniMes_Tests", appDatabase);
        return app;
    }

    public static async Task WaitUntilAsync(Func<Task<bool>> condition, string what)
    {
        var deadline = DateTime.UtcNow + WaitLimit;
        while (!await condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"Waited {WaitLimit.TotalSeconds} s for: {what}");
            }

            // A polling interval, not a wait for the result.
            await Task.Delay(50);
        }
    }

    public static async Task<long> NextMessageIdAsync(MesTestDatabase database)
    {
        await using var db = database.CreateContext();
        return (await db.EquipmentMessages.MaxAsync(m => (long?)m.Id) ?? 0) + 1;
    }

    public static async Task<List<EquipmentMessage>> ReadMessagesAsync(MesTestDatabase database, long firstId)
    {
        await using var db = database.CreateContext();
        return await db.EquipmentMessages.AsNoTracking().Where(m => m.Id >= firstId).OrderBy(m => m.Id).ToListAsync();
    }

    public static async Task WaitForMessageAsync(MesTestDatabase database, long firstId, string code, int count = 1)
    {
        await WaitUntilAsync(
            async () => (await ReadMessagesAsync(database, firstId)).Count(m => Code(m) == code) >= count,
            $"{count} x {code} logged");
    }

    public static string Code(EquipmentMessage message)
    {
        return $"S{message.Stream}F{message.Function}";
    }
}
