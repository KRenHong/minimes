# Query plan: `vw_SpcByTool` before and after the second index

PLAN.md section 8 asks for one query on `vw_SpcByTool` with `SET STATISTICS IO ON`, before and after
the index `LotEvents (EquipmentId, Type, Timestamp) INCLUDE (Measurement, Result)`.

That index has its own migration, `AddLotEventsEquipmentIndex` (decision Q22), so "before" is the
database after `AddReportingViews`, and "after" is the same database one migration later.

The seed has only about 60 events. With so few rows every plan reads a handful of pages, so the
measurement uses a throwaway database, `MiniMes_QueryPlan`, filled with 4,800 synthetic events. The
synthetic rows are never put into `MiniMes` or the seed.

Measured on 2026-12-20 on LocalDB (SQL Server 2019 Express, 15.0.4153), with nothing else running.

## Result

| | Plan for `LotEvents` | LotEvents | Equipment | RouteSteps | **Total logical reads** |
|---|---|---|---|---|---|
| Before (`IX_LotEvents_EquipmentId` only) | Clustered index scan of all 4,800 events, filter `Type = 'TrackOut'`, then a seek into `Equipment` for each of the 2,000 track-outs to test the code | 95 | 4,000 | 2 | **4,097** |
| After (`IX_LotEvents_EquipmentId_Type_Timestamp`) | Seek `Equipment` by code (1 row), seek the new index on `EquipmentId = SPT-02 AND Type = 'TrackOut'` (200 rows), key lookup per row | 805 | 2 | 2 | **809** |

The query returned the same row both times:

```
MachineCode StepSequence RecipeName RecipeVersion Runs Mean           StandardDeviation Lsl      Usl       Cpk
SPT-02      20           QP-20      1             200  1002.9650000000 5.7225442386     985.0000 1015.0000 0.701029
```

**Explanation.** Before the index, SQL Server read all 4,800 events and looked up the machine of each
of the 2,000 track-outs, which cost 4,097 reads. With the index it finds SPT-02 first and seeks
straight to its 200 `TrackOut` rows, which costs 809 reads, about five times fewer, and that cost
grows with the runs of one machine instead of with the whole history.

## Why the numbers look like this

- **Why the old `IX_LotEvents_EquipmentId` was not used.** It holds only `EquipmentId` (plus the
  clustered key `Id`). To use it, SQL Server would still need a key lookup for every one of SPT-02's
  400 events, just to test `Type = 'TrackOut'` and to read the measurement, step, recipe and limit
  columns. The optimizer estimated that scanning the whole table once (95 pages) is cheaper, so it
  scanned.
- **Why `Equipment` cost 4,000 reads before.** The plan started from `LotEvents` and checked the
  machine code of each of the 2,000 track-outs with one seek into `Equipment`: 2,000 seeks into a
  table of 6 rows, 4,000 reads in total. That is 2 reads per seek, although `PK_Equipment` is only one
  page level deep (table below); the second read was not measured, so it is not explained here.
- **Why about 200 lookups cost about 800 reads after.** The new index gives the 200 row ids, then
  each row is fetched from the clustered index `PK_LotEvents` with a key lookup, because the view
  also needs the step, recipe and copied limit columns that the index from PLAN.md does not include.
  `PK_LotEvents` is 2 levels deep (root page, then leaf page), and the nested loop runs
  `WITH UNORDERED PREFETCH`: a read-ahead touches the 2 pages first, and the lookup then reads them
  again, so each row counts about 4 logical reads (200 x 4 = 800, plus the seek itself). The same
  query with prefetch switched off (`OPTION (QUERYTRACEON 8744)`: an undocumented trace flag that needs sysadmin rights, for diagnosis
  only and never in app code; used only on this throwaway database)
  read 405 pages of `LotEvents`, which shows the 2 x 2 split.
- **Why `LotEvents` reads went up (95 to 805).** The scan read each page once; the lookups read the
  same few pages many times. Including the recipe and limit columns in the index would remove the
  lookups, at the cost of a wider index.

## Raw output

Before (after `AddReportingViews`):

```
LotEventsIndex
--------------
IX_LotEvents_EquipmentId
IX_LotEvents_LotId_Timestamp
IX_LotEvents_RecipeVersionId
IX_LotEvents_RouteStepId
PK_LotEvents

Table 'Worktable'. Scan count 0, logical reads 0, ...
Table 'Workfile'. Scan count 0, logical reads 0, ...
Table 'Equipment'. Scan count 0, logical reads 4000, physical reads 1, ...
Table 'LotEvents'. Scan count 1, logical reads 95, physical reads 1, read-ahead reads 93, ...
Table 'RouteSteps'. Scan count 1, logical reads 2, physical reads 1, ...

  |--Hash Match(Inner Join, HASH:([s].[Id])=([e].[RouteStepId]) ...)
       |--Index Scan(OBJECT:([RouteSteps].[IX_RouteSteps_RouteId_Sequence] AS [s]))
       |--Nested Loops(Inner Join, OUTER REFERENCES:([e].[EquipmentId]))
            |--Clustered Index Scan(OBJECT:([LotEvents].[PK_LotEvents] AS [e]), WHERE:([e].[Type]=N'TrackOut'))
            |--Clustered Index Seek(OBJECT:([Equipment].[PK_Equipment] AS [m]), SEEK:([m].[Id]=[e].[EquipmentId]), WHERE:([m].[Code]=N'SPT-02'))
```

After (after `AddLotEventsEquipmentIndex`):

```
LotEventsIndex
--------------
IX_LotEvents_EquipmentId_Type_Timestamp
IX_LotEvents_LotId_Timestamp
IX_LotEvents_RecipeVersionId
IX_LotEvents_RouteStepId
PK_LotEvents

Table 'Worktable'. Scan count 0, logical reads 0, ...
Table 'Workfile'. Scan count 0, logical reads 0, ...
Table 'LotEvents'. Scan count 1, logical reads 805, physical reads 2, read-ahead reads 96, ...
Table 'Equipment'. Scan count 0, logical reads 2, physical reads 1, ...
Table 'RouteSteps'. Scan count 1, logical reads 2, physical reads 1, ...

  |--Hash Match(Inner Join, HASH:([s].[Id])=([e].[RouteStepId]) ...)
       |--Index Scan(OBJECT:([RouteSteps].[IX_RouteSteps_RouteId_Sequence] AS [s]))
       |--Nested Loops(Inner Join, OUTER REFERENCES:([e].[Id], [Expr1010]) WITH UNORDERED PREFETCH)
            |--Nested Loops(Inner Join, OUTER REFERENCES:([m].[Id]))
            |    |--Index Seek(OBJECT:([Equipment].[IX_Equipment_Code] AS [m]), SEEK:([m].[Code]=N'SPT-02'))
            |    |--Index Seek(OBJECT:([LotEvents].[IX_LotEvents_EquipmentId_Type_Timestamp] AS [e]), SEEK:([e].[EquipmentId]=[m].[Id] AND [e].[Type]=N'TrackOut'))
            |--Clustered Index Seek(OBJECT:([LotEvents].[PK_LotEvents] AS [e]), SEEK:([e].[Id]=[e].[Id]) LOOKUP)
```

(The plan lines are shortened: database names and the long `Compute Scalar` lines for the
statistics are left out. They are the same before and after.)

## How to repeat it

Run from the repo root in PowerShell, with the app stopped. Only `MiniMes_QueryPlan` is touched.

1. Create the database with the first two migrations only:

   ```powershell
   $qp = 'Server=(localdb)\MSSQLLocalDB;Database=MiniMes_QueryPlan;Trusted_Connection=True'
   dotnet ef database update AddReportingViews --project src/MiniMes.Web --connection $qp
   ```

2. Save the synthetic data script below as `$env:TEMP\qp-fill.sql`, and the measurement script as
   `$env:TEMP\qp-measure.sql`. Run both with the named-pipe preamble from `scripts/sql.ps1`
   (`sqlcmd -i` runs a file):

   ```powershell
   sqllocaldb start MSSQLLocalDB | Out-Null
   $line = sqllocaldb info MSSQLLocalDB | Where-Object { $_ -like 'Instance pipe name:*np:*' }
   $pipe = $line.Substring($line.IndexOf('np:'))
   sqlcmd -S $pipe -E -d MiniMes_QueryPlan -b -W -i $env:TEMP\qp-fill.sql
   sqlcmd -S $pipe -E -d MiniMes_QueryPlan -b -W -i $env:TEMP\qp-measure.sql   # before
   ```

   The fill script prints `LotEvents 4800` and `Spt02Events 400`.

3. Add the second index and measure again:

   ```powershell
   dotnet ef database update AddLotEventsEquipmentIndex --project src/MiniMes.Web --connection $qp
   sqlcmd -S $pipe -E -d MiniMes_QueryPlan -b -W -i $env:TEMP\qp-measure.sql   # after
   ```

   (Read the pipe again in the same PowerShell call if LocalDB stopped in between.)

4. Drop the throwaway database. `dotnet ef database drop` has no `--connection` option, so the
   connection string is given through the environment variable that `Program.cs` reads:

   ```powershell
   $env:ConnectionStrings__Mes = $qp
   dotnet ef database drop --force --project src/MiniMes.Web
   Remove-Item Env:ConnectionStrings__Mes
   ```

### Synthetic data script (`qp-fill.sql`)

```sql
-- Synthetic data for the query-plan measurement. Only for the throwaway database MiniMes_QueryPlan,
-- never for MiniMes. 400 completed lots x 12 events = 4,800 LotEvents
-- (per lot: Created, 5 x TrackIn + TrackOut, Completed).
SET NOCOUNT ON;

INSERT INTO Products (Code, Name) VALUES (N'QP-1', N'Query plan product');
DECLARE @product int = SCOPE_IDENTITY();
INSERT INTO Routes (ProductId, Name, Version) VALUES (@product, N'QP-1', 1);
DECLARE @route int = SCOPE_IDENTITY();

INSERT INTO RouteSteps (RouteId, Sequence, Name, ShortName)
SELECT @route, n * 10, CONCAT(N'Step ', n * 10), CONCAT(N'Step ', n * 10)
FROM (VALUES (1), (2), (3), (4), (5)) AS v(n);

INSERT INTO Recipes (RouteStepId, Name)
SELECT Id, CONCAT(N'QP-', Sequence) FROM RouteSteps WHERE RouteId = @route;

INSERT INTO RecipeVersions (RecipeId, Version, Parameters, MeasurementName, Unit,
    Lsl, Lcl, Target, Ucl, Usl, IsActive, CreatedAt, CreatedBy)
SELECT Id, 1, N'{}', N'Thickness', N'nm', 985, 992, 1000, 1008, 1015, 1, SYSUTCDATETIME(), N'qp'
FROM Recipes;

INSERT INTO Equipment (Code, Name, IsSimulated, NeedsCheck)
VALUES (N'SPT-01', N'Sputter 1', 0, 0), (N'SPT-02', N'Sputter 2', 1, 0), (N'SPT-03', N'Sputter 3', 0, 0),
       (N'LTH-01', N'Lithography 1', 0, 0), (N'TRM-01', N'Trimmer 1', 0, 0), (N'PRB-01', N'Prober 1', 0, 0);

-- 400 lots, one every 30 minutes.
WITH Numbers AS (
    SELECT TOP (400) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS n
    FROM sys.all_objects a CROSS JOIN sys.all_objects b
)
INSERT INTO Lots (LotNumber, ProductId, WaferCount, Status, HoldKind, ReworkCount, CreatedAt)
SELECT CONCAT(N'Q', FORMAT(n, '0000')), @product, 25, N'Completed', N'None', 0,
    DATEADD(MINUTE, 30 * n, '2026-01-01')
FROM Numbers;

-- One row per lot, step and event. Step 20 alternates between SPT-02 and SPT-03; the other steps
-- each have one machine. The measurement wanders between 990 and 1010 nm.
WITH Runs AS (
    SELECT l.Id AS LotId, l.CreatedAt, s.Id AS StepId, s.Sequence, v.Id AS VersionId, r.Name AS RecipeName,
        CASE s.Sequence WHEN 10 THEN N'SPT-01' WHEN 20 THEN IIF(l.Id % 2 = 0, N'SPT-02', N'SPT-03')
            WHEN 30 THEN N'LTH-01' WHEN 40 THEN N'TRM-01' ELSE N'PRB-01' END AS MachineCode,
        CAST(990 + (l.Id * 7 + s.Sequence) % 21 AS decimal(18,4)) AS Measurement
    FROM Lots l
    CROSS JOIN RouteSteps s
    JOIN Recipes r ON r.RouteStepId = s.Id
    JOIN RecipeVersions v ON v.RecipeId = r.Id
),
AllEvents AS (
    SELECT Id AS LotId, N'Created' AS Type, CreatedAt AS Timestamp, NULL AS StepId, NULL AS MachineCode,
        NULL AS VersionId, NULL AS RecipeName, NULL AS Measurement
    FROM Lots
    UNION ALL
    SELECT LotId, N'TrackIn', DATEADD(MINUTE, Sequence * 2 - 16, CreatedAt), StepId, MachineCode,
        VersionId, RecipeName, NULL
    FROM Runs
    UNION ALL
    SELECT LotId, N'TrackOut', DATEADD(MINUTE, Sequence * 2 - 2, CreatedAt), StepId, MachineCode,
        VersionId, RecipeName, Measurement
    FROM Runs
    UNION ALL
    SELECT Id, N'Completed', DATEADD(MINUTE, 98, CreatedAt), NULL, NULL, NULL, NULL, NULL
    FROM Lots
)
INSERT INTO LotEvents (LotId, Type, Timestamp, UserName, Source, RouteStepId, EquipmentId,
    RecipeVersionId, RecipeName, RecipeVersion, Measurement, Result, LslAtTime, LclAtTime, UclAtTime, UslAtTime)
SELECT a.LotId, a.Type, a.Timestamp, N'qp', N'Web', a.StepId, m.Id, a.VersionId, a.RecipeName,
    IIF(a.VersionId IS NULL, NULL, 1), a.Measurement,
    CASE WHEN a.Measurement IS NULL THEN NULL
         WHEN a.Measurement < 992 OR a.Measurement > 1008 THEN N'Warning' ELSE N'Pass' END,
    IIF(a.Type = N'TrackOut', 985, NULL), IIF(a.Type = N'TrackOut', 992, NULL),
    IIF(a.Type = N'TrackOut', 1008, NULL), IIF(a.Type = N'TrackOut', 1015, NULL)
FROM AllEvents a
LEFT JOIN Equipment m ON m.Code = a.MachineCode
ORDER BY a.LotId, a.Timestamp;

SELECT COUNT(*) AS LotEvents FROM LotEvents;
SELECT COUNT(*) AS Spt02Events FROM LotEvents e JOIN Equipment m ON m.Id = e.EquipmentId WHERE m.Code = N'SPT-02';
```

### Measurement script (`qp-measure.sql`)

```sql
SET NOCOUNT ON;
SELECT name AS LotEventsIndex FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.LotEvents') AND name IS NOT NULL ORDER BY name;
GO
SET STATISTICS IO ON;
SELECT * FROM vw_SpcByTool WHERE MachineCode = 'SPT-02';
SET STATISTICS IO OFF;
GO
SET SHOWPLAN_TEXT ON;
GO
SELECT * FROM vw_SpcByTool WHERE MachineCode = 'SPT-02';
GO
SET SHOWPLAN_TEXT OFF;
GO
```

`SET SHOWPLAN_TEXT ON` shows the plan without running the query. It must be alone in its batch,
hence the `GO` lines. Logical reads count 8 KB pages read from memory or disk, so they do not depend on
what happens to be cached.

## Down and up again

On the same database, after the measurement:

```
> dotnet ef database update InitialCreate --project src/MiniMes.Web --connection $qp
Reverting migration '20261219163325_AddLotEventsEquipmentIndex'.
Reverting migration '20261219162947_AddReportingViews'.
Done.
Views: 0. Indexes on LotEvents and EquipmentMessages: IX_EquipmentMessages_EquipmentId,
IX_EquipmentMessages_LotId, IX_LotEvents_EquipmentId, IX_LotEvents_LotId, IX_LotEvents_RecipeVersionId,
IX_LotEvents_RouteStepId (the InitialCreate set). LotEvents: 4800 (data kept).

> dotnet ef database update --project src/MiniMes.Web --connection $qp
Applying migration '20261219162947_AddReportingViews'.
Applying migration '20261219163325_AddLotEventsEquipmentIndex'.
Done.
Views: 4. LotEvents: 4800. Indexes: IX_EquipmentMessages_EquipmentId_Timestamp, IX_EquipmentMessages_LotId,
IX_LotEvents_EquipmentId_Type_Timestamp, IX_LotEvents_LotId_Timestamp, IX_LotEvents_RecipeVersionId,
IX_LotEvents_RouteStepId.
SPT-02 200 1002.9650000000 5.7225442386 0.701029   (the row as above)
```

The index depth behind the lookup explanation, read on the same database:

```
IndexName                               Depth Pages
IX_LotEvents_EquipmentId_Type_Timestamp 2     38
PK_Equipment                            1     2
PK_LotEvents                            2     95

> SELECT Runs FROM vw_SpcByTool WHERE MachineCode = 'SPT-02' OPTION (QUERYTRACEON 8744)   -- prefetch off
Table 'LotEvents'. Scan count 1, logical reads 405, ...
```

Then `MiniMes_QueryPlan` was dropped (`Successfully dropped database 'MiniMes_QueryPlan'.`).
