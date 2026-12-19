# Runs one SQL query against LocalDB and prints the result.
#
#   powershell -ExecutionPolicy Bypass -File .\scripts\sql.ps1 "SELECT * FROM Lots"
#   powershell -ExecutionPolicy Bypass -File .\scripts\sql.ps1 "SELECT DB_NAME()" -Database MiniMes_Tests
#
# Use single quotes for text inside the query. The exit code is not 0 when the query fails.

param(
    [Parameter(Mandatory = $true)]
    [string]$Query,

    [string]$Database = 'MiniMes'
)

$ErrorActionPreference = 'Stop'

# sqlcmd cannot open "(localdb)\MSSQLLocalDB" by name. It needs the named pipe, and LocalDB gets
# a new pipe name every time it starts, so start it and read the name on every call.
sqllocaldb start MSSQLLocalDB | Out-Null
$pipeLine = sqllocaldb info MSSQLLocalDB | Where-Object { $_ -like 'Instance pipe name:*np:*' }
if (-not $pipeLine) {
    Write-Output 'LocalDB did not start, or it reported no pipe name. Run: sqllocaldb info MSSQLLocalDB'
    exit 1
}
$pipe = $pipeLine.Substring($pipeLine.IndexOf('np:'))

# A terminal opened before sqlcmd was installed does not have it on the PATH yet.
$sqlcmd = 'sqlcmd'
if (-not (Get-Command $sqlcmd -ErrorAction SilentlyContinue)) {
    $sqlcmd = 'C:\Program Files\SqlCmd\sqlcmd.exe'
}

# -E: Windows login. -b: a SQL error gives a non-zero exit code. -W: no padding after columns.
& $sqlcmd -S $pipe -E -d $Database -b -W -Q $Query
exit $LASTEXITCODE
