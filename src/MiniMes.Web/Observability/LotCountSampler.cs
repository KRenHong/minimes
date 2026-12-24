using System.Diagnostics.Metrics;
using MiniMes.Web.Services;

namespace MiniMes.Web.Observability;

// The two gauges of PLAN.md section 11: mes_lots_wip (label step) and mes_lots_on_hold.
// A gauge is read by OpenTelemetry when it exports (every 5 s), through a callback that must return
// at once and cannot await. So this background service reads the counts from the database every
// 5 s, asynchronously like every EF Core call, and keeps the last numbers; the callbacks only hand
// them out. Program.cs registers it only when the OTLP endpoint is set, so without Grafana it does
// not query the database at all.
public class LotCountSampler : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<LotCountSampler> _logger;

    // Replaced as a whole, never changed in place, so a callback on the exporter's thread always
    // sees a complete list. "volatile" makes sure that thread sees the newest one.
    private volatile List<WipCount> _wip = [];
    private volatile int _onHold;

    public LotCountSampler(IServiceScopeFactory scopeFactory, ILogger<LotCountSampler> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;

        // Observable instruments: OpenTelemetry calls the function when it exports.
        MesTelemetry.Meter.CreateObservableGauge("mes_lots_wip", ReadWip,
            description: "Lots waiting or in process, by step.");
        MesTelemetry.Meter.CreateObservableGauge("mes_lots_on_hold", () => _onHold,
            description: "Lots on hold.");
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // PeriodicTimer ticks every 5 s. When the app stops, stoppingToken is cancelled and
        // WaitForNextTickAsync throws OperationCanceledException; BackgroundService treats that as a
        // normal stop. (It returns false only if the timer itself is disposed.)
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                var reporting = scope.ServiceProvider.GetRequiredService<ReportingService>();
                _wip = await reporting.GetWipByStepAsync();
                _onHold = (await reporting.GetKpiCountsAsync()).OnHold;
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                // A gauge is not worth stopping the app for: keep the last numbers and try again.
                _logger.LogWarning(exception, "Could not read the lot counts for the gauges.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    // One measurement per step. The label is the step's sequence number, a short fixed list.
    private IEnumerable<Measurement<int>> ReadWip()
    {
        return _wip.Select(w => new Measurement<int>(
            w.Waiting + w.InProcess,
            new KeyValuePair<string, object?>("step", w.StepSequence.ToString())));
    }
}
