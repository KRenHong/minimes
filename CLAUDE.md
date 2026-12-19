# CLAUDE.md — Mini MES

## Context

This is a learning and interview demo: a small Manufacturing Execution System (MES) for an
invented RF-filter (BAW) wafer line, built in C# / .NET 10. The owner is an experienced
PHP/Laravel (DDD) backend developer who is new to C# and .NET. He must be able to explain
**every line** of this code in a job interview. Optimise for clarity, not cleverness.

The full specification is in `PLAN.md`. The UI and behaviour reference is
`docs/ui-prototype.dc.html` (a clickable prototype; its JavaScript is a behaviour reference
only, not an architecture to copy).

## How to work

- Do **one task from PLAN.md at a time**, only the task you were asked to do.
- Before writing code, list the files you will create or change, in one short message.
- After the task, run the task's check commands and paste the real output. Never claim
  something works without running it.
- If a check fails, fix the cause. Never weaken, skip or delete a test to make it pass.
  If you cannot fix it, stop and report what failed and what you tried.
- End every task by writing `docs/explain/task-NN.md` (see "Explain files" below) and making
  **one git commit**: `Task NN: <summary>`.
- Ask before: installing anything on the machine, running a command with `sudo` or admin
  rights, deleting files outside this repo, dropping a database, or force-pushing.

## Code style rules

- Plain, readable C#. No MediatR, AutoMapper, generic repositories over EF Core, CQRS
  frameworks, or custom base classes "for later". A small `LotService` calling the domain
  is the whole application layer.
- Business rules live on the domain entities (`Lot.TrackIn`, `Lot.TrackOut`, ...) and are
  unit-tested without a database.
- One class per file. File name = class name.
- Comments explain **why**, not what. Every business rule in code carries its rule ID from
  PLAN.md in a comment, e.g. `// R2: a lot can only be tracked in at its current step`.
- Use `decimal` for measurements and limits, never `double`.
- Store timestamps as UTC `DateTime`; convert to local time only when displaying.
- Nullable reference types stay enabled. Fix warnings; do not suppress them.
- Async all the way for EF Core calls in pages, services and MCP tools.

## Versions and packages

- Target `net10.0`. EF Core packages pinned to **10.0.x** (EF Core 11 requires .NET 11).
- For any other package (MCP SDK, Sentry, OpenTelemetry): use the latest **stable** version
  that supports net10.0. Check the installed package's API (or official docs) before using a
  method name; do not guess APIs.
- No CDN links. Every CSS/JS file (Tabler) is served from `wwwroot/lib/`. The core app must
  work with no internet connection.

## Secrets

- Never commit secrets. Sentry DSN and Grafana Cloud OTLP token go in
  `dotnet user-secrets` (or environment variables), never in `appsettings*.json`.
- The local SQL Server dev password may live in `docker-compose.yml` and
  `appsettings.Development.json` (it is a throwaway local password).

## Explain files (very important)

For every task, write `docs/explain/task-NN.md` with:

1. **What was built**: one short paragraph.
2. **File by file**: for each new or changed file, 2–5 bullets on what it does and why it is
   shaped that way.
3. **Laravel comparison**: map each new .NET concept to its closest Laravel equivalent
   (e.g. DbContext ≈ connection + query builder + unit of work; Razor Page ≈ controller +
   Blade view; `AddScoped` ≈ binding resolved per request; LINQ ≈ Collections; migrations
   generated from the model vs hand-written in Laravel).
4. **Interview questions**: 3 questions an interviewer might ask about this task, with short
   answers.
5. **Check output**: the commands you ran and their real output (trimmed).

Keep the language plain and direct.

## Do not

- Do not add features that are not in PLAN.md.
- Do not reformat or rewrite files unrelated to the current task.
- Do not use real company names anywhere. All names are invented.
