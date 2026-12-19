# Task 04 — Holds, History, Tools & SPC, charts

## 1. What was built

The three missing screens and the dashboard. On **Holds** an engineer releases, reworks or scraps a held
lot, and answers requests from the AI assistant. **Lot history** shows every event of a lot. **Tools &
SPC** shows blocked machines, warnings, the yield per machine and a control chart with Cpk. The **Lots**
page now starts with four numbers and three charts. All charts are SVG that the server writes into the
page, so there is no chart library and no JavaScript.

**Left for later on purpose:** SPT-02 still takes a typed measurement, so its new track-outs have source
`Web` (Task 06). The blocked banner knows one reason, out of spec; the alarm comes in Task 06. The
"Simulate AI request" button stands in for the real AI until Task 07.

## 2. File by file

### Domain

**`Domain/ReasonText.cs`** (new)
- One place that checks a reason: not empty, at most 500 characters (R6, R12).
- It is in the domain, so the web pages now and the AI assistant later get the same message. Without it,
  a longer text would fail as a database error.
- A browser counts a line break as one character but sends two. The text is cleaned first, so a reason
  that just fits the form is not refused.

**`Domain/SpcStatistics.cs`** (new)
- Mean, sample standard deviation and Cpk, all in `decimal`. Section 6 explains the ideas.
- `Math.Sqrt` exists only for `double`, so the value is converted for that one call and straight back.
- Cpk is `null` with fewer than 2 runs, and when all runs are equal. The standard deviation is 0 then,
  and the formula would divide by zero.

**`Domain/Lot.cs`** (changed)
- `Decide` runs Release, Rework or Scrap. `RequestDisposition` is all the AI may do (R10).
- `ApproveRequest` marks the request Approved **first** and then runs the decision. The decision rejects
  every request that is still Pending, so the order matters (R6, R11).
- `CheckDecision` now has all checks in one place. A decision that would be refused cannot be requested
  either.
- `CanRework` is also used by the page, so it does not offer a choice that would be refused.

**`Domain/DispositionRequest.cs`** (changed)
- `Approve` and `Reject` store the answer, who gave it and when.
- A request can be answered only once.

**`Domain/Equipment.cs`** (changed)
- `Clear` unblocks a machine and adds a `Cleared` event with the engineer's comment (R12).
- It refuses a machine that is not blocked.

**`Data/MesDbContext.cs`** (changed)
- The comment length now comes from `ReasonText.MaxLength`, so the check and the column cannot differ.
- It is still 500. The database model did not change and there is no migration.

### Services

**`Services/LotService.cs`** (changed)
- Five new write methods: `DecideAsync`, `RequestDispositionAsync`, `ApproveRequestAsync`,
  `RejectRequestAsync` and `ClearMachineAsync`. Each checks the role, loads, calls the domain, saves once.
- `CheckEngineer` gives the messages from the prototype, e.g. "Only an engineer can clear a machine" (R9).
- `LoadLotWithRequestsAsync` also loads the requests. Without it, a direct decision would leave a pending
  request open.
- `CompareRowVersionOnSave` is used for creating **and** for rejecting a request. Neither changes a column
  of the lot, so EF Core would send no update for it and never compare the `RowVersion` (R7). Marking one
  column as changed forces the comparison. It also gives the lot a **new** `RowVersion`, on purpose: an
  engineer with an older form open gets the R7 message and sees the new request, or its answer, first.

**`Services/ReportingService.cs`** (new)
- All numbers for the cards, charts and tables, written in LINQ. It only reads, so it has no role check.
- Task 05 moves several of these queries into SQL views. The pages should not notice, because the result
  types stay the same.
- Track-outs per hour are grouped in C#, not in SQL, because the local hour depends on the computer's time
  zone and the database holds UTC.
- SPC numbers are per machine, step **and recipe version**. Two versions have different limits, so one Cpk
  for both would mean nothing.
- Completed lots to review are a query, not stored state (R5). They disappear when the machine is cleared.

The next eleven files are small records, one per answer of a service.

**`Services/KpiCounts.cs`** (new)
- The four numbers at the top of the Lots page.
- `Wip` is Waiting plus InProcess. Lots on hold have their own number.

**`Services/WipCount.cs`** (new)
- One step of the route with its waiting, running and held lots.
- `Total` adds the three, so the chart does not repeat the sum.

**`Services/MachineYield.cs`** (new)
- The track-outs of one machine at one step, counted by result.
- `YieldPercent` counts Pass and Warning, because a Warning is inside spec and the lot moves on (R4).
- It is `null` without runs, which the page shows as "—" and not as 0%.

**`Services/HourCount.cs`** (new)
- One hour of the day with its number of track-outs.
- The hour is local time, because that is what people on the line read on the clock.

**`Services/SpcSummary.cs`** (new)
- Runs, mean, standard deviation and Cpk of one machine, step and recipe version.
- Standard deviation and Cpk can be `null`, so "not enough runs" is never shown as 0.

**`Services/SpcPoint.cs`** (new)
- One measurement on the control chart, with its lot, time and result.
- The result is the stored one. The chart does not judge the value again.

**`Services/ControlChart.cs`** (new)
- Everything the chart draws: the summary, the points and the recipe version.
- The recipe version has the limits, the unit and the name of the measurement.
- Its limits always equal the ones copied to the events, because a version is never edited (R15).

**`Services/ControlLimitWarning.cs`** (new)
- One warning line on the Tools page (R4).
- It carries the control limits of the run, not those that are active now.

**`Services/BlockedMachine.cs`** (new)
- A blocked machine, the reason, and the completed lots to review (R5).
- Completed lots have left the line, so they can only be reviewed, not held.

**`Services/DispositionOutcome.cs`** (new)
- What a decision did, so the page can write the message.
- It keeps the kind of hold the lot **had**, because after the decision the lot no longer knows it.

**`Services/LotHistory.cs`** (new)
- A lot with all its events, oldest first.
- It carries the unit of each recipe version, because an event stores its limits but not the unit.

### Pages

**`Pages/Holds/Index.cshtml` + `.cs`** (changed / new)
- Held lots on the left, the decision panel on the right. `/Holds?lot=L0006` opens the panel.
- The forms that decide, approve and reject carry the lot's `RowVersion` in a hidden field (R7).
- An operator sees everything, with a hint. The buttons are not hidden, so you can show that the
  **service** refuses (R9).
- `OnPostSimulateAiRequestAsync` returns 404 outside Development. Hiding a button does not stop a form that
  is sent by hand.

**`Pages/History/Index.cshtml` + `.cs`** (changed / new)
- A lot picker, a short summary and the event table with recipe version, spec limits and source.
- There is no `OnPost` method: history can be read, never changed (R8).
- The lot number comes from the address (`/History/L0001`) or from the picker (`?lotNumber=L0001`).

**`Pages/Tools/Index.cshtml` + `.cs`** (changed / new)
- Blocked banners with the reason, the completed lots to review and "Mark tool checked".
- The five newest control-limit warnings (R4), the yield table and the control chart.
- A machine that ran several recipe versions gets a button for each one.
- A chosen step without runs shows "No track-outs at this step yet", not the chart of another step.

**`Pages/Tools/_ControlChart.cshtml`** (new)
- A **partial**: a piece of page with its own model, like `@include` in Blade.
- `Y(value)` turns a measurement into a height. In SVG, 0 is at the top, so a higher value gets a smaller y.
- All decimal coordinates go through `DisplayText.Number`. SVG needs a decimal point, and German Windows would
  write `12,5`.

**`Pages/Lots/_WipChart.cshtml`** (new)
- One bar per step, stacked by status. All coordinates are whole numbers.
- The letters W, P and H say the same as the colours, so colour is never needed.
- The `<svg>` has `role="img"` and a `<title>` with all its numbers. A screen reader reads that text. The
  other charts do the same.

**`Pages/Lots/_ResultsChart.cshtml`** (new)
- One horizontal bar per machine, stacked by Pass, Warning and Fail.
- The counts stand next to the bar as text, e.g. "P 3 · F 1".
- A machine that ran several steps has several rows, so they are added up first.

**`Pages/Lots/_HourChart.cshtml`** (new)
- One bar per hour, from the first track-out of today up to the current hour.
- The current hour is lighter, because it is still running.
- Late in the day only every 2nd or 3rd hour gets a label, so the labels do not overlap.

**`Pages/Lots/Index.cshtml` + `.cs`** (changed)
- Four cards and three charts above the existing page.
- "Decide hold" now opens the panel of that lot.

**`Pages/DisplayText.cs`** (changed)
- `Time` shows a UTC time as local time.
- `EventType` and `HoldKind` give readable names, e.g. `DispositionRequested` becomes "AI request".
- `Cpk` always writes two decimals, so 0.1 is shown as 0.10.

### Startup, styles and notes

**`Program.cs`** (changed)
- Registers `ReportingService` as scoped, like `LotService`.
- Scoped means one object per request, so both services share the same `MesDbContext`.

**`wwwroot/css/site.css`** (changed)
- The chart colours, the chips for hold kind and source, and the banners on the Tools page.
- The class names end in the enum name (`fill-Fail`), like the chips from Task 03.

**`docs/review-notes.md`** (changed)
- The points that Task 02 left for this task are ticked.
- A new section lists what Tasks 06 and 07 must pick up, and two known limits.

### Tests

**`SpcStatisticsTests.cs`** (new, 7 cases)
- Compares the statistics with numbers worked out by hand. It needs no database.
- One run and equal runs must give no Cpk instead of an error.

**`DispositionRulesTests.cs`** (new, 12 cases)
- The rules on `Lot`, `DispositionRequest` and `Equipment`, also without a database.
- Reasons of 500 and 501 characters, requests, approval, and clearing a machine.

**`DispositionServiceTests.cs`** (new, 17 cases)
- Decisions, requests and clearing through `LotService`, with the real test database.
- The R7 test from PLAN.md: the same lot in two DbContexts, and the second save gives the message.
- Release after a Fail goes to the next step, and a direct decision closes the pending request.
- An old `RowVersion` is refused for decide, approve and reject.
- A request made while the lot is being released is refused, so no pending request is left behind.

**`ReportingServiceTests.cs`** (new, 10 cases)
- The numbers of the cards and charts, counted by hand from the seed table in PLAN.md.
- Two recipe versions on one machine give two summaries, never one mixed Cpk.

**`ToolsPageTests.cs`** (new, 3 cases)
- Calls the page model of the Tools page directly. It is a normal class, so no browser is needed.
- A chosen step without runs gives no chart, never the chart of another step.

**`SimulateAiRequestTests.cs`** (new, 1 case)
- Calls the method behind the button directly, like a form that is sent by hand.
- In Production it must answer 404 before it touches the database.

The next six files come from the independent tester, who wrote them without seeing the developer's
reasoning.

**`DispositionCalls.cs`** (new, helper)
- Short versions of the decision, request and clear calls. Each call has its own `DbContext`, and the
  current `RowVersion` is used unless a test passes an old one.
- `HoldAsync` puts a lot on hold directly in the database. Manual and alarm holds have no service method
  until Tasks 06 and 07, but R6 must already handle them.
- `InsertPendingRequestAsync` stores a request that the service would refuse, so a test can see what
  approving it does.

**`DispositionDecisionTests.cs`** (new, 34 cases)
- Every allowed action for every kind of hold, at a middle step and at the last step: new status, new
  step, and exactly one decision event (R6).
- Rework is refused for other holds and after one rework, but releasing the lot still works.
- Blank reasons, 501 characters, unknown lots and lots that are not on hold are refused. `SaveProbe` shows
  that a refused decision does not even try to save.
- A direct decision closes the request of this lot only, not the one of another lot (Q18).

**`DispositionConflictTests.cs`** (new, 7 cases)
- Two people with the same held lot: two decisions, a decision against a new request, and two answers at
  the same moment. Only the first is saved (R7).
- Request, reject, approve, decide and clear are one save each (R7).
- After every action, all earlier history rows are still the same and exactly one is new (R8).

**`DispositionRequestTests.cs`** (new, 25 cases)
- The assistant may ask for every action, but may not decide, approve or reject. An operator and a machine
  may not ask (R9, R10).
- Approving runs the requested action. Rejecting leaves the hold exactly as it was (R11).
- A request is answered once, even if the lot is on hold again by then.
- If R6 refuses an approval, nothing changes, and the engineer can still reject the request.

**`ClearMachineTests.cs`** (new, 6 cases)
- Clearing needs a comment of at most 500 characters and a machine that is really blocked (R12).
- It unblocks only that machine and releases no lot.
- After clearing, the machine accepts a lot again, and a new failure blocks it again.

**`ReportingNumbersTests.cs`** (new, 15 cases)
- Mean, standard deviation and Cpk against a calculation written in the comment, also for small values in
  µm and for a negative Cpk.
- Track-outs one tick before and after local midnight, so counting by UTC day would fail.
- The review list has only completed lots of exactly that machine, and the banner shows the newest reason
  (R5).
- A warning keeps the limits of its own run after another recipe version is activated (R4).

### New syntax

| Syntax | Meaning |
|---|---|
| `<partial name="_WipChart" model="..." />` | Shows a partial view with this model. |
| `int Y(int lots) => ...;` inside `@{ }` | A small function that exists only in this view. |
| `<g>` around every `<text>` | `<g>` is an SVG group. Directly inside a C# block, Razor gives `<text>` its own meaning, so the group is needed. |
| `viewBox="0 0 300 170"` | The drawing has its own units. The browser scales it to the card. |
| `dy="4"` | Moves SVG text down a little, to centre it on a line. |
| `lotEvent is { Measurement: decimal value }` | True if it is not null, and gives it a name. |
| `x is decimal percent ? ... : "—"` | The same for one nullable value. |
| `standardDeviation is null or 0` | Two checks in one. |
| `.GroupBy(...).Select(g => new ...)` | `GROUP BY` in SQL. `g.Count(e => ...)` counts part of a group. |
| `.Join(db.RecipeVersions, e => ..., v => ..., (e, v) => ...)` | A SQL join, for a relation without a navigation property. |
| `.CountBy(...)` | Counts items per key, in memory. |
| `lots.GetValueOrDefault(key)` | The value, or 0 if the key is missing. |
| `db.Entry(lot).Collection(...).LoadAsync()` | Loads a list for an object that is already in memory, like `$lot->load('requests')`. |
| `.Include(l => l.DispositionRequests.Where(r => ...))` | Loads only some rows of the list, here the pending requests. It does not filter the lots. Like `with(['dispositionRequests' => fn ($q) => $q->where('status', 'Pending')])`. |
| `.Include(l => l.Events.OrderBy(...)).ThenInclude(e => e.RouteStep)`, then the same `Include` with `.ThenInclude(e => e.Equipment)` | `ThenInclude` goes one level deeper along one path. A second path starts again from `Include`. The events are still loaded once. Like `with(['events' => fn ($q) => $q->orderBy('id')->with('routeStep', 'equipment')])`, where both paths fit in one closure. |

In the tests:

| Syntax | Meaning |
|---|---|
| `ReadAsync<T>(Func<ReportingService, Task<T>> read)` | The parameter is a function. `T` is whatever type that function returns. |
| `[InlineData(..., null)]` with `int? expectedStep` | One line of test data. The `?` allows `null`, here "no step". |
| `[InlineData(1007, 1004, 4.242641, 0.8642)]` | An attribute cannot hold a `decimal`, so the numbers are written as `double` and xUnit converts them for the `decimal` parameters. |
| `rowVersion ??= await ...` | Fills the variable only if it is null, like `??=` in PHP. |
| `Assert.Equal((1, 1, 1), (a, b, c))` | Compares several values at once. `(a, b, c)` is a tuple: a few values without a class. |
| `Assert.InRange(time, start, DateTime.UtcNow)` | The time must lie between the two. The exact moment is not known in advance. |
| `closed.DecidedAt!.Value` | The value inside a nullable type. The `!` tells the compiler that it is not null here. |
| `(decimal)mean` | Converts the `int` to a `decimal`. |
| `HashSet<string>`, `before.Except(now)` | A set without duplicates, and "everything in `before` that is not in `now`". |
| `.Concat(...)`, `.ToHashSet()` | Puts two lists one after the other, and makes a set of the result. |
| `day.AddTicks(-1)` | The smallest step before that time. A tick is 100 nanoseconds. |
| `FindAsync(id)` | Loads one row by its primary key, like `Model::find($id)`. |

## 3. Laravel comparison

| .NET | Laravel |
|---|---|
| Partial view with `@model` | `@include('chart', ['steps' => ...])` |
| `ReportingService` with LINQ | A query class with `DB::table()->groupBy()` |
| `GroupBy` before `ToListAsync` / after it | Query builder `groupBy` (SQL) / Collection `groupBy` (PHP) |
| Records such as `SpcSummary` | Readonly DTO classes |
| `Entry(lot).Collection(...).LoadAsync()` | `$lot->load('dispositionRequests')` |
| `environment.IsDevelopment()` | `app()->isLocal()` |
| `return NotFound()` | `abort(404)` |
| `asp-page-handler="Approve"` on a button | `formaction="..."` with its own route |
| `ToLocalTime()` when showing | `->timezone(...)` on a Carbon date |

## 4. Interview questions

**Why are the charts drawn on the server?**
They are small and only need numbers that the server already has. There is no library to load, they work
offline, and the numbers are in the HTML, where a test or a screen reader can read them. For zooming or
live updates I would use a JavaScript library.

**Rejecting a request does not change the lot. Why check its `RowVersion` at all?**
The engineer answered what was on the screen. If someone released the lot in the meantime, that answer no
longer fits. EF Core only compares the `RowVersion` of rows it updates, so I mark one column as changed to
force the comparison. Creating a request does the same. Both also give the lot a new `RowVersion`, so an
older form of another engineer is refused too. Without that line, tests fail (section 5 shows it).

**What is the difference between control limits and spec limits?**
See section 6. In short: spec limits are what the customer accepts, control limits are what is normal for
the process.

## 5. Check output

`...` marks lines that were left out. `$b` is a temporary folder outside the repo.

```
> dotnet build MiniMes.slnx -nologo
...
Build succeeded.
    0 Warning(s)
    0 Error(s)
```

```
> dotnet test MiniMes.slnx --no-build -nologo --logger "console;verbosity=normal"
...
  Passed MiniMes.Tests.SpcStatisticsTests.Cpk_IsTheDistanceToTheNearestLimitOverThreeStandardDeviations [2 ms]
  Passed MiniMes.Tests.SpcStatisticsTests.Cpk_AllRunsEqual_IsNullInsteadOfADivisionByZero [< 1 ms]
  Passed MiniMes.Tests.DispositionRulesTests.R11_Approve_MarksTheRequestApprovedAndRunsTheRequestedAction [< 1 ms]
  Passed MiniMes.Tests.SimulateAiRequestTests.R10_SimulateAiRequest_InProduction_IsNotFound [307 ms]
  Passed MiniMes.Tests.ReportingServiceTests.ControlChart_HasStatisticsAndPointsInTimeOrder [47 ms]
  Passed MiniMes.Tests.ReportingNumbersTests.Spc_FourSeededRuns_MatchTheHandCalculation [7 ms]
  Passed MiniMes.Tests.ReportingNumbersTests.TrackOutsPerHour_AroundLocalMidnight_CountsOnlyTheLocalDay [58 ms]
  Passed MiniMes.Tests.ToolsPageTests.Chart_IsOfTheChosenStep_NeverOfAnotherOne(chosenStep: 30, expectedStep: null) [32 ms]
  Passed MiniMes.Tests.DispositionServiceTests.R6_DirectDecision_ClosesThePendingRequestAsRejected [110 ms]
  Passed MiniMes.Tests.DispositionServiceTests.R6_ReleaseAfterAFail_MovesToTheNextStep [74 ms]
  Passed MiniMes.Tests.DispositionServiceTests.R7_SameLotInTwoDbContexts_TheSecondSaveGivesTheMessage [49 ms]
  Passed MiniMes.Tests.DispositionServiceTests.R6_ReasonOver500Characters_GivesAClearMessageAndSavesNothing [168 ms]
  Passed MiniMes.Tests.DispositionRequestTests.R10_Assistant_CanRequestEachAction_AndTheLotStaysOnHold(action: Scrap) [35 ms]
  Passed MiniMes.Tests.DispositionDecisionTests.R6_Rework_AfterASecondFail_IsRefused_ButReleaseStillWorks [227 ms]
  Passed MiniMes.Tests.DispositionConflictTests.R7_RequestSavedFirst_ADecisionFromTheOldDbContextGivesTheMessage [58 ms]
  Passed MiniMes.Tests.DispositionConflictTests.R8_DecisionsRequestsAndClearing_OnlyAddHistory [333 ms]
  Passed MiniMes.Tests.ClearMachineTests.R12_Clear_UnblocksOnlyThisMachine_AndReleasesNoLot [229 ms]
...
Test Run Successful.
Total tests: 481
     Passed: 481
 Total time: 54.9066 Seconds
```

```
> dotnet ef migrations has-pending-model-changes --project src/MiniMes.Web --no-build
No changes have been made to the model since the last migration.

> powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\sql.ps1 "SELECT MigrationId FROM __EFMigrationsHistory" -Database MiniMes_Tests
MigrationId
-----------
20261219124821_InitialCreate
...
```

**Does the test really catch the R7 trap?** The developer removed the line in `CompareRowVersionOnSave` for
a moment and ran only `DispositionServiceTests`:

```
> dotnet test MiniMes.slnx -nologo --filter "FullyQualifiedName~DispositionServiceTests" --logger "console;verbosity=normal"
...
  Failed MiniMes.Tests.DispositionServiceTests.R7_OldRowVersion_GivesTheMessageAndSavesNothing(action: "reject") [230 ms]
  Failed MiniMes.Tests.DispositionServiceTests.R10_Request_LotReleasedAtTheSameMoment_IsRefused [186 ms]
Total tests: 17
     Passed: 15
     Failed: 2
```

The line was put back straight away. The full run above is newer and has it.

**Browser checks.** A script seeds `MiniMes` again, starts the app, drives headless Edge, and compares the
page with the expected texts and the charts with SQL:

```
> powershell -NoProfile -ExecutionPolicy Bypass -File "$b\with-app.ps1" -Script "$b\task-04-tools.mjs"
...
PASS fresh seed: KPIs 3/0/2/0, the three charts match SQL
PASS control chart SPT-02 step 20 v2 matches SQL: n 3, mean 1005, sd 1.0000, Cpk 3.33; L0001 1004 Pass, L0004 1005 Pass, L0003 1006 Pass
PASS control chart SPT-03 step 20 v2 matches SQL: n 1, mean 1001, sd -, Cpk -; L0002 1001 Pass
PASS a chosen step without runs: message, and no chart of another step
PASS demo step 1: L0006 created, 201 at step 10, moved to step 20
PASS demo step 2: step 30 rejected
PASS after 1030 on SPT-02: KPIs 1/3/2/1, the three charts match SQL
PASS control chart SPT-02 step 20 v2 matches SQL: n 4, mean 1011.25, sd 12.5266, Cpk 0.10; L0001 1004 Pass, L0004 1005 Pass, L0003 1006 Pass, L0006 1030 Fail
PASS operator sees Holds and Tools, and is refused: decide, approve, reject, clear
PASS missing reason and 501 characters refused, form has maxlength 500
PASS AI request #1 approved: L0003 waits at step 30
PASS AI request #2 rejected: L0004 stays on hold; the old tab gets the R7 message
PASS a direct decision closed request #3 as Rejected (SQL)
PASS demo step 5: L0006 reworked, history shows the full chain with source Web
PASS SPT-02 marked as checked, comment saved
PASS control chart SPT-02 step 20 v2 matches SQL: n 5, mean 1011, sd 10.8628, Cpk 0.12; L0001 1004 Pass, L0004 1005 Pass, L0003 1006 Pass, L0006 1030 Fail, L0006 1010 Warning
PASS 1010: warning alert on Tools, the lot is not held
PASS second fail: Rework is not offered; L0006 scrapped
PASS release after a fail: L0005 moves on to step 20
PASS at the end: KPIs 1/2/2/2, the three charts match SQL
PASS history: lot picker, unknown lot, Equipment chip
PASS no sideways scrolling, tables fit, every chart has an accessible title
PASS no page request left localhost (ignored 178 from the local antivirus), no script errors
App stopped
```

**The Wi-Fi was on during this run.** The run with Wi-Fi off is done by hand by the owner. The ignored
requests come from the antivirus on this computer, which adds its own script to every page.

This run repeated all checks but took only the four Tools pictures again. The other pictures are from an
earlier run of the same steps, just before midnight.

| Screenshot in `docs/screenshots/` | What it shows |
|---|---|
| `task-04-lots-fresh.png` | The dashboard on seed data: 3 in progress, 0 on hold, 2 completed; three charts |
| `task-04-tools-fresh.png` | SPT-02 with three good runs: mean 1005, Cpk 3.33, all machines Ready |
| `task-04-lots-after-fail.png` | After 1030: 3 on hold (red H), a dark red F 1 for SPT-02, badges 3 and 1 |
| `task-04-operator-refused.png` | Three held lots, the panel for L0006, and the red "Only an engineer can release..." |
| `task-04-ai-request.png` | Amber message; request #1 from `ai-assistant` with the purple Mcp chip |
| `task-04-tools-blocked.png` | SPT-02 blocked, with the reason and L0001 to review; the operator is refused; the failed point is above the USL |
| `task-04-missing-reason.png` | The engineer sent only spaces: "Add a reason for the decision" |
| `task-04-history-approved.png` | L0003: hold, AI request (Mcp), then Release "Approved AI request #1" |
| `task-04-ai-rejected.png` | "AI request #2 rejected. L0004 stays on hold." |
| `task-04-two-tabs-r7.png` | The old tab: "This lot was changed by someone else"; no Rework for a contained lot |
| `task-04-rework.png` | "L0006 sent to rework. It is waiting to redo step 20." |
| `task-04-history-rework.png` | The whole chain of L0006: created, 201 Pass, 1030 Fail, hold, rework |
| `task-04-tool-checked.png` | SPT-02 cleared; the red banner is gone and the status is Ready |
| `task-04-tools-warning.png` | 1010: the amber warning line and an orange point labelled "L0006 Warning" |
| `task-04-scrap.png` | "L0006 scrapped"; L0004 is held because it also ran on LTH-01 |
| `task-04-release.png` | "L0005 released as is and moved to step 20." |
| `task-04-lots-end.png` | Pass, Warning and Fail together in the results chart; L0006 Scrapped |
| `task-04-history-seeded.png` | L0001 from start to Completed, with the green Equipment chip at step 20 |

**The database after the earlier run** (the same steps, before midnight):

```
> powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\sql.ps1 "SELECT r.Id, l.LotNumber, r.RequestedAction, r.Status, r.RequestedBy, r.Source, r.DecidedBy FROM DispositionRequests r JOIN Lots l ON l.Id = r.LotId ORDER BY r.Id"
Id LotNumber RequestedAction Status RequestedBy Source DecidedBy
-- --------- --------------- ------ ----------- ------ ---------
1 L0003 Release Approved ai-assistant Mcp eng.tan
2 L0004 Release Rejected ai-assistant Mcp eng.tan
3 L0004 Release Rejected ai-assistant Mcp eng.tan
...

> powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\sql.ps1 "SELECT e.Code, v.Type, v.UserName, v.Comment FROM EquipmentEvents v JOIN Equipment e ON e.Id = v.EquipmentId ORDER BY v.Id"
Code Type UserName Comment
---- ---- -------- -------
SPT-02 Blocked system L0006: AlN thickness 1030 nm is outside spec 985–1015 nm on SPT-02.
SPT-02 Cleared eng.tan Target replaced, test wafer 1001 nm
...
```

Afterwards `MiniMes` was dropped and seeded again.

### Showing R7 on the Holds page

1. Fail a lot on SPT-02, switch to Engineer and press "Simulate AI request". It asks for L0003.
2. Open `/Holds?lot=L0003` in a second tab.
3. In the first tab, reject the request. L0003 stays on hold, but its `RowVersion` is new.
4. In the second tab, confirm a decision. It says "This lot was changed by someone else. Reload and try
   again."

**Two decisions on the same lot give another message.** The first decision ends the hold. The second tab
then gets "L0003 is not on hold, so there is nothing to decide.", because the service loads the lot as it
is now and checks the rules before it saves. The exact R7 text appears when the lot is still on hold but has
changed, for example after a new AI request. Nothing wrong is saved in either case.

## 6. SPC in plain words (for the interview)

**SPC** means statistical process control. Every process varies a little. SPC draws each measurement on a
chart, so you see a machine drift **before** it makes bad product.

**Spec limits** (LSL, USL) come from the customer or the design: outside them the wafer is bad. Here that
is a Fail, and the lot goes on hold. **Control limits** (LCL, UCL) describe the process: inside them the
variation is normal. They are tighter. A value between the two is still good product, but a sign that
something changed. Here that is a Warning: the lot moves on and an engineer looks at the machine. In a real
fab the control limits are usually calculated from past runs (often mean ± 3 standard deviations). In this
demo they are part of the recipe version.

**Standard deviation** says how far the runs usually are from their mean.

**Cpk** says how well the process fits inside the spec limits:

`Cpk = min(USL − mean, mean − LSL) / (3 × standard deviation)`

- It looks at the **nearest** limit, so a process that is off centre scores lower.
- 1.0 means the nearest limit is 3 standard deviations away. 1.33 (4 of them) is a common target. Below 0,
  the mean itself is outside spec.
- Example from the demo: 1004, 1005 and 1006 nm give mean 1005, standard deviation 1 and
  Cpk (1015 − 1005) / 3 = 3.33. After one run with 1030 it falls to 0.10.
- Three runs are far too few for a real decision. The demo only shows how the number is made.
