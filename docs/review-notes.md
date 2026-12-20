# Review notes

Review findings that were not fixed in the task where they were found, and the task that has to
pick them up. A line is ticked when the later task has done it.

## From Task 02

- [x] **Task 03:** a database test that loads a lot in a fresh `DbContext` through `LotService`,
      passes step 10 and expects `Waiting` at step 20. If `Route.Steps` is not loaded, the lot would
      silently become `Completed` (R4).
- [x] **Task 03:** a database test that containment finds and holds the other lots (R5). The service
      must load **all** events of each candidate lot, not a filtered `Include`.
- [x] **Task 03:** the track-out form rejects a measurement with more than 4 decimals. The column is
      `decimal(18,4)`, so 1015.00004 would be classified as a Fail but stored as 1015.0000 (R3).
- [x] **Task 04:** a database test that releases a lot after a Fail and expects the next step, not
      `Completed` (R6).
- [x] **Task 04:** a database test that a direct decision, in a fresh `DbContext`, closes the pending
      request as `Rejected` (R6, Q18).
- [x] **Task 04:** reject a reason longer than 500 characters with a clear message. Otherwise the save
      fails with a database error (R6). The check is in the domain (`ReasonText`).
- [ ] **Task 07:** the manual hold (`hold_lot`) must use the same `ReasonText` check.
      `request_disposition` already does.

## From Task 03

- [ ] **Task 08:** remove the unused template files: `Pages/Shared/_ValidationScriptsPartial.cshtml`
      and the jQuery folders in `wwwroot/lib`. The layout no longer loads them.
- [ ] **Not planned (known limit):** only `Lots` has a `RowVersion`, as PLAN.md section 4 says. A
      track-in saved at the same instant as a Fail on that machine would not notice the block.
- [ ] **Optional:** `LotServiceTests.cs` has private helpers that repeat `LotServiceCalls.cs`.

## From Task 04

- [x] **Task 06:** the blocked banner on Tools always says "after an out-of-spec result". Add the text
      for an alarm (R14). Done: "after an equipment alarm (S5F1)", with the alarm text as the reason.
- [ ] **Task 07:** remove `SimulateAiRequestTests.cs` together with the "Simulate AI request" button that
      it tests.
- [ ] **Not planned (known limit):** machines have no `RowVersion`. An old Tools tab can clear a newer
      block of the same machine.
- [ ] **Not planned (known limit):** before 09:00 the seed data is dated yesterday (Q8), so "Track-outs per
      hour" starts empty.

## From Task 05

- [ ] **Task 07:** `MasterDataService` has no read methods yet. The Master data page reads the route and the
      machines through `LotService.GetRouteAsync` / `GetMachinesAsync`. Add the reads that `get_step_spec` and
      the `mes://route/BAW-2600A` resource need when they are written.
- [ ] **Not planned (known limit):** the qualification grid has no concurrency token. If two engineers save
      the grid from pages loaded at the same time, the last save wins. Only a row that is added twice or deleted
      twice gives the "changed at the same moment" message.
- [ ] **Not planned (known limit):** the R17 "empty line" count and the insert of the new step are two
      statements. A lot created in the same instant could start on the line just before the step is saved.
- [ ] **Not planned (known limit):** `vw_SpcByTool` casts Cpk to `decimal(38,6)`. A Cpk above about 10^22 (only
      possible with values near the 14-digit maximum and a standard deviation near 0) cannot be read into a C#
      `decimal`.
- [ ] **Optional:** on the Lots page the route table shows an empty "Machines" cell for a step that has no
      qualified machine yet. The Master data page says it in words.
- [ ] **Not planned (known limit):** a track-in saved between the qualification grid's check for
      running lots and its delete can leave a lot `InProcess` on a machine that is no longer
      qualified for that step (R16). Same kind of gap as the R17 count.
- [ ] **Optional:** `tests/SaveSpy.cs` repeats much of `SaveProbe.cs` and uses `eventData.Context!`.

## From Task 06

- [ ] **Not planned (known limit):** an S6F11 is matched to the lot, not to one particular run. If an
      engineer cleared SPT-02, released the lot and tracked it in again before an interrupted run's late
      S6F11 arrived (within the run time of 5 s), that late report would track out the new run. A real
      host matches a report to its command (for example with a data ID).
- [ ] **Not planned (known limit):** the simulator keeps its pending runs in memory. After an app
      restart a lot that was InProcess on SPT-02 never gets its S6F11. The way out in this demo: an
      engineer sends an alarm (S5F1), which holds the lot (EquipmentAlarm), then clears SPT-02 and
      releases the lot to run the step again.
- [ ] **Not planned (known limit):** a machine report (S6F11 or S5F1) whose save fails is tried once
      more only after an R7 conflict. A rule refusal or another error (e.g. the database) is not
      retried, because such an error can come after the commit. Before a second try or the fallback
      the handler checks whether the message is already stored (same machine, code and receipt
      time); if it is not, only the message is stored and answered. The app log has the reason, but
      no page shows it. For an S6F11 the lot then stays InProcess on SPT-02 with no pending run; for
      an S5F1 SPT-02 is not blocked. The way out is the same as above: an engineer sends an alarm,
      clears SPT-02 and releases the lot. Tests: `EquipmentHandlerRetryTests`,
      `EquipmentHandlerRetryEdgeTests`.
- [ ] **Later (nit):** with no panel open, the Lots page still reloads every 2 s while a lot runs on
      SPT-02, so a wafer count being typed into "New lot" is lost. Fix: no refresh when no panel is
      open (the open SPT-02 lot panel keeps it).
- [ ] **Later (nit):** on the Equipment page a machine blocked by both a failed measurement and an
      alarm shows the two reasons run together in one box. Put each in its own `<div>`, as Tools does.
- [ ] **Later (nit):** `BlockedMachine.Reason` is no longer used by the app, only by three older
      tests. Say "kept for the older tests" in its comment, or move those tests to
      `FailReason`/`AlarmReason`.
- [ ] **Later (nit, tester's files):** `tests/MiniMes.Tests/TestApp.cs:23` (`GetConnectionString()!`)
      and `tests/MiniMes.Tests/EquipmentRunEdgeTests.cs:63` (`Measurement!.Value`) still use `!`;
      use `?? throw` and `Assert.NotNull`.
- [ ] **Not planned (known limit):** a received message is recognised by its machine, stream,
      function and receipt time (100 ns, `datetime2`), instead of SECS "system bytes", so no column
      was added. The handler takes one message at a time, so two messages cannot share a receipt
      time in practice. A real host would store the system bytes.
- [ ] **Not planned (known limit):** the simulator accepts a start command (S2F42) only for a lot
      in process on that machine with the recipe version in the command. It does not send a refusal (a real machine
      answers S2F42 with HCACK other than 0); it only writes a log line, and the lot stays InProcess
      with no run. Way out: alarm, clear, release, as above. This only happens if the database
      changes between the MES's save and the simulator's read.
