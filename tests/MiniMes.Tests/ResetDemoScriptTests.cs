using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace MiniMes.Tests;

// Tester, Task 08: scripts/reset-demo.ps1 (execution plan Task 08 step 1, Q19, Q29).
//
// The script is run by Windows PowerShell 5.1 exactly as the README says, but with a FAKE "dotnet":
// the child process gets a PATH that contains only a temporary folder with a dotnet.cmd and the
// Windows folders. The real dotnet cannot be found, so no test here can ever drop a database. The
// fake writes its arguments and the environment it sees to calls.txt. For "ef dbcontext info" it
// prints info.txt, which by default holds the real answer of that command on this project
// (captured from "dotnet ef dbcontext info --json --prefix-output ...": "info:" build lines, then
// the JSON on "data:" lines).
//
// Expected behaviour (execution plan Task 08, Q19, the task's checks, README "Reset the demo"):
// - refuse (exit 1, RESET FAILED, nothing dropped) while the app runs (port 5080, or a MiniMes.Web
//   process on any port), or when that cannot be checked;
// - refuse when an environment variable would replace the Mes connection string (Q19), or when
//   dotnet ef says it would use any database other than MiniMes on (localdb)\MSSQLLocalDB, or says
//   nothing, or fails; refuse when dotnet is missing;
// - otherwise: ask (dbcontext info), drop --force, update; all with --project <repo>\src\MiniMes.Web
//   and the app arguments "-- --environment Development", from any folder;
// - a failing drop or update stops the script with exit 1;
// - the caller's ASPNETCORE_ENVIRONMENT and Logging__LogLevel__Default are the same afterwards.
public class ResetDemoScriptTests : IDisposable
{
    private const string WindowsPowerShell = @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe";
    private const string AppArguments = " -- --environment Development";

    // The real output of "dotnet ef dbcontext info --json --prefix-output" for this project.
    private static readonly string[] RealInfo =
    [
        "info:    Build started...",
        "info:    Build succeeded.",
        "data:    {",
        "data:      \"type\": \"MiniMes.Web.Data.MesDbContext\",",
        "data:      \"providerName\": \"Microsoft.EntityFrameworkCore.SqlServer\",",
        "data:      \"databaseName\": \"MiniMes\",",
        "data:      \"dataSource\": \"(localdb)\\\\MSSQLLocalDB\",",
        "data:      \"options\": \"EngineType=SqlServer\"",
        "data:    }"
    ];

    private readonly string _fakeFolder = Path.Combine(Path.GetTempPath(), "minimes-reset-test-" + Guid.NewGuid().ToString("N"));
    private readonly string _repoRoot = FindRepoRoot();

    public ResetDemoScriptTests()
    {
        Directory.CreateDirectory(_fakeFolder);
    }

    public void Dispose()
    {
        Directory.Delete(_fakeFolder, recursive: true);
    }

    private string ScriptPath => Path.Combine(_repoRoot, "scripts", "reset-demo.ps1");

    private string WebProject => Path.Combine(_repoRoot, "src", "MiniMes.Web");

    private string CallsFile => Path.Combine(_fakeFolder, "calls.txt");

    // ------------------------------------------------------------------ the app must be stopped

    // Q19: while the app runs on 5080 the script must refuse, say why, and call nothing.
    [Fact]
    public void Q19_ResetScript_WhileSomethingListensOn5080_RefusesWithExit1_AndCallsNoDotnet()
    {
        WriteFakeDotnet();
        var listener = new TcpListener(IPAddress.Loopback, 5080);
        listener.Start();
        try
        {
            var run = RunFile(_repoRoot, new Dictionary<string, string?>());

            Assert.Equal(1, run.ExitCode);
            Assert.Contains("RESET FAILED", run.Output);
            Assert.Contains("port 5080", run.Output);
            Assert.Contains("Nothing was changed", run.Output);
            Assert.False(File.Exists(CallsFile), "dotnet was called although the port was in use:\n" + ReadCalls());
        }
        finally
        {
            listener.Stop();
        }
    }

    // Q19: a process named MiniMes.Web on another port also counts as "the app runs". The process
    // here is a copy of Windows' ping.exe named MiniMes.Web.exe, so nothing of the app starts.
    [Fact]
    public void Q19_ResetScript_WhileAMiniMesWebProcessRunsOnAnotherPort_RefusesWithExit1_AndCallsNoDotnet()
    {
        WriteFakeDotnet();
        var standIn = Path.Combine(_fakeFolder, "MiniMes.Web.exe");
        File.Copy(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "PING.EXE"), standIn);
        using var app = Process.Start(new ProcessStartInfo(standIn, "-n 120 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })
            ?? throw new InvalidOperationException("The stand-in MiniMes.Web.exe did not start.");
        try
        {
            var run = RunFile(_repoRoot, new Dictionary<string, string?>());

            Assert.Equal(1, run.ExitCode);
            Assert.Contains("RESET FAILED", run.Output);
            Assert.Contains("MiniMes.Web is running", run.Output);
            Assert.False(File.Exists(CallsFile), "dotnet was called although MiniMes.Web was running:\n" + ReadCalls());
        }
        finally
        {
            app.Kill();
            app.WaitForExit();
        }
    }

    // Q19, fail closed: when Windows cannot list the listening ports or the processes (simulated by a
    // function of the same name that writes a non-terminating error, as a cmdlet would), the script
    // must refuse instead of assuming that nothing runs.
    [Theory]
    [InlineData("function Get-NetTCPConnection { [CmdletBinding()] param([string]$State) Write-Error 'Access denied (simulated).' }")]
    [InlineData("function Get-Process { [CmdletBinding()] param([int]$Id) Write-Error 'Access denied (simulated).' }")]
    public void Q19_ResetScript_WhenTheAppCheckFails_RefusesWithExit1_AndCallsNoDotnet(string failingCmdlet)
    {
        WriteFakeDotnet();

        var run = RunInSameSession(_repoRoot, failingCmdlet);

        Assert.False(File.Exists(CallsFile), "dotnet was called although the app check failed:\n" + ReadCalls());
        Assert.Equal(1, run.ExitCode);
        Assert.Contains("RESET FAILED", run.Output);
        Assert.Contains("Access denied (simulated).", run.Output);
    }

    // ------------------------------------------------------------------ only MiniMes (Q19)

    // Every environment variable that .NET configuration turns into ConnectionStrings:Mes (and that would
    // win over appsettings.Development.json) makes the script refuse before any dotnet call: the "__"
    // form, the ":" form and the "<prefix>CONNSTR_" forms, in any case (Windows names ignore case).
    [Theory]
    [InlineData("ConnectionStrings__Mes")]
    [InlineData("ConnectionStrings:Mes")]
    [InlineData("SQLCONNSTR_Mes")]
    [InlineData("SQLAZURECONNSTR_Mes")]
    [InlineData("MYSQLCONNSTR_Mes")]
    [InlineData("CUSTOMCONNSTR_Mes")]
    [InlineData("POSTGRESQLCONNSTR_Mes")]
    [InlineData("connectionstrings__mes")]
    [InlineData("CONNECTIONSTRINGS:MES")]
    [InlineData("sqlconnstr_mes")]
    [InlineData("CustomConnStr_MES")]
    public void Q19_ResetScript_WhenAnEnvironmentVariableOverridesTheMesConnection_RefusesWithExit1_AndCallsNoDotnet(string variable)
    {
        WriteFakeDotnet();

        var run = RunFile(_repoRoot, new Dictionary<string, string?>
        {
            [variable] = @"Server=(localdb)\MSSQLLocalDB;Database=MiniMes_QueryPlan;Trusted_Connection=True"
        });

        Assert.False(File.Exists(CallsFile),
            $"With {variable} set, the script went on and called dotnet ef:\n" + ReadCalls());
        Assert.Equal(1, run.ExitCode);
        Assert.Contains("RESET FAILED", run.Output);
        Assert.Contains("Nothing was changed", run.Output);
    }

    // dotnet ef names another database or another server: refused after the question, nothing dropped.
    [Theory]
    [InlineData("MiniMes_QueryPlan", @"(localdb)\\MSSQLLocalDB")]
    [InlineData("MiniMes_Tests", @"(localdb)\\MSSQLLocalDB")]
    [InlineData("master", @"(localdb)\\MSSQLLocalDB")]
    [InlineData("", @"(localdb)\\MSSQLLocalDB")]
    [InlineData("MiniMes", @".\\SQLEXPRESS")]
    [InlineData("MiniMes", @"(localdb)\\OtherInstance")]
    [InlineData("MiniMes", "")]
    public void Q19_ResetScript_WhenDotnetEfWouldUseAnotherDatabaseOrServer_RefusesWithExit1_AndDropsNothing(string database, string server)
    {
        WriteFakeDotnet(info: InfoFor(database, server));

        var run = RunFile(_repoRoot, new Dictionary<string, string?>());

        var calls = ReadCallLines();
        Assert.True(calls.Count == 1, $"Expected only the dbcontext info call, got:\n{ReadCalls()}");
        Assert.StartsWith("ARGS=ef dbcontext info", calls[0].Args);
        Assert.Equal(1, run.ExitCode);
        Assert.Contains("RESET FAILED", run.Output);
        Assert.Contains("Nothing was changed", run.Output);
    }

    // dotnet ef answers without "data:" lines, or with broken JSON: refused, nothing dropped.
    [Theory]
    [InlineData("noData")]
    [InlineData("brokenJson")]
    [InlineData("empty")]
    public void Q19_ResetScript_WhenDotnetEfDoesNotSayWhichDatabase_RefusesWithExit1_AndDropsNothing(string answer)
    {
        string[] info = answer switch
        {
            "noData" => ["info:    Build started...", "info:    Build succeeded."],
            "brokenJson" => ["info:    Build succeeded.", "data:    {", "data:      \"databaseName\": \"MiniMes\","],
            _ => []
        };
        WriteFakeDotnet(info: info);

        var run = RunFile(_repoRoot, new Dictionary<string, string?>());

        var calls = ReadCallLines();
        Assert.True(calls.Count == 1, $"Expected only the dbcontext info call, got:\n{ReadCalls()}");
        Assert.Equal(1, run.ExitCode);
        Assert.Contains("RESET FAILED", run.Output);
    }

    // dotnet ef dbcontext info itself fails (e.g. build error): refused, nothing dropped.
    [Fact]
    public void Q19_ResetScript_WhenDotnetEfInfoFails_RefusesWithExit1_AndDropsNothing()
    {
        WriteFakeDotnet(infoExit: 2);

        var run = RunFile(_repoRoot, new Dictionary<string, string?>());

        Assert.Single(ReadCallLines());
        Assert.Equal(1, run.ExitCode);
        Assert.Contains("RESET FAILED", run.Output);
    }

    // No dotnet on the PATH at all: a clear refusal, exit 1.
    [Fact]
    public void Task08_ResetScript_WhenDotnetIsMissing_RefusesWithExit1()
    {
        // No fake written: the child's PATH has no dotnet.
        var run = RunFile(_repoRoot, new Dictionary<string, string?>());

        Assert.Equal(1, run.ExitCode);
        Assert.Contains("RESET FAILED", run.Output);
        Assert.Contains("dotnet", run.Output);
    }

    // ------------------------------------------------------------------ the normal run

    // Task 08 step 1: ask, drop, update the web project with "-- --environment Development", from the
    // repo root or any other folder; exit 0; the caller's settings stay as they were.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Task08_ResetScript_Success_AsksThenDropsThenUpdates_InDevelopment_FromAnyFolder_AndKeepsCallerSettings(bool fromRepoRoot)
    {
        WriteFakeDotnet();
        var folder = fromRepoRoot ? _repoRoot : _fakeFolder;

        var run = RunInSameSession(folder, "$env:ASPNETCORE_ENVIRONMENT = 'Production'; $env:Logging__LogLevel__Default = 'Error'");

        Assert.Equal(0, run.ExitCode);
        Assert.Contains("AFTER exit=0 env=[True:Production] log=[True:Error]", run.Output);
        Assert.Contains(@"MiniMes on (localdb)\MSSQLLocalDB", run.Output);
        AssertInfoDropUpdate(ReadCallLines());
    }

    // Same, when the caller had neither variable: afterwards they still do not exist.
    [Fact]
    public void Task08_ResetScript_Success_WhenCallerHadNoSettings_LeavesNoneBehind()
    {
        WriteFakeDotnet();

        var run = RunInSameSession(_repoRoot, "Remove-Item Env:ASPNETCORE_ENVIRONMENT, Env:Logging__LogLevel__Default -ErrorAction SilentlyContinue");

        Assert.Equal(0, run.ExitCode);
        Assert.Contains("AFTER exit=0 env=[False:] log=[False:]", run.Output);
        AssertInfoDropUpdate(ReadCallLines());
    }

    // DOTNET_ENVIRONMENT=Production in the terminal: every dotnet ef call still carries
    // "--environment Development" (the command line wins), and the variable is left as it was.
    [Fact]
    public void Task08_ResetScript_WithDotnetEnvironmentProduction_StillPassesDevelopment_AndLeavesTheVariable()
    {
        WriteFakeDotnet();

        var run = RunInSameSession(_repoRoot, "$env:DOTNET_ENVIRONMENT = 'Production'");

        Assert.Equal(0, run.ExitCode);
        Assert.Contains("DOTNET_ENVIRONMENT=[Production]", run.Output);
        var calls = ReadCallLines();
        AssertInfoDropUpdate(calls);
        Assert.All(calls, call => Assert.Contains("DOTNETENV=Production", call.Environment));
    }

    // A failed drop stops the script: exit 1, a clear message, no update, caller's settings kept.
    [Fact]
    public void Task08_ResetScript_WhenDropFails_ExitsWith1_DoesNotUpdate_AndKeepsCallerSettings()
    {
        WriteFakeDotnet(dropExit: 3);

        var run = RunInSameSession(_repoRoot, "$env:ASPNETCORE_ENVIRONMENT = 'Production'; $env:Logging__LogLevel__Default = 'Error'");

        Assert.Contains("RESET FAILED", run.Output);
        Assert.Contains("AFTER exit=1 env=[True:Production] log=[True:Error]", run.Output);
        Assert.Equal(1, run.ExitCode);
        var calls = ReadCallLines();
        Assert.Equal(2, calls.Count);
        Assert.StartsWith("ARGS=ef dbcontext info", calls[0].Args);
        Assert.StartsWith("ARGS=ef database drop", calls[1].Args);
    }

    // A failed update also gives exit 1 (the -File form, as the README runs it).
    [Fact]
    public void Task08_ResetScript_WhenUpdateFails_ExitsWith1WithAMessage()
    {
        WriteFakeDotnet(updateExit: 4);

        var run = RunFile(_repoRoot, new Dictionary<string, string?>());

        Assert.Equal(1, run.ExitCode);
        Assert.Contains("RESET FAILED", run.Output);
        Assert.Equal(3, ReadCallLines().Count);
    }

    // ------------------------------------------------------------------ helpers

    private record ScriptRun(int ExitCode, string Output);

    private record DotnetCall(string Args, string Environment);

    // 1. ef dbcontext info --json, 2. ef database drop --force --no-build, 3. ef database update --no-build;
    // each for the web project, with the app arguments "-- --environment Development".
    private void AssertInfoDropUpdate(List<DotnetCall> calls)
    {
        Assert.True(calls.Count == 3, $"Expected info, drop, update, got:\n{ReadCalls()}");
        Assert.StartsWith("ARGS=ef dbcontext info", calls[0].Args);
        Assert.Contains("--json", calls[0].Args);
        Assert.StartsWith("ARGS=ef database drop", calls[1].Args);
        Assert.Contains("--force", calls[1].Args);
        Assert.Contains("--no-build", calls[1].Args);
        Assert.StartsWith("ARGS=ef database update", calls[2].Args);
        Assert.Contains("--no-build", calls[2].Args);
        Assert.All(calls, call =>
        {
            Assert.Contains("--project " + WebProject, call.Args);
            Assert.Contains(AppArguments, call.Args);
        });
    }

    // The JSON of dbcontext info with another database and server, as "data:" lines. The values are
    // written as JSON already escaped (a backslash is "\\").
    private static string[] InfoFor(string database, string server)
    {
        return RealInfo
            .Select(line => line.Contains("\"databaseName\"") ? $"data:      \"databaseName\": \"{database}\","
                : line.Contains("\"dataSource\"") ? $"data:      \"dataSource\": \"{server}\","
                : line)
            .ToArray();
    }

    // A .cmd that logs its call and answers: "ef dbcontext info" prints info.txt and exits with
    // infoExit; "ef database drop" exits with dropExit; anything else with updateExit. %3 is the third
    // argument ("info", "drop" or "update").
    private void WriteFakeDotnet(string[]? info = null, int infoExit = 0, int dropExit = 0, int updateExit = 0)
    {
        File.WriteAllLines(Path.Combine(_fakeFolder, "info.txt"), info ?? RealInfo);
        var lines = new[]
        {
            "@echo off",
            ">>\"%~dp0calls.txt\" echo ARGS=%*",
            ">>\"%~dp0calls.txt\" echo ENV=%ASPNETCORE_ENVIRONMENT%;DOTNETENV=%DOTNET_ENVIRONMENT%;LOG=%Logging__LogLevel__Default%",
            "if \"%3\"==\"info\" goto info",
            $"if \"%3\"==\"drop\" exit /b {dropExit}",
            $"exit /b {updateExit}",
            ":info",
            "type \"%~dp0info.txt\"",
            $"exit /b {infoExit}"
        };
        File.WriteAllLines(Path.Combine(_fakeFolder, "dotnet.cmd"), lines);
    }

    // powershell -ExecutionPolicy Bypass -File .\scripts\reset-demo.ps1 (the README command).
    private ScriptRun RunFile(string workingDirectory, Dictionary<string, string?> extraEnvironment)
    {
        return Run(workingDirectory, ["-File", ScriptPath], extraEnvironment);
    }

    // One PowerShell session: the caller's setup, the script with "&", then the exit code and whether
    // each variable exists and its value.
    private ScriptRun RunInSameSession(string workingDirectory, string callerSetup)
    {
        var command = callerSetup + "; & '" + ScriptPath + "'; $code = $LASTEXITCODE; " +
            "Write-Output (\"AFTER exit=$code env=[\" + (Test-Path Env:ASPNETCORE_ENVIRONMENT) + ':' + $env:ASPNETCORE_ENVIRONMENT + " +
            "\"] log=[\" + (Test-Path Env:Logging__LogLevel__Default) + ':' + $env:Logging__LogLevel__Default + ']' + " +
            "\" DOTNET_ENVIRONMENT=[\" + $env:DOTNET_ENVIRONMENT + ']'); exit $code";
        return Run(workingDirectory, ["-Command", command], new Dictionary<string, string?>());
    }

    private ScriptRun Run(string workingDirectory, string[] arguments, Dictionary<string, string?> extraEnvironment)
    {
        var start = new ProcessStartInfo(WindowsPowerShell)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-ExecutionPolicy");
        start.ArgumentList.Add("Bypass");
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        // Only the fake dotnet can be found: the real one is not on this PATH.
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        start.Environment["PATH"] = string.Join(';', _fakeFolder, Path.Combine(windows, "System32"), windows);
        var inherited = start.Environment.Keys
            .Where(name => name.Contains("CONNSTR_", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("ConnectionStrings", StringComparison.OrdinalIgnoreCase))
            .Concat(["ASPNETCORE_ENVIRONMENT", "DOTNET_ENVIRONMENT", "Logging__LogLevel__Default"])
            .ToList();
        foreach (var name in inherited)
        {
            start.Environment.Remove(name);
        }

        foreach (var (name, value) in extraEnvironment)
        {
            start.Environment[name] = value;
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("powershell.exe did not start.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(TimeSpan.FromSeconds(60)))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException("reset-demo.ps1 did not finish within 60 s.");
        }

        return new ScriptRun(process.ExitCode, output.Result + error.Result);
    }

    private string ReadCalls()
    {
        return File.Exists(CallsFile) ? File.ReadAllText(CallsFile) : "(no calls)";
    }

    private List<DotnetCall> ReadCallLines()
    {
        Assert.True(File.Exists(CallsFile), "The fake dotnet was never called.");
        var lines = File.ReadAllLines(CallsFile);
        var calls = new List<DotnetCall>();
        for (var i = 0; i + 1 < lines.Length; i += 2)
        {
            calls.Add(new DotnetCall(lines[i].Trim(), lines[i + 1].Trim()));
        }

        return calls;
    }

    private static string FindRepoRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "MiniMes.slnx")))
        {
            folder = folder.Parent;
        }

        return folder?.FullName ?? throw new InvalidOperationException("MiniMes.slnx not found above " + AppContext.BaseDirectory);
    }
}
