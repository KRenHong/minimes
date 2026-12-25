# Task 09 — Sentry + OpenTelemetry → Grafana Cloud (optional)

## 1. What was built

Two optional connections to outside services, both off unless their secret value is set.
**Sentry** gets real code errors (unhandled exceptions and `LogError` lines) with their stack trace
(file and line) and the tags `lot`, `step`, `tool`, `source`, `mcp_tool` where known. Rule rejections,
holds and equipment alarms are business events and never reach Sentry. **OpenTelemetry** sends three
things to Grafana Cloud over OTLP: **metrics** every 5 seconds (the six `mes_*` metrics of PLAN.md
section 11 plus ASP.NET Core's request metrics), **traces** (one span per track-out, per equipment
message and per MCP tool call, plus one per page request), and, at the owner's request of 2026-12-24,
**logs** (the app's `ILogger` lines; Grafana stores them in Loki). A few structured log lines were
added: track-out (R3), Fail hold and containment (R5), manual hold (R10), alarm (R14), equipment message
received and stored, MCP tool call. `/debug/boom` throws a test exception, in Development only. The tests force both
connections off, so they never send anything, even when the owner's real values are set on the PC.

The Grafana dashboard JSON (`observability/dashboards/factory.json`) is **not** in this task: it can only
be exported from the owner's real Grafana once data arrives (owner check, section 5).

**Decisions on how to do it**
- **Off means not registered.** `Program.cs` reads `Sentry:Dsn` and `OTEL_EXPORTER_OTLP_ENDPOINT`. If a
  value is empty, `UseSentry` or `AddOpenTelemetry` is simply not called. Nothing then runs in the
  background, and a test can prove "off" by checking that the services are missing.
- **The recording code is plain .NET.** `ActivitySource` (spans) and `Meter` (metrics) are part of
  `System.Diagnostics`. The code records into them always; when nobody listens, `StartActivity` returns
  `null` and `Add` does nothing. So the business code has no "if Grafana is on" checks.
- **One exporter for all three signals:** `UseOtlpExporter()`. It reads the three `OTEL_EXPORTER_OTLP_*`
  keys from `IConfiguration` (stated in the package's README, and proven below: environment variables
  worked), and appends `/v1/logs`, `/v1/metrics`, `/v1/traces` to the endpoint. Setting the endpoint in
  code with `AddOtlpExporter(o => o.Endpoint = ...)` would *not* append those paths, a known trap.
- **Gauges read numbers a background service keeps.** An observable gauge's callback must return at once
  and cannot `await`. `LotCountSampler` reads the counts asynchronously every 5 s and keeps the last
  numbers; the callbacks hand them out. It is registered only when the OTLP endpoint is set.
- **MCP tool calls are measured in one place**, an MCP SDK call-tool filter (`McpToolTelemetry`), not in
  each of the nine tools.
- **Sentry tags through the Sentry scope.** In a web request, Sentry's middleware gives each request its
  own scope, so a tag set during the request lands on any error of that request. The equipment handler has
  no request, so it pushes one scope per message (`SentrySdk.PushScope()`), or tags would leak to later
  errors.
- **Business events stay out of Sentry in two ways:** log lines become Sentry events only from `Error`
  (`MinimumEventLevel`), and the app logs holds, alarms and rejections at Information or Warning; and
  `BeforeSend` drops any event whose exception (or inner exception) is a `DomainException` or an
  `McpException` (the MCP form of a rule's "no").
- **`LotService` got an optional logger** (`ILogger<LotService>? logger = null`). DI always passes one.
  About 70 test lines build `new LotService(db, gateway)` by hand; with the default they still compile and
  get `NullLogger`. No test was changed for this.
  *If asked "why is a production signature shaped by tests?"*: logging is not part of what `LotService`
  does; it only watches. A service must work the same with or without a logger, so "no logger" is a valid
  value, and `NullLogger` (the framework's do-nothing logger) is the standard way to say it. The other
  choice was to edit 70 test lines for a parameter none of those tests checks. In production DI always
  passes the real logger, so the default is never used there.
- **A malformed AI call is refused before the SDK can throw** (`McpArgumentCheck`, a second call-tool
  filter). See "After the live check" at the end.
- **No Sentry performance tracing, no Sentry metrics** (`TracesSampleRate = 0`,
  `DisableSystemDiagnosticsMetricsIntegration()`): the free quota is for errors, traces go to Grafana.
- **`OpenTelemetry.Instrumentation.Http` was not added.** The app makes no outgoing HTTP calls of its own,
  so it would only trace the exporters themselves.

## 2. File by file

**`src/MiniMes.Web/MiniMes.Web.csproj`**
- Adds `Sentry.AspNetCore` 7.1.0 and `OpenTelemetry.Extensions.Hosting`,
  `OpenTelemetry.Exporter.OpenTelemetryProtocol`, `OpenTelemetry.Instrumentation.AspNetCore` 1.22.0 (latest
  stable for net10.0 on 2026-12-24). EF Core stays 10.0.16.
- `UserSecretsId`: the name of the folder `%APPDATA%\Microsoft\UserSecrets\<id>\secrets.json` where
  `dotnet user-secrets set` writes. That folder is outside the repo.
- `DebugType` `portable` (the default, written down): the `.pdb` next to the DLL gives Sentry file and line.

**`src/MiniMes.Web/Program.cs`**
- Sentry block: only when `Sentry:Dsn` is set. `SendDefaultPii = false`, events from `Error`, breadcrumbs
  from Information, `SetBeforeSend(SentryFilter.DropBusinessEvents)`,
  `AddLogEntryFilter(SentryFilter.DropDatabaseCommandErrors)`, no tracing, no metrics.
- The two optional blocks (Sentry, OpenTelemetry) sit just before `builder.Build()`, so the core
  registrations read first.
- OpenTelemetry block: only when `OTEL_EXPORTER_OTLP_ENDPOINT` is set. Resource `service.name = minimes`;
  metrics (meter `MiniMes` + ASP.NET Core), traces (source `MiniMes` + ASP.NET Core, static files
  skipped), `UseOtlpExporter()`, metric interval 5000 ms through `MetricReaderOptions`.
- Logs: `builder.Logging.AddOpenTelemetry` with `IncludeFormattedMessage` and `IncludeScopes`, and four
  `AddFilter<OpenTelemetryLoggerProvider>` rules that apply only to the Grafana logger (default Warning,
  `MiniMes` Information, `Microsoft` and `System` Warning). The console keeps its own levels.
- MCP: `.WithRequestFilters(filters => filters.AddCallToolFilter(McpToolTelemetry.Wrap))`.
- `/debug/boom` mapped only when `app.Environment.IsDevelopment()`.

**`src/MiniMes.Web/Observability/MesTelemetry.cs`** (new)
- The `ActivitySource` and `Meter`, both named `MiniMes`, and the four instruments that are written to
  directly: `mes_trackouts_total`, `mes_measurement`, `mes_equipment_messages_total`,
  `mes_mcp_tool_calls_total`.
- The histogram is `double`: OpenTelemetry exports only `long` and `double` histograms. The decimal is
  converted at this edge only; the MES keeps `decimal`.
- `Tag(span, name, value)` writes one fact to the span and to the Sentry scope.

**`src/MiniMes.Web/Observability/SentryFilter.cs`** (new)
- `DropBusinessEvents` returns `null` (drop) for a `DomainException` or `McpException` anywhere in the
  exception chain, else the event unchanged.
- `DropDatabaseCommandErrors` (fix round 1) is a Sentry log-entry filter: it drops Error lines of EF Core's
  `Microsoft.EntityFrameworkCore.Database.Command` category for Sentry only. EF logs a duplicate-key SQL
  command there before the service turns it into a rule's "no". The Information lines stay as breadcrumbs.

**`src/MiniMes.Web/Observability/LotCountSampler.cs`** (new)
- A `BackgroundService` with a `PeriodicTimer` of 5 s: reads WIP by step and the on-hold count through
  `ReportingService`, keeps them in `volatile` fields; the gauges `mes_lots_wip` (label `step`) and
  `mes_lots_on_hold` read those fields. WIP is Waiting + InProcess, as on the Dashboard.
- A failed read logs a warning and keeps the old numbers; it never stops the app.

**`src/MiniMes.Web/Observability/McpToolTelemetry.cs`** (new)
- Wraps the SDK's call-tool handler: starts the span `mcp tool call`, tags `mcp_tool`, `source=Mcp`, `lot`
  (from the `lotNumber` argument, only if it is short like a lot number), counts the call with
  `tool` and `outcome` (`ok` or `error`), and logs one structured line. The reason text is not logged.

**`src/MiniMes.Web/Mcp/McpArgumentCheck.cs`** (new, after the live check)
- A second call-tool filter, inside `McpToolTelemetry`: compares the arguments with the tool's own JSON
  schema (the `required` list, and `string` or `integer`) before the SDK reads them.
- A missing or wrong-typed argument gets a tool error that names it, for example "The argument machineCode
  is missing. The machine code, e.g. SPT-02." `null` and "" for a text still go to `McpInput`.

**`src/MiniMes.Web/Observability/DebugBoom.cs`** (new)
- Throws an `InvalidOperationException` from its own file, so the stack trace in Sentry points here.

**`src/MiniMes.Web/Services/LotService.cs`**
- Optional `ILogger<LotService>`. A `track-out` span in `TrackOutAsync` and `ReportProcessCompleteAsync`,
  tagged with lot, step, tool, source before the work (`TagTrackOut`), so a crash during the track-out
  carries the tags in Sentry.
- `RecordTrackOut` runs only after the save worked: counter, histogram, an R3 log line, and for a Fail an
  R5 log line with the contained lots. Labels are step, tool, result, source; the lot is only on the span
  and in the log.
- Log lines for the manual hold (R10, without the free-text reason) and the alarm (R14).

**`src/MiniMes.Web/Services/TrackOutOutcome.cs`**
- New `StepSequence`: the step the lot left. After a Pass the lot's `CurrentStep` is already the next one.

**`src/MiniMes.Web/Equipment/EquipmentMessageHandler.cs`**
- Per message: `SentrySdk.PushScope()`, an `equipment message` span with tool, source, lot and
  `stream_function`, the `mes_equipment_messages_total` count, and a "received and stored" log line (fix round 1:
  it was "handled", which read wrong after a refused report, which is also stored).

**`tests/MiniMes.Tests/TestApp.cs`**
- `UseSetting("Sentry:Dsn", "")` and `UseSetting("OTEL_EXPORTER_OTLP_ENDPOINT", "")`. These win over
  environment variables (proven by a test, and by removing them for one run: the test then failed).

**`tests/MiniMes.Tests/ObservabilityTests.cs`** (new) and **`SentryFilterTests.cs`** (new)
- App starts and works with no DSN and no endpoint, and registers neither part.
- With a DSN and an endpoint in the process's environment, the test host still turns both off.
- `/debug/boom` is 404 outside Development.
- A track-out records `mes_trackouts_total` with exactly `result, source, step, tool`, no metric has a
  `lot` label or a lot number as a value, and the `track-out` span has `lot=L0005`.
- The Sentry filter drops a `DomainException` (also as a conflict, also wrapped) and an `McpException`, and
  keeps a code error and an event without exception.

**`README.md`**: a short "Observability (optional)" section. **`PLAN.md`**: section 11 and Task 09 now
include the logs, marked as the owner's request of 2026-12-24.

## 3. Laravel comparison

| .NET (this task) | Laravel |
|---|---|
| `Sentry.AspNetCore`, `builder.WebHost.UseSentry(...)` | `sentry/sentry-laravel`, `SENTRY_LARAVEL_DSN` in `.env`, `config/sentry.php` |
| `SetBeforeSend` returning `null` | `before_send` in `config/sentry.php` returning `null`, or `$dontReport` / `dontReport()` in the exception handler |
| `MinimumEventLevel = Error` for `ILogger` | the `sentry` log channel with `'level' => 'error'` |
| `ILogger<T>` + providers (console, OpenTelemetry, Sentry) | `Log::` facade + channels in `config/logging.php` (Monolog handlers); a "stack" channel ≈ several providers at once |
| `AddFilter<OpenTelemetryLoggerProvider>("Microsoft", Warning)` | a per-channel `level` in `config/logging.php` |
| structured `{LotNumber}` placeholders | `Log::info('...', ['lot' => $lotNumber])` context array |
| `dotnet user-secrets set` (a JSON file in your user profile) | `.env` that is in `.gitignore`; both keep secrets out of git |
| environment variables override `appsettings.json` | real environment variables override `.env` |
| `ActivitySource` / `Meter` + OpenTelemetry exporter | no built-in; closest are the OpenTelemetry PHP SDK, or Laravel Pulse/Telescope for local insight |
| `BackgroundService` + `PeriodicTimer` | a scheduled command (`$schedule->command(...)->everyFiveSeconds()`) or a queue worker loop |
| MCP call-tool filter | a route middleware that wraps one group of routes |

## 4. Interview questions

**Q: Why is the lot number a span attribute but never a metric label?**
A: Each distinct set of label values is its own time series in the metrics store, kept and billed for a
long time. Lot numbers never stop growing, so the series count would explode (cardinality). A span is
one event, so a unique value there costs nothing extra; to find a lot you search traces or logs.

**Q: How do you keep business rejections out of Sentry but still see them?**
A: They are not errors. The app catches `DomainException` and shows the message; it logs holds and
rejections at Information or Warning. Sentry only turns `Error` and above into events, and `BeforeSend`
drops any event whose exception is a `DomainException` or `McpException`. Two libraries log a rejection at
Error on their own, before the app can call it a rule: the MCP SDK (a refused tool call, with the
`McpException`, caught by `BeforeSend`) and EF Core (a duplicate-key race, R1 or R10, logged with the
raw `SqlException` before the service turns it into a `DomainException`). EF's `SaveChangesFailed` line
is dropped by Sentry's own EF Core filter. As a safety net, a log-entry filter also drops Error lines of
`Microsoft.EntityFrameworkCore.Database.Command` (EF's CommandError) for Sentry only.
A real database error is still reported, as the unhandled exception or as the app's own `LogError`. The
events are still in the lot history, and the log lines go to Grafana/Loki, where they belong.

**Q: What happens when Grafana or Sentry is unreachable?**
A: Both SDKs send in the background: OpenTelemetry batches spans and logs and exports metrics on its own
thread; Sentry queues events in a background worker. A failed send is dropped (OpenTelemetry reports it
only through its own diagnostics, not as an exception). So a request never waits for the network. The
closed-port run in section 5 shows normal page times and no exceptions in the log.

## 5. Check output

**Build and tests** (from the repo root, app stopped)

```text
> dotnet build MiniMes.slnx
Build succeeded.
    0 Warning(s)
    0 Error(s)

> dotnet test MiniMes.slnx --no-build
Passed!  - Failed:     0, Passed:  1080, Skipped:     0, Total:  1080, Duration: 2 m 38 s - MiniMes.Tests.dll (net10.0)

> dotnet ef migrations has-pending-model-changes --project src/MiniMes.Web --no-build
No changes have been made to the model since the last migration.
```

1080 = the 1070 tests from before plus 10 new ones. To check that the "environment" test really catches a
leak, I removed the two `UseSetting` lines from `TestApp` for one run. The test then failed with
`Assert.Null() Failure ... Actual: HubAdapter { IsEnabled = True ... }` (Sentry was on). Then I put the
lines back.

**Fake receiver run.** A small PowerShell `HttpListener` on `127.0.0.1:4999` (a scratch script, not in the
repo) answered 200 and recorded every request. The app ran from `bin` in Development against a throwaway
database `MiniMes_Task09Check`, with only environment variables set:
`Sentry__Dsn=http://public@127.0.0.1:4999/1`, `OTEL_EXPORTER_OTLP_ENDPOINT=http://127.0.0.1:4999`,
`OTEL_EXPORTER_OTLP_HEADERS=Authorization=Basic dGVzdDp0ZXN0` (a fake value), `OTEL_EXPORTER_OTLP_PROTOCOL=http/protobuf`.
A script then did an R2 rejection, a track-in and track-out, two MCP calls, `/debug/boom`, and an SPT-02
run:

```text
POST /Lots?handler=TrackIn -> 200 in 146 ms
  banner: Rejected: L0005 is at step 10. Skipping to step 30 is not allowed.
POST /Lots?handler=TrackIn -> 200 in 42 ms
  banner: L0005 tracked in at step 10 on SPT-01. Enter the measurement when the run finishes.
POST /Lots?handler=TrackOut -> 200 in 81 ms
  banner: Pass. L0005 moved to step 20 (Piezo AlN deposition).
POST /mcp -> 200 in 411 ms                      (get_lot_history L0005)
POST /mcp -> 200 in 117 ms "isError":true An error occurred invoking 'hold_lot': L0001 is completed, so it cannot be put on hold.
GET  /debug/boom -> 500
L0005 tracked in at step 20 on SPT-02. The MES sent the start command (S2F41); ...

--- requests the receiver got, by path ---
8 x /v1/metrics
5 x /v1/traces
3 x /v1/logs
1 x /api/1/envelope/
--- Authorization header on the OTLP requests ---
auth=[Basic dGVzdDp0ZXN0]
--- words found in the /v1/logs bodies ---
contains=[tracked out,L0005,service.name,minimes,handled]
--- the one Sentry envelope ---
POST /api/1/envelope/ bytes=17076 sentryAuth=[True] exceptions=[System.InvalidOperationException]
  boomFrame=["filename":"Observability\\DebugBoom.cs","function":"IResult DebugBoom.Throw()","lineno":16]
  "tags":{...,"source":"Web"}
```

- All three OTLP paths arrived, with the header. The log bodies contain the R3 track-out line, the lot
  number, `service.name=minimes` and the equipment "handled" lines.
- Exactly **one** Sentry envelope came in: the `/debug/boom` exception, with file `Observability\DebugBoom.cs`,
  line 16 (the `throw` line), and the tag `source=Web`. The R2 rejection (a `DomainException`) produced
  none.
- **A finding:** the MCP SDK itself logs a refused tool call at **Error**, with the exception:
  `fail: ModelContextProtocol.Server.McpServer ... "hold_lot" threw an unhandled exception.
  ModelContextProtocol.McpException: L0001 is completed, so it cannot be put on hold.` Sentry's logger
  would have turned that into an event. `SentryFilter` dropped it (no second envelope), which is why the
  filter also covers `McpException`. The line still goes to Grafana/Loki as a log line.

A third, short run passed the three `OTEL_*` values only as **command-line arguments** (no environment
variables). `/v1/metrics` and `/v1/traces` still arrived, so the exporter really reads `IConfiguration`,
and user-secrets work the same way.

**Closed-port run.** Same script, a second throwaway database (`MiniMes_Task09Check2`), with both values
pointing at `127.0.0.1:4998`, where nothing listens:

```text
POST /Lots?handler=TrackIn -> 200 in 105 ms   (R2 rejection)
POST /Lots?handler=TrackIn -> 200 in 29 ms
POST /Lots?handler=TrackOut -> 200 in 54 ms
POST /mcp -> 200 in 322 ms
POST /mcp -> 200 in 86 ms "isError":true ...
GET  /debug/boom -> 500
GET  /Dashboard -> 200 in 11 ms
GET  /Lots -> 200 in 9 ms
GET  /Tools -> 200 in 144 ms
GET  /Equipment -> 200 in 60 ms
GET  /History?lotNumber=L0005 -> 200 in 31 ms
after 12 s more (exports failing): GET /Dashboard in 36 ms
after 12 s more (exports failing): GET /Lots in 15 ms
after 12 s more (exports failing): GET /Equipment in 14 ms

--- warn/fail/crit lines in the app's console log ---
fail: ModelContextProtocol.Server.McpServer[1433779783] | "hold_lot" threw an unhandled exception.
fail: Microsoft.AspNetCore.Diagnostics.DeveloperExceptionPageMiddleware[1] | An unhandled exception has occurred ...
--- lines mentioning 4998, HttpRequestException, SocketException, OpenTelemetry, Otlp ---
(none; one Sentry middleware frame inside the /debug/boom stack trace)
```

Page times match the run with a working receiver. The only error lines are the two caused on purpose. No
exception came from the failed sends. Both throwaway databases were dropped afterwards; `MiniMes` was not
touched.

**Owner-only checks (need the real accounts, not done here)**
1. Set the real values with the four `dotnet user-secrets set` commands in the README (new Sentry project
   `minimes-demo`; Grafana access-policy token with metrics, logs and traces write).
2. `dotnet run`, open `http://localhost:5080/debug/boom`: the issue appears in Sentry with the stack
   trace pointing at `Observability/DebugBoom.cs` line 16 and the tag `source=Web`. Do a rejected
   track-in: no new Sentry issue.
3. Grafana Explore → Loki: `{service_name="minimes"}` shows the R3 track-out lines with `LotNumber`.
4. Grafana Explore → metrics `mes_trackouts_total`, `mes_lots_wip`, `mes_lots_on_hold`; traces
   (Tempo) for service `minimes` show `track-out` spans with `lot`.
5. Build a small dashboard and export it to `observability/dashboards/factory.json`. It cannot be made up
   here; it must come from the real Grafana.
6. Turn Wi-Fi off and run the full demo flow: same speed, no errors.

## Fix round 1

The reviewer found one blocking point and some smaller ones. What changed:

1. **Duplicate-key races and Sentry (blocking).** R1, R10 and the master data rules turn SQL Server's
   duplicate-key error (2601) into a `DomainException`, but EF Core logs the failure at Error first.
   Added `SentryFilter.DropDatabaseCommandErrors`, registered with `options.AddLogEntryFilter(...)` in the
   Sentry block. It drops Error lines of `Microsoft.EntityFrameworkCore.Database.Command` for Sentry only.
   I checked in `Sentry.Extensions.Logging` 7.1.0 that Sentry's built-in EF filter names only
   `Update.SaveChangesFailed`, `Query.QueryIterationFailed` and `Query.InvalidIncludePathError`.
   **What the race run showed:** 48 concurrent creates, about 84 "Cannot insert duplicate key" lines
   (each exception is printed with its inner exception). The only Error lines were
   `42 x fail: Microsoft.EntityFrameworkCore.Update` (SaveChangesFailed, already dropped by Sentry), and
   **0 Sentry envelopes** arrived. EF Core 10.0.16 did not log a `Database.Command` CommandError line on this
   path, so the new filter is a safety net. Three unit tests pin what it drops and keeps.
2. **Refused track-outs record no metric.** Two new tests: R3 (the lot is not in process) and R7 (stale
   RowVersion, a conflict). Neither records `mes_trackouts_total` or `mes_measurement`.
3. **Equipment log line.** "handled" became "received and stored". After a refused report the message is
   still stored (R8), and the refusal has its own Warning line, so Loki no longer shows a contradiction.
4. **Smaller:** the `LotCountSampler` comment now says `WaitForNextTickAsync` throws
   `OperationCanceledException` on stop. `McpToolTelemetry` reads the lot number in plain steps and uses
   `CreateLogger(typeof(McpToolTelemetry))`. The two optional blocks moved to just before `builder.Build()`.
   The README shows the `Sentry__Dsn` environment-variable form. Section 1 has the "why is a production
   signature shaped by tests?" answer and the accepted MCP binding-error gap.

**Check output (fix round 1)**

```text
> dotnet build MiniMes.slnx
    0 Warning(s)
    0 Error(s)
> dotnet test MiniMes.slnx --no-build
Passed!  - Failed:     0, Passed:  1085, Skipped:     0, Total:  1085, Duration: 6 m 10 s - MiniMes.Tests.dll (net10.0)
> dotnet ef migrations has-pending-model-changes --project src/MiniMes.Web --no-build
No changes have been made to the model since the last migration.
```

Fake receiver rerun (throwaway database `MiniMes_Task09Fix1`, dropped afterwards):

```text
POST /Lots?handler=TrackIn -> 200   banner: Rejected: L0005 is at step 10. Skipping to step 30 is not allowed.
POST /Lots?handler=TrackOut -> 200  banner: Pass. L0005 moved to step 20 (Piezo AlN deposition).
POST /mcp -> 200 "isError":true An error occurred invoking 'hold_lot': L0001 is completed, so it cannot be put on hold.
GET  /debug/boom -> 500
receiver: 1 x /api/1/envelope/  3 x /v1/metrics  1 x /v1/traces  1 x /v1/logs
envelope: exceptions=[System.InvalidOperationException]
  boomFrame=["filename":"Observability\\DebugBoom.cs","function":"IResult DebugBoom.Throw()","lineno":16]  "source":"Web"

R1 race run (same database, new receiver):
R1 race: 48 creates sent, 5 created, 42 refused with 'Another lot was created at the same moment'
app log: 42 x fail: Microsoft.EntityFrameworkCore.Update; 0 x fail: Microsoft.EntityFrameworkCore.Database.Command
receiver: 3 x /v1/metrics  1 x /v1/traces  1 x /v1/logs  -- Sentry envelopes: 0
```

(The banner count is approximate: the 48 requests share one cookie jar, so TempData banners can cross.
The 42 SaveChangesFailed lines are the exact count of refused saves.)

## After the live check (2026-12-25)

With the real accounts connected, Sentry got the `/debug/boom` error and Grafana showed the logs. It also
showed a gap: `get_equipment_status` called without `machineCode` became a Sentry issue. The MCP SDK throws
an `ArgumentException` for that and logs it at Error, although it is the caller's mistake, not a bug here.

- **Why not a Sentry filter?** A real bug in a tool can throw the same exception type, so a filter would hide
  real errors. `McpArgumentCheck` refuses the call first, so nothing is thrown or logged at Error.
- **Second benefit:** the AI is told which argument to correct. Before, it only read "An error occurred
  invoking 'get_equipment_status'."
- **Laravel comparison:** a FormRequest: `required|string` or `required|integer` checked before the controller
  runs. The rules here come from the tool's own schema, so a new tool is
  covered too, as long as its parameters have a `[Description]`, as all do now.
- **Tests:** `McpArgumentCheckTests` (14 cases): 9 bad calls get a clear message and log nothing at Error,
  4 good calls still work, and a refused call still counts as `outcome=error` in Grafana. With the check
  taken out, the 9 bad-call cases fail.

```text
> dotnet build MiniMes.slnx
    0 Warning(s)
    0 Error(s)
> dotnet test (run in seven parts, by class name, because the PC was low on memory)
145 + 110 + 99 + 278 + 166 + 208 + 93 = 1099 passed, 0 failed, 0 skipped

Live app with the real Sentry key set:
get_equipment_status {}                   -> isError: The argument machineCode is missing. The machine code, e.g. SPT-02.
get_step_spec {"stepSequence":"abc"}      -> isError: The argument stepSequence must be a whole number. ...
get_equipment_status {"machineCode":"SPT-02"} -> ok
Sentry events captured: 0   error lines: 0
```
