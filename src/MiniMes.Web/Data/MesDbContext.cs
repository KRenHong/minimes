using Microsoft.EntityFrameworkCore;
using MiniMes.Web.Data.Views;
using MiniMes.Web.Domain;

namespace MiniMes.Web.Data;

public class MesDbContext(DbContextOptions<MesDbContext> options) : DbContext(options)
{
    private const int CodeLength = 20;
    private const int LotNumberLength = 10;
    private const int UserNameLength = 50;
    private const int NameLength = NameText.MaxLength;
    private const int CommentLength = ReasonText.MaxLength;
    private const int JsonLength = 2000;

    public DbSet<Product> Products => Set<Product>();

    // "Domain." is needed for two types: ASP.NET Core has its own Route class, and the web
    // project will have an Equipment namespace (the simulated machine).
    public DbSet<Domain.Route> Routes => Set<Domain.Route>();
    public DbSet<RouteStep> RouteSteps => Set<RouteStep>();
    public DbSet<Recipe> Recipes => Set<Recipe>();
    public DbSet<RecipeVersion> RecipeVersions => Set<RecipeVersion>();
    public DbSet<Domain.Equipment> Equipment => Set<Domain.Equipment>();
    public DbSet<EquipmentQualification> EquipmentQualifications => Set<EquipmentQualification>();
    public DbSet<EquipmentEvent> EquipmentEvents => Set<EquipmentEvent>();
    public DbSet<EquipmentMessage> EquipmentMessages => Set<EquipmentMessage>();
    public DbSet<Lot> Lots => Set<Lot>();
    public DbSet<LotEvent> LotEvents => Set<LotEvent>();
    public DbSet<DispositionRequest> DispositionRequests => Set<DispositionRequest>();

    // The four SQL views of PLAN.md section 8. Read only: a view row has no key, so EF Core cannot
    // track or save it.
    public DbSet<WipByStepRow> WipByStep => Set<WipByStepRow>();
    public DbSet<YieldByToolRow> YieldByTool => Set<YieldByToolRow>();
    public DbSet<CycleTimeRow> CycleTimes => Set<CycleTimeRow>();
    public DbSet<SpcByToolRow> SpcByTool => Set<SpcByToolRow>();

    // Rules for every property of a type, so no single column can be forgotten.
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<decimal>().HavePrecision(18, 4);

        // Stored as text so a row can be read in SQL without knowing the enum's numbers.
        configurationBuilder.Properties<Enum>().HaveConversion<string>().HaveMaxLength(30);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Product>(product =>
        {
            product.Property(p => p.Code).HasMaxLength(CodeLength);
            product.Property(p => p.Name).HasMaxLength(NameLength);
            product.HasIndex(p => p.Code).IsUnique();
        });

        modelBuilder.Entity<Domain.Route>(route =>
        {
            route.Property(r => r.Name).HasMaxLength(NameLength);

            // One-to-one: EF Core also makes the ProductId index unique.
            route.HasOne(r => r.Product).WithOne(p => p.Route).HasForeignKey<Domain.Route>(r => r.ProductId);
        });

        modelBuilder.Entity<RouteStep>(step =>
        {
            step.Property(s => s.Name).HasMaxLength(NameLength);
            step.Property(s => s.ShortName).HasMaxLength(NameLength);
            step.HasIndex(s => new { s.RouteId, s.Sequence }).IsUnique();
        });

        modelBuilder.Entity<Recipe>(recipe =>
        {
            recipe.Property(r => r.Name).HasMaxLength(NameLength);
            recipe.HasOne(r => r.RouteStep).WithOne(s => s.Recipe).HasForeignKey<Recipe>(r => r.RouteStepId);
        });

        modelBuilder.Entity<RecipeVersion>(version =>
        {
            version.Property(v => v.Parameters).HasMaxLength(JsonLength);
            version.Property(v => v.MeasurementName).HasMaxLength(NameLength);
            version.Property(v => v.Unit).HasMaxLength(NameLength);
            version.Property(v => v.CreatedBy).HasMaxLength(UserNameLength);
            version.HasIndex(v => new { v.RecipeId, v.Version }).IsUnique();

            // R15: at most one active version per recipe. The filter makes the index ignore
            // inactive versions, so a recipe can have as many of those as it needs.
            version.HasIndex(v => v.RecipeId)
                .IsUnique()
                .HasFilter("[IsActive] = 1")
                .HasDatabaseName("IX_RecipeVersions_OneActivePerRecipe");

            // R15: the limits must be in order.
            version.ToTable(table => table.HasCheckConstraint(
                "CK_RecipeVersions_LimitOrder",
                "[Lsl] <= [Lcl] AND [Lcl] <= [Target] AND [Target] <= [Ucl] AND [Ucl] <= [Usl]"));
        });

        modelBuilder.Entity<Domain.Equipment>(equipment =>
        {
            equipment.Property(e => e.Code).HasMaxLength(CodeLength);
            equipment.Property(e => e.Name).HasMaxLength(NameLength);
            equipment.HasIndex(e => e.Code).IsUnique();
        });

        // R16: the pair is the key, so a machine cannot be qualified twice for the same step.
        modelBuilder.Entity<EquipmentQualification>()
            .HasKey(q => new { q.EquipmentId, q.RouteStepId });

        modelBuilder.Entity<EquipmentEvent>(equipmentEvent =>
        {
            equipmentEvent.Property(e => e.UserName).HasMaxLength(UserNameLength);
            equipmentEvent.Property(e => e.Comment).HasMaxLength(CommentLength);
        });

        modelBuilder.Entity<EquipmentMessage>(message =>
        {
            message.Property(m => m.Name).HasMaxLength(NameLength);
            message.Property(m => m.Body).HasMaxLength(JsonLength);

            // The message log of one machine, newest first (Equipment page, Task 06).
            message.HasIndex(m => new { m.EquipmentId, m.Timestamp });
        });

        modelBuilder.Entity<Lot>(lot =>
        {
            lot.Property(l => l.LotNumber).HasMaxLength(LotNumberLength);
            lot.Property(l => l.HoldReason).HasMaxLength(CommentLength);
            lot.HasIndex(l => l.LotNumber).IsUnique();

            // R7: a save fails if someone else changed the lot since it was loaded.
            lot.Property(l => l.RowVersion).IsRowVersion();
        });

        modelBuilder.Entity<LotEvent>(lotEvent =>
        {
            lotEvent.Property(e => e.UserName).HasMaxLength(UserNameLength);
            lotEvent.Property(e => e.RecipeName).HasMaxLength(NameLength);
            lotEvent.Property(e => e.Comment).HasMaxLength(CommentLength);

            // LotEvent has no navigation property for this foreign key (see LotEvent.cs), so
            // EF Core cannot find the relationship by itself.
            lotEvent.HasOne<RecipeVersion>().WithMany().HasForeignKey(e => e.RecipeVersionId);

            // The history of one lot in time order (History page, vw_CycleTime).
            lotEvent.HasIndex(e => new { e.LotId, e.Timestamp });

            // The track-outs of one machine (vw_SpcByTool, vw_YieldByTool, the control chart).
            // INCLUDE stores the two columns in the index too, so reading them needs no extra trip
            // to the table. See docs/query-plan.md.
            lotEvent.HasIndex(e => new { e.EquipmentId, e.Type, e.Timestamp })
                .IncludeProperties(e => new { e.Measurement, e.Result });
        });

        modelBuilder.Entity<DispositionRequest>(request =>
        {
            request.Property(r => r.Reason).HasMaxLength(CommentLength);
            request.Property(r => r.RequestedBy).HasMaxLength(UserNameLength);
            request.Property(r => r.DecidedBy).HasMaxLength(UserNameLength);

            // R10, R11: a lot can have many requests over time, but only one waiting for an answer.
            request.HasIndex(r => r.LotId)
                .IsUnique()
                .HasFilter("[Status] = N'Pending'")
                .HasDatabaseName("IX_DispositionRequests_OnePendingPerLot");
        });

        // The views are created by hand-written SQL in the AddReportingViews migration. ToView
        // tells EF Core to read from them and never to create a table for them.
        modelBuilder.Entity<WipByStepRow>(view =>
        {
            view.HasNoKey().ToView("vw_WipByStep");
            view.Property(v => v.StepName).HasMaxLength(NameLength);
        });

        modelBuilder.Entity<YieldByToolRow>(view =>
        {
            view.HasNoKey().ToView("vw_YieldByTool");
            view.Property(v => v.MachineCode).HasMaxLength(CodeLength);
            view.Property(v => v.StepName).HasMaxLength(NameLength);
        });

        modelBuilder.Entity<CycleTimeRow>(view =>
        {
            view.HasNoKey().ToView("vw_CycleTime");
            view.Property(v => v.LotNumber).HasMaxLength(LotNumberLength);
            view.Property(v => v.StepName).HasMaxLength(NameLength);
            view.Property(v => v.MachineCode).HasMaxLength(CodeLength);
        });

        modelBuilder.Entity<SpcByToolRow>(view =>
        {
            view.HasNoKey().ToView("vw_SpcByTool");
            view.Property(v => v.MachineCode).HasMaxLength(CodeLength);
            view.Property(v => v.RecipeName).HasMaxLength(NameLength);

            // The view casts its statistics to these types. Six decimals and more keep the numbers
            // as exact as the C# formulas in SpcStatistics (see vw_SpcByTool).
            view.Property(v => v.Mean).HasPrecision(38, 10);
            view.Property(v => v.StandardDeviation).HasPrecision(38, 10);
            view.Property(v => v.Cpk).HasPrecision(38, 6);
        });

        // R8: deleting a machine or a lot must never delete history with it. This loop stays
        // last so it sees every relationship.
        foreach (var foreignKey in modelBuilder.Model.GetEntityTypes().SelectMany(type => type.GetForeignKeys()))
        {
            foreignKey.DeleteBehavior = DeleteBehavior.Restrict;
        }
    }
}
