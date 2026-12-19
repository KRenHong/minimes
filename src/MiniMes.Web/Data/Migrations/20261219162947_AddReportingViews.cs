using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MiniMes.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddReportingViews : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_LotEvents_LotId",
                table: "LotEvents");

            migrationBuilder.DropIndex(
                name: "IX_EquipmentMessages_EquipmentId",
                table: "EquipmentMessages");

            migrationBuilder.CreateIndex(
                name: "IX_LotEvents_LotId_Timestamp",
                table: "LotEvents",
                columns: new[] { "LotId", "Timestamp" });

            migrationBuilder.CreateIndex(
                name: "IX_EquipmentMessages_EquipmentId_Timestamp",
                table: "EquipmentMessages",
                columns: new[] { "EquipmentId", "Timestamp" });

            // Written by hand: EF Core does not generate views. Each view is its own Sql() call,
            // because CREATE VIEW must be the only statement in its batch. CREATE OR ALTER makes
            // the statement safe to run again. Enums are stored as text, hence N'TrackOut'.

            // Lots on the line, per step and status. Completed and scrapped lots have no current
            // step, so they are not counted.
            migrationBuilder.Sql("""
                CREATE OR ALTER VIEW dbo.vw_WipByStep AS
                SELECT s.Sequence AS StepSequence, s.ShortName AS StepName, l.Status, COUNT(*) AS LotCount
                FROM dbo.Lots l
                JOIN dbo.RouteSteps s ON s.Id = l.CurrentStepId
                GROUP BY s.Sequence, s.ShortName, l.Status
                """);

            // Pairs: every machine and step that is qualified or has a track-out. A qualified
            // machine without runs gets a row with zeros; a machine that ran a step and was
            // unqualified later keeps its row. SUM(CASE ...) instead of COUNT(column) avoids the
            // "Null value is eliminated" warning for pairs without runs.
            migrationBuilder.Sql("""
                CREATE OR ALTER VIEW dbo.vw_YieldByTool AS
                WITH Pairs AS (
                    SELECT EquipmentId, RouteStepId FROM dbo.EquipmentQualifications
                    UNION
                    SELECT EquipmentId, RouteStepId FROM dbo.LotEvents WHERE Type = N'TrackOut'
                )
                SELECT e.Code AS MachineCode, s.Sequence AS StepSequence, s.ShortName AS StepName,
                    SUM(CASE WHEN t.Id IS NULL THEN 0 ELSE 1 END) AS Runs,
                    SUM(CASE WHEN t.Result = N'Pass' THEN 1 ELSE 0 END) AS Pass,
                    SUM(CASE WHEN t.Result = N'Warning' THEN 1 ELSE 0 END) AS Warning,
                    SUM(CASE WHEN t.Result = N'Fail' THEN 1 ELSE 0 END) AS Fail,
                    CAST(100.0 * SUM(CASE WHEN t.Result IN (N'Pass', N'Warning') THEN 1 ELSE 0 END)
                        / NULLIF(SUM(CASE WHEN t.Id IS NULL THEN 0 ELSE 1 END), 0) AS decimal(18,4)) AS YieldPercent
                FROM Pairs p
                JOIN dbo.Equipment e ON e.Id = p.EquipmentId
                JOIN dbo.RouteSteps s ON s.Id = p.RouteStepId
                LEFT JOIN dbo.LotEvents t
                    ON t.Type = N'TrackOut' AND t.EquipmentId = p.EquipmentId AND t.RouteStepId = p.RouteStepId
                GROUP BY e.Code, s.Sequence, s.ShortName
                """);

            // LEAD reads the next TrackIn or TrackOut of the same lot. A TrackIn pairs only with a
            // TrackOut that comes straight after it, at the same step on the same machine. A lot
            // that was held while running has a TrackIn followed by its next TrackIn, so that
            // first run gets no row, and a reworked step gets one row per run.
            // Minutes: DATEDIFF counts the unit boundaries crossed, not the time passed, so
            // DATEDIFF(SECOND, 11:00:00.750, 11:10:01.250) is 601 although 600.5 seconds passed.
            // The app saves DateTime.UtcNow with fractions of a second, so the view counts in
            // microseconds. DATEDIFF_BIG returns a bigint, which cannot overflow here.
            migrationBuilder.Sql("""
                CREATE OR ALTER VIEW dbo.vw_CycleTime AS
                WITH Ordered AS (
                    SELECT LotId, Id, Type, Timestamp, RouteStepId, EquipmentId,
                        LEAD(Type) OVER (PARTITION BY LotId ORDER BY Timestamp, Id) AS NextType,
                        LEAD(Timestamp) OVER (PARTITION BY LotId ORDER BY Timestamp, Id) AS NextTimestamp,
                        LEAD(RouteStepId) OVER (PARTITION BY LotId ORDER BY Timestamp, Id) AS NextRouteStepId,
                        LEAD(EquipmentId) OVER (PARTITION BY LotId ORDER BY Timestamp, Id) AS NextEquipmentId
                    FROM dbo.LotEvents
                    WHERE Type IN (N'TrackIn', N'TrackOut')
                )
                SELECT l.LotNumber, s.Sequence AS StepSequence, s.ShortName AS StepName, m.Code AS MachineCode,
                    o.Id AS TrackInEventId, o.Timestamp AS TrackInAt, o.NextTimestamp AS TrackOutAt,
                    CAST(DATEDIFF_BIG(MICROSECOND, o.Timestamp, o.NextTimestamp) / 60000000.0 AS decimal(18,4)) AS Minutes
                FROM Ordered o
                JOIN dbo.Lots l ON l.Id = o.LotId
                JOIN dbo.RouteSteps s ON s.Id = o.RouteStepId
                JOIN dbo.Equipment m ON m.Id = o.EquipmentId
                WHERE o.Type = N'TrackIn' AND o.NextType = N'TrackOut'
                    AND o.NextRouteStepId = o.RouteStepId AND o.NextEquipmentId = o.EquipmentId
                """);

            // One row per machine, step and recipe version (Q23), with the limits copied to the
            // events. All runs of one version have the same limits (R15), so grouping by them
            // does not split a group further.
            // AVG of a decimal(18,4) keeps only 6 decimals and cuts the rest off, so the
            // measurement is widened to 10 decimals first. STDEV always returns float; it is cast
            // to decimal so the C# code never sees a double. Cpk is null under 2 runs (STDEV is
            // null then) and when the standard deviation is 0, exactly as SpcStatistics.Cpk.
            migrationBuilder.Sql("""
                CREATE OR ALTER VIEW dbo.vw_SpcByTool AS
                WITH Groups AS (
                    SELECT m.Code AS MachineCode, s.Sequence AS StepSequence, e.RecipeName, e.RecipeVersion,
                        e.LslAtTime AS Lsl, e.UslAtTime AS Usl,
                        COUNT(*) AS Runs,
                        AVG(CAST(e.Measurement AS decimal(28,10))) AS Mean,
                        STDEV(e.Measurement) AS StdevAsFloat
                    FROM dbo.LotEvents e
                    JOIN dbo.Equipment m ON m.Id = e.EquipmentId
                    JOIN dbo.RouteSteps s ON s.Id = e.RouteStepId
                    WHERE e.Type = N'TrackOut'
                    GROUP BY m.Code, s.Sequence, e.RecipeName, e.RecipeVersion, e.LslAtTime, e.UslAtTime
                ),
                WithDeviation AS (
                    SELECT MachineCode, StepSequence, RecipeName, RecipeVersion, Lsl, Usl, Runs, Mean, StdevAsFloat,
                        CAST(StdevAsFloat AS decimal(38,10)) AS StandardDeviation
                    FROM Groups
                )
                SELECT MachineCode, StepSequence, RecipeName, RecipeVersion, Runs, Mean, StandardDeviation, Lsl, Usl,
                    CASE WHEN StandardDeviation > 0
                        THEN CAST(IIF(Usl - Mean < Mean - Lsl, Usl - Mean, Mean - Lsl) / (3 * StdevAsFloat) AS decimal(38,6))
                    END AS Cpk
                FROM WithDeviation
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP VIEW IF EXISTS dbo.vw_SpcByTool");
            migrationBuilder.Sql("DROP VIEW IF EXISTS dbo.vw_CycleTime");
            migrationBuilder.Sql("DROP VIEW IF EXISTS dbo.vw_YieldByTool");
            migrationBuilder.Sql("DROP VIEW IF EXISTS dbo.vw_WipByStep");

            migrationBuilder.DropIndex(
                name: "IX_LotEvents_LotId_Timestamp",
                table: "LotEvents");

            migrationBuilder.DropIndex(
                name: "IX_EquipmentMessages_EquipmentId_Timestamp",
                table: "EquipmentMessages");

            migrationBuilder.CreateIndex(
                name: "IX_LotEvents_LotId",
                table: "LotEvents",
                column: "LotId");

            migrationBuilder.CreateIndex(
                name: "IX_EquipmentMessages_EquipmentId",
                table: "EquipmentMessages",
                column: "EquipmentId");
        }
    }
}
