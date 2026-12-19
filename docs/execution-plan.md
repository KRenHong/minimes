# Execution plan — Tasks 01–08

Written by the `minimes-planner` agent from `CLAUDE.md`, `PLAN.md`, `docs/explain/task-00.md`,
the repo as committed after Task 00, and `docs/ui-prototype.dc.html` where a screen matters.
Task 09 is out of scope.

This file is a plan, not a decision. Everything marked **(proposal)** or listed under
"Open questions" (section 4) needs the owner's yes or no before a developer builds on it.
Line numbers like `PLAN.md:143` refer to `PLAN.md` as it is now.

**State after Task 00:** `MiniMes.slnx`; `src/MiniMes.Web` (Razor Pages template, `net10.0`,
`Program.cs` without `UseHttpsRedirection`, Tabler 1.8.4 in `wwwroot/lib/tabler`, port 5080 in
`Properties/launchSettings.json`, template pages `Index`, `Privacy`, `Error`);
`tests/MiniMes.Tests` (xUnit 2.9.3, VSTest, references the web project, only `UnitTest1.cs`).
No EF Core packages, no connection string, no `Domain/`, `Data/`, `Services/` folders yet.

---

## 0. Conventions used in this plan

### 0.1 Names (proposal, see open question Q3 and Q4)

| Item | Main checkout | Worktree for task NN |
|---|---|---|
| Repo folder | `C:\Users\user\Desktop\project\minimes` | `C:\Users\user\Desktop\project\minimes-wt\task-NN` |
| Branch | `main` | `task/NN-<short-name>` |
| Dev database | `MiniMes` | `MiniMes_wtNN` |
| Test database | `MiniMes_Tests` | `MiniMes_Tests_wtNN` |
| App URL | `http://localhost:5080` | `http://localhost:50NN` with NN = 80 + task number (5085, 5086, ...) |
| Connection string key | `ConnectionStrings:Mes` in `appsettings.Development.json` | overridden by env var `ConnectionStrings__Mes` |
| Test connection | default `MiniMes_Tests` in the test fixture | overridden by env var `MINIMES_TEST_CONNECTION` |

PLAN.md does not name the dev database or the connection string key. `MiniMes` and `Mes` are
proposals (Q4).

### 0.2 Build and test block (every task)

Run from the repo root (or the worktree root). In a worktree, dot-source the worktree's
`wt-env.ps1` first in **the same PowerShell call** (see 2.3): the agents' PowerShell tool does
not keep variables between calls.

```powershell
# worktree only: . .\wt-env.ps1
dotnet build MiniMes.slnx
dotnet test MiniMes.slnx --logger "console;verbosity=normal"
```

Pass: `0 Error(s)`, no new warnings, `Failed: 0`. Stop the app first (`Ctrl+C`): on Windows
a running `MiniMes.Web.exe` locks `bin\Debug\net10.0\MiniMes.Web.dll` and the build fails with
a "file is locked" (MSB3027/MSB3021) error.

### 0.3 SQL preamble (every SQL check)

go-sqlcmd 1.10.0 cannot open `(localdb)\MSSQLLocalDB` by name; it needs the instance's named
pipe, and the pipe name changes every time LocalDB starts (it stops itself when idle). So the
pipe must be read **in the same PowerShell call** as the query, every time:

```powershell
sqllocaldb start MSSQLLocalDB | Out-Null
$line = sqllocaldb info MSSQLLocalDB | Where-Object { $_ -like 'Instance pipe name:*' }
$pipe = $line.Substring($line.IndexOf('np:'))
$db = if ($env:MINIMES_DB) { $env:MINIMES_DB } else { 'MiniMes' }
sqlcmd -S $pipe -E -d $db -Q "SELECT DB_NAME()"
```

Below, "**[SQL]** query" means: this preamble, then `sqlcmd -S $pipe -E -d $db -Q "<query>"`.
For the test database use `-d MiniMes_Tests` (or the worktree's test database). If columns
are too wide to read, check `sqlcmd -?` for the column-width switches before using one.

The app itself is not affected: `Microsoft.Data.SqlClient` understands
`(localdb)\MSSQLLocalDB` directly.

### 0.4 EF Core commands (run from the repo root)

```powershell
dotnet ef migrations add <Name> --project src/MiniMes.Web --output-dir Data/Migrations
dotnet ef database update --project src/MiniMes.Web
dotnet ef migrations list --project src/MiniMes.Web
dotnet ef migrations remove --project src/MiniMes.Web   # only for a migration not yet merged to main
```

Always pass `--output-dir Data/Migrations` so migrations land where `PLAN.md:79` wants them,
not in the default `Migrations/` folder. `dotnet ef` reads the connection string through
`Program.cs`, so `ConnectionStrings__Mes` from `wt-env.ps1` decides which database it touches.
If unsure which database a command will hit, pass `--connection "<string>"` explicitly (check
`dotnet ef database update --help` for the option first).

---

## 1. Task plans

Every task ends with: build and test block (0.2), the task's own checks, `docs/explain/task-NN.md`
(five sections from CLAUDE.md), and **one** commit `Task NN: <summary>`. These two items are
not repeated in each file list.

### Task 01 — Data model, migration, seed

**Depends on:** Task 00 (solution, web project, LocalDB). Nothing else.

**Rule IDs:** enforced in the schema: R7 (`RowVersion` concurrency token), R15 (check
constraint on limits; filtered unique index "one active version per recipe"), R16
(`EquipmentQualifications` composite key), R10/R11 (filtered unique index "one Pending
request per lot"), R8 (append-only tables: no update or delete code is written). The seed data
reflects R1–R5 outcomes but does not enforce them.

**Files**

| Path | New / changed | What |
|---|---|---|
| `src/MiniMes.Web/MiniMes.Web.csproj` | changed | `Microsoft.EntityFrameworkCore.SqlServer` and `Microsoft.EntityFrameworkCore.Design` (PrivateAssets all), both the latest **10.0.x** patch. The global `dotnet-ef` tool is 10.0.16; keep packages on the 10.0 line. Check nuget.org or `dotnet package search` for the current 10.0.x patch; do not pick a number from memory. |
| `src/MiniMes.Web/Domain/Product.cs`, `Route.cs`, `RouteStep.cs`, `Recipe.cs`, `RecipeVersion.cs`, `Equipment.cs`, `EquipmentQualification.cs`, `EquipmentEvent.cs`, `EquipmentMessage.cs`, `Lot.cs`, `LotEvent.cs`, `DispositionRequest.cs` | new | One entity per file, columns per `PLAN.md` section 4. Properties only in this task; behaviour comes in Task 02. |
| `src/MiniMes.Web/Domain/LotStatus.cs`, `HoldKind.cs`, `LotEventType.cs`, `MeasurementResult.cs`, `EventSource.cs`, `DispositionAction.cs`, `RequestStatus.cs`, `MessageDirection.cs` | new | Enums from `PLAN.md:115-124`. |
| `src/MiniMes.Web/Domain/EquipmentEventType.cs` | new **(proposal, Q12)** | `Blocked, Cleared, Alarm` (`PLAN.md:109`); missing from the enum list. |
| `src/MiniMes.Web/Data/MesDbContext.cs` | new | DbSets named like the tables in section 4 (`Equipment` stays singular). `ConfigureConventions`: all `decimal` → `decimal(18,4)`, every enum → string, max length 30. `OnModelCreating`: unique indexes, two filtered unique indexes, the check constraint, the composite key, `RowVersion` as rowversion, `DeleteBehavior.Restrict` on every foreign key, max lengths on indexed strings (Q11). Check each API name in the installed EF Core 10 package. |
| `src/MiniMes.Web/Data/SeedData.cs` | new | Seeds section 6 when `Products` is empty. Takes the local "seed date" as a parameter so tests can pass a fixed date (Q8). |
| `src/MiniMes.Web/Data/Migrations/<timestamp>_InitialCreate.cs`, `.Designer.cs`, `MesDbContextModelSnapshot.cs` | new (generated) | Never edited by hand in this task. |
| `src/MiniMes.Web/Program.cs` | changed | `AddDbContext<MesDbContext>(... UseSqlServer(...))`; after `builder.Build()`: a scope, `Database.MigrateAsync()`, then `SeedData`. Keep this **after** `Build()` so `dotnet ef` (which stops the host at `Build()`) never migrates or seeds by accident. |
| `src/MiniMes.Web/appsettings.Development.json` | changed | `ConnectionStrings:Mes` = LocalDB, database `MiniMes`, Windows authentication. Add `TrustServerCertificate=True` only if the first connection fails with a certificate error. |

**Steps**

1. Add the two EF Core packages (10.0.x). `dotnet build`.
2. Write the enums, then the entities (navigation properties both ways where the pages will
   need them, e.g. `Lot.Events`, `Recipe.Versions`). Nullable reference types on: mark truly
   optional columns `?` (`Lot.CurrentStepId`, `CurrentEquipmentId`, `CurrentRecipeVersionId`,
   `HoldReason`, `LotEvent.Measurement`, `DispositionRequest.DecidedBy/DecidedAt`, ...).
3. Write `MesDbContext` with conventions and the explicit configuration listed above.
   Filter SQL for the two filtered indexes: `[IsActive] = 1` and `[Status] = N'Pending'`
   (enum stored as string).
4. Add the connection string; register the DbContext in `Program.cs`.
5. `dotnet ef migrations add InitialCreate --project src/MiniMes.Web --output-dir Data/Migrations`.
6. **Read the generated migration**: no `Cascade` anywhere, `decimal(18,4)`, `nvarchar(30)` for
   enums, the check constraint, both filters, `rowversion`, composite PK. Fix the model and
   regenerate (`migrations remove` + `add`) rather than editing the migration.
7. `dotnet ef database update --project src/MiniMes.Web`.
8. Write `SeedData` (all rows from section 6, including the inactive ALN-1000 v1, the
   `TrackIn`/`TrackOut`/`Completed` events with copied recipe name, version and four limits,
   and S2F41/S2F42/S6F11/S6F12 rows for each seeded SPT-02 run). Timestamps: local seed date
   + clock time, converted with `TimeZoneInfo` to UTC. Follow the prototype's timing: each
   step's track-in is 4 min after the previous event, its track-out 18 min after the track-in;
   L0004's step-40 track-in is the fixed 08:40 (Q9).
9. Call `MigrateAsync` + seed at startup. `dotnet run`, stop it, run the checks.

**Checks (PowerShell)**

```powershell
dotnet ef migrations list --project src/MiniMes.Web      # InitialCreate, without "(Pending)"
```

[SQL] five steps with active version and limits:
```sql
SELECT s.Sequence, s.Name, r.Name AS Recipe, v.Version, v.Lsl, v.Lcl, v.Target, v.Ucl, v.Usl
FROM RouteSteps s JOIN Recipes r ON r.RouteStepId = s.Id
JOIN RecipeVersions v ON v.RecipeId = r.Id AND v.IsActive = 1
ORDER BY s.Sequence
```
[SQL] ALN-1000 versions:
```sql
SELECT r.Name, v.Version, v.IsActive, v.Lsl, v.Lcl, v.Target, v.Ucl, v.Usl
FROM RecipeVersions v JOIN Recipes r ON r.Id = v.RecipeId
WHERE r.Name = 'ALN-1000' ORDER BY v.Version
```
[SQL] qualification pairs:
```sql
SELECT s.Sequence, e.Code FROM EquipmentQualifications q
JOIN Equipment e ON e.Id = q.EquipmentId JOIN RouteSteps s ON s.Id = q.RouteStepId
ORDER BY s.Sequence, e.Code
```
[SQL] five lots:
```sql
SELECT l.LotNumber, l.WaferCount, l.Status, s.Sequence AS CurrentStep
FROM Lots l LEFT JOIN RouteSteps s ON s.Id = l.CurrentStepId ORDER BY l.LotNumber
```
[SQL] check constraint must fail (expected: "conflicted with the CHECK constraint"):
```sql
INSERT INTO RecipeVersions (RecipeId, Version, Parameters, MeasurementName, Unit,
  Lsl, Lcl, Target, Ucl, Usl, IsActive, CreatedAt, CreatedBy)
SELECT r.Id, 99, '', 'AlN thickness', 'nm', 1020, 992, 1000, 1008, 985, 0, SYSUTCDATETIME(), 'check'
FROM Recipes r WHERE r.Name = 'ALN-1000'
```
[SQL] filtered unique index must fail (expected: "Cannot insert duplicate key row ... unique index"):
```sql
UPDATE v SET IsActive = 1 FROM RecipeVersions v JOIN Recipes r ON r.Id = v.RecipeId
WHERE r.Name = 'ALN-1000' AND v.Version = 1
```
Adjust column names if the entity uses different ones; both statements must change nothing.

**Task risks:** see 3.1 (first migration sets the chain everyone builds on), Q11 (string
lengths: a unique index on `nvarchar(max)` fails), 3.5 (`Route` and `Equipment` name clashes
show up here first).

---

### Task 02 — Domain rules + tests

**Depends on:** Task 01 — the methods go on the entity classes created there (`Domain/Lot.cs`,
`RecipeVersion.cs`, `Equipment.cs`, ...). Same files, so it cannot run in parallel with 01.

**Rule IDs:** R1, R2, R3, R4, R5, R6, R15 (enforced and tested). R3's "operator cannot enter
a measurement on a simulated machine" is **deferred to Task 06** (Q6).

**Files**

| Path | New / changed | What |
|---|---|---|
| `src/MiniMes.Web/Domain/DomainException.cs` | new | Carries the exact user message. |
| `src/MiniMes.Web/Domain/MeasurementClassifier.cs` | new (name is a proposal) | R3: outside `[Lsl, Usl]` → Fail, outside `[Lcl, Ucl]` → Warning, else Pass. Section 3 lists "measurement classification" as its own item in `Domain/`. |
| `src/MiniMes.Web/Domain/Lot.cs` | changed | `Create` (R1), `TrackIn` (R2), `TrackOut` (R3–R5), containment hold (R5), `Release` / `Rework` / `Scrap` (R6). Each method takes what it needs as parameters (steps of the route, the active recipe version, the machine, the user, the source, `DateTime utcNow`), changes state and adds `LotEvent`s. No EF calls. |
| `src/MiniMes.Web/Domain/Equipment.cs` | changed | `Block(...)` for R5: `NeedsCheck = true` + `EquipmentEvent` Blocked. |
| `src/MiniMes.Web/Domain/RecipeVersion.cs` | changed | R15: create the next version (copy, `Version = max + 1`, new limits, inactive); limit validation `Lsl <= Lcl <= Target <= Ucl <= Usl` with a clear message. |
| `src/MiniMes.Web/Domain/Recipe.cs` | changed | R15: `Activate(version)` deactivates the current one. |
| `tests/MiniMes.Tests/LotRulesTests.cs` | new | Every test listed in `PLAN.md:417-421` except the two recipe ones. Names show the rule: `R2_TrackIn_HigherStep_IsRejectedAsSkip`. |
| `tests/MiniMes.Tests/RecipeVersionTests.cs` | new | "new version copies and increments", "invalid limits rejected", "activating deactivates the previous". |
| `tests/MiniMes.Tests/UnitTest1.cs` | deleted **(needs owner's OK, Q7)** | Empty template test. |

**Steps**

1. Write `DomainException` and `MeasurementClassifier` + tests for exact boundaries
   (value == Lsl, == Lcl, == Ucl, == Usl).
2. R1 `Lot.Create`, then R2 `TrackIn`: order of checks as in the prototype — status
   (OnHold / Completed / Scrapped / InProcess), then repeat vs skip, then qualification, then
   `NeedsCheck`. Sets `InProcess`, `CurrentEquipmentId`, `CurrentRecipeVersionId` = the active
   version passed in; event `TrackIn` with recipe name and version.
3. R3–R5 `TrackOut`: limits from the version the lot started with (the caller passes the
   lot's `CurrentRecipeVersion`, not the active one); event copies measurement, result, recipe
   name/version and four limits; Pass/Warning advance or complete (event `Completed`, user
   `system`, source `System`); Fail holds at the same step (event `Hold`, user `system`).
4. R5 containment as a method that a single other lot can be asked to apply: it holds the lot
   only if it is `Waiting`/`InProcess` and has a `TrackOut` on that machine in its own events.
   This keeps "containment holds only active lots that ran on the machine" testable without a
   database (the service will load candidates with their events).
5. R6 `Release` / `Rework` / `Scrap` with reason required, engineer-only checked in the
   service (Task 03/04), not here.
6. R15 on `RecipeVersion` / `Recipe`.
7. Write the tests listed in `PLAN.md:415-421`, one or more per rule, plain arrange/act/assert,
   `decimal` literals (`1030m`). Delete `UnitTest1.cs` only if the owner agrees (Q7).

**Messages:** PLAN.md asks for "the exact user messages" (`PLAN.md:413-414`) but only R7 and
R17 give exact text. Use the prototype's texts (`docs/ui-prototype.dc.html`, `doTrackIn`,
`doTrackOut`, `applyDisp`, `confirmDisp`) as the source until the owner decides (Q5).

**Checks (PowerShell)**

```powershell
dotnet build MiniMes.slnx
dotnet test MiniMes.slnx --logger "console;verbosity=normal"   # lists every test name
```

**Task risks:** tests that need a "route" will repeat setup code; a small plain static
test-data class (one class, one file) is acceptable, a builder framework is not. Do not put
EF `Include` logic into the domain.

---

### Task 03 — LotService, layout, Lots page

**Depends on:** Task 01 (`MesDbContext`, seed data incl. the active recipe versions) and Task 02
(`Lot.TrackIn`/`TrackOut`, `DomainException`). The track-in reads the step's active version from
the seeded `RecipeVersions` (Task 01), not from Task 05 (Q2).

**Rule IDs:** R1–R5 (through the service), R7 (one `SaveChanges` per action; the
concurrency message is wired here, tested in Task 04), R9 (role check in the service).

**Files**

| Path | New / changed | What |
|---|---|---|
| `src/MiniMes.Web/Services/LotService.cs` | new | Load → call domain → one `SaveChangesAsync`. Methods: create lot (R1, next `L` + 4 digits), track in (R2, loads the step's active `RecipeVersion`), track out (R3–R5 incl. containment candidates + machine block), read methods for the Lots page. Catches `DbUpdateConcurrencyException` → R7 message. Role check per method (R9). |
| `src/MiniMes.Web/Services/CurrentUser.cs` | new | Reads the role cookie (`op.lim` Operator / `eng.tan` Engineer). |
| `src/MiniMes.Web/Services/UserRole.cs` | new **(proposal, Q13)** | `Operator, Engineer` (+ how the machine and the AI are represented). |
| `src/MiniMes.Web/Pages/Shared/_Layout.cshtml` | changed (rewritten) | Dark sidebar (Lots, Holds + badge, Lot history, Tools & SPC + badge, Equipment, Master data), header with title, role switch, clock, one `TempData` banner. Badge counts need data on every page (Q16). |
| `src/MiniMes.Web/Pages/Shared/_Layout.cshtml.css` | changed or deleted | Template's scoped CSS; remove what the new layout does not use. |
| `src/MiniMes.Web/Pages/SwitchRole.cshtml` + `.cshtml.cs` | new **(proposal, Q14)** | POST sets the role cookie, redirects back. |
| `src/MiniMes.Web/Pages/Lots/Index.cshtml` + `.cshtml.cs` | new | Table with status chips and status-dependent actions, new-lot form, track-in panel (all steps, all machines in the dropdowns), track-out panel (spec + control limits, recipe name + version of the lot's `CurrentRecipeVersionId`, measurement input), read-only route table. PRG with `TempData`. |
| `src/MiniMes.Web/Pages/Holds/Index`, `History/Index`, `Tools/Index`, `Equipment/Index`, `MasterData/Index` (`.cshtml` + `.cshtml.cs`) | new (placeholders) | So no sidebar link is a 404. PLAN only mentions Equipment and Master data placeholders (Q15). |
| `src/MiniMes.Web/Pages/Index.cshtml` + `.cshtml.cs` | changed **(proposal, Q15)** | Redirect `/` to `/Lots`. |
| `src/MiniMes.Web/Pages/Privacy.cshtml` + `.cshtml.cs` | deleted **(proposal, Q15)** | Template page not in PLAN. |
| `src/MiniMes.Web/Program.cs` | changed | `AddScoped<LotService>()`, `AddScoped<CurrentUser>()`, `AddHttpContextAccessor()`. |
| `src/MiniMes.Web/wwwroot/css/site.css` | changed | Status and result chip colours from `PLAN.md:272-274`. |

**Steps**

1. `CurrentUser` + role switch; default role when there is no cookie: Operator (Q13).
2. `LotService` with an explicit actor (user name, role, source) on every write method, so the
   same method later serves the web (cookie), the equipment handler (`SPT-02`, `Equipment`) and
   MCP (`ai-assistant`, `Mcp`) (Q13). Pages pass the actor built from `CurrentUser`.
3. Layout and banner. Placeholder pages.
4. Lots page: table and new-lot form; then the track-in panel; then the track-out panel.
5. Route table (read-only).
6. Until Task 06, SPT-02 behaves like a normal machine: manual track-out allowed (`PLAN.md:431-432`).

**Checks (PowerShell + browser)**

```powershell
dotnet run --project src/MiniMes.Web          # worktree: -- --urls "http://localhost:$env:MINIMES_PORT"
```

| Browser action at `http://localhost:5080/Lots` | Expected |
|---|---|
| Create a lot with 25 wafers | green banner, new lot `L0006` Waiting at 10 |
| Track in L0006 at 10 on SPT-01, track out 201 | Pass, Waiting at 20 |
| Track in L0006 at step 30 | red banner: skip message |
| Track in L0006 at 20 on LTH-01 | red banner: not-qualified message |
| Track in L0006 at 20 on SPT-03, track out 1030 | red banner: out of spec, L0006 On hold, SPT-03 blocked (no containment: only completed L0002 ran on SPT-03) |

[SQL] evidence:
```sql
SELECT e.Timestamp, e.Type, e.UserName, e.Source, e.RecipeName, e.RecipeVersion, e.Measurement, e.Result
FROM LotEvents e JOIN Lots l ON l.Id = e.LotId WHERE l.LotNumber = 'L0006' ORDER BY e.Id
```
Use SPT-03, not SPT-02, for the 1030 check: on SPT-02 it would contain L0003/L0004 and leave
the dev database in the demo's "after step 4" state. Reset the dev database before Task 04
(Q19).

**Task risks:** the layout is the most-shared view file (3.2). The R9 design (actor
parameter) is hard to change later; settle Q13 before starting.

---

### Task 04 — Holds, History, Tools & SPC, charts → `git tag demo-v1`

**Depends on:** Task 03 (layout, `LotService`, `CurrentUser`, Lots page, placeholder pages).

**Rule IDs:** R6, R7 (concurrency test), R8 (history is read-only), R9, R11, R12, R4 (Warning
shown as control-limit alert), R5 (completed lots to review). R10: only the Development-only
"Simulate AI request" button (Q17).

**Files**

| Path | New / changed | What |
|---|---|---|
| `src/MiniMes.Web/Services/LotService.cs` | changed | Disposition (R6, closes pending request — Q18), approve / reject request (R11), clear equipment (R12), "simulate AI request" (Development only), queries for holds. |
| `src/MiniMes.Web/Services/ReportingService.cs` | new **(proposal, Q20)** | KPIs, the three charts, yield by machine, control chart data, Cpk (≥ 2 runs), completed lots to review, control-limit warnings. LINQ for now; Task 05 switches to the views. |
| `src/MiniMes.Web/Domain/DispositionRequest.cs` | changed | Approve / reject (R11). |
| `src/MiniMes.Web/Domain/Equipment.cs` | changed | `Clear(comment)` (R12). |
| `src/MiniMes.Web/Pages/Holds/Index.cshtml` + `.cs` | changed | Held-lot cards, AI requests list, disposition panel (Rework only when allowed). |
| `src/MiniMes.Web/Pages/History/Index.cshtml` + `.cs` | changed | `@page "{lotNumber?}"`, lot picker, summary, full event table with source chips. |
| `src/MiniMes.Web/Pages/Tools/Index.cshtml` + `.cs` | changed | Blocked banners with reason, "Mark tool checked", review list, warnings, yield table, inline-SVG control chart + runs / mean / std dev / Cpk. |
| `src/MiniMes.Web/Pages/Lots/Index.cshtml` + `.cs` | changed | Four KPI cards, three server-side inline-SVG charts. |
| `src/MiniMes.Web/Pages/Shared/_<Chart>.cshtml` partials | new (optional) | Only if the SVG markup would otherwise be repeated. |
| `src/MiniMes.Web/Pages/Shared/_Layout.cshtml` | changed | Real badge counts if Task 03 left them static. |
| `src/MiniMes.Web/Program.cs` | changed | `AddScoped<ReportingService>()`. |
| `src/MiniMes.Web/wwwroot/css/site.css` | changed | Final Tabler polish. |
| `tests/MiniMes.Tests/MesTestDatabase.cs` | new **(proposal, Q1)** | Fixture: drops and migrates the test database once per run, resets data per test. |
| `tests/MiniMes.Tests/DatabaseCollection.cs` | new **(proposal, Q1)** | xUnit collection definition so all database tests run one after another. |
| `tests/MiniMes.Tests/LotServiceTests.cs` | new | R7 concurrency test from `PLAN.md:441-443`; also R6, R9, R11, R12 through the service. |

**Steps**

1. Test fixture first (Q1), and the R7 test: two `MesDbContext` instances on `MiniMes_Tests`,
   load the same lot, save one change, second save → R7 message.
2. Service methods R6, R11, R12 + tests.
3. Holds page, History page, Tools page.
4. `ReportingService` + KPI cards + charts.
5. Styling pass.
6. Owner: run the demo flow with Wi-Fi off; then `git tag demo-v1`.

**Checks (PowerShell + browser)**

```powershell
dotnet test MiniMes.slnx --filter "FullyQualifiedName~LotServiceTests" --logger "console;verbosity=normal"
```
[SQL, `-d MiniMes_Tests`] after the run, the test database exists and is migrated:
```sql
SELECT MigrationId FROM __EFMigrationsHistory
```
Browser, **Wi-Fi off (owner switches it off; disabling adapters needs admin)**: demo flow 1
(create, track in/out at 10), 2 (step 30 rejected), 5 with a manual 1030 at step 20 on
SPT-02 → L0003/L0004 contained → engineer reworks the failed lot → History shows the chain
with source `Web` (source `Equipment` only arrives in Task 06; Q6). Then:
```powershell
git tag demo-v1
git tag --list
```

**Task risks:** the biggest task before 05/06; it changes `LotService`, Lots page and the layout,
so nothing can run beside it (2.1). Database tests start here: settle Q1 and Q10 first.

---

### Task 05 — Master data screen + SQL views

**Depends on:** Task 01 (model), Task 03 (layout, `CurrentUser`, R9 pattern, Master data
placeholder), Task 04 (Tools page and `ReportingService`, which this task switches to the views;
`LotService` track-in that must pick up v3). Can run **in parallel with Task 06** (2.2).

**Rule IDs:** R15, R16, R17, R9; the views report R3/R4/R5 outcomes.

**Files**

| Path | New / changed | What |
|---|---|---|
| `src/MiniMes.Web/Services/MasterDataService.cs` | new | Route (add step, rename step — R17), recipe versions (new version, activate — R15), qualification grid save (R16). Engineer-only (R9). Read methods (used by MCP in Task 07). |
| `src/MiniMes.Web/Domain/Route.cs`, `RouteStep.cs`, `Recipe.cs`, `EquipmentQualification.cs` | changed as needed | R16/R17 checks that do not need EF. |
| `src/MiniMes.Web/Pages/MasterData/Index.cshtml` + `.cs` | changed | Three sections per `PLAN.md:265-270`; operators view only. |
| `src/MiniMes.Web/Data/Views/WipByStep.cs`, `YieldByTool.cs`, `CycleTime.cs`, `SpcByTool.cs` | new (names are proposals) | Keyless entities, `HasNoKey().ToView("vw_...")`. |
| `src/MiniMes.Web/Data/MesDbContext.cs` | changed | DbSets for the four views; the three indexes (`IncludeProperties` for the included columns — check the SQL Server API in the installed package). |
| `src/MiniMes.Web/Data/Migrations/<ts>_AddReportingViews.cs` (+ Designer) | new | Generated CreateIndex calls + hand-written `migrationBuilder.Sql(...)` for the four views in `Up`, `DROP VIEW` in `Down`. |
| `src/MiniMes.Web/Data/Migrations/<ts>_AddLotEventsEquipmentIndex.cs` (+ Designer) | new **(proposal, Q22)** | The "second index" alone, so `docs/query-plan.md` can measure before/after. |
| `src/MiniMes.Web/Data/Migrations/MesDbContextModelSnapshot.cs` | changed (generated) | |
| `src/MiniMes.Web/Services/ReportingService.cs` | changed | Reads the views. |
| `src/MiniMes.Web/Pages/Tools/Index.cshtml.cs` | changed | Uses the view-backed `ReportingService` methods. |
| `src/MiniMes.Web/Program.cs` | changed | `AddScoped<MasterDataService>()`. |
| `tests/MiniMes.Tests/MasterDataServiceTests.cs` | new **(proposal, Q21)** | R15 (activation in one transaction), R16, R17 (both the reject and the success path). |
| `docs/query-plan.md` | new | Query on `vw_SpcByTool`, `SET STATISTICS IO ON`, logical reads before/after, two sentences. |

**Steps**

1. `MasterDataService` + domain checks + tests. R15 activation: deactivate the old version and
   activate the new one so the filtered unique index never sees two active rows (3.6).
2. Master data page.
3. Keyless view classes + `ToView` + the first and third index.
   `dotnet ef migrations add AddReportingViews --project src/MiniMes.Web --output-dir Data/Migrations`.
   Check the generated file does **not** create tables for the views. Add one
   `migrationBuilder.Sql("CREATE OR ALTER VIEW ...")` per view (one view per call: `CREATE VIEW`
   must be alone in its batch) and the matching `DROP VIEW` in `Down`.
   `dotnet ef database update --project src/MiniMes.Web`.
4. Measure "before" (query below). Add the `LotEvents (EquipmentId, Type, Timestamp)` index,
   `dotnet ef migrations add AddLotEventsEquipmentIndex ...`, `database update`, measure "after".
   Write `docs/query-plan.md` (Q22: with ~60 seeded events the numbers may be equal).
5. Switch `ReportingService` and the Tools page to the views. Same numbers as before on the page.
6. Run the checks.

**Checks (PowerShell + browser)**

Browser (Engineer): create ALN-1000 v3 (988 / 994 / 1000 / 1006 / 1012), activate it; create a
lot and track it in at step 20 (on SPT-03; or on SPT-02 if Task 06 is not merged); try invalid
limits (rejected); unqualify SPT-03 from step 20, then requalify; try adding a step (R17 message).

[SQL] v2 unchanged and inactive, v3 active:
```sql
SELECT v.Version, v.IsActive, v.Lsl, v.Lcl, v.Target, v.Ucl, v.Usl, v.CreatedBy, v.CreatedAt
FROM RecipeVersions v JOIN Recipes r ON r.Id = v.RecipeId WHERE r.Name = 'ALN-1000' ORDER BY v.Version
```
[SQL] the new lot records v3, L0001 still shows v2:
```sql
SELECT l.LotNumber, e.Type, e.RecipeName, e.RecipeVersion FROM LotEvents e JOIN Lots l ON l.Id = e.LotId
WHERE e.RecipeName = 'ALN-1000' AND e.Type IN ('TrackIn','TrackOut') ORDER BY l.LotNumber, e.Id
```
[SQL] views:
```sql
SELECT * FROM vw_YieldByTool; SELECT * FROM vw_SpcByTool; SELECT * FROM vw_CycleTime;
```
[SQL] query plan (run before and after the second index):
```sql
SET STATISTICS IO ON; SELECT * FROM vw_SpcByTool WHERE Machine = 'SPT-02';
```
(use the view's real column name for the machine).
```powershell
dotnet ef migrations list --project src/MiniMes.Web   # InitialCreate, AddReportingViews, AddLotEventsEquipmentIndex
```

**Task risks:** owns the only migration after Task 01 (3.1); `vw_SpcByTool` with mixed limits
after v3 (Q23); a test database created with `EnsureCreated` would miss the views (Q1).

---

### Task 06 — Simulated machine (SECS/GEM style)

**Depends on:** Task 01 (`EquipmentMessages`, `SPT-02.IsSimulated`), Task 03 (`LotService`,
Lots page), Task 04 (History page for the `Equipment` source chip, Holds page for demo step 5,
the test fixture). Can run **in parallel with Task 05** (2.2) **only if it adds no migration**.

**Rule IDs:** R13, R14, R3 (source `Equipment`, user = machine code, no manual entry on a
simulated machine — Q6), R2 ("if the machine `IsSimulated`, R13 starts"), R7 (the S2F41 row and
the S6F11 row saved in the same `SaveChanges` as the state change they belong to), R8 (messages
append-only), R9 (simulator settings and alarms engineer-only).

**Files**

| Path | New / changed | What |
|---|---|---|
| `src/MiniMes.Web/Equipment/SecsMessage.cs` | new | Record per `PLAN.md:297`. |
| `src/MiniMes.Web/Equipment/IEquipmentGateway.cs` | new | `SendAsync` + machine→MES stream. |
| `src/MiniMes.Web/Equipment/SimulatedEquipmentGateway.cs` | new | Two `Channel<SecsMessage>` queues. |
| `src/MiniMes.Web/Equipment/SimulatorState.cs` | new | Singleton: next-result setting, pending runs, seeded `Random`. |
| `src/MiniMes.Web/Equipment/SimulatedResult.cs` | new | `Normal, Drift, OutOfSpec` (not stored). |
| `src/MiniMes.Web/Equipment/EquipmentSimulator.cs` | new | `BackgroundService`: S2F41 → S2F42, wait, S6F11; S5F1 on request. |
| `src/MiniMes.Web/Equipment/EquipmentMessageHandler.cs` | new | `BackgroundService`, one DI scope per message, logs, replies S6F12/S5F2, calls `LotService`. |
| `src/MiniMes.Web/Equipment/SimulatorOptions.cs` | new **(proposal, Q24)** | Run delay (5 s; short in tests). |
| `src/MiniMes.Web/Services/LotService.cs` | changed | Track-in on a simulated machine logs S2F41 in the same save, then sends it; track-out from S6F11 (source `Equipment`); R14 alarm handling; late S6F11 logged, no change. |
| `src/MiniMes.Web/Domain/Lot.cs` | changed | Hold for `EquipmentAlarm` (R14); reject manual measurement on a simulated machine (R3, Q6). |
| `src/MiniMes.Web/Domain/Equipment.cs` | changed | Alarm: `NeedsCheck = true` + `EquipmentEvent` Alarm. |
| `src/MiniMes.Web/Pages/Equipment/Index.cshtml` + `.cs` | changed | Machine cards, SPT-02 controls (engineer only), message log newest first, refresh every 2 s. |
| `src/MiniMes.Web/Pages/Lots/Index.cshtml` + `.cs` | changed | "Waiting for SPT-02 to report (S6F11)…", no input; refresh every 2 s while a lot is InProcess on a simulated machine. |
| `src/MiniMes.Web/Pages/History/Index.cshtml` | changed | `Equipment` source chip colour. |
| `src/MiniMes.Web/wwwroot/css/site.css` | changed | Chip colour. |
| `src/MiniMes.Web/Program.cs` | changed | Singletons (gateway, state), two `AddHostedService`, options. |
| `src/MiniMes.Web/appsettings.json` | changed (proposal) | Simulator delay. |
| `tests/MiniMes.Tests/EquipmentFlowTests.cs` | new | Normal, OutOfSpec, alarm-during-run, message order (`PLAN.md:463-466`). How the test hosts the services: Q25. |

**Steps**

1. Message record, gateway interface, simulated gateway, state, options.
2. Simulator background service; handler background service with `IServiceScopeFactory`.
3. `LotService` changes (R13 send after commit; R3 from S6F11; R14). Domain changes + unit tests.
4. `EquipmentFlowTests` with a short delay.
5. Equipment page; Lots page changes; History chip.
6. Glossary in `docs/explain/task-06.md` (`PLAN.md:314-316`).
7. Confirm no model change: `git diff --stat main -- src/MiniMes.Web/Data` shows nothing, and
   `dotnet ef migrations has-pending-model-changes --project src/MiniMes.Web` reports no changes
   (check the command exists with `dotnet ef migrations --help` first). If the model really must
   change, stop: Task 06 then has to wait for Task 05 to merge (2.4).

**Checks (PowerShell + browser)**

```powershell
dotnet test MiniMes.slnx --filter "FullyQualifiedName~EquipmentFlowTests" --logger "console;verbosity=normal"
```
Browser: Equipment page → SPT-02 next result "Out of spec" → track in the demo lot at step 20 on
SPT-02 → message log S2F41, S2F42, about 5 s later S6F11, S6F12 → lot on hold, L0003/L0004
contained, SPT-02 blocked. Then: clear SPT-02, start another run, "Send alarm (S5F1)" while it
runs → lot held `EquipmentAlarm`, late S6F11 logged, lot unchanged. Owner: repeat with Wi-Fi off.

[SQL] message order:
```sql
SELECT TOP 12 m.Id, m.Timestamp, m.Direction, m.Stream, m.[Function], m.Name, m.LotId, m.Body
FROM EquipmentMessages m JOIN Equipment e ON e.Id = m.EquipmentId WHERE e.Code = 'SPT-02' ORDER BY m.Id DESC
```
(`Function` is bracketed because it is a reserved word in T-SQL.)

**Task risks:** background services + scoped DbContext (one scope per message); a crash in a
`BackgroundService` stops it silently unless caught and logged; tests with real delays are slow
and flaky (use the short delay); `Equipment` namespace vs `Equipment` entity (3.5).

---

### Task 07 — MCP tools → `git tag demo-v2`

**Depends on:** Task 04 (Holds request UI; the "Simulate AI request" button to remove),
Task 05 (`MasterDataService` reads for `get_step_spec` and the resource; view-backed
`ReportingService` for SPC and yield), Task 06 (`EquipmentMessages`, alarms, blocked reason for
`get_equipment_status`). Must start after **both** 05 and 06 are merged.

**Rule IDs:** R10 (enforced and tested), R11 (approving MCP requests), R8, R9.

**Files**

| Path | New / changed | What |
|---|---|---|
| `src/MiniMes.Web/MiniMes.Web.csproj` | changed | `ModelContextProtocol.AspNetCore`, latest **stable** version that supports net10.0 (check nuget.org; needs internet once for restore). |
| `src/MiniMes.Web/Mcp/LotTools.cs` | new | 7 read tools + `hold_lot`. |
| `src/MiniMes.Web/Mcp/DispositionTools.cs` | new | `request_disposition`. |
| `src/MiniMes.Web/Mcp/MesResources.cs` | new | `mes://route/BAW-2600A`. |
| `src/MiniMes.Web/Mcp/MesPrompts.cs` | new | `investigate_hold(lotNumber)`. |
| `src/MiniMes.Web/Mcp/<Name>Dto.cs` | new (location is a proposal, Q27) | Small typed result records, one per file. |
| `src/MiniMes.Web/Services/LotService.cs`, `ReportingService.cs`, `MasterDataService.cs` | changed | Read methods the tools need (capped at 50 rows); manual hold and request creation with user `ai-assistant`, source `Mcp`. |
| `src/MiniMes.Web/Domain/Lot.cs`, `DispositionRequest.cs` | changed | Manual hold (R10; allowed states Q28), request creation. |
| `src/MiniMes.Web/Pages/Holds/Index.cshtml` + `.cs` | changed | Remove the "Simulate AI request" button and its handler. |
| `src/MiniMes.Web/Program.cs` | changed | `AddMcpServer().WithHttpTransport().WithToolsFromAssembly()` + resources/prompts; `app.MapMcp("/mcp")`. Verify every method name in the installed package. |
| `tests/MiniMes.Tests/McpToolsTests.cs` or additions to `LotServiceTests.cs` | new/changed (Q21) | R10: MCP cannot release/track/scrap; manual hold and request work. |

**Steps**

1. Add the package; read its API (attribute names for tools, read-only/destructive hints,
   resources, prompts) from the installed assembly or official docs.
2. Service read methods + DTOs; then the tools; then the resource and the prompt.
3. Write tools + R10 tests. Remove the simulate button.
4. Inspector + Claude Code checks. Full demo flow. `git tag demo-v2`.

**Checks (PowerShell)**

```powershell
dotnet run --project src/MiniMes.Web
# second terminal:
npx @modelcontextprotocol/inspector          # connect to http://localhost:5080/mcp (needs internet on first npx download)
claude mcp add --transport http minimes http://localhost:5080/mcp   # check `claude mcp add --help` for scope first
```
Owner in Claude Code: "Which lots are on hold?", "Is SPT-02 the problem?", then the release
request (Q26: "Release L0006" fails if L0006 is not on hold). [SQL] the request:
```sql
SELECT r.Id, l.LotNumber, r.RequestedAction, r.Status, r.RequestedBy, r.Source FROM DispositionRequests r
JOIN Lots l ON l.Id = r.LotId ORDER BY r.Id DESC
```
Full demo flow 1–7; `git tag demo-v2`.

**Task risks:** the MCP SDK API changes between versions (never guess); `WithToolsFromAssembly`
picks up every tool class in the assembly; tool calls run in a request scope — confirm the
scoped services resolve.

---

### Task 08 — Demo readiness

**Depends on:** Task 07 (full feature set, README must describe MCP) and Task 06 (simulator
reset). No new features, no model change.

**Rule IDs:** none new; the full demo flow re-checks R1–R17.

**Files**

| Path | New / changed | What |
|---|---|---|
| `scripts/reset-demo.ps1` | new | Drop + recreate the dev database, start fresh (seed runs on startup), simulator reset = app restart (Q29). |
| `scripts/reset-demo.sh` | new **(proposal, Q29)** | Only if macOS/Linux must be supported. |
| `README.md` | new | Prerequisites, run, reset, connect MCP, "the machine is simulated, not a real HSMS connection", role switch is a demo simplification. |
| `docs/demo-script.md` | new | Placeholder. |

**Steps**

1. Script: refuse to run while the app is running on 5080; `dotnet ef database drop --force`
   then `dotnet ef database update` (both `--project src/MiniMes.Web`), with
   `ASPNETCORE_ENVIRONMENT=Development` set in the script so the Development connection string
   is used. Dropping a database needs the owner's standing OK (Q19).
2. README, demo-script placeholder.
3. Run the script twice; full demo flow from a clean reset.

**Checks (PowerShell)**

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\reset-demo.ps1
powershell -ExecutionPolicy Bypass -File .\scripts\reset-demo.ps1
dotnet run --project src/MiniMes.Web
```
(`-ExecutionPolicy Bypass` because Windows' default policy may block unsigned scripts.)
[SQL] five lots back, no `L0006`:
```sql
SELECT LotNumber, Status FROM Lots ORDER BY LotNumber
```
Full demo flow 1–7 in the browser.

---

## 2. Parallel schedule

### 2.1 What can and cannot run in parallel

| Pair | Safe? | Why |
|---|---|---|
| 01 ∥ 02 | **No** | 02 adds methods to the entity files 01 creates. |
| 02 ∥ 03 | **No** | 03's `LotService` calls 02's domain methods and `DomainException`. |
| 03 ∥ 04 | **No** | 04 builds on 03's layout, `LotService`, Lots page and placeholders. |
| 04 ∥ 05 | **No** | 05 switches 04's Tools page and `ReportingService` to the views. |
| 04 ∥ 06 | **No** | Both change `LotService`, the Lots page and the History page; 06 needs 04's test fixture. |
| **05 ∥ 06** | **Yes, with conditions** | Different feature areas. Only 05 changes the migration chain; 06 must add none. Shared files: `Program.cs` (both add registrations), possibly `Domain/Equipment.cs` and `Domain/Recipe.cs`/`Lot.cs` (different methods), `wwwroot/css/site.css`. Neither should touch `_Layout.cshtml` (Task 03 already links both pages) or the Tools page beyond 05. |
| 07 ∥ anything | **No** | Needs 05 and 06 merged. |
| 07 ∥ 08 | **No (not worth it)** | 08's README and final check need the MCP part; the script needs only 06, but the gain is minutes. |

`PLAN.md:26` says "Run the tasks in order. Do not start a task until the previous one's checks
pass and it is committed." Running 05 and 06 in parallel is an exception the owner must approve
(Q30). Without that approval, everything below collapses to: 01 → 02 → … → 08 on `main`.

### 2.2 Schedule

| Phase | Where | Tasks | Notes |
|---|---|---|---|
| A | `main` checkout, port 5080, `MiniMes` / `MiniMes_Tests` | 01 → 02 → 03 → 04, tag `demo-v1` | Strictly one after another. Working on `main` directly or on a short branch per task is the owner's choice; worktrees add nothing here. |
| B | two worktrees | **05** in `minimes-wt\task-05` ∥ **06** in `minimes-wt\task-06` | Both branch from `main` at `demo-v1`. `main` is idle (no app running on 5080) to save memory. |
| C | `main` | merge 05, rebase + merge 06 (2.4) | |
| D | `main` | 07, tag `demo-v2` → 08 | Sequential. |

### 2.3 Worktree setup (owner runs these; agents do not create worktrees)

```powershell
cd C:\Users\user\Desktop\project\minimes
git status                                   # clean, demo-v1 committed and tagged
git ls-files .claude CLAUDE.md PLAN.md docs/execution-plan.md   # agents and docs must be tracked, or the worktree will not have them
git worktree add ..\minimes-wt\task-05 -b task/05-master-data main
git worktree add ..\minimes-wt\task-06 -b task/06-simulated-machine main
git worktree list
```

Per worktree, an **untracked** `wt-env.ps1` in the worktree root (add the line `wt-env.ps1` to
`.git/info/exclude`, which is shared by all worktrees and never committed):

```powershell
# minimes-wt\task-05\wt-env.ps1
$env:ConnectionStrings__Mes   = 'Server=(localdb)\MSSQLLocalDB;Database=MiniMes_wt05;Trusted_Connection=True'
$env:MINIMES_TEST_CONNECTION  = 'Server=(localdb)\MSSQLLocalDB;Database=MiniMes_Tests_wt05;Trusted_Connection=True'
$env:MINIMES_DB               = 'MiniMes_wt05'
$env:MINIMES_PORT             = '5085'
```
Task 06: same with `wt06` and `5086`. Use the connection-string options the main
`appsettings.Development.json` ends up using (e.g. `TrustServerCertificate`).

Why environment variables and not other places:
- `appsettings.Development.json` and `launchSettings.json` are tracked: per-worktree edits would
  be committed or conflict at merge.
- `dotnet user-secrets` is keyed by the project's `UserSecretsId`, which is the same in every
  worktree, so all worktrees would share one value.
- ASP.NET Core reads `ConnectionStrings__Mes` over `appsettings*.json`, and `dotnet ef` builds
  the same host, so app, migrations and `database update` all follow it.
- The test fixture reading `MINIMES_TEST_CONNECTION` (default `MiniMes_Tests`) is a proposal (Q1/Q10).

Every command in a worktree starts with `. .\wt-env.ps1;` in the same PowerShell call, e.g.:

```powershell
. .\wt-env.ps1; dotnet ef database update --project src/MiniMes.Web
. .\wt-env.ps1; dotnet test MiniMes.slnx --logger "console;verbosity=normal"
. .\wt-env.ps1; dotnet run --project src/MiniMes.Web -- --urls "http://localhost:$env:MINIMES_PORT"
```
`--urls` after `--` goes to the app; command-line configuration wins over the launch profile's
`applicationUrl`, so 5080 stays free for `main`. The first `dotnet run` in a worktree creates
and seeds `MiniMes_wtNN` through `MigrateAsync` + `SeedData`.

### 2.4 Merge order and how later work picks it up

1. **Task 05 merges first.** It owns the only new migrations and changes `ReportingService`/Tools;
   Task 06 has no migration, so rebasing 06 onto 05 never touches the migration chain.
   ```powershell
   # in minimes-wt\task-05, after the Task 05 commit and green checks
   git rebase main                               # no-op if main has not moved
   # in the main checkout
   git merge --ff-only task/05-master-data
   dotnet ef database update --project src/MiniMes.Web    # main's MiniMes gets the views
   ```
2. **Task 06 rebases onto the new `main`, re-runs everything, then merges.**
   ```powershell
   # in minimes-wt\task-06
   git rebase main            # expect a small conflict in Program.cs (keep both registrations)
   . .\wt-env.ps1; dotnet ef database update --project src/MiniMes.Web   # MiniMes_wt06 gets 05's migrations
   . .\wt-env.ps1; dotnet build MiniMes.slnx; dotnet test MiniMes.slnx --logger "console;verbosity=normal"
   # re-run Task 06's browser checks on port 5086
   # in the main checkout
   git merge --ff-only task/06-simulated-machine
   ```
   Rebase + `--ff-only` keeps history linear with exactly one `Task NN` commit per task
   (CLAUDE.md). If 06's rebase brings in conflicts, the developer resolves them inside the Task 06
   commit and re-runs every check before the merge; after the rebase, `git diff main --stat`
   must show only Task 06 files.
3. **Clean up** (dropping databases needs the owner's OK, Q19):
   ```powershell
   git worktree remove ..\minimes-wt\task-05
   git worktree remove ..\minimes-wt\task-06
   git branch -d task/05-master-data task/06-simulated-machine
   ```
   and drop `MiniMes_wt05`, `MiniMes_Tests_wt05`, `MiniMes_wt06`, `MiniMes_Tests_wt06`.
4. **Task 07** starts in the `main` checkout after both merges: `dotnet ef database update`, run
   the app once, run all tests, then begin. A task in a worktree picks up merged work only by
   `git rebase main` (or a fresh `git worktree add` from `main`); the worktrees share one
   `.git`, so no fetch or pull is needed.

If Task 06 finds it needs a migration: stop Task 06, merge Task 05, rebase Task 06, and only then
run `migrations add` on top of 05's migrations (3.1).

---

## 3. Risks

### 3.1 EF Core migrations

| Risk | Effect | Avoid it |
|---|---|---|
| **Ordering**: migrations are ordered by the timestamp in their file name, and each `.Designer.cs` holds a full model copy. | A migration generated on a branch that did not have the previous one will try to re-create (or miss) tables. | Only one branch at a time may add migrations. In phase B that is Task 05. |
| **Two branches each generating a migration** | Both edit `MesDbContextModelSnapshot.cs`; git may merge the snapshot text "cleanly" and still leave it wrong, and the second migration's Designer file does not know the first's changes. | Not allowed in this plan. If it happens anyway: keep the merged-first branch's migration, in the other branch `dotnet ef migrations remove` (before merge only), rebase, re-add. Never hand-merge the snapshot. |
| **Snapshot conflicts** | Any model change in 06 (e.g. a new column on `EquipmentMessages`) conflicts with 05's snapshot. | 06 must not change the model (Task 06, step 7). |
| **Task 05 views/indexes migration** | `ToView` entities must not generate `CreateTable`; `CREATE VIEW` must be alone in its batch; `Down` must drop the views; views depend on `LotEvents` columns, so a later column rename breaks them silently until runtime. | Read the generated migration; one `Sql()` per view; `CREATE OR ALTER VIEW`; `SELECT * FROM` each view in the checks. |
| **Tests and views** | A test database made with `EnsureCreated` has tables but no views and no migration history. | Test fixture uses `EnsureDeleted` + `Migrate`, never `EnsureCreated` (Q1). |
| **Migrate at startup in several places** | Main app, worktree apps and test fixtures all migrate their own database: fine. Two processes migrating the **same** database at once can fail. | Separate database names per worktree (2.3). |
| **Removing a merged migration** | Breaks every database that applied it. | `migrations remove` only before merge to `main`. |
| **LocalDB is SQL Server 2019, the macOS container 2022** | Small T-SQL differences. | Features used (filtered indexes, check constraints, rowversion, `LEAD`/`LAG`, `STDEV`, `CREATE OR ALTER`) exist in 2019. Avoid 2022-only functions (`GREATEST`, `LEAST`, `DATETRUNC`, ...). |

### 3.2 Shared files

| File | Changed by | Conflict risk | Rule |
|---|---|---|---|
| `src/MiniMes.Web/Program.cs` | 01, 03, 04, 05, 06, 07 | High but simple (registration lines) | Keep registrations grouped per task with a one-line comment; on conflict keep both blocks. 05 and 06 add to different places (05: scoped services; 06: singletons + hosted services). |
| `src/MiniMes.Web/Pages/Shared/_Layout.cshtml` | 03 (rewrite), 04 (badges) | Low after 04 | 05, 06, 07 must not edit it. Any needed change goes into the merge-later task after rebasing. |
| `src/MiniMes.Web/Data/MesDbContext.cs` | 01, 05 (06 must not) | Medium | Only the migration-owning branch edits it. |
| `Data/Migrations/MesDbContextModelSnapshot.cs` | 01, 05 | High if two branches | See 3.1. |
| `src/MiniMes.Web/Services/LotService.cs` | 03, 04, 06, 07 | Medium | 05 must not change it (its track-in already reads the active version). |
| `src/MiniMes.Web/Domain/Equipment.cs`, `Lot.cs`, `Recipe.cs` | 02, 04, 05, 06, 07 | Low–medium | In phase B: 05 adds R16/R17 methods (Route/Recipe/Qualification), 06 adds R14/R3 methods (Lot/Equipment). If both add to the end of the same file, git conflicts on adjacent lines; resolve by keeping both. |
| `wwwroot/css/site.css` | 03, 04, 06 | Low | Append only. |
| `tests/MiniMes.Tests/*` | each task its own files; fixture from 04 | Low | 05 and 06 must not change `MesTestDatabase.cs`; if needed, do it after merge. |
| `docs/explain/task-NN.md` | one per task | None | |

### 3.3 LocalDB and go-sqlcmd

- go-sqlcmd 1.10.0 cannot connect to `(localdb)\MSSQLLocalDB`; it needs `np:\\.\pipe\LOCALDB#xxxxxxxx\tsql\query`.
- The pipe name changes on every LocalDB start, and LocalDB stops itself when idle. A pipe read
  ten minutes ago may already be dead. Every SQL check in this plan therefore runs the preamble
  (0.3) in the **same** PowerShell call. The agents' PowerShell tool does not keep variables
  between calls.
- Every `PLAN.md` check that uses SQL is affected: Task 01 (six queries), Task 03 evidence,
  Task 04 test database check, Task 05 (views, query plan, v2/v3), Task 06 (message log), Task 07
  (requests), Task 08 (after reset), Task 00's `sqlcmd ... -Q "SELECT @@VERSION"`.
- `sqllocaldb info` text is parsed by the `Instance pipe name:` prefix. If Windows ever shows it
  in another language, the parse fails with a null error: then read the pipe by eye from
  `sqllocaldb info MSSQLLocalDB`.
- **Proposal (owner decides, not in PLAN.md):** a tracked helper `scripts/sql.ps1` that does the
  preamble and passes its arguments to `sqlcmd`, added in Task 01. It removes four lines from
  every check and is easy to explain.
- One LocalDB instance serves all worktrees. Database names must differ (2.3). Dropping a database
  with open pooled connections can fail or kill the other side's connections: stop the app of
  that worktree before dropping its dev database.
- LocalDB stores `.mdf`/`.ldf` files in the user profile by default. If a drop fails half way, a
  later `CREATE DATABASE` can fail with "file already exists"; deleting that file is outside the
  repo and needs the owner.
- The app and `dotnet ef` are not affected: `Microsoft.Data.SqlClient` handles `(localdb)\...`.

### 3.4 The machine

Windows 11, Ryzen 7 3750H (4 cores / 8 threads), **7.4 GB RAM, 0.8 GB free at last check**,
one LocalDB instance. Rough memory per process (estimates; check Task Manager on this machine):

| Process | Rough working set |
|---|---|
| LocalDB `sqlservr.exe` (grows with use) | 0.2–1 GB |
| `dotnet build` (MSBuild nodes + Roslyn compiler server) | 0.5–1 GB while building; the servers stay resident afterwards |
| Running app (Razor Pages + EF Core; + two background services from Task 06) | 0.15–0.3 GB |
| `dotnet test` (testhost) | 0.2–0.4 GB |
| One Claude Code session | 0.3–0.5 GB |
| Browser with a few tabs | 0.5–1 GB |

Realistic limits:

- **At most two worktrees in active work** (05 and 06), with `main` idle. Three would not fit.
- **At most two app instances** at once (5085 and 5086), and only while browser-checking. Stop
  apps when not checking. Do not also run the main app on 5080 in phase B.
- **One `dotnet build` / `dotnet test` at a time** across all worktrees. Two parallel builds plus
  two test databases being dropped and migrated will push the machine into swapping. The owner
  (or the agents, by instruction) runs builds and tests one worktree at a time.
- After a phase, `dotnet build-server shutdown` frees the resident compiler servers.
- One browser, few tabs. Close IDEs not in use.
- LocalDB has no memory cap by default. **Proposal (needs the owner's OK: it changes instance
  config):** cap it with `sp_configure 'max server memory (MB)'` around 512–768 MB during
  development.
- If free memory drops under ~0.5 GB, pause one worktree; correctness first, then speed.
- With two Claude sessions plus builds, parallel work may not be faster than sequential on this
  machine. Phase B saves time only if both tasks spend most of their time in reading/writing
  code rather than building.

### 3.5 Name clashes (show up at the first build)

- **`Equipment`**: entity class `MiniMes.Web.Domain.Equipment` and namespaces
  `MiniMes.Web.Equipment` (folder `Equipment/`) and `MiniMes.Web.Pages.Equipment`. Inside those
  namespaces, a plain `Equipment` resolves to the namespace, not the class (compiler error
  CS0118). Fix (Q31): write `Domain.Equipment` in those files, or rename one side.
- **`Route`**: the Web SDK's implicit usings include `Microsoft.AspNetCore.Routing`, which (to be
  verified at build) contains a `Route` class. Files outside `MiniMes.Web.Domain` that use
  `Domain.Route` may get an ambiguity error (CS0104). Same fix.

### 3.6 Other technical risks

- **R15 activation and the filtered unique index:** if EF sends the UPDATE that activates v3
  before the one that deactivates v2, SQL Server rejects it (two active rows for a moment). EF
  does not promise the order of UPDATEs in one `SaveChanges`. Fix: one explicit transaction with
  two `SaveChanges` (deactivate, then activate), or deactivate + activate in an order you have
  verified with SQL logging. R15 says "same transaction", which allows this; R7's "one
  `SaveChanges`" is about lot state changes.
- **File locks:** a running app locks its DLLs; `dotnet build`, `dotnet test` and `dotnet ef`
  in the same worktree fail until it is stopped.
- **PowerShell execution policy** may block `scripts\*.ps1`; use `-ExecutionPolicy Bypass -File`.
- **NuGet needs internet** in Task 01 (EF Core) and Task 07 (MCP SDK) and for `npx` the first
  time. Everything else runs offline once restored.
- **Tester and developer in the same task:** the tester does not commit; their test files must
  be in the working tree before the single `Task NN` commit, or the task gets two commits.

---

## 4. Open questions

Each needs the owner's decision. "Proposed fix" is the planner's suggestion, not a decision.

| # | Where | Problem | Proposed fix |
|---|---|---|---|
| Q1 | `PLAN.md:88-91` ("recreated per test run"), `PLAN.md:441-443` | How `MiniMes_Tests` is created and recreated is not said. xUnit 2 runs test classes in parallel, so `LotServiceTests` and `EquipmentFlowTests` would share one database at the same time. A transaction-per-test rollback does not work for the R7 test (needs two real commits) or for background-service tests. Containment and blocking leak between tests (an OutOfSpec test blocks SPT-02 for the next test). | One xUnit collection fixture for all database tests (so they run one after another): once per run `EnsureDeleted` + `Migrate` (never `EnsureCreated`, it skips the views); before each test, delete all rows (test code only, in FK order) and run `SeedData` with a fixed date. Connection from `MINIMES_TEST_CONNECTION`, default `MiniMes_Tests`. Decide in Task 04, when the first database test arrives. |
| Q2 | `PLAN.md:138` (R2 "active recipe version") vs Task 03/05 | How the Task 03 track-in reads the step's active version before Task 05's master data screen exists. | Not a real gap: Task 01's seed creates one active version per step; Task 03 queries `RecipeVersions` (`IsActive` for the step's recipe). Task 05 only adds editing. Add one sentence to Task 03 in PLAN.md to say so. Related: R17's new step "recipe with v1" — is that v1 active at once? Propose yes, or a new step can never be tracked in until activated. |
| Q3 | `PLAN.md:74` | Section 3 shows `MiniMes/` as the root, but the repo folder is `minimes`. | Change to `minimes/ (repo root)`. Folder name does not affect namespaces (they come from the project name `MiniMes.Web`). |
| Q4 | `PLAN.md` section 2/3, Task 01 | The dev database name and the connection-string key are not given. | Dev database `MiniMes`, key `ConnectionStrings:Mes` in `appsettings.Development.json`. |
| Q5 | `PLAN.md:413-414` ("exact user messages") | Only R7 and R17 give exact text. The other messages exist only in the prototype's JavaScript, which CLAUDE.md calls "a behaviour reference only". R2's InProcess case ("already in process") is not in R2 at all. | Declare the prototype texts (`doTrackIn`, `doTrackOut`, `applyDisp`, `confirmDisp`, `approveAi`, `rejectAi`, `clearTool`, `createLot`) the source of the exact messages, or list them in PLAN.md section 5. |
| Q6 | `PLAN.md:143-144` (R3 "On a simulated machine the operator cannot enter it manually") vs `PLAN.md:431-432` and `PLAN.md:445` | SPT-02 is seeded with `IsSimulated = true` in Task 01, but Tasks 03–04 require a **manual** track-out on SPT-02. If Task 02 implements R3 fully, Tasks 03/04 checks fail. Also demo step 5 expects source `Equipment`, which Task 04 cannot produce. | Implement and test the "no manual entry on a simulated machine" part of R3 in Task 06, not Task 02. In Task 04's check, expect source `Web`. |
| Q7 | `tests/MiniMes.Tests/UnitTest1.cs`, `docs/explain/task-00.md` (says Task 02 replaces it), CLAUDE.md ("never ... delete a test") | PLAN.md does not say to remove it; CLAUDE.md forbids deleting tests to make things pass, so a reviewer may flag it. | Delete it in Task 02 (it tests nothing) and mention it in `docs/explain/task-02.md`; owner confirms. |
| Q8 | `PLAN.md:201`, `PLAN.md:218` ("timestamps today, local time") | Seed runs only when the database is empty. On a later day the seeded lots are "yesterday" or older; "track-outs per hour" and today's KPIs then look empty. If the app is seeded before 08:40 local, some seeded events are in the future. Tests need a fixed date. | `SeedData` takes the date as a parameter: app passes today's local date (or yesterday if now is before 09:00 — the prototype's clock starts at 09:00); tests pass a fixed date. Run `reset-demo` on the demo day. Charts use "today" in local time. Also say when `RecipeVersions.CreatedAt` is for seeded rows (e.g. seed date 05:00). |
| Q9 | `PLAN.md:229-230` | "Each step: track-in +4 min, track-out +18 min after that" — +4 after what? With "+4 after the previous event", L0004's step-40 track-in would be 08:10, but PLAN says 08:40. The `Completed` event time is not given. | Follow the prototype (`seedLot`): track-in = previous event + 4, track-out = track-in + 18; L0004's step-40 track-in fixed at 08:40; `Completed` at the last track-out time. Write this into section 6. |
| Q10 | `PLAN.md:87-91`, CLAUDE.md "Ask before ... dropping a database" | Tests drop `MiniMes_Tests` every run; parallel worktrees need their own test databases, but PLAN only names `MiniMes_Tests`. How tests find the database is not said. | Fixture reads `MINIMES_TEST_CONNECTION` (default `MiniMes_Tests`); worktrees set `MiniMes_Tests_wtNN` (2.3). Owner gives standing permission to drop any `MiniMes_Tests*` database. |
| Q11 | `PLAN.md:97-113` | No string lengths except enums (30). EF maps `string` to `nvarchar(max)`, and SQL Server cannot put a unique index on `nvarchar(max)` (Code, LotNumber). Nullability of most columns is not stated. | Set max lengths: codes 20, names 100, `LotNumber` 10, user names 50, comments/reasons 500, `Parameters` and message `Body` 2000 (or max, not indexed). Nullable: `HoldReason`, the `Current*Id`s, all measurement/limit/step/equipment/recipe columns on `LotEvents`, `LotId` on messages, `DecidedBy/DecidedAt`. |
| Q12 | `PLAN.md:109` vs `PLAN.md:115-125` | `EquipmentEvents.Type` (Blocked, Cleared, Alarm) has no enum in the enum list. | Add `EquipmentEventType` to section 4. |
| Q13 | `PLAN.md:68-69` (role cookie), `PLAN.md:167-169` (R9 "Checked in the service"), R3/R10 | If `LotService` reads the cookie through `CurrentUser`, the equipment handler (background, no HTTP request, user `SPT-02`) and MCP tools (`ai-assistant`) cannot use the same methods. The `UserRole` type is not defined. The default role with no cookie is not given. | Every write method on the services takes an explicit actor (user name, role, source); pages build it from `CurrentUser`, the handler and MCP build their own. Roles: `Operator`, `Engineer`, plus how the machine and the AI are checked (e.g. a role `Equipment` allowed only track-out from S6F11, `Assistant` allowed only manual hold and requests — this also makes R10 testable in the service). Default role: Operator. |
| Q14 | `PLAN.md:68-69`, `PLAN.md:236` | How the role switch posts (page handler, endpoint) is not said. | A small `Pages/SwitchRole` page with `OnPost` that sets the cookie and redirects back (keeps antiforgery and Razor Pages style). |
| Q15 | `PLAN.md:83`, `PLAN.md:429-430` | Only Equipment and Master data placeholders are mentioned; Holds, History and Tools are also linked from the Task 03 sidebar. `/` (template Index) and `Privacy` are not in PLAN. | Task 03 adds placeholders for all five; `/` redirects to `/Lots`; delete `Privacy`. |
| Q16 | `PLAN.md:235-236` (badges) | Badge counts need data on every page; how is not said. | `@inject` a service in `_Layout.cshtml` and call one small async count method (or a view component). Owner picks; `@inject` is fewer moving parts. |
| Q17 | `PLAN.md:439-440` | User and source of a "Simulate AI request" are not given. | User `ai-assistant`, source `Mcp`, action Release, so the Holds UI and history look as they will after Task 07. |
| Q18 | `PLAN.md:159-160` (R6 "Any pending request for the lot is closed") | Closed to which status? `RequestStatus` has only Pending / Approved / Rejected. | A direct engineer decision sets the pending request to `Rejected` (with DecidedBy/At) unless it is the approval path (R11 → `Approved`). Add one sentence to R6. |
| Q19 | CLAUDE.md "Ask before ... dropping a database"; Tasks 03–08 | Before Task 08 there is no reset, yet Task 03/04 checks change the dev database (holds, blocked machine) and the demo flow needs a fresh one. Worktree databases also need dropping at cleanup. | Owner gives standing permission to drop `MiniMes`, `MiniMes_wt*` and `MiniMes_Tests*` (and nothing else); until Task 08, reset = stop app, `dotnet ef database drop --force --project src/MiniMes.Web`, start app (migrate + seed). |
| Q20 | `PLAN.md:450-451` ("the Tools page and `ReportingService` read from the views") | Implies `ReportingService` exists before Task 05, but no task creates it. Task 04 must compute SPC/yield/Cpk without views, so the Tools page is built twice. | Create `ReportingService` in Task 04 with LINQ; Task 05 switches its internals to the views, page unchanged. |
| Q21 | `PLAN.md:87-91`, `PLAN.md:129` ("in at least one test") | The test layout lists four files; R8, R10, R16, R17 have no obvious home. | Allow `MasterDataServiceTests.cs` (R15 activation, R16, R17) in Task 05 and `McpToolsTests.cs` (or R10 tests in `LotServiceTests`) in Task 07; R8 tested in `EquipmentFlowTests` (messages only appended) and `LotServiceTests`. |
| Q22 | `PLAN.md:288-291` (query plan "before and after the second index") | One migration with all indexes leaves no "before". With ~60 seeded events, logical reads will be about equal, so the comparison says little. | Two migrations (views + 1st/3rd index; then the 2nd index). For the measurement, optionally insert a few thousand synthetic `LotEvents` into a throwaway database (`MiniMes_QueryPlan`), never into the seed. |
| Q23 | `PLAN.md:285-286` (`vw_SpcByTool` "LSL, USL (from each event's copied limits)") | After ALN-1000 v3, one machine/step has events with different limits; one row per machine/step cannot show one LSL/USL. Cpk would mix versions. | Group by machine, step **and recipe version** (or by the copied limits). Same question for the Tools control chart. |
| Q24 | `PLAN.md:463-464` ("short delay setting") | The setting is not named or located. | `Simulator:RunDelaySeconds` in `appsettings.json` (5), bound to `SimulatorOptions`; tests set it to a fraction of a second. |
| Q25 | `PLAN.md:462-466` | How `EquipmentFlowTests` start the gateway, simulator and handler (needs DI with the real registrations). `Program.cs` top-level statements cannot be reused directly. `WebApplicationFactory` needs the `Microsoft.AspNetCore.Mvc.Testing` package, not mentioned. | Either `WebApplicationFactory<Program>` (add the package, `public partial class Program`) or build a small `ServiceCollection` in the test with the same registrations. Owner picks; the factory tests the real `Program.cs`. |
| Q26 | `PLAN.md:478-479` ("Release L0006" only creates a pending request) | In the demo flow L0006 is reworked in step 5 and is `Waiting` by step 7; `request_disposition` must reject invalid states (`PLAN.md:334-335`), so this check would show an error, not a request. | Use a lot that is on hold at that point (L0003 or L0004, contained in step 4), or state that a request needs an `OnHold` lot and change the check text. |
| Q27 | `PLAN.md:84`, `PLAN.md:323` ("small typed DTOs") | The `Mcp/` folder lists four files; DTO location is not said. | `Mcp/Dtos/` one record per file, or put them next to the service methods in `Services/`. |
| Q28 | R10 `PLAN.md:170-172`, `PLAN.md:333` | Which statuses a `Manual` hold accepts (Waiting only? InProcess too, which then makes a pending S6F11 ignored?) and how it is released (R6 Release on `Manual` → Waiting at same step, stated). | `hold_lot` allowed for `Waiting` and `InProcess` (clears machine and recipe version like containment); rejected for OnHold/Completed/Scrapped. |
| Q29 | `PLAN.md:484` (`scripts/reset-demo`) | No extension/shell; "reset the simulator" — the simulator state lives in the running app's memory, so a script cannot reset it while the app runs; dropping a database also needs the app stopped. macOS/Linux use Docker (PLAN section 2). | `scripts/reset-demo.ps1` (Windows) that requires the app to be stopped, drops and recreates the database (seed runs on next start); simulator reset = app restart. Add `reset-demo.sh` only if macOS/Linux matter for the demo. |
| Q30 | `PLAN.md:26` ("Run the tasks in order. Do not start a task until the previous one's checks pass and it is committed.") | Running 05 and 06 in parallel breaks this rule. | Owner approves the 05 ∥ 06 exception explicitly, with the merge order in 2.4; otherwise run strictly in order. |
| Q31 | `PLAN.md:81-83` (`Equipment/` folder, `Pages/Equipment/`) vs entity `Equipment` | Namespace/class clash (3.5); same for `Route` vs `Microsoft.AspNetCore.Routing.Route` (verify). | Keep the names from PLAN and write `Domain.Equipment` / `Domain.Route` where the compiler complains; explain it in the task's explain file. |
| Q32 | `PLAN.md:161-164` (R7) | "This lot was changed by someone else" across two HTTP requests (load page → submit later) only works if the page posts the lot's `RowVersion` back and the service uses it as the original value. Within one request it only catches near-simultaneous saves. Task 04's test covers the two-context case only. | Decide: forms post `RowVersion` (hidden field) and the service sets it as original value — stronger and demoable with two browser tabs; or keep per-request only and say so in the README. |
| Q33 | `PLAN.md:218-231` ("all events by op.lim" vs R3 for simulated machines) | Seeded SPT-02 track-outs get S2F41/…/S6F12 rows, but "all events by op.lim" makes their `TrackOut` events user `op.lim`, source `Web`, which R3 says cannot happen on a simulated machine. | Seeded SPT-02 `TrackOut` events: user `SPT-02`, source `Equipment`; other events `op.lim` / `Web`. |
| Q34 | `PLAN.md:329` (`get_tool_excursions(machineCode)`) | "Excursion" is not defined. | Fail and Warning track-outs on that machine, holds they caused, and completed lots to review (the R5 query), newest first, capped at 50. |
| Q35 | `PLAN.md:198-199` (R17 "or changing sequences") | The Master data screen (`PLAN.md:266-267`) has add and rename only; nothing changes sequences. | Drop "or changing sequences" from R17, or add the action to the screen. Propose dropping it. |
| Q36 | Section 6 | Values not given: product name, route name/version, equipment names, recipe `Parameters`, seeded message bodies. | Product `BAW-2600A` / "BAW filter die"; route `BAW-2600A` v1 (as the prototype header); equipment names like "Sputter 1"; `Parameters` a short JSON string; message bodies like the example in `PLAN.md:110`. All invented, no real company names. |
| Q37 | Section 2.3 (`minimes-wt\task-NN`), owner's instruction to create every file and folder inside `minimes` *(added by the main session, not the planner)* | The proposed worktree folders are in `Desktop\project\minimes-wt\`, outside the repo folder. | Either allow `..\minimes-wt\` as the one exception, or put worktrees inside the repo at `.claude\worktrees\task-NN` and add `.claude/worktrees/` to `.gitignore`. Inside the repo, Glob/Grep run from the main checkout also see the worktrees' files, so searches must exclude that folder. |
