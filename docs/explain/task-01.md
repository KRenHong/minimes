# Task 01 — Data model, migration, seed

## 1. What was built

The database behind the MES: 12 entity classes, 9 enums, the EF Core context that maps them to
SQL Server tables, and one generated migration, `InitialCreate`. When the app starts it applies
the migration and, if the database is empty, adds the demo data: one product, a 5-step route,
6 recipe versions, 6 machines and 5 lots with their history. Several business rules are already
protected by the database itself (one active recipe version, limits in order, one pending request
per lot). The entities hold data only for now; their behaviour comes in Task 02. A small helper,
`scripts/sql.ps1`, runs SQL checks against LocalDB.

## 2. File by file

**`src/MiniMes.Web/MiniMes.Web.csproj`** (changed)
- `Microsoft.EntityFrameworkCore.SqlServer` 10.0.16 is EF Core plus the SQL Server driver.
- `Microsoft.EntityFrameworkCore.Design` 10.0.16 is what `dotnet ef` needs to generate
  migrations. `PrivateAssets=all` keeps it a development-only dependency.
- Both match the installed `dotnet-ef` tool (10.0.16).

**`src/MiniMes.Web/Domain/` — enums** (new): `LotStatus`, `HoldKind`, `LotEventType`,
`MeasurementResult`, `EventSource`, `DispositionAction`, `RequestStatus`, `MessageDirection`,
`EquipmentEventType`
- One file each, values exactly as in PLAN.md section 4.
- In the database they are text (`Waiting`, `InProcess`), so a row is readable in plain SQL.
- `SimulatedResult` is not here: it is a simulator setting that is never stored (Task 06).

**`src/MiniMes.Web/Domain/` — entities** (new)
- `Product`, `Route`, `RouteStep`: what is made, and the ordered steps. One route per product.
- `Recipe`, `RecipeVersion`: a recipe is only a name; its limits live on versions, because a
  version is never edited (R15).
- `Equipment`, `EquipmentQualification`: the machines, and which machine may run which step (R16).
- `Lot`: the current state. `CurrentStepId`, `CurrentEquipmentId` and `CurrentRecipeVersionId` are
  nullable because a finished lot has no step and a waiting lot has no machine. `RowVersion`
  detects two people changing the same lot (R7).
- `LotEvent`, `EquipmentEvent`, `EquipmentMessage`: append-only history (R8). `LotEvent` copies
  the recipe name, version and limits, so history still shows what was true at the time.
- `DispositionRequest`: a request, for example from the AI, that an engineer must decide (R10, R11).

Three C# details that appear in all of them:
- `required string Code`: the compiler refuses `new Product()` without a `Code`.
- `string?` and `int?`: the column may be NULL. Without the `?` it is NOT NULL.
- `= null!` on a navigation property such as `Lot.Product`: the object is never null in a correct
  database, but EF Core only fills it when the query asks for it with `Include()`.

**`src/MiniMes.Web/Data/MesDbContext.cs`** (new)
- One `DbSet` per table. The property name becomes the table name.
- `ConfigureConventions` sets rules for a whole type: every `decimal` is `decimal(18,4)` and every
  enum is text with length 30. A new column cannot be forgotten.
- `OnModelCreating` has one block per entity: string lengths, unique indexes, the check constraint,
  the two filtered unique indexes, the composite key and the `rowversion` column. String lengths
  matter: without one, EF Core uses `nvarchar(max)`, which cannot be in an index key.
- The loop at the end turns off cascade deletes on every foreign key.
- `Domain.Route` and `Domain.Equipment` are written with the prefix because ASP.NET Core has its
  own `Route` class, and Task 06 adds a namespace called `Equipment`.

**`src/MiniMes.Web/Data/SeedData.cs`** (new)
- `SeedDateFor` chooses the date: today, or yesterday before 09:00 local time, so no seeded event
  is in the future. `SeedAsync` takes the date as a parameter so tests can pass a fixed one.
- It stops at once if there is already a product, so it is safe on every start.
- Times follow PLAN.md: track-in 4 minutes after the previous event, track-out 18 minutes later,
  L0004's last track-in fixed at 08:40. They are local times converted to UTC before saving.
- It saves twice inside one transaction. The events need the recipe versions' Ids, which exist only
  after the first save. If the second save fails, the first is rolled back too.
- Track-outs on SPT-02 are by user `SPT-02`, source `Equipment`, with four matching messages each.
  Every seeded measurement is inside its control limits, so `Result` is simply `Pass`; the real
  classification rule (R3) comes in Task 02.

More C# details, in these two files:
- `class MesDbContext(DbContextOptions<MesDbContext> options) : DbContext(options)` is a *primary
  constructor*: the parameters sit next to the class name, and `options` goes on to the parent.
- `DbSet<Product> Products => Set<Product>()` is a read-only property. `=>` means "run this each time
  someone reads it"; `Set<Product>()` is the `DbContext` method that returns the table's `DbSet`.
- `params (int Sequence, string MachineCode, decimal Measurement)[] finishedRuns`: `params` lets the
  caller list any number of values, like `...$runs` in PHP. Each value is a *named tuple*, a small
  group of values without a class, read as `run.Sequence`.
- `"""{"powerKw":3}"""` is a *raw string*: the quotes inside need no backslash.
- `new { lot = lot.LotNumber }` is an *anonymous object*: a class without a name, used once here.
  `JsonSerializer` turns its property names into the JSON keys.
- `[a, b]` is a *collection expression*. It looks like a PHP array, but the declared type decides what
  is built: `Lot[] lots = [...]` makes an array. `[]` alone is an empty collection.

**`src/MiniMes.Web/Data/Migrations/`** (generated)
- `*_InitialCreate.cs` has `Up` (create 12 tables) and `Down` (drop them).
- `*_InitialCreate.Designer.cs` and `MesDbContextModelSnapshot.cs` describe the model. EF Core
  compares the snapshot with the classes to work out the next migration.
- Read after generating, but never edited by hand.

**`src/MiniMes.Web/Program.cs`** (changed)
- `AddDbContext` registers `MesDbContext` as *scoped*: one instance per web request.
- After `Build()` it migrates and seeds. There is no request at startup, so the code creates a
  scope by hand to get a context.
- The order matters: `dotnet ef` runs this file only up to `Build()`, so it never seeds by accident.

**`src/MiniMes.Web/appsettings.Development.json`** (changed)
- The connection string `Mes`: LocalDB, database `MiniMes`, Windows login, so there is no password.
- It exists only for Development, which is how `dotnet run` starts the app (`launchSettings.json`).

**`scripts/sql.ps1`** (new)
- Starts LocalDB, reads its named pipe and passes the query to `sqlcmd`. The pipe name changes on
  every LocalDB start, so it is read on every call (see `task-00.md`).
- Falls back to `C:\Program Files\SqlCmd\sqlcmd.exe` when `sqlcmd` is not on the PATH.
- `-b` makes a SQL error give a non-zero exit code, and the script passes that code on.

**`tests/MiniMes.Tests/MesDbContextModelTests.cs`** (new)
- Compares the EF Core model with PLAN.md section 4: tables, columns, lengths, foreign keys, indexes,
  and the schema side of R7, R8, R10, R11, R15 and R16.
- It needs no database. EF Core builds the model in memory from the classes and `OnModelCreating`, and
  connects only when a query runs. The server name `no-such-server` is deliberate: a test that tried
  to connect would fail.
- It reads the *design-time model* (`IDesignTimeModel`), the one migrations are generated from. The
  normal runtime model leaves out details the running app does not need, such as check constraints.
- `Migrations_MatchTheModel` fails if someone changes an entity and forgets to add a migration.
- These tests check what EF Core *would* create. That SQL Server really refuses bad rows is shown by
  the SQL checks in section 5.

**`tests/MiniMes.Tests/SeedDateTests.cs`** (new)
- Checks `SeedDateFor`: before 09:00 gives yesterday, from 09:00 gives today.
- Tests right at the limit (08:59:59, one tick before 09:00, 09:00:00), where a `<` / `<=` mistake
  would show, and on New Year's Day, where "yesterday" is in another year.
- `SeedDateFor` takes the time as a parameter instead of reading `DateTime.Now` itself, so the tests
  give the same result at any time of day.
- `[Theory]` with `[InlineData]` runs one test method once per data row, like a PHPUnit data provider.

## 3. Laravel comparison

| .NET / EF Core | Closest Laravel idea |
|---|---|
| `MesDbContext` | Database connection + query builder + a unit of work. Eloquent models save themselves; here the context tracks all changed objects and saves them together |
| `SaveChangesAsync()` | `$model->save()` for every changed model at once, already inside a transaction |
| `BeginTransactionAsync()` | `DB::beginTransaction()` |
| Entity class (`Lot`) | Eloquent model, but a plain class: no base class, and no database code in it |
| Navigation property (`Lot.Events`) | `hasMany` / `belongsTo`. EF Core does not lazy-load by default: use `Include()`, like `with()` |
| `dotnet ef migrations add` | `make:migration`, but EF Core **writes the migration for you** by comparing the classes with the last snapshot. In Laravel you write it by hand |
| `__EFMigrationsHistory` table | The `migrations` table |
| `Database.MigrateAsync()` | `php artisan migrate`, run by the app itself at startup |
| `SeedData.SeedAsync` | `DatabaseSeeder` |
| `HaveConversion<string>()` on enums | `$casts = ['status' => LotStatus::class]` with a string-backed enum |
| `HasMaxLength`, `HasIndex` in `OnModelCreating` | `$table->string('code', 20)->unique()` in a migration |
| `RowVersion` | No built-in equivalent. You would add a version column and check it in the `WHERE` yourself |
| `AddDbContext` (scoped) | `$this->app->scoped(...)`: one instance per request |
| `ConnectionStrings:Mes` | `DB_*` in `.env`, read through `config/database.php` |

## 4. Interview questions

**Q: How do you guarantee that a recipe has only one active version?**
A: With a filtered unique index: unique on `RecipeId`, but only for rows where `IsActive = 1`.
Inactive versions are not in the index, so there can be many. The application also follows the
rule, but the index still holds if the code has a bug or two people activate at the same time.

**Q: What is the `RowVersion` column for?**
A: Optimistic concurrency. SQL Server changes the value on every update. EF Core adds the old value
to the `WHERE` of its `UPDATE`. If someone else changed the lot in between, zero rows match and
EF Core throws `DbUpdateConcurrencyException`. Nobody's change is overwritten silently, and no lock
is held while a user looks at the page.

**Q: Why does `LotEvents` copy the recipe name and limits when there is already a foreign key to the
recipe version?**
A: History must show what was true at that moment, without depending on other rows. It also makes
reports simpler: the SPC queries in Task 05 can read the limits from the event itself.

## 5. Check output

Output is trimmed: the dashed lines, row counts and server name are left out, and `...` marks left-out
rows. Every SQL query was run as shown, with
`powershell -ExecutionPolicy Bypass -File .\scripts\sql.ps1 "<query>"`.

```
> dotnet build MiniMes.slnx
Build succeeded.
    0 Warning(s)
    0 Error(s)

> dotnet test MiniMes.slnx --logger "console;verbosity=normal"
  Passed MiniMes.Tests.SeedDateTests.SeedDate_LastMomentBefore0900_IsYesterday [< 1 ms]
  Passed MiniMes.Tests.MesDbContextModelTests.R7_Lots_RowVersionIsTheConcurrencyToken [9 ms]
  Passed MiniMes.Tests.MesDbContextModelTests.Migrations_MatchTheModel [231 ms]
  ...
Test Run Successful.
Total tests: 96
     Passed: 96

> dotnet ef migrations list --project src/MiniMes.Web
20261219124821_InitialCreate                      (no "(Pending)", so it is applied)

> dotnet ef migrations has-pending-model-changes --project src/MiniMes.Web
No changes have been made to the model since the last migration.
```

`MiniMes` was dropped, then the app was started twice (`dotnet run`). The first start created, migrated
and seeded the database. The second start logged no `INSERT` at all, so it added nothing. The page
answered HTTP 200 both times.

**Five steps with their active version and limits**

```sql
SELECT s.Sequence, s.Name, r.Name AS Recipe, v.Version, v.Lsl, v.Lcl, v.Target, v.Ucl, v.Usl
FROM RouteSteps s JOIN Recipes r ON r.RouteStepId = s.Id
JOIN RecipeVersions v ON v.RecipeId = r.Id AND v.IsActive = 1
ORDER BY s.Sequence
```
```
Sequence Name Recipe Version Lsl Lcl Target Ucl Usl
10 Bottom electrode deposition MO-BE 1 190.0000 194.0000 200.0000 206.0000 210.0000
20 Piezo AlN deposition ALN-1000 2 985.0000 992.0000 1000.0000 1008.0000 1015.0000
30 Top electrode patterning TE-PATTERN 1 1.9000 1.9400 2.0000 2.0600 2.1000
40 Frequency trimming TRIM-2600 1 2595.0000 2597.0000 2600.0000 2603.0000 2605.0000
50 Wafer probe test PROBE-STD 1 90.0000 93.0000 97.0000 100.0000 100.0000
```

**ALN-1000 versions**

```sql
SELECT r.Name, v.Version, v.IsActive, v.Lsl, v.Lcl, v.Target, v.Ucl, v.Usl
FROM RecipeVersions v JOIN Recipes r ON r.Id = v.RecipeId
WHERE r.Name = 'ALN-1000' ORDER BY v.Version
```
```
Name Version IsActive Lsl Lcl Target Ucl Usl
ALN-1000 1 0 980.0000 990.0000 1000.0000 1010.0000 1020.0000
ALN-1000 2 1 985.0000 992.0000 1000.0000 1008.0000 1015.0000
```

**Qualification pairs**

```sql
SELECT s.Sequence, e.Code FROM EquipmentQualifications q
JOIN Equipment e ON e.Id = q.EquipmentId JOIN RouteSteps s ON s.Id = q.RouteStepId
ORDER BY s.Sequence, e.Code
```
```
Sequence Code
10 SPT-01
20 SPT-02
20 SPT-03
30 LTH-01
40 TRM-01
50 PRB-01
```

**Five lots**

```sql
SELECT l.LotNumber, l.WaferCount, l.Status, s.Sequence AS CurrentStep
FROM Lots l LEFT JOIN RouteSteps s ON s.Id = l.CurrentStepId ORDER BY l.LotNumber
```
```
LotNumber WaferCount Status CurrentStep
L0001 25 Completed NULL
L0002 25 Completed NULL
L0003 25 Waiting 30
L0004 25 InProcess 40
L0005 24 Waiting 10
```

**Refused: limits in the wrong order (LSL above USL)**

```sql
INSERT INTO RecipeVersions (RecipeId, Version, Parameters, MeasurementName, Unit,
  Lsl, Lcl, Target, Ucl, Usl, IsActive, CreatedAt, CreatedBy)
SELECT r.Id, 99, '', 'AlN thickness', 'nm', 1020, 992, 1000, 1008, 985, 0, SYSUTCDATETIME(), 'check'
FROM Recipes r WHERE r.Name = 'ALN-1000'
```
```
Msg 547, Level 16, State 0
The INSERT statement conflicted with the CHECK constraint "CK_RecipeVersions_LimitOrder". ...
exit code: 1
```

**Refused: a second active version**

```sql
UPDATE v SET IsActive = 1 FROM RecipeVersions v JOIN Recipes r ON r.Id = v.RecipeId
WHERE r.Name = 'ALN-1000' AND v.Version = 1
```
```
Msg 2601, Level 14, State 1
Cannot insert duplicate key row in object 'dbo.RecipeVersions' with unique index
'IX_RecipeVersions_OneActivePerRecipe'. The duplicate key value is (2).
exit code: 1
```

**Refused: two pending requests for one lot**

```sql
BEGIN TRANSACTION;
INSERT INTO DispositionRequests (LotId, RequestedAction, Reason, RequestedBy, Source, Status, CreatedAt)
SELECT l.Id, 'Release', x.Reason, 'check', 'Web', 'Pending', SYSUTCDATETIME()
FROM Lots l CROSS JOIN (VALUES ('first'), ('second')) x(Reason) WHERE l.LotNumber = 'L0003';
ROLLBACK;
```
```
Msg 2601, Level 14, State 1
Cannot insert duplicate key row in object 'dbo.DispositionRequests' with unique index
'IX_DispositionRequests_OnePendingPerLot'. The duplicate key value is (3).
exit code: 1
```

**The three refused statements changed nothing**

```sql
SELECT (SELECT COUNT(*) FROM RecipeVersions) AS Versions,
  (SELECT v.Version FROM RecipeVersions v JOIN Recipes r ON r.Id = v.RecipeId
   WHERE r.Name = 'ALN-1000' AND v.IsActive = 1) AS ActiveAlnVersion,
  (SELECT COUNT(*) FROM DispositionRequests) AS Requests
```
```
Versions ActiveAlnVersion Requests
6 2 0
```

**History of L0001** (first 5 and last 2 of 12 events; `+ 8 hours` turns UTC into Singapore time)

```sql
SELECT e.Type, FORMAT(DATEADD(hour, 8, e.Timestamp), 'HH:mm') AS LocalTime, e.UserName, e.Source,
  s.Sequence AS Step, q.Code, e.RecipeName, e.RecipeVersion, e.Measurement, e.Result
FROM LotEvents e JOIN Lots l ON l.Id = e.LotId
LEFT JOIN RouteSteps s ON s.Id = e.RouteStepId LEFT JOIN Equipment q ON q.Id = e.EquipmentId
WHERE l.LotNumber = 'L0001' ORDER BY e.Id
```
```
Type LocalTime UserName Source Step Code RecipeName RecipeVersion Measurement Result
Created 06:00 op.lim Web 10 NULL NULL NULL NULL NULL
TrackIn 06:04 op.lim Web 10 SPT-01 MO-BE 1 NULL NULL
TrackOut 06:22 op.lim Web 10 SPT-01 MO-BE 1 200.5000 Pass
TrackIn 06:26 op.lim Web 20 SPT-02 ALN-1000 2 NULL NULL
TrackOut 06:44 SPT-02 Equipment 20 SPT-02 ALN-1000 2 1004.0000 Pass
...
TrackOut 07:50 op.lim Web 50 PRB-01 PROBE-STD 1 97.2000 Pass
Completed 07:50 system System NULL NULL NULL NULL NULL NULL
```

**SPT-02 messages** (first 4 of 12)

```sql
SELECT FORMAT(DATEADD(hour, 8, m.Timestamp), 'HH:mm') AS LocalTime, m.Direction,
  CONCAT('S', m.Stream, 'F', m.[Function]) AS Msg, m.Name, l.LotNumber, m.Body
FROM EquipmentMessages m JOIN Lots l ON l.Id = m.LotId ORDER BY m.Id
```
```
LocalTime Direction Msg Name LotNumber Body
06:26 HostToEquipment S2F41 Start L0001 {"lot":"L0001","recipe":"ALN-1000","version":2}
06:26 EquipmentToHost S2F42 Accepted L0001 {"lot":"L0001"}
06:44 EquipmentToHost S6F11 ProcessComplete L0001 {"lot":"L0001","measurement":1004}
06:44 HostToEquipment S6F12 Acknowledged L0001 {"lot":"L0001"}
...
```

**Schema: no cascading foreign keys and no `nvarchar(max)` columns**

```sql
SELECT (SELECT COUNT(*) FROM sys.foreign_keys WHERE delete_referential_action <> 0) AS CascadingKeys,
  (SELECT COUNT(*) FROM INFORMATION_SCHEMA.COLUMNS
   WHERE DATA_TYPE = 'nvarchar' AND CHARACTER_MAXIMUM_LENGTH = -1) AS UnlimitedColumns
```
```
CascadingKeys UnlimitedColumns
0 0
```
