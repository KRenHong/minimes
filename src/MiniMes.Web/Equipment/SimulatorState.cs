namespace MiniMes.Web.Equipment;

// Everything the simulator keeps in memory: the next-result setting per machine, the runs that are
// still going, and the alarms an engineer asked for. One object for the whole app (a singleton), so
// the Equipment page and the simulator see the same values. Nothing here is stored in the
// database: a restart of the app forgets it all.
//
// Web requests and the simulator use this object at the same time, from different threads. Every
// method therefore works inside "lock (_lock)": only one thread at a time may be inside such a block.
public class SimulatorState
{
    // R13: a fixed seed, so the "random" measurements are the same in every test run.
    private const int RandomSeed = 2600;

    private readonly Lock _lock = new();
    private readonly Random _random = new(RandomSeed);
    private readonly Dictionary<string, SimulatedResult> _nextResults = new();
    private readonly List<PendingRun> _pendingRuns = [];
    private readonly List<string> _alarmRequests = [];

    // A machine that was never set is Normal.
    public SimulatedResult GetNextResult(string machineCode)
    {
        lock (_lock)
        {
            return _nextResults.GetValueOrDefault(machineCode, SimulatedResult.Normal);
        }
    }

    public void SetNextResult(string machineCode, SimulatedResult result)
    {
        lock (_lock)
        {
            _nextResults[machineCode] = result;
        }
    }

    // R13: the setting is used for one run; after that the machine is Normal again.
    public SimulatedResult TakeNextResult(string machineCode)
    {
        lock (_lock)
        {
            var result = _nextResults.GetValueOrDefault(machineCode, SimulatedResult.Normal);
            _nextResults[machineCode] = SimulatedResult.Normal;
            return result;
        }
    }

    // A whole number from -100 to 100. Random itself is not safe for two threads at once.
    public int NextRandomPercent()
    {
        lock (_lock)
        {
            return _random.Next(-100, 101);
        }
    }

    public void AddPendingRun(PendingRun run)
    {
        lock (_lock)
        {
            _pendingRuns.Add(run);
        }
    }

    // A copy, so the caller can read it while the simulator changes the list.
    public List<PendingRun> GetPendingRuns()
    {
        lock (_lock)
        {
            return _pendingRuns.ToList();
        }
    }

    // The runs whose time has come. They are removed, so each run is reported once.
    public List<PendingRun> TakeDueRuns(DateTime utcNow)
    {
        lock (_lock)
        {
            var due = _pendingRuns.Where(r => r.DueAtUtc <= utcNow).OrderBy(r => r.DueAtUtc).ToList();
            _pendingRuns.RemoveAll(r => r.DueAtUtc <= utcNow);
            return due;
        }
    }

    // R14: an engineer asked this machine to send an alarm. The simulator sends it on its next tick.
    public void RequestAlarm(string machineCode)
    {
        lock (_lock)
        {
            _alarmRequests.Add(machineCode);
        }
    }

    public List<string> TakeAlarmRequests()
    {
        lock (_lock)
        {
            var requests = _alarmRequests.ToList();
            _alarmRequests.Clear();
            return requests;
        }
    }
}
