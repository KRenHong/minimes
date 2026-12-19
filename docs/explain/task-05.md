# Task 05 — Master data screen + SQL views + indexes

## 1. What was built

An engineer can now change the master data on the **Master data** page: add a step to the route, or
rename one (R17); create a new recipe version and activate it (R15); and tick which machine may run
which step (R16). Operators see the same page but the service refuses their changes (R9). The
reporting moved into four **SQL views** (`vw_WipByStep`, `vw_YieldByTool`, `vw_CycleTime`,
`vw_SpcByTool`), created by hand-written SQL in a migration and read by EF Core as keyless entities.
`ReportingService` reads them and returns the same types as before, so the Lots and Tools pages did not
change and show the same numbers. Three indexes from PLAN.md section 8 were added, the second one in its
own migration, so `docs/query-plan.md` could measure it before and after: 4,097 logical reads went down
to 809.

**Deviations from PLAN.md, and why:**
- **`MesDbContextModelTests.cs` was changed.** It is a Task 01 test file. Four of its checks went through
  *every* entity type and asked for its table name, and a view entity has no table name, so they would
  have failed on the views for a reason that has nothing to do with the rules they check. The table
  checks now go through the tables only, with the same expected lists. The checks "no double", "enum
  stored as its name" and "no unlimited text" now also cover the view columns, "Migrations_MatchTheModel"
  now expects the three migrations, and new tests check the views and indexes. No assertion was removed
  or weakened.
- `LotService.cs` changed by a few lines: its private `CheckEngineer` moved to the new
  `Services/EngineerCheck.cs`, which `MasterDataService` uses too (see below). The text is unchanged for
  the web app; a machine or the AI assistant no longer gets the hint "Switch the role at the top right",
  because it has no role switch.
- `SpcStatistics` is no longer used by a page, because the view computes the same numbers. It stays as
  the readable C# definition that `ReportingViewsTests` checks the view against, and `SpcStatisticsTests`
  still documents the formulas.
- The Master data page reads the route and machines with the existing `LotService.GetRouteAsync` and
  `GetMachinesAsync`, so these queries are not duplicated. `MasterDataService` gets its read methods in
  Task 07 (noted in `docs/review-notes.md`).
- `Pages/Lots/Index.cshtml.cs` changed by a few lines: its number parsing moved to `Pages/NumberInput.cs`,
  so the recipe limits are read the same way as a measurement.

## 2. File by file

### Domain

**`Domain/NameText.cs`** (new)
- Checks a name or unit typed on the Master data page: not empty, at most 100 characters (the column
  length). Spaces around it are removed first.
- Same idea as `ReasonText` from Task 04: one place, one message, no database error.
- `MesDbContext` now takes its name length from `NameText.MaxLength`, so the check and the column cannot
  drift apart.

**`Domain/NewStep.cs`** (new)
- A `record` with everything an engineer types to add a step: sequence, names, recipe name, measurement,
  unit and the five limits of v1.
- Without it, `Route.AddStep` would need 14 parameters.

**`Domain/Route.cs`** (changed)
- `AddStep` (R17): refuses while any lot is Waiting, InProcess or OnHold, with the exact PLAN.md text.
  Then checks the sequence (above 0, not taken) and that no other step uses the recipe name.
- The service counts the active lots and passes the number in, so the rule stays free of EF Core.
- A step before 10 becomes the first step of new lots (`GetFirstStep` sorts by sequence); a step between
  two becomes the next step. Completed lots are not touched: they have no current step.

**`Domain/RouteStep.cs`** (changed)
- `Rename` (R17): always allowed. Events point to the step by Id, so every history shows the new name.
- Both names are checked into local variables first and only then set. If the second name is refused,
  the step in memory still has both old names (a test renames to a valid name with an empty short name
  and checks both).

**`Domain/Recipe.cs`** (changed)
- `CreateWithFirstVersion`: a new recipe with v1, **active at once** (decision Q2). Otherwise a new step
  could not run until an engineer also activated it.
- `Parameters` of v1 is `{}`: the MES stores machine settings but does not use them.

**`Domain/RecipeVersion.cs`** (changed)
- `CheckLimits` also refuses more than 4 decimals and more than 14 digits before the point. The columns
  are `decimal(18,4)`: SQL Server would round 1012.00001 silently, and a larger number would be a database
  error.

**`Domain/Equipment.cs`** (changed)
- `Qualify` adds the row once. `Unqualify` refuses while a lot is InProcess on that machine at that step
  (R16), with the lot number in the message.
- `Unqualify` returns the removed row, because the service has to tell EF Core to delete it (see the
  service below).

**`Domain/SpcStatistics.cs`** (changed)
- Only the comment: the pages read the statistics from `vw_SpcByTool`; this class is the same formulas in
  C#, which the tests compare the view with.

### Data

**`Data/Views/WipByStepRow.cs`, `YieldByToolRow.cs`, `CycleTimeRow.cs`, `SpcByToolRow.cs`** (new)
- One class per view, one property per view column. Plain classes with no key.
- `SpcByToolRow.StandardDeviation` and `Cpk` are `decimal?`: null under 2 runs, and Cpk also null when
  the standard deviation is 0.
- `CycleTimeRow.TrackInEventId` is what makes a row unique: a reworked step has two runs.

**`Data/MesDbContext.cs`** (changed)
- Four `DbSet`s for the views, mapped with `HasNoKey().ToView("vw_...")`. Without a key EF Core cannot
  track or save a row; with `ToView` it never creates a table for it.
- The view statistics are mapped as `decimal(38,10)` (mean, standard deviation) and `decimal(38,6)` (Cpk):
  exactly the types the view casts to. Text columns get their real lengths.
- Three indexes: `LotEvents (LotId, Timestamp)`, `EquipmentMessages (EquipmentId, Timestamp)` and
  `LotEvents (EquipmentId, Type, Timestamp)` with `IncludeProperties(Measurement, Result)`. EF Core drops
  the old single-column foreign-key indexes, because the new ones start with the same column.

**`Data/Migrations/20261219162947_AddReportingViews.cs`** (+ `Designer.cs`, new)
- Generated part: the first and third index. It has no `CreateTable` for the views (checked).
- Hand-written part: one `migrationBuilder.Sql("CREATE OR ALTER VIEW ...")` per view, because
  `CREATE VIEW` must be the only statement in its batch. `Down` drops the four views first.
- `vw_YieldByTool` starts from all pairs that are qualified **or** have a track-out (`UNION`), so a
  qualified machine without runs gets a row with zeros, as before. `SUM(CASE ...)` instead of
  `COUNT(column)` avoids SQL Server's "Null value is eliminated" warning.
- `vw_CycleTime` uses `LEAD` over the TrackIn and TrackOut events of one lot, ordered by time and Id. A
  TrackIn pairs only with a TrackOut that directly follows it at the same step and machine. A lot held
  while running has TrackIn, then the next TrackIn, so the first run gets no row; a rework gives two rows.
- `vw_CycleTime` computes minutes as `DATEDIFF_BIG(MICROSECOND, ...) / 60000000.0`, cast to
  `decimal(18,4)`. The first version used `DATEDIFF(SECOND, ...) / 60.0`, which the tester's
  `Section8_CycleTime_FractionsOfASecondCount` caught: `DATEDIFF` counts the **unit boundaries crossed**,
  not the time passed, so 11:00:00.750 to 11:10:01.250 gave 601 seconds (10.0167) instead of 600.5
  (10.0083). The app saves `DateTime.UtcNow` with fractions of a second, so the view counts in
  microseconds. `DATEDIFF_BIG` returns a `bigint`, so a long run cannot overflow. `Down` only drops the
  view, so it did not change.
- `vw_CycleTime` has no reader in the app yet: PLAN.md names no screen and no MCP tool for it. Only the
  tests and plain SQL read it.
- `vw_SpcByTool` groups by machine, step **and recipe version** (Q23). `AVG` of a `decimal(18,4)` keeps
  only 6 decimals and cuts the rest off (2.006666 instead of 2.0066667), so the measurement is widened
  to 10 decimals first. **`STDEV` always returns `float`**, a binary type that cannot hold most decimal
  fractions exactly; it is cast to `decimal(38,10)` so the C# side only ever sees `decimal` (CLAUDE.md:
  never `double`), and the "is it 0?" test is done on that decimal, so a float rounding rest such as
  1e-15 does not produce a huge Cpk. Cpk is null under 2 runs and when the standard deviation is 0,
  exactly as `SpcStatistics.Cpk`.

**`Data/Migrations/20261219163325_AddLotEventsEquipmentIndex.cs`** (+ `Designer.cs`, new)
- Only the second index, generated (Q22). `Down` puts back the old `IX_LotEvents_EquipmentId`.
- Its own migration, so the database can be measured with and without it.

**`Data/Migrations/MesDbContextModelSnapshot.cs`** (changed, generated)
- Now has the view entities (with `ToView`) and the three indexes.

### Services

**`Services/MasterDataService.cs`** (new)
- Same pattern as `LotService`: check the role (R9, engineer only), load, call the domain, save.
- `ActivateVersionAsync` (R15): two `SaveChanges` in one explicit transaction, deactivate first, then
  activate. The filtered unique index allows only one active version at any moment, and EF Core does not
  promise the order of two updates in one save. Without `CommitAsync`, both saves are undone.
- `SaveQualificationsAsync` (R16): compares the ticked boxes with the stored rows, qualifies and
  unqualifies, and saves once. Every foreign key is `Restrict` (R8), so EF Core does not delete a row just
  because it left a list; the service calls `Remove` on it.
- Two engineers at the same moment: the unique indexes (`RecipeId, Version`), (`RecipeId` where active),
  (`RouteId, Sequence`) and the qualification primary key refuse the second write. The service turns
  SQL Server errors 2601/2627 (and a concurrency error for a row deleted twice) into a clear message.
  The qualification save catches `DbUpdateException` with the filter
  `when (exception is DbUpdateConcurrencyException || IsDuplicateKey(exception))`:
  `DbUpdateConcurrencyException` is a subclass of `DbUpdateException`, so one `catch` covers both.

**`Services/EngineerCheck.cs`** (new) and **`Services/LotService.cs`** (changed)
- One static method, `EngineerCheck.Require(actor, action)`, used by both services for every
  engineer-only action (R9, and R6, R11, R12 in `LotService`). It replaces two identical private copies.
- The message is "Only an engineer can {action}." and, only when the caller's `Source` is `Web`,
  " Switch the role at the top right." A machine (Equipment) or the AI assistant (MCP) has no role
  switch, so that hint would be wrong for them.
- A static class with no state is enough here: there is nothing to inject or replace in a test.

**`Services/MachineStep.cs`, `Services/QualificationChanges.cs`** (new)
- `MachineStep` is one cell of the grid ("SPT-03 may run step 20"). A `record` compares by value, so
  `wanted.Contains(cell)` works.
- `QualificationChanges` lists what was added and removed, so the page can say it.

**`Services/ReportingService.cs`** (changed)
- `GetWipByStepAsync` reads `vw_WipByStep` and the steps, so a step without lots still has zeros.
- `GetYieldByMachineAsync` reads `vw_YieldByTool`; `GetSpcSummariesAsync` reads `vw_SpcByTool`. The C#
  grouping and the statistics code are gone from here.
- The result types (`WipCount`, `MachineYield`, `SpcSummary`) are unchanged (Q20). KPIs, warnings,
  blocked machines, the hour chart and the control-chart points still use LINQ: PLAN.md has no view for
  them.

### Pages

**`Pages/MasterData/Index.cshtml`** (changed, was a placeholder) **+ `Index.cshtml.cs`** (new)
- Section 1: the route with a Rename button per step, and the "Add a step" form. A step without a
  machine says "None yet. Qualify a machine in section 3 before a lot can be tracked in here."
- Section 2: per step, all versions with limits, Active badge or Activate button, created by and at, and
  a "New version" form prefilled from the active version.
- Section 3: the machine × step grid. A cell shows "L0006 running" where unticking would be refused.
- Operators get a hint at the top; the forms are there so the refusal (R9) can be shown. Each handler
  ends with a redirect and a `TempData` message (Post/Redirect/Get).

**`Pages/MasterData/_LimitInputs.cshtml`** and **`Pages/MasterData/LimitInputsModel.cs`** (new)
- The five limit inputs, used by "Add a step" and "New version". Text inputs, not `type="number"`, so the
  page reads them itself.
- Its model is a one-line `record LimitInputsModel(string Prefix, RecipeVersion? Prefill)`: the prefix
  makes the input ids unique (`new-lsl`, `v20-lsl`), and `Prefill` is the active version (or null for a
  new step). A named record reads better in `<partial model="@(new LimitInputsModel("new", null))">`
  than a tuple with a cast.

**`Pages/NumberInput.cs`** (new) and **`Pages/Lots/Index.cshtml.cs`** (changed)
- Reads a number with `CultureInfo.InvariantCulture`: "200.5" means the same on German Windows. A comma
  and an exponent are refused. The Lots page now calls it too, so measurements and limits are parsed
  the same way.

**`Program.cs`** (changed)
- `AddScoped<MasterDataService>()`.

### Docs

**`docs/query-plan.md`** (new): the measurement with real numbers, the plans, the synthetic data script
and the exact commands to repeat it.

**`docs/review-notes.md`** (changed): what Task 07 must pick up and four known limits (grid without
concurrency token, R17 count and insert not atomic, extreme Cpk, empty machine cell on the Lots page).

### Tests

**`MasterDataRulesTests.cs`** (new, 16 cases, no database)
- R17: refused with lots on the line; v1 active at once; a step before or between changes where new lots
  start and go; sequence taken or not positive; recipe name taken (ignoring case and spaces); names at
  100 and 101 characters; rename.
- R16: unqualify refused only for a lot InProcess on that machine at that step; qualify twice adds once.
- R15: 5 decimals and 15 digits refused; 4 decimals and the largest value accepted.

**`MasterDataServiceTests.cs`** (new, 23 cases, test database; Q21)
- R15: the new version copies the active one and is inactive; activation leaves v2 unchanged and saves
  twice; if the second save fails the first is undone; a lot tracked in afterwards records v3, L0001 keeps
  v2.
- Two engineers create, activate, add the same step or qualify the same pair at the same moment: the
  second gets a clear message. `SaveProbe` runs "the other engineer" just before our save.
- R16: unqualify and requalify SPT-03 in one save; refused while L0005 runs there, and then nothing of the
  grid is saved.
- R17: refused with active lots, also with only a held lot; after an empty line a step 60 is added, a new
  lot runs to step 60, is refused there until PRB-01 is qualified, then completes; L0001 is unchanged.
- R9: an operator is refused for all five actions with the exact text and nothing changes; a machine and
  the AI assistant get the same text without the role-switch hint.

**`ReportingViewsTests.cs`** (new, 5 cases, test database)
- `vw_SpcByTool` against `SpcStatistics` for every group: several runs, one run, two equal runs, values in
  µm, two versions on one machine.
- `vw_YieldByTool`'s percent against `MachineYield.YieldPercent`.
- `vw_CycleTime`: seeded runs take 18 minutes and a running lot has no row; a reworked step has one row
  per run; a lot held while running pairs only the run after its release.

**`MesDbContextModelTests.cs`** (changed: a Task 01 test file, see the deviations above)
- Why: four checks asked every entity for its table name, and a view has none. They now go through the
  tables only, with the same expected lists, so nothing they check got weaker.
- Wider: "no double", "enum stored as its name" and "no unlimited text" now also check the view columns
  (`vw_WipByStep.Status` was added to the expected enum list).
- New: the views are keyless and have no table; their decimal types; the three indexes with their
  included columns; the migrations are exactly InitialCreate, AddReportingViews, AddLotEventsEquipmentIndex.

### Tests written by the tester (minimes-tester) for this task

These files were written by the tester from PLAN.md, not by me, and I did not change them. They run in
the same `DatabaseCollection` on `MiniMes_Tests`, and each test starts with `database.ResetAsync()`.

**`SaveSpy.cs`** (helper)
- A `SaveChangesInterceptor`: EF Core calls `SavingChangesAsync` just before every `SaveChanges` and
  `SavedChangesAsync` just after it. The spy runs test code at both moments and counts the saves.
- Unlike `SaveProbe` (Task 03), it also runs *after* a save and gets the saving `DbContext`, so a test
  can look at the database between the two saves of the R15 activation, or change a tracked value so
  that SQL Server refuses the save.
- `CreateContext` builds a `MesDbContext` on the test database with `.AddInterceptors(this)`.

**`MasterDataVersionTests.cs`** (R15, 9 cases)
- Between the two saves of an activation it counts the active ALN-1000 versions from **another
  connection** with `WITH (NOLOCK)` (a dirty read sees uncommitted rows): 1, 0, 0, 1. There are never
  two.
- It makes the second save fail (a USL of 0 breaks the check constraint) and checks that v2 is still
  active, so the explicit transaction really rolled back the first save.
- A lot in process keeps the version it started with (1013 is a Warning under v2, it would fail under
  v3); an older version can be activated again; nothing else in other recipes changes; two engineers
  creating a version at once, and the second gets v4 after a reload.

**`MasterDataQualificationTests.cs`** (R16, 8 cases)
- Only "that machine at that step while a lot is InProcess" is blocked: the same machine at another
  step, another machine at the same step, a waiting lot and a held lot all allow unticking.
- A track-in follows the new grid at once, and a just-added pair is protected like any other.
- Several additions and removals are one save (`SaveProbe.SaveCount == 1`); saving the unchanged grid
  reports no change.

**`MasterDataRouteTests.cs`** (R17, 16 cases)
- One waiting or in-process lot is enough to refuse, with the exact PLAN.md text; the test first
  scraps every other lot so only that lot can be the reason.
- A new step at 5, 25 or 60 keeps the route in sequence order, its v1 is active (Q2), and the completed
  lots' history is byte-for-byte the same (compared as JSON).
- A step between 20 and 30 must be run by new lots; skipping it is refused (R2).
- Rename: a step with a running lot can be renamed and history and views show the new name; blank or
  101-character names are refused and nothing is saved; exactly 100 characters is stored.

**`MasterDataRoleTests.cs`** (R9, R10, Q13, 20 cases)
- Every master-data write is refused for Operator, Equipment and Assistant (15 combinations), and the
  master data is unchanged afterwards. The test checks only that the message *starts with* "Only an
  engineer can", so it holds for the web hint and for the shorter text for a machine or the assistant.
- The positive control: the same 5 calls work for an engineer and each one changes something, so a
  refusal can only come from the role check.

**`ReportingViewNumbersTests.cs`** (PLAN.md section 8, 8 cases)
- Every expected number is worked out by hand in a comment: WIP after a failure with containment (R5),
  yield 83.3333 % for SPT-01, cycle times 18.5, 12, 25.25 and 17 minutes, SPC mean, standard deviation
  and Cpk for three runs.
- `Section8_CycleTime_FractionsOfASecondCount` is the test that found the `DATEDIFF` boundary problem
  above (10.0083, not 10.0167).
- It also checks that `ReportingService`, the Tools page and the Lots page show the same numbers as the
  views, and that SPC has one row per recipe version (Q23).

**`MigrationStepsTests.cs`** (Q22, 1 case)
- Walks `MiniMes_Tests` down with `IMigrator.MigrateAsync("AddReportingViews")`, then to
  `"InitialCreate"`, then up again, and checks the views and indexes at each step from `sys.views`,
  `sys.indexes` and `sys.index_columns`.
- Its `DisposeAsync` migrates to the newest version and reseeds, so the next test class always gets the
  full schema even if this test failed halfway.

### New syntax used in the tests

- **`SaveChangesInterceptor`** (`SaveSpy`): a class EF Core calls around every save, registered with
  `optionsBuilder.AddInterceptors(...)`. `InterceptionResult<int>` is "carry on with the save as normal"
  when returned unchanged.
- **`ValueTask<T>`**: like `Task<T>`, but cheaper when the method often finishes without waiting. EF Core
  uses it for interceptor methods, so the override must return it.
- **`Func<DbContext, int, Task>? beforeSave = null`**: an optional async callback as a constructor
  parameter (a closure, like a PHP `callable`).
- **`TheoryData<UserRole, string>` + `[MemberData(nameof(RefusedCalls))]`**: a typed list of test cases
  built in code, like a PHPUnit `@dataProvider` method.
- **`db.GetService<IMigrator>()`** and **`migrator.MigrateAsync("InitialCreate")`**: the same migrator that
  `dotnet ef database update <name>` uses, called from code.
- **`db.Database.SqlQuery<string>($"SELECT name AS Value ...")`**: raw SQL that returns plain values. The
  column must be called `Value`; the `$"...{index}..."` placeholders become SQL parameters, not string
  concatenation.
- **`WITH (NOLOCK)`**: a SQL Server table hint that reads uncommitted rows. Used here only to prove what
  another connection could see in the middle of a transaction.
- **`using LotsPage = MiniMes.Web.Pages.Lots.IndexModel;`**: an alias for two classes that are both
  called `IndexModel`.
- **`name[(name.IndexOf('_') + 1)..]`**: a range, "from that position to the end" (PHP `substr($name,
  $pos + 1)`).

## 3. Laravel comparison

| .NET / EF Core / T-SQL | Closest Laravel idea |
|---|---|
| Keyless entity `HasNoKey().ToView("vw_SpcByTool")` | An Eloquent model with `$table = 'vw_spc_by_tool'` that you only ever read. EF Core enforces it: no key, so no save. |
| `migrationBuilder.Sql("CREATE OR ALTER VIEW ...")` | `DB::statement('CREATE VIEW ...')` inside a migration's `up()`, with `DROP VIEW` in `down()`. |
| Migration generated from the model (`dotnet ef migrations add`) | `php artisan make:migration`, but EF writes the body for you by comparing the model with the snapshot. Views are not in the model's tables, so you write their SQL yourself. |
| `dotnet ef database update AddReportingViews` | `php artisan migrate` to a point; going back is `database update InitialCreate`, like `migrate:rollback --step=2`. |
| `HasIndex(...).IncludeProperties(...)` | `$table->index([...])`. Laravel's schema builder has no `INCLUDE`; you would use `DB::statement`. |
| `db.Database.BeginTransactionAsync()` + `CommitAsync()` | `DB::beginTransaction()` / `DB::commit()`. `await using` rolls back when the block ends without a commit, like a `try` with `DB::rollBack()` in `catch`. |
| `catch (DbUpdateException e) when (...)` | `catch (QueryException $e)` and checking `$e->errorInfo[1]` for the duplicate-key code. `when` is a filter: other errors are not caught at all. |
| `record NewStep(...)` | A small DTO / data class with constructor promotion and readonly properties. Records also compare by value. |
| `_LimitInputs.cshtml` partial with a tuple model | A Blade component `<x-limit-inputs prefix="new" :prefill="null" />`. |
| `List<string> qualified` handler parameter | `$request->input('qualified', [])` for `name="qualified[]"` checkboxes. ASP.NET Core collects repeated names into a list without the `[]`. |
| `LEAD(Type) OVER (PARTITION BY LotId ORDER BY Timestamp, Id)` | No Eloquent helper; it is raw SQL in any framework. "The next row of the same lot". |
| `SET STATISTICS IO ON` | MySQL's `EXPLAIN ANALYZE` / Laravel Debugbar's query timings, but it counts pages read instead of time. |
| `SaveChangesInterceptor` (`SaveSpy`, `SaveProbe`) | Eloquent model events (`saving` / `saved`) or `DB::listen`, but for the whole save of one `DbContext`. |
| `TheoryData` + `[MemberData]` | A PHPUnit `@dataProvider` method. |
| `static class EngineerCheck` | A small helper class with a static method, e.g. a policy check you call from two services. |
| `DATEDIFF_BIG(MICROSECOND, a, b)` | MySQL `TIMESTAMPDIFF(MICROSECOND, a, b)` or Carbon's `diffInMicroseconds`. Watch out: SQL Server's `DATEDIFF` counts unit boundaries crossed, so whole-second units are wrong for times with fractions. |

## 4. Interview questions

**Why are the statistics computed in a SQL view and not in C#?**
The view reads one row per group instead of every measurement, any SQL client (and the MCP tools in
Task 07) gets the same numbers, and an index can make it fast. The C# formulas stay as the readable
definition: a test runs both on the same data and they must agree to 6 decimals (Cpk to 4).

**Activating v3 changes two rows. Why two saves, and why is that still safe?**
A filtered unique index allows only one row with `IsActive = 1` per recipe at any moment. If EF Core sent
"v3 active" before "v2 inactive", SQL Server would refuse it, and EF Core does not promise the order of
updates in one save. So the service saves the deactivation first and the activation second, inside one
explicit transaction. If anything fails before `CommitAsync`, both are rolled back (a test makes the
second save fail and checks that v2 is still active).

**The second index made the query 5 times cheaper but `LotEvents` reads went up. How?**
Before, SQL Server scanned all events (95 pages) and looked up the machine of each of the 2,000
track-outs (4,000 reads in `Equipment`). After, it finds SPT-02 first and seeks to its 200 track-outs in
the new index, then does one key lookup per row for the columns the index does not include (805 reads:
the clustered index is 2 levels deep and prefetch touches each page twice, so about 4 reads per row).
The total fell from 4,097 to 809, and the new cost grows with one machine's runs, not with the whole
history. Including the recipe and limit columns would remove the lookups, at the cost of a wider index.

## 5. Check output

Everything below was run again after fix round 1 (the `DATEDIFF_BIG` view, `Rename`, `EngineerCheck`,
`LimitInputsModel`, the `catch` filter), on 2026-12-20 between 01:00 and 01:30 local time.

### Build and tests

```
> dotnet build MiniMes.slnx
Build succeeded.
    0 Warning(s)
    0 Error(s)

> dotnet test MiniMes.slnx --no-build
Passed!  - Failed:     0, Passed:   592, Skipped:     0, Total:   592, Duration: 1 m 16 s - MiniMes.Tests.dll (net10.0)
```

The total went from 529 to 592: 62 cases from the tester's six test files (`SaveSpy.cs` is a helper) and 1 new case of mine
(`R9_MachineAndAssistant_GetTheMessageWithoutTheRoleSwitchHint`). Before the fix,
`ReportingViewNumbersTests.Section8_CycleTime_FractionsOfASecondCount` failed with 10.0167 instead of
10.0083; it passes now.

Task 05 test classes, cases per class (`dotnet test --list-tests`), all passed in the run above:

```
MasterDataRulesTests: 16          (mine, no database)
MasterDataServiceTests: 23        (mine)
ReportingViewsTests: 5            (mine)
MesDbContextModelTests: 92        (Task 01 file, changed; 5 of these cases are new)
MasterDataVersionTests: 9         (tester)
MasterDataQualificationTests: 8   (tester)
MasterDataRouteTests: 16          (tester)
MasterDataRoleTests: 20           (tester)
ReportingViewNumbersTests: 8      (tester)
MigrationStepsTests: 1            (tester)
```

New test names (trimmed):

```
MasterDataRulesTests.R15_NewVersion_FourDecimalsAndTheLargestValue_AreAccepted
MasterDataRulesTests.R15_NewVersion_LimitThatDoesNotFitTheColumn_IsRefused (2 cases)
MasterDataRulesTests.R16_Qualify_AddsThePairOnce
MasterDataRulesTests.R16_Unqualify_WhileALotRunsThereOnTheMachine_IsRefused
MasterDataRulesTests.R16_Unqualify_WithLotsElsewhere_RemovesTheQualification
MasterDataRulesTests.R17_AddStep_BeforeOrBetween_ChangesWhereNewLotsStartAndGo
MasterDataRulesTests.R17_AddStep_LimitsOutOfOrder_AreRefused
MasterDataRulesTests.R17_AddStep_NamesAreCheckedAgainstTheColumnLength
MasterDataRulesTests.R17_AddStep_OnAnEmptyLine_AddsTheStepWithAnActiveV1
MasterDataRulesTests.R17_AddStep_RecipeNameOfAnotherStep_IsRefused
MasterDataRulesTests.R17_AddStep_SequenceTakenOrNotPositive_IsRefused (3 cases)
MasterDataRulesTests.R17_AddStep_WhileLotsAreOnTheLine_IsRefusedWithThePlanMessage
MasterDataRulesTests.R17_Rename_ChangesBothNames_AndRefusesAnEmptyOne
MasterDataServiceTests.R15_Activate_ActiveOrMissingVersion_IsRefused (2 cases)
MasterDataServiceTests.R15_Activate_MakesTheNewVersionActive_AndLeavesTheOldOneUnchangedButInactive
MasterDataServiceTests.R15_Activate_SecondSaveFails_UndoesTheFirstSave
MasterDataServiceTests.R15_AfterActivation_ANewTrackInRecordsV3_AndOldHistoryKeepsV2
MasterDataServiceTests.R15_CreateVersion_CopiesTheActiveVersion_WithNewLimits_Inactive
MasterDataServiceTests.R15_CreateVersion_InvalidLimits_SaveNothing (2 cases)
MasterDataServiceTests.R15_TwoEngineersActivateAtTheSameMoment_TheSecondGetsAClearMessage
MasterDataServiceTests.R15_TwoEngineersCreateAVersionAtTheSameMoment_TheSecondGetsAClearMessage
MasterDataServiceTests.R16_TwoEngineersQualifyTheSamePairAtTheSameMoment_TheSecondGetsAClearMessage
MasterDataServiceTests.R16_UnknownMachineOrStep_IsRefused (2 cases)
MasterDataServiceTests.R16_Unqualify_WhileALotRunsThere_IsRefusedAndSavesNothing
MasterDataServiceTests.R16_UnqualifyAndRequalify_SavesTheWholeGridInOneSave
MasterDataServiceTests.R17_AddStep_AfterTheLastStep_OnAnEmptyLine_NewLotsRunIt
MasterDataServiceTests.R17_AddStep_BeforeTheFirstStep_IsWhereNewLotsStart
MasterDataServiceTests.R17_AddStep_WhileLotsAreOnTheLine_IsRefusedWithThePlanMessage
MasterDataServiceTests.R17_AddStep_WithOnlyAHeldLot_IsRefused
MasterDataServiceTests.R17_Rename_WithLotsOnTheLine_Works
MasterDataServiceTests.R17_TwoEngineersAddTheSameSequenceAtTheSameMoment_TheSecondGetsAClearMessage
MasterDataServiceTests.R9_MachineAndAssistant_GetTheMessageWithoutTheRoleSwitchHint
MasterDataServiceTests.R9_Operator_CannotChangeAnyMasterData
MesDbContextModelTests.Indexes_FromSection8_ExistWithTheirIncludedColumns (3 cases)
MesDbContextModelTests.Migrations_MatchTheModel
MesDbContextModelTests.Views_AreKeylessAndHaveNoTable
MesDbContextModelTests.Views_DecimalColumns_HaveTheTypesThatTheViewsCastTo
ReportingViewsTests.CycleTimeView_LotHeldWhileRunning_PairsOnlyTheRunAfterTheRelease
ReportingViewsTests.CycleTimeView_ReworkedStep_HasOneRowPerRun
ReportingViewsTests.CycleTimeView_SeededRuns_Take18Minutes_AndARunningLotHasNoRow
ReportingViewsTests.SpcView_MatchesTheCSharpFormulas_ForEveryGroup
ReportingViewsTests.YieldView_PercentMatchesMachineYield
MasterDataVersionTests.R15_Activate_DatabaseRefusesTheSecondSave_TheDeactivationIsRolledBack
MasterDataVersionTests.R15_Activate_NoMomentHasTwoActiveVersions_EvenInsideTheTransaction
MasterDataVersionTests.R15_ActivateAnOlderVersion_NewTrackInsUseItsLimits
MasterDataVersionTests.R15_CreateAndActivate_ChangeOnlyIsActiveOfV2_AndNoOtherRecipe
MasterDataVersionTests.R15_CreateVersion_AllFiveLimitsEqual_IsStored
MasterDataVersionTests.R15_CreateVersion_TooManyDigits_IsRefusedAndSavesNothing
MasterDataVersionTests.R15_LotInProcess_KeepsTheVersionItStartedWith_WhenANewOneIsActivated
MasterDataVersionTests.R15_TwoEngineersCreateAVersion_TheSecondCanReloadAndGetsV4
MasterDataVersionTests.R15_UnknownStep_IsRefusedForCreateAndActivate
MasterDataQualificationTests.R16_SaveTheUnchangedGrid_ReportsNoChange
MasterDataQualificationTests.R16_SeveralChanges_AreOneSave
MasterDataQualificationTests.R16_TrackIn_FollowsTheNewQualification
MasterDataQualificationTests.R16_Unqualify_AnotherMachineAtTheSameStep_IsAllowedWhileALotRuns
MasterDataQualificationTests.R16_Unqualify_MachineAndStepOfTheSeededRunningLot_IsRefused
MasterDataQualificationTests.R16_Unqualify_SameMachineAtAnotherStep_IsAllowedWhileALotRuns
MasterDataQualificationTests.R16_Unqualify_WithAHeldLotAtThatStep_IsAllowed
MasterDataQualificationTests.R16_Unqualify_WithAWaitingLotAtThatStep_IsAllowed
MasterDataRouteTests.R17_AddStep_ExistingSequence_IsRefusedAndSavesNothing
MasterDataRouteTests.R17_AddStep_KeepsTheRouteInSequenceOrder_AndNewV1IsActive (3 cases)
MasterDataRouteTests.R17_AddStep_WithOneWaitingOrInProcessLot_IsRefusedWithThePlanMessage (3 cases)
MasterDataRouteTests.R17_AddStepBetween20And30_NewLotsMustRunIt
MasterDataRouteTests.R17_Rename_BlankOrTooLongName_IsRefusedAndSavesNothing (6 cases)
MasterDataRouteTests.R17_Rename_Exactly100Characters_IsStored
MasterDataRouteTests.R17_Rename_StepWithALotInProcess_HistoryAndViewsShowTheNewName
MasterDataRoleTests.R9_Engineer_MayCallEveryMasterDataWrite (5 cases)
MasterDataRoleTests.R9_R10_OnlyAnEngineer_MayCallAMasterDataWrite (15 cases)
ReportingViewNumbersTests.Section8_CycleTime_FractionsOfASecondCount
ReportingViewNumbersTests.Section8_CycleTime_HandCalculated_ReworkHoldAndOpenRun
ReportingViewNumbersTests.Section8_SpcByTool_OneRowPerVersion_OneRunAndEqualRuns
ReportingViewNumbersTests.Section8_SpcByTool_ThreeRuns_HandCalculated_AndToolsPageShowsTheSame (2 cases)
ReportingViewNumbersTests.Section8_WipByStep_SeedThenFailWithContainment_HandCounted
ReportingViewNumbersTests.Section8_YieldByTool_HandCounted_AndPagesShowTheSame
ReportingViewNumbersTests.Section8_YieldByTool_UnqualifiedMachine_KeepsItsRuns
MigrationStepsTests.Section8_SecondIndexOnlyAfterTheSecondMigration_AndDownAndUpAgainWork
```

The Task 04 tests `ReportingServiceTests` and `ReportingNumbersTests` (mean 2.006667, standard deviation
1.172959, Cpk 2.8063, ...) now run against the views and still pass unchanged.

### Migrations

```
> dotnet ef migrations list --project src/MiniMes.Web
20261219124821_InitialCreate
20261219162947_AddReportingViews
20261219163325_AddLotEventsEquipmentIndex

> dotnet ef migrations has-pending-model-changes --project src/MiniMes.Web
No changes have been made to the model since the last migration.
```

Both databases are built from migrations only (the app migrates `MiniMes` at startup; the test fixture
uses `EnsureDeleted` + `Migrate` on `MiniMes_Tests`). Both have the new cycle-time view:

```
> scripts\sql.ps1 "... FROM __EFMigrationsHistory; ... FROM sys.views ..." -Database MiniMes      (and MiniMes_Tests)
MiniMes       20261219124821_InitialCreate / 20261219162947_AddReportingViews / 20261219163325_AddLotEventsEquipmentIndex
              vw_CycleTime, vw_SpcByTool, vw_WipByStep, vw_YieldByTool    vw_CycleTime uses DATEDIFF_BIG(MICROSECOND
MiniMes_Tests 20261219124821_InitialCreate / 20261219162947_AddReportingViews / 20261219163325_AddLotEventsEquipmentIndex
              vw_CycleTime, vw_SpcByTool, vw_WipByStep, vw_YieldByTool    vw_CycleTime uses DATEDIFF_BIG(MICROSECOND
```

Down to `InitialCreate` and up again on `MiniMes_QueryPlan`: see `docs/query-plan.md` (views gone and the
old indexes back after the way down; views and new indexes back after the way up; 4,800 events kept).
`MigrationStepsTests` does the same walk on `MiniMes_Tests` in every test run.

### Query plan

Measured again from scratch (`docs/query-plan.md`: 4,800 synthetic events in the throwaway database
`MiniMes_QueryPlan`, dropped afterwards with `Successfully dropped database 'MiniMes_QueryPlan'.`):

```
SET STATISTICS IO ON; SELECT * FROM vw_SpcByTool WHERE MachineCode = 'SPT-02';

before: Table 'Equipment'. logical reads 4000   Table 'LotEvents'. logical reads 95    Table 'RouteSteps'. logical reads 2   -> 4,097
after:  Table 'LotEvents'. logical reads 805    Table 'Equipment'. logical reads 2     Table 'RouteSteps'. logical reads 2   ->   809
both:   SPT-02 20 QP-20 1 200 1002.9650000000 5.7225442386 985.0000 1015.0000 0.701029

after, prefetch off (OPTION (QUERYTRACEON 8744)): Table 'LotEvents'. logical reads 405
index depth: PK_LotEvents 2, IX_LotEvents_EquipmentId_Type_Timestamp 2
```

The first measurement gave 804 for `LotEvents`; this run gave 805. The
document now has the numbers of this run.

### Browser checks

Run with `with-app.ps1` (drops and reseeds `MiniMes`, starts the app, runs the script, stops the app) and
a headless Edge script outside the repo. Local time was 01:22, so the seed is dated yesterday and
"Track-outs per hour" starts empty (Q8, expected). Every page text is compared with SQL.

```
Successfully dropped database 'MiniMes'.
App answers 200
PASS operator sees the page; create, activate and qualification are refused; nothing changed in SQL
PASS invalid limits refused: order, 5 decimals, comma, too large; SQL still has v1 and v2 only
PASS ALN-1000 v3 created inactive and activated; v2 unchanged and inactive (page and SQL)
PASS L0006 tracked in at step 20 records ALN-1000 v3; L0001 keeps v2 (page and SQL)
PASS unqualifying SPT-03 refused while L0006 runs there; L0006 tracked out with 1000 (Pass under v3)
PASS History: L0001 shows ALN-1000 v2, L0006 shows ALN-1000 v3 with spec 988–1012
PASS SPT-03 unqualified from step 20 (track-in there then refused) and requalified (SQL)
PASS adding a step with active lots rejected with the R17 message
PASS rename works with lots on the line (history shows the new name), an empty name is refused, name restored
PASS Tools: SPT-03 shows v3 and v2 as separate charts; numbers and yield table equal the views
PASS Lots page WIP chart equals vw_WipByStep: Step 10: 0 waiting, 0 in process, 0 on hold. Step 20: 1 waiting, ...
PASS line emptied (all 6 lots completed); step 60 added with INSPECT-STD v1 active; PRB-01 qualified; completed lots stay completed
PASS no sideways scrolling; no page request left localhost (ignored 383 from the local antivirus); no script errors
App stopped
```

The screenshots (all in `docs/screenshots/`):

| File | What it shows |
|---|---|
| `task-05-operator-view.png` | The whole Master data page as an operator: the amber hint at the top; route with 5 steps; ALN-1000 with v2 Active and v1 with an Activate button; "New version v3" form prefilled 985/992/1000/1008/1015; the grid with "L0004 running" under TRM-01 at step 40. |
| `task-05-operator-refused.png` | Red banner "Only an engineer can change the machine qualification. Switch the role at the top right." The grid is unchanged. |
| `task-05-invalid-limits.png` | As engineer: red banner "The limits must be in this order: LSL ≤ LCL ≤ target ≤ UCL ≤ USL." ALN-1000 still has only v2 and v1. |
| `task-05-v3-created.png` | Green banner "ALN-1000 v3 created. It stays inactive until you activate it." v3 988/994/1000/1006/1012 by eng.tan with an Activate button; v2 still Active; the route table still says ALN-1000 v2. |
| `task-05-v3-active.png` | Green banner about the activation; v3 Active, v2 (985/992/1000/1008/1015, created 19 Dec 05:00) and v1 inactive; the route table says ALN-1000 v3; the form now offers v4 prefilled from v3. |
| `task-05-track-in-v3.png` | Lots page after L0006's track-in at step 20 on SPT-03: the track-out panel shows "SPT-03 · ALN-1000 v3", spec 988–1012 nm, control 994–1006 nm; the route table shows the v3 limits for step 20. |
| `task-05-unqualify-refused.png` | Red banner "Rejected: L0006 is in process on SPT-03 at step 20. Track it out before unqualifying SPT-03." The grid shows "L0006 running" under SPT-03 at step 20, still ticked. |
| `task-05-history-l0001-v2.png` | L0001's history: both step-20 rows say ALN-1000 v2 with spec 985–1015, the track-out by SPT-02 with source Equipment. |
| `task-05-history-l0006-v3.png` | L0006's history: track-in and track-out at step 20 say ALN-1000 v3, 1000 nm, spec 988–1012, Pass. |
| `task-05-unqualified.png` | Green banner "Qualification saved. No longer qualified: SPT-03 for step 20." Step 20 lists only SPT-02; the SPT-03 cell is unticked. |
| `task-05-add-step-rejected.png` | Red banner "Route changes need an empty line in this demo. A real MES uses route versions for this." Still 5 steps. |
| `task-05-tools-v3.png` | Tools for SPT-03: two buttons "Step 20 · ALN-1000 v3" (chosen) and "v2"; chart with USL 1012 / LSL 988, one point L0006; Runs 1, Mean 1000, no std dev, no Cpk. Yield table SPT-03: 2 runs, 100 %. |
| `task-05-tools-v2.png` | The same with v2 chosen: USL 1015 / LSL 985, one point L0002, Mean 1001. |
| `task-05-add-step-ok.png` | After all lots were completed: green banner "Step 60 (Final visual inspection) added with recipe INSPECT-STD v1, which is active at once. ..." Step 60 row says "None yet. Qualify a machine in section 3 ..." in red; INSPECT-STD v1 0/0/0/3/5 Active; the grid has a sixth column "60 · Inspection". |
| `task-05-lots-after-add-step.png` | Lots page: 6 completed, WIP chart with six steps (10–60), route table with "60 · Inspection, PRB-01, 0–5 defects". |

### SQL evidence (taken right after the browser checks, before reseeding)

```
> SELECT v.Version, v.IsActive, v.Lsl, v.Lcl, v.Target, v.Ucl, v.Usl, v.CreatedBy FROM RecipeVersions v JOIN Recipes r ... WHERE r.Name = 'ALN-1000'
1 0 980.0000 990.0000 1000.0000 1010.0000 1020.0000 eng.tan
2 0 985.0000 992.0000 1000.0000 1008.0000 1015.0000 eng.tan
3 1 988.0000 994.0000 1000.0000 1006.0000 1012.0000 eng.tan

> SELECT l.LotNumber, e.Type, e.RecipeName, e.RecipeVersion FROM LotEvents e JOIN Lots l ... WHERE e.RecipeName = 'ALN-1000' AND e.Type IN ('TrackIn','TrackOut')
L0001 TrackIn ALN-1000 2      L0001 TrackOut ALN-1000 2
L0002 TrackIn ALN-1000 2      L0002 TrackOut ALN-1000 2
L0003 TrackIn ALN-1000 2      L0003 TrackOut ALN-1000 2
L0004 TrackIn ALN-1000 2      L0004 TrackOut ALN-1000 2
L0005 TrackIn ALN-1000 3      L0005 TrackOut ALN-1000 3
L0006 TrackIn ALN-1000 3      L0006 TrackOut ALN-1000 3

> SELECT * FROM vw_YieldByTool
MachineCode StepSequence StepName Runs Pass Warning Fail YieldPercent
SPT-01 10 Bottom electrode 6 6 0 0 100.0000
SPT-02 20 Piezo AlN 4 4 0 0 100.0000
SPT-03 20 Piezo AlN 2 2 0 0 100.0000
LTH-01 30 Top electrode 6 6 0 0 100.0000
TRM-01 40 Freq. trimming 6 6 0 0 100.0000
PRB-01 50 Probe test 6 6 0 0 100.0000
PRB-01 60 Inspection 0 0 0 0 NULL

> SELECT * FROM vw_SpcByTool
MachineCode StepSequence RecipeName RecipeVersion Runs Mean StandardDeviation Lsl Usl Cpk
SPT-01 10 MO-BE 1 6 199.9166666666 0.9108603991 190.0000 210.0000 3.629047
SPT-02 20 ALN-1000 2 3 1005.0000000000 1.0000000000 985.0000 1015.0000 3.333333
SPT-02 20 ALN-1000 3 1 1000.0000000000 NULL 988.0000 1012.0000 NULL
SPT-03 20 ALN-1000 2 1 1001.0000000000 NULL 985.0000 1015.0000 NULL
SPT-03 20 ALN-1000 3 1 1000.0000000000 NULL 988.0000 1012.0000 NULL
LTH-01 30 TE-PATTERN 1 6 2.0033333333 0.0103279556 1.9000 2.1000 3.119903
TRM-01 40 TRIM-2600 1 6 2600.0000000000 0.2529822129 2595.0000 2605.0000 6.588078
PRB-01 50 PROBE-STD 1 6 97.0000000000 0.1264911064 90.0000 100.0000 7.905694

> SELECT LotNumber, StepSequence, MachineCode, TrackInEventId, TrackInAt, TrackOutAt, Minutes FROM vw_CycleTime ORDER BY LotNumber, TrackInAt
  (new microsecond view; times are UTC with milliseconds; trimmed)
L0001 10 SPT-01  2 2026-12-18 22:04:00.000 2026-12-18 22:22:00.000   18.0000
L0001 20 SPT-02  4 2026-12-18 22:26:00.000 2026-12-18 22:44:00.000   18.0000
...   (every seeded run: 18.0000)
L0003 30 LTH-01 50 2026-12-19 17:23:14.107 2026-12-19 17:23:14.786    0.0113
L0004 40 TRM-01 37 2026-12-19 00:40:00.000 2026-12-19 17:23:12.318 1003.2053
L0004 50 PRB-01 47 2026-12-19 17:23:12.886 2026-12-19 17:23:13.532    0.0108
L0005 10 SPT-01 44 2026-12-19 17:22:58.865 2026-12-19 17:22:59.412    0.0091
L0006 10 SPT-01 40 2026-12-19 17:22:48.978 2026-12-19 17:22:49.702    0.0121
L0006 20 SPT-03 42 2026-12-19 17:22:50.376 2026-12-19 17:22:55.228    0.0809
...
CycleRows: 30   (5 runs for each of the 6 lots)
```

Checked by hand: L0003 at step 30 ran 0.679 s = 0.0113 minutes; L0006 at step 20 ran 4.852 s = 0.0809;
L0004's step-40 run started at the seeded 08:40 local and was tracked out by the browser check 16 h 43 min
12.318 s later = 1003.2053. With the old `DATEDIFF(SECOND, ...)` view these short runs showed whole
seconds counted as boundaries (0.0167, 0.0500, ...). L0005's refused track-in on the unqualified SPT-03 is
not in the history, so it has no row.

After these checks `MiniMes` was dropped and reseeded on the new migrations (5 lots, 5 steps, 3
migrations, 4 views, `vw_CycleTime` with `DATEDIFF_BIG(MICROSECOND`), and `MiniMes_QueryPlan` stays
dropped. No app, browser or build server I started is left running, and port 5080 is free.
