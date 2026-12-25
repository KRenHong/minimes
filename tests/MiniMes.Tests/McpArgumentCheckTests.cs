using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MiniMes.Web.Observability;

namespace MiniMes.Tests;

// Task 09, after the live check: a tool call with a missing or wrong-typed argument is the AI's
// mistake. It gets a clear message and logs nothing at Error, so it never becomes a Sentry issue.
[Collection(DatabaseCollection.Name)]
public class McpArgumentCheckTests(MesTestDatabase database) : IAsyncLifetime
{
    public Task InitializeAsync()
    {
        return database.ResetAsync();
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    [Theory]
    [InlineData("get_equipment_status", "{}", "The argument machineCode is missing. The machine code, e.g. SPT-02.")]
    [InlineData("get_lot_history", "{}", "The argument lotNumber is missing.")]
    [InlineData("get_step_spec", "{}", "The argument stepSequence is missing.")]
    [InlineData("hold_lot", """{"lotNumber":"L0005"}""", "The argument reason is missing.")]
    [InlineData("request_disposition", """{"lotNumber":"L0005","action":1,"reason":"x"}""", "The argument action must be a text.")]
    [InlineData("get_equipment_status", """{"machineCode":{"a":1}}""", "The argument machineCode must be a text.")]
    [InlineData("get_step_spec", """{"stepSequence":"abc"}""", "The argument stepSequence must be a whole number.")]
    [InlineData("get_step_spec", """{"stepSequence":20.5}""", "The argument stepSequence must be a whole number.")]
    [InlineData("get_step_spec", """{"stepSequence":null}""", "The argument stepSequence must be a whole number.")]
    public async Task Task09_BadArgument_GetsAClearMessage_AndLogsNoError(string tool, string arguments, string message)
    {
        var errors = new ErrorLines();
        await using var host = TestApp.Start(database, 5);
        var app = WithErrorLines(host, errors);
        await using var client = await McpTestClient.ConnectAsync(app);

        var result = await McpTestClient.CallAsync(client, tool, Parse(arguments));

        Assert.StartsWith(message, McpTestClient.Error(result, tool));
        Assert.Empty(errors.Lines);
    }

    // The check must not refuse what worked before: a number, a number sent as text, no parameters.
    [Theory]
    [InlineData("get_step_spec", """{"stepSequence":20}""")]
    [InlineData("get_step_spec", """{"stepSequence":"20"}""")]
    [InlineData("get_equipment_status", """{"machineCode":"SPT-02","extra":1}""")]
    [InlineData("get_lots_on_hold", "{}")]
    public async Task Task09_GoodArguments_StillWork(string tool, string arguments)
    {
        await using var host = TestApp.Start(database, 5);
        var app = WithErrorLines(host, new ErrorLines());
        await using var client = await McpTestClient.ConnectAsync(app);

        var result = await McpTestClient.CallAsync(client, tool, Parse(arguments));

        Assert.True(result.IsError is not true, McpTestClient.Text(result));
    }

    // The telemetry filter is the outer one, so Grafana still counts a refused call.
    [Fact]
    public async Task Task09_BadArgument_IsStillCountedAsAnErrorOutcome()
    {
        var outcomes = new ConcurrentBag<string?>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == MesTelemetry.Name && instrument.Name == "mes_mcp_tool_calls_total")
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
            outcomes.Add(tags.ToArray().Single(t => t.Key == "outcome").Value?.ToString()));
        listener.Start();
        await using var host = TestApp.Start(database, 5);
        var app = WithErrorLines(host, new ErrorLines());
        await using var client = await McpTestClient.ConnectAsync(app);

        await McpTestClient.CallAsync(client, "get_equipment_status");

        Assert.Equal("error", Assert.Single(outcomes));
    }

    // The new factory belongs to the host: disposing the host disposes it too.
    private static WebApplicationFactory<Program> WithErrorLines(WebApplicationFactory<Program> host, ErrorLines errors)
    {
        return host.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.AddSingleton<ILoggerProvider>(errors)));
    }

    private static Dictionary<string, object?> Parse(string json)
    {
        return JsonSerializer.Deserialize<Dictionary<string, object?>>(json)!;
    }

    // Keeps every log line at Error or above: the lines Sentry would turn into events.
    private sealed class ErrorLines : ILoggerProvider, ILogger
    {
        public ConcurrentBag<string> Lines { get; } = [];

        public ILogger CreateLogger(string categoryName)
        {
            return this;
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            return null;
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return logLevel >= LogLevel.Error;
        }

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                Lines.Add(formatter(state, exception));
            }
        }

        public void Dispose()
        {
        }
    }
}
