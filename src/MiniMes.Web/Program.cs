using Microsoft.EntityFrameworkCore;
using MiniMes.Web.Data;
using MiniMes.Web.Equipment;
using MiniMes.Web.Mcp;
using MiniMes.Web.Observability;
using MiniMes.Web.Services;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Sentry.Extensions.Logging;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddRazorPages();
builder.Services.AddDbContext<MesDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("Mes")));

// Scoped means one object per request. CurrentUser reads the role cookie through the accessor.
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<CurrentUser>();
builder.Services.AddScoped<LotService>();
builder.Services.AddScoped<ReportingService>();
builder.Services.AddScoped<MasterDataService>();
builder.Services.AddScoped<EquipmentService>();

// Task 06, the simulated machine (R13, R14). Singleton means one object for the whole app: the
// queues and the simulator's settings must be the same for every request and both background
// services. The second line hands out that same gateway object when someone asks for the interface.
builder.Services.Configure<SimulatorOptions>(builder.Configuration.GetSection(SimulatorOptions.SectionName));
builder.Services.AddSingleton<SimulatedEquipmentGateway>();
builder.Services.AddSingleton<IEquipmentGateway>(services => services.GetRequiredService<SimulatedEquipmentGateway>());
builder.Services.AddSingleton<SimulatorState>();

// Hosted services start with the app and stop with it.
builder.Services.AddHostedService<EquipmentSimulator>();
builder.Services.AddHostedService<EquipmentMessageHandler>();

// Task 07, MCP (PLAN.md section 10): the AI assistant's tools, resource and prompt, found by their
// attributes ([McpServerToolType] etc.) in this project. The HTTP transport is the "Streamable HTTP"
// one: the AI client POSTs JSON-RPC messages to /mcp. It is stateless by default in SDK 2.5.0: each
// request stands alone, with no session to remember.
builder.Services.AddMcpServer()
    .WithHttpTransport()
    .WithToolsFromAssembly()
    .WithResourcesFromAssembly()
    .WithPromptsFromAssembly()
    // Task 09: a span, a count and a log line around every tool call (see McpToolTelemetry), then a check
    // of the arguments (see McpArgumentCheck). The first filter is the outermost, so a refused call is
    // counted and logged as well.
    .WithRequestFilters(filters => filters
        .AddCallToolFilter(McpToolTelemetry.Wrap)
        .AddCallToolFilter(McpArgumentCheck.Wrap));

// Task 09 (PLAN.md section 11), both parts optional. The secret values come from user-secrets (in
// Development) or environment variables, never from appsettings*.json. When a value is empty, its
// part is not registered at all: nothing is sent and nothing runs in the background.

// Sentry: code errors with their stack trace. The DSN is the project's address and key.
var sentryDsn = builder.Configuration["Sentry:Dsn"];
if (!string.IsNullOrWhiteSpace(sentryDsn))
{
    builder.WebHost.UseSentry(options =>
    {
        options.Dsn = sentryDsn;

        // No user names, cookies or IP addresses in Sentry.
        options.SendDefaultPii = false;

        // Log lines become Sentry events only at Error and above. Rule rejections, holds and alarms
        // are logged at Information or Warning, so they are at most breadcrumbs (the trail of
        // recent log lines attached to a real error), never an event of their own.
        options.MinimumEventLevel = LogLevel.Error;
        options.MinimumBreadcrumbLevel = LogLevel.Information;

        // Rule rejections thrown as exceptions are dropped here (see SentryFilter).
        options.SetBeforeSend(SentryFilter.DropBusinessEvents);

        // EF Core's own Error line for a duplicate key (R1, R10, master data) comes before the service
        // turns it into a rule's "no", so it is dropped here (see SentryFilter for why this is safe).
        options.AddLogEntryFilter(SentryFilter.DropDatabaseCommandErrors);

        // Keep the free quota for errors: no performance tracing and no metrics in Sentry. Traces
        // and metrics go to Grafana through OpenTelemetry below.
        options.TracesSampleRate = 0;
        options.DisableSystemDiagnosticsMetricsIntegration();
    });
}

// OpenTelemetry: logs, metrics and traces to Grafana Cloud over OTLP. The exporter reads
// OTEL_EXPORTER_OTLP_ENDPOINT, OTEL_EXPORTER_OTLP_HEADERS and OTEL_EXPORTER_OTLP_PROTOCOL from
// builder.Configuration itself (the package's README: "environment variable keys are retrieved using
// IConfiguration"), so user-secrets work as well as real environment variables.
var otlpEndpoint = builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"];
if (!string.IsNullOrWhiteSpace(otlpEndpoint))
{
    builder.Services.AddOpenTelemetry()
        // service.name, the label to filter on in Grafana: service_name="minimes".
        .ConfigureResource(resource => resource.AddService("minimes"))
        .WithMetrics(metrics => metrics
            .AddMeter(MesTelemetry.Name)
            .AddAspNetCoreInstrumentation())
        .WithTracing(tracing => tracing
            .AddSource(MesTelemetry.Name)
            // Skip CSS, JS and image requests (their paths have a file extension): they would only
            // use up the free quota.
            .AddAspNetCoreInstrumentation(options =>
                options.Filter = context => !Path.HasExtension(context.Request.Path.Value)))
        // One exporter for all three signals; it adds /v1/logs, /v1/metrics, /v1/traces to the endpoint.
        .UseOtlpExporter();

    // PLAN.md section 11: send metrics every 5 seconds (the default is 60).
    builder.Services.Configure<MetricReaderOptions>(options =>
        options.PeriodicExportingMetricReaderOptions.ExportIntervalMilliseconds = 5000);

    // Logs: the same ILogger lines the console shows, also sent to Grafana (which stores them in
    // Loki). Owner's request of 2026-12-24. IncludeFormattedMessage sends the finished sentence next
    // to the named properties; IncludeScopes sends the scope values (e.g. the request id).
    builder.Logging.AddOpenTelemetry(options =>
    {
        options.IncludeFormattedMessage = true;
        options.IncludeScopes = true;
    });

    // Keep the volume tiny. These rules apply only to the OpenTelemetry logger, not the console:
    // the app's own lines (category MiniMes...) from Information, everything else from Warning.
    builder.Logging.AddFilter<OpenTelemetryLoggerProvider>(category: null, LogLevel.Warning);
    builder.Logging.AddFilter<OpenTelemetryLoggerProvider>("MiniMes", LogLevel.Information);
    builder.Logging.AddFilter<OpenTelemetryLoggerProvider>("Microsoft", LogLevel.Warning);
    builder.Logging.AddFilter<OpenTelemetryLoggerProvider>("System", LogLevel.Warning);

    // Reads the lot counts for the two gauges every 5 s. Only needed when metrics are exported.
    builder.Services.AddHostedService<LotCountSampler>();
}

var app = builder.Build();

// Bring the database up to date, then add the demo data if it is empty. This must stay after
// Build(): "dotnet ef" runs this file only up to Build(), so it never migrates or seeds by accident.
// MesDbContext is scoped (one per request) and there is no request yet, so make a scope by hand.
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<MesDbContext>();
    await db.Database.MigrateAsync();
    await SeedData.SeedAsync(db, SeedData.SeedDateFor(DateTime.Now));
}

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

// No UseHttpsRedirection: the demo runs only on http://localhost:5080 (see PLAN.md section 2),
// and with no HTTPS port configured the redirect middleware would just log a warning.

app.UseRouting();

app.UseAuthorization();

app.MapStaticAssets();
app.MapRazorPages()
   .WithStaticAssets();

// Task 07: the MCP endpoint, e.g. http://localhost:5080/mcp.
app.MapMcp("/mcp");

// Task 09: a test exception for Sentry. Development only: elsewhere the address gives 404.
if (app.Environment.IsDevelopment())
{
    app.MapGet("/debug/boom", DebugBoom.Throw);
}

app.Run();

// Program.cs has no class of its own: the compiler makes one, named Program, from the statements
// above. "partial" lets this declaration merge with that generated class, and "public" makes it
// visible to the test project, which starts the whole app with WebApplicationFactory<Program>.
// Since .NET 10 the web SDK generates this same line itself (analyzer ASP0027, severity Information,
// suggests removing it). It stays because decision Q25 asks for it, so the reason is visible here.
public partial class Program
{
}
