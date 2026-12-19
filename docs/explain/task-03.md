# Task 03 — LotService, layout, Lots page

## 1. What was built

The first working screen. On `/Lots` you can create a lot, track it in and track it out, and see every
rule from Task 02 answer in a coloured message. `LotService` connects the pages to the domain: it
checks the role, loads the data, calls the rule and saves once. The shared layout has the dark
sidebar, the role switch, a clock and the message banner. The other five pages are placeholders. The
tests now also have a real SQL Server database, `MiniMes_Tests`.

**Left out on purpose:** the KPI cards and charts (Task 04), and the rule that nobody can type a
measurement for the simulated machine (Task 06, decision Q6). Until then SPT-02 works like any other
machine.

## 2. File by file

### Services

**`Services/LotService.cs`** (new)
- Every write method has the same four lines of thought: check the role (R9), load, call the domain,
  save. The rules themselves stay in `Lot`.
- `LoadLotAsync` loads what the domain needs. It then sets the **original value** of `RowVersion` to
  the one from the form. EF Core puts it in the `WHERE` of the update, so a lot that has changed since
  the page was drawn matches no row and the save fails (R7).
- `HoldOtherLotsAsync` loads the other active lots with **all** their events and asks each one to hold
  itself (R5). The domain decides, not the query.
- `SaveAsync` turns EF Core's `DbUpdateConcurrencyException` into the R7 message.
- `CreateLotAsync` also catches a duplicate lot number (for example a double click). The unique index
  stops the second lot, and the user gets a message instead of an error page.

**`Services/Actor.cs`** (new)
- Who acts: user name, role and source, in one small record.
- Each write method asks for one, so the same method can later serve the machine and the AI assistant.

**`Services/UserRole.cs`** (new)
- The four roles: `Operator`, `Engineer`, `Equipment` and `Assistant`.
- People can only be the first two. `Equipment` may only track out, and `Assistant` may do none of the
  actions of this task (R9, R10).

**`Services/CurrentUser.cs`** (new)
- Reads the cookie `mes-role`. Only the exact text `Engineer` gives that role; anything else is
  Operator, so editing the cookie cannot make you `Equipment` or `Assistant`.
- A demo simplification: there is no login, so anyone can press "Engineer".

**`Services/TrackOutOutcome.cs`** (new)
- What a track-out gave: the result, the lot, the machine and the lots held for containment.
- The service returns facts and the page writes the sentence, so another caller can word it differently.

**`Services/BadgeCounts.cs`** (new)
- The two sidebar numbers: held lots and blocked machines.
- A record with two names is clearer than two loose numbers, which are easy to swap.

### Domain

**`Domain/Lot.cs`** (changed)
- `TrackOut` refuses more than 4 decimals. The column is `decimal(18,4)`: 1015.00004 would be judged
  as a Fail but stored as 1015.0000, which is inside spec.
- It also refuses a number too large for the column, which would otherwise be a database error.

### Pages

**`Pages/Lots/Index.cshtml.cs`** (new)
- `OnGetAsync` loads the page. `/Lots?lot=L0006&panel=in` decides which side panel is open.
- `OnPostCreateAsync`, `OnPostTrackInAsync`, `OnPostTrackOutAsync` handle one form each. Each one
  catches `DomainException`, stores a message and redirects.
- `TryParseMeasurement` reads the number with the **invariant culture**, so `200.5` means the same on
  English and German Windows. A comma is refused, because `1,015` can mean two numbers.

**`Pages/Lots/Index.cshtml`** (new)
- The new-lot form, the lots table, one side panel and the read-only route table.
- The dropdowns list every step and every machine on purpose, so you can show a rejection.
- The track-out panel shows the limits of the version the lot **started** with (R3).
- Both track forms carry the lot's `RowVersion` in a hidden field.

**`Pages/Shared/_Layout.cshtml`** (rewritten)
- `@inject LotService` gets the badge counts for every page with one short method.
- The banner shows `TempData["Success"]`, `["Warning"]` or `["Error"]` in green, amber or red.
- `aria-current` marks the active link and `aria-pressed` the active role. A screen reader cannot see the
  colours that show the same thing.
- jQuery is no longer loaded, because nothing uses it.

**`Pages/Shared/_Layout.cshtml.css`** (deleted)
- It held the styles of the template's old layout.
- The new layout uses Tabler's classes and `site.css` instead.

**`Pages/SwitchRole.cshtml` + `.cs`** (new)
- The role buttons post here. It sets the cookie and goes back to the page you came from.
- It only goes back to an address inside this app (`Url.IsLocalUrl`). Otherwise a crafted form could
  send the user to another site.

**`Pages/DisplayText.cs`** (new)
- `Number` writes `985.0000` as `985`, always with a decimal point.
- `Status` writes `InProcess` as "In process" and `OnHold` as "On hold".

**`Pages/Holds/Index.cshtml`, `Pages/History/Index.cshtml`, `Pages/Tools/Index.cshtml`,
`Pages/Equipment/Index.cshtml`, `Pages/MasterData/Index.cshtml`** (new)
- Five placeholders of the same shape: a title and the task that builds the page. No sidebar link is
  broken.
- They have no `.cshtml.cs`, because there is no code yet.
- History already accepts a lot number in its address (`@page "{lotNumber?}"`), so the History buttons
  work.

**`Pages/Index.cshtml` + `.cs`** (changed)
- `/` redirects to `/Lots`.
- The template's welcome text is gone, so the `.cshtml` has only its two directives.

**`Pages/Error.cshtml`** (changed)
- A small complete HTML page with `Layout = null`. The shared layout reads the badge counts from the
  database, so with the layout the error page would fail too when the database is the problem.
- It uses only the local Tabler CSS. The template's text about Development mode is gone.
- Users see it in Production. In Development, ASP.NET Core shows the full exception instead.

**`Pages/Privacy.cshtml` + `.cs`** (deleted)
- A template page that is not in PLAN.md (decision Q15).
- The old layout linked to it; the new one does not.

**`Pages/_ViewImports.cshtml`** (changed)
- Two more `@using` lines, so every page knows the domain and service classes.
- This file applies to all pages below it, so no page has to repeat them.

### Startup, styles and notes

**`Program.cs`** (changed)
- Registers `CurrentUser` and `LotService` as scoped: one object of each per request.
- `AddHttpContextAccessor` lets `CurrentUser` read the cookie of the current request.

**`wwwroot/css/site.css`** (changed)
- The chip colours. The class name ends in the enum name (`chip-InProcess`), so the page needs no list
  that translates a status to a colour.
- The four boxes with step, machine and limits in the track-out panel.
- The chips for Pass, Warning and Fail are ready for the history page in Task 04.

**`wwwroot/js/site.js`** (changed)
- Moves the clock in the header every second.
- The server writes the first value, so the clock is never empty.

**`docs/review-notes.md`** (changed)
- The three points that Task 02 left for this task are ticked.
- The points for Tasks 04 and 07 stay open.
- A new section lists what the review of this task left for later, such as the unused template files.

### Tests

**`MesTestDatabase.cs`** (new)
- Drops and migrates `MiniMes_Tests` once per run. Before each test it empties the tables and seeds
  them again with a fixed date, so tests cannot influence each other.
- It refuses any database whose name does not start with `MiniMes_Tests`, because it drops it.

**`DatabaseCollection.cs`** (new)
- Puts all database tests in one group, so they run one after another on the shared database.
- xUnit makes one `MesTestDatabase` for the group and hands it to the constructor of every class in it.

**`LotServiceTests.cs`** (new, 14 cases)
- The main path of each service method, plus the badge counts.
- Every service call gets its own `DbContext`, like separate web requests. A forgotten `Include`
  therefore makes a test fail.
- One test fails a track-out with an old `RowVersion` and checks that nothing was saved: not the lot,
  not the contained lots, not the machine (R7).

**`MeasurementInputTests.cs`** (new, 8 cases)
- Reads `200.5` under English, German and French settings and expects the same number (R3).
- Checks that text, an empty field, `1,015` and `1e3` are refused. It needs no database.

**`CurrentUserTests.cs`** (new, 6 cases)
- Makes a request in memory (`DefaultHttpContext`) with a `Cookie` header, so it needs no browser and no
  database.
- Only `Engineer`, written exactly like that, gives the Engineer role. No cookie, `engineer`,
  `Equipment`, `Assistant` and an unknown word all give Operator (R9).

The next six files come from the independent tester, who wrote them without seeing the developer's
reasoning.

**`LotServiceCalls.cs`** (new, helper)
- Short versions of the service calls, so a test reads like a story: `RunStepAsync("L0005", 10, "SPT-01",
  200m)` tracks in and out.
- Every call and every read uses a fresh `DbContext`, so a test sees only what was really saved.
- `ReadEverythingAsync` turns the six tables that an action can change into one text. Equal text before
  and after means that nothing was saved, not even a new `RowVersion`.

**`SaveProbe.cs`** (new, helper)
- EF Core calls an **interceptor** just before each `SaveChangesAsync`. This one counts the calls, which
  proves "one save per action" (R7).
- It can also run some code at that moment. A test uses that to let "another user" change a lot between
  the load and the save, without depending on lucky timing.

**`LotServiceRouteTests.cs`** (new, 27 cases)
- R1 to R4 through the database. Each refused action is also checked to save nothing.
- Two people create a lot at the same moment: they never get the same number (R1).
- A new recipe version is activated during a run: the running lot is still judged by v2, and a lot that
  starts afterwards gets v3 (R2, R3).
- Measurements exactly on each limit and 0.0001 outside it are stored with the right result (R3).

**`LotServiceSaveTests.cs`** (new, 9 cases)
- Containment holds only active lots that ran on the failed machine, all in one save (R5, R7).
- An old or empty `RowVersion` gives the R7 message and saves nothing. The lot's status is unchanged in
  these tests, so only the `RowVersion` can stop the action.
- If a lot that must be contained changes at the last moment, the failed lot is not saved either (R7).
- Old events are compared column by column after many more actions: none of them changes (R8).

**`LotServiceRoleTests.cs`** (new, 12 cases)
- All four roles against all three write methods (R9, R10).
- An allowed role must do the action under its own user name and source. A refused role must change
  nothing.

**`SeedDataTests.cs`** (new, 10 cases)
- Compares the seeded steps, limits, machines, lots, events and messages with PLAN.md section 6. The
  expected lines are written by hand, not calculated by the code under test.
- Checks the times as local time, the way PLAN.md gives them, although the database holds UTC.
- Seeding a database that already has data must change nothing, because the app seeds at every start.

### New syntax

| Syntax | Meaning |
|---|---|
| `record Actor(string UserName, ...)` | A class for data in one line. Two records with equal values are equal. |
| `class LotService(MesDbContext db)` | Primary constructor: `db` is passed in and usable in the whole class. |
| `params UserRole[] allowedRoles` | The caller can list any number of values, like PHP's `...$roles`. |
| `catch (...) when (...)` | Catches only if the condition is also true. |
| `x ?? throw ...`, `x ?? []` | Use `x`, or else throw / use an empty list. |
| `machine!` | "I know this is not null." It only informs the compiler; it checks nothing. |
| `.AsNoTracking()` | Read only: EF Core keeps no copy of the rows to compare when saving, so it does less work. Eloquent has nothing like it, because there each model remembers its own changes. |
| `.Include(l => l.CurrentStep!.Recipe.Versions)` | Loads the step, its recipe and all versions of that recipe, like `with('currentStep.recipe.versions')`. The `!` is for the compiler only: `CurrentStep` can be null. EF Core turns the expression into SQL and never runs it as C#, so a completed lot without a step causes no error. |
| `.AsSplitQuery()` | One SQL query per included list. This is what Laravel's `with()` always does. EF Core normally uses one big query with joins, which repeats each step for every version and machine. |
| `is { CurrentStep: not null } waitingLot` | Tests a property and gives the object a name in one go. |
| `out var value` | The method returns a second result through this variable. |
| `@inject`, `@{ }`, `@( )` | Razor: get a service, run C#, print an expression. Printed text is HTML-escaped. |
| `asp-page`, `asp-page-handler`, `asp-route-lot` | Tag helpers that build the address. `asp-page-handler="TrackIn"` calls `OnPostTrackInAsync`. |

In the tests:

| Syntax | Meaning |
|---|---|
| `[Fact]`, `[Theory]` + `[InlineData(...)]` | One test, or one test that runs once per line of data (PHPUnit's data provider). |
| `LotServiceCalls _calls = new(database)` | `new(...)` without a type: the compiler takes it from the left side. |
| `await using var db = ...` | Closes `db` at the end of the method, and waits for it. |
| `Func<Task>? beforeSave = null` | An optional parameter that is itself a function, like PHP's `?callable $f = null`. |
| `new SaveProbe(beforeSave: async () => { ... })` | `beforeSave:` names the argument. `async () => { }` is a function without a name. |
| `class SaveProbe(...) : SaveChangesInterceptor` + `override` | Inherits from an EF Core class and replaces one of its methods. |
| `ValueTask<...>` | A lighter `Task`. EF Core asks for this type here; you `await` it the same way. |
| `int SaveCount { get; private set; }` | Everyone can read it, only the class itself can change it. |
| `role switch { UserRole.Operator => ..., _ => ... }` | Gives back a value, like PHP's `match`. `_` is the default. |
| `lot.Events[^1]` | The last item; `[^2]` is the one before it. |
| `foreach (var (id, text) in before)` | Takes each key and value of a dictionary apart, like `foreach ($a as $id => $text)`. |
| `"""{"lot":"L0001"}"""` | Text in which quotes need no backslash. |
| `$"v{x}"`, `x?.Name` | Text with values in it; read `Name` only if `x` is not null. |

## 3. Laravel comparison

| .NET | Laravel |
|---|---|
| Razor Page (`.cshtml` + `PageModel`) | Blade view + controller for one page |
| `OnGetAsync`, `OnPostTrackInAsync` | Controller methods, chosen by name instead of a routes file |
| `_Layout.cshtml`, `@RenderBody()` | `layouts/app.blade.php`, `@yield('content')` |
| `TempData["Success"]` + redirect | `return redirect()->with('success', ...)` |
| Form tag helper with `method="post"` | `@csrf` is added automatically |
| `AddScoped<LotService>()` | `$this->app->scoped(LotService::class)`: one object per request |
| `IHttpContextAccessor` | the `request()` helper |
| `Include(l => l.Events)` | `with('events')`. Without it there is no lazy loading: the list is just empty |
| `SaveChangesAsync()` | all `save()` calls together inside `DB::transaction()` |
| `RowVersion` | no built-in equivalent; you would write `->where('version', $v)->update(...)` |
| `IAsyncLifetime`, collection fixture | `setUp()`, and a database shared by all test classes |

## 4. Interview questions

**Two people have the same lot open. What happens when both save?**
The page sends back the `RowVersion` it was drawn with, and the update says
`WHERE Id = ... AND RowVersion = ...`. SQL Server changes that value on every update, so the second
save matches no row. EF Core throws, and the user sees "This lot was changed by someone else". This is
optimistic concurrency: nothing is locked while people are reading. If the old form also breaks a rule,
the user sees that rule's message instead; section 5 explains why.

**Why is the role checked in the service and not only in the page?**
A hidden button is not security, because anyone can send the form by hand. The machine and the AI
assistant will also call the service without any page. One check in the service covers all of them.

**Why redirect after every POST?**
Without it, pressing F5 would send the form again and create a second lot. The redirect makes the last
request a GET, which is safe to repeat. The message survives the redirect in `TempData`, which is read
once and then removed.

## 5. Check output

`...` marks lines that were left out.

```
> dotnet build MiniMes.slnx -nologo
...
Build succeeded.
    0 Warning(s)
    0 Error(s)
```

```
> dotnet test MiniMes.slnx --no-build --logger "console;verbosity=normal"
...
  Passed MiniMes.Tests.CurrentUserTests.R9_EngineerCookie_IsEngineer [< 1 ms]
  Passed MiniMes.Tests.CurrentUserTests.R9_EngineerCookieInLowerCase_IsOperator [< 1 ms]
  Passed MiniMes.Tests.SeedDataTests.Seed_Lots_HaveTheFinalStatesFromThePlan [84 ms]
  Passed MiniMes.Tests.LotServiceTests.R4_TrackOut_PassAtStep10_WaitsAtStep20 [119 ms]
  Passed MiniMes.Tests.LotServiceTests.R5_TrackOut_Fail_HoldsTheOtherLotsAndBlocksTheMachine [219 ms]
  Passed MiniMes.Tests.LotServiceSaveTests.R5_Fail_ContainsOnlyActiveLotsThatRanOnTheMachine_InOneSave [659 ms]
  Passed MiniMes.Tests.LotServiceSaveTests.R7_TrackIn_StaleRowVersion_GivesTheMessageAndSavesNothing [132 ms]
  Passed MiniMes.Tests.LotServiceSaveTests.R7_TrackOut_ContainedLotChangedMeanwhile_SavesNothing [207 ms]
  Passed MiniMes.Tests.LotServiceSaveTests.R8_LaterActions_NeverChangeEarlierEvents [314 ms]
  Passed MiniMes.Tests.LotServiceRouteTests.R1_CreateLot_TwoAtTheSameMoment_NeverShareANumber [48 ms]
  Passed MiniMes.Tests.LotServiceRouteTests.R3_TrackOut_AfterAnotherVersionWasActivated_UsesTheVersionTheLotStartedWith [175 ms]
  Passed MiniMes.Tests.LotServiceRoleTests.R9_RoleThatIsNotAllowed_IsRefusedAndSavesNothing(role: Assistant, action: "track out") [48 ms]
...
Test Run Successful.
Total tests: 344
     Passed: 344
 Total time: 27.6363 Seconds
```

**Browser checks.** Two small scripts outside the repo (`$b` is their temporary folder) seed `MiniMes`
again, start the app, drive headless Edge and compare the page text at every step:

```
> powershell -ExecutionPolicy Bypass -File "$b\with-app.ps1" -Script "$b\task-03.mjs"
...
PASS / redirects to /Lots: 5 lots, route table, no badges
PASS five placeholder pages answer 200, /Privacy is gone
PASS create: L0006 Waiting at 10, track-in panel open
PASS 26 wafers rejected by the server
PASS track in at 10 on SPT-01: In process, limits and recipe version shown
PASS 200.12345, 200,5 and a too large number rejected
PASS track out 201: Pass, Waiting at 20
PASS step 30: skip message
PASS step 10 again: repeat message
PASS step 20 on LTH-01: not-qualified message
PASS old tab: R7 message, lot still In process on SPT-03
PASS 1030 at step 20 on SPT-03: hold message, badges 1 and 1, no containment
PASS switch to Engineer, then create L0007
PASS 207 at step 10: amber warning, the lot moves on
PASS SPT-03 blocked; manual 1030 on SPT-02 holds L0003 and L0004
PASS foreign return address and the role Equipment are ignored
PASS clock runs
PASS page and tables fit the window
PASS no page request left localhost (ignored 108 from the local antivirus), no script errors
App stopped
```

The ignored requests are not ours. The antivirus on this computer adds its own script to every http
page it sees. Wi-Fi was on during this run; the Wi-Fi-off check is done by hand.

| Screenshot in `docs/screenshots/` | What it shows |
|---|---|
| `task-03-lots.png` | `/Lots` on fresh seed data: five lots with status chips, empty panel, route table |
| `task-03-placeholder.png` | The Master data placeholder, with its sidebar link highlighted |
| `task-03-create.png` | Green "Created L0006"; the track-in panel suggests step 10 and SPT-01 |
| `task-03-track-out-panel.png` | L0006 In process on SPT-01; spec limits in red, control limits in amber, MO-BE v1 |
| `task-03-four-decimals.png` | 200.12345 refused: "at most 4 decimals"; the panel stays open |
| `task-03-track-out-201.png` | Green "Pass. L0006 moved to step 20" |
| `task-03-step-30-rejected.png` | Red "Skipping to step 30 is not allowed" |
| `task-03-lth-01-unqualified.png` | Red "LTH-01 is not qualified for step 20" |
| `task-03-two-tabs-r7.png` | The old tab after sending 201: the R7 message, then the real state (step 20, SPT-03) |
| `task-03-track-out-1030.png` | Red "Out of spec"; L0006 On hold; badges 1 (Holds) and 1 (Tools & SPC) |
| `task-03-engineer.png` | The role switch on Engineer, still on the same address |
| `task-03-warning.png` | 207 at step 10: amber message, and L0007 moves on to step 20 |
| `task-03-containment.png` | 1030 on SPT-02: L0003 and L0004 are held too; badges 4 and 2 |

In the taller pictures the sidebar ends early. It is fixed to the window, and the picture is taller
than the window; in a real browser it always fills the height.

### Showing R7 with two tabs

1. Create a lot (L0006) and track it in at step 10 on SPT-01.
2. Open its track-out panel in two tabs. Both forms now hold the same `RowVersion`.
3. In tab 1, track it out with 201, then track it in at step 20 on SPT-03.
4. In tab 2, which still shows step 10, send 201.

Tab 2 says "This lot was changed by someone else. Reload and try again." Without R7, the MES would have
taken 201 as the AlN thickness of step 20, failed the lot and blocked SPT-03.

**Why a status rule can answer first.** The service loads the lot as it is **now**, runs the rules, and
only then saves. The `RowVersion` is compared in the save. So if the lot's new status already forbids
the action, the rule stops it before the `RowVersion` is ever looked at:

- Both tabs show "Track in", and tab 1 tracks the lot in. Tab 2 then gets "L0006 is already in process
  on SPT-01. Track it out first." (R2).
- Both tabs show "Track out", and tab 1 tracks the lot out. Tab 2 then gets "Only a lot that is in
  process can be tracked out." (R3).

Nothing wrong is saved in either case. The R7 message appears only when the action is allowed again for
the changed lot, which is why tab 1 has to do two things in step 3.

### The aria attributes and the error page

These small checks read the HTML without a browser. On a freshly seeded database, in Development:

```
> powershell -ExecutionPolicy Bypass -File "$b\with-app.ps1" -Script "$b\aria-error.mjs"
...
PASS /Lots: 200
PASS aria-pressed as operator: Operator=true Engineer=false
PASS aria-current on: Lots
PASS aria-current count: 1
PASS aria-pressed as engineer: Operator=false Engineer=true
PASS /Error: 200
PASS error text: true
stylesheets: /lib/tabler/css/tabler.min.vnbwtw6wr2.css
PASS only the local Tabler CSS: true
PASS the stylesheet loads: 200 text/css
PASS and it is Tabler: true
PASS uses the shared layout: false
PASS html elements: 1
App stopped
```

Then the case that the error page is for: the published app in Production, with `MiniMes` dropped while
it runs. `/Lots` fails with status 500, and the user still gets a readable page with its styles:

```
> dotnet publish src/MiniMes.Web -c Debug -o "$b\publish" -nologo
...
  MiniMes.Web -> C:\Users\user\AppData\Local\Temp\claude\s\512599141506\scratchpad\browser\publish\
```

```
> powershell -ExecutionPolicy Bypass -File "$b\error-without-database.ps1"
App answers
Successfully dropped database 'MiniMes'.
PASS /Lots without a database: 500
PASS error text: true
stylesheets: /lib/tabler/css/tabler.min.vnbwtw6wr2.css
PASS only the local Tabler CSS: true
PASS the stylesheet loads: 200 text/css
PASS and it is Tabler: true
PASS uses the shared layout: false
PASS html elements: 1
App stopped
```

The letters in `tabler.min.vnbwtw6wr2.css` are a hash of the file, like the file names that Laravel's Vite
makes. A changed file gets a new address, so a browser never shows an old copy. Production needs the
published app: started from the build folder in Production, the app did not serve this file correctly.

### The database

**The history of the two lots:**

```
> powershell -ExecutionPolicy Bypass -File .\scripts\sql.ps1 "SELECT l.LotNumber, e.Type, e.UserName, e.Source, e.RecipeName, e.RecipeVersion, e.Measurement, e.Result FROM LotEvents e JOIN Lots l ON l.Id = e.LotId WHERE l.LotNumber IN ('L0006','L0007') ORDER BY e.Id"
LotNumber Type UserName Source RecipeName RecipeVersion Measurement Result
--------- ---- -------- ------ ---------- ------------- ----------- ------
L0006 Created op.lim Web NULL NULL NULL NULL
L0006 TrackIn op.lim Web MO-BE 1 NULL NULL
L0006 TrackOut op.lim Web MO-BE 1 201.0000 Pass
L0006 TrackIn op.lim Web ALN-1000 2 NULL NULL
L0006 TrackOut op.lim Web ALN-1000 2 1030.0000 Fail
L0006 Hold system System NULL NULL NULL NULL
L0007 Created eng.tan Web NULL NULL NULL NULL
...
(12 rows affected)
```

**The R7 check in the SQL that EF Core sends,** from the app's log of the browser run:

```
> Get-Content "$b\app.log" | Select-String -Pattern 'UPDATE \[Lots\]' -Context 0,3 | Select-Object -First 1 | ForEach-Object { $_.ToString() }
>       UPDATE [Lots] SET [CurrentEquipmentId] = @p17, [CurrentRecipeVersionId] = @p18, [Status] = @p19
        OUTPUT INSERTED.[RowVersion]
        WHERE [Id] = @p20 AND [RowVersion] = @p21;
...
```

**After all checks, `MiniMes` was dropped and seeded again:**

```
> powershell -ExecutionPolicy Bypass -File .\scripts\sql.ps1 "SELECT LotNumber, Status FROM Lots ORDER BY LotNumber"
LotNumber Status
--------- ------
L0001 Completed
L0002 Completed
L0003 Waiting
L0004 InProcess
L0005 Waiting

(5 rows affected)
```
