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

- [ ] **Task 06:** the blocked banner on Tools always says "after an out-of-spec result". Add the text
      for an alarm (R14).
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
