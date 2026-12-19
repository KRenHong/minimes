# Task 00 — Environment and empty solution

## 1. What was built

The machine now has the tools the project needs (.NET 10 SDK, `dotnet-ef` 10.0.x, `sqlcmd`),
and LocalDB is confirmed to start. The repo has an empty solution, `MiniMes.slnx`, with two
projects: `src/MiniMes.Web` (ASP.NET Core Razor Pages, from the template) and
`tests/MiniMes.Tests` (xUnit), which references the web project. The app runs on
`http://localhost:5080`. It uses Tabler for styling, served from `wwwroot/lib/tabler/`, so
nothing comes from a CDN. No MES code yet: that starts in Task 01.

### Environment found

| Item | Value |
|---|---|
| OS | Windows 11 Education 10.0.26300, 64-bit |
| CPU | AMD Ryzen 7 3750H, x64, 4 cores / 8 threads |
| RAM | 7.4 GB (0.8 GB free at check time) |
| .NET SDK | 6.0.302 was present → installed **10.0.405** (`winget install --id Microsoft.DotNet.SDK.10 --exact`) |
| git | 2.35.1 (present) |
| node | v24.15.0 (present, for MCP Inspector in Task 07) |
| dotnet-ef | missing → installed **10.0.16** (`dotnet tool install --global dotnet-ef --version "10.0.*"`) |
| sqlcmd | missing → installed go-sqlcmd **1.10.0** (`winget install --id Microsoft.Sqlcmd --exact`) |
| Database | LocalDB `MSSQLLocalDB`, SQL Server 2019 Express 15.0.4153.1 (present) |

**RAM is under 8 GB.** Close browsers with many tabs, IDEs and other heavy apps during the demo.

**sqlcmd and LocalDB.** go-sqlcmd (the version winget installs) cannot resolve the
`(localdb)\MSSQLLocalDB` name. It can connect through the instance's named pipe instead.
LocalDB stops itself when idle and gets a new pipe name on each start, so start it first and
read the pipe name:

```powershell
sqllocaldb start MSSQLLocalDB
$line = sqllocaldb info MSSQLLocalDB | Where-Object { $_ -like 'Instance pipe name:*' }
$pipe = $line.Substring($line.IndexOf('np:'))
sqlcmd -S $pipe -E -Q "SELECT @@VERSION"
```

This only affects the command-line tool. The app connects with `Microsoft.Data.SqlClient`,
which understands `(localdb)\MSSQLLocalDB` directly.

## 2. File by file

**`MiniMes.slnx`**
- The solution file in the new XML format (`.slnx`), the default in the .NET 10 SDK.
- It lists the two projects in `/src/` and `/tests/` folders. Much shorter than the old
  `.sln` format, with no GUIDs, so it is easy to read in a diff.

**`src/MiniMes.Web/MiniMes.Web.csproj`** (template, unchanged)
- `Sdk="Microsoft.NET.Sdk.Web"` brings in ASP.NET Core; no extra packages needed yet.
- `net10.0` target, `Nullable` enabled (required by CLAUDE.md), `ImplicitUsings` enabled
  (common `using` lines such as `System.Linq` are added automatically).

**`src/MiniMes.Web/Program.cs`** (template, one change)
- The whole app setup in one file: register services (`AddRazorPages`), build the app,
  then add middleware in order (error page, routing, static files, Razor Pages).
- **Removed `app.UseHttpsRedirection()`**. The demo runs only on plain HTTP at
  `localhost:5080`. With no HTTPS port configured, that middleware would only log a warning
  on every start. A comment in the code says why.

**`src/MiniMes.Web/Properties/launchSettings.json`** (changed)
- Only used for local development (`dotnet run`, Visual Studio, Rider). It is not
  deployed.
- One `http` profile on `http://localhost:5080`, as fixed in PLAN.md. The template's
  `https` profile and random port were removed so there is exactly one URL to remember.

**`src/MiniMes.Web/Pages/Shared/_Layout.cshtml`** (two lines changed)
- The shared page wrapper (header, footer, `@RenderBody()` for the page content).
- The Bootstrap CSS and JS links now point to `~/lib/tabler/css/tabler.min.css` and
  `~/lib/tabler/js/tabler.min.js`. Tabler is built on Bootstrap 5: its CSS includes
  Bootstrap's classes and its JS includes Bootstrap's components, so the template markup
  still works. The real MES layout (sidebar, role switch) comes in Task 03.

**`src/MiniMes.Web/wwwroot/lib/tabler/`** (new)
- `css/tabler.min.css` and `js/tabler.min.js` from `@tabler/core` **1.8.4** (latest stable,
  MIT). Copied from the npm package's `dist/` folder. Source maps were left out.
- Checked: the CSS has no `@import` or remote `url(...)`, so the page works with no
  internet connection. Each file starts with Tabler's MIT license banner.

**`src/MiniMes.Web/wwwroot/lib/bootstrap/`** (deleted)
- The template's own Bootstrap copy. Tabler replaces it, so keeping it would leave dead
  files to explain. jQuery and jquery-validation stay: the template's
  `_ValidationScriptsPartial` uses them for client-side form validation.

**Other template files** (unchanged): `Pages/Index`, `Privacy`, `Error`,
`_ViewImports`, `_ViewStart`, `_Layout.cshtml.css`, `wwwroot/css/site.css`,
`wwwroot/js/site.js`, `appsettings*.json`. They will be replaced or changed in later tasks.

**`tests/MiniMes.Tests/MiniMes.Tests.csproj`** (template + project reference)
- xUnit 2.9.3 with the VSTest runner (`Microsoft.NET.Test.Sdk`, `xunit.runner.visualstudio`)
  and `coverlet.collector` for coverage.
- `<ProjectReference>` to `MiniMes.Web`, so tests can use the domain classes directly
  (Task 02).
- `UnitTest1.cs` is the template's empty test. It stays until Task 02 so `dotnet test` has
  something to run, and Task 02 replaces it with `LotRulesTests`.

**`.gitignore`** (from the first commit): ignores `bin/`, `obj/`, IDE folders, user files,
`TestResults/`, and `.env` / secret files.

## 3. Laravel comparison

| .NET | Closest Laravel idea |
|---|---|
| .NET SDK (`dotnet` CLI) | PHP + Composer + `artisan` in one tool |
| Solution (`.slnx`) | No direct equivalent; like a workspace or monorepo file listing several Composer packages |
| Project (`.csproj`) | `composer.json` for one package: target version, dependencies |
| NuGet package | Composer package |
| `dotnet tool install --global dotnet-ef` | `composer global require ...` for a CLI tool |
| `dotnet new webapp` | `laravel new` / `composer create-project` |
| `Program.cs` (services + middleware) | `bootstrap/app.php` + service providers + the HTTP kernel's middleware list |
| `builder.Services.AddRazorPages()` | Registering a service provider |
| Razor Page (`.cshtml` + `.cshtml.cs`) | A Blade view plus a small single-action controller |
| `_Layout.cshtml` + `@RenderBody()` | `layouts/app.blade.php` + `@yield('content')` |
| `wwwroot/` | `public/` |
| `launchSettings.json` | The host/port you pass to `php artisan serve`, saved per project |
| `appsettings.json` / `appsettings.Development.json` | `config/*.php` + `.env` per environment |
| xUnit test project | `tests/` folder with PHPUnit, but as a separate project that references the app |
| LocalDB | A local MySQL/Postgres install for dev, but started on demand and managed by Windows |

## 4. Interview questions

**Q: Why is the test project separate from the web project?**
A: In .NET each project compiles to its own assembly (DLL). Keeping tests separate means
test code and test packages (xUnit) never ship with the app. The test project references
the web project to call its classes.

**Q: What is the difference between the .NET SDK and the runtime, and why does
`net10.0` matter?**
A: The SDK has the compiler and the `dotnet` CLI, used to build. The runtime only runs
compiled apps. `net10.0` is the target framework: the API set the code is compiled against
and the runtime version it needs. EF Core 10 requires `net10.0`, which is why the SDK had to
be upgraded from 6.0.

**Q: How do you make sure the demo works without internet?**
A: No CDN links. Tabler's CSS/JS live in `wwwroot/lib/tabler/` and are served by
`MapStaticAssets()`. The database is LocalDB on the same machine. I checked that every
`src`/`href` on the page points to `localhost`, and that the Tabler CSS has no `@import` or
remote `url()`.

## 5. Check output

```
> dotnet --list-sdks
6.0.302 [C:\Program Files\dotnet\sdk]
10.0.405 [C:\Program Files\dotnet\sdk]

> dotnet ef --version
Entity Framework Core .NET Command-line Tools
10.0.16

> sqlcmd -S np:\\.\pipe\LOCALDB#5565207E\tsql\query -E -Q "SELECT @@VERSION"
Microsoft SQL Server 2019 (RTM-CU12) (KB5004524) - 15.0.4153.1 (X64)
	Jul 19 2021 15:37:34
	Copyright (C) 2019 Microsoft Corporation
	Express Edition (64-bit) on Windows 10 Education 10.0 <X64> (Build 26300: )
(1 row affected)

> sqlcmd -S "(localdb)\MSSQLLocalDB" -E -Q "SELECT @@VERSION"
no named pipe instance matching 'MSSQLLOCALDB' returned from host '(localdb)'
(go-sqlcmd limitation, see section 1; the named-pipe form above works)

> dotnet build
  MiniMes.Web -> ...\src\MiniMes.Web\bin\Debug\net10.0\MiniMes.Web.dll
  MiniMes.Tests -> ...\tests\MiniMes.Tests\bin\Debug\net10.0\MiniMes.Tests.dll
Build succeeded.
    0 Warning(s)
    0 Error(s)

> dotnet test
Passed!  - Failed:     0, Passed:     1, Skipped:     0, Total:     1, Duration: 17 ms - MiniMes.Tests.dll (net10.0)

> dotnet run --project src/MiniMes.Web
Using launch settings from src\MiniMes.Web\Properties\launchSettings.json...
info: Microsoft.Hosting.Lifetime[14]
      Now listening on: http://localhost:5080
info: Microsoft.Hosting.Lifetime[0]
      Hosting environment: Development

> GET http://localhost:5080/  -> 200   (title "Home page - MiniMes.Web")
Assets linked by the page, all local:
/lib/tabler/css/tabler.min.css                200  772,348 bytes
/lib/tabler/js/tabler.min.js                  200  209,321 bytes
/lib/jquery/dist/jquery.min.js                200  87,533 bytes
/css/site.css                                 200  667 bytes
/MiniMes.Web.styles.css                       200  1,109 bytes
/lib/bootstrap/dist/css/bootstrap.min.css     404  (removed, no longer referenced)
Served CSS starts with: /*! * Tabler v1.8.4 (https://tabler.io) ...
```

A headless Edge screenshot of `http://localhost:5080/` shows the template page with Tabler
styling (Tabler's grey page background, link colour and type scale).

**Not yet done by Claude: the Wi-Fi-off run.** Claude did not switch off the network. The
offline evidence above is that every resource loads from `localhost`. To confirm by hand:
turn Wi-Fi off, run `dotnet run --project src/MiniMes.Web`, open `http://localhost:5080`
and check the page looks the same.
