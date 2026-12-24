using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MiniMes.Web.Domain;
using MiniMes.Web.Observability;
using MiniMes.Web.Services;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Sentry;

namespace MiniMes.Tests;

// Task 09 (PLAN.md section 11): Sentry and OpenTelemetry are optional. Without a DSN and an OTLP
// endpoint the app works as before and registers neither. The test host always forces both off
// (TestApp), so no test sends anything out. /debug/boom only exists in Development. A lot number is
// a span attribute, never a metric label.
[Collection(DatabaseCollection.Name)]
public class ObservabilityTests(MesTestDatabase database) : IAsyncLifetime
{
    private static readonly Regex LotNumberPattern = new(@"^L\d{4}$");

    private readonly LotServiceCalls _lots = new(database);

    public Task InitializeAsync()
    {
        return database.ResetAsync();
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Task09_NoDsnAndNoEndpoint_AppStartsAndWorks()
    {
        await using var app = TestApp.Start(database, 5);

        var client = new PageClient(app);

        // GetAsync checks for 200 OK. The seeded lots show, so the database work runs as before.
        await client.GetAsync("/Dashboard");
        Assert.Contains("L0005", await client.GetAsync("/Lots"));
        AssertObservabilityIsOff(app);
    }

    // The owner may set the real values as environment variables on this PC. The test host must
    // still turn both off. The values here point at a closed local port, so even a failure of this
    // test sends nothing anywhere.
    [Fact]
    public async Task Task09_ValuesInTheEnvironment_TestHostStillTurnsThemOff()
    {
        var oldDsn = Environment.GetEnvironmentVariable("Sentry__Dsn");
        var oldEndpoint = Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_ENDPOINT");
        Environment.SetEnvironmentVariable("Sentry__Dsn", "http://public@127.0.0.1:9/1");
        Environment.SetEnvironmentVariable("OTEL_EXPORTER_OTLP_ENDPOINT", "http://127.0.0.1:9");
        try
        {
            await using var app = TestApp.Start(database, 5);

            AssertObservabilityIsOff(app);
        }
        finally
        {
            Environment.SetEnvironmentVariable("Sentry__Dsn", oldDsn);
            Environment.SetEnvironmentVariable("OTEL_EXPORTER_OTLP_ENDPOINT", oldEndpoint);
        }
    }

    [Fact]
    public async Task Task09_DebugBoom_IsNotFoundOutsideDevelopment()
    {
        await using var app = TestApp.Start(database, 5);
        var client = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var response = await client.GetAsync("/debug/boom");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // Listens to the "MiniMes" meter and activity source directly (what OpenTelemetry would export),
    // then does a track-out.
    [Fact]
    public async Task Task09_TrackOut_LotNumberIsOnTheSpanAndNeverAMetricLabel()
    {
        var measurements = new ConcurrentBag<(string Instrument, KeyValuePair<string, object?>[] Tags)>();
        using var meterListener = ListenToMetrics(measurements);

        var spans = new ConcurrentBag<Activity>();
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == MesTelemetry.Name,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = spans.Add
        };
        ActivitySource.AddActivityListener(activityListener);

        await _lots.RunStepAsync("L0005", 10, "SPT-01", 200m);

        // The track-out was counted and measured, with the labels of PLAN.md section 11.
        var trackOut = Assert.Single(measurements, m => m.Instrument == "mes_trackouts_total");
        Assert.Equal(["result", "source", "step", "tool"], trackOut.Tags.Select(t => t.Key).Order());
        Assert.Contains(measurements, m => m.Instrument == "mes_measurement");

        // No metric has a lot label or a lot number as any label's value.
        Assert.All(measurements, m =>
        {
            Assert.DoesNotContain(m.Tags, t => t.Key == "lot");
            Assert.DoesNotContain(m.Tags, t => LotNumberPattern.IsMatch(t.Value?.ToString() ?? ""));
        });

        // The span carries the lot number.
        var span = Assert.Single(spans, s => s.OperationName == "track-out");
        Assert.Equal("L0005", span.GetTagItem("lot"));
        Assert.Equal("10", span.GetTagItem("step"));
        Assert.Equal("SPT-01", span.GetTagItem("tool"));
        Assert.Equal("Web", span.GetTagItem("source"));
    }

    // Fix round 1: metrics are recorded only after the save worked. A track-out that a rule refuses
    // (R3: the lot is not in process) or that meets a change by someone else (R7) counts nothing.
    [Fact]
    public async Task Task09_RefusedTrackOut_NotInProcess_RecordsNoMetric()
    {
        var measurements = new ConcurrentBag<(string Instrument, KeyValuePair<string, object?>[] Tags)>();
        using var meterListener = ListenToMetrics(measurements);

        // L0005 is Waiting in the seed, so a track-out is refused.
        await Assert.ThrowsAsync<DomainException>(() => _lots.TrackOutAsync("L0005", 200m, LotServiceCalls.Operator));

        Assert.DoesNotContain(measurements, m => m.Instrument is "mes_trackouts_total" or "mes_measurement");
    }

    [Fact]
    public async Task Task09_RefusedTrackOut_StaleRowVersion_RecordsNoMetric()
    {
        var staleRowVersion = (await _lots.LoadLotAsync("L0005")).RowVersion;
        await _lots.TrackInAsync("L0005", 10, "SPT-01");

        var measurements = new ConcurrentBag<(string Instrument, KeyValuePair<string, object?>[] Tags)>();
        using var meterListener = ListenToMetrics(measurements);

        // R7: the page was drawn before the track-in, so the save finds a newer RowVersion.
        await using var db = database.CreateContext();
        var exception = await Assert.ThrowsAsync<DomainException>(() => new LotService(db, new RecordingGateway())
            .TrackOutAsync("L0005", 200m, staleRowVersion, LotServiceCalls.Operator));

        Assert.True(exception.IsConflict);
        Assert.DoesNotContain(measurements, m => m.Instrument is "mes_trackouts_total" or "mes_measurement");
    }

    // Hears every measurement of the "MiniMes" meter, as OpenTelemetry would.
    private static MeterListener ListenToMetrics(ConcurrentBag<(string Instrument, KeyValuePair<string, object?>[] Tags)> measurements)
    {
        var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == MesTelemetry.Name)
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        meterListener.SetMeasurementEventCallback<long>((instrument, _, tags, _) => measurements.Add((instrument.Name, tags.ToArray())));
        meterListener.SetMeasurementEventCallback<double>((instrument, _, tags, _) => measurements.Add((instrument.Name, tags.ToArray())));
        meterListener.Start();
        return meterListener;
    }

    private static void AssertObservabilityIsOff(WebApplicationFactory<Program> app)
    {
        // UseSentry registers the hub; AddOpenTelemetry registers the tracer and meter providers.
        Assert.Null(app.Services.GetService<IHub>());
        Assert.Null(app.Services.GetService<TracerProvider>());
        Assert.Null(app.Services.GetService<MeterProvider>());
        Assert.DoesNotContain(app.Services.GetServices<IHostedService>(), s => s is LotCountSampler);
    }
}
