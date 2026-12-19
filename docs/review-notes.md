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
