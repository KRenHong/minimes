using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MiniMes.Web.Data;
using MiniMes.Web.Domain;

namespace MiniMes.Web.Equipment;

// R13, R14: plays the simulated machine SPT-02. It runs in the background of the web app from start
// to stop. It reads what the MES sends, and answers through the gateway, like a machine on the
// other end of a cable would.
public class EquipmentSimulator(
    SimulatedEquipmentGateway gateway,
    SimulatorState state,
    IServiceScopeFactory scopeFactory,
    IOptions<SimulatorOptions> options,
    ILogger<EquipmentSimulator> logger) : BackgroundService
{
    // R14: the alarm the simulated machine reports.
    public const string AlarmText = "Chamber pressure high";

    // How often the machine's clock looks for finished runs and requested alarms.
    private static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(100);

    // Two loops at the same time: one answers the MES, the other is the machine's clock.
    // Task.WhenAll finishes when both have finished, that is when the app stops.
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.WhenAll(ReadCommandsAsync(stoppingToken), RunClockAsync(stoppingToken));
    }

    private async Task ReadCommandsAsync(CancellationToken stoppingToken)
    {
        await foreach (var message in gateway.ReadFromHostAsync(stoppingToken))
        {
            // An exception that leaves ExecuteAsync stops the whole app. One bad message must not do
            // that, so it is logged and the loop goes on with the next one.
            try
            {
                await HandleCommandAsync(message, stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(exception, "The simulator could not handle {Code} for {Machine}.", message.Code, message.EquipmentCode);
            }
        }
    }

    private async Task RunClockAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TickInterval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await TickAsync(stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(exception, "The simulator's clock failed. It goes on with the next tick.");
            }
        }
    }

    private async Task HandleCommandAsync(SecsMessage message, CancellationToken stoppingToken)
    {
        if (message is { Stream: 2, Function: 41 })
        {
            await StartRunAsync(message, stoppingToken);
            return;
        }

        // S6F12 and S5F2 only confirm that the MES got a report. A real machine would stop waiting
        // for that answer; the simulator does not wait, so there is nothing to do.
        logger.LogDebug("The simulator received {Code} from the MES.", message.Code);
    }

    // R13: check the start command, accept it (S2F42), decide the measurement now, and report it
    // (S6F11) when the run time is over.
    private async Task StartRunAsync(SecsMessage start, CancellationToken stoppingToken)
    {
        var lotNumber = start.ReadText("lot");
        var recipeName = start.ReadText("recipe");
        var recipeVersion = start.ReadInt("version");
        if (lotNumber is null || recipeName is null || recipeVersion is null)
        {
            logger.LogWarning("{Machine} does not accept {Code}: no lot, recipe or version in {Body}",
                start.EquipmentCode, start.Code, start.Body);
            return;
        }

        // To play Normal, Drift or Out of spec, the simulator needs the recipe's limits. A real
        // machine would not know the MES's limits; the simulator reads them from the MES database.
        // MesDbContext is scoped (one per web request) and this class lives as long as the app, so
        // it makes its own short scope.
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MesDbContext>();

        // The lot in the command must be in process on THIS machine, and the command must name the
        // recipe version the lot was started with (R3: the version is fixed at track-in). The limits
        // are found through the lot, because a recipe name alone is not unique.
        var versionId = await db.Lots
            .Where(l => l.Id == start.LotId
                && l.LotNumber == lotNumber
                && l.Status == LotStatus.InProcess
                && l.CurrentEquipment != null
                && l.CurrentEquipment.Code == start.EquipmentCode)
            .Select(l => l.CurrentRecipeVersionId)
            .SingleOrDefaultAsync(stoppingToken);
        var recipe = await db.RecipeVersions
            .AsNoTracking()
            .Where(v => v.Id == versionId && v.Recipe.Name == recipeName && v.Version == recipeVersion)
            .Select(v => new { Limits = v, v.Recipe.RouteStep.Sequence })
            .SingleOrDefaultAsync(stoppingToken);

        // Accept only a run that will report. A real machine would answer S2F42 with an HCACK code
        // other than 0 ("cannot do" or "parameter invalid"); this demo has no refusal message, so
        // it sends nothing, and the log line says why. (The MES then shows the lot in process with
        // no run; the recovery is in docs/review-notes.md.)
        if (recipe is null)
        {
            logger.LogWarning("{Machine} does not accept {Code}: no lot in process on it with recipe {Recipe} v{Version}. Body: {Body}",
                start.EquipmentCode, start.Code, recipeName, recipeVersion, start.Body);
            return;
        }

        await gateway.SendToHostAsync(SecsMessage.Accepted(start), stoppingToken);

        var result = state.TakeNextResult(start.EquipmentCode);
        var measurement = SimulatedMeasurement.For(result, recipe.Sequence, recipe.Limits, state.NextRandomPercent());
        var dueAt = DateTime.UtcNow.AddSeconds(options.Value.RunDelaySeconds);
        state.AddPendingRun(new PendingRun(start.EquipmentCode, start.LotId, lotNumber, measurement, dueAt));

        logger.LogInformation("{Machine} started {Lot} ({Result}); it reports {Measurement} at {DueAt:O}.",
            start.EquipmentCode, lotNumber, result, measurement, dueAt);
    }

    // R14 first: an alarm asked for during a run reaches the MES before that run's S6F11.
    private async Task TickAsync(CancellationToken stoppingToken)
    {
        foreach (var machineCode in state.TakeAlarmRequests())
        {
            await gateway.SendToHostAsync(SecsMessage.AlarmReport(machineCode, AlarmText), stoppingToken);
        }

        foreach (var run in state.TakeDueRuns(DateTime.UtcNow))
        {
            await gateway.SendToHostAsync(
                SecsMessage.ProcessComplete(run.MachineCode, run.LotId, run.LotNumber, run.Measurement), stoppingToken);
        }
    }
}
