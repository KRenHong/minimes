# Task 06 — Simulated machine (SECS/GEM style) + Equipment page

## 1. What was built

SPT-02 now behaves like a machine that talks to the MES. When a lot is tracked in on it, the MES saves
the track-in together with a **S2F41 "Start"** message (lot, recipe, version) and then sends that
message. A simulator that runs inside the web app answers **S2F42 "Accepted"**, waits
`Simulator:RunDelaySeconds` (5 s), and reports **S6F11 "ProcessComplete"** with a measurement. The MES
stores the report together with the automatic track-out it causes (user `SPT-02`, source `Equipment`),
and answers **S6F12**. An engineer chooses the next result on the Equipment page (Normal, Drift, Out of
spec; back to Normal after one run) and can make SPT-02 send an alarm (**S5F1**). The MES answers
**S5F2**, blocks SPT-02, writes an `Alarm` machine event and holds every lot running on it with
`HoldKind = EquipmentAlarm`; the run's late S6F11 is logged and changes nothing. Nobody can type a
measurement for SPT-02 any more (R3, decision Q6), and a machine can only report its own run, through
its S6F11 (Q13). The Equipment page shows machine cards and the message log; the Lots page shows
"Waiting for SPT-02 to report (S6F11)…" and reloads every 2 seconds while SPT-02 runs a lot (6 seconds
when the page shows a banner, so it can be read). There is no network connection: the "cable" is two
in-memory queues.

**Deviations from PLAN.md and the execution plan, and why:**
- **The simulator reads the recipe limits from the MES database.** To play Normal / Drift / Out of spec
  it must know the limits, and the S2F41 body (PLAN.md: lot, recipe, version) does not carry them. A
  real machine would not know the MES's spec limits; this is a demo shortcut, and only the simulator
  does it.
- **`LotService` got a second constructor parameter, `IEquipmentGateway`.** The track-in must send
  S2F41 after its save, so the service needs the gateway. Every test that writes `new LotService(db)`
  now writes `new LotService(db, new RecordingGateway())` (a mechanical change in 12 test files). Some
  earlier tests also had to change for the R3 ban and Q13; they are listed with the reason in
  "Existing tests that changed" below. No assertion was removed or weakened.
- **Files beyond the execution plan's list:** `Services/EquipmentService.cs` (the Equipment page's
  simulator controls, so the page model holds no rules), `Equipment/PendingRun.cs` (one record per
  file), `Equipment/SimulatedMeasurement.cs` (the arithmetic, unit-testable without a clock),
  `Pages/PageRefresh.cs` (2 s or 6 s), `Services/BlockedMachine.cs` + `ReportingService.cs` (the alarm
  reason on Tools), `Pages/Tools/Index.cshtml`, `_Layout.cshtml`, `DisplayText.cs`, and the test files
  besides `EquipmentFlowTests`.
- **The S6F12 acknowledgement is sent after the save, not before.** A real host acknowledges at once.
  Here the order in the log is always S6F11 then S6F12, and S6F12 means "stored".
- **A report whose save meets an R7 conflict is tried once more** (R13/R14 with R7). The machine will
  not send its report again, so the handler retries once with fresh data. Any other failure is not
  retried. Before a second try or storing the message alone, the handler checks whether the message
  is already stored, so one message gives one row and its effects at most once (R8). The way out when
  a report is only logged is in the known limits (review notes).
- **No new column for the message identity.** Real SECS has "system bytes" (a transaction id) in each
  header. Here a received message gets its receipt time (`SecsMessage.ReceivedAtUtc`), which becomes
  the stored row's `Timestamp`; machine + stream + function + that time identify it. No migration.
- **`public partial class Program { }` stays although .NET 10 makes it redundant.** Since .NET 10 the
  web SDK generates `public partial class Program` itself, and analyzer ASP0027 (severity Information,
  so no build warning) suggests removing the line. Decision Q25 asks for the line, so it stays, with a
  comment that says this. The owner may remove it; the tests work either way.
- **`_Layout.cshtml` got one line**, `@await RenderSectionAsync("Head", required: false)`, so a page can
  add `<meta http-equiv="refresh">` to the head. The execution plan said 06 should not edit the layout;
  that rule was for parallel worktrees, which Q30 rejected.
- **Five new review-note lines** (`docs/review-notes.md`, "From Task 06"): an S6F11 is matched to the
  lot, not to a particular run; pending runs are lost on restart; a report whose save fails without
  being applied is only logged; a received message is recognised by its receipt time, not by system
  bytes; the simulator does not send a refusal for a start command it does not accept.

## 2. File by file

### Equipment (new folder, namespace `MiniMes.Web.Equipment`)

**`Equipment/SecsMessage.cs`** (new)
- A `record` with `Stream`, `Function`, `Name`, `EquipmentCode`, `LotId`, `Body` (PLAN.md section 9).
  `Code` gives "S2F41". A record compares by value and is immutable, which fits a message.
- Static factory methods for the six messages (`Start`, `Accepted`, `ProcessComplete`, `Acknowledged`,
  `AlarmReport`, `AlarmAcknowledged`), so each message is built in one place, with the same body formats
  as the seeded rows (`{"lot":"L0006","recipe":"ALN-1000","version":2}`).
- `ReadText` / `ReadDecimal` / `ReadInt` read one value from the JSON body and return `null` for
  anything odd (not JSON, missing, wrong type): a machine can send anything, and a bad message must be
  logged, not crash the handler. Each reader is a row of plain `if` statements with early returns.
  `ReadValue(property) is not { } value` means "if there is no value, stop"; when there is one, it
  is now in `value` as a plain `JsonElement` (not nullable any more). `JsonElement.Clone()` is
  needed because the value would die with the `JsonDocument`, which `using` disposes at the end of
  the method.

**`Equipment/IEquipmentGateway.cs`** (new)
- The MES's end of the connection: `SendAsync(message)` (MES → machine) and `ReadFromEquipmentAsync()`
  (machine → MES) as an `IAsyncEnumerable<SecsMessage>`, which `await foreach` reads one message at a time.
- `LotService` and `EquipmentMessageHandler` only know this interface. A real HSMS implementation could
  replace the simulated one without changing them.

**`Equipment/SimulatedEquipmentGateway.cs`** (new)
- Two `Channel<SecsMessage>` queues, one per direction. A channel is a thread-safe queue whose reader
  can `await` the next item without blocking a thread.
- The interface methods are the MES's side; `ReadFromHostAsync` and `SendToHostAsync` are the machine's
  side, used only by the simulator. Unbounded channels: writing never waits.

**`Equipment/SimulatedResult.cs`**, **`SimulatorOptions.cs`**, **`PendingRun.cs`** (new)
- `SimulatedResult`: Normal, Drift, OutOfSpec (PLAN.md section 4, not stored).
- `SimulatorOptions.RunDelaySeconds` is bound to the `Simulator` section of `appsettings.json` (Q24). It
  is a `double` because `DateTime.AddSeconds` takes one; it is a duration, not a measurement.
- `PendingRun`: a run the machine has started, with its measurement (decided at the start) and the time
  its S6F11 is due.

**`Equipment/SimulatorState.cs`** (new)
- A singleton holding the next-result setting per machine, the pending runs, the alarm requests and the
  seeded `Random` (seed 2600). Nothing is in the database: an app restart forgets it all.
- Web requests and the simulator use it at the same time from different threads, so every method runs
  inside `lock (_lock)`. `_lock` is a `System.Threading.Lock` (new in .NET 9): `lock` lets only one
  thread at a time into the block. `Random` is not thread-safe either, so it is used inside the lock too.
- `TakeNextResult` returns the setting and resets it to Normal (R13: one run only). `TakeDueRuns`
  removes what it returns, so a run is reported exactly once.

**`Equipment/SimulatedMeasurement.cs`** (new)
- Pure arithmetic on a `RecipeVersion`, so it is unit-tested without a clock or database. The random
  part comes in as a whole number from −100 to 100, so no `double` is used for the measurement.
- Normal: target ± up to 60 % of the distance to the control limit on that side (always a Pass).
  Drift: a quarter of the way from UCL to USL (1009.75 at step 20), or below the LCL when UCL = USL
  (step 50). Out of spec: exactly 1030 at step 20, otherwise USL + 5 % of the spec width.
- Rounded to 4 decimals, like the column.

**`Equipment/EquipmentSimulator.cs`** (new, `BackgroundService`)
- Plays SPT-02. `ExecuteAsync` runs two loops at the same time with `Task.WhenAll`: one reads commands
  from the MES, the other is a clock (`PeriodicTimer`, every 100 ms) that sends due S6F11s and requested
  S5F1s.
- On S2F41: first check it, through a short DI scope: the lot in the command must be InProcess **on this
  machine** (its `CurrentEquipment.Code` is the command's machine), and the command must name the
  recipe version the lot was started with. The limits are found through the
  lot's `CurrentRecipeVersionId`, not by recipe name (a name has no unique index). Only then send
  S2F42, take the next result, compute the measurement, add a `PendingRun`. A command that fails the
  check gets no S2F42 and no run, only a log line (a real machine would answer S2F42 with an HCACK
  code other than 0; this demo has no refusal message). Alarms go out before due runs in the same
  tick, so an alarm asked for during a run always reaches the MES before that run's S6F11.
- `message is { Stream: 2, Function: 41 }` is a **property pattern**: true when `message` is not null
  and its `Stream` is 2 and its `Function` is 41.
- Every message and every tick is wrapped in `try/catch` with a log line. Since .NET 6 an exception that
  leaves `ExecuteAsync` is logged and **stops the whole app** (before .NET 6 the service just died
  silently). The `when (!stoppingToken.IsCancellationRequested)` filter lets the normal "app is stopping"
  cancellation through.

**`Equipment/EquipmentMessageHandler.cs`** (new, `BackgroundService`)
- The MES side. `await foreach` over the machine → MES stream, one message at a time, in order.
- S6F11 → `LotService.ReportProcessCompleteAsync`, then reply S6F12. S5F1 → `ReportAlarmAsync`, then reply
  S5F2. Anything else (S2F42) is only stored. A reply is stored first, then sent.
- Every database action gets its own scope from `IServiceScopeFactory`: `LotService` and `MesDbContext`
  are scoped (one per request), and this class lives as long as the app.
- Each message is stamped when it is read: `sent with { ReceivedAtUtc = DateTime.UtcNow }` (`with` copies
  a record with one property changed). That receipt time is stored as the row's `Timestamp`, also on a
  second try, so the message can be recognised later. It is also the time of the events the report
  causes (the TrackOut, the holds, the Alarm event), because the handler passes it to
  `ReportProcessCompleteAsync` and `ReportAlarmAsync` as `utcNow`: they happened when the machine
  reported. Outgoing rows (S2F41, S6F12, S5F2) keep their own send time.
- If saving the report fails, the rule is **one message, one row, its effects at most once** (R8):
  - An **R7 conflict** (`DomainException` with `IsConflict`, caught with the exception filter
    `catch (DomainException e) when (e.IsConflict)`) saved nothing. The machine will not send the
    report again, so the handler **tries once more** in a fresh scope, which reads the lots as they are
    now, with their current RowVersion. Then the lot is tracked out or held, or, if it is no longer
    InProcess on that machine, only the message is stored (R13).
  - A **rule refusal** would refuse again: no second try.
  - **Any other error** (e.g. the database) may come after the commit, when everything is already
    stored: no second try.
  - Before a second try, and before storing the message alone, `IsStoredAsync` looks in a fresh scope
    for a row with the same machine, stream, function and receipt time. If it is there, the save did
    commit, and nothing more is done. If it is not there in the end, the message is stored alone (PLAN
    section 9: every message is stored). The reply (S6F12 / S5F2) is sent in every case.
  - The normal path costs nothing extra: the check only runs after a failure.
- A late S6F11 (the lot is no longer InProcess there) is a normal outcome: one save, a `LogInformation`
  line, the reply.
- **Recovery** when a report is only logged: an S6F11 leaves the lot InProcess on SPT-02 with no pending
  run; an S5F1 leaves SPT-02 unblocked. An engineer sends an alarm on the Equipment page (it holds the
  lot as EquipmentAlarm and blocks SPT-02), clears SPT-02 on Tools, and releases the lot to run the step
  again. Listed as a known limit in `docs/review-notes.md`.
- A message from an unknown machine cannot be stored (the machine is a foreign key), so it is written to
  the app log and the loop goes on.

### Domain

**`Domain/Lot.cs`** (changed)
- `TrackOut` (R3, Q6): on a simulated machine only the machine itself may report: source `Equipment` and
  user = machine code. Anyone else gets "SPT-02 reports the measurement itself (S6F11). It cannot be
  entered by hand. Wait for the machine to report." The check comes before anything changes.
- `TrackOut` (R3, Q13), the other way round: source `Equipment` is refused when the lot's current
  machine is not simulated. On a simulated machine the first check already refuses every code but its
  own. Together: SPT-02 cannot report for L0004 on TRM-01, and no machine reports on a normal machine.
- `IsInProcessOn(machine)` (R13): a report only counts while the lot is still InProcess on that machine.
- `HoldForAlarm(machine, alarmText, utcNow)` (R14): holds a lot running on the machine with
  `EquipmentAlarm`, at the same step, using the existing `PutOnHold`. R6 already releases such a hold to
  the same step and refuses rework.

**`Domain/DomainException.cs`** (changed)
- New `IsConflict` (init property, default false). `LotService.SaveAsync` sets it for R7's "This lot
  was changed by someone else", so the message handler can retry only a conflict. The type stays
  `DomainException`, so every page and test that expects that type is unchanged.

**`Domain/Equipment.cs`** (changed)
- `RaiseAlarm` (R14): `NeedsCheck = true` and an `Alarm` event "Alarm (S5F1): Chamber pressure high",
  with the machine code as the user.

### Services

**`Services/LotService.cs`** (changed)
- `TrackInAsync` (R2, R13, R7): on a simulated machine it adds the S2F41 row to the same save as the
  track-in, and calls `gateway.SendAsync` only after `SaveAsync` worked. If the save fails, nothing was
  sent and no row exists. It now returns the lot, so the page can word its message. The step and
  recipe version for S2F41 are taken with the pattern `lot is not { CurrentStep: { } step,
  CurrentRecipeVersion: { } version }`: it names both and proves to the compiler that neither is null,
  without a `!`.
- `TrackOutAsync` (the typed value) allows only Operator and Engineer. Q13: the Equipment role's only
  way to track out is `ReportProcessCompleteAsync`, i.e. an S6F11.
- `ReportProcessCompleteAsync` (R13, R3, R7): Equipment role only. Stores the S6F11 row; if the lot is
  unknown or no longer InProcess on that machine, saves only the row and returns `null`; otherwise runs
  the track-out (with containment and block on a Fail) in the same save.
- `ReportAlarmAsync` (R14, R7): the S5F1 row, the alarm event, the blocked machine and every held lot in
  one save. `LogMessageAsync` (R8) stores a message that changes nothing else; an unknown lot is stored as
  `LotId = null` (the column is a foreign key).
- The track-out logic moved into a private `ApplyTrackOutAsync`, shared by the typed and the reported
  measurement. It checks `machine is null` and throws `InvalidOperationException` (never happens: the
  domain refused it already) instead of using `!`. Small helpers `FindMachineAsync`,
  `FindLotNumberAsync`, `AddMessage`, `ReceivedOrNow` (the receipt time of a received message, else now).
- `IsStoredAsync(message)` (R8): is a message from that machine with this stream, function and receipt
  time already stored? Uses the existing index on `(EquipmentId, Timestamp)`.

**`Services/EquipmentService.cs`** (new, scoped)
- For the Equipment page: `SetNextResultAsync` and `SendAlarmAsync` (engineer only, R9, via
  `EngineerCheck`; the machine must exist and be simulated; an undefined enum number is refused),
  `GetNextResult`, `GetPendingRuns`, and `GetMessagesAsync(count)`, newest first by `Id`.
- It changes the singleton `SimulatorState`; a scoped service may depend on a singleton (not the other
  way round).

**`Services/BlockedMachine.cs`**, **`Services/ReportingService.cs`** (changed)
- `BlockedMachine(Code, FailReason, AlarmReason, LotsToReview)`: the newest **open** Blocked event (R5)
  and the newest open Alarm event (R14), "open" meaning no Cleared event came after it
  (`!machine.Events.Any(c => c.Type == Cleared && c.Id > e.Id)`). Both can be set: a machine that failed
  a lot can report an alarm before anyone clears it, and the failed measurement still stands.
- `HasFail`, `HasAlarm` and `Reason` (fail first, else alarm) are computed properties in the record's
  body, so the older tests that read `Reason` are unchanged.

### Pages

**`Pages/Equipment/Index.cshtml`** (was a placeholder) **+ `Index.cshtml.cs`** (new)
- Machine cards: code, name, qualified steps, "Simulated" badge, state Idle / Processing L0006 /
  Blocked with its reasons (out-of-spec, alarm, or both). Blocked wins over Processing.
- SPT-02 has the next-result buttons (Normal / Drift / Out of spec; the active one is blue) and
  "Send alarm (S5F1)". Buttons instead of a dropdown: the 2-second reload would undo a chosen-but-unsent
  dropdown value. Operators see a hint, and the service refuses them (as on Tools).
- Message log (last 50, newest first): local time with seconds, direction ("MES → SPT-02" /
  "SPT-02 → MES"), code, name, lot, body. `<meta http-equiv="refresh">` in the head, with the seconds
  from `PageRefresh`.
- Inside `namespace MiniMes.Web.Pages.Equipment` a plain `Equipment` means that namespace (Q31), so the
  entity is written `Domain.Equipment`.

**`Pages/Lots/Index.cshtml`** + **`.cshtml.cs`** (changed)
- On a simulated machine the track-out panel shows the limits and "Waiting for SPT-02 to report
  (S6F11)…" with a spinner, and no form. `RefreshWhileRunning` adds the meta refresh while a lot is
  InProcess on a simulated machine, but **not while a form is open**: the track-in panel, or the
  track-out panel of a lot on a normal machine. A reload would throw away what someone types. The
  track-out panel of the lot on SPT-02 itself has no form, so it does reload. (With no panel open the
  page still reloads; the "New lot" field holds only the wafer count, 25 by default.)
- The track-in message on SPT-02 says that S2F41 was sent.

**`Pages/PageRefresh.cs`** (new)
- `SecondsFor(TempData)`: 2 seconds, or 6 when the page shows a banner. A banner lives in TempData and
  is gone after one reload, so with 2 s it vanished almost at once.
- `TempData.Peek` reads without removing, so `_Layout` still shows the banner on this page.

**`Pages/Tools/Index.cshtml`** (changed): the blocked banner says "after an equipment alarm (S5F1)" or
"after an out-of-spec result", or "after an out-of-spec result and an equipment alarm (S5F1)" when
both are open (review-notes Task 04 line, ticked), with each open reason on its own line. The list
"Completed lots that also ran on it need a review" is shown whenever a failed measurement is open (R5,
until the machine is cleared), also when an alarm came after it; after an alarm alone it is not shown,
because an alarm (R14) holds only the running lot.

**`Pages/History/Index.cshtml`**: unchanged. The `chip-source-Equipment` colour (teal) was already there
from Task 04; the browser check confirms it on SPT-02's track-out.

**`Pages/Shared/_Layout.cshtml`** (one line, `Head` section), **`Pages/DisplayText.cs`**
(`TimeWithSeconds`, `NextResult`), **`wwwroot/css/site.css`** (appended: simulated badge, reason box,
direction colours, waiting box).

### Startup and settings

**`Program.cs`** (changed)
- `Configure<SimulatorOptions>(…GetSection("Simulator"))`, the gateway as a singleton registered twice
  (concrete class for the simulator, interface for the MES; the second registration hands out the same
  object), `SimulatorState` singleton, `EquipmentService` scoped, two `AddHostedService`.
- `public partial class Program { }` at the end (Q25): the compiler makes a `Program` class from the
  top-level statements. `partial` lets this declaration merge with that generated class, and `public`
  makes it visible to the test project for `WebApplicationFactory<Program>`. Since .NET 10 the SDK
  generates this line itself (ASP0027); it stays because Q25 asks for it (see section 1). Hosted
  services start at `app.Run()`, after the migration and the seed.

**`appsettings.json`** (changed): `"Simulator": { "RunDelaySeconds": 5 }`.

### Tests

**`tests/MiniMes.Tests.csproj`**: `Microsoft.AspNetCore.Mvc.Testing` **10.0.16** (the newest 10.0.x on
nuget.org, same as the installed ASP.NET Core runtime 10.0.16).

**`RecordingGateway.cs`** (new): an `IEquipmentGateway` that only remembers what was sent. Lets service
tests check "S2F41 is sent after the save" without a simulator.

**`EquipmentRulesTests.cs`** (new, no database): R3 refusal for operator, engineer, AI and another
machine (state unchanged), R3 machine report with source Equipment, a report with source Equipment on a
normal machine refused (by that machine or another, Q13), normal machine still manual,
`IsInProcessOn`, `HoldForAlarm` (holds only the running lot), `RaiseAlarm`, release after an alarm hold.

**`SimulatedMeasurementTests.cs`** (new, no database): Normal within 60 % for every percent and every
seeded step, Drift = Warning, OutOfSpec = Fail, the demo values (1030, 1009.75, 995.2–1004.8), the seeded
Random repeats, next result for one run only, pending runs taken once.

**`EquipmentReportTests.cs`** (new, database, no background services): S2F41 in one save with the
track-in and sent only after it (a `SaveProbe` asserts nothing was sent before the save); a refused
track-in sends and stores nothing; manual track-out on SPT-02 refused for operator and engineer; S6F11
and the Fail track-out in one save; S6F11 for a lot not in process / unknown lot only logged; unknown
machine refused; S5F1 with alarm and hold in one save, and Tools' `HasAlarm` / `AlarmReason`; a fail
then an alarm before clearing keeps both reasons and the lots to review (R5 + R14); an S5F1 whose save
meets a change to the running lot saves nothing and is marked `IsConflict` (R7); only the Equipment role
may report; simulator settings and alarms refused for Operator, Equipment and Assistant; engineer
allowed, only on a simulated machine.

**`EquipmentHandlerRetryTests.cs`** (new, database, the real `EquipmentMessageHandler` without the web
app)
- Builds a small DI container by hand (`new ServiceCollection().AddScoped<MesDbContext>(…)
  .AddScoped<LotService>().AddSingleton<IEquipmentGateway>(gateway).BuildServiceProvider()`), whose
  DbContexts carry an interceptor (`SaveChangesInterceptor`: a `SaveProbe`, or the tester's
  `ThrowAfterFirstCommitProbe`). That is the only way to make a save inside the handler fail on purpose.
- `StartAsync` / `StopAsync` run the handler like the host does; `NullLogger<T>.Instance` is a logger
  that writes nothing.
- An S5F1 and an S6F11 whose first save meets a change to L0005 (the probe changes it once): the second
  try blocks SPT-02 and holds the lot, or tracks the lot out; the other person's change (23 wafers) is
  kept; each message is stored once.
- A report whose first save throws before the commit (like a database timeout): it is **not** tried
  again (three saves: the failed one, the S5F1 alone, the S5F2); the message is stored alone and
  answered, and nothing else changed. The table lines are compared after removing the
  `EquipmentMessages` line with `RemoveAt(4)`.
- An S5F1 whose first save commits and then throws: found already stored, not applied again (one
  Alarm event, one hold, two committed saves).

**`EquipmentFlowTests.cs`** (new, `WebApplicationFactory<Program>`): the real app with the real gateway,
simulator and handler, started by the tester's `TestApp.Start` (environment `Testing`, so
`appsettings.Development.json` with the demo database is never read; connection string to
`MiniMes_Tests`; run delay 0.3 s; it asserts the app's database name starts with `MiniMes_Tests`). The
tests wait for a condition (S6F12 for the lot is logged) with `TestApp.WaitUntilAsync`: a 20 s limit,
polling every 50 ms, never a fixed sleep. (The first version had a private copy of these helpers; it
now calls `TestApp`, which the tester wrote.) Tests: Normal (lot to step 30, user SPT-02, source
Equipment, S2F41/S2F42/S6F11/S6F12 in order with lot and body, older history unchanged, R8), Drift
(Warning, no hold), OutOfSpec (1030, Fail hold, L0003 and L0004 contained, SPT-02 blocked, setting back to
Normal), alarm during a 2 s run (EquipmentAlarm hold, S2F41/S2F42/S5F1/S5F2/S6F11/S6F12, late S6F11 logged
with the lot, no track-out), unknown machine / unknown lot / non-JSON body logged and the next run still
works, the Lots and Equipment pages during a run (HTML fetched with `CreateClient`), a start command for
a lot that does not run that recipe gets no S2F42 and no run, Tools after an alarm lists no lots to
review, the Equipment page waits 6 s after an action (banner) and 2 s otherwise, and the Lots page
reloads while L0005 runs on SPT-02 but not with an open track-in form (L0003) or track-out form (L0004
on TRM-01).

**The tester's six files** (written by minimes-tester; I did not edit them, only call `TestApp` and
`PageClient` from my tests):

*`TestApp.cs`* (helper)
- `Start(database, runDelaySeconds)` starts the whole app with `WebApplicationFactory<Program>`,
  environment `Testing`, the test connection string and the run delay, and asserts the database name
  starts with `MiniMes_Tests` before any test step runs.
- `WaitUntilAsync(condition, what)`: polls every 50 ms, throws a `TimeoutException` after 20 s.
  `Func<Task<bool>>` is "an async function that returns a bool", e.g. `async () => (await …).Any(…)`.
- `NextMessageIdAsync`, `ReadMessagesAsync(firstId)`, `WaitForMessageAsync(code, count)`, `Code(message)`:
  read the message log from a given Id on. `MaxAsync(m => (long?)m.Id) ?? 0`: the cast to `long?` makes
  an empty table give `null` instead of an exception.

*`PageClient.cs`* (helper)
- A browser without a screen: `app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect
  = true, HandleCookies = true })` keeps the role cookie, the antiforgery cookie and TempData.
- `PostAsync` takes the antiforgery token from the last page with a `Regex` and sends it with
  `FormUrlEncodedContent`: a "hand-made" POST with fields the page does not offer.
  `new Dictionary<string, string>(fields) { ["__RequestVerificationToken"] = … }` copies the
  dictionary and adds one entry (an index initializer).
- `PostWithoutTokenAsync` returns only the status code (400 expected). `Decoded` = `WebUtility.HtmlDecode`.

*`EquipmentReportEdgeTests.cs`* (LotService against the test database, no simulator)
- R7 on the S6F11 path: if a contained lot (L0003) changes at the last moment, nothing of the report is
  saved.
- A refused track-in on SPT-02 (a skipped step; a blocked machine after an alarm) sends and stores
  nothing.
- A second alarm adds a second Alarm event and keeps the first (R8). A tuple comparison
  `Assert.Equal((a, b, c), (x, y, z))` checks three values in one line.
- R3/Q13: SPT-02 cannot track out L0004 on TRM-01 (this test failed on the first version; fixed in fix
  round 1); user `SPT-02` with source Web gets the R3 message.

*`EquipmentRunEdgeTests.cs`* (the real app, short runs)
- Out of spec is used for one real run; the next real run on a new lot is Normal (inside 992–1008).
- An alarm with no lot running: S5F1/S5F2 with no lot, SPT-02 blocked, no lot row changed (not even its
  RowVersion), a new run works after clearing, and older rows are unchanged (R8).
- Alarm during a run: the whole database except the message log is equal before and after the late
  S6F11; only the lot on SPT-02 is held.
- S6F11s about L0004 (other machine) and L0001 (completed) are logged and change nothing.
  `JsonSerializer.Serialize(list)` turns rows into text, so "nothing changed" is one string comparison.

*`EquipmentPagesTests.cs`* (the real app over HTTP, with `PageClient`)
- A hand-made track-out POST on SPT-02 is refused for Operator and Engineer (`[Theory]` with
  `[InlineData]`); a normal machine still takes a typed value and does not reload.
- Hand-made simulator POSTs by non-engineers are refused; a POST without the antiforgery token gets 400.
  An engineer's alarm afterwards is the "barrier": exactly one S5F1 proves the refused one never went.
- Alarm from the page: Holds offers no Rework, Tools and the card show the alarm; HTML in an alarm text
  or body is shown encoded (`&lt;img …&gt;`), never as markup.
- Demo steps 3–5 through the pages, including the log order (`IndexOf` positions in order) and the
  history chain with source Equipment.

*`SimulatedMeasurementEdgeTests.cs`* (no database)
- Out of spec is exactly 1030 with the tighter ALN-1000 v3, and still a Fail when the spec reaches past
  1030 or USL is exactly 1030.
- Normal is a Pass for every random number from −100 to 100, Drift a Warning, for other versions.
- Drift with UCL = USL goes below the LCL, inside spec.

**The tester's files from fix round 1** (also not edited by me):

*`EquipmentWrongMachineRulesTests.cs`* (no database)
- Both SPT-02 and SPT-03 are simulated in the test line (set in the constructor, which xUnit runs
  before each test). A simulated SPT-03 may not report for a lot on SPT-02, with a Pass or a Fail.
- The code must be exact: "SPT-02", "spt-03", "SPT-03 " (trailing space) and "" are all refused on
  SPT-03. A normal machine (SPT-01) may not report either; the running machine itself may.

*`EquipmentHandlerRetryEdgeTests.cs`* (the real handler, small DI container)
- `RunHandlerAsync(IInterceptor[] …)` builds each DbContext with `AddInterceptors(interceptors)`, and
  counts the DbContexts the handler made (`_contextsCreated++` inside the factory lambda).
- A Fail report whose first save meets a change to L0003 (a lot it must contain): the second try holds,
  contains and blocks once, and keeps the other person's change.
- A save that commits and then throws (S6F11 and S5F1): the lot is tracked out once, the S6F11 row is
  stored once, and an alarm gives one Alarm event, one hold and one S5F1. Two of these failed on the
  first version (the second try stored the message again); fixed in round 2.
- A late S6F11 is a normal outcome: exactly two saves and two DbContexts (report, reply), so the
  "already stored?" check must not run on the normal path. A report refused by a rule (5 decimals) is
  stored once and answered.
- Added in the final re-check: a rule refusal is tried only once (exactly 4 DbContexts: one try, the
  "already stored?" check, the message alone, the S6F12); a conflict on both tries stores the S6F11
  alone once, answers once and applies nothing; two S6F11s for L0005 and L0006 sent back to back, each
  meeting a conflict on its first save, are each applied exactly once with their own value, so the
  receipt-time check does not mix them up.

*`ConflictOnFirstReportSaveProbe.cs`* (helper, final re-check)
- A `SaveChangesInterceptor` that, just before the first save storing an S6F11 for a lot, changes that
  lot through a second DbContext, so the handler's save meets a real R7 conflict.
- It counts the save attempts per lot, so a test can assert "tried exactly twice".

*`ThrowAfterFirstCommitProbe.cs`* (helper)
- A `SaveChangesInterceptor` whose `SavedChangesAsync` (called by EF Core after the commit) throws on
  the first committed save only: "the connection broke after the commit".
- `CommittedSaves` counts the saves that really happened.

*`SimulatorStartRefusalTests.cs`* (the real app)
- Eight bad start commands (`[Theory]` with a `switch` expression that picks the message per case):
  unknown lot, no lot id, wrong number for the id, lot not in process, recipe of another step, wrong
  version, no version, not JSON. None gets an S2F42 or a pending run, and none uses up the Out of spec
  setting.
- A lot in process with the right recipe, but on TRM-01, not SPT-02: refused too. This one failed on
  the first version (the machine was not checked); fixed in round 2.
- The barrier: the bad command goes first, then L0005's real one; when L0005's S2F42 is stored, the bad
  one was handled.

*`PageRefreshTests.cs`* and *`EmptyTempDataProvider.cs`* (no database)
- `PageRefresh.SecondsFor` with a real `TempDataDictionary`: 2 s without a banner, 6 s with Success,
  Warning or Error, 2 s for any other TempData key, and asking does not use the banner up.
- `EmptyTempDataProvider` implements `ITempDataProvider` with nothing behind it (no cookie), enough to
  build a `TempDataDictionary` in a test.

*`ToolsAlarmAndRefreshPageTests.cs`* (the real app over HTTP)
- The SPT-02 notice on Tools, cut out of the page from `id="blocked-SPT-02"` to its form with a
  range `html[start..end]`: after a fail it lists L0001; after an alarm alone neither the list nor
  "No completed lots"; after a fail and then an alarm (not cleared) the list stays (this failed on the
  first version, where the alarm hid it; fixed in round 2); after alarm, clear, fail it lists again.
- Lots after a track-in on SPT-02 waits 6 s with the banner, then 2 s; the Equipment page after an
  alarm or an error banner waits 6 s, then 2 s.
- Added in the final re-check: fail then alarm shows both reasons (fail first); fail, clear, alarm shows
  only the alarm; alarm, clear, fail, alarm shows both open reasons and the list. Lots while SPT-02
  runs: `/Lots` and the SPT-02 lot's own panel reload after 2 s, the L0003 track-in panel and the L0004
  (TRM-01) track-out panel do not reload; with no lot on a simulated machine it never reloads.

**I think none of the tester's files is wrong against PLAN.md.**

**Existing tests that changed, and why** (no assertion removed or weakened):
- 12 files (`DispositionCalls`, `DispositionConflictTests`, `DispositionServiceTests`, `LotServiceCalls`,
  `LotServiceRouteTests`, `LotServiceSaveTests`, `LotServiceTests`, `MasterDataRouteTests`,
  `ReportingServiceTests`, `ReportingViewNumbersTests`, `SimulateAiRequestTests`, `ToolsPageTests`):
  `new LotService(db)` → `new LotService(db, new RecordingGateway())`, because of the new constructor
  parameter.
- `LotServiceCalls.TrackOutAsync` (shared helper): without an explicit actor, a lot on a simulated
  machine is now tracked out the way production does it: `ReportProcessCompleteAsync` with a real
  S6F11 (`SecsMessage.ProcessComplete`) and the machine as actor. On a normal machine it is still the
  operator's typed value. With an explicit actor it is always the typed path, so a test can show who is
  refused there. 34 tests ran a track-out on SPT-02 through this helper (`RunStepAsync` or
  `TrackOutAsync`) and met the R3 ban. They test R4, R5, R6, R7, R11, R12 and the reports (containment of
  L0003/L0004, the blocked reason, yields, SPC), which need a result on SPT-02. Their code and assertions
  are unchanged; only the helper changed. The files: `ClearMachineTests` (5 tests),
  `DispositionServiceTests` (16), `DispositionDecisionTests` (1), `DispositionConflictTests` (2),
  `LotServiceSaveTests` (2), `LotServiceRouteTests` (1, the Warning on SPT-02), `ReportingNumbersTests` (1),
  `ReportingServiceTests` (4), `ReportingViewsTests` (2).
- `LotServiceTests` has its own private helpers. A new private `ReportAsync` sends SPT-02's S6F11
  through `ReportProcessCompleteAsync`. Three tests use it for the track-out on SPT-02:
  `R5_TrackOut_Fail_HoldsTheOtherLotsAndBlocksTheMachine`, `BadgeCounts_AfterAFail_CountHeldLotsAndBlockedMachines`
  and `R7_TrackOut_FailWithAnOldRowVersion_SavesNothing`. The R7 test used to pass an old RowVersion;
  an S6F11 has no form and no RowVersion of its own, so the test now lets "someone else" change L0005
  just before the save (a `SaveProbe`). The loaded version is then old, exactly as with a stale form,
  and every assertion (R7 message, L0005 InProcess, L0003 Waiting, L0004 InProcess, SPT-02 not blocked,
  no machine event) is unchanged. Round 2 made it stricter: the probe takes a snapshot of every table
  just before the refused save, and the test asserts the tables are equal to it afterwards, that no
  S6F11 row for L0005 was stored, and that the exception is marked `IsConflict`.
- `LotServiceTests.R9_Equipment_CanOnlyTrackOut` (Task 04) asserted that the machine SPT-02 may type a
  track-out for L0004 on TRM-01, the opposite of Q13 and R3. It now proves Q13 and is **stricter**: the
  Equipment role is refused on create, track-in and the typed track-out (with the exact messages, and
  L0004 still InProcess), and it tracks out its own lot (L0005 on SPT-02) only through an S6F11, with
  user SPT-02 and source Equipment.
- `LotServiceRoleTests`: `(UserRole.Equipment, "track out")` moved from the "allowed" theory to the
  "refused" theory (Q13; the machine's only track-out is its S6F11, tested in `EquipmentReportTests`).
  Stricter, not weaker.
- `LotRulesTests.R3_TrackOut_CopiesMeasurementRecipeAndLimitsOntoTheEvent`,
  `LotRulesEdgeCaseTests.R3_TrackOut_WarningAndFailEvents_AlsoCarryRecipeLimitsUserAndTime` and
  `LotHoldEdgeCaseTests.R5_Fail_RecordsTrackOutThenHold_WithStepMachineAndTime` (Task 02, no database)
  report as SPT-02 with source Equipment on the in-memory test line, where SPT-02 was not simulated. The
  new Q13 rule refuses that, so each test now first sets `_line.Spt02.IsSimulated = true`, as in the
  seed data. Their assertions are unchanged.

**Fix round 1** (after the tester's and the reviewer's findings): the Q13/R3 change above; the retry of
a failed report save; the alarm-conflict test; no `!` in `TrackInAsync`; the `Program` comment; plain
`if` readers in `SecsMessage`; `EquipmentFlowTests` on `TestApp`; the simulator checks a start command
before it accepts it; 6 s refresh with a banner; no review list on Tools after an alarm.

**Fix round 2** (the tester's four new failing tests, and the reviewer's last points):
- Tools keeps the fail reason and the lots to review when an alarm comes after a fail
  (`BlockedMachine` with `FailReason` / `AlarmReason`, "open" = no Cleared after it).
- The simulator also checks that the lot runs on the machine in the command.
- One message, one row, effects at most once: retry only an R7 conflict (`DomainException.IsConflict`),
  and before a retry or the fallback check `IsStoredAsync` (receipt time, no new column).
- The Lots page does not reload while a form is open.
- Nits: `LogInformation` for a late S6F11; `Lot.TrackOut`'s second check is only
  `source == Equipment && !machine.IsSimulated`; no `!` in `ApplyTrackOutAsync`; the R7 test also
  checks the snapshot and that no S6F11 row was stored; `RemoveAt` instead of an indexed `Where`.
- My own test changed for the new design: `EquipmentHandlerRetryTests.R8_ReportThatFailsTwice…` assumed
  that any error is tried twice. Now a non-conflict error is not retried, so the test became
  `R8_ReportWhoseSaveFailsWithoutAConflict_IsNotRetried_StoredAloneAndAnswered`: the probe fails only
  the first save, and the test asserts the same outcome as before (S5F1 and S5F2 stored, L0005
  InProcess, SPT-02 not blocked, nothing else changed) plus a new one, exactly three saves (no second
  try). `EquipmentReportTests` reads `HasAlarm`/`AlarmReason` instead of the removed `IsAlarm`, and
  also checks `HasFail` is false.

### Docs
- `docs/review-notes.md`: Task 04's Tools-banner line ticked; five known limits added (see section 1).

## 3. Laravel comparison

| .NET concept (this task) | Closest Laravel equivalent |
|---|---|
| `BackgroundService` + `AddHostedService` | A queue worker (`php artisan queue:work`) or a long-running Artisan command under Supervisor — except it runs **inside** the web process, starts with `app.Run()` and stops with it. |
| `Channel<T>` | An in-memory queue (like the `sync`/`database` queue driver, but in RAM): one side pushes, a worker pops. Lost on restart, like a Redis queue without persistence. |
| `await foreach` over `IAsyncEnumerable` | A worker loop `while (true) { $job = $queue->pop(); … }` that sleeps until the next job instead of polling. |
| `IServiceScopeFactory.CreateAsyncScope()` | What Laravel's queue worker does for you between jobs: fresh scoped bindings per job (and why Octane has to reset scoped state). Here it is written by hand, because `MesDbContext` is scoped. |
| Singleton vs scoped (`AddSingleton` / `AddScoped`) | `$this->app->singleton(...)` vs `$this->app->scoped(...)` (one per request/job). The rule: a singleton must not keep a scoped service, or it would use one DbContext forever, from many threads. |
| `IOptions<SimulatorOptions>` bound from `appsettings.json` | `config('simulator.run_delay_seconds')` from `config/simulator.php`, but typed. |
| `lock (_lock)` in `SimulatorState` | No everyday PHP equivalent: PHP requests do not share memory. Closest is `Cache::lock()` around shared state. |
| `IEquipmentGateway` with a simulated implementation | An interface bound in a service provider with a fake implementation (`Http::fake()`-style), swappable for the real client. |
| `WebApplicationFactory<Program>` | Laravel's feature tests (`$this->get('/equipment')`), which boot the whole app in-process, plus `Queue::fake()`'s opposite: here the real workers run. |
| `record SecsMessage(...)` | A small immutable DTO (`final readonly class` with promoted constructor properties). |
| `message with { ReceivedAtUtc = … }` | A `withReceivedAt()` method that returns a changed clone of a readonly object. |
| `catch (DomainException e) when (e.IsConflict)` (exception filter) | `catch (DomainException $e) { if (! $e->isConflict) { throw $e; } … }`, except that a filter never catches the other exceptions at all. |

## 4. Interview questions

**Q: Why does the handler create a DI scope per message instead of injecting `LotService`?**
A: The handler is a hosted service, which lives as long as the app (like a singleton). `LotService` and
`MesDbContext` are scoped: one per web request. A DbContext is not thread-safe and its change tracker
grows forever, so a long-lived one would be wrong. A scope per database action gives each message a fresh
context, exactly like a web request, and disposes it afterwards.

**Q: What happens if the save of a track-in fails after S2F41 was built? And if the app restarts during
a run?**
A: The message is only sent after `SaveChanges` succeeded, and the S2F41 row is part of that same save
(R7). So a failed save means: no lot change, no message row, nothing sent; the test
`R7_TrackInOnSpt02_ThatIsRefused_SendsAndStoresNothing` proves it. The other gap is the reverse: save
worked, then the app died before sending (or during the 5 s run). The pending run lives only in
`SimulatorState` (memory), so after a restart no S6F11 ever comes and the lot stays InProcess. In this
demo the engineer sends an alarm (S5F1): it holds the lot as EquipmentAlarm and blocks SPT-02; then clear
SPT-02 and release the lot to run the step again. A production system would use an outbox table and a
real machine that keeps its own state.

**Q: What would a real SECS/GEM connection change?**
A: Only the gateway. A real `IEquipmentGateway` would hold an HSMS TCP session per machine, encode
SECS-II binary items, match replies to requests by system bytes, handle timeouts (T3 reply, T6 control,
T7 not-selected), link tests and multi-block messages. `LotService`, the handler and the pages would stay
the same, because they only see `SecsMessage` records.

### Glossary (PLAN.md section 9)

- **SECS** (SEMI Equipment Communications Standard): the message standard between a fab host and a
  machine. SECS-II (E5) defines the messages and their data items; SECS-I (E4) was the old serial-cable
  transport.
- **GEM** (Generic Equipment Model, E30): which SECS-II messages a machine must support and how it behaves
  (states, events, alarms, remote commands), so every machine looks alike to the host.
- **HSMS** (High-Speed SECS Message Services, E37): SECS-II over TCP/IP, which replaced the serial link.
- **Stream / function**: a message is named `SxFy`. The stream is the topic (S1 equipment status, S2
  equipment control, S5 alarms, S6 data collection); the function is the message in that topic. Odd
  functions are primary messages, the next even one is the reply.
- **S2F41 / S2F42**: Host Command Send / Acknowledge. The MES sends a remote command ("START" with lot and
  recipe); the machine answers whether it accepts (HCACK).
- **S5F1 / S5F2**: Alarm Report Send / Acknowledge. The machine reports an alarm set or cleared; the host
  acknowledges.
- **S6F11 / S6F12**: Event Report Send / Acknowledge. The machine reports a collection event (here
  "ProcessComplete" with the measurement); the host acknowledges.
- **Host**: the MES side; **equipment**: the machine. Directions in the log are host → equipment and
  equipment → host.
- **What a real HSMS connection adds** (not built, simulated message flow only):
  - **TCP sessions**: one connection per machine, opened with Select.req/Select.rsp and closed with
    Separate; usually the machine is passive and the host connects.
  - **Link test**: Linktest.req/rsp at an interval, to notice a dead connection.
  - **Timeouts**: **T3** reply timeout (no reply to a primary message in time, typically 45 s), **T6**
    control-transaction timeout (Select, Linktest), **T7** not-selected timeout (connected but no Select
    in time); also T5 (reconnect delay) and T8 (time between bytes of one message).
  - **Multi-block messages**: splitting a large SECS-II message into blocks is SECS-I (the serial
    link). HSMS has no blocks: it sends each message over the TCP stream with a 4-byte length in
    front, and the receiver reads exactly that many bytes (TCP itself has no message boundaries).
  - **System bytes**: an ID in each header that pairs a reply with its request.

### Background services in plain words

- **`BackgroundService`**: a class with one method, `ExecuteAsync(stoppingToken)`, that the host starts
  when the app starts and cancels when it stops. Ours loop forever, waiting for messages.
- **`Channel<T>`**: a queue for passing objects between threads. `WriteAsync` puts one in;
  `ReadAllAsync` gives them out one by one and waits (without blocking a thread) when it is empty.
- **`IServiceScopeFactory`**: makes a new DI scope by hand. Inside it, scoped services (the DbContext,
  `LotService`) are new objects; disposing the scope disposes them.
- **Singleton vs scoped**: a singleton is one object for the whole app (gateway, simulator state: they
  must be shared by every request and both background services). Scoped is one object per request
  (DbContext). A singleton must never hold on to a scoped object.
- Laravel: think of the simulator and the handler as two queue workers started by the web server itself,
  with a RAM queue between them, and `IServiceScopeFactory` as "boot fresh request-scoped services for
  this job".

## 5. Check output

All commands from the repo root, app stopped before every build. The PC went to sleep during one
browser run (Edge gave "Page.navigate: no answer in 30 s" after waking); that run was repeated.

**Package version** (nuget.org flat-container index, newest 10.0.x is 10.0.16; installed runtime
`Microsoft.AspNetCore.App 10.0.16`):
```
> dotnet add tests/MiniMes.Tests package Microsoft.AspNetCore.Mvc.Testing --version 10.0.16
info : PackageReference for package 'Microsoft.AspNetCore.Mvc.Testing' version '10.0.16' added to file '...\MiniMes.Tests.csproj'.
```

**Build**
```
> dotnet build MiniMes.slnx
Build succeeded.
    0 Warning(s)
    0 Error(s)
```

**First test run after the R3 ban** (before any test change): 37 failures, every one a manual track-out on
SPT-02 (see "Existing tests that changed"). Trimmed:
```
Failed MiniMes.Tests.LotServiceTests.R5_TrackOut_Fail_HoldsTheOtherLotsAndBlocksTheMachine
Failed MiniMes.Tests.ClearMachineTests.R12_Clear_AllowsTrackIn_AndANewFailBlocksAgain
...
Failed!  - Failed:    37, Passed:   555, Skipped:     0, Total:   592
```

**Fix round 1, first full run** (after the Q13 change, before the review items): one failure, in my
own rewritten R7 test. Its probe set L0005's wafer count to 24, which L0005 already has in the seed,
so "someone else's change" changed nothing and no conflict came. The probe now sets 23:
```
Failed MiniMes.Tests.LotServiceTests.R7_TrackOut_FailWithAnOldRowVersion_SavesNothing
  Assert.Throws() Failure: No exception was thrown
Failed!  - Failed:     1, Passed:   671, Skipped:     0, Total:   672
```

**Fix round 2, before the fixes** (the tester's re-check, from the coordinator): 714 tests, 710 passed,
4 failed: `ToolsAlarmAndRefreshPageTests.R5_ToolsPage_FailThenAlarmBeforeClearing_StillListsTheCompletedLotsToReview`,
`SimulatorStartRefusalTests.R13_StartCommandForALotThatRunsOnAnotherMachine_GetsNoS2F42_AndPlansNoRun`,
`EquipmentHandlerRetryEdgeTests.R8_ProcessComplete_FirstSaveCommitsThenThrows_TheS6F11IsStoredOnce` and
`…R14_Alarm_FirstSaveCommitsThenThrows_OneAlarmEventAndOneS5F1`. After the fixes, the affected classes:
```
Passed!  - Failed:     0, Passed:   338, Skipped:     0, Total:   338, Duration: 2 m 17 s - MiniMes.Tests.dll (net10.0)
```

**Fix round 2, final build**
```
> dotnet build MiniMes.slnx
Build succeeded.
    0 Warning(s)
    0 Error(s)
```

**Full test suite (final)**
```
> dotnet test MiniMes.slnx --no-build
Passed!  - Failed:     0, Passed:   717, Skipped:     0, Total:   717, Duration: 4 m 2 s - MiniMes.Tests.dll (net10.0)
```
592 tests before this task; 64 are mine (52 in the first version, 9 in fix round 1, 3 in fix round 2)
and 61 are the tester's (26 in round 1, 35 in round 2).

**Final re-check** (the tester added 13 more tests; all pass, none of the earlier ones changed). Full
build and test run again by the coordinator just before the commit:
```
> dotnet build MiniMes.slnx
    0 Warning(s)
    0 Error(s)
> dotnet test MiniMes.slnx --no-build
Passed!  - Failed:     0, Passed:   730, Skipped:     0, Total:   730, Duration: 3 m 54 s - MiniMes.Tests.dll (net10.0)
```
The tester ran EquipmentFlowTests, EquipmentHandlerRetryTests and EquipmentHandlerRetryEdgeTests three
times in a row (23 of 23 each time) and its browser check (54 of 54).

**Task check: EquipmentFlowTests, EquipmentHandlerRetryTests, EquipmentHandlerRetryEdgeTests** (rerun
after fix round 2)
```
> dotnet test MiniMes.slnx --no-build --filter "FullyQualifiedName~EquipmentFlowTests|FullyQualifiedName~EquipmentHandlerRetryTests|FullyQualifiedName~EquipmentHandlerRetryEdgeTests" --logger "console;verbosity=normal"
  Passed MiniMes.Tests.EquipmentHandlerRetryTests.R8_AlarmSaveCommitsThenThrows_IsFoundStored_AndNotAppliedAgain [2 s]
  Passed MiniMes.Tests.EquipmentHandlerRetryTests.R14_AlarmSave_HitsAConflict_TheSecondTryBlocksTheMachineAndHoldsTheLot [566 ms]
  Passed MiniMes.Tests.EquipmentHandlerRetryTests.R13_ProcessCompleteSave_HitsAConflict_TheSecondTryTracksTheLotOut [563 ms]
  Passed MiniMes.Tests.EquipmentHandlerRetryTests.R8_ReportWhoseSaveFailsWithoutAConflict_IsNotRetried_StoredAloneAndAnswered [784 ms]
  Passed MiniMes.Tests.EquipmentHandlerRetryEdgeTests.R13_FailReport_ContainedLotChangesOnTheFirstSave_SecondTryHoldsContainsAndBlocksOnce [767 ms]
  Passed MiniMes.Tests.EquipmentHandlerRetryEdgeTests.R8_ReportRefusedByARule_IsStoredOnceAndAnswered_AndChangesNothingElse [422 ms]
  Passed MiniMes.Tests.EquipmentHandlerRetryEdgeTests.R13_ProcessComplete_FirstSaveCommitsThenThrows_TheLotIsTrackedOutOnlyOnce [350 ms]
  Passed MiniMes.Tests.EquipmentHandlerRetryEdgeTests.R8_ProcessComplete_FirstSaveCommitsThenThrows_TheS6F11IsStoredOnce [312 ms]
  Passed MiniMes.Tests.EquipmentHandlerRetryEdgeTests.R14_Alarm_FirstSaveCommitsThenThrows_OneAlarmEventAndOneS5F1 [390 ms]
  Passed MiniMes.Tests.EquipmentHandlerRetryEdgeTests.R13_LateS6F11_IsStoredInOneTry_Answered_AndChangesNothingElse [432 ms]
  Passed MiniMes.Tests.EquipmentFlowTests.R13_NormalRun_AdvancesTheLot_AsSpt02_WithEveryMessageInOrder [3 s]
  Passed MiniMes.Tests.EquipmentFlowTests.R14_AlarmDuringARun_HoldsTheLot_AndTheLateS6F11ChangesNothing [3 s]
  Passed MiniMes.Tests.EquipmentFlowTests.Pages_WhileSpt02Runs_ShowTheWaitingPanelAndTheMessages [2 s]
  Passed MiniMes.Tests.EquipmentFlowTests.ToolsPage_AfterAnAlarm_ListsNoLotsToReview [973 ms]
  Passed MiniMes.Tests.EquipmentFlowTests.R13_OutOfSpecRun_HoldsTheLot_ContainsL0003AndL0004_AndBlocksSpt02 [1 s]
  Passed MiniMes.Tests.EquipmentFlowTests.EquipmentPage_AfterAnAction_ReloadsLater_SoTheBannerCanBeRead [1 s]
  Passed MiniMes.Tests.EquipmentFlowTests.Handler_UnknownMachineOrLot_IsLogged_AndTheNextRunStillWorks [1 s]
  Passed MiniMes.Tests.EquipmentFlowTests.LotsPage_WhileSpt02Runs_ReloadsButNotWithAnOpenForm [1 s]
  Passed MiniMes.Tests.EquipmentFlowTests.R13_DriftRun_GivesAWarningAndTheLotMovesOn [939 ms]
  Passed MiniMes.Tests.EquipmentFlowTests.Simulator_StartCommandForALotThatDoesNotRunThatRecipe_IsNotAccepted [948 ms]
Total tests: 20
```

**No model change, no migration**
```
> dotnet ef migrations has-pending-model-changes --project src/MiniMes.Web
No changes have been made to the model since the last migration.
> git status --short -- src/MiniMes.Web/Data
(nothing)
```

**Browser check** (headless Edge against a freshly dropped and seeded `MiniMes`, run delay 5 s; every
page fact also compared with SQL). Rerun in fix round 1, with new checks: refresh 6 s on a page with a
banner and 2 s without, the new Equipment subtitle, no review list on Tools after the alarm. Two script
races were fixed on the way (both in my script, not in the app): reading a card while the page
reloaded itself (now a fresh load first), and waiting for S5F2 to be the newest row while the 6 s page
was still up (now a fresh load and "S5F2 anywhere"; the six-row order check below still proves the
alarm came before the S6F11). Rerun in fix round 2 with one more check: no reload while the track-in
form of L0003 is open during L0006's run. One more script race of the same kind was fixed (a slow SQL
call between the fresh load and the card read; now a fresh load right before the card read).
```
PASS fresh Equipment page: 6 cards, states, simulated badge, 12 seeded messages newest first, refresh 2 s
PASS operator cannot change the next result or send an alarm
PASS demo step 1: L0006 waits at step 20
PASS demo step 3: SPT-02 next result is Out of spec
PASS Lots page: waiting text, no input, refresh 6 s with the banner, then 2 s; no refresh with an open form
PASS S2F41 and S2F42 logged, no S6F11 yet after 1.8 s
PASS demo step 4: S6F11 (1030) and S6F12 after 6.2 s, SPT-02 blocked
PASS L0006 Fail hold, L0003 and L0004 contained, SPT-02 blocked (page = SQL)
PASS Tools banner: out-of-spec
PASS demo step 5: rework, history chain with source Equipment in its own colour
PASS alarm during the run: EquipmentAlarm hold, late S6F11 logged ({"lot":"L0006","measurement":1001.9680}), lot unchanged
PASS Tools banner gives the alarm as the reason, no lots to review; Holds offers Release and Scrap
PASS Normal run: SPT-02 Equipment 996.496 Pass
PASS Drift run: 1009.75 Warning, L0007 at step 30, warning on Tools
PASS no remote requests (besides the antivirus) and no script errors
```
"After 6.2 s" is when the script saw S6F12; the page reloads every 2 s, so it sees the report up to 2 s
late (the stored times show S2F41 → S6F11 = 5 s). The measurements 1001.968 and 996.496 were the same in
three separate runs: the seeded `Random` at work.

**[SQL] message order** (execution plan's query, after the first browser run, times in UTC):
```
Id TimestampUtc        Direction       Stream Function Name            LotId Body
30 2026-12-20 01:56:26 HostToEquipment 6      12       Acknowledged    7     {"lot":"L0007"}
29 2026-12-20 01:56:26 EquipmentToHost 6      11       ProcessComplete 7     {"lot":"L0007","measurement":1009.7500}
28 2026-12-20 01:56:21 EquipmentToHost 2      42       Accepted        7     {"lot":"L0007"}
27 2026-12-20 01:56:21 HostToEquipment 2      41       Start           7     {"lot":"L0007","recipe":"ALN-1000","version":2}
26 2026-12-20 01:56:11 HostToEquipment 6      12       Acknowledged    6     {"lot":"L0006"}
25 2026-12-20 01:56:11 EquipmentToHost 6      11       ProcessComplete 6     {"lot":"L0006","measurement":996.4960}
24 2026-12-20 01:56:06 EquipmentToHost 2      42       Accepted        6     {"lot":"L0006"}
23 2026-12-20 01:56:06 HostToEquipment 2      41       Start           6     {"lot":"L0006","recipe":"ALN-1000","version":2}
22 2026-12-20 01:55:55 HostToEquipment 6      12       Acknowledged    6     {"lot":"L0006"}
21 2026-12-20 01:55:55 EquipmentToHost 6      11       ProcessComplete 6     {"lot":"L0006","measurement":1001.9680}
20 2026-12-20 01:55:50 HostToEquipment 5      2        Acknowledged    NULL  {"alarm":"Chamber pressure high"}
19 2026-12-20 01:55:50 EquipmentToHost 5      1        AlarmReport     NULL  {"alarm":"Chamber pressure high"}
```
The body keeps the 4 decimals of the decimal value (`1009.7500`); the pages show `1009.75`.

**Screenshots** (`docs/screenshots/`), each looked at. Retaken in fix round 1, because their page
changed: the six Equipment-page shots (subtitle now "The page reloads every few seconds.") and
`tools-alarm` (no review list). Retaken in fix round 2, because their page changed: `tools-alarm`
(new Tools notice code; looks the same, since the demo's alarm comes after a clear), `lots-waiting`
(panel text now "This page reloads every few seconds.") and `lots-after-fail` (new refresh rule; looks
the same). `history-equipment` and `drift-warning` are from the first run.
- `task-06-equipment-fresh.png`: six machine cards (TRM-01 "Processing L0004", the rest Idle), SPT-02 with
  the teal "Simulated" badge, next result Normal, "Send alarm (S5F1)", the operator hint, and the 12
  seeded messages newest first with arrows "MES → SPT-02" / "SPT-02 → MES".
- `task-06-operator-refused.png`: red banner "Only an engineer can change what the simulated machine
  measures next. Switch the role at the top right."; Normal still selected.
- `task-06-out-of-spec-set.png`: engineer; green banner "The next run on SPT-02 will give: Out of spec.
  After that run it is Normal again."; "Out of spec" is the blue button.
- `task-06-lots-waiting.png`: Lots page right after the track-in: banner about S2F41, L0006 In process on
  SPT-02, panel with ALN-1000 v2 limits and "Waiting for SPT-02 to report (S6F11)…" with a spinner, no
  input.
- `task-06-run-started.png`: SPT-02 "Processing L0006", "Run of L0006: S6F11 in about 5 s.", next result
  already back to Normal, newest log rows S2F42 and S2F41 for L0006.
- `task-06-out-of-spec-log.png`: SPT-02 Blocked with the reason "L0006: AlN thickness 1030 nm is outside
  spec 985–1015 nm on SPT-02."; top rows S6F12, S6F11 (`"measurement":1030`), S2F42, S2F41 for L0006,
  5 s between start and report; sidebar badges Holds 3, Tools 1.
- `task-06-lots-after-fail.png`: L0006, L0004 and L0003 On hold, KPI "Lots on hold 3", "Tools needing a
  check 1", SPT-02 results bar with one Fail.
- `task-06-history-equipment.png`: L0006 history: Created, Track in/out at 10 (op.lim, Web), Track in at
  20 on SPT-02 (op.lim, Web), **Track out 1030 nm Fail by SPT-02 with the teal Equipment chip**, Hold by
  system, Rework by eng.tan.
- `task-06-alarm-log.png`: SPT-02 Blocked with "Alarm (S5F1): Chamber pressure high"; the log reads (newest
  first) S6F12, S6F11 (L0006, 1001.968), S5F2, S5F1 (no lot), S2F42, S2F41: the alarm came between start
  and report.
- `task-06-tools-alarm.png`: Tools banner "SPT-02 is blocked after an equipment alarm (S5F1)." with
  "Alarm (S5F1): Chamber pressure high" and no list of lots to review; SPT-02 "Check required".
- `task-06-drift-warning.png`: Tools warning "Control-limit warning: SPT-02 gave AlN thickness 1009.75 nm
  on L0007, inside spec but outside control limits 992–1008"; SPT-02 Ready (a warning does not block).

- `task-06-lots-waiting.png` (round 2): as above; the panel now ends "This page reloads every few
  seconds."
- `task-06-lots-after-fail.png` (round 2): unchanged look: L0006, L0004, L0003 On hold, KPIs 3 on hold and
  1 tool to check, SPT-02 P 3 · F 1, no panel open.

**Afterwards** (fix round 2):
```
> dotnet ef migrations has-pending-model-changes --no-build --project src/MiniMes.Web
No changes have been made to the model since the last migration.
> git status --short -- src/MiniMes.Web/Data
(nothing)
MiniMes after reseed: Lots 5, Messages 12, Blocked 0
```
No app, headless Edge or node process of mine left running; my MSBuild node and compiler server
stopped. The Wi-Fi-off run is the owner's.
