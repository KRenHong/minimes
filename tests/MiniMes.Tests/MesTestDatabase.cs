using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using MiniMes.Web.Data;

namespace MiniMes.Tests;

// A real SQL Server database for the tests. xUnit makes one object of this class per test run and
// gives it to every test class in the DatabaseCollection.
public class MesTestDatabase : IAsyncLifetime
{
    private const string DefaultConnection = @"Server=(localdb)\MSSQLLocalDB;Database=MiniMes_Tests;Trusted_Connection=True";

    // A fixed date, so a test never depends on the day it runs.
    public static readonly DateOnly SeedDate = new(2026, 5, 20);

    private readonly DbContextOptions<MesDbContext> _options;

    public MesTestDatabase()
    {
        var connection = Environment.GetEnvironmentVariable("MINIMES_TEST_CONNECTION") ?? DefaultConnection;

        // This class drops the database, so a wrong setting must never reach the demo data.
        var databaseName = new SqlConnectionStringBuilder(connection).InitialCatalog;
        if (!databaseName.StartsWith("MiniMes_Tests", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"The test database must be named MiniMes_Tests..., not '{databaseName}'.");
        }

        _options = new DbContextOptionsBuilder<MesDbContext>().UseSqlServer(connection).Options;
    }

    // Once per test run. Migrate, not EnsureCreated: EnsureCreated skips the migrations, so it
    // would miss everything that only a migration creates, such as SQL views.
    public async Task InitializeAsync()
    {
        await using var db = CreateContext();
        await db.Database.EnsureDeletedAsync();
        await db.Database.MigrateAsync();
    }

    // The database stays after the run, so a failed test can be examined with SQL.
    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    // A new context knows nothing about earlier ones, so it reads what is really stored.
    public MesDbContext CreateContext()
    {
        return new MesDbContext(_options);
    }

    // Before each test: back to the seed data. A table is emptied before the tables it points to.
    // Only test code may delete history (R8).
    public async Task ResetAsync()
    {
        await using var db = CreateContext();
        await db.LotEvents.ExecuteDeleteAsync();
        await db.DispositionRequests.ExecuteDeleteAsync();
        await db.EquipmentMessages.ExecuteDeleteAsync();
        await db.Lots.ExecuteDeleteAsync();
        await db.EquipmentEvents.ExecuteDeleteAsync();
        await db.EquipmentQualifications.ExecuteDeleteAsync();
        await db.Equipment.ExecuteDeleteAsync();
        await db.RecipeVersions.ExecuteDeleteAsync();
        await db.Recipes.ExecuteDeleteAsync();
        await db.RouteSteps.ExecuteDeleteAsync();
        await db.Routes.ExecuteDeleteAsync();
        await db.Products.ExecuteDeleteAsync();

        await SeedData.SeedAsync(db, SeedDate);
    }
}
