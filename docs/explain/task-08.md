# Task 08 — Demo readiness

## 1. What was built

No new feature and no model change. The demo can now be reset and run by someone who has only the
repo: `scripts/reset-demo.ps1` drops the database `MiniMes` and creates it again with all migrations
(the app seeds it on its next start, and that restart also resets the simulated machine). Before
dropping, the script asks EF Core which database it would use and refuses anything but `MiniMes` on
`(localdb)\MSSQLLocalDB`. `README.md` explains prerequisites, run, reset, tests, MCP, pages and roles,
the demo flow and the honest limits (the machine is simulated, there is no login, `/mcp` has no
authentication). `docs/demo-script.md` is a placeholder with the 7 step titles, for the owner to write.
The unused template files left from Task 00 (`_ValidationScriptsPartial.cshtml` and three jQuery
folders) are deleted, as `docs/review-notes.md` planned. The full demo flow 1-7 was run in headless Edge
from a clean reset. For step 7 the check sent raw JSON-RPC messages to `/mcp` itself; no AI client was
used (connecting Claude Code is left to the owner).

**Decisions on how to do it (execution plan Q29)** (PLAN.md Task 08 says "drop and recreate the
database, reseed, reset the simulator"; the execution plan's Q29 decision and its Task 08 steps say how):
- **The script does not start the app or seed** (execution plan Q29: "the seed runs on startup,
  simulator reset = app restart"). The seed lives in `Program.cs` with the date of the start (Q8), so
  starting the app is the reseed. The script ends by printing the command to start it.
- **Two guards for Q19 ("drop only MiniMes"), in this order:**
  1. without calling dotnet, refuse when an environment variable would replace the `Mes` connection
     string: `ConnectionStrings__Mes`, `ConnectionStrings:Mes`, or `<prefix>CONNSTR_Mes` (the ASP.NET
     Core docs list 11 such prefixes: `SQLCONNSTR_`, `SQLAZURECONNSTR_`, `MYSQLCONNSTR_`,
     `CUSTOMCONNSTR_`, ...; each becomes `ConnectionStrings:Mes`), any case;
  2. then ask EF Core: `dotnet ef dbcontext info --json --prefix-output` with the same app arguments as
     the drop, read `databaseName` and `dataSource` from the `data:` lines, and refuse unless they are
     `MiniMes` and `(localdb)\MSSQLLocalDB`. This catches every other way (a changed
     `appsettings.Development.json`, for example; tested). The drop and update then run `--no-build`.
- **The environment is an app argument, not an environment variable:** `-- --environment Development`
  on every `dotnet ef` call. The ASP.NET Core docs say `DOTNET_ENVIRONMENT` beats
  `ASPNETCORE_ENVIRONMENT` with `WebApplication.CreateBuilder`, and the command line beats both
  ("Configuration": the command-line provider has the highest priority). Tested: with
  `DOTNET_ENVIRONMENT=Production` and `ASPNETCORE_ENVIRONMENT=Development`, `dbcontext info` without the
  argument found no connection string at all; with it, `MiniMes`.
- **Quiet output, also as an app argument:** `--Logging:LogLevel:Default=Warning` hides EF Core's SQL
  log (about 300 lines at Information level in the first run). So the script sets **no** environment
  variable at all, and the caller's terminal stays as it was without any save and restore.
- **The "app is running" check fails closed:** it lists all listening ports and all processes with
  `-ErrorAction Stop` inside `try`/`catch`; if Windows cannot answer, the script refuses. It refuses when
  anything listens on 5080 and also when a `MiniMes.Web` process runs on any port.
- **`dotnet` must exist** (`Get-Command`), checked before the first dotnet call.
- **README "Honest notes"** also points to `docs/review-notes.md` for the other known limits.

**Deviations:** none from the plan. No test was changed by me. Fix round 1 changed the script's design
(above); the tester then rewrote `ResetDemoScriptTests.cs` for it (33 cases, all passing).

## 2. File by file

**`scripts/reset-demo.ps1`** (new)
- Top comment: how to run it, the order (stop app, reset, start app), the comparison with
  `php artisan migrate:fresh --seed` and its two differences (no seed here; the simulator lives in
  memory, so a restart resets it), and the promise: only `MiniMes` on `(localdb)\MSSQLLocalDB`.
- `$appArguments = @('--', '--environment', 'Development', '--Logging:LogLevel:Default=Warning')`,
  passed to every `dotnet ef` call with `@appArguments` (PowerShell "splatting": each array item becomes
  one argument). Everything after `--` goes to `WebApplication.CreateBuilder(args)` in `Program.cs`.
- Refusals before anything changes, each with a red `RESET FAILED: ...` line and exit code 1 through
  `Exit-WithError`: app running (port 5080 or a `MiniMes.Web` process; fails closed), an overriding
  environment variable, no `dotnet`, `dbcontext info` failing or naming another database (its captured
  build lines, e.g. "error: Build failed.", are printed before its exit code is checked). After the drop
  and the update a `$LASTEXITCODE` check each, because PowerShell does not stop when an external program
  fails. "Done." names the database from EF Core's answer and is printed only when both steps succeeded.
- `$PSScriptRoot` is the script's own folder; `Split-Path -Parent` gives the repo root, so it works from
  any current folder.
- Plain ASCII and only Windows PowerShell 5.1 syntax (no `&&`, `??`, ternary). A UTF-8 file without a
  BOM is read as ANSI by 5.1, so any non-ASCII character could break it; the check found 0 such bytes.

**`README.md`** (new)
- Prerequisites with a check command each (dotnet-ef install pinned to 10.0.16); run; reset with every
  refusal listed; SQL helper; tests (service tests use `MiniMes_Tests` directly, page, equipment and MCP
  tests start the whole app; the script's tests use a fake `dotnet`); pages with URLs; roles.
- MCP: `claude mcp add ...`, scope via `--help`; `/mcp` answers only POST JSON-RPC (a browser GET gives
  404, checked); the 9 tools, resource, prompt and what the AI may do; the demo flow; honest notes.
- Every command in it was run for this task (section 5), except the `dotnet tool install` (already
  installed) and `claude mcp add` itself (it changes the owner's Claude Code settings).

**`docs/demo-script.md`** (new): placeholder: a heading, a note that the owner writes it, and the 7 steps
from PLAN.md section 1 as an outline.

**`docs/review-notes.md`** (changed): the Task 08 item is ticked, with what the search found.

**Deleted:** `src/MiniMes.Web/Pages/Shared/_ValidationScriptsPartial.cshtml`,
`src/MiniMes.Web/wwwroot/lib/jquery/`, `.../jquery-validation/`, `.../jquery-validation-unobtrusive/`
(16 tracked files, all from the Razor Pages template).
- Before deleting: a search for `ValidationScripts` and `jquery` across the repo found only the partial
  itself, old explain files and Bootstrap's optional `window.jQuery` check inside `tabler.min.js` (Tabler
  uses jQuery if a page loads it; it does not need it). No page uses `<partial name="_ValidationScriptsPartial">`
  or a `Scripts` section, and no test mentions the files.
- After deleting: build with 0 warnings, the old URLs give 404, the pages load their four files
  (Tabler CSS/JS, `site.css`, `site.js`) with 200, and no page has a script error.

**`docs/screenshots/task-08-*.png`** (new, 13 files): see section 5.

**Written by minimes-tester** (not edited by me):
- **`tests/MiniMes.Tests/ResetDemoScriptTests.cs`** (33 cases, rewritten by the tester for the fix-round-1
  design): runs the real `reset-demo.ps1` with Windows PowerShell 5.1, but with a PATH that holds only a
  temporary folder with a fake `dotnet.cmd` and the Windows folders, so no test can drop a database. The
  fake logs every call's arguments and answers `ef dbcontext info` with the **captured real output** of
  that command on this project (`info:` build lines, then the JSON on `data:` lines).
- Success: exactly 3 calls in order (`dbcontext info --json`, `database drop --force --no-build`,
  `database update --no-build`), each with `--project <repo>\src\MiniMes.Web` and
  `-- --environment Development`, from the repo root and from another folder; the caller's variables are
  the same afterwards; with `DOTNET_ENVIRONMENT=Production` the script still passes Development and leaves
  the variable alone; a failing drop or update gives exit 1.
- Q19 refusals with no drop: 11 variable names (`ConnectionStrings__Mes`, `ConnectionStrings:Mes`, five
  `*CONNSTR_Mes` prefixes, and four mixed-case forms) refused before any dotnet call; 7 wrong `dbcontext info`
  answers (database `MiniMes_QueryPlan`, `MiniMes_Tests`, `master` or empty; server `.\SQLEXPRESS`,
  `(localdb)\OtherInstance` or empty) refused after only that call; no JSON, broken JSON or an empty
  answer refused; a failing `dbcontext info` refused; no `dotnet` refused.
- The app check: a real `TcpListener` on 5080; a **stand-in process**, a copy of Windows' `PING.EXE` named
  `MiniMes.Web.exe` (so nothing of the app starts), for "MiniMes.Web on another port"; and fail closed,
  with `Get-NetTCPConnection` or `Get-Process` replaced by a function that writes an error.
- Its first version found the bug fixed in round 1: with `SQLCONNSTR_Mes` set, the first script dropped
  the database named in it.
- **`tests/MiniMes.Tests/LocalAssetTests.cs`**: starts the whole app (`TestApp`) and, for every page
  (Lots with both panels, Holds, History, Tools, Equipment, Master data, Error), reads the HTML, collects
  every `src`/`href`, asserts none points to the internet, and requests each local file: all must be 200.
- It also asserts that the three deleted jQuery URLs give 404, so the removed template files cannot
  come back unnoticed.

## 3. Laravel comparison

| This task | Closest Laravel equivalent |
|---|---|
| `scripts/reset-demo.ps1` | `php artisan migrate:fresh --seed`, wrapped in a small shell script |
| `dotnet ef database drop --force` | `php artisan db:wipe --force` (but it drops the whole database, not only its tables) |
| `dotnet ef database update` | `php artisan migrate` (here on a database it first creates; EF Core creates it if missing) |
| `dotnet ef dbcontext info` | `php artisan db:show`, which prints the connection and database the app would use |
| Seed on app startup (`SeedData.SeedAsync` in `Program.cs`) | A `DatabaseSeeder` run by `--seed`; here the app runs it itself when the database is empty |
| Restart the app to reset the simulator | Restarting a queue worker (`php artisan queue:restart`): state held in a long-running process's memory is gone |
| `-- --environment Development` | `php artisan migrate --env=local`: the command-line option wins over `APP_ENV` |
| `--Logging:LogLevel:Default=Warning` | Setting `LOG_LEVEL=warning` for one command, but here as a command-line setting |
| `ConnectionStrings__Mes`, `SQLCONNSTR_Mes` environment variables | `DB_DATABASE` / `DATABASE_URL` in the environment overriding `.env`; `__` stands for a nested key (`ConnectionStrings:Mes`) |
| `$LASTEXITCODE` check after `dotnet` | `set -e` in a bash script, or checking `$?`; PowerShell does not stop on an external program's failure by itself |
| `$PSScriptRoot` | `__DIR__` in PHP, `$(dirname "$0")` in bash |
| `-ExecutionPolicy Bypass` | No equivalent; Windows may refuse to run unsigned `.ps1` files by default |
| `README.md` with run/reset/test | A Laravel project's README: `composer install`, `php artisan migrate --seed`, `php artisan serve`, `php artisan test` |
| Deleting jQuery from `wwwroot/lib` | Removing an unused package from `package.json` and `public/` after the Blade layout stopped loading it |
| The tester's fake `dotnet.cmd` on PATH | Faking a process in a Pest/PHPUnit test (`Process::fake()`), so the test never runs the real command |

## 4. Interview questions

**Q: Why does the reset script not seed the database itself?**
A: The seed already runs in the app: at startup `Program.cs` migrates and, if the database is empty, seeds
with the date of that start (today, or yesterday before 09:00). A second seed path in a script would
duplicate that and could drift from it. And the app must restart anyway, because the simulated machine
keeps its next-result setting and its run in progress in memory. So the reset is "drop + migrate", and
starting the app is the seed and the simulator reset in one.

**Q: Why does the script refuse to run while the app is running, and why "fail closed"?**
A: Dropping the database under a running app cuts it off in the middle of the demo (the drop puts the
database in single-user mode and rolls back everyone else), and only a restart clears the simulator's
memory. (A running app also locks its DLLs, which breaks the build only if the code changed since it was
built.) The script checks both port 5080 and any `MiniMes.Web` process. "Fail closed" means: if Windows
cannot list the ports or processes, the script refuses instead of assuming that nothing runs. A safety
check that says "fine" when it could not look is worse than none.

**Q: How does the script make sure it only ever drops MiniMes?**
A: It does not trust its own guess about the configuration. .NET reads the connection string from many
places: appsettings files, user secrets, environment variables (`ConnectionStrings__Mes`, and Azure-style
`SQLCONNSTR_Mes`), the command line. The first version only checked one variable, and the tester showed
that `SQLCONNSTR_Mes` made it drop another database. Now a quick check refuses the known variables before
any dotnet runs, and then the script asks EF Core itself with `dotnet ef dbcontext info`, using exactly
the same arguments as the drop, and refuses unless the answer is `MiniMes` on `(localdb)\MSSQLLocalDB`.
The environment is passed as `--environment Development` on the command line, which beats both
`DOTNET_ENVIRONMENT` and `ASPNETCORE_ENVIRONMENT`. Every failure stops with exit code 1, because
PowerShell does not stop by itself when an external program fails.

## 5. Check output

All commands from the repo root unless noted. The app was stopped before every build and reset.

**Search before deleting** (layout, pages, tests, docs):
```
> rg -i "ValidationScripts|jquery" (excluding the jquery folders themselves)
docs\explain\task-00.md:83:  files to explain. jQuery and jquery-validation stay: the template's
docs\explain\task-00.md:84:  `_ValidationScriptsPartial` uses them for client-side form validation.
docs\explain\task-00.md:184:/lib/jquery/dist/jquery.min.js                200  87,533 bytes
docs\explain\task-03.md:80:- jQuery is no longer loaded, because nothing uses it.
docs\review-notes.md:27:- [ ] **Task 08:** remove the unused template files: ...
src\MiniMes.Web\Pages\Shared\_ValidationScriptsPartial.cshtml:1:<script src="~/lib/jquery-validation/dist/jquery.validate.min.js"></script>
src\MiniMes.Web\Pages\Shared\_ValidationScriptsPartial.cshtml:2:<script src="~/lib/jquery-validation-unobtrusive/dist/jquery.validate.unobtrusive.min.js"></script>
src\MiniMes.Web\wwwroot\lib\tabler\js\tabler.min.js:7:[...] A=()=>!window.jQuery||document.body.hasAttribute("data-bs-no-jquery")?null:window.jQuery [...]
> rg "lib/|_Validation|Scripts" tests
No matches found
```

**Build after deleting**
```
> dotnet build MiniMes.slnx
Build succeeded.
    0 Warning(s)
    0 Error(s)
```

**Reset, first run** (before the log-level line was added: EF printed every SQL statement, about 300
lines; trimmed here):
```
> powershell -ExecutionPolicy Bypass -File .\scripts\reset-demo.ps1
Step 1 of 2: drop the database MiniMes (dotnet ef builds the project first).
Build started...
Build succeeded.
Dropping database 'MiniMes' on server '(localdb)\MSSQLLocalDB'.
info: ... ALTER DATABASE [MiniMes] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; ...
      DROP DATABASE [MiniMes];
Successfully dropped database 'MiniMes'.
Step 2 of 2: create MiniMes again and apply all migrations.
info: ... CREATE DATABASE [MiniMes]; ...
Applying migration '20261219124821_InitialCreate'.
Applying migration '20261219162947_AddReportingViews'.
Applying migration '20261219163325_AddLotEventsEquipmentIndex'.
Done.

Done. MiniMes is empty and has all migrations.
...
EXIT CODE: 0
```

The runs from here to "Fix round 1" below used the **first version** of the script (one environment
variable check, `ASPNETCORE_ENVIRONMENT` set and restored). Fix round 1 replaced it; its own runs are at the
end.

**Reset twice in a row** (first version):
```
00:59:19
> powershell -ExecutionPolicy Bypass -File .\scripts\reset-demo.ps1
Step 1 of 2: drop the database MiniMes (dotnet ef builds the project first).
Build started...
Build succeeded.
Dropping database 'MiniMes' on server '(localdb)\MSSQLLocalDB'.
Successfully dropped database 'MiniMes'.
Step 2 of 2: create MiniMes again and apply all migrations.
Done.

Done. MiniMes is empty and has all migrations.
Next, start the app from the repo root:
    dotnet run --project src/MiniMes.Web
On startup it adds the demo data (lots L0001 to L0005) and the simulated machine starts fresh
(next result Normal, no run in progress). Then open http://localhost:5080
EXIT CODE: 0
01:00:27
> powershell -ExecutionPolicy Bypass -File .\scripts\reset-demo.ps1
(the same lines)
EXIT CODE: 0
01:01:08
```

**From another folder, run directly in the terminal** (it must restore the caller's variables):
```
> cd C:\; $env:ASPNETCORE_ENVIRONMENT = 'Production'; & C:\Users\user\Desktop\project\minimes\scripts\reset-demo.ps1
(the same lines)
EXIT CODE: 0
ASPNETCORE_ENVIRONMENT after: Production
Logging__LogLevel__Default after: []
Current folder: C:\
```

**Failure paths**
```
> (a copy of the script in an empty folder, so there is no project next to it)
Step 1 of 2: drop the database MiniMes (dotnet ef builds the project first).
Unable to retrieve project metadata. Ensure it's an SDK-style project.

RESET FAILED: dotnet ef database drop failed (exit code 1). Read the lines above. Is dotnet-ef 10.0.x installed (dotnet ef --version)? Is LocalDB running (sqllocaldb info MSSQLLocalDB)?
EXIT CODE: 1

> $env:ConnectionStrings__Mes = 'Server=x;Database=Other'; powershell -ExecutionPolicy Bypass -File .\scripts\reset-demo.ps1
RESET FAILED: The environment variable ConnectionStrings__Mes is set, so dotnet ef would use another database. This script only resets MiniMes. Remove it with: Remove-Item Env:ConnectionStrings__Mes
EXIT CODE: 1
```

**Start the app as the README says, then the SQL check**
```
> dotnet run --project src/MiniMes.Web
Using launch settings from src\MiniMes.Web\Properties\launchSettings.json...
Building...
...
      Now listening on: http://localhost:5080
      Hosting environment: Development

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
Five lots, no L0006.

**Reset while the app runs** (must refuse and change nothing):
```
> powershell -ExecutionPolicy Bypass -File .\scripts\reset-demo.ps1
RESET FAILED: Something is listening on port 5080: MiniMes.Web (process 28508). Stop the app first (Ctrl+C in the window where it runs), then run this script again. Nothing was changed.
EXIT CODE: 1
> powershell -ExecutionPolicy Bypass -File .\scripts\sql.ps1 "SELECT COUNT(*) AS Lots FROM Lots"
5
```

**Full demo flow 1-7 from that clean reset** (headless Edge for the pages, raw JSON-RPC over HTTP for
`/mcp`, every result also compared with SQL; the script is in the scratchpad, outside the repo; the
first attempt stopped at once on a bug in my script, which waited for `/` instead of the redirect to
`/Lots`, before anything was posted):
```
PASS clean reset: L0001-L0005 as seeded, 12 seeded SPT-02 messages, no request, nothing blocked, 6 recipe versions
PASS layout assets all local and 200 (/lib/tabler/css/tabler.min.vnbwtw6wr2.css, /css/site.61j97ekplz.css, /lib/tabler/js/tabler.min.g7u9ctf7hv.js, /js/site.ixjci0arih.js); removed jQuery files give 404
PASS demo step 1: L0006 created, tracked in at 10 on SPT-01, 201 is a Pass, waiting at step 20
PASS demo step 2: step 30 rejected, L0006 unchanged
PASS demo step 3: SPT-02 next result set to Out of spec
PASS demo step 4: S2F41 (ALN-1000 v2), S2F42, S6F11 1030, S6F12 (S6F12 stored 5.2 s after the track-in page); L0006 Fail hold, L0003 and L0004 contained, SPT-02 blocked
PASS demo step 5: rework; history Created, Track in, Track out (Web), Track in, Track out by SPT-02 (Equipment), Hold by system, Rework by eng.tan
PASS demo step 6: v3 (988/994/1000/1006/1012) active; v2 unchanged (2 1 985.0000 992.0000 1000.0000 1008.0000 1015.0000 eng.tan -> inactive); L0001's history still shows ALN-1000 v2
PASS MCP initialize: server MiniMes.Web, protocol 2025-11-25; initialized -> HTTP 202; tools/list: get_equipment_status, get_lot_history, get_lots_on_hold, get_spc_summary, get_step_spec, get_tool_excursions, get_yield_by_tool, hold_lot, request_disposition
PASS "Is SPT-02 the problem?": held L0003/L0004 (Containment); SPC v2 4 runs Cpk 0.0998; yield SPT-02 75 % vs SPT-03 100 %; excursion L0006 1030 Fail caused 3 holds, L0001 to review; SPT-02 Blocked
PASS "Release L0003": no release tool (JSON-RPC -32602: Unknown tool: 'release_lot'); request_disposition created pending request #1; L0003 still OnHold
PASS demo step 7: the engineer approved the request on Holds; L0003 Waiting at 30; history shows AI request (Mcp) and "Approved AI request #1"
PASS no request left localhost (pages seen: / /Lots /Equipment /Tools /Holds /History/L0006 /MasterData /History/L0001 /History/L0003; 115 antivirus requests ignored), no script errors
```
The only requests that did not go to localhost were the antivirus's own (to its vendor's domain), which it
injects into every page; they are not from the app. The Node `fetch` calls for MCP went to
`http://localhost:5080/mcp` only.

**Screenshots** (`docs/screenshots/`), each looked at. The run was at 01:05, before 09:00, so the seed
date is the day before (Q8): seeded rows show "20 Dec", new ones "21 Dec".
- `task-08-lots-fresh.png`: Lots after the reset: KPIs WIP 3, on hold 0, completed 2, tools needing a
  check 0; WIP chart one lot each at 10, 30 (waiting) and 40 (in process); results by machine all Pass;
  "Track-outs per hour: No track-outs yet today" (the seed is yesterday's); lots L0005 to L0001 with the
  right buttons; route table.
- `task-08-step1-track-out-201.png`: green banner "Pass. L0006 moved to step 20 (Piezo AlN deposition).";
  L0006 Waiting at 20; WIP 4; SPT-01 now P 5; one track-out in the 01:00 bar.
- `task-08-step2-skip-rejected.png`: red banner "Rejected: L0006 is at step 20. Skipping to step 30 is not
  allowed."; the track-in panel still open for L0006; the lot is unchanged.
- `task-08-step3-out-of-spec.png`: Equipment as engineer: green banner; SPT-02 card (Simulated, Idle) with
  "Out of spec" selected and the "Send alarm (S5F1)" button; TRM-01 "Processing L0004"; the 12 seeded
  messages (S2F41, S2F42, S6F11, S6F12 for L0001, L0004, L0003).
- `task-08-step4-waiting-for-s6f11.png`: Lots as operator: L0006 In process on SPT-02; the track-out panel
  shows SPT-02 · ALN-1000 v2, spec 985–1015 nm, control 992–1008 nm and "Waiting for SPT-02 to report
  (S6F11)…" with no input.
- `task-08-step4-message-log.png`: Equipment: SPT-02 Blocked with "L0006: AlN thickness 1030 nm is outside
  spec 985–1015 nm on SPT-02.", next result back to Normal; the log's top four rows for L0006: S2F41 Start
  `{"lot":"L0006","recipe":"ALN-1000","version":2}` 01:05:30, S2F42 Accepted 01:05:31, S6F11
  ProcessComplete `"measurement":1030` 01:05:36, S6F12 Acknowledged 01:05:36. Badges Holds 3, Tools 1.
- `task-08-step4-lots-after-fail.png`: WIP 1, on hold 3, tools needing a check 1; WIP chart red bars at
  20, 30 and 40; SPT-02 "P 3 · F 1"; L0006, L0004, L0003 On hold with "Decide hold".
- `task-08-step4-tools-blocked.png`: red banner "SPT-02 is blocked after an out-of-spec result", the
  L0006 reason, completed lot to review L0001; SPT-02 yield 75 % "Check required"; control chart with
  L0001, L0004, L0003 inside control limits and L0006 above USL 1015; runs 4, mean 1011.25, std dev
  12.5266, Cpk 0.10.
- `task-08-step5-history-rework.png`: L0006 history, 7 events: Created, Track in/out at 10 (201 nm,
  Pass, Web), Track in at 20 (ALN-1000 v2), Track out 1030 nm Fail by SPT-02 with the green `Equipment`
  chip, Hold by system ("Auto hold: AlN thickness 1030 nm is outside spec..."), Rework by eng.tan "Re-deposit
  AlN after target change". Status Waiting at 20.
- `task-08-step6-v3-active.png`: Master data: green banner; route table shows ALN-1000 v3; step 20
  versions: v3 988/994/1000/1006/1012 Active (eng.tan · 21 Dec 01:05), v2 985/992/1000/1008/1015 and v1
  with "Activate" buttons; qualification grid unchanged.
- `task-08-step6-l0001-still-v2.png`: L0001 history (12 events, Completed): the step 20 track-out still
  reads ALN-1000 v2, 1004 nm, spec 985–1015, by SPT-02 / Equipment.
- `task-08-step7-holds-ai-request.png`: Holds as engineer: L0003 and L0004 "Tool containment" (L0006 is
  no longer held after the rework), and under "Requests from the AI assistant (MCP)" request #1 "Release
  L0003" with the purple `Mcp` chip, the AI's reason, Approve / Reject.
- `task-08-step7-l0003-approved.png`: L0003 history: seeded runs, Hold by system (containment), "AI
  request" by ai-assistant with the `Mcp` chip ("Asked to release; waiting for an engineer"), Release by
  eng.tan "Approved AI request #1". Status Waiting at 30.

**Build, tests and model check before fix round 1** (app stopped; before the tester's two new files):
```
> dotnet build MiniMes.slnx
Build succeeded.
    0 Warning(s)
    0 Error(s)
> dotnet test MiniMes.slnx --no-build
Test run for ...\tests\MiniMes.Tests\bin\Debug\net10.0\MiniMes.Tests.dll (.NETCoreApp,Version=v10.0)
A total of 1 test files matched the specified pattern.

Passed!  - Failed:     0, Passed:   917, Skipped:     0, Total:   917, Duration: 5 m 33 s - MiniMes.Tests.dll (net10.0)
> dotnet ef migrations has-pending-model-changes --no-build --project src/MiniMes.Web
No changes have been made to the model since the last migration.
```
917 tests, the same number as after Task 07: no test was added, changed or removed.

**Commands the README documents, checked on this machine:**
```
> dotnet --list-sdks
6.0.302 [C:\Program Files\dotnet\sdk]
10.0.405 [C:\Program Files\dotnet\sdk]
> dotnet ef --version
Entity Framework Core .NET Command-line Tools
10.0.16
> sqllocaldb info MSSQLLocalDB
Name:               MSSQLLocalDB
Version:            15.0.4153.1
> claude mcp add --help
  ...
  -s, --scope <scope>          Configuration scope (local, user, or project)
                               (default: "local")
  -t, --transport <transport>  Transport type (stdio, sse, http). Defaults to
                               stdio.
```
`dotnet run --project src/MiniMes.Web`, the reset command, `scripts\sql.ps1`, `dotnet build MiniMes.slnx`
and `dotnet test MiniMes.slnx` are shown above. Not run: `dotnet tool install` (dotnet-ef is already
installed; installing is the owner's call) and `claude mcp add` itself (see below).

**For the owner (not done by me):**
- Run `claude mcp add --transport http minimes http://localhost:5080/mcp` (I only ran `--help`: adding a
  server changes your Claude Code settings) and ask the two demo questions in Claude Code.
- The demo flow with Wi-Fi off. I did not switch the network off; the evidence is that every request
  from the pages and the MCP calls went to localhost.
- Read the README once as a newcomer would, and write `docs/demo-script.md`.

### Fix round 1 (after the tester's 939 tests and the review)

**What was wrong.** The first version promised "it only ever drops MiniMes" but only refused
`ConnectionStrings__Mes`. The tester ran it with `SQLCONNSTR_Mes` pointing at `MiniMes_QueryPlan`: it
printed "Dropping database 'MiniMes_QueryPlan'" and "Done. MiniMes is empty" and exited 0 (Q19 broken;
three failing tester cases). The reviewer added: `DOTNET_ENVIRONMENT` overrides `ASPNETCORE_ENVIRONMENT`,
and the port check failed open (`-ErrorAction SilentlyContinue` hid a failing cmdlet).

**What changed** (design in sections 1 and 2): a variable check without dotnet, then
`dotnet ef dbcontext info` as the real check; `--environment Development` and the log level as app
arguments, so no environment variable is set or restored; the running-app check fails closed and also
looks for a `MiniMes.Web` process; `dotnet` is checked with `Get-Command`; "Done." names the database;
README and this file updated (reset refusals, tests sentence, `/mcp` GET gives 404, dotnet-ef pinned to
10.0.16, no RAM figure, no MCP Inspector mention, demo script called a placeholder).

**Checking the docs and the tools first:**
```
> dotnet ef dbcontext info --help
  --json            Show JSON output. Use with --prefix-output to parse programmatically.
  ...
  --no-build        Don't build the project. Intended to be used when the build is up-to-date.
  --prefix-output   Prefix output with level.
```
EF Core tools docs: "You can specify the environment for ASP.NET Core projects on the command-line ...
`dotnet ef database update -- --environment Production`". ASP.NET Core "Environments": with
`WebApplication.CreateBuilder`, "`DOTNET_ENVIRONMENT`, if present, ... takes precedence over
`ASPNETCORE_ENVIRONMENT`". ASP.NET Core "Configuration", default host configuration sources for
`WebApplicationBuilder`, highest first: "1. Command-line arguments ... 2. `DOTNET_`-prefixed environment
variables ... 3. `ASPNETCORE_`-prefixed environment variables". The same page maps `SQLCONNSTR_{KEY}`,
`CUSTOMCONNSTR_{KEY}`, `MYSQLCONNSTR_{KEY}`, `SQLAZURECONNSTR_{KEY}` (and seven more prefixes) to
`ConnectionStrings:{KEY}`.

```
> $env:DOTNET_ENVIRONMENT = 'Production'
> dotnet ef dbcontext info --json --prefix-output --project ...\src\MiniMes.Web -- --environment Development --Logging:LogLevel:Default=Warning
info:    Build started...
info:    Build succeeded.
data:    {
data:      "type": "MiniMes.Web.Data.MesDbContext",
data:      "providerName": "Microsoft.EntityFrameworkCore.SqlServer",
data:      "databaseName": "MiniMes",
data:      "dataSource": "(localdb)\\MSSQLLocalDB",
data:      "options": "EngineType=SqlServer"
data:    }
> (DOTNET_ENVIRONMENT=Production, ASPNETCORE_ENVIRONMENT=Development, no argument)
data:      "databaseName": "",
data:      "dataSource": "",
> (SQLCONNSTR_Mes = ...Database=MiniMes_DoesNotExist)
data:      "databaseName": "MiniMes_DoesNotExist",
data:      "dataSource": "(localdb)\\MSSQLLocalDB",
```
So the reviewer was right (without the argument `DOTNET_ENVIRONMENT` wins and there is no connection
string), the argument fixes it, and `dbcontext info` names a database without connecting to it.

**The real script, twice in a row** (10:23:41 to 10:24:09, then again):
```
> powershell -ExecutionPolicy Bypass -File .\scripts\reset-demo.ps1
Check: which database would dotnet ef use? (dotnet ef builds the project first)
info:    Build started...
info:    Build succeeded.
dotnet ef will use MiniMes on (localdb)\MSSQLLocalDB.
Step 1 of 2: drop the database MiniMes.
Dropping database 'MiniMes' on server '(localdb)\MSSQLLocalDB'.
Successfully dropped database 'MiniMes'.
Step 2 of 2: create MiniMes again and apply all migrations.
Done.

Done. MiniMes on (localdb)\MSSQLLocalDB is empty and has all migrations.
Next, start the app from the repo root:
    dotnet run --project src/MiniMes.Web
...
EXIT CODE: 0
(second run: the same lines, EXIT CODE: 0)
```

**`SQLCONNSTR_Mes` = `MiniMes_QueryPlan`, set only in the child process:**
```
> sql.ps1 "SELECT COUNT(*) AS QueryPlanExists FROM sys.databases WHERE name = 'MiniMes_QueryPlan'" -Database master
0
> powershell -Command "$env:SQLCONNSTR_Mes = 'Server=(localdb)\MSSQLLocalDB;Database=MiniMes_QueryPlan;Trusted_Connection=True'; & .\scripts\reset-demo.ps1; exit $LASTEXITCODE"
RESET FAILED: The environment variable SQLCONNSTR_Mes is set, so dotnet ef would use the database in it, not MiniMes. Remove it with: Remove-Item 'Env:SQLCONNSTR_Mes'  Nothing was changed.
EXIT CODE: 1
SQLCONNSTR_Mes in this shell: []
> (the same query afterwards)
0
```
`MiniMes_QueryPlan` did not exist before or after, so there was nothing to drop.

**The other variable forms** (each set only in a child process; none calls dotnet):
```
ConnectionStrings:Mes -> exit 1: RESET FAILED: The environment variable ConnectionStrings:Mes is set, ...
connectionstrings__mes -> exit 1: RESET FAILED: The environment variable connectionstrings__mes is set, ...
CUSTOMCONNSTR_Mes -> exit 1: RESET FAILED: The environment variable CUSTOMCONNSTR_Mes is set, ...
SQLAZURECONNSTR_Mes -> exit 1: RESET FAILED: The environment variable SQLAZURECONNSTR_Mes is set, ...
MYSQLCONNSTR_Mes -> exit 1: RESET FAILED: The environment variable MYSQLCONNSTR_Mes is set, ...
```
(`Remove-Item 'Env:ConnectionStrings:Mes'` was checked to work for a name with a colon.)

**`DOTNET_ENVIRONMENT=Production`, set only in the child process:**
```
dotnet ef will use MiniMes on (localdb)\MSSQLLocalDB.
...
Done. MiniMes on (localdb)\MSSQLLocalDB is empty and has all migrations.
DOTNET_ENVIRONMENT in the child afterwards: Production
EXIT CODE: 0
DOTNET_ENVIRONMENT in this shell: []
```

**The second guard alone** (`appsettings.Development.json` changed to `Database=MiniMes_Other` for this
one run, then its original bytes written back; `git diff` on it is empty):
```
Check: which database would dotnet ef use? (dotnet ef builds the project first)
info:    Build started...
info:    Build succeeded.

RESET FAILED: dotnet ef would use the database 'MiniMes_Other' on '(localdb)\MSSQLLocalDB', not MiniMes on (localdb)\MSSQLLocalDB. This script only resets MiniMes. Nothing was changed.
EXIT CODE: 1
> sql.ps1 "SELECT name FROM sys.databases WHERE name LIKE 'MiniMes%'" -Database master
MiniMes
MiniMes_Tests
```

**While the app runs on 5080** (`dotnet run`), **on another port**, and **with the check broken:**
```
RESET FAILED: Something is listening on port 5080: MiniMes.Web (process 28460). Stop the app first (Ctrl+C in the window where it runs), then run this script again. Nothing was changed.
EXIT CODE: 1
> GET http://localhost:5080/mcp
HTTP 404 Not Found
> (MiniMes.Web.exe --environment Development --urls http://localhost:5090)
RESET FAILED: MiniMes.Web is running (process 34040), maybe on another port. Stop it first, then run this script again. Nothing was changed.
EXIT CODE: 1
> powershell -Command "function Get-NetTCPConnection { throw 'simulated: the NetTCPIP module could not be loaded.' }; & .\scripts\reset-demo.ps1"
RESET FAILED: Could not check whether the app is running: simulated: the NetTCPIP module could not be loaded. Nothing was changed.
EXIT CODE: 1
> sql.ps1 "SELECT COUNT(*) AS Lots FROM Lots"
5
> (PATH without dotnet)
RESET FAILED: The dotnet command was not found. Install the .NET 10 SDK (see the README). Nothing was changed.
EXIT CODE: 1
```

**Build, full test run, model check**
```
> dotnet build MiniMes.slnx
Build succeeded.
    0 Warning(s)
    0 Error(s)
> dotnet test MiniMes.slnx --no-build --logger "console;verbosity=normal"
  Passed MiniMes.Tests.ResetDemoScriptTests.Q19_ResetScript_WhenAnEnvironmentVariableOverridesTheMesConnection_RefusesWithExit1_AndCallsNoDotnet(variable: "ConnectionStrings:Mes") [1 s]
  Passed ...(variable: "SQLCONNSTR_Mes") [1 s]
  Passed ...(variable: "CUSTOMCONNSTR_Mes") [1 s]
  Passed ...(variable: "ConnectionStrings__Mes") [2 s]
  Passed MiniMes.Tests.ResetDemoScriptTests.Q19_ResetScript_WhileSomethingListensOn5080_RefusesWithExit1_AndCallsNoDotnet [1 s]
  Passed MiniMes.Tests.LocalAssetTests.Task08_EveryFileAPageReferences_IsServedLocally_AndNothingComesFromTheInternet(page: "/Lots", minimumFiles: 4) [176 ms]
  Passed MiniMes.Tests.LocalAssetTests.Task08_DeletedTemplateFiles_AreNotServed(url: "/lib/jquery/dist/jquery.min.js") [52 ms]
  ... (all 12 LocalAssetTests cases passed)
  Failed ...Task08_ResetScript_Success_DropsThenUpdatesWebProjectInDevelopment_FromAnyFolder_AndRestoresCallerSettings(fromRepoRoot: False)
    Expected: 0  Actual: 1   (line 102)
  Failed ...(fromRepoRoot: True)
    Expected: 0  Actual: 1   (line 102)
  Failed ...Task08_ResetScript_Success_WhenCallerHadNoSettings_LeavesNoneBehind
    Expected: 0  Actual: 1   (line 123)
  Failed ...Task08_ResetScript_WhenDropFails_ExitsWith1_DoesNotUpdate_AndRestoresCallerSettings
    Assert.StartsWith() Failure  String: "ARGS=ef dbcontext info --json --prefix-ou"...  Expected start: "ARGS=ef database drop"   (line 141)
  Failed ...Task08_ResetScript_WhenUpdateFails_ExitsWith1WithAMessage
    Expected: 2  Actual: 1   (line 154)
Total tests: 939
     Passed: 934
     Failed: 5
> dotnet ef migrations has-pending-model-changes --no-build --project src/MiniMes.Web
No changes have been made to the model since the last migration.
```

Those 5 cases expected the first design (the old fake `dotnet` gave no answer to `dbcontext info`, and
the new script refuses then, on purpose). The tester rewrote `ResetDemoScriptTests.cs` for the new design
(see section 2); its 33 cases pass in round 2 below.

### Fix round 2 (last round: small changes after both agents said ready)

**What changed**
1. `reset-demo.ps1`: when `dotnet ef dbcontext info` fails (e.g. "Build failed."), its captured output
   was not shown before the exit, so "Read the lines above" pointed at nothing. The script now keeps the
   exit code in `$infoExitCode`, prints the captured non-`data:` lines first, then checks the code. Still
   exit 1.
2. `reset-demo.ps1`: `--no-color` on the `dbcontext info` call (listed in `dotnet ef dbcontext info
   --help`: "--no-color  Don't colorize output."), so the `data:` lines never carry colour codes.
3. README "Tests": "a running app locks its DLLs, so the build can fail if the code changed since the app
   was built" (as the script says).
4. This file: "Decisions on how to do it (execution plan Q29)"; the tester's rewritten file described in
   section 2.

**Script tests alone**
```
> dotnet build MiniMes.slnx
    0 Warning(s)
    0 Error(s)
> dotnet test MiniMes.slnx --no-build --filter "FullyQualifiedName~ResetDemoScriptTests"
Passed!  - Failed:     0, Passed:    33, Skipped:     0, Total:    33, Duration: 44 s - MiniMes.Tests.dll (net10.0)
```
The fake checks arguments with `Contains`/`StartsWith`, so `--no-color` changes nothing for it.

**The real script from the repo root**
```
> powershell -ExecutionPolicy Bypass -File .\scripts\reset-demo.ps1
Check: which database would dotnet ef use? (dotnet ef builds the project first)
info:    Build started...
info:    Build succeeded.
dotnet ef will use MiniMes on (localdb)\MSSQLLocalDB.
Step 1 of 2: drop the database MiniMes.
Dropping database 'MiniMes' on server '(localdb)\MSSQLLocalDB'.
Successfully dropped database 'MiniMes'.
Step 2 of 2: create MiniMes again and apply all migrations.
Done.

Done. MiniMes on (localdb)\MSSQLLocalDB is empty and has all migrations.
...
EXIT CODE: 0
```

**A deliberate build failure** (a temporary, untracked `src/MiniMes.Web/BuildBreaker.cs` containing
`this is not C#`, deleted in a `finally` block; afterwards it is gone and `git status` under `src` shows
only this task's deletions):
```
Check: which database would dotnet ef use? (dotnet ef builds the project first)
info:    Build started...
error:   Build failed. Use dotnet build to see the errors.

RESET FAILED: dotnet ef dbcontext info failed (exit code 1). Read the lines above. Is dotnet-ef 10.0.x installed (dotnet ef --version)? Nothing was changed.
EXIT CODE: 1
breaker file still there: False
> sql.ps1 "SELECT COUNT(*) AS Migrations FROM __EFMigrationsHistory"
3
```
The reason ("error: Build failed.") is now on screen, and MiniMes was not touched.

**Final build, full test run, model check**
```
> dotnet build MiniMes.slnx
Build succeeded.
    0 Warning(s)
    0 Error(s)
> dotnet test MiniMes.slnx --no-build
Passed!  - Failed:     0, Passed:   962, Skipped:     0, Total:   962, Duration: 3 m 46 s - MiniMes.Tests.dll (net10.0)
> dotnet ef migrations has-pending-model-changes --no-build --project src/MiniMes.Web
No changes have been made to the model since the last migration.
```
962 = 917 after Task 07 + 12 `LocalAssetTests` + 33 `ResetDemoScriptTests`. No other test was added,
changed or removed.

**Afterwards:** `MiniMes` reset by the script (the same lines as above, exit 0), then seeded by one app
start (`dotnet run --project src/MiniMes.Web`, stopped again):
```
LotNumber Status
--------- ------
L0001 Completed
L0002 Completed
L0003 Waiting
L0004 InProcess
L0005 Waiting

(5 rows affected)
App stopped (process tree 36236); port 5080 is free
```
`dotnet build-server shutdown` was run. No app, test host, Edge or Node process of mine is left running.
