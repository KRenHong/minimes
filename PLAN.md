# PLAN.md — Mini MES build plan

## How to run a task with Claude Code

Start each task with a fresh Claude Code session in the repo folder and say:

> Read CLAUDE.md and PLAN.md. Do Task NN only. Follow the acceptance criteria and run the
> check commands.

Then review: run the checks yourself, read the diff, read `docs/explain/task-NN.md`, and ask
"why?" about anything you could not explain in an interview.

| Task | Scope |
|---|---|
| 00 | Environment check and install, empty solution, database running |
| 01 | Data model, migration, seed data |
| 02 | Domain rules + xUnit tests |
| 03 | LotService + layout + Lots page (table, track in/out panel, new lot) |
| 04 | Holds, Lot history, Tools & SPC, dashboard charts, Tabler styling → `git tag demo-v1` |
| 05 | Master data screen + SQL views + indexes |
| 06 | Simulated machine (SECS/GEM style) + Equipment page |
| 07 | MCP read and write tools + resource + prompt → `git tag demo-v2` |
| 08 | Demo reset script, README, final polish (no new features) |
| 08b | Separate Dashboard page, tidy Lots page (asked for by the owner after Task 08; no new features) |
| 09 | Optional: Sentry + OpenTelemetry → Grafana Cloud |

Run the tasks in order. Do not start a task until the previous one's checks pass and it is
committed. `demo-v1` is the safe fallback: if a later task breaks, the demo still runs from it.

---

## 1. What we are building

A small MES for one invented product, the BAW filter die **BAW-2600A**, running a 5-step
route. Engineers configure the master data (route, recipe versions, machine qualification).
Operators create lots and track them in and out of machines. One machine, SPT-02, is a
**simulated SECS/GEM-style machine**: the MES sends it a start command with the recipe
version, and the machine reports the measurement back, which tracks the lot out
automatically. Every measurement is checked against spec and control limits. A failed
measurement puts the lot on hold and contains other lots from the same machine. An engineer
decides what happens to a held lot. Everything is recorded in an append-only history. An AI
assistant can query the system and ask for actions through MCP tools, but cannot resume
production itself.

**Demo flow (must work end to end):**
1. Create a lot → track in at step 10 on SPT-01, track out with 201 → moves to step 20.
2. Try step 30 → rejected (no skipping).
3. On the Equipment page set SPT-02's next result to "Out of spec".
4. Track in at step 20 on SPT-02 → message log shows S2F41 (start, recipe ALN-1000 v2) and
   S2F42 → a few seconds later S6F11 (process complete, 1030 nm) → automatic track-out →
   auto-hold, L0003 and L0004 held for containment, SPT-02 blocked.
5. Engineer chooses rework → history shows the full chain with source `Equipment`.
6. Master data: create ALN-1000 v3 with tighter limits and activate it; v2 is unchanged and
   the old lots' history still shows v2.
7. AI asks "Is SPT-02 the problem?" through MCP, then is told "Release L0003" (on hold for
   containment since step 4): it can only create a pending request, which an engineer decides.

## 2. Fixed decisions

- .NET 10 SDK, `net10.0`, ASP.NET Core **Razor Pages**, EF Core **10.0.x**, xUnit.
- **SQL Server** via LocalDB on Windows, or the `mcr.microsoft.com/mssql/server:2022-latest`
  container on macOS/Linux (see Task 00). No SQLite.
- **Tabler** (Bootstrap 5 based UI kit, MIT) served locally from `wwwroot/lib/tabler/`.
- App URL in development: `http://localhost:5080` (set in `launchSettings.json`).
- **Simulated machine** runs inside the web app as a `BackgroundService`. It simulates the
  SECS/GEM *message flow* only; there is no real HSMS/TCP connection. Say so in the README.
- MCP: official C# SDK, HTTP transport inside the same web app at `/mcp`.
- Core features, master data and the simulated machine must work with Wi-Fi off. Only the AI
  client (and optional Task 09) need internet.
- No real authentication. A role switch in the header (Operator `op.lim` / Engineer
  `eng.tan`) is stored in a cookie. Document this as a demo simplification.

## 3. Repository layout

```
minimes/   (repo root)
  CLAUDE.md, PLAN.md, README.md, MiniMes.slnx, docker-compose.yml (macOS/Linux only)
  docs/ ui-prototype.dc.html, explain/task-NN.md, query-plan.md, demo-script.md
  src/MiniMes.Web/
    Domain/        entities, enums, DomainException, measurement classification
    Data/          MesDbContext, SeedData, Migrations/, Views/ (keyless view entities)
    Services/      LotService, MasterDataService, ReportingService, CurrentUser (role cookie)
    Equipment/     IEquipmentGateway, SimulatedEquipmentGateway, EquipmentSimulator
                   (BackgroundService), EquipmentMessageHandler, SecsMessage (record)
    Pages/         Shared/_Layout, Dashboard/, Lots/, Holds/, History/, Tools/, MasterData/, Equipment/
    Mcp/           LotTools.cs, DispositionTools.cs, MesResources.cs, MesPrompts.cs
    Observability/ (Task 09 only) MesMetrics.cs, MesActivity.cs
    wwwroot/lib/tabler/
  tests/MiniMes.Tests/   LotRulesTests.cs, RecipeVersionTests.cs (pure C#, no database)
                         LotServiceTests.cs, EquipmentFlowTests.cs (real SQL Server test
                         database MiniMes_Tests, recreated per test run; no EF InMemory or
                         SQLite, they do not behave like SQL Server for rowversion and
                         constraints)
  observability/dashboards/factory.json (Task 09 only)
```

## 4. Data model

All enums are stored as strings (max length 30). All decimals `decimal(18,4)`.
String lengths: codes 20, names (and units) 100, `LotNumber` 10, user names 50, comments and
reasons 500, `Parameters` and message `Body` 2000. Nullable columns: `HoldReason`, the
`Current*Id` columns, `DecidedBy`/`DecidedAt`, `LotId` on `EquipmentMessages`, and the step,
equipment, recipe, measurement, result, limit and comment columns on `LotEvents`.
**No cascade deletes anywhere** (`DeleteBehavior.Restrict` on every foreign key).

| Table | Columns | Notes |
|---|---|---|
| Products | Id, Code (unique), Name | |
| Routes | Id, ProductId (unique, 1:1), Name, Version | |
| RouteSteps | Id, RouteId, Sequence, Name, ShortName | unique (RouteId, Sequence) |
| Recipes | Id, RouteStepId (unique, 1:1), Name | e.g. `ALN-1000` |
| RecipeVersions | Id, RecipeId, Version (int), Parameters, MeasurementName, Unit, Lsl, Lcl, Target, Ucl, Usl, IsActive, CreatedAt, CreatedBy | unique (RecipeId, Version); filtered unique index: one `IsActive = 1` per recipe; check constraint `Lsl <= Lcl AND Lcl <= Target AND Target <= Ucl AND Ucl <= Usl` |
| Equipment | Id, Code (unique), Name, IsSimulated, NeedsCheck | |
| EquipmentQualifications | EquipmentId, RouteStepId | composite primary key; which machine may run which step |
| EquipmentEvents | Id, EquipmentId, Type (Blocked, Cleared, Alarm), Timestamp, UserName, Comment | append-only |
| EquipmentMessages | Id (long), EquipmentId, Timestamp, Direction (HostToEquipment, EquipmentToHost), Stream, Function, Name, LotId (nullable), Body | append-only message log, e.g. S2F41 / "Start" / `{"lot":"L0006","recipe":"ALN-1000","version":2}` |
| Lots | Id, LotNumber (unique, `L0001`), ProductId, WaferCount, Status, HoldKind, HoldReason, CurrentStepId (null when Completed/Scrapped), CurrentEquipmentId (set only while InProcess), CurrentRecipeVersionId (set only while InProcess), ReworkCount, CreatedAt, RowVersion (`rowversion`, concurrency token) | |
| LotEvents | Id (long), LotId, Type, Timestamp, UserName, Source, RouteStepId, EquipmentId, RecipeVersionId, RecipeName, RecipeVersion, Measurement, Result, LslAtTime, LclAtTime, UclAtTime, UslAtTime, Comment | append-only; recipe and limits copied at the time of the event |
| DispositionRequests | Id, LotId, RequestedAction, Reason, RequestedBy, Source, Status, CreatedAt, DecidedBy, DecidedAt | filtered unique index: one `Pending` request per lot |

Enums:
- `LotStatus`: Waiting, InProcess, OnHold, Completed, Scrapped
- `HoldKind`: None, Fail, Containment, Manual, EquipmentAlarm
- `LotEventType`: Created, TrackIn, TrackOut, Hold, Release, Rework, Scrap, Completed,
  DispositionRequested, DispositionRejected
- `MeasurementResult`: Pass, Warning, Fail
- `EventSource`: Web, Mcp, System, Equipment
- `DispositionAction`: Release, Rework, Scrap
- `RequestStatus`: Pending, Approved, Rejected
- `MessageDirection`: HostToEquipment, EquipmentToHost
- `EquipmentEventType`: Blocked, Cleared, Alarm
- `SimulatedResult` (simulator setting, not stored): Normal, Drift, OutOfSpec

## 5. Business rules (the heart of the system)

Each rule ID must appear in a code comment where it is enforced, and in at least one test.

- **R1 Create lot.** Wafer count 1–25. New lot is `Waiting` at the first step (lowest
  sequence). Event `Created`. Lot number = next `L` + 4 digits.
- **R2 Track in.** Allowed only when `Waiting`. The chosen step must equal the current step:
  a lower step is rejected as a repeat, a higher step as a skip, with different messages.
  The machine must be **qualified for that step in `EquipmentQualifications`** and must not
  have `NeedsCheck`. A lot that is `OnHold`, `Completed` or `Scrapped` is rejected with a
  clear message. A lot that is already `InProcess` is rejected with "<lot> is already in process
  on <machine>. Track it out first." On success: `InProcess`, `CurrentEquipmentId` set,
  **`CurrentRecipeVersionId` = the step's active recipe version**, event `TrackIn` with the
  recipe name and version. If the machine `IsSimulated`, R13 starts.
- **R3 Track out.** Allowed only when `InProcess`. The limits come from the lot's
  **`CurrentRecipeVersionId`** (the version it started with), not the version active now.
  The measurement comes from the operator (source `Web`) or from the machine's S6F11 report
  (source `Equipment`, user = machine code). On a simulated machine the operator cannot
  enter it manually. Classify: outside `[Lsl, Usl]` → **Fail**; else outside `[Lcl, Ucl]` →
  **Warning**; else **Pass**. Event `TrackOut` stores measurement, result, recipe name and
  version and all four limits.
- **R4 Pass / Warning.** Move to the next step as `Waiting`, or to `Completed` after the
  last step (event `Completed`, user `system`, source System). A Warning never holds the lot;
  it is shown as a control-limit alert on Tools & SPC.
- **R5 Fail.** Lot → `OnHold`, `HoldKind = Fail`, stays at the same step, event `Hold`
  (user `system`). **Containment:** every other lot that is `Waiting` or `InProcess` and has
  a `TrackOut` on the same machine → `OnHold`, `HoldKind = Containment`, event `Hold`.
  The machine → `NeedsCheck = true`, `EquipmentEvents.Blocked`. Completed lots that ran on
  that machine are listed for review on Tools & SPC (a query, not stored state).
- **R6 Disposition (engineer only, reason required).**
  Release: `Fail` hold → move to the next step (or complete); `Containment`, `Manual` or
  `EquipmentAlarm` hold → `Waiting` at the same step. Rework: only for a `Fail` hold and only
  if `ReworkCount == 0` → `Waiting` at the same step, `ReworkCount++`. Scrap → `Scrapped`,
  current step null. Each writes its event with the reason. Any pending request for the lot
  is closed: a direct engineer decision closes it as `Rejected` (with `DecidedBy`/`DecidedAt`);
  only approving the request itself (R11) closes it as `Approved`.
- **R7 One transaction.** A state change and all its events (including containment and the
  equipment message that caused it) are saved in one `SaveChanges`. A
  `DbUpdateConcurrencyException` (rowversion) becomes the message "This lot was changed by
  someone else. Reload and try again."
- **R8 Append-only history.** No code path updates or deletes `LotEvents`,
  `EquipmentEvents` or `EquipmentMessages`.
- **R9 Roles.** Operator: create, track in/out. Engineer: everything, plus disposition,
  approving/rejecting requests, clearing equipment, **all master data changes**, simulator
  settings and alarms. Checked in the service, not only in UI.
- **R10 AI limits.** MCP tools may read everything, place a `Manual` hold, and create a
  `DispositionRequest`. They may never track, release, rework, scrap, approve, clear, change
  master data or send equipment commands. MCP actions use user `ai-assistant`, source `Mcp`.
- **R11 Approve request.** Engineer approval runs R6 with the requested action and the
  comment "Approved AI request #<id>". Reject → request `Rejected`, event
  `DispositionRejected`, lot stays on hold.
- **R12 Clear equipment.** Engineer only, comment required. `NeedsCheck = false`,
  `EquipmentEvents.Cleared`.
- **R13 Simulated machine run.** After a track-in on a simulated machine the MES logs and
  sends **S2F41 Host Command "START"** (lot, recipe name, version). The simulator answers
  **S2F42** (accepted), waits about 5 seconds, then sends **S6F11 Event Report
  "ProcessComplete"** with the measurement. The MES answers **S6F12** (acknowledged) and runs
  R3 with source `Equipment`. The measurement depends on the simulator's next-result setting:
  Normal = near target (inside control limits), Drift = inside spec but outside control
  limits, OutOfSpec = outside spec (step 20: 1030). After one run the setting goes back to
  Normal. If the lot is no longer `InProcess` when S6F11 arrives, log it and change nothing.
- **R14 Equipment alarm.** An engineer can make the simulator send **S5F1 Alarm Report**
  (e.g. "Chamber pressure high"). The MES answers **S5F2**, sets `NeedsCheck = true`, writes
  `EquipmentEvents.Alarm`, and puts any lot `InProcess` on that machine `OnHold` with
  `HoldKind = EquipmentAlarm`. Its pending S6F11 is then ignored (R13 last sentence).
- **R15 Recipe versions.** A recipe version is never edited. "Edit" creates a new version
  (copy, Version = max + 1, new limits) that is inactive until activated. Activating one
  version deactivates the previous one in the same transaction. A lot in process keeps the
  version it started with (R3). The limits must satisfy the check constraint.
- **R16 Machine qualification.** Engineer can qualify or unqualify a machine for a step.
  Unqualifying is rejected while a lot is `InProcess` on that machine at that step.
- **R17 Route changes.** Engineer can add a step (new unique sequence, name, recipe with v1)
  or rename a step. Adding a step is rejected while any lot on the
  route is `Waiting`, `InProcess` or `OnHold`, with the message "Route changes need an empty
  line in this demo. A real MES uses route versions for this." Renaming is always allowed.

## 6. Seed data (run on startup when the database is empty)

Route steps, recipes and limits (all active versions created by `eng.tan`):

| Seq | Step | Short | Recipe | Active version | Measurement | Unit | LSL | LCL | Target | UCL | USL | Qualified machines |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| 10 | Bottom electrode deposition | Bottom electrode | MO-BE | v1 | Mo thickness | nm | 190 | 194 | 200 | 206 | 210 | SPT-01 |
| 20 | Piezo AlN deposition | Piezo AlN | ALN-1000 | v2 | AlN thickness | nm | 985 | 992 | 1000 | 1008 | 1015 | SPT-02, SPT-03 |
| 30 | Top electrode patterning | Top electrode | TE-PATTERN | v1 | Line width | µm | 1.90 | 1.94 | 2.00 | 2.06 | 2.10 | LTH-01 |
| 40 | Frequency trimming | Freq. trimming | TRIM-2600 | v1 | Resonant frequency | MHz | 2595 | 2597 | 2600 | 2603 | 2605 | TRM-01 |
| 50 | Wafer probe test | Probe test | PROBE-STD | v1 | Probe yield | % | 90 | 93 | 97 | 100 | 100 | PRB-01 |

ALN-1000 also has an **inactive v1** (limits 980 / 990 / 1000 / 1010 / 1020) so the
versioning screen has history from the start.

Machines: SPT-01, SPT-02 (**IsSimulated = true**), SPT-03, LTH-01, TRM-01, PRB-01.

Seeded lots (timestamps on the seed date, local time, converted to UTC). The seed date is today,
or yesterday when the local time is before 09:00, so no seeded event is in the future. Events are
by `op.lim`, source `Web`, except: `TrackOut` on SPT-02 is by user `SPT-02`, source `Equipment`
(R3: a simulated machine reports its own result), and `Completed` is by `system`, source `System`
(R4). Recipe versions as above:

| Lot | Wafers | History | Final state |
|---|---|---|---|
| L0001 | 25 | 10 SPT-01 200.5 · 20 SPT-02 1004 · 30 LTH-01 2.01 · 40 TRM-01 2600.4 · 50 PRB-01 97.2 | Completed |
| L0002 | 25 | 10 SPT-01 199.1 · 20 SPT-03 1001 · 30 LTH-01 1.99 · 40 TRM-01 2599.6 · 50 PRB-01 96.8 | Completed |
| L0003 | 25 | 10 SPT-01 201.2 · 20 SPT-02 1006 | Waiting at 30 |
| L0004 | 25 | 10 SPT-01 198.7 · 20 SPT-02 1005 · 30 LTH-01 2.02 · track-in 40 TRM-01 | InProcess at 40 |
| L0005 | 24 | created only | Waiting at 10 |

Start times: L0001 06:00, L0002 06:20, L0004 07:00 (track-in at 40 at 08:40), L0003 07:30,
L0005 08:40. Each step: track-in is 4 min after the previous event, track-out 18 min after that
track-in. The only exception is L0004's track-in at step 40, fixed at 08:40. `Completed` has the
same time as the last track-out. Seeded SPT-02
track-outs also get matching S2F41/S2F42/S6F11/S6F12 rows in `EquipmentMessages`.

## 7. Screens (match `docs/ui-prototype.dc.html` where it covers them)

Shared layout: dark sidebar (**Dashboard**, Lots, Holds with held-count badge, Lot history,
Tools & SPC with blocked-machine badge, **Equipment**, **Master data**), header with page title,
role switch and clock, one message banner (green ok, red error, amber warning) using `TempData`
after each POST (Post/Redirect/Get).

(Task 08b, decided by the owner after using the app: the KPI cards and charts moved from the Lots
page to their own Dashboard page, which is now the home page; the Lots page lost its route table
and got a tidy table with fixed action slots.)

- **Dashboard** (`/Dashboard`, the home page: `/` redirects here): read-only for every role.
  Four KPI cards (WIP, on hold, completed, machines needing a check); three charts as inline
  SVG computed server-side (WIP by step stacked by status; results by machine stacked
  Pass/Warning/Fail; track-outs per hour).
- **Lots** (`/Lots`), the work page, full width: new-lot form; lots table with status chip and
  status-dependent actions in two fixed slots per row, so every row lines up (slot 1: Track in /
  Track out / Decide hold, the same width, empty for Completed and Scrapped lots; slot 2: History);
  numbers right-aligned, lot numbers in monospace, fixed column widths. Only when a lot is chosen
  (`/Lots?lot=L0006&panel=in|out`) a panel appears above the table (no empty placeholder
  otherwise): track-in panel (step and machine dropdowns showing all options so rejections can
  be demonstrated); track-out panel showing spec limits, control limits, recipe name and version
  and a measurement input. **On a simulated machine** the track-out panel shows "Waiting for
  SPT-02 to report (S6F11)…" and no input; while any lot is `InProcess` on a simulated machine
  the page refreshes itself (`<meta http-equiv="refresh">` is fine): every 2 seconds, or after
  6 seconds on the page right after an action, so its banner can be read; not while a form panel
  is open (track-in, or track-out on a normal machine), so nothing typed is lost. The route is
  shown on Master data, not here.
- **Holds** (`/Holds`): held-lot cards with hold kind and reason; AI requests list (approve /
  reject); disposition panel (Release / Rework only when allowed / Scrap, reason textarea).
- **Lot history** (`/History/{lotNumber}`): lot picker, summary, full event table (time,
  event, step, machine, recipe + version, value, spec at the time, result chip, user,
  source chip with `Equipment` in its own colour, comment).
- **Tools & SPC** (`/Tools`): blocked-machine banners (with the reason: out-of-spec or alarm)
  and "Mark tool checked"; completed lots to review; control-limit warnings;
  yield-by-machine table; control chart for the selected machine (spec limits dashed red,
  control limits dotted amber, points coloured by result) with runs, mean, standard deviation
  and Cpk. Cpk = min(USL − mean, mean − LSL) / (3 × sample std dev), shown only with ≥ 2 runs.
- **Equipment** (`/Equipment`, new): machine cards (code, qualified steps, state:
  Idle / Processing L0006 / Blocked, simulated badge). For SPT-02: next-result selector
  (Normal / Drift / Out of spec) and "Send alarm (S5F1)" button (engineer only). Message log
  table, newest first: time, direction arrow (MES → machine or machine → MES), `S2F41` style
  code, name, lot, body. Auto-refresh every 2 seconds.
- **Master data** (`/MasterData`, new, engineer-only actions; operators can view):
  1. Route: steps in order; add step (sequence, name, short name, recipe name and v1
     limits); rename step (R17).
  2. Recipes: per step, all versions with limits, active badge, created by/at; "New version"
     form prefilled from the active version; "Activate" button on inactive versions (R15).
  3. Qualification: a grid of machines × steps with checkboxes and Save (R16).

Use only Tabler classes and a small `site.css`. Colours for status: Waiting grey, In process
blue, On hold red, Completed green, Scrapped dark grey; results: Pass blue, Warning orange,
Fail dark red (they differ in lightness, not only hue).

## 8. SQL views (Task 05)

Created with `migrationBuilder.Sql(...)` in a migration, mapped as keyless entities
(`HasNoKey().ToView(...)`), read by the Tools page and MCP tools.

- `vw_WipByStep`: step, status, lot count.
- `vw_YieldByTool`: machine, step, runs, pass, warning, fail, yield %.
- `vw_CycleTime`: per lot and step, minutes between TrackIn and its TrackOut (use `LEAD`
  or `LAG` over `LotEvents` partitioned by lot).
- `vw_SpcByTool`: machine, step, runs, mean, sample std dev, LSL, USL (from each event's
  copied limits), Cpk (null under 2 runs).

Indexes: `LotEvents (LotId, Timestamp)`, `LotEvents (EquipmentId, Type, Timestamp)` including
`Measurement, Result`, `EquipmentMessages (EquipmentId, Timestamp)`. Write
`docs/query-plan.md`: one query on `vw_SpcByTool` with `SET STATISTICS IO ON` before and after
the second index, logical reads compared, and a two-sentence explanation.

## 9. Simulated machine (Task 06)

Design so a real connection could replace the simulator later:

- `SecsMessage` record: Stream, Function, Name, Equipment code, LotId, Body (JSON string).
- `IEquipmentGateway` (singleton): `SendAsync(SecsMessage)` from MES to machine, and an event
  stream of messages from machine to MES. `SimulatedEquipmentGateway` implements it with two
  `System.Threading.Channels.Channel<SecsMessage>` queues. A real implementation would use an
  HSMS/SECS library instead; nothing else would change.
- `EquipmentSimulator : BackgroundService` reads MES→machine messages, applies R13/R14
  timing and measurement logic, and writes machine→MES messages. Its next-result setting and
  pending runs live in a singleton `SimulatorState`.
- `EquipmentMessageHandler : BackgroundService` reads machine→MES messages, creates a DI
  scope per message (`IServiceScopeFactory`, because `MesDbContext` is scoped), logs the
  message, sends the reply (S2F42 is sent by the simulator; S5F2 and S6F12 by the handler),
  and calls `LotService` for R3/R14.
- Every message in either direction is stored in `EquipmentMessages` (R8).
- Measurements: Normal = target ± a random amount inside 60 % of the control band;
  Drift = just outside a control limit; OutOfSpec = step 20 gives exactly 1030, other steps
  just outside USL. Use a seeded `Random` so tests are repeatable.

`docs/explain/task-06.md` must include a short glossary: SECS, GEM, HSMS, stream/function,
S2F41/42, S5F1/2, S6F11/12, and what a real HSMS connection would add (TCP sessions,
link test, timeouts T3/T6/T7, multi-block messages).

## 10. MCP (Task 07)

Package `ModelContextProtocol.AspNetCore` (latest stable for net10.0). Register with
`AddMcpServer().WithHttpTransport().WithToolsFromAssembly()` (plus resources/prompts), map
with `app.MapMcp("/mcp")`. Tools call `LotService` / `ReportingService` /
`MasterDataService` read methods, never the DbContext directly. Return small typed DTOs.
Clear `[Description]` on every tool and parameter. Mark read-only and destructive hints using
the SDK's tool attributes (check exact names in the installed package).

Read tools: `get_lots_on_hold`, `get_lot_history(lotNumber)`,
`get_step_spec(stepSequence)` (active version and previous versions),
`get_spc_summary(machineCode)`, `get_yield_by_tool`, `get_tool_excursions(machineCode)`,
`get_equipment_status(machineCode)` (state, blocked reason, last 20 messages, last alarm).
Result lists capped at 50 rows.

Write tools (rule R10): `hold_lot(lotNumber, reason)` → Manual hold;
`request_disposition(lotNumber, action, reason)` → pending request. Both validate input and
return a clear error for unknown lots or invalid states.
Resource: `mes://route/BAW-2600A` (route, recipes with all versions, qualification).
Prompt: `investigate_hold(lotNumber)` — read history, then SPC summary and equipment status
for the machine, then excursions, then suggest a likely cause; never claim to release the lot.

Remove the Development-only "Simulate AI request" button added in Task 04.

Check commands: `npx @modelcontextprotocol/inspector` → connect to
`http://localhost:5080/mcp`; and `claude mcp add --transport http minimes http://localhost:5080/mcp`.

## 11. Observability (Task 09, optional)

The owner already has Sentry and Grafana Cloud accounts. Use a **new Sentry project**
(`minimes-demo`) and a **new Grafana Cloud access-policy token** limited to writing metrics,
traces and logs. Free quotas are shared with his other projects, so keep volume tiny.

- **Sentry**: `Sentry.AspNetCore`, DSN from user-secrets (`Sentry:Dsn`). Tags on errors:
  `lot`, `step`, `tool`, `source`, `mcp_tool`. Rule rejections, holds and equipment alarms
  are business events, **not** errors: never send them to Sentry. Add `/debug/boom`
  (Development only) to throw a test exception.
- **OpenTelemetry**: OTLP exporter configured from `OTEL_EXPORTER_OTLP_ENDPOINT`,
  `OTEL_EXPORTER_OTLP_HEADERS`, `OTEL_EXPORTER_OTLP_PROTOCOL=http/protobuf` (user-secrets or
  environment). Metric export interval 5 seconds. ASP.NET Core instrumentation plus meter
  `MiniMes`: `mes_lots_wip` (gauge, label `step`), `mes_lots_on_hold` (gauge),
  `mes_trackouts_total` (counter: `step`, `tool`, `result`, `source`), `mes_measurement`
  (histogram: `step`, `tool`), `mes_equipment_messages_total` (counter: `tool`, `stream_function`),
  `mes_mcp_tool_calls_total` (counter: `tool`, `outcome`).
  **Never use a lot number as a metric label** (cardinality). Traces: ActivitySource
  `MiniMes`, one span per track-out, per equipment message and per MCP tool call, lot number
  as a span attribute.
- **Logs** (owner's request of 2026-12-24): the app's `ILogger` lines also go to Grafana Cloud
  through `builder.Logging.AddOpenTelemetry` and the same OTLP exporter (Grafana stores them in
  Loki). Include the formatted message and scopes; `service.name` = `minimes`. Keep volume tiny:
  `MiniMes` categories from Information, `Microsoft.*` and `System.*` from Warning. Structured
  log lines for a track-out, a hold, an equipment message handled and an MCP tool call, with the
  lot number as a structured property and rule IDs where relevant; no personal data.
- Both must fail quietly offline: no exceptions, no slow pages.
- `observability/dashboards/factory.json`: exported Grafana dashboard.

---

## Tasks

Every task: `dotnet build` (0 errors, no new warnings), `dotnet test` (all pass), the task's
own checks, `docs/explain/task-NN.md`, one commit.

### Task 00 — Environment (do first)

1. Detect OS, CPU architecture and RAM. Report them.
2. Check: `dotnet --list-sdks` (need 10.0.x), `git --version`, `node --version` (for MCP
   Inspector), `dotnet ef --version`, and an SQL client (`sqlcmd`). For each missing tool,
   show the install command for this OS (winget on Windows, Homebrew on macOS, apt on Linux)
   and **ask before installing**. Install `dotnet-ef` as a global tool pinned to 10.0.x.
3. Database:
   - **Windows**: use LocalDB (`(localdb)\MSSQLLocalDB`). Verify it starts.
   - **macOS/Linux**: `docker-compose.yml` with SQL Server 2022, `MSSQL_MEMORY_LIMIT_MB=2048`,
     `mem_limit: 2.5g`, port 1433, a named volume. On Apple Silicon add
     `platform: linux/amd64` and tell the owner to enable Rosetta in Docker Desktop.
   - If RAM is 8 GB or less, say so and recommend closing other apps during the demo.
4. Create the solution (`.slnx`), `src/MiniMes.Web` (Razor Pages) and `tests/MiniMes.Tests`
   (xUnit) with a project reference; `.gitignore`; app URL `http://localhost:5080`.
5. Download Tabler's release (CSS + JS) into `wwwroot/lib/tabler/` and replace the Bootstrap
   links in `_Layout.cshtml`.

Checks: `dotnet --list-sdks`; `sqlcmd ... -Q "SELECT @@VERSION"`; `dotnet build`;
`dotnet test`; `dotnet run` → page loads at `http://localhost:5080` with Tabler styling and
**Wi-Fi off**.

### Task 01 — Data model, migration, seed

Entities, enums and `MesDbContext` per section 4 (conventions for decimals and enums,
Restrict deletes, unique and filtered indexes, check constraint, composite key, rowversion).
Migration `InitialCreate`. `SeedData` per section 6, run at startup after
`Database.Migrate()`.

Checks: `dotnet ef migrations list` (InitialCreate applied); SQL query listing the 5 steps
with their active recipe version and limits; SQL query showing ALN-1000 v1 (inactive) and v2
(active); SQL query showing the qualification pairs; SQL query showing 5 lots and their
statuses; inserting a recipe version with `Lsl > Usl` fails on the check constraint;
activating a second version of ALN-1000 without deactivating v2 fails on the filtered unique
index.

### Task 02 — Domain rules + tests

Methods on `Lot` (and helpers) for R1–R6 and R15, throwing `DomainException` with the exact
user messages. Pure C#, no EF calls. Tests (at least): repeat rejected, skip rejected,
unqualified machine rejected, blocked machine rejected, held lot rejected, track-in records
the active recipe version, track-out uses the version the lot started with even after a new
version is activated, Pass advances, last step completes, Warning advances without hold, Fail
holds at the same step, containment holds only active lots that ran on the machine, release
after Fail advances, release after Containment stays, rework allowed once, rework refused for
Containment, scrap clears step, limits are copied onto the TrackOut event, a new recipe
version copies and increments, invalid limits rejected.

Checks: `dotnet test` with the test names listed in the output.

### Task 03 — LotService, layout, Lots page

`LotService` (load → call rule → one `SaveChanges`, R7, R9), `CurrentUser` from the role
cookie, shared layout with all sidebar links (Equipment and Master data pages can be empty
placeholders for now), message banner, Lots page with table, new-lot form, track-in and
track-out panels and the route table (charts come in Task 04). Until Task 06, a track-in on
SPT-02 works like a normal machine (manual track-out).

Checks: in the browser, create a lot, track in/out at step 10, try step 30 (rejected
message), track in at step 20 on LTH-01 (unqualified message), track out 1030 at step 20
(hold message). Describe each result.

### Task 04 — Holds, History, Tools & SPC, charts → `git tag demo-v1`

Holds page with disposition and AI-request approval UI (requests can be created by a
Development-only "Simulate AI request" button until Task 07), History page, Tools & SPC page,
the three dashboard charts, final Tabler styling. Concurrency message (R7) tested by a
service test against `MiniMes_Tests`: load the same lot in two DbContexts, save one change,
then the second save must produce the R7 message.

Checks: full demo flow steps 1, 2, 5 (with manual 1030 at step 20) in the browser with Wi-Fi
off; `git tag demo-v1`.

### Task 05 — Master data screen + SQL views

`MasterDataService` and the Master data page per section 7 (R15, R16, R17, R9). Then the SQL
views and indexes per section 8; the Tools page and `ReportingService` read from the views.

Checks: create ALN-1000 v3 (988 / 994 / 1000 / 1006 / 1012), activate it, confirm v2 is
unchanged and inactive; a new lot tracked in at step 20 records v3 while L0001's history still
shows v2; try invalid limits (rejected); unqualify SPT-03 from step 20 (works) and requalify;
try adding a step while lots are active (rejected with the R17 message);
`SELECT * FROM vw_YieldByTool`, `vw_SpcByTool`, `vw_CycleTime` output pasted;
`docs/query-plan.md` written with real numbers.

### Task 06 — Simulated machine (SECS/GEM style)

Section 9, rules R13 and R14, the Equipment page, the Lots page changes for simulated
machines, and the History source chip for `Equipment`. Tests in `EquipmentFlowTests` drive the
flow through the gateway with a short delay setting: Normal → lot advances with source
`Equipment`; OutOfSpec → hold + containment + SPT-02 blocked; alarm during a run → lot held
with `EquipmentAlarm` and the late S6F11 changes nothing; every message logged in order.

Checks: full demo flow steps 3–4 in the browser; Equipment page shows S2F41, S2F42, S6F11,
S6F12 in order with lot and body; send an alarm while a lot is running and show the hold;
works with Wi-Fi off.

### Task 07 — MCP tools → `git tag demo-v2`

Section 10.

Checks: MCP Inspector lists 7 read tools, 2 write tools, the resource and the prompt, and
each returns data; via Claude Code: "Which lots are on hold?", "Is SPT-02 the problem?"
(answer uses SPC, excursions and equipment status), and "Release L0003" (on hold for
containment after demo step 4) only creates a pending request visible on Holds with source
`Mcp` in the history. Full demo flow (all 7
steps) still works.

### Task 08 — Demo readiness

`scripts/reset-demo` (drop and recreate the database, reseed, reset the simulator), README
(prerequisites, run, reset, connect MCP, "the machine is simulated, not a real HSMS
connection"), `docs/demo-script.md` placeholder. No new features.

Checks: reset script run twice; full demo flow from a clean reset.

### Task 08b — Separate Dashboard, tidy Lots page

Asked for by the owner after using the app (no new feature, no business-rule or model change).
Section 7 describes the result. His five points: (1) a Dashboard page, the home page and first
sidebar item, with the four KPI cards and three charts moved from Lots, read-only for every role;
(2) Lots as the full-width work page, the track-in/out panel only for a chosen lot, with no empty
placeholder; (3) an Actions column with two fixed slots so every row lines up; (4) no route table
on Lots (Master data has it); (5) consistent tables: numbers right-aligned, lot numbers in
monospace, fixed column widths.

Checks: page tests for the redirect, the Dashboard numbers, the Lots table slots and the panel;
headless browser at about 1568, 1280 and 1024 px wide (buttons line up, no sideways scrolling,
the table does not move when a panel opens); full demo flow from a clean reset.

### Task 09 — Optional: Sentry + OpenTelemetry → Grafana Cloud

Section 11. Only after `demo-v2` is tagged and the demo has been rehearsed once.
Owner's request of 2026-12-24: application logs go to Grafana Cloud too (OTLP logs, stored in
Loki), next to the metrics and traces.

Checks: `/debug/boom` appears in Sentry with tags; metrics visible in Grafana Explore; logs
visible in Grafana Explore (Loki, `service_name="minimes"`); dashboard JSON exported; full demo
flow still works with Wi-Fi off and no slowdown.
