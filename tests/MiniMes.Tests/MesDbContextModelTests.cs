using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using MiniMes.Web.Data;
using MiniMes.Web.Domain;

namespace MiniMes.Tests;

// Checks the EF Core model against PLAN.md section 4. The model is built in memory, so no test
// here opens a database connection.
public class MesDbContextModelTests
{
    // Every table and column of PLAN.md section 4.
    [Theory]
    [InlineData("Products", "Id,Code,Name")]
    [InlineData("Routes", "Id,ProductId,Name,Version")]
    [InlineData("RouteSteps", "Id,RouteId,Sequence,Name,ShortName")]
    [InlineData("Recipes", "Id,RouteStepId,Name")]
    [InlineData("RecipeVersions", "Id,RecipeId,Version,Parameters,MeasurementName,Unit,Lsl,Lcl,Target,Ucl,Usl,IsActive,CreatedAt,CreatedBy")]
    [InlineData("Equipment", "Id,Code,Name,IsSimulated,NeedsCheck")]
    [InlineData("EquipmentQualifications", "EquipmentId,RouteStepId")]
    [InlineData("EquipmentEvents", "Id,EquipmentId,Type,Timestamp,UserName,Comment")]
    [InlineData("EquipmentMessages", "Id,EquipmentId,Timestamp,Direction,Stream,Function,Name,LotId,Body")]
    [InlineData("Lots", "Id,LotNumber,ProductId,WaferCount,Status,HoldKind,HoldReason,CurrentStepId,CurrentEquipmentId,CurrentRecipeVersionId,ReworkCount,CreatedAt,RowVersion")]
    [InlineData("LotEvents", "Id,LotId,Type,Timestamp,UserName,Source,RouteStepId,EquipmentId,RecipeVersionId,RecipeName,RecipeVersion,Measurement,Result,LslAtTime,LclAtTime,UclAtTime,UslAtTime,Comment")]
    [InlineData("DispositionRequests", "Id,LotId,RequestedAction,Reason,RequestedBy,Source,Status,CreatedAt,DecidedBy,DecidedAt")]
    public void Model_Table_HasExactlyThePlannedColumns(string table, string expectedColumns)
    {
        using var db = CreateContext();

        var actual = GetTable(db, table).GetProperties().Select(p => p.GetColumnName()).Order();

        Assert.Equal(expectedColumns.Split(',').Order(), actual);
    }

    [Fact]
    public void Model_HasExactlyTheTwelvePlannedTables()
    {
        using var db = CreateContext();
        string[] expected =
        [
            "DispositionRequests", "Equipment", "EquipmentEvents", "EquipmentMessages",
            "EquipmentQualifications", "LotEvents", "Lots", "Products", "RecipeVersions",
            "Recipes", "RouteSteps", "Routes"
        ];

        var actual = GetTables(db).Select(t => t.GetTableName()!);

        Assert.Equal(expected.Order(), actual.Order());
    }

    [Fact]
    public void Model_EveryDecimalColumn_IsDecimal18_4()
    {
        using var db = CreateContext();
        string[] expected =
        [
            "LotEvents.LclAtTime", "LotEvents.LslAtTime", "LotEvents.Measurement",
            "LotEvents.UclAtTime", "LotEvents.UslAtTime", "RecipeVersions.Lcl",
            "RecipeVersions.Lsl", "RecipeVersions.Target", "RecipeVersions.Ucl",
            "RecipeVersions.Usl"
        ];

        var decimals = GetAllColumns(db).Where(p => GetPlainType(p) == typeof(decimal)).ToList();

        Assert.Equal(expected.Order(), decimals.Select(GetFullName).Order());
        Assert.All(decimals, p => Assert.Equal("decimal(18,4)", p.GetColumnType()));
    }

    // CLAUDE.md: measurements and limits are decimal, never double.
    [Fact]
    public void Model_NoColumn_IsDoubleOrFloat()
    {
        using var db = CreateContext();

        var floating = GetEveryColumn(db)
            .Where(p => GetPlainType(p) == typeof(double) || GetPlainType(p) == typeof(float))
            .Select(GetFullName);

        Assert.Empty(floating);
    }

    [Fact]
    public void Model_EveryEnumColumn_IsTextWithMaxLength30()
    {
        using var db = CreateContext();
        string[] expected =
        [
            "DispositionRequests.RequestedAction", "DispositionRequests.Source",
            "DispositionRequests.Status", "EquipmentEvents.Type", "EquipmentMessages.Direction",
            "LotEvents.Result", "LotEvents.Source", "LotEvents.Type", "Lots.HoldKind", "Lots.Status",
            "vw_WipByStep.Status"
        ];

        var enums = GetEveryColumn(db).Where(p => GetPlainType(p).IsEnum).ToList();

        Assert.Equal(expected.Order(), enums.Select(GetFullName).Order());
        Assert.All(enums, p => Assert.Equal("nvarchar(30)", p.GetColumnType()));
    }

    // The filtered index in R10/R11 compares with the text 'Pending', so the stored value must be
    // the enum member's name.
    [Fact]
    public void Model_EveryEnumValue_IsStoredAsItsName()
    {
        using var db = CreateContext();
        var enums = GetEveryColumn(db).Where(p => GetPlainType(p).IsEnum);

        Assert.All(enums, property =>
        {
            var converter = property.GetTypeMapping().Converter;
            Assert.NotNull(converter);

            foreach (var value in Enum.GetValues(GetPlainType(property)))
            {
                Assert.Equal(value.ToString(), converter.ConvertToProvider(value));
            }
        });
    }

    [Theory]
    [InlineData(typeof(LotStatus), "Waiting,InProcess,OnHold,Completed,Scrapped")]
    [InlineData(typeof(HoldKind), "None,Fail,Containment,Manual,EquipmentAlarm")]
    [InlineData(typeof(LotEventType), "Created,TrackIn,TrackOut,Hold,Release,Rework,Scrap,Completed,DispositionRequested,DispositionRejected")]
    [InlineData(typeof(MeasurementResult), "Pass,Warning,Fail")]
    [InlineData(typeof(EventSource), "Web,Mcp,System,Equipment")]
    [InlineData(typeof(DispositionAction), "Release,Rework,Scrap")]
    [InlineData(typeof(RequestStatus), "Pending,Approved,Rejected")]
    [InlineData(typeof(MessageDirection), "HostToEquipment,EquipmentToHost")]
    [InlineData(typeof(EquipmentEventType), "Blocked,Cleared,Alarm")]
    public void Enum_HasExactlyThePlannedMembers(Type enumType, string expectedMembers)
    {
        Assert.Equal(expectedMembers.Split(','), Enum.GetNames(enumType));
    }

    [Theory]
    // Codes 20, lot number 10.
    [InlineData("Products", "Code", 20)]
    [InlineData("Equipment", "Code", 20)]
    [InlineData("Lots", "LotNumber", 10)]
    // Names and units 100.
    [InlineData("Products", "Name", 100)]
    [InlineData("Routes", "Name", 100)]
    [InlineData("RouteSteps", "Name", 100)]
    [InlineData("RouteSteps", "ShortName", 100)]
    [InlineData("Recipes", "Name", 100)]
    [InlineData("RecipeVersions", "MeasurementName", 100)]
    [InlineData("RecipeVersions", "Unit", 100)]
    [InlineData("Equipment", "Name", 100)]
    [InlineData("EquipmentMessages", "Name", 100)]
    [InlineData("LotEvents", "RecipeName", 100)]
    // User names 50.
    [InlineData("RecipeVersions", "CreatedBy", 50)]
    [InlineData("EquipmentEvents", "UserName", 50)]
    [InlineData("LotEvents", "UserName", 50)]
    [InlineData("DispositionRequests", "RequestedBy", 50)]
    [InlineData("DispositionRequests", "DecidedBy", 50)]
    // Comments and reasons 500.
    [InlineData("Lots", "HoldReason", 500)]
    [InlineData("EquipmentEvents", "Comment", 500)]
    [InlineData("LotEvents", "Comment", 500)]
    [InlineData("DispositionRequests", "Reason", 500)]
    // Parameters and message bodies 2000.
    [InlineData("RecipeVersions", "Parameters", 2000)]
    [InlineData("EquipmentMessages", "Body", 2000)]
    public void Model_StringColumn_HasThePlannedLength(string table, string column, int expectedLength)
    {
        using var db = CreateContext();

        var property = GetColumn(db, table, column);

        Assert.Equal($"nvarchar({expectedLength})", property.GetColumnType());
    }

    // Catches a string column that is missing from the list above.
    [Fact]
    public void Model_NoTextColumn_IsUnlimited()
    {
        using var db = CreateContext();

        var unlimited = GetEveryColumn(db)
            .Where(p => p.GetColumnType() == "nvarchar(max)")
            .Select(GetFullName);

        Assert.Empty(unlimited);
    }

    [Fact]
    public void Model_OnlyThePlannedColumns_AreNullable()
    {
        using var db = CreateContext();
        string[] expected =
        [
            "DispositionRequests.DecidedAt", "DispositionRequests.DecidedBy",
            "EquipmentMessages.LotId",
            "LotEvents.Comment", "LotEvents.EquipmentId", "LotEvents.LclAtTime",
            "LotEvents.LslAtTime", "LotEvents.Measurement", "LotEvents.RecipeName",
            "LotEvents.RecipeVersion", "LotEvents.RecipeVersionId", "LotEvents.Result",
            "LotEvents.RouteStepId", "LotEvents.UclAtTime", "LotEvents.UslAtTime",
            "Lots.CurrentEquipmentId", "Lots.CurrentRecipeVersionId", "Lots.CurrentStepId",
            "Lots.HoldReason"
        ];

        var actual = GetAllColumns(db).Where(p => p.IsNullable).Select(GetFullName);

        Assert.Equal(expected.Order(), actual.Order());
    }

    [Theory]
    [InlineData("LotEvents", "bigint")]
    [InlineData("EquipmentMessages", "bigint")]
    [InlineData("Lots", "int")]
    public void Model_Id_HasThePlannedSize(string table, string expectedType)
    {
        using var db = CreateContext();

        Assert.Equal(expectedType, GetColumn(db, table, "Id").GetColumnType());
    }

    // Section 4: no cascade deletes anywhere. This also protects the R8 history tables.
    [Fact]
    public void R8_EveryForeignKey_RestrictsDeletes()
    {
        using var db = CreateContext();

        var foreignKeys = GetModel(db).GetEntityTypes().SelectMany(t => t.GetForeignKeys()).ToList();

        Assert.NotEmpty(foreignKeys);
        Assert.All(foreignKeys, key => Assert.Equal(DeleteBehavior.Restrict, key.DeleteBehavior));
    }

    [Theory]
    [InlineData("Routes", "ProductId", "Products")]
    [InlineData("RouteSteps", "RouteId", "Routes")]
    [InlineData("Recipes", "RouteStepId", "RouteSteps")]
    [InlineData("RecipeVersions", "RecipeId", "Recipes")]
    [InlineData("EquipmentQualifications", "EquipmentId", "Equipment")]
    [InlineData("EquipmentQualifications", "RouteStepId", "RouteSteps")]
    [InlineData("EquipmentEvents", "EquipmentId", "Equipment")]
    [InlineData("EquipmentMessages", "EquipmentId", "Equipment")]
    [InlineData("EquipmentMessages", "LotId", "Lots")]
    [InlineData("Lots", "ProductId", "Products")]
    [InlineData("Lots", "CurrentStepId", "RouteSteps")]
    [InlineData("Lots", "CurrentEquipmentId", "Equipment")]
    [InlineData("Lots", "CurrentRecipeVersionId", "RecipeVersions")]
    [InlineData("LotEvents", "LotId", "Lots")]
    [InlineData("LotEvents", "RouteStepId", "RouteSteps")]
    [InlineData("LotEvents", "EquipmentId", "Equipment")]
    [InlineData("LotEvents", "RecipeVersionId", "RecipeVersions")]
    [InlineData("DispositionRequests", "LotId", "Lots")]
    public void Model_IdColumn_HasAForeignKey(string table, string column, string expectedTarget)
    {
        using var db = CreateContext();

        var foreignKey = Assert.Single(GetColumn(db, table, column).GetContainingForeignKeys());

        Assert.Equal(expectedTarget, foreignKey.PrincipalEntityType.GetTableName());
    }

    [Theory]
    [InlineData("Products", "Code")]
    [InlineData("Routes", "ProductId")]
    [InlineData("RouteSteps", "RouteId,Sequence")]
    [InlineData("Recipes", "RouteStepId")]
    [InlineData("RecipeVersions", "RecipeId,Version")]
    [InlineData("Equipment", "Code")]
    [InlineData("Lots", "LotNumber")]
    public void Model_UniqueIndex_CoversEveryRow(string table, string columns)
    {
        using var db = CreateContext();

        var index = GetIndex(db, table, columns);

        Assert.True(index.IsUnique);
        Assert.Null(index.GetFilter());
    }

    // R15: at most one active version per recipe.
    [Fact]
    public void R15_RecipeVersions_AllowOneActiveVersionPerRecipe()
    {
        using var db = CreateContext();

        var index = GetIndex(db, "RecipeVersions", "RecipeId");

        Assert.True(index.IsUnique);
        Assert.Equal("[IsActive] = 1", index.GetFilter());
    }

    // R15: the limits must satisfy the check constraint.
    [Fact]
    public void R15_RecipeVersions_HaveALimitOrderCheckConstraint()
    {
        using var db = CreateContext();

        var constraint = Assert.Single(GetTable(db, "RecipeVersions").GetCheckConstraints());

        var sql = constraint.Sql.Replace("[", "").Replace("]", "");
        Assert.Equal("Lsl <= Lcl AND Lcl <= Target AND Target <= Ucl AND Ucl <= Usl", sql);
    }

    // R10, R11: one Pending request per lot, so an approval always has one clear target.
    [Fact]
    public void R10_R11_DispositionRequests_AllowOnePendingRequestPerLot()
    {
        using var db = CreateContext();

        var index = GetIndex(db, "DispositionRequests", "LotId");

        Assert.True(index.IsUnique);
        Assert.Equal("[Status] = N'Pending'", index.GetFilter());
    }

    // R16: machine + step is the key, so a pair can exist only once.
    [Fact]
    public void R16_EquipmentQualifications_KeyIsMachineAndStep()
    {
        using var db = CreateContext();

        var key = GetTable(db, "EquipmentQualifications").FindPrimaryKey();

        Assert.NotNull(key);
        Assert.Equal(["EquipmentId", "RouteStepId"], key.Properties.Select(p => p.Name));
    }

    // R7: two people cannot overwrite each other's change to a lot.
    [Fact]
    public void R7_Lots_RowVersionIsTheConcurrencyToken()
    {
        using var db = CreateContext();

        var rowVersion = GetColumn(db, "Lots", "RowVersion");

        Assert.Equal("rowversion", rowVersion.GetColumnType());
        Assert.True(rowVersion.IsConcurrencyToken);
        Assert.Equal(ValueGenerated.OnAddOrUpdate, rowVersion.ValueGenerated);
    }

    // The tests above check the model; this one checks that the migrations create that same model.
    // Q22: the second index of section 8 has its own migration, so it can be measured before and after.
    [Fact]
    public void Migrations_MatchTheModel()
    {
        using var db = CreateContext();

        var names = db.Database.GetMigrations().Select(name => name[(name.IndexOf('_') + 1)..]);

        Assert.Equal(["InitialCreate", "AddReportingViews", "AddLotEventsEquipmentIndex"], names);
        Assert.False(db.Database.HasPendingModelChanges());
    }

    // Section 8: four views, read only. Without a key EF Core cannot track or save a row, and
    // without a table name it never creates a table for them.
    [Fact]
    public void Views_AreKeylessAndHaveNoTable()
    {
        using var db = CreateContext();

        var views = GetModel(db).GetEntityTypes().Where(t => t.GetViewName() is not null).ToList();

        Assert.Equal(["vw_CycleTime", "vw_SpcByTool", "vw_WipByStep", "vw_YieldByTool"], views.Select(v => v.GetViewName()).Order());
        Assert.All(views, view =>
        {
            Assert.Null(view.FindPrimaryKey());
            Assert.Null(view.GetTableName());
        });
    }

    // The statistics are wider than the table columns, so they keep the precision of the C# formulas.
    [Fact]
    public void Views_DecimalColumns_HaveTheTypesThatTheViewsCastTo()
    {
        using var db = CreateContext();
        string[] expected =
        [
            "vw_CycleTime.Minutes decimal(18,4)",
            "vw_SpcByTool.Cpk decimal(38,6)", "vw_SpcByTool.Lsl decimal(18,4)",
            "vw_SpcByTool.Mean decimal(38,10)", "vw_SpcByTool.StandardDeviation decimal(38,10)",
            "vw_SpcByTool.Usl decimal(18,4)", "vw_YieldByTool.YieldPercent decimal(18,4)"
        ];

        var decimals = GetEveryColumn(db)
            .Where(p => p.DeclaringType.GetTableName() is null && GetPlainType(p) == typeof(decimal))
            .Select(p => $"{GetFullName(p)} {p.GetColumnType()}");

        Assert.Equal(expected, decimals.Order());
    }

    [Theory]
    [InlineData("LotEvents", "LotId,Timestamp", "")]
    [InlineData("LotEvents", "EquipmentId,Type,Timestamp", "Measurement,Result")]
    [InlineData("EquipmentMessages", "EquipmentId,Timestamp", "")]
    public void Indexes_FromSection8_ExistWithTheirIncludedColumns(string table, string columns, string included)
    {
        using var db = CreateContext();

        var index = GetIndex(db, table, columns);

        Assert.False(index.IsUnique);
        Assert.Equal(included, string.Join(",", index.GetIncludeProperties() ?? []));
    }

    // The server name does not exist, so a test that tried to connect would fail.
    private static MesDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<MesDbContext>()
            .UseSqlServer("Server=no-such-server;Database=none")
            .Options;
        return new MesDbContext(options);
    }

    // The design-time model is the one migrations use. The normal model leaves out details such as
    // check constraints.
    private static IModel GetModel(MesDbContext db)
    {
        return db.GetService<IDesignTimeModel>().Model;
    }

    private static IEntityType GetTable(MesDbContext db, string table)
    {
        return GetModel(db).GetEntityTypes().Single(t => t.GetTableName() == table);
    }

    private static IProperty GetColumn(MesDbContext db, string table, string column)
    {
        return GetTable(db, table).GetProperties().Single(p => p.GetColumnName() == column);
    }

    // The tables of section 4. A keyless view entity (section 8) has no table name.
    private static List<IEntityType> GetTables(MesDbContext db)
    {
        return GetModel(db).GetEntityTypes().Where(t => t.GetTableName() is not null).ToList();
    }

    // Every column of every table of section 4.
    private static List<IProperty> GetAllColumns(MesDbContext db)
    {
        return GetTables(db).SelectMany(t => t.GetProperties()).ToList();
    }

    // The table columns and the view columns together.
    private static List<IProperty> GetEveryColumn(MesDbContext db)
    {
        return GetModel(db).GetEntityTypes().SelectMany(t => t.GetProperties()).ToList();
    }

    private static IIndex GetIndex(MesDbContext db, string table, string columns)
    {
        return GetTable(db, table).GetIndexes()
            .Single(i => string.Join(",", i.Properties.Select(p => p.GetColumnName())) == columns);
    }

    private static string GetFullName(IProperty property)
    {
        return $"{property.DeclaringType.GetTableName() ?? property.DeclaringType.GetViewName()}.{property.GetColumnName()}";
    }

    // decimal? and decimal are the same column type, so drop the "?".
    private static Type GetPlainType(IProperty property)
    {
        return Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
    }
}
