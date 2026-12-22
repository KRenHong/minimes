# Task 08b — Separate Dashboard, tidy Lots page

## 1. What was built

A UI change only. There is no new business rule, no model change and no new feature. **The owner decided
it himself** after using the app. He found the Lots page messy: tables and buttons of different sizes, and
the dashboard mixed in with the work. He approved five points:
1. A new **Dashboard** page (`/Dashboard`) holds the four KPI cards and the three server-side SVG charts.
   They moved from the Lots page unchanged (same `ReportingService`, same numbers, same `role="img"` and
   `<title>` labels). It is the home page (`/` redirects to it), the first item in the sidebar, and
   read-only for every role.
2. The **Lots** page is the work page: the new-lot form and the lots table, both full width. The track-in or
   track-out panel appears only for a chosen lot (`?lot=...&panel=in|out`), above the table. The empty
   placeholder card is gone. The panel still does everything it did before: step and machine selects, the
   four facts, the measurement input, the SPT-02 "Waiting for SPT-02 to report (S6F11)…" text with no
   input, Close, the R7 RowVersion field, antiforgery, the banners, and the refresh rule from Task 06.
3. The **Actions column has two fixed slots** in every row. Slot 1 is the status action (Track in, Track
   out or Decide hold). All three are the same width and size; Decide hold is red. Slot 1 is empty but keeps
   its width for Completed and Scrapped lots. Slot 2 is always History.
4. The **route table is removed** from the Lots page. Master data already shows the route, and the
   track-out panel shows the limits that matter.
5. **Consistent tables:** Wafers is right-aligned, lot numbers are in monospace, and the columns have fixed
   widths so the table does not jump. On other pages I only made one-class changes (section 2).

PLAN.md section 7 now describes this layout, with a note that the owner decided it.

**Decisions on how to do it**
- **Panel above the table, not beside it.** Beside the table, the table would get narrower whenever a
  panel opens, which is the jumping the owner disliked. Above it, the table keeps exactly the same width
  and column positions with or without a panel (measured in Edge, section 5). Opening a panel is a page
  load, so the browser starts at the top and the panel is visible at once.
- **Fixed column widths with `table-layout: fixed`.** The widths are set on the header cells through
  classes in `site.css`. "Current step" takes the rest, and a long step name may wrap there (at 1024 px
  it does). The widths fit a 1024 px window (fix round 1). A `min-width` of 44rem makes the table scroll
  sideways on an even smaller screen instead of squeezing the columns.
- **Slots as a CSS grid** (`grid-template-columns: 6.5rem 5rem`). Each button has `w-100`, so it fills its
  slot. An empty slot 1 is just an empty `<div>`, and the grid keeps its place.
- **`html { scrollbar-gutter: stable; }`** (fix round 1). The browser always keeps room for the
  vertical scrollbar. Without it, a page that grows taller than the window when a panel opens gets a
  scrollbar, and the whole table moves about 15 px to the left.
- **A POST that fits no handler is redirected to the page** (fix round 1, see "Fix round 1" in section 5).
- **Decide hold is `btn-danger`** (filled) instead of `btn-outline-danger`. So slot 1 is always a filled
  button of the same shape, and History is always the neutral one.
- **The chart partials moved** (`git mv`) from `Pages/Lots/` to `Pages/Dashboard/`. They are byte for byte
  the same. For a partial named without a path, Razor Pages looks first in the folder of the page that
  uses it, then in the folders above it, then in the `Shared` folders. So `<partial name="_WipChart">`
  in `Pages/Dashboard/Index.cshtml` finds `Pages/Dashboard/_WipChart.cshtml`, and no name changed.
- **The Lots page model no longer gets `ReportingService`.** It keeps `Route`, because the new-lot form
  names the product and first step, and the track-in panel lists every step. `GetRouteAsync` is shared
  with Holds and Master data and loads more than Lots needs (recipe versions and qualified machines). A
  lighter read only for Lots would add a second method for a small gain, so I left it. The machines
  are now loaded only when the track-in panel is shown (fix round 1).
- **Other pages, one-class changes only:** `text-end` on the number columns of the Tools yield table
  (Runs, Pass, Warn, Fail, Yield) and on the Master data version tables (LSL to USL). A
  `<span class="font-monospace">` around the lot number in the Master data qualification grid
  ("L0004 running") and in the Tools control-limit warning line. The History "Value" column was left
  alone: right-aligning it would need changes in two branches, which is more than one class.
- **Not changed:** the Error page's "Back to Lots" button. **Changed in fix round 1:** `GET /SwitchRole`
  and a role switch with a `returnUrl` that is not local now go to the home page (`/Index`, which
  redirects to the Dashboard) instead of `/Lots`.

**Earlier explain files that are now out of date** (left as they were; they record what was true at the
time): `task-03.md` says "`/` redirects to `/Lots`" and describes the side panel and route table;
`task-04.md`, `task-06.md` and `task-08.md` describe KPIs, charts and the route table on Lots screenshots.
From Task 08b on, `/` redirects to `/Dashboard`, the KPIs and charts are on the Dashboard, and the route
is only on Master data.

## 2. File by file

**`src/MiniMes.Web/Pages/Dashboard/Index.cshtml.cs`** (new)
- `IndexModel(ReportingService reportingService)`, with a primary constructor like the other pages. It
  has `OnGetAsync`, and one `OnPost()` that only redirects back to the page (fix round 1). So every
  role sees the same read-only page.
- It loads the same four things the Lots page loaded before: `GetKpiCountsAsync`, `GetWipByStepAsync`,
  `GetYieldByMachineAsync`, and `GetTrackOutsPerHourAsync(DateTime.Now)` (local time, because "today"
  and the chart's hours are local).

**`src/MiniMes.Web/Pages/Dashboard/Index.cshtml`** (new)
- The KPI row (`id="kpis"`, `kpi-wip` ...) and the charts row (`id="charts"`), copied from the old Lots
  page, so ids, classes and texts are the same.
- The subtitle tells the user where to go to change something: "To create or move lots, open the Lots
  page."

**`src/MiniMes.Web/Pages/Dashboard/_WipChart.cshtml`, `_ResultsChart.cshtml`, `_HourChart.cshtml`**
(moved from `Pages/Lots/`, unchanged)

**`src/MiniMes.Web/Pages/Index.cshtml.cs`** (changed): `RedirectToPage("/Dashboard/Index")`, and the
comment says the Dashboard is the home page.

**`src/MiniMes.Web/Pages/Shared/_Layout.cshtml`** (changed): `("/Dashboard/Index", "Dashboard", 0)` is the
first sidebar link, and the "Mini MES" brand link goes to the Dashboard.

**`src/MiniMes.Web/Pages/Lots/Index.cshtml.cs`** (changed)
- The constructor is `IndexModel(LotService lotService, CurrentUser currentUser)`. `Kpis`, `WipByStep`,
  `Yields` and `TrackOutsPerHour` and their four calls are gone.
- Comments: the class is "the work page"; `Route` says why it is still loaded; `TrackInLot` and
  `TrackOutLot` say that with neither set there is no panel at all. `RefreshWhileRunning` and the
  handlers are unchanged.
- Fix round 1: `Machines` is loaded only when the track-in panel is shown, and there is a new
  `OnPost()` that redirects to the page.

**`src/MiniMes.Web/Pages/Lots/Index.cshtml`** (changed)
- Order: new-lot card, then the panel card (only inside `@if (Model.TrackInLot ...)` /
  `else if (Model.TrackOutLot ...)`, with no `else`), then the lots card. All are full width.
- The panel header uses Tabler's `card-header` with `card-actions` for Close. The form fields sit in one
  row (`row g-3`: step `col-md-5`, machine `col-md-5`, button `col-md-2`). The four facts use
  `col-sm-6 col-xl-3`. The hidden `lotNumber` and `rowVersion` (R7) fields and the R3 comments are kept.
- Table: `class="... lots-table"`, header classes `col-lot`, `col-wafers text-end`, `col-status`,
  `col-machine` and `col-actions`, and a Wafers cell with `text-end`.
- Actions: `<div class="action-slots">` with exactly two `<div class="action-slot">`. Slot 1 holds the
  status button (`btn btn-sm btn-primary w-100` or `btn btn-sm btn-danger w-100`) or nothing. Slot 2 holds
  `btn btn-sm w-100` History.
- The route table is removed.

**`src/MiniMes.Web/wwwroot/css/site.css`** (changed)
- `.lots-table` (`table-layout: fixed; min-width: 44rem`) and the five column widths (Lot 5.5rem,
  Wafers 5rem, Status 7rem, Machine 5.5rem, Actions 14rem), under one comment block that explains
  `fixed`, the wrapping step name and the sideways scrolling.
- `.action-slots { display: grid; grid-template-columns: 6.5rem 5rem; gap: 0.5rem; }`, with a comment on
  the two slots. It also says that `.action-slot` has no style; that class only marks a slot for the
  tests.
- `html { scrollbar-gutter: stable; }` at the top, with a comment.
- The KPI comment now says "Dashboard".

**`src/MiniMes.Web/Services/KpiCounts.cs`** (changed, comment only): "at the top of the Dashboard".

**`src/MiniMes.Web/Pages/Tools/Index.cshtml`**, **`src/MiniMes.Web/Pages/MasterData/Index.cshtml`**
(changed, classes only): `text-end` on the number columns, and the monospace spans on lot numbers
(section 1).

**`src/MiniMes.Web/Pages/MasterData/Index.cshtml.cs`** (changed, fix round 1): the same `OnPost()` that
redirects to the page. Before, a POST with no handler or an unknown one was a 500 there too.

**`src/MiniMes.Web/Pages/SwitchRole.cshtml.cs`** (changed, fix round 1): both fallbacks use
`RedirectToPage("/Index")`, the home page.

**`PLAN.md`** (changed):
- Section 7: Dashboard in the sidebar, the note "decided by the owner", a Dashboard bullet and the new
  Lots bullet. The route sentence now points to Master data.
- Fix round 1: the refresh rule is written in full (2 s; 6 s on the page right after an action so its
  banner can be read; never while a form panel is open). `Dashboard/` is in the section 3 layout. There
  is an "08b" row in the task table, and a short "Task 08b" section with the five points and the checks.

**`README.md`** (changed): "it redirects to the Dashboard, `/Dashboard`". The pages table has a Dashboard
row (home page) and a new Lots row. The Master data row says "recipe versions with their limits".
`docs/demo-script.md` does not name the page, so it is unchanged.

**Tests**
- **`tests/MiniMes.Tests/DashboardPageTests.cs`** (new, 5 cases):
  - `/` gives 302 to `/Dashboard`.
  - The sidebar links in order, with `/Dashboard` first.
  - The seed for Operator and for Engineer: KPIs 3/0/2/0, both charts, "No track-outs yet today." (the
    test seed is on a fixed past day), and only one `<form>`, the role switch.
  - After L0005 fails 189 at step 10 on SPT-01: KPIs 0/3/2/1, equal to `ReportingService.GetKpiCountsAsync()`.
    The hand-counted `<title>` text of the WIP chart and the results chart. The hour chart starts with the
    hour of that track-out and the count 1. Fix round 1 made this safe around midnight: the test
    notes the local date before and after the request, and checks the hour chart only when both are the
    same day; then it expects the chart if the track-out was that day, else "No track-outs yet today.".
- **`tests/MiniMes.Tests/LotsPageTests.cs`** (new, 13 cases):
  - No `kpis`, `kpi-*`, `charts`, chart or `route` ids.
  - Every status once: the seed, plus L0005 on a manual hold and L0006 held and scrapped. Each row has
    exactly two slots, read as "text | href | class": Track in, Track out and Decide hold with their links
    and size classes, empty slot 1 for Completed and Scrapped, and History in slot 2 everywhere.
  - No panel for 7 URLs: no lot; `panel=in` without a lot; a lot without a panel; a panel that does not
    fit the status (L0003 out, L0004 in, L0001 in); an unknown lot. In those cases there is also no
    RowVersion field, no placeholder text and no marked row.
  - One panel for 3 URLs, with its form, title, one RowVersion field, the lotNumber field, Close and the
    marked row.
  - The track-out panel of L0004 shows the four facts (2595–2605 MHz, 2597–2603 MHz) and the input.
  - Fix round 1 (reviewer): the row dictionary and `Slots()` are plain `foreach` loops with
    `var link = Link.Match(content); if (link.Success) ... else ...`, no LINQ chain.
- **`tests/MiniMes.Tests/HandMadePostTests.cs`** (new in fix round 1, 17 cases):
  - A POST with a valid antiforgery token but no handler, or a handler the page does not have, to
    Dashboard, Lots, Holds, History, Tools, Equipment and Master data. It must answer below 500 and
    change nothing (`ReadEverythingAsync` before = after).
  - For the three pages I fixed (Dashboard, Lots, Master data, with and without an unknown handler): a
    302 whose `Location` is the page itself.
  - Before the fix it failed for exactly these six cases with "answered 500"; Holds, History, Tools and
    Equipment already answered below 500.
  - Holds, History, Tools and Equipment still draw their page on a hand-made POST, as they always did.
    They never crashed, so I left them as they are on purpose instead of adding the same `OnPost` there.
- **Changed test, `tests/MiniMes.Tests/ReportingViewNumbersTests.cs`**: `LotsPage` (the Lots `IndexModel`)
  became `DashboardPage` (the Dashboard `IndexModel`) in `Section8_YieldByTool_HandCounted_AndPagesShowTheSame`
  (`lots.Yields` became `dashboard.Yields`) and in `AssertPagesShowWipAsync`, which
  `Section8_WipByStep_SeedThenFailWithContainment_HandCounted` uses (`page.WipByStep`). The reason: the
  Lots page no longer has these properties, because the charts moved to the Dashboard. The expected values
  are the same. The assertion only moved to the page that now shows the numbers. The helper's constructor
  call lost `LotService` and `CurrentUser`, because the Dashboard needs only `ReportingService`. The
  comments say so.

**Written by minimes-tester** (not edited by me):
- **`tests/MiniMes.Tests/DashboardAndNavigationTests.cs`** (new):
  - Dashboard numbers after a warning and a fail, counted from the tables with EF Core (not from
    `ReportingService` or the views), and an accessible label on every chart.
  - A hand-made POST to `/Dashboard` and `/Dashboard?handler=Create`, as Operator and as Engineer: 400
    without a token, below 500 with one, and nothing changed. Its 4 cases failed in round 0 with a 500,
    which fix round 1 repaired (section 5).
  - The sidebar marks the current page, and the brand link goes home. The role switch returns to the page
    you were on, `/Dashboard` and a Lots panel URL included.
- **`tests/MiniMes.Tests/LotsPageWorkflowTests.cs`** (new): every form of the new Lots page through
  real HTTP requests (cookies, antiforgery, Post/Redirect/Get, banners):
  - create lot (R1: limits, wrong counts, the user of each role, R9);
  - track in with the selects, refusals and held or scrapped lots (R2);
  - typed track-out on the limits, pass, warning, last step, fail with containment, not a number, and the
    started recipe version (R3, R4, R5);
  - stale panels and two tabs (R7); posts without a token; numbers right-aligned, monospace lot numbers
    and fixed columns; the History button.
- **`tests/MiniMes.Tests/LocalAssetTests.cs`** (changed by the tester): `/` and `/Dashboard` added to the
  pages whose referenced files must all be served locally.
- **`tests/MiniMes.Tests/HandlerRoutingTests.cs`** (new in fix round 1, 11 cases). It shows that the new
  nameless `OnPost` does not swallow a real form:
  - every Master data form (Rename, AddStep with two refusals, CreateVersion then Activate twice,
    SaveQualifications) still runs its own named handler and shows its own banner, and the database
    changes only when the banner says so;
  - an operator posting to Rename, CreateVersion, Activate or SaveQualifications gets the engineer-only
    message (R9);
  - a misspelled handler (`/Lots?handler=TrackInn`, `/MasterData?handler=Renamed`) changes nothing and
    shows no banner.
- **`tests/MiniMes.Tests/PageClient.cs`** (changed by the tester): a new `PostPairsAsync` helper, like
  `PostAsync` but with a list of name/value pairs, so a form can send one name several times (the
  ticked "qualified" checkboxes of the qualification grid).

**`docs/screenshots/task-08b-*.png`** (new, 7 files): see section 5.

## 3. Laravel comparison

| This task | Closest Laravel equivalent |
|---|---|
| New Razor Page `Pages/Dashboard/Index.cshtml` + `IndexModel` | A new `DashboardController@index` with a `dashboard.blade.php` view and a `Route::get('/dashboard', ...)`; in Razor Pages the folder is the route |
| `RedirectToPage("/Dashboard/Index")` in `Pages/Index` | `Route::redirect('/', '/dashboard')` |
| `git mv` of `_WipChart.cshtml` to the Dashboard folder; `<partial name="_WipChart">` looks in the page's folder, then the folders above it, then `Shared` | Moving `@include('lots._wip-chart')` partials to `resources/views/dashboard/` (Blade needs the new dotted path; Razor finds it by folder) |
| Removing `ReportingService` from the Lots constructor | Removing an injected service from a controller's constructor once its view no longer needs it |
| `table-layout: fixed`, `text-end`, `w-100` | The same CSS and Bootstrap utility classes in a Blade view; nothing .NET-specific |
| `public IActionResult OnPost() { return RedirectToPage(); }` (a handler without a name catches every POST no named handler fits) | Laravel answers a POST to a GET-only route with 405 by itself; the closest hand-made version is a `Route::post('/dashboard', fn () => redirect('/dashboard'))` |
| `html { scrollbar-gutter: stable; }` | The same CSS in a Laravel app's stylesheet |
| The test `/` gives 302 with `Location: /Dashboard` | `$this->get('/')->assertRedirect('/dashboard')` |
| Reading the HTML with regexes in a page test | `$this->get('/lots')->assertSee(...)` / `assertDontSee(...)`, or Laravel Dusk for layout checks (here headless Edge) |

## 4. Interview questions

**Q: Why put the KPIs on their own page instead of keeping one big page?**
A: The two pages have different jobs. The Lots page is where an operator works: create a lot, track it
in and out. It should show the lots and the one form you are using, with nothing in between. The
Dashboard is for looking at the line: WIP, holds, results, throughput. It changes nothing, so it is safe
as the home page for every role. In MES terms, the dispatch/work screen is separate from the line
overview. Splitting them also made the Lots page model smaller (one service fewer).

**Q: How do you make sure the action buttons line up in every row?**
A: Every row renders the same structure: a two-column CSS grid with fixed widths. Slot 1 holds the status
button or nothing, and slot 2 holds History. The buttons are `w-100`, so their width comes from the slot,
not from their text. The table uses `table-layout: fixed` with fixed column widths, so the content of one
row cannot move the columns of the others. A test checks that every row has exactly two slots with the
right action and classes. A browser check measured the same x position and width for every button at
1568, 1280 and 1024 px, with and without a panel. `scrollbar-gutter: stable` keeps a scrollbar that
appears from moving the table.

**Q: You changed an existing test. Is that weakening it?**
A: No. `ReportingViewNumbersTests` checked that the page showing the charts gets the same numbers as the
SQL views. The charts moved from the Lots page to the Dashboard, so the test now builds the Dashboard page
model instead. The expected numbers, the setup and every assertion are the same. Only the page under test
changed, to the one that shows the numbers now. New tests also check that the Lots page no longer shows
them.

## 5. Check output

All commands from the repo root. The app was stopped before every build. No Edge ran during a build.

**Before the change** (headless Edge, `/Lots`, seed): button width and left x per row:
```
1568 ["L0005 Track in:68@822 History:66@898","L0004 Track out:76@822 History:66@906","L0003 Track in:68@822 History:66@898","L0002 History:66@822","L0001 History:66@822"]
1280 ["L0005 Track in:68@725 History:66@800","L0004 Track out:76@725 History:66@809","L0003 Track in:68@725 History:66@800","L0002 History:66@725","L0001 History:66@725"]
```
History started at three different x positions (898, 906, 822), and the status buttons were 68 or 76 px
wide. That is the raggedness the owner saw.

**Build**
```
> dotnet build MiniMes.slnx
Build succeeded.
    0 Warning(s)
    0 Error(s)
```

**New tests first** (`--filter DashboardPageTests|LotsPageTests`, verbosity normal):
```
Passed MiniMes.Tests.LotsPageTests.Task08b_LotsTable_EveryRowHasTwoActionSlots_WithTheActionOfItsStatus [2 s]
Passed ...Task08b_LotsPage_WithoutAFittingChosenLot_HasNoPanel(url: "/Lots?lot=L0004&panel=in")
Passed ...(url: "/Lots") / (url: "/Lots?lot=L0003") / (url: "/Lots?lot=L9999&panel=in") / (url: "/Lots?panel=in")
Passed ...(url: "/Lots?lot=L0001&panel=in") / (url: "/Lots?lot=L0003&panel=out")
Passed ...Task08b_LotsPage_WithAChosenLot_ShowsItsPanel (L0005 in, L0004 out, L0003 in)
Passed MiniMes.Tests.LotsPageTests.Task08b_TrackOutPanel_ShowsTheFactsAndTheInput
Passed MiniMes.Tests.LotsPageTests.Task08b_LotsPage_HasNoKpisChartsOrRouteTable_OnlyTheFormAndTheLots
Passed MiniMes.Tests.DashboardPageTests.Task08b_Dashboard_Seed_ShowsTheFourKpisAndTheCharts_ReadOnly_ForEveryRole(role: "Engineer")
Passed ...(role: "Operator")
Passed MiniMes.Tests.DashboardPageTests.Task08b_Home_RedirectsToTheDashboard
Passed MiniMes.Tests.DashboardPageTests.Task08b_Dashboard_AfterAFail_ShowsTheHandCountedNumbers_LikeReportingService
Passed MiniMes.Tests.DashboardPageTests.Task08b_Navigation_DashboardIsTheFirstItem
Total tests: 18
```
And the page tests around the Lots page (`DashboardPageTests`, `LotsPageTests`, `ReportingViewNumbersTests`,
`ToolsAlarmAndRefreshPageTests`, `EquipmentPagesTests`, `EquipmentFlowTests`, `LocalAssetTests`):
```
Passed!  - Failed:     0, Passed:    74, Skipped:     0, Total:    74, Duration: 47 s - MiniMes.Tests.dll (net10.0)
```

**Browser check** (headless Edge, freshly seeded MiniMes, scratchpad script `task-08b.mjs`):
```
PASS / -> /Dashboard; nav Dashboard first; KPIs 3/0/2/0; WIP and results charts role=img with their titles; hour chart: hour-title
PASS 1568 px, no panel: slot 1 at x=1291 (120 px), status buttons 120 px, History at x=1419 (96 px), table 1278 px
PASS 1568 px, track-in panel for L0003 (step 30, LTH-01 suggested, RowVersion and antiforgery fields); table width and columns unchanged
PASS 1568 px, track-out panel for L0004 (four facts, measurement input, RowVersion); table width and columns unchanged
PASS SPT-02 track-out panel: "Waiting for SPT-02 to report (S6F11)…", no input, refresh 6 s with the banner
PASS the page reloaded by itself and L0005 moved to step 30 after S6F11 (Normal result)
PASS Tools yield table and Master data version tables: number columns right-aligned
PASS 1280 px, no panel: slot 1 at x=1003 (120 px), status buttons 120 px, History at x=1131 (96 px), table 990 px
PASS 1280 px, track-in panel for L0003 (step 30, LTH-01 suggested, RowVersion and antiforgery fields); table width and columns unchanged
PASS 1280 px, track-out panel for L0004 (four facts, measurement input, RowVersion); table width and columns unchanged
PASS no script errors, no request left localhost
```
"Aligned" means, for every row: two slots; slot 1 and History each at one x; one width for all status
buttons and one for History; one height for every button; every cell at the same x as its header; no
sideways scrolling; Wafers `text-align: right`; the lot number in a monospace font. My first run stopped
at the 1280 px track-in check because my script expected L0005 at step 10, but the SPT-02 part of the
1568 pass had already moved it on. The script now uses L0003, which that part does not touch.

**Screenshots** (`docs/screenshots/`, 1568 px, each looked at). The dashboard screenshot is from round
0. `task-08b-lots.png` was retaken in fix round 1, and `task-08b-lots-1024.png` is new then. The
track-in, track-out, SPT-02 and on-hold screenshots were retaken in fix round 2, because fix round 1
changed all five fixed column widths and both slot widths (buttons 104 and 80 px). The descriptions
below are of the current files.
- `task-08b-dashboard.png`: "Dashboard" is active and first in the sidebar. KPIs: WIP 3, on hold 0,
  completed 2, tools needing a check 0. WIP by step: W 1 at 10, W 1 at 30, P 1 at 40. Results by machine:
  all Pass (SPT-01 4, SPT-02 3, SPT-03 1, LTH-01 3, TRM-01 2, PRB-01 2). Track-outs per hour: 3/9/3 from
  06:00 (the seed is today here, because the app started before midnight).
- `task-08b-lots.png` (fix round 1): the full-width new-lot card, then the lots table. No KPIs, charts,
  route table or placeholder card. Wafers is right-aligned, lot numbers are bold monospace. The blue Track
  in / Track out buttons have one width and sit in one column, the History buttons are in one column, and
  the Completed rows have an empty slot 1. The narrower columns leave "Current step" wide, and a thin
  empty strip on the right is the kept scrollbar gutter.
- `task-08b-lots-1024.png` (new in fix round 1, 1024 px, after L0005 failed and L0006 was created): the
  whole table fits in the card. L0006 has Track in; L0005, L0004 and L0003 have red Decide hold of the same
  width; the Completed rows have an empty slot 1. History is in one column inside the card. The step names
  wrap to two lines ("10 · Bottom / electrode"), and nothing else wraps. Badges: Holds 3, Tools & SPC 1.
- `task-08b-lots-track-in.png` (fix round 2): the "Track in L0003" card with Close on the right, the hint
  line, step "30 · Top electrode patterning", machine "LTH-01 (step 30)" and a Track in button in one
  row. L0003's row is marked. The table has the same columns and buttons as without the panel.
- `task-08b-lots-track-out.png` (fix round 2): "Track out L0004" with the four facts in one row (40 · Frequency
  trimming; TRM-01 · TRIM-2600 v1; spec 2595–2605 MHz in red; control 2597–2603 MHz in amber), the
  "Resonant frequency (MHz)" input with "e.g. 2600", and Track out.
- `task-08b-lots-spt02-waiting.png` (fix round 2): the green banner "L0005 tracked in at step 20 on SPT-02. The MES sent
  the start command (S2F41); …"; "Track out L0005" with SPT-02 · ALN-1000 v2, 985–1015 nm and 992–1008 nm;
  the teal "Waiting for SPT-02 to report (S6F11)…" bar with a spinner; no input. L0005 is In process on
  SPT-02 with Track out in slot 1.
- `task-08b-lots-on-hold.png` (fix round 2, from the demo run, after step 4, as operator): L0006, L0004 and L0003
  On hold with red "Decide hold" buttons, the same width and position as the blue Track in of L0005. The
  Completed rows have an empty slot 1. The sidebar badges are Holds 3 and Tools & SPC 1.

**Full demo flow 1-7** from a clean `scripts\reset-demo.ps1` and `dotnet run --project src/MiniMes.Web`
(the Task 08 script adapted: `/` now goes to `/Dashboard`; Dashboard KPIs compared with SQL at the start,
after the fail and at the end; Lots alignment checked; step 7 as raw JSON-RPC to `/mcp`):
```
> powershell -ExecutionPolicy Bypass -File .\scripts\reset-demo.ps1
dotnet ef will use MiniMes on (localdb)\MSSQLLocalDB.
...
Done. MiniMes on (localdb)\MSSQLLocalDB is empty and has all migrations.
EXIT CODE: 0
App (dotnet run, process 31996) answers 200
PASS clean reset: / -> /Dashboard (KPIs equal SQL); L0001-L0005 as seeded, 12 seeded SPT-02 messages, no request, nothing blocked, 6 recipe versions
PASS layout assets all local and 200 (/lib/tabler/css/tabler.min.vnbwtw6wr2.css, /css/site.x48vfv6bhh.css, /lib/tabler/js/tabler.min.g7u9ctf7hv.js, /js/site.ixjci0arih.js); removed jQuery files give 404
PASS demo step 1: L0006 created, tracked in at 10 on SPT-01, 201 is a Pass, waiting at step 20
PASS demo step 2: step 30 rejected, L0006 unchanged
PASS demo step 3: SPT-02 next result set to Out of spec
PASS after the fail: Lots actions aligned (Decide hold, Track in, Decide hold, Decide hold, (empty), (empty)); Dashboard KPIs 1 3 2 1 = SQL
PASS demo step 4: S2F41 (ALN-1000 v2), S2F42, S6F11 1030, S6F12 (S6F12 stored 5.7 s after the track-in page); L0006 Fail hold, L0003 and L0004 contained, SPT-02 blocked
PASS demo step 5: rework; history Created, Track in, Track out (Web), Track in, Track out by SPT-02 (Equipment), Hold by system, Rework by eng.tan
PASS demo step 6: v3 (988/994/1000/1006/1012) active; v2 unchanged (2 1 985.0000 992.0000 1000.0000 1008.0000 1015.0000 eng.tan -> inactive); L0001's history still shows ALN-1000 v2
PASS MCP initialize: server MiniMes.Web, protocol 2025-11-25; initialized -> HTTP 202; tools/list: get_equipment_status, get_lot_history, get_lots_on_hold, get_spc_summary, get_step_spec, get_tool_excursions, get_yield_by_tool, hold_lot, request_disposition
PASS "Is SPT-02 the problem?": held L0003/L0004 (Containment); SPC v2 4 runs Cpk 0.0998; yield SPT-02 75 % vs SPT-03 100 %; excursion L0006 1030 Fail caused 3 holds, L0001 to review; SPT-02 Blocked
PASS "Release L0003": no release tool (JSON-RPC -32602: Unknown tool: 'release_lot'); request_disposition created pending request #1; L0003 still OnHold
PASS demo step 7: the engineer approved the request on Holds; L0003 Waiting at 30; history shows AI request (Mcp) and "Approved AI request #1"
PASS at the end: Dashboard KPIs = SQL; Lots actions aligned (Track in, Track in, Decide hold, Track in, (empty), (empty))
PASS no request left localhost (pages seen: / /Dashboard /Lots /Equipment /Tools /Holds /History/L0006 /MasterData /History/L0001 /History/L0003; 124 antivirus requests ignored), no script errors
App stopped (process tree 31996); port 5080 is free
```
(The antivirus on this machine injects requests to its vendor's domain into every page. They are not from
the app.)

**Round 0 build, full test run, model check** (app stopped)
```
> dotnet build MiniMes.slnx
Build succeeded.
    0 Warning(s)
    0 Error(s)
> dotnet test MiniMes.slnx --no-build
Passed!  - Failed:     0, Passed:   980, Skipped:     0, Total:   980, Duration: 3 m 39 s - MiniMes.Tests.dll (net10.0)
> dotnet ef migrations has-pending-model-changes --no-build --project src/MiniMes.Web
No changes have been made to the model since the last migration.
```
980 = 962 after Task 08 + 5 `DashboardPageTests` + 13 `LotsPageTests`. One test file changed
(`ReportingViewNumbersTests.cs`, section 2), and no test was removed or skipped.

### Fix round 1 (after the tester's 1042 tests and the review)

**What was wrong and what changed**
1. **A POST that fits no handler gave a 500.** The tester's `Task08b_Dashboard_HandMadePost_ChangesNothing`
   (4 cases) posted with a valid token to `/Dashboard` and `/Dashboard?handler=Create`. Razor Pages found
   no method to run, drew the page without `OnGetAsync`, and `Model.Kpis` was null. My own new test showed
   the same 500 on `/Lots` and `/MasterData` (no handler, or an unknown one). Holds, History, Tools and
   Equipment already answered below 500. Fix: those three pages get
   `public IActionResult OnPost() { return RedirectToPage(); }`. A handler without a name is used for
   every POST that no named handler fits. A named handler still wins when its name is given, so the
   existing Create, TrackIn, AddStep, ... tests still pass. The answer is a redirect to the page, like the
   end of every other POST, and nothing is changed. I chose this over a 405 or over properties that are
   never null, because it is one short method that uses the Post/Redirect/Get the app already uses
   everywhere. A page with empty data would also have shown "0 lots" as if it were true.
2. **At 1024 px the table was wider than its card** (min-width 864 px, card 734 px). The columns are
   narrower now (section 2), with min-width 44rem and slots of 6.5rem and 5rem. At 1024 px the step name
   wraps; everything else fits.
3. **The vertical scrollbar moved the table 15 px.** `html { scrollbar-gutter: stable; }`.
4. **`Slots()` and the row dictionary** are plain `foreach` loops (reviewer).
5. **Smaller points:** machines loaded only for the track-in panel; PLAN.md (layout, task table, Task 08b
   section, refresh text); the `.action-slot` comment; `SwitchRole` goes home; the hour-chart test is safe
   around midnight; this file reworded (partial lookup, one CSS comment block, the tester's files).
   `Kpis = null!` on the Dashboard stays: with `OnPost` the page is never drawn without `OnGetAsync`, and an
   "empty" `KpiCounts(0, 0, 0, 0)` would look like real numbers.

**The new test before the fix** (`HandMadePostTests`, first version: below 500 and nothing changed):
```
POST /Lots answered 500
POST /MasterData?handler=Nothing answered 500
POST /MasterData answered 500
Passed ...(page: "/Tools") / (page: "/History/L0001") / (page: "/Equipment") / (page: "/Holds", query: "?handler=Nothing") / (page: "/Holds")
POST /Dashboard?handler=Create answered 500
POST /Dashboard answered 500
POST /Lots?handler=Nothing answered 500
Total tests: 11
```

**After the fix, the affected tests** (`HandMadePostTests`, `DashboardPageTests`, `LotsPageTests`, the
tester's `DashboardAndNavigationTests` and `LotsPageWorkflowTests`, `*MasterData*`, `CurrentUserTests`):
```
Passed!  - Failed:     0, Passed:   193, Skipped:     0, Total:   193, Duration: 1 m 8 s - MiniMes.Tests.dll (net10.0)
```

**Edge measurements** (scratchpad script `task-08b-r1.mjs`, freshly seeded MiniMes, window height 900):
```
PASS 1568 seed, no panel: slot 1 x=1324, actions 104 px, History x=1436 (80 px, right 1516 <= card 1537), table 1263 px, step lines max 1, page scrolls: false
PASS 1568 /Lots?lot=L0003&panel=in: slot 1 x=1324, ... same x as without the panel
PASS 1568 /Lots?lot=L0004&panel=out: slot 1 x=1324, ... same x as without the panel
PASS 1280 seed, no panel: slot 1 x=1036, actions 104 px, History x=1148 (80 px, right 1228 <= card 1249), table 975 px, step lines max 1, page scrolls: false
PASS 1280 /Lots?lot=L0003&panel=in / L0004&panel=out: slot 1 x=1036, ... same x as without the panel
PASS 1024 seed, no panel: slot 1 x=780, actions 104 px, History x=892 (80 px, right 972 <= card 993), table 719 px, step lines max 2, page scrolls: false
PASS 1024 /Lots?lot=L0003&panel=in: slot 1 x=780, ..., page scrolls: true; same x as without the panel
PASS 1024 /Lots?lot=L0004&panel=out: slot 1 x=780, ..., page scrolls: true; same x as without the panel
PASS setup: L0005 failed (L0003, L0004 contained), L0006 created
PASS 1568 with held lots [Track in, Decide hold, Decide hold, Decide hold, (empty), (empty)]: slot 1 x=1324, ..., page scrolls: false
PASS 1568 with held lots + L0006 track-in panel: slot 1 x=1324, ..., page scrolls: true; same x as without the panel
PASS 1280 with held lots [...]: slot 1 x=1036, ..., page scrolls: false
PASS 1280 with held lots + L0006 track-in panel: slot 1 x=1036, ..., page scrolls: true; same x as without the panel
PASS 1024 with held lots [...]: slot 1 x=780, ..., step lines max 2, page scrolls: false
PASS 1024 with held lots + L0006 track-in panel: slot 1 x=780, ..., page scrolls: true; same x as without the panel
PASS no script errors, no request left localhost
```
Each line also checks: two slots per row; slot 1 and History at one x; one width for the status actions;
one height for every button; every button's text fits; cells at the same x in every row; no sideways
scrolling; History inside the card. "page scrolls: true" with the same x as without the panel is the
scrollbar-gutter fix at work (at 1568 and 1280 px it shows with the held lots plus a panel).

**Full demo flow 1-7** from a clean reset (the same script as above; its on-hold screenshot went to the
scratchpad this time):
```
App (dotnet run, process 24320) answers 200
PASS clean reset: / -> /Dashboard (KPIs equal SQL); L0001-L0005 as seeded, 12 seeded SPT-02 messages, no request, nothing blocked, 6 recipe versions
PASS layout assets all local and 200 (/lib/tabler/css/tabler.min.vnbwtw6wr2.css, /css/site.qvs8qit1su.css, /lib/tabler/js/tabler.min.g7u9ctf7hv.js, /js/site.ixjci0arih.js); removed jQuery files give 404
PASS demo step 1 ... PASS demo step 3 (as above)
PASS after the fail: Lots actions aligned (Decide hold, Track in, Decide hold, Decide hold, (empty), (empty)); Dashboard KPIs 1 3 2 1 = SQL
PASS demo step 4: S2F41 (ALN-1000 v2), S2F42, S6F11 1030, S6F12 (S6F12 stored 5.7 s after the track-in page); L0006 Fail hold, L0003 and L0004 contained, SPT-02 blocked
PASS demo step 5 ... PASS demo step 7 (as above; request #1 approved, L0003 Waiting at 30)
PASS at the end: Dashboard KPIs = SQL; Lots actions aligned (Track in, Track in, Decide hold, Track in, (empty), (empty))
PASS no request left localhost (pages seen: / /Dashboard /Lots /Equipment /Tools /Holds /History/L0006 /MasterData /History/L0001 /History/L0003; 121 antivirus requests ignored), no script errors
App stopped (process tree 24320); port 5080 is free
```

**Final build, full test run, model check** (app stopped)
```
> dotnet build MiniMes.slnx
Build succeeded.
    0 Warning(s)
    0 Error(s)
> dotnet test MiniMes.slnx --no-build
Passed!  - Failed:     0, Passed:  1059, Skipped:     0, Total:  1059, Duration: 4 m 16 s - MiniMes.Tests.dll (net10.0)
> dotnet ef migrations has-pending-model-changes --no-build --project src/MiniMes.Web
No changes have been made to the model since the last migration.
```
1059 = the tester's 1042 + 17 `HandMadePostTests`. The 4 failing tester cases pass now.

### Fix round 2 (last round: both agents said ready to merge; tester 1070/1070, demo 85/85)

**What changed**
1. **Screenshots retaken** (reviewer): `task-08b-lots-track-in.png`, `-lots-track-out.png` and
   `-lots-spt02-waiting.png` with `task-08b.mjs`, and `-lots-on-hold.png` with the demo script. Each was
   looked at (descriptions above). The note above the list no longer says the old ones were "unchanged".
2. **Comments:**
   - the Dashboard page model now says "It only reads: it has no form, and its one POST handler only
     redirects back";
   - `site.css` shows the sum above `.col-actions`: "14rem = slots 6.5 + 0.5 gap + 5 = 12rem, plus 0.75rem +
     1.25rem cell padding (0 slack)".
3. **This file:**
   - the Laravel table writes `OnPost` with a block body, as the code does;
   - a sentence on why Holds, History, Tools and Equipment were left as they are;
   - bullets for the tester's `HandlerRoutingTests.cs` and `PageClient.PostPairsAsync`.
4. **The wrap at 1024 px is cosmetic.** On the fresh seed, a row whose step name wraps is 65 px high
   instead of 57, and the buttons still line up (measured, read-only, during the final seeding start):
```
1568: L0005 h=57 stepLines=1 slot1x=1324 historyX=1436 | L0004 h=57 ... | L0003 h=57 ... | L0002 h=57 ... | L0001 h=57 stepLines=1 slot1x=1324 historyX=1436
1024: L0005 h=65 stepLines=2 slot1x=780 historyX=892 | L0004 h=65 stepLines=2 slot1x=780 historyX=892 | L0003 h=65 stepLines=2 slot1x=780 historyX=892 | L0002 h=57 stepLines=1 slot1x=780 historyX=892 | L0001 h=57 stepLines=1 slot1x=780 historyX=892
```

**Screenshot run** (`task-08b.mjs`, with its dashboard and lots screenshots sent to the scratchpad):
```
PASS / -> /Dashboard; nav Dashboard first; KPIs 3/0/2/0; WIP and results charts role=img with their titles; hour chart: true
PASS 1568 px, no panel: slot 1 at x=1324 (104 px), status buttons 104 px, History at x=1436 (80 px), table 1263 px
PASS 1568 px, track-in panel for L0003 (step 30, LTH-01 suggested, RowVersion and antiforgery fields); table width and columns unchanged
PASS 1568 px, track-out panel for L0004 (four facts, measurement input, RowVersion); table width and columns unchanged
PASS SPT-02 track-out panel: "Waiting for SPT-02 to report (S6F11)…", no input, refresh 6 s with the banner
PASS the page reloaded by itself and L0005 moved to step 30 after S6F11 (Normal result)
PASS Tools yield table and Master data version tables: number columns right-aligned
PASS 1280 px, no panel: slot 1 at x=1036 (104 px), status buttons 104 px, History at x=1148 (80 px), table 975 px
PASS 1280 px, track-in panel ... / track-out panel ...; table width and columns unchanged
PASS no script errors, no request left localhost
```
("hour chart: true" means "No track-outs yet today.": the run was after midnight and before 09:00, so
the seed is dated the day before.)

**Demo flow 1-7** from a clean reset (it retook `task-08b-lots-on-hold.png`):
```
RESET EXIT CODE: 0
App (dotnet run, process 17444) answers 200
PASS clean reset: / -> /Dashboard (KPIs equal SQL); L0001-L0005 as seeded, 12 seeded SPT-02 messages, no request, nothing blocked, 6 recipe versions
PASS layout assets all local and 200 (... /css/site.hb0h8euk3u.css ...); removed jQuery files give 404
PASS demo step 1 / step 2 / step 3
PASS after the fail: Lots actions aligned (Decide hold, Track in, Decide hold, Decide hold, (empty), (empty)); Dashboard KPIs 1 3 2 1 = SQL
PASS demo step 4: S2F41 (ALN-1000 v2), S2F42, S6F11 1030, S6F12 (S6F12 stored 5.5 s after the track-in page); L0006 Fail hold, L0003 and L0004 contained, SPT-02 blocked
PASS demo step 5 / step 6 / MCP initialize (9 tools) / "Is SPT-02 the problem?" / "Release L0003" -> -32602, pending request #1
PASS demo step 7: the engineer approved the request on Holds; L0003 Waiting at 30; history shows AI request (Mcp) and "Approved AI request #1"
PASS at the end: Dashboard KPIs = SQL; Lots actions aligned (Track in, Track in, Decide hold, Track in, (empty), (empty))
PASS no request left localhost (...; 125 antivirus requests ignored), no script errors
NODE EXIT: 0
App stopped (process tree 17444); port 5080 is free
```

**Final build, full test run, model check** (app stopped)
```
> dotnet build MiniMes.slnx
Build succeeded.
    0 Warning(s)
    0 Error(s)
> dotnet test MiniMes.slnx --no-build
Passed!  - Failed:     0, Passed:  1070, Skipped:     0, Total:  1070, Duration: 4 m 41 s - MiniMes.Tests.dll (net10.0)
> dotnet ef migrations has-pending-model-changes --no-build --project src/MiniMes.Web
No changes have been made to the model since the last migration.
```
**Final totals:**
- 1070 = 962 after Task 08, plus 18 of mine in round 0 (5 `DashboardPageTests`, 13 `LotsPageTests`), plus
  17 `HandMadePostTests` (fix round 1), plus the tester's 73 Task 08b cases (`DashboardAndNavigationTests`,
  `LotsPageWorkflowTests`, the 2 new `LocalAssetTests` rows and the 11 `HandlerRoutingTests`).
- Changed test files: `ReportingViewNumbersTests.cs` (round 0), and `LotsPageTests.cs` and
  `DashboardPageTests.cs` (fix round 1, my own). No test was removed or skipped.

**Afterwards:** `MiniMes` was reset with `scripts\reset-demo.ps1` (exit 0) and seeded by one app start
(`dotnet run --project src/MiniMes.Web`, then stopped): L0001 and L0002 Completed, L0003 Waiting,
L0004 InProcess, L0005 Waiting. Port 5080 is free.
