using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MiniMes.Web.Data;

namespace MiniMes.Tests;

// PLAN.md section 8 and Q22: views and the first and third index in one migration, the second
// index (LotEvents (EquipmentId, Type, Timestamp) INCLUDE (Measurement, Result)) alone in a later
// one, so it can be measured before and after. This walks the test database down to InitialCreate
// and up again, and always ends on the newest migration with fresh seed data.
[Collection(DatabaseCollection.Name)]
public class MigrationStepsTests(MesTestDatabase database) : IAsyncLifetime
{
    private const string SecondIndex = "IX_LotEvents_EquipmentId_Type_Timestamp";

    public Task InitializeAsync()
    {
        return database.ResetAsync();
    }

    // Whatever happened in the test, the next test class gets the full schema back.
    public async Task DisposeAsync()
    {
        await using var db = database.CreateContext();
        await db.Database.MigrateAsync();
        await database.ResetAsync();
    }

    [Fact]
    public async Task Section8_SecondIndexOnlyAfterTheSecondMigration_AndDownAndUpAgainWork()
    {
        await using var db = database.CreateContext();
        var migrator = db.GetService<IMigrator>();

        Assert.Equal(["InitialCreate", "AddReportingViews", "AddLotEventsEquipmentIndex"], await AppliedAsync(db));
        Assert.Equal(["vw_CycleTime", "vw_SpcByTool", "vw_WipByStep", "vw_YieldByTool"], await ViewsAsync(db));
        Assert.Contains(SecondIndex, await IndexesAsync(db, "LotEvents"));
        Assert.Equal(["Measurement", "Result"], await IncludedColumnsAsync(db, SecondIndex));

        // One step down: the views and the first and third index stay, the second index is gone.
        await migrator.MigrateAsync("AddReportingViews");

        Assert.Equal(["InitialCreate", "AddReportingViews"], await AppliedAsync(db));
        Assert.Equal(4, (await ViewsAsync(db)).Count);
        var lotEventIndexes = await IndexesAsync(db, "LotEvents");
        Assert.DoesNotContain(SecondIndex, lotEventIndexes);
        Assert.Contains("IX_LotEvents_LotId_Timestamp", lotEventIndexes);
        Assert.Contains("IX_EquipmentMessages_EquipmentId_Timestamp", await IndexesAsync(db, "EquipmentMessages"));

        // Down to InitialCreate: no views and none of the three indexes of section 8.
        await migrator.MigrateAsync("InitialCreate");

        Assert.Equal(["InitialCreate"], await AppliedAsync(db));
        Assert.Empty(await ViewsAsync(db));
        var initialIndexes = await IndexesAsync(db, "LotEvents");
        Assert.DoesNotContain(SecondIndex, initialIndexes);
        Assert.DoesNotContain("IX_LotEvents_LotId_Timestamp", initialIndexes);
        Assert.DoesNotContain("IX_EquipmentMessages_EquipmentId_Timestamp", await IndexesAsync(db, "EquipmentMessages"));

        // And up again, with the data still there: every view can be read.
        await migrator.MigrateAsync();

        Assert.Equal(["InitialCreate", "AddReportingViews", "AddLotEventsEquipmentIndex"], await AppliedAsync(db));
        Assert.Equal(["Measurement", "Result"], await IncludedColumnsAsync(db, SecondIndex));
        await using var check = database.CreateContext();
        Assert.NotEmpty(await check.WipByStep.ToListAsync());
        Assert.NotEmpty(await check.YieldByTool.ToListAsync());
        Assert.NotEmpty(await check.CycleTimes.ToListAsync());
        Assert.NotEmpty(await check.SpcByTool.ToListAsync());
    }

    private static async Task<List<string>> AppliedAsync(MesDbContext db)
    {
        return (await db.Database.GetAppliedMigrationsAsync()).Select(name => name[(name.IndexOf('_') + 1)..]).ToList();
    }

    private static async Task<List<string>> ViewsAsync(MesDbContext db)
    {
        return (await db.Database.SqlQuery<string>($"SELECT name AS Value FROM sys.views WHERE name LIKE N'vw[_]%'").ToListAsync())
            .Order()
            .ToList();
    }

    private static async Task<List<string>> IndexesAsync(MesDbContext db, string table)
    {
        return await db.Database
            .SqlQuery<string>($"SELECT name AS Value FROM sys.indexes WHERE object_id = OBJECT_ID({"dbo." + table}) AND name IS NOT NULL")
            .ToListAsync();
    }

    private static async Task<List<string>> IncludedColumnsAsync(MesDbContext db, string index)
    {
        return (await db.Database.SqlQuery<string>($"""
            SELECT c.name AS Value
            FROM sys.indexes i
            JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
            JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
            WHERE i.name = {index} AND ic.is_included_column = 1
            """).ToListAsync()).Order().ToList();
    }
}
