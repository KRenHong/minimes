# Task 02 — Domain rules + tests

## 1. What was built

The business rules R1 to R6 and R15, as methods on the entities from Task 01. A lot can now be
created, tracked in, tracked out, held, released, reworked and scrapped, and a recipe can get a new
version. A broken rule throws a `DomainException` whose message is shown to the user. The rules are
plain C#: they never touch the database, so the tests run in milliseconds. Nothing calls these
methods yet; `LotService` does that in Task 03. The database schema did not change.

**Left out on purpose:** R3 also says that an operator cannot type in a measurement on a simulated
machine. That part belongs to Task 06 (decision Q6), because Tasks 03 and 04 still need a manual
track-out on SPT-02.

## 2. File by file

**`src/MiniMes.Web/Domain/DomainException.cs`** (new)
- Means "a business rule said no". Task 03 will catch this type and show its message in the red banner.
- Programming mistakes throw `InvalidOperationException` instead, so they are never shown as a rule.

**`src/MiniMes.Web/Domain/MeasurementClassifier.cs`** (new)
- R3: outside the spec limits is `Fail`, outside the control limits is `Warning`, otherwise `Pass`.
- A value exactly on a limit is still inside it.
- It takes the recipe version as a parameter, so the caller decides which version's limits count.

**`src/MiniMes.Web/Domain/Lot.cs`** (changed)
- `GetNextLotNumber` and `Create` (R1): number, wafer count 1 to 25, first step, `Created` event.
- `TrackIn` (R2): one `if` per reason to say no. The order matters: "on hold" is reported before
  "wrong step". Only when every check has passed does it change anything.
- `TrackOut` (R3, R4, R5): classifies with the version the lot **started** with and copies the limits
  onto the event. Then the lot moves on, completes, or goes on hold and blocks the machine.
- `HoldForContainment` (R5): asked of one lot at a time, because a lot cannot see the others. The
  service will load the other lots and ask each one. The answer says whether that lot was held.
  A lot without any events throws, because it can only mean that the events were not loaded.
- `Release`, `Rework`, `Scrap` (R6): the checks and the shared part (`EndHold`) are written once. A
  pending AI request is closed as `Rejected`. When an engineer *approves* a request (R11, Task 04),
  the request must be marked `Approved` first; then it is no longer pending and stays `Approved`.

**`src/MiniMes.Web/Domain/Equipment.cs`** (changed)
- `IsQualifiedFor` (R2): is there a qualification row for this step?
- `Block` (R5): sets `NeedsCheck` and adds a `Blocked` event, so the two cannot get out of step.

**`src/MiniMes.Web/Domain/Route.cs`** (changed)
- `GetFirstStep` and `GetNextStep`. They sort by sequence, because a query promises no order.
- `GetNextStep` returns `null` after the last step, which means the lot is complete (R4).

**`src/MiniMes.Web/Domain/Recipe.cs`** (changed)
- `GetActiveVersion` fails if there is not exactly one active version.
- `AddNewVersion` (R15): copies the active version with new limits. The number is the highest plus
  one, and the new version is inactive.
- `DeactivateActiveVersion` and `Activate` are two methods on purpose. The database allows only one
  active version at any moment, so the service will deactivate, save, activate, save, all in one
  transaction. Calling `Activate` too early, or with a version of another recipe, throws.

**`src/MiniMes.Web/Domain/RecipeVersion.cs`** (changed)
- `CheckLimits` (R15): LSL ≤ LCL ≤ target ≤ UCL ≤ USL. The database has the same check; this one gives
  a readable message.
- It is a static method that takes the five numbers, so the limits are checked before a version exists.

**`tests/MiniMes.Tests/TestLine.cs`** (new)
- A small line in memory: three steps, four machines, and helpers such as `CreateFailedLot`.
- The Ids are set by hand, because no database hands them out and the rules compare by Id.

**`tests/MiniMes.Tests/LotRulesTests.cs`** (new)
- Tests for R1 to R6. Each name starts with the rule ID and says what is expected.
- Rejection tests check the exact message. The track-in ones also check that the lot's status, machine
  and number of events stayed the same.
- Three tests leave out the events, the step or the recipe version, as a query without `Include()`
  would. They prove that this stops with an error.

**`tests/MiniMes.Tests/RecipeVersionTests.cs`** (new)
- Tests for R15: copy and increment, limits out of order, activation in the right and wrong order, and
  activation with a version of another recipe.
- The limits test has one row for each `<=` in the rule, so removing any one of them fails a test.

**`tests/MiniMes.Tests/LotRulesEdgeCaseTests.cs`** (new, by the independent tester, 42 cases)
- Edge cases of R1 to R4. The expected values come from PLAN.md, not from the code.
- R2: every status except Waiting is tried with a lower, the same and a higher step. Other tests fix
  which message wins when two things are wrong, for example a blocked machine that is also unqualified.
- R3: runs the whole track-out at and just beside each limit, and checks that only a Fail holds the lot
  and blocks the machine.
- R3 with R15: v3 is activated while a lot runs with v2. That lot keeps v2; the next lot gets v3.
- R4: a Pass or a Warning at the last step completes the lot; a Fail there puts it on hold.

**`tests/MiniMes.Tests/LotHoldEdgeCaseTests.cs`** (new, by the independent tester, 44 cases)
- R5: only the machine that failed is blocked. Containment changes nothing on a finished lot, a lot
  already on hold, or a lot that ran on another machine.
- R5 also needs a `TrackOut`: a lot whose run was stopped by an alarm has only a `TrackIn`, so it is
  left alone.
- R6: release, rework and scrap are tried on the hold kinds. Rework is allowed once per lot, not once
  per step.
- R6: a direct decision closes a pending request as `Rejected`, even when the engineer does exactly
  what was asked.
- Manual and alarm holds have no method yet, so a helper sets those fields directly.

**`tests/MiniMes.Tests/RecipeVersionEdgeCaseTests.cs`** (new, by the independent tester, 11 cases)
- R15: limits that are wrong by only 0.0001, the smallest step the database column can store, are
  rejected. Two equal neighbours are accepted.
- A new version copies the active version's parameters, not those of the highest version number.
- Activating v3 changes nothing on v2 except `IsActive`. An older version can be activated again.

**`tests/MiniMes.Tests/StateText.cs`** (new, by the independent tester)
- Writes the state of a lot or a machine as text. It is a helper and has no tests of its own.
- A test takes the text before and after a rejected action and compares the two. A change to any
  listed field makes it fail, and the failure message shows both texts.
- It writes both the Id and the object (`CurrentStepId` and `CurrentStep`), so it also notices when
  only one of the two changed.

**`tests/MiniMes.Tests/UnitTest1.cs`** (deleted)
- The empty test from the project template. It checked nothing.
- The owner approved deleting it (decision Q7).

**Where the messages come from.** They are the prototype's texts, word for word (decision Q5). The
prototype has no text for these cases, so I wrote them in the same style:
- `L0006 is not on hold, so there is nothing to decide.`
- `L0003 cannot be reworked. Rework is only for a lot with a failed measurement.`
- `L0006 was already reworked once. Release or scrap it.`
- `The limits must be in this order: LSL ≤ LCL ≤ target ≤ UCL ≤ USL.`
- The comment on the machine's `Blocked` event: the lot number, then the hold reason.

**C# that may be new to a PHP developer**
- `class DomainException(string message) : Exception(message)`: a primary constructor that passes its
  argument to the base class, like `parent::__construct($message)`.
- `$"{LotNumber} is on hold"`: string interpolation, like `"{$lotNumber} is on hold"`. `{last + 1:D4}`
  adds a format: at least 4 digits, like `sprintf('%04d', ...)`.
- `lastLotNumber[1..]`: everything from index 1, like `substr($s, 1)`.
- `step?.Id`: `null` if `step` is null, like `$step?->id`.
- `related ?? throw new ...`: use `related`, or throw if it is null. `throw` can be an expression.
- `GetLoaded<T>(T? related) where T : class`: a *generic* method. `T` stands for any class, so one
  method works for a step, a machine and a recipe version, and returns the same type without the `?`.
- `s => s.Sequence`: a lambda, like `fn ($s) => $s->sequence`.
- `1030m`: the `m` makes it a `decimal`, an exact number. Without it, `1030.5` would be a `double`.
- `"""{"powerKw":6}"""` in the tests: a raw string, see `task-01.md`. With a `$` in front (`StateText`),
  `{...}` inside it is replaced by a value.
- `lot.Events[^1]`: the last item, and `[^2]` the one before it. `^` counts from the end.

**Why the lot sets both `CurrentEquipment` and `CurrentEquipmentId`.** They are the same column: one
is the object, the other its foreign key. If a query did not load the object, it is already `null`.
Setting it to `null` again is then no change for EF Core, and the old Id would stay in the database.
Setting both always works.

**What happens when related data was not loaded.** A missing `CurrentStep`, `CurrentEquipment`,
`CurrentRecipeVersion` or `Events` stops with an error at the point where a rule needs it. So does a
recipe without its `Versions`, because `GetActiveVersion` must find exactly one. The other collections
have no such check: an unloaded one just looks empty. Without all `Route.Steps` a lot could
complete too early, without `DispositionRequests` a request could stay open, and without
`Equipment.Qualifications` a qualified machine would be rejected. So the service must load them, and
the database tests in later tasks must prove that it does.

## 3. Laravel comparison

| .NET here | Closest Laravel idea |
|---|---|
| Methods on `Lot` | Methods on a DDD aggregate or a rich Eloquent model, but without `$this->save()`: the entity does not know the database |
| `DomainException` | A custom exception turned into a flash message in the exception handler. PHP has a built-in `DomainException` too |
| `Lot.Create(...)` | A named constructor: `public static function create(...)` |
| `Versions.Single(v => v.IsActive)` | `$versions->sole('is_active', true)`: throws unless there is exactly one |
| `Events.Any(...)` | `$events->contains(fn ($e) => ...)` |
| `Steps.OrderBy(...).FirstOrDefault(...)` | `$steps->sortBy('sequence')->first(fn ($s) => ...)`, which also gives `null` when nothing matches |
| `GetLoaded(CurrentStep)` | A bit like `Model::preventLazyLoading()`, but only for the lot's current step, machine and recipe version. `HoldForContainment` checks `Events` itself. Some other relations have no check (see section 2) |
| `[Fact]`, `[Theory]` + `[InlineData]` | A PHPUnit test method, and one with a data provider |
| `Assert.Throws<DomainException>(...)` | `$this->expectException(...)`, but it returns the exception, so the test can check more afterwards |
| A new test object for every test | The same in PHPUnit. The field `_line = new()` does the job of `setUp()` |

## 4. Interview questions

**Q: Why are the rules on the entity and not in the service?**
A: There is one place where a lot can be tracked in, so the web page, the simulated machine and the AI
tools all get the same rules. They can also be tested without a database. The service only loads the
data, calls the method and saves.

**Q: An engineer activates a new recipe version while a lot is running. Which limits apply?**
A: The ones the lot started with. Track-in stores the version on the lot, and track-out uses that
version, not the active one. The limits are also copied onto the `TrackOut` event, so the history stays
correct. The test `R3_R15_TrackOut_UsesTheVersionTheLotStartedWith_AfterANewOneIsActivated` shows it
with 1007 nm: inside v2's control limits, outside v3's.

**Q: What happens when a measurement is out of spec?**
A: The lot goes on hold at the same step and the machine is blocked until an engineer checks it. Every
other waiting or running lot that already has a result from that machine is held too. That is called
containment: if the machine is bad, its earlier results are in doubt. Finished lots are not held; they
are listed for review.

## 5. Check output

Output is trimmed; `...` marks left-out lines. Each command ran from the repo root.

```
> dotnet build MiniMes.slnx
Build succeeded.
    0 Warning(s)
    0 Error(s)
```

```
> dotnet test MiniMes.slnx --no-build --logger "console;verbosity=normal"
  Passed MiniMes.Tests.LotRulesTests.R1_Create_StartsWaitingAtTheLowestStep [< 1 ms]
  Passed MiniMes.Tests.LotRulesTests.R1_Create_WaferCountOutsideTheRange_IsRejected(waferCount: 26) [< 1 ms]
  Passed MiniMes.Tests.LotRulesTests.R2_TrackIn_RecordsMachineAndActiveRecipeVersion [< 1 ms]
  Passed MiniMes.Tests.LotRulesTests.R2_TrackIn_LowerStep_IsRejectedAsRepeat [< 1 ms]
  Passed MiniMes.Tests.LotRulesTests.R2_TrackIn_HigherStep_IsRejectedAsSkip [1 ms]
  Passed MiniMes.Tests.LotRulesTests.R2_TrackIn_UnqualifiedMachine_IsRejected [< 1 ms]
  Passed MiniMes.Tests.LotRulesTests.R2_TrackIn_BlockedMachine_IsRejected [< 1 ms]
  Passed MiniMes.Tests.LotRulesTests.R2_TrackIn_LotOnHold_IsRejected [< 1 ms]
  Passed MiniMes.Tests.LotRulesTests.R3_TrackOut_CopiesMeasurementRecipeAndLimitsOntoTheEvent [< 1 ms]
  Passed MiniMes.Tests.LotRulesTests.R3_R15_TrackOut_UsesTheVersionTheLotStartedWith_AfterANewOneIsActivated [12 ms]
  Passed MiniMes.Tests.LotRulesTests.R4_TrackOut_Pass_MovesToTheNextStep [< 1 ms]
  Passed MiniMes.Tests.LotRulesTests.R4_TrackOut_Warning_MovesOnWithoutAHold [< 1 ms]
  Passed MiniMes.Tests.LotRulesTests.R4_TrackOut_LastStep_CompletesTheLot [< 1 ms]
  Passed MiniMes.Tests.LotRulesTests.R5_TrackOut_Fail_HoldsTheLotAtTheSameStep [< 1 ms]
  Passed MiniMes.Tests.LotRulesTests.R5_Containment_HoldsAWaitingLotThatRanOnTheMachine [11 ms]
  Passed MiniMes.Tests.LotRulesTests.R5_Containment_IgnoresALotWithoutATrackOutOnTheMachine [< 1 ms]
  Passed MiniMes.Tests.LotRulesTests.R5_Containment_IgnoresACompletedLot [< 1 ms]
  Passed MiniMes.Tests.LotRulesTests.R6_Release_AfterFail_MovesToTheNextStep [< 1 ms]
  Passed MiniMes.Tests.LotRulesTests.R6_Release_AfterContainment_StaysAtTheSameStep [< 1 ms]
  Passed MiniMes.Tests.LotRulesTests.R6_Rework_ASecondTime_IsRejected [< 1 ms]
  Passed MiniMes.Tests.LotRulesTests.R6_Rework_AfterContainment_IsRejected [< 1 ms]
  Passed MiniMes.Tests.LotRulesTests.R6_Scrap_ClearsTheStep [< 1 ms]
  Passed MiniMes.Tests.RecipeVersionTests.R15_AddNewVersion_CopiesTheActiveVersionAndIncrementsTheNumber [6 ms]
  Passed MiniMes.Tests.RecipeVersionTests.R15_AddNewVersion_LimitsNotInOrder_IsRejected(lsl: 995, lcl: 994, target: 1000, ucl: 1006, usl: 1012) [2 ms]
  Passed MiniMes.Tests.RecipeVersionTests.R15_Activate_AfterDeactivating_LeavesOnlyTheNewVersionActive [6 ms]
  Passed MiniMes.Tests.LotRulesEdgeCaseTests.R2_TrackIn_RepeatAndSkip_ChangeNothing [< 1 ms]
  Passed MiniMes.Tests.LotRulesEdgeCaseTests.R2_TrackIn_BlockedUnqualifiedMachine_ReportsTheQualification [< 1 ms]
  Passed MiniMes.Tests.LotRulesEdgeCaseTests.R3_TrackOut_AtTheLimits_OnlyAFailHolds(measurement: "1015", expected: Warning) [< 1 ms]
  Passed MiniMes.Tests.LotRulesEdgeCaseTests.R3_TrackOut_AtTheLimits_OnlyAFailHolds(measurement: "1015.0001", expected: Fail) [< 1 ms]
  Passed MiniMes.Tests.LotRulesEdgeCaseTests.R3_R15_V3ActivatedWhileV2IsInProcess_OnlyTheNextLotUsesV3 [1 ms]
  Passed MiniMes.Tests.LotRulesEdgeCaseTests.R4_R5_FailAtTheLastStep_HoldsInsteadOfCompleting [< 1 ms]
  Passed MiniMes.Tests.LotHoldEdgeCaseTests.R5_Fail_BlocksOnlyTheMachineThatFailed [1 ms]
  Passed MiniMes.Tests.LotHoldEdgeCaseTests.R5_Containment_FinishedLot_IsNotChangedAtAll(status: Scrapped) [< 1 ms]
  Passed MiniMes.Tests.LotHoldEdgeCaseTests.R6_Rework_SecondTimeAtALaterStep_IsRejectedAndChangesNothing [< 1 ms]
  Passed MiniMes.Tests.LotHoldEdgeCaseTests.R6_DirectDecision_ClosesThePendingRequestAsRejected_ForEveryAction(action: Release) [11 ms]
  Passed MiniMes.Tests.RecipeVersionEdgeCaseTests.R15_AddNewVersion_LimitsJustOutOfOrder_IsRejected(lsl: "994.0001", lcl: "994", target: "1000", ucl: "1006", usl: "1012") [< 1 ms]
  Passed MiniMes.Tests.RecipeVersionEdgeCaseTests.R15_Activate_AnOlderVersion_IsPossible [< 1 ms]
  Passed MiniMes.Tests.LotRulesTests.R2_TrackIn_LotLoadedWithoutItsStep_IsACodingError [< 1 ms]
  Passed MiniMes.Tests.LotRulesTests.R3_TrackOut_LotLoadedWithoutItsRecipeVersion_IsACodingError [< 1 ms]
  Passed MiniMes.Tests.LotRulesTests.R5_Containment_LotLoadedWithoutItsEvents_IsACodingError [< 1 ms]
  Passed MiniMes.Tests.RecipeVersionTests.R15_Activate_AVersionOfAnotherRecipe_IsACodingError [1 ms]
  ...
Test Run Successful.
Total tests: 258
     Passed: 258
```

163 of these are new in this task. The other 95 are from Task 01 (its 96 minus the deleted `UnitTest1`).

| Test class | Cases |
|---|---|
| `LotRulesTests` | 55 |
| `RecipeVersionTests` | 11 |
| `LotRulesEdgeCaseTests` | 42 |
| `LotHoldEdgeCaseTests` | 44 |
| `RecipeVersionEdgeCaseTests` | 11 |
| `MesDbContextModelTests` (Task 01) | 87 |
| `SeedDateTests` (Task 01) | 8 |

```
> dotnet ef migrations has-pending-model-changes --project src/MiniMes.Web
Build succeeded.
No changes have been made to the model since the last migration.
```
