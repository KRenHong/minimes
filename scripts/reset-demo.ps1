# Resets the demo: drops the database MiniMes and creates it again, empty, with all migrations.
#
#   powershell -ExecutionPolicy Bypass -File .\scripts\reset-demo.ps1
#
# Stop the app first, run this script, then start the app again:
#
#   dotnet run --project src/MiniMes.Web
#
# The Laravel equivalent is "php artisan migrate:fresh --seed", with two differences:
# - This script does not seed. The app adds the demo data itself when it starts and finds an empty
#   database (Program.cs: MigrateAsync, then SeedData.SeedAsync). It uses the date of that start:
#   today, or yesterday before 09:00, so no seeded event lies in the future.
# - The simulated machine SPT-02 keeps its settings (next result, the run in progress) in the app's
#   memory, not in the database. Restarting the app is what resets the simulator.
#
# It only ever drops MiniMes on (localdb)\MSSQLLocalDB: before dropping, it asks EF Core which
# database it would use and refuses if that is any other one. It changes no setting of the terminal
# that runs it. Runs from any folder, on Windows PowerShell 5.1 or later.

# PowerShell does not stop when an external program such as dotnet fails. It only puts the
# program's exit code in $LASTEXITCODE, so the script checks that after every dotnet call.
function Exit-WithError([string]$Message) {
    Write-Host ''
    Write-Host "RESET FAILED: $Message" -ForegroundColor Red
    exit 1
}

$expectedDatabase = 'MiniMes'
$expectedServer = '(localdb)\MSSQLLocalDB'

# $PSScriptRoot is the folder this file is in (scripts\). The repo root is the folder above it.
$repoRoot = Split-Path -Parent $PSScriptRoot
$webProject = Join-Path $repoRoot 'src\MiniMes.Web'

# Arguments after "--" go to the app itself (WebApplication.CreateBuilder(args) in Program.cs), as
# command-line configuration. The command line wins over every other setting (ASP.NET Core docs,
# "Configuration": it has the highest priority), including the environment variables
# DOTNET_ENVIRONMENT and ASPNETCORE_ENVIRONMENT. So:
# - "--environment Development" makes the app read appsettings.Development.json, which holds the
#   MiniMes connection string, even if DOTNET_ENVIRONMENT (which beats ASPNETCORE_ENVIRONMENT) is
#   set to something else in this terminal.
# - "--Logging:LogLevel:Default=Warning" hides the SQL that EF Core logs at Information level,
#   so the screen shows dotnet ef's own lines and any warning or error.
# Neither touches an environment variable, so the caller's terminal stays as it was.
$appArguments = @('--', '--environment', 'Development', '--Logging:LogLevel:Default=Warning')

# 1. The app must be stopped: dropping the database under a running app breaks the demo in the
# middle (the drop disconnects everyone), and only a restart clears the simulator's memory. (A
# running app also locks its DLLs, so the build would fail if the code changed since it was built.)
# This check fails closed: if Windows cannot list the listening ports or the processes, the
# script refuses instead of assuming that nothing runs.
try {
    $listener = Get-NetTCPConnection -State Listen -ErrorAction Stop |
        Where-Object { $_.LocalPort -eq 5080 } | Select-Object -First 1
    $runningApp = Get-Process -ErrorAction Stop |
        Where-Object { $_.ProcessName -eq 'MiniMes.Web' } | Select-Object -First 1
}
catch {
    Exit-WithError ("Could not check whether the app is running: $($_.Exception.Message) " +
        'Nothing was changed.')
}
if ($listener) {
    $process = Get-Process -Id $listener.OwningProcess -ErrorAction SilentlyContinue
    $name = if ($process) { $process.ProcessName } else { 'unknown program' }
    Exit-WithError ("Something is listening on port 5080: $name (process $($listener.OwningProcess)). " +
        'Stop the app first (Ctrl+C in the window where it runs), then run this script again. Nothing was changed.')
}
if ($runningApp) {
    Exit-WithError ("MiniMes.Web is running (process $($runningApp.Id)), maybe on another port. " +
        'Stop it first, then run this script again. Nothing was changed.')
}

# 2. A quick check that needs no dotnet: environment variables that .NET turns into the setting
# ConnectionStrings:Mes, which would win over appsettings.Development.json. The "__" form, the ":"
# form, and the "<prefix>CONNSTR_Mes" form (SQLCONNSTR_, SQLAZURECONNSTR_, MYSQLCONNSTR_,
# CUSTOMCONNSTR_ and the other prefixes in the ASP.NET Core docs). -match ignores case, like
# Windows does for environment variable names.
$override = Get-ChildItem Env: |
    Where-Object { $_.Name -match '^(ConnectionStrings(__|:)Mes|[A-Za-z]+CONNSTR_Mes)$' } | Select-Object -First 1
if ($override) {
    Exit-WithError ("The environment variable $($override.Name) is set, so dotnet ef would use the database in it, " +
        "not $expectedDatabase. Remove it with: Remove-Item 'Env:$($override.Name)'  Nothing was changed.")
}

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Exit-WithError 'The dotnet command was not found. Install the .NET 10 SDK (see the README). Nothing was changed.'
}

# 3. Ask EF Core which database it would really use, with exactly the settings the drop will use.
# This is the real check: it covers every way of changing the connection string, not only the ones
# above. "dbcontext info" builds the project first, so the two calls after it can skip the build.
# --json --prefix-output marks each line of the answer with "data:", so the answer can be read
# apart from the build lines ("info:"). --no-color keeps colour codes out of those lines.
Write-Host "Check: which database would dotnet ef use? (dotnet ef builds the project first)" -ForegroundColor Cyan
$infoLines = dotnet ef dbcontext info --json --prefix-output --no-color --project $webProject @appArguments
$infoExitCode = $LASTEXITCODE
# The output was captured, so show the build lines (and any "error:" line) before deciding, also when
# the call failed: that is where the reason is, e.g. "Build failed.".
$infoLines | Where-Object { $_ -notlike 'data:*' } | ForEach-Object { Write-Host $_ }
if ($infoExitCode -ne 0) {
    Exit-WithError ("dotnet ef dbcontext info failed (exit code $infoExitCode). Read the lines above. " +
        'Is dotnet-ef 10.0.x installed (dotnet ef --version)? Nothing was changed.')
}

$json = ($infoLines | Where-Object { $_ -like 'data:*' } | ForEach-Object { $_.Substring(5) }) -join "`n"
$info = $null
if ($json.Trim()) {
    try {
        $info = $json | ConvertFrom-Json -ErrorAction Stop
    }
    catch {
        $info = $null
    }
}
if (-not $info) {
    Exit-WithError 'dotnet ef did not say which database it would use. Nothing was changed.'
}

# -ne ignores case, as SQL Server does for database and server names.
if ($info.databaseName -ne $expectedDatabase -or $info.dataSource -ne $expectedServer) {
    Exit-WithError ("dotnet ef would use the database '$($info.databaseName)' on '$($info.dataSource)', " +
        "not $expectedDatabase on $expectedServer. This script only resets $expectedDatabase. Nothing was changed.")
}
Write-Host "dotnet ef will use $($info.databaseName) on $($info.dataSource)."

# 4. Drop and create again. The project was built by the check above, hence --no-build.
Write-Host "Step 1 of 2: drop the database $($info.databaseName)." -ForegroundColor Cyan
dotnet ef database drop --force --no-build --project $webProject @appArguments
if ($LASTEXITCODE -ne 0) {
    Exit-WithError ("dotnet ef database drop failed (exit code $LASTEXITCODE). Read the lines above. " +
        'Is LocalDB running (sqllocaldb info MSSQLLocalDB)?')
}

Write-Host "Step 2 of 2: create $($info.databaseName) again and apply all migrations." -ForegroundColor Cyan
dotnet ef database update --no-build --project $webProject @appArguments
if ($LASTEXITCODE -ne 0) {
    Exit-WithError "dotnet ef database update failed (exit code $LASTEXITCODE). Read the lines above."
}

# Only reached when both steps succeeded: Exit-WithError ends the script.
Write-Host ''
Write-Host "Done. $($info.databaseName) on $($info.dataSource) is empty and has all migrations." -ForegroundColor Green
Write-Host 'Next, start the app from the repo root:'
Write-Host '    dotnet run --project src/MiniMes.Web'
Write-Host 'On startup it adds the demo data (lots L0001 to L0005) and the simulated machine starts fresh'
Write-Host '(next result Normal, no run in progress). Then open http://localhost:5080'
exit 0
