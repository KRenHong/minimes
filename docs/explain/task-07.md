# Task 07 — MCP tools, resource and prompt

## 1. What was built

The MES now has an **MCP server** inside the web app at `http://localhost:5080/mcp`, built with the official
C# SDK (`ModelContextProtocol.AspNetCore` 2.5.0). An AI client such as Claude Code can connect to it and
gets **7 read tools** (`get_lots_on_hold`, `get_lot_history`, `get_step_spec`, `get_spc_summary`,
`get_yield_by_tool`, `get_tool_excursions`, `get_equipment_status`), **2 write tools** (`hold_lot`,
`request_disposition`), one **resource** (`mes://route/BAW-2600A`) and one **prompt** (`investigate_hold`).
Every tool acts as the actor `ai-assistant` with role `Assistant` and source `Mcp` (R10, Q13), so the
services' role checks decide what the AI may do: read everything, place a **Manual** hold on a Waiting or
InProcess lot (Q28), and ask an engineer for a decision. It can never release, rework, scrap, track,
approve, clear, change master data or send equipment commands; there is no tool for those, and the
services refuse the Assistant role anyway. A rule's refusal comes back to the AI as a readable tool error
(HTTP 200, `"isError": true`, the rule's own message). The Development-only "Simulate AI request" button
from Task 04 and its test are gone: the real tool replaces it.

**Decisions where PLAN.md was silent, and deviations:**
- **SDK 2.5.0** is the newest stable `ModelContextProtocol.AspNetCore` with a `net10.0` target. It pulls in
  `Microsoft.Extensions.*.Abstractions` (and `Microsoft.Extensions.Options`) **11.0.1** and
  `Microsoft.Extensions.AI.Abstractions` 11.1.0. These are stable packages that also target `net10.0`; EF Core
  stays on 10.0.16. The full test suite and the live run show no problem. (2.4.1 was the last version on the
  10.0.x abstractions, if the owner prefers that.)
- **Stateless HTTP transport.** In SDK 2.5.0 `WithHttpTransport()` is stateless by default (MCP protocol
  revision 2026-07-28): every POST stands alone, there is no `Mcp-Session-Id`. Nothing in this server needs
  a session, so the default stays.
- **Error text.** The SDK writes a tool error as `An error occurred invoking '<tool>': <message>`. The
  message part is exactly the domain rule's message. The tests assert the whole text.
- **`hold_lot` is also allowed for the Engineer** in the service (R9: an engineer may do everything). There
  is no page for it; only the AI uses it. Operator and Equipment are refused.
- **The hold's event:** user `ai-assistant`, source `Mcp`, comment = the reason; `HoldReason` = the reason.
  No prefix, so a 500-character reason still fits its 500-character column.
- **A manual hold of a lot in process** takes it off the machine (like containment) but does **not** block
  the machine and sends no command to it (R10 forbids equipment commands). The machine's S6F11 then
  arrives "late": logged, nothing else changes (R13). Tested with the real simulator.
- **Excursions (Q34)**: Fail and Warning track-outs on the machine; the holds its Fails caused, found as
  "a Hold **by the system** on this machine at the same time as a Fail track-out on it" (R5, R7 save them in
  one save with one time, as user `system`); the completed lots to review, only while a failed measurement
  keeps the machine blocked (the same rule as Tools & SPC). Each list at most 50, newest first. For the
  completed lots, "newest" means **the lot that completed last** (its Completed event); Tools & SPC still
  lists the same lots by lot number.
- **Missing arguments.** (Since the check after Task 09, `McpArgumentCheck` answers a left-out argument first, with a clear message.)
  The SDK lists `lotNumber` and `machineCode` as required. An argument that is
  left out is refused by the SDK (a generic tool error). An argument sent as JSON `null` or `""` is passed
  through, so `McpInput` checks it: it now gets "Give a lot number, e.g. L0003." / "Give a machine code,
  e.g. SPT-02." instead of "There is no lot .".
- **`get_step_spec`** returns `activeVersion` and `otherVersions` (every inactive version, newest first),
  because "previous" would hide a new version that is not activated yet.
- **Times** are sent as local time with the offset (`2026-12-20T23:35:48+08:00`): exact, and readable for
  the person the AI talks to. Stored values stay UTC. **Enums** are sent as names (`"Fail"`, not `2`).
- **`action`** of `request_disposition` is a string, checked against exactly Release / Rework / Scrap (any
  case). `Enum.TryParse` would also accept `"1"`; a test proves `"1"` is refused.
- **No new migration.** `MasterDataService`, `ReportingService`, `EquipmentService` got read methods;
  `LotService` got `HoldLotAsync`.
- **MCP checks were done with the C# SDK client (xUnit) and raw JSON-RPC over HTTP (Node `fetch`)**, not with
  `npx @modelcontextprotocol/inspector`, which would download a package (the coordinator's instruction).
  The Claude Code checks are for the owner (section 5).
- **Deleted test file:** `tests/MiniMes.Tests/SimulateAiRequestTests.cs` (one test,
  `R10_SimulateAiRequest_InProduction_IsNotFound`). It tested the button that PLAN.md section 10 says to
  remove; deleted together with the button, as `docs/review-notes.md` (Task 04) planned. No other existing
  test was changed.

## 2. File by file

### Package and startup

**`src/MiniMes.Web/MiniMes.Web.csproj`** (changed)
- `ModelContextProtocol.AspNetCore` 2.5.0. It brings `ModelContextProtocol` (DI registration, attributes)
  and `ModelContextProtocol.Core` (protocol types and the client). The test project gets them through its
  project reference, so it needs no package of its own.

**`src/MiniMes.Web/Program.cs`** (changed)
- `AddMcpServer().WithHttpTransport().WithToolsFromAssembly().WithResourcesFromAssembly().WithPromptsFromAssembly()`:
  the `...FromAssembly` methods scan this project for classes marked `[McpServerToolType]`,
  `[McpServerResourceType]`, `[McpServerPromptType]` and register their marked methods.
- `app.MapMcp("/mcp")` maps the endpoint (POST for messages). All method names were checked in the
  package's XML docs (`ModelContextProtocol*.xml` in the NuGet folder).

### C# mechanics: how a C# method becomes an MCP tool

- **Attributes.** `[McpServerTool(Name = "hold_lot", ...)]` above a method is a C# *attribute*: metadata
  attached to a class, method or parameter, written in square brackets. It is the same idea as a PHP 8
  attribute `#[Route('/lots')]`. An attribute does nothing by itself; some other code reads it at run time
  (with reflection) and acts on it.
- **`[Description("...")]`** is not from the MCP SDK. It is the old `System.ComponentModel.DescriptionAttribute`
  from .NET itself (used by designers and editors for years); the SDK simply reads it and copies the text
  into the tool's and each parameter's `description`. That is why the files say `using System.ComponentModel;`.
- **Discovery by reflection.** `WithToolsFromAssembly()` runs once at startup: it looks through every type
  in the compiled `MiniMes.Web.dll` (the "assembly") for classes marked `[McpServerToolType]`, and in them
  for methods marked `[McpServerTool]`. Each one is registered as a tool. Nothing has to be listed by hand.
  `WithResourcesFromAssembly()` and `WithPromptsFromAssembly()` do the same for resources and prompts.
- **The JSON input schema comes from the method signature.** For `HoldLotAsync(string lotNumber, string
  reason)` the SDK writes, for `tools/list`: `"inputSchema": {"type":"object","properties":{"lotNumber":
  {"type":"string","description":"The lot number, e.g. L0005."},"reason":{...}},"required":["lotNumber",
  "reason"]}`. The parameter **names** become the property names, the C# **types** become JSON types (`string`
  → `"string"`, `int` → `"integer"`), the `[Description]` becomes `description`, and a parameter without a
  default value is `required`. The live run below shows the real `hold_lot` entry. The SDK's binder
  (`AIFunctionFactory` in Microsoft.Extensions.AI.Abstractions) refuses an argument that is left out ("The
  arguments dictionary is missing a value for the required parameter …", sent back as a generic tool
  error). It does not refuse an argument sent as `null` or `""`, which is why `McpInput` exists.
- **The return value becomes a text content block.** When a tool returns a record such as `ManualHoldDto`,
  the SDK serializes it with System.Text.Json (`McpJsonUtilities.DefaultOptions`, camelCase names) and sends
  it as one content block `{"type":"text","text":"{\"lotNumber\":\"L0005\",...}"}`. A `string` return would
  be sent as the text itself. A thrown `McpException` becomes the same kind of block with `isError: true`.
- **Constructor injection vs static.** `LotTools`, `DispositionTools` and `MesResources` need services
  (`LotService`, `MasterDataService`, ...), so they are normal classes with a primary constructor: the SDK
  creates one per call from the request's DI scope, like a controller. `MesPrompts` needs nothing (it only
  builds a text from the lot number), so it is a `static` class with a `static` method: there is nothing to
  inject and no object to create.

### Domain

**`Domain/Lot.cs`** (changed)
- `HoldManually(reason, userName, source, utcNow)` (R10, Q28): refused for OnHold ("already on hold"),
  Completed and Scrapped; reason checked with `ReasonText.Clean` (the review-notes item); a lot in process
  leaves its machine and recipe version. Returns the machine it was running on, or `null`.
- Order of checks as in a decision (R6): status first, then the reason.
- `PutOnHold` now takes the user, the source and a nullable machine, because a manual hold is not by
  `system` and a waiting lot has no machine. The three old callers pass `SystemUser`, `EventSource.System`.
- `SystemUser` ("system") is now `public const`, so the excursion query can say "holds by the system"
  without repeating the text.

**`Domain/ReasonText.cs`** (comment only): now also names R10 and the MCP caller.

### Services

**`Services/LotService.cs`** (changed): `HoldLotAsync(lotNumber, reason, actor)`: role Assistant or Engineer,
load, `HoldManually`, one save (R7: the lot's RowVersion is compared, so a change in between gives the R7
message). No `rowVersion` parameter, like `RequestDispositionAsync`: the AI has no page that shows the lot.

**`Services/ManualHoldOutcome.cs`** (new): `record ManualHoldOutcome(Lot Lot, string? StoppedMachineCode)`,
like `TrackOutOutcome`.

**`Services/ReportingService.cs`** (changed): `GetToolExcursionsAsync(machine, count)` (Q34).
- Takes the machine the tool already found, so every query filters on `EquipmentId == machine.Id` (no
  join to the machine's code, no `!`).
- Track-outs: Fail or Warning on the machine, newest first, `Take(count)`.
- Holds: `Hold` events on the machine by `system` / `EventSource.System` with an `Any(...)` subquery for "a
  Fail track-out on the same machine at the same time" (R5, R7). A manual hold at that instant is not one.
- Completed lots: only while `GetBlockedMachinesAsync` says the machine has an open Fail (same rule as the
  page); then its own query, ordered by the time of the lot's `Completed` event, newest first, then `Take`.

**`Services/ToolExcursions.cs`** (new): the three lists of an excursion report.

**`Services/MasterDataService.cs`** (changed): the first read methods (review-notes item):
`GetStepAsync(stepSequence)` and `GetRouteAsync(productCode)`, both `AsNoTracking`, the route with
`AsSplitQuery`. No role check: reading is for everyone.

**`Services/EquipmentService.cs`** (changed): `GetMachineAsync`, `GetMessagesAsync(machineCode, count)` (an
overload of the page's `GetMessagesAsync(count)`), `GetLastAlarmAsync`, `GetRunningLotNumbersAsync(machineId)`
(filters on `CurrentEquipmentId`, no navigation and no `!`).

### MCP (new folder `Mcp/`, namespace `MiniMes.Web.Mcp`)

**`Mcp/AiAssistant.cs`**: the one `Actor` every tool uses (`ai-assistant`, `Assistant`, `Mcp`), plus
`MaxRows = 50` and `MessageCount = 20` from PLAN.md section 10.

**`Mcp/LotTools.cs`**: the 7 read tools and `hold_lot` (the file split from PLAN.md section 3).
- A normal class with a primary constructor; the SDK builds a new one for **every tool call** inside the
  request's DI scope, so `LotService`, `ReportingService`, `MasterDataService`, `EquipmentService` and their
  `DbContext` are fresh per call, exactly like a Razor page model.
- `[McpServerTool(Name = "...", Title = ..., ReadOnly = true, Destructive = false, OpenWorld = false)]` on each
  read tool; `[Description]` on every tool and parameter: this text is what the AI reads to choose a tool.
- `hold_lot` has `ReadOnly = false, Destructive = true`: it stops a lot, and a running lot's result is then
  ignored. These are hints for the client: clients may use them, e.g. to ask the user first. They are not
  security.
- `UnitOf(event, history)`: a small private method with a plain `if` (no measurement or no recipe
  version → no unit), instead of a dense lambda inside the `Select`.
- Unknown lot, step or machine → `throw new McpException("There is no ...")`. A `DomainException` from the
  service is caught and rethrown as `McpException`, because the SDK only passes the message of an
  `McpException` to the AI; any other exception becomes a generic error (so internals never leak).
- `get_equipment_status` builds the state text the same way as the Equipment page: Blocked wins, then
  "Processing L0006", else Idle.

**`Mcp/DispositionTools.cs`**: `request_disposition` (R10). Parses the action with a `switch` expression,
then calls the existing `LotService.RequestDispositionAsync`. `Destructive = false`: it only adds a request.
A null action counts as `""` and gets the normal "'' is not a decision" message.

**`Mcp/McpInput.cs`** (new in fix round 1): `CheckLotNumber` and `CheckMachineCode` throw an `McpException`
that says what is missing when the AI sends null or blank text. A static class with two plain `if`s.

**`Mcp/MesResources.cs`**: the resource. `[McpServerResource(UriTemplate = "mes://route/BAW-2600A", MimeType =
"application/json")]`; a URI without `{placeholders}` makes it a direct resource (listed by
`resources/list`). It returns the `RouteDto` as a JSON string, serialized with the SDK's own options
(`McpJsonUtilities.DefaultOptions`, camelCase), so it looks like the tool results.

**`Mcp/MesPrompts.cs`**: the prompt `investigate_hold(lotNumber)`. A static method that returns a string; the
SDK turns it into one user message. It tells the AI the order (history → SPC + status → excursions → a
likely cause), and that it can only ask (`request_disposition`) and must never say the lot was released.

**`Mcp/McpTime.cs`**: `ToLocal(utc)` → `DateTimeOffset` in local time. `DateTime.SpecifyKind(..., Utc)` first,
because a `DateTime` read from SQL Server has `Kind = Unspecified`.

**`Mcp/Dtos/*.cs`** (Q27, 17 records, one per file): `HeldLotDto`, `DispositionRequestDto`, `LotHistoryDto`,
`LotEventDto`, `StepSpecDto`, `RecipeVersionDto`, `SpcSummaryDto`, `MachineYieldDto`, `ToolExcursionsDto`,
`ExcursionTrackOutDto`, `ExcursionHoldDto`, `EquipmentStatusDto`, `EquipmentMessageDto`, `AlarmDto`,
`ManualHoldDto`, `RouteDto`, `RouteStepDto`.
- Positional `record`s: small, immutable, serialized by System.Text.Json with their property names.
- Most have a `static From(entity)` method that maps an entity to the DTO (like a Laravel API Resource's
  `toArray`). The comment says which navigation properties must be loaded.
- Enums become strings, times become local `DateTimeOffset`, yield is rounded to 2 decimals.

### Pages

**`Pages/Holds/Index.cshtml` + `.cshtml.cs`** (changed): the "Simulate AI request" button, its
`OnPostSimulateAiRequestAsync` handler, `CanSimulateAiRequest`, the `IWebHostEnvironment` constructor
parameter and the private Assistant actor are removed. The request list itself is unchanged; it already
shows the source chip (`Mcp`) and `requested by: reason`. The subtitle is now "Lots on hold. An engineer
decides what happens next.", because the AI and engineers can also place Manual holds.

### Tests

**`tests/MiniMes.Tests/McpTestClient.cs`** (new helper)
- Connects the SDK client: `new HttpClientTransport(new HttpClientTransportOptions { Endpoint = .../mcp,
  TransportMode = HttpTransportMode.StreamableHttp }, app.CreateClient(), NullLoggerFactory.Instance,
  ownsHttpClient: true)` then `McpClient.CreateAsync(transport)`. The `HttpClient` from
  `WebApplicationFactory` sends the requests through the real ASP.NET Core pipeline in memory.
- `Json(result)` parses the tool's text block; `Error(result, tool)` asserts `isError` and the SDK's prefix,
  and returns the rule message.

**`McpToolsTests.cs`** (new, 36 tests: 26 in the first round, 10 in fix round 1; the real app through `TestApp.Start`)
- Lists exactly 9 tools with their hints and parameter descriptions, the resource (URI, MIME type) and the
  prompt (required `lotNumber`).
- Tools that do not exist (`release_lot`, `track_in`, `clear_machine`) → protocol error, nothing saved.
- Each read tool after "L0005 fails 1030 on SPT-02": held lots, history (limits of that time, unit, source
  Equipment, local time with offset), step spec (v2 active, v1 other, SPT-02/SPT-03), SPC (4 runs, mean
  1011.25, Cpk < 1), yield (75 %), excursions (one Fail, three holds, L0001 to review), status (Blocked, fail
  reason, last messages). Fresh seed: no excursions, SPT-02 Idle with 12 messages, TRM-01 "Processing L0004".
- Resource: 5 steps, step 20 with v2 active and v1, SPT-02/SPT-03. Prompt: names the lot and the tools in
  order, says it never releases.
- Demo step 7: `request_disposition` L0003 Release → Pending, L0003 still on hold, Holds page shows the
  `Mcp` chip and the reason, no simulate button, History shows the Mcp chip; the engineer approves → L0003
  Waiting at 30 with "Approved AI request #n".
- `hold_lot` on a waiting lot; and **Q28 with the real simulator** (2 s run): hold L0005 while SPT-02 runs it,
  then S6F11 and S6F12 still arrive and are logged with the lot, L0005 stays Manual at 20 with no track-out,
  SPT-02 not blocked, L0003 not contained.
- Every refusal (unknown lot, completed lot, already held, empty or 501-character reason, `Approve`, `1`,
  rework of a containment hold, second request, lot not on hold, unknown step or machine) is a tool error
  with the rule's exact message, and the database is unchanged.

**`ManualHoldRulesTests.cs`** (new, 11 tests, no database): the domain rule (Waiting, InProcess, refusals,
reason check incl. 500/501 and `\r\n`, message order, release afterwards and run again, rework refused).

**`ManualHoldServiceTests.cs`** (new, 4 tests, database): late S6F11 after a manual hold through
`ReportProcessCompleteAsync` (returns null, only an S6F11 row added); release → Waiting at the same step;
R7 conflict saves nothing; unknown lot.

**`AssistantRoleTests.cs`** (new, 21 tests, database): the Assistant role against **every other write
method of every service** (17 actions: lots, equipment reports, decisions, requests, clear, all master
data, simulator settings and alarm): each refused with its message, nothing saved, simulator unchanged.
The two allowed actions saved as `ai-assistant` / `Mcp`; manual hold allowed for Engineer, refused for
Operator and Equipment.

**`SimulateAiRequestTests.cs`** (deleted): see section 1.

**Added to `McpToolsTests.cs` in fix round 1** (now 36 tests):
- `GetToolExcursions_CompletedLotsToReview_TheLastCompletedComesFirst`: L0003 completes now, L0001 on the
  seed date; the tool gives `["L0003","L0001"]`, the Tools page still `["L0001","L0003"]`.
- `MissingLotNumberOrMachineCode_SaysWhatIsMissing` (8 cases, null and blank, read and write tools): the
  clear message, nothing saved. `RequestDisposition_WithoutAnAction_SaysWhatToChoose`.

**Written by minimes-tester** (not edited by me):
- **`SqlRows.cs`**: a helper that reads the test database with plain SQL (not EF Core) and turns each row
  into one text line, so an MCP answer can be compared with what is really stored in one `Assert.Equal`.
- **`McpProtocolTests.cs`** (raw JSON-RPC over HTTP): `tools/list` has exactly the 7 read and 2 write tools
  with descriptions and hints; 11 bad calls (unknown tool, method, resource or prompt, wrong types, missing
  arguments) give a JSON-RPC or tool error, never HTTP 500, and save nothing; broken JSON is a 4xx; the
  resource matches SQL after v3 is activated; the prompt for an unknown lot.
- **`McpReadToolsSqlTests.cs`**: after demo steps 1-5 every read tool matches plain SQL (held lots, the
  history event by event, step spec before and after v3, SPC and yield against the views, excursions,
  status, an alarm), times are local with the right offset, and no read tool changes anything.
- **`McpExcursionsAndCapsTests.cs`** (Q34 and the caps): two Fails close together each match their own
  holds; a manual hold saved at the **exact time** of a Fail is not listed (this test found the bug fixed in
  round 1); more than 50 excursions or holds are capped at 50 newest first; 20 messages; 50 held lots;
  the newest 50 history events, oldest first.
- **`McpHoldLotTests.cs`**: `hold_lot` for in-process (leaves TRM-01, runs again after release), refusals
  for held, completed and scrapped lots, reason rules (empty, blank, 501, trimmed, 500 with spaces), null
  argument, extra `userName` arguments ignored, HTML shown as text, the late 1030 from SPT-02 (R13), two
  holds at once (R7: one saved, the other refused clearly).
- **`McpRequestDispositionTests.cs`**: action names accepted and anything else refused; not on hold;
  rework rules (R6); one pending request per lot; two requests at once; the engineer approves or rejects
  on the Holds page (an operator cannot); stale forms get the R7 message; the old simulate handler is gone.
- **`McpInputAndExcursionEdgeTests.cs`** (added by the tester in the re-check after fix round 1, 39 cases):
  - An alarm hold (R14) and later a Fail on SPT-02, through the real simulator: `holdsCaused` lists only
    the Fail's three holds, not the alarm hold.
  - Completed lots to review come out by completion time, newest first, not by lot number, and more than
    50 are capped at 50 after ordering.
  - Every tool that takes a lot number or machine code, with `null`, `""`, blanks or a tab/newline, gets
    the exact `McpInput` message as a tool error and saves nothing (24 cases); an argument left out entirely
    gets the SDK's generic tool error and saves nothing.
  - Lot numbers in another case or with trailing spaces ("l0003", "L0003 ") hold L0003; a leading space is
    refused clearly ("There is no lot  L0003.") because SQL Server ignores case and trailing spaces only.

### Docs

**`docs/review-notes.md`**: three Task 07 items ticked; known limits under "From Task 07": a manual hold
does not stop the machine's run; `/mcp` has no authentication, no `Origin` check and `AllowedHosts` `"*"`
(DNS rebinding; impact limited to a hold and a request); the excursion hold match (fix round 1: by the
system only, so a manual hold is excluded; an alarm hold at the same 100 ns would still be counted). Plus a
dependency note on the 11.0.x / 11.1.0 `Microsoft.Extensions` packages from SDK 2.5.0, with 2.4.1 as the
fallback.

## 3. Laravel comparison

| .NET / MCP concept (this task) | Closest Laravel equivalent |
|---|---|
| **MCP** (Model Context Protocol) | A small, standard API that AI clients know how to call, like a public REST API with a fixed shape that every client already understands. Laravel now has `laravel/mcp`, which is the same idea. |
| **JSON-RPC 2.0** | The message format: `{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{...}}` and an answer with the same `id` and either `result` or `error`. One endpoint, the method is in the body, not in the URL (unlike REST routes). |
| **Transport** (Streamable HTTP) | How the JSON-RPC messages travel: here one `POST /mcp` per message, answered as JSON or as a short Server-Sent-Events stream. Like one route `Route::post('/mcp', ...)` that dispatches on `method`. (The other transport, stdio, is like an Artisan command reading stdin.) |
| **Tool** (`[McpServerTool]`) | A controller action the AI may call, with typed parameters. `[Description]` is its documentation, which the AI reads to decide when to call it. |
| **Resource** (`[McpServerResource]`, `mes://route/BAW-2600A`) | A read-only document at a URI, like `GET /api/route/BAW-2600A` returning JSON. The client reads it; it takes no arguments. |
| **Prompt** (`[McpServerPrompt]`) | A ready-made instruction template the user picks in the AI client (like a slash command), filled with arguments. The server only returns text. |
| `readOnly` / `destructive` hints | Metadata for the client's UI (ask before calling), not authorization. The real check is in the service (like a Policy), so a client that ignores the hints still cannot do more. |
| `McpException` vs other exceptions | A `ValidationException` whose message is shown to the user vs. a 500 whose details are hidden (`APP_DEBUG=false`). |
| DTO records with `From(entity)` | API Resources (`JsonResource::toArray`). |
| C# attribute `[McpServerTool(...)]`, `[Description("...")]` | A PHP 8 attribute `#[Route('/lots')]`: metadata in brackets that framework code reads with reflection. `[Description]` is .NET's own `System.ComponentModel` attribute, reused by the SDK. |
| `WithToolsFromAssembly()` | Auto-discovery of classes by attribute, like Laravel discovering event listeners or commands in a folder (with reflection, once at startup). |
| Input schema built from `HoldLotAsync(string lotNumber, string reason)` | A FormRequest's `rules()` turned into an OpenAPI schema automatically from the method's parameter names and types. The SDK refuses a left-out argument, but not a `null` or empty one: the tool checks those (`McpInput`). |
| Returned record → JSON text content block | Returning an array or a Resource from a controller, which Laravel turns into a JSON response. |
| A new tool object per call, in the request scope | A controller resolved by the container per request, with its constructor dependencies injected. |
| SDK client in xUnit with `WebApplicationFactory` | A feature test that `postJson('/mcp', ...)`s through the whole app in memory. |

## 4. Interview questions

**Q: How do you stop the AI from releasing a lot? The tool list is only a convention.**
A: Three layers. There is no tool for it, so the AI cannot even name the action (an unknown tool is a
JSON-RPC error). Every tool acts as the fixed actor `ai-assistant` with role `Assistant`, which the AI cannot
choose. And the services check the role on every write method (R9/R10): `AssistantRoleTests` calls all 17
other write methods with the Assistant role and each one refuses and saves nothing. The `readOnly` and
`destructive` hints only help the client ask the user; they are not security.

**Q: Why do tools call services and return DTOs instead of using the DbContext and returning entities?**
A: The rules and the role checks live in the services and the domain; a tool that used the DbContext could
go around them. Entities have navigation cycles (lot → events → lot) and internal columns (RowVersion); a
DTO is a small, stable contract: names the AI understands, enums as words, local times. The same split as
a controller using a service and an API Resource in Laravel.

**Q: What happens if the AI holds a lot that is running on SPT-02?**
A: The lot goes OnHold (Manual) at the same step and leaves the machine, like a containment hold. The MES
sends no command to the machine (R10 forbids equipment commands), so the simulated run finishes and SPT-02
sends its S6F11. The handler stores it, sees the lot is no longer InProcess on SPT-02 (R13) and changes
nothing else; S6F12 is still sent. An engineer then releases the lot to Waiting at step 20 and it runs
again. `HoldLot_WhileSpt02RunsTheLot_TheLateS6F11IsLoggedAndChangesNothing` proves it with the real
simulator.

**Q: How does the AI know that `hold_lot` takes `lotNumber` and `reason`?**
A: From `tools/list`. At startup `WithToolsFromAssembly()` finds `LotTools` by its `[McpServerToolType]`
attribute (reflection) and builds, for each `[McpServerTool]` method, a JSON Schema from the C# signature:
the parameter names become properties, `string` becomes `"type":"string"`, the `[Description]` texts become
the descriptions, and parameters without a default value are `required`. The client sends that list to the
model, and the model fills in `arguments` from it. When the call comes in, the SDK binds `arguments` to the
parameters and refuses one that is left out. It does not check the values, so the tool itself checks for
a `null` or empty lot number (`McpInput`) and the domain checks the reason.

## 5. Check output

All commands from the repo root; the app was stopped before every build.

**Package**
```
> dotnet add src/MiniMes.Web package ModelContextProtocol.AspNetCore --version 2.5.0
info : Installed ModelContextProtocol.AspNetCore 2.5.0 ...
info : Installed ModelContextProtocol 2.5.0 ... ModelContextProtocol.Core 2.5.0 ...
info : Installed Microsoft.Extensions.Hosting.Abstractions 11.0.1 ... Microsoft.Extensions.AI.Abstractions 11.1.0 ...
info : Package 'ModelContextProtocol.AspNetCore' is compatible with all the specified frameworks in project ...
```
(nuget.org: newest stable is 2.5.0; its dependency groups are `net10.0` and `net11.0`.)

**Build**
```
> dotnet build MiniMes.slnx
Build succeeded.
    0 Warning(s)
    0 Error(s)
```

**First run of the new MCP tests**: 12 of 62 failed, all for the same reason: I expected the bare rule
message, but the SDK writes `An error occurred invoking 'hold_lot': There is no lot L9999.` The helper now
asserts that exact prefix and then the rule message (stricter, not weaker):
```
Expected: "There is no lot L9999."
Actual:   "An error occurred invoking 'hold_lot': Th"···
Failed!  - Failed:    12, Passed:    50, Skipped:     0, Total:    62
```
After the fix:
```
> dotnet test MiniMes.slnx --no-build --filter "FullyQualifiedName~McpToolsTests"
Passed!  - Failed:     0, Passed:    26, Skipped:     0, Total:    26, Duration: 36 s
```

**Full test suite**
```
> dotnet test MiniMes.slnx --no-build --logger "console;verbosity=normal"
  Passed MiniMes.Tests.McpToolsTests.Lists_SevenReadTools_TwoWriteTools_TheResource_AndThePrompt [143 ms]
  Passed MiniMes.Tests.McpToolsTests.IsSpt02TheProblem_SpcYieldExcursionsAndStatus_AllShowTheFail [559 ms]
  Passed MiniMes.Tests.McpToolsTests.DemoStep7_ReleaseL0003_OnlyCreatesAPendingRequest_ThatAnEngineerApproves [584 ms]
  Passed MiniMes.Tests.McpToolsTests.HoldLot_WhileSpt02RunsTheLot_TheLateS6F11IsLoggedAndChangesNothing [2 s]
  Passed MiniMes.Tests.McpToolsTests.R10_ToolsThatDoNotExist_AreRefused(tool: "release_lot") [137 ms]
  Passed MiniMes.Tests.McpToolsTests.WriteTools_RefusedByARule_AnswerWithTheRuleMessage_AndSaveNothing(tool: "hold_lot", lotNumber: "L0001", ...) [195 ms]
  Passed MiniMes.Tests.AssistantRoleTests.R10_Assistant_IsRefusedForEverythingElse_AndNothingIsSaved(action: "decide", ...) [104 ms]
  Passed MiniMes.Tests.AssistantRoleTests.R10_Assistant_MayHoldALot_AndRequestADisposition [36 ms]
  Passed MiniMes.Tests.ManualHoldServiceTests.R13_ManualHoldWhileRunningOnSpt02_TheLateS6F11IsLoggedAndChangesNothing [156 ms]
  Passed MiniMes.Tests.ManualHoldRulesTests.R10_HoldManually_LotInProcess_LeavesTheMachine_AndReturnsIt [8 ms]
  ...
Test Run Successful.
Total tests: 791
     Passed: 791
 Total time: 2.2987 Minutes
```
730 tests before this task, minus the 1 deleted, plus 62 new (26 MCP, 21 role, 11 domain, 4 service).

**No model change**
```
> dotnet ef migrations has-pending-model-changes --no-build --project src/MiniMes.Web
No changes have been made to the model since the last migration.
> git status --short -- src/MiniMes.Web/Data
(nothing)
```

**Live check: real app on http://localhost:5080, fresh `MiniMes`, headless Edge + raw JSON-RPC** (script
in the scratchpad, outside the repo; every page fact also compared with SQL):
```
PASS demo steps 1-2: L0006 at step 20, step 30 rejected
PASS demo steps 3-4: S6F11 1030, L0006 Fail hold, L0003 and L0004 contained
PASS demo step 5: rework, history has the SPT-02 track-out with source Equipment
PASS demo step 6: ALN-1000 v3 created and active
PASS initialize: server MiniMes.Web, protocol 2025-11-25, tools/resources/prompts capabilities logging,prompts,resources,tools; initialized -> HTTP 202
PASS tools/list: 7 read tools (readOnlyHint) and 2 write tools
PASS "Is SPT-02 the problem?": every read tool returns data (held lots, history, spec, SPC, yield, excursions, status)
PASS resource mes://route/BAW-2600A and prompt investigate_hold
PASS errors: tool errors with the rule message (HTTP 200, isError); release_lot -> JSON-RPC error -32602: Unknown tool: 'release_lot'
PASS demo step 7: "Release L0003" created pending request #1; L0003 stays on hold; L0005 on a Manual hold
PASS Holds: no simulate button, request with Mcp chip, L0005 Manual; history shows ai-assistant / Mcp
PASS engineer approved the AI request: L0003 Waiting at 30, history shows the AI request (Mcp) and the approval
PASS no remote requests (besides the antivirus) and no script errors
```

**Raw MCP exchange from that run** (trimmed; JSON inside `text` is escaped by the server as `\u0022`):
```
> POST /mcp  {"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"task-07-check","version":"1.0"}}}
< HTTP 200  text/event-stream
< event: message
data: {"result":{"protocolVersion":"2025-11-25","capabilities":{"logging":{},"prompts":{},"resources":{},"tools":{}},"serverInfo":{"name":"MiniMes.Web","version":"1.0.0.0"}},"id":1,"jsonrpc":"2.0"}

> POST /mcp  {"jsonrpc":"2.0","method":"notifications/initialized"}
< HTTP 202  (no body)

> POST /mcp  {"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"get_spc_summary","arguments":{"machineCode":"SPT-02"}}}
< HTTP 200  text/event-stream
data: {"result":{"content":[{"type":"text","text":"[{\u0022machineCode\u0022:\u0022SPT-02\u0022,\u0022stepSequence\u0022:20,\u0022recipeName\u0022:\u0022ALN-1000\u0022,\u0022recipeVersion\u0022:2,\u0022runs\u0022:4,\u0022mean\u0022:1011.2500000000,\u0022standardDeviation\u0022:12.5266382827,\u0022lsl\u0022:985.0000,\u0022usl\u0022:1015.0000,\u0022cpk\u0022:0.099787}]"}]},"id":6,"jsonrpc":"2.0"}

> POST /mcp  {"jsonrpc":"2.0","id":8,"method":"tools/call","params":{"name":"get_tool_excursions","arguments":{"machineCode":"SPT-02"}}}
< HTTP 200  text/event-stream
data: {"result":{"content":[{"type":"text","text":"{\u0022machineCode\u0022:\u0022SPT-02\u0022,\u0022needsCheck\u0022:true,\u0022outOfLimitTrackOuts\u0022:[{\u0022time\u0022:\u00222026-12-20T23:35:48.3389705\u002B08:00\u0022,\u0022lotNumber\u0022:\u0022L0006\u0022,...,\u0022measurement\u0022:1030.0000,\u0022result\u0022:\u0022Fail\u0022,...

> POST /mcp  {"jsonrpc":"2.0","id":10,"method":"resources/list"}
< HTTP 200  text/event-stream
data: {"result":{"resources":[{"name":"route-BAW-2600A","title":"Route of BAW-2600A","uri":"mes://route/BAW-2600A","description":"The route of the product BAW-2600A: ...","mimeType":"application/json"}]},"id":10,"jsonrpc":"2.0"}

> POST /mcp  {"jsonrpc":"2.0","id":12,"method":"prompts/list"}
< HTTP 200  text/event-stream
data: {"result":{"prompts":[{"name":"investigate_hold","title":"Investigate a held lot","description":"...","arguments":[{"name":"lotNumber","description":"The lot on hold, e.g. L0003.","required":true}]}]},"id":12,"jsonrpc":"2.0"}

> POST /mcp  {"jsonrpc":"2.0","id":14,"method":"tools/call","params":{"name":"hold_lot","arguments":{"lotNumber":"L9999","reason":"Stop it."}}}
< HTTP 200  text/event-stream
data: {"result":{"content":[{"type":"text","text":"An error occurred invoking \u0027hold_lot\u0027: There is no lot L9999."}],"isError":true},"id":14,"jsonrpc":"2.0"}

> POST /mcp  {"jsonrpc":"2.0","id":16,"method":"tools/call","params":{"name":"release_lot","arguments":{"lotNumber":"L0003"}}}
< HTTP 200  text/event-stream
data: {"error":{"code":-32602,"message":"Unknown tool: \u0027release_lot\u0027"},"id":16,"jsonrpc":"2.0"}

> POST /mcp  {"jsonrpc":"2.0","id":17,"method":"tools/call","params":{"name":"request_disposition","arguments":{"lotNumber":"L0003","action":"Release","reason":"SPT-02 failed L0006 only; L0003 measured 1006 there, inside control limits."}}}
< HTTP 200  text/event-stream
data: {"result":{"content":[{"type":"text","text":"{\u0022requestId\u0022:1,\u0022lotNumber\u0022:\u0022L0003\u0022,\u0022action\u0022:\u0022Release\u0022,\u0022status\u0022:\u0022Pending\u0022,...,\u0022requestedBy\u0022:\u0022ai-assistant\u0022,\u0022source\u0022:\u0022Mcp\u0022,...}"}]},"id":17,"jsonrpc":"2.0"}

> POST /mcp  {"jsonrpc":"2.0","id":18,"method":"tools/call","params":{"name":"hold_lot","arguments":{"lotNumber":"L0005","reason":"Hold until SPT-02 is checked; L0005 is next in line for step 20."}}}
< HTTP 200  text/event-stream
data: {"result":{"content":[{"type":"text","text":"{\u0022lotNumber\u0022:\u0022L0005\u0022,\u0022status\u0022:\u0022OnHold\u0022,\u0022holdKind\u0022:\u0022Manual\u0022,...,\u0022stoppedMachine\u0022:null,\u0022message\u0022:\u0022L0005 is on a Manual hold at step 10. Only an engineer can release or scrap it, on the Holds page.\u0022}"}]},"id":18,"jsonrpc":"2.0"}
```
**`hold_lot` as `tools/list` gives it** (from the fix-round-1 run; the schema the SDK built from
`HoldLotAsync(string lotNumber, string reason)` and its attributes, description trimmed):
```
{
  "name": "hold_lot",
  "title": "Put a lot on hold",
  "description": "Puts a lot that is Waiting or In process on a Manual hold, with a reason. ...",
  "inputSchema": {
    "type": "object",
    "properties": {
      "lotNumber": { "description": "The lot number, e.g. L0005.", "type": "string" },
      "reason": { "description": "Why the lot must stop, in one or two sentences (at most 500 characters). Saved in the lot history.", "type": "string" }
    },
    "required": [ "lotNumber", "reason" ]
  },
  "annotations": { "title": "Put a lot on hold", "destructiveHint": true, "idempotentHint": false, "openWorldHint": false, "readOnlyHint": false }
}
```

Note the two kinds of error: a **rule** refusal is a normal result with `isError: true`, so the AI reads it
and can explain it; a **protocol** error (unknown tool) is a JSON-RPC `error` with code -32602. Neither is an
HTTP 500.

**[SQL] the request** (execution plan's query, during the live run, before the approval):
```
1 L0003 Release Pending ai-assistant Mcp
```
and after the engineer's approval: `Approved eng.tan`.

**Screenshots** (`docs/screenshots/`), each looked at:
- `task-07-holds-ai-request.png` (retaken in fix round 1): Holds as engineer, subtitle "Lots on hold. An
  engineer decides what happens next.": L0003 and L0004 "Tool containment" (reason names
  L0006 on SPT-02), L0005 with the grey "Manual" chip and the AI's reason, and under "Requests from the AI
  assistant (MCP)" request #1 "Release L0003" with the purple `Mcp` chip, "ai-assistant: SPT-02 failed L0006
  only; L0003 measured 1006 there, inside control limits." and Approve / Reject. No "Simulate AI request"
  button. Sidebar badges: Holds 3, Tools & SPC 1.
- `task-07-history-manual-hold.png`: L0005 history: Created (op.lim, Web) and Hold at step 10 by
  `ai-assistant` with the `Mcp` chip and the reason as comment.
- `task-07-history-approved.png`: L0003 history: the seeded runs (SPT-02 track-out by SPT-02, `Equipment`
  chip), Hold by system (containment, names L0006), "AI request" by ai-assistant (`Mcp`, "Asked to release;
  waiting for an engineer"), Release by eng.tan "Approved AI request #1". Status Waiting at 30.

**Afterwards**: `MiniMes` dropped and seeded fresh by starting and stopping the app once:
```
Successfully dropped database 'MiniMes'.
App answers 200
App stopped
Lots Messages Requests Blocked Versions
5    12       0        0       6
```
No app, Edge or Node process of mine left running; port 5080 free.

### Fix round 1 (after the tester's 868 tests and the review)

What changed:
1. **Q34 bug (failing tester test):** a manual hold saved at the exact time of a Fail was listed as a hold
   the Fail caused. The holds query now also requires user `system` and source `System` (R5, R7).
2. **Completed lots to review** are now newest first (by the time the lot completed), before the cap of 50.
   New test.
3. **Explain file:** the C# mechanics section (attributes, `[Description]`, reflection, input schema,
   return value as text block, constructor injection vs static), two table rows, the interview question.
4. **Nits:** Holds subtitle (screenshot retaken); review notes (dependency note, `Origin`/DNS rebinding,
   the alarm-hold limit); no `!` in the excursion and running-lot queries (filter on the machine id); `UnitOf`
   method with a plain `if`; "R8" dropped from a read method's comment; the hints wording; clear messages for
   a missing lot number or machine code (`McpInput`) and a null action. Not done: loading qualifications only
   for `get_equipment_status`. It needs a second service method or a flag, for one small join over a few
   rows, so I kept one `GetMachineAsync`.
5. No existing test was changed in this round. My own `McpToolsTests` got 10 new test cases.

**First run after the fix**: two of the tester's cases failed, because my first version answered a blank
action with a new message. I changed the code (not the test) to keep the tester's expected text
`"'' is not a decision. Choose Release, Rework or Scrap."`:
```
Failed MiniMes.Tests.McpRequestDispositionTests.R10_RequestDisposition_OtherAction_IsRefused_AndNothingIsSaved(action: "   ")
Expected: "'   ' is not a decision. Choose Release, "···
Actual:   "Choose Release, Rework or Scrap."
Failed!  - Failed:     2, Passed:   111, Skipped:     0, Total:   113
```
then
```
> dotnet test MiniMes.slnx --no-build --filter "FullyQualifiedName~Mcp"
Passed!  - Failed:     0, Passed:   113, Skipped:     0, Total:   113, Duration: 1 m 5 s
```

**Final build and full test suite**
```
> dotnet build MiniMes.slnx
Build succeeded.
    0 Warning(s)
    0 Error(s)
> dotnet test MiniMes.slnx --no-build
Passed!  - Failed:     0, Passed:   878, Skipped:     0, Total:   878, Duration: 3 m 4 s - MiniMes.Tests.dll (net10.0)
> dotnet ef migrations has-pending-model-changes --no-build --project src/MiniMes.Web
No changes have been made to the model since the last migration.
```
Totals: 730 before this task, minus 1 deleted, plus 72 of mine (36 MCP tools, 21 role, 11 domain, 4 service)
plus 77 by the tester = 878.

**Final re-check** (the tester added 39 more cases in `McpInputAndExcursionEdgeTests.cs`; its earlier
failing Q34 test passes unchanged). The tester ran the Task 07 classes three times in a row (188 of 188
each time) and its browser and raw JSON-RPC check (27 of 27). Full build and test run again by the
coordinator just before the commit:
```
> dotnet build MiniMes.slnx
    0 Error(s)
> dotnet test MiniMes.slnx --no-build
Passed!  - Failed:     0, Passed:   917, Skipped:     0, Total:   917, Duration: 4 m 50 s - MiniMes.Tests.dll (net10.0)
```

**Live check rerun** (fresh `MiniMes`; it now also checks the Holds subtitle): all 13 lines PASS, the same
as above. Then `MiniMes` was dropped and seeded fresh again: `5 12 0 0 6` (lots, machine messages,
requests, blocked machines, recipe versions). Port 5080 is free, and `dotnet build-server shutdown` was run.

**For the owner (not done by me)**, in Claude Code with the app running:
```
claude mcp add --transport http minimes http://localhost:5080/mcp
```
(check `claude mcp add --help` for the scope first). Then ask "Which lots are on hold?", "Is SPT-02 the
problem?" (after demo step 4; the answer should use SPC, excursions and equipment status), and "Release
L0003" (it must only create a pending request; check Holds and L0003's history for source `Mcp`). Optionally
run the prompt `investigate_hold` for L0003. Also the full demo flow with Wi-Fi off (the MCP server needs no
internet; only the AI client does).
