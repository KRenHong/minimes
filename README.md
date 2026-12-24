# Mini MES

A small Manufacturing Execution System (MES) for an invented RF-filter wafer line, built as a learning
and interview demo in C# / .NET 10 (ASP.NET Core Razor Pages, EF Core 10, SQL Server LocalDB). One
invented product, the BAW filter die **BAW-2600A**, runs a 5-step route. Operators create lots and track
them in and out of machines; every measurement is checked against spec and control limits; a failed
measurement holds the lot and contains other lots from the same machine; an engineer decides what happens
next; everything is recorded in an append-only history. One machine, SPT-02, is a simulated
SECS/GEM-style machine. An AI assistant can read the data and ask for actions through MCP tools.

All names, machines and data are invented. The full specification is in [PLAN.md](PLAN.md); the rules
for working on the code are in [CLAUDE.md](CLAUDE.md).

## Prerequisites (Windows)

| Tool | Version | Check |
|---|---|---|
| .NET SDK | 10.0.x | `dotnet --list-sdks` |
| SQL Server Express LocalDB | instance `MSSQLLocalDB` (comes with Visual Studio or SQL Server Express) | `sqllocaldb info MSSQLLocalDB` |
| dotnet-ef (EF Core command-line tool) | 10.0.x | `dotnet ef --version` |

Install dotnet-ef if it is missing (the version the project was built with):

```powershell
dotnet tool install --global dotnet-ef --version 10.0.16
```

Optional: go-sqlcmd (`sqlcmd`) for `scripts\sql.ps1`. The app itself needs **no internet
connection**: Tabler (CSS/JS) is served from `src/MiniMes.Web/wwwroot/lib/tabler/`, the database is
local. Only an AI client needs internet.

With 8 GB RAM or less, close other heavy programs during the demo.

## Run

From the repo root:

```powershell
dotnet run --project src/MiniMes.Web
```

Then open **http://localhost:5080** (it redirects to the Dashboard, `/Dashboard`). Stop the app with `Ctrl+C`.

On startup the app applies any missing migrations to the database `MiniMes` and, if the database is
empty, adds the demo data: lots L0001 to L0005 (two completed, L0003 waiting at step 30, L0004 in
process at step 40, L0005 waiting at step 10), dated **today**, or yesterday if you start it before
09:00 local time (so no seeded event is in the future). The connection string is in
`src/MiniMes.Web/appsettings.Development.json`.

## Reset the demo

Stop the app first, then from the repo root:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\reset-demo.ps1
dotnet run --project src/MiniMes.Web
```

The script drops the database `MiniMes` and creates it again with all migrations (like
`php artisan migrate:fresh`). It does not seed: the app adds the demo data when it starts. Restarting the
app also resets the simulated machine, whose settings live in memory. Run the reset on the demo day, so
the seeded lots are dated that day. `-ExecutionPolicy Bypass` is there because Windows may block
unsigned scripts. The script works from any folder and changes no setting of your terminal.

It only ever drops `MiniMes` on `(localdb)\MSSQLLocalDB`. It stops with a red `RESET FAILED` message and
exit code 1, before changing anything, when:

- something listens on port 5080, or a `MiniMes.Web` process runs on any port, or Windows cannot list
  the listening ports or the processes (it does not guess);
- an environment variable would replace the `Mes` connection string: `ConnectionStrings__Mes`,
  `ConnectionStrings:Mes`, or `<prefix>CONNSTR_Mes` such as `SQLCONNSTR_Mes` or `CUSTOMCONNSTR_Mes`
  (names in any case);
- the `dotnet` command is not found;
- `dotnet ef dbcontext info` fails, or says it would use any database other than `MiniMes` on
  `(localdb)\MSSQLLocalDB` (this catches every other way of changing the connection string).

It also stops with `RESET FAILED` and exit code 1 if the drop or the update itself fails. It passes
`--environment Development` to the app, so a `DOTNET_ENVIRONMENT` or `ASPNETCORE_ENVIRONMENT` set in your
terminal does not change which settings file is read.

To look at the data with SQL (the script finds LocalDB's named pipe for `sqlcmd`):

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\sql.ps1 "SELECT LotNumber, Status FROM Lots ORDER BY LotNumber"
```

## Tests

Stop the app first (a running app locks its DLLs, so the build can fail if the code changed since the
app was built), then:

```powershell
dotnet build MiniMes.slnx
dotnet test MiniMes.slnx
```

The domain rule tests need no database. The service tests use a separate LocalDB database,
`MiniMes_Tests`, directly; the page, equipment and MCP tests start the whole app in memory against that
same database. `MiniMes_Tests` is dropped and created again on every test run; `MiniMes` is never
touched. The reset script's tests run it with a fake `dotnet`, so they drop nothing. To use another
test database set `MINIMES_TEST_CONNECTION` (its name must start with `MiniMes_Tests`). The full suite
takes a few minutes.

## Pages and roles

| Page | URL | What it shows |
|---|---|---|
| Dashboard (home page) | `/Dashboard` | KPI cards (WIP, on hold, completed, machines needing a check) and three charts; read-only |
| Lots | `/Lots` | New-lot form, lots table with the actions for each lot, and the track-in or track-out panel of the chosen lot |
| Holds | `/Holds` | Held lots, the decision panel (release, rework, scrap), requests from the AI assistant |
| Lot history | `/History/L0001` | Every event of a lot, with the recipe version and limits that applied at the time |
| Tools & SPC | `/Tools` | Blocked machines, yield by machine, control chart with mean, std dev and Cpk |
| Equipment | `/Equipment` | Machine status, SPT-02's simulator controls, the SECS/GEM-style message log |
| Master data | `/MasterData` | Route steps, recipe versions with their limits, machine qualification |

The role switch at the top right picks who you are:

- **Operator** (`op.lim`): create lots, track in and out.
- **Engineer** (`eng.tan`): everything an operator can do, plus decide holds, approve or reject AI
  requests, mark a machine checked, change master data, set SPT-02's next result and send an alarm.

The role is checked in the services, not only hidden in the pages.

## Connect an AI assistant (MCP)

While the app runs, its MCP server is at `http://localhost:5080/mcp` (Streamable HTTP transport). It
answers only JSON-RPC messages sent with POST; opening the URL in a browser (a GET) gives 404 Not Found.
With Claude Code:

```powershell
claude mcp add --transport http minimes http://localhost:5080/mcp
```

Check `claude mcp add --help` first to choose the scope (`--scope local`, `user` or `project`; local is
the default). Then ask, for example, "Which lots are on hold?" or "Is SPT-02 the problem?".

The server has 7 read tools (`get_lots_on_hold`, `get_lot_history`, `get_step_spec`,
`get_spc_summary`, `get_yield_by_tool`, `get_tool_excursions`, `get_equipment_status`), 2 write tools
(`hold_lot`, `request_disposition`), the resource `mes://route/BAW-2600A` and the prompt
`investigate_hold`. The AI acts as `ai-assistant`: it can read everything, put a lot on a manual hold and
ask for a decision. It can never release, rework, scrap, track, approve or change anything else; an
engineer decides its requests on the Holds page.

## Observability (optional)

The app can send code errors to **Sentry** and logs, metrics and traces to **Grafana Cloud** (OTLP).
Both are off until you set their values. Values go in user-secrets (a file in your user profile, never
in the repo) or in environment variables; never in `appsettings*.json`. From the repo root:

```powershell
dotnet user-secrets set "Sentry:Dsn" "<your DSN>" --project src/MiniMes.Web
dotnet user-secrets set "OTEL_EXPORTER_OTLP_ENDPOINT" "<your OTLP endpoint>" --project src/MiniMes.Web
dotnet user-secrets set "OTEL_EXPORTER_OTLP_HEADERS" "Authorization=Basic <base64 instanceId:token>" --project src/MiniMes.Web
dotnet user-secrets set "OTEL_EXPORTER_OTLP_PROTOCOL" "http/protobuf" --project src/MiniMes.Web
```

- The OTLP endpoint is the one Grafana Cloud shows under *OpenTelemetry*, e.g.
  `https://otlp-gateway-prod-<region>.grafana.net/otlp` (the app adds `/v1/logs`, `/v1/metrics`,
  `/v1/traces`). `<base64 instanceId:token>` is the Base64 of `<instance id>:<access-policy token>`,
  where the token may write metrics, logs and traces.
- User-secrets are read only in the Development environment (the normal `dotnet run`). The tests never
  read them and force both parts off.
- As environment variables instead, the same names work, except that `:` becomes a double underscore:
  `$env:Sentry__Dsn = "<your DSN>"`, `$env:OTEL_EXPORTER_OTLP_ENDPOINT = "<your OTLP endpoint>"`, and so on.
- In Grafana: Explore → Loki, `{service_name="minimes"}` for the logs; metrics start with `mes_`.
- In Development, `http://localhost:5080/debug/boom` throws a test exception for Sentry.

To turn a part off, remove its value (`dotnet user-secrets remove "Sentry:Dsn" --project src/MiniMes.Web`,
or `remove "OTEL_EXPORTER_OTLP_ENDPOINT"`), or `dotnet user-secrets clear --project src/MiniMes.Web` for
both. Offline, the app works as before: sending fails quietly in the background.

## Demo flow

1. Create a lot, track it in at step 10 on SPT-01, track out 201: it moves to step 20.
2. Try step 30: rejected (no skipping).
3. Equipment page (engineer): set SPT-02's next result to "Out of spec".
4. Track in at step 20 on SPT-02: the message log shows S2F41 and S2F42, about 5 seconds later S6F11
   (1030 nm), then the automatic track-out: the lot is held, L0003 and L0004 are held for containment,
   SPT-02 is blocked.
5. Holds (engineer): choose rework. The history shows the chain with source `Equipment`.
6. Master data: create ALN-1000 v3 (988 / 994 / 1000 / 1006 / 1012) and activate it; v2 is unchanged and
   the old lots' history still shows v2.
7. Ask the AI "Is SPT-02 the problem?", then "Release L0003": it can only create a pending request, which
   an engineer approves or rejects on Holds.

[docs/demo-script.md](docs/demo-script.md) is a placeholder for the presenter's script (to be written).
The explain files in `docs/explain/` describe every task, file by file.

## Honest notes (demo simplifications)

- **The machine is simulated.** SPT-02 is a simulator running inside the web app. It imitates the
  SECS/GEM *message flow* (S2F41/S2F42, S6F11/S6F12, S5F1/S5F2) through in-memory queues. There is **no
  real HSMS connection** (no TCP session, link test, T3/T6/T7 timeouts or binary SECS-II messages). The
  code is shaped so that a real gateway could replace the simulated one (`IEquipmentGateway`).
- **No login.** The Operator/Engineer switch is a cookie that anyone can change. It shows the role rules,
  it is not security.
- **`/mcp` has no authentication.** Any program that can reach `http://localhost:5080` can call the tools
  as `ai-assistant`, and the server does not check the `Origin` header. The damage is limited to what the
  assistant may do (a manual hold and a request that an engineer decides). A real setup would add
  authentication, an `Origin` check and fixed `AllowedHosts`. See [docs/review-notes.md](docs/review-notes.md)
  for this and the other known limits.
- Run the app only on your own machine for the demo.
