using MiniMes.Web.Domain;
using MiniMes.Web.Observability;
using MiniMes.Web.Services;
using Sentry;

namespace MiniMes.Web.Equipment;

// R13, R14: the MES side of the conversation. It reads every message the machines send, one at a
// time and in order, stores it (R8), answers it, and lets LotService apply what it means.
public class EquipmentMessageHandler(
    IEquipmentGateway gateway,
    IServiceScopeFactory scopeFactory,
    ILogger<EquipmentMessageHandler> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var sent in gateway.ReadFromEquipmentAsync(stoppingToken))
        {
            // R8: the receipt time identifies this one message from now on (see SecsMessage).
            // "with" makes a copy of the record with that one property set.
            var message = sent with { ReceivedAtUtc = DateTime.UtcNow };

            // Task 09. A web request gets its own Sentry scope from Sentry's middleware; this loop
            // has no request, so it opens one scope per message by hand. Without it, the tags of one
            // message would stay on the shared scope and show up on later, unrelated errors.
            // Both "using" lines end at the end of this loop pass. Both do nothing when Sentry or
            // Grafana is off (PushScope returns an empty scope, StartActivity returns null).
            using var sentryScope = SentrySdk.PushScope();
            using var span = MesTelemetry.ActivitySource.StartActivity("equipment message");
            MesTelemetry.Tag(span, "tool", message.EquipmentCode);
            MesTelemetry.Tag(span, "source", "Equipment");
            MesTelemetry.Tag(span, "lot", message.ReadText("lot"));
            span?.SetTag("stream_function", message.Code);
            MesTelemetry.EquipmentMessages.Add(1,
                new KeyValuePair<string, object?>("tool", message.EquipmentCode),
                new KeyValuePair<string, object?>("stream_function", message.Code));

            // An exception that leaves ExecuteAsync stops the whole app. A message from an unknown
            // machine, or one that breaks a rule, is logged here, and the loop goes on.
            try
            {
                await HandleAsync(message, stoppingToken);

                // Getting here means the message is in the log (R8). It does not mean it was applied:
                // a refused report is stored alone, and ApplyReportAsync has already logged why.
                logger.LogInformation("{StreamFunction} from {Tool} received and stored (lot {LotNumber})",
                    message.Code, message.EquipmentCode, message.ReadText("lot") ?? "-");
            }
            catch (DomainException exception)
            {
                logger.LogWarning("{Code} from {Machine} was not applied: {Reason}", message.Code, message.EquipmentCode, exception.Message);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(exception, "{Code} from {Machine} failed.", message.Code, message.EquipmentCode);
            }
        }
    }

    private async Task HandleAsync(SecsMessage message, CancellationToken stoppingToken)
    {
        switch (message)
        {
            case { Stream: 6, Function: 11 }:
                await ApplyReportAsync(message);
                await ReplyAsync(SecsMessage.Acknowledged(message), stoppingToken);
                break;

            case { Stream: 5, Function: 1 }:
                await ApplyReportAsync(message);
                await ReplyAsync(SecsMessage.AlarmAcknowledged(message), stoppingToken);
                break;

            default:
                // S2F42 and anything unexpected change nothing; they are only stored.
                await LogAsync(message, MessageDirection.EquipmentToHost);
                break;
        }
    }

    // R13 (S6F11) and R14 (S5F1). R7: LotService stores the message in the same save as the track-out
    // or the holds it causes. One message from the machine must give one stored row, and its effects
    // at most once (R8). So after a failed save:
    // - A conflict (someone changed one of the lots at that moment, R7) saved nothing. The machine will
    //   not send its report again, so the MES tries once more, in a fresh scope that reads the lots as
    //   they are now (with their current RowVersion).
    // - A rule that said no would say no again: no second try.
    // - Any other error (e.g. the database) may have come AFTER the commit, so the message and its
    //   effects may already be stored. No second try.
    // Before a second try, and before storing the message alone, the handler checks whether the
    // message is already stored. If it is not stored in the end, it is stored alone, so it is still in
    // the log (R8, PLAN section 9).
    private async Task ApplyReportAsync(SecsMessage message)
    {
        var conflict = false;
        try
        {
            await ApplyReportOnceAsync(message);
            return;
        }
        // "when" is an exception filter: this catch only takes a DomainException that is a conflict;
        // any other DomainException goes on to the next catch.
        catch (DomainException exception) when (exception.IsConflict)
        {
            logger.LogWarning("{Code} from {Machine} met a change by someone else: {Reason}",
                message.Code, message.EquipmentCode, exception.Message);
            conflict = true;
        }
        catch (DomainException exception)
        {
            logger.LogWarning("{Code} from {Machine} was refused: {Reason}", message.Code, message.EquipmentCode, exception.Message);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "{Code} from {Machine} failed.", message.Code, message.EquipmentCode);
        }

        if (await IsStoredAsync(message))
        {
            logger.LogWarning("{Code} from {Machine} was stored after all. It is not applied again.", message.Code, message.EquipmentCode);
            return;
        }

        if (conflict)
        {
            try
            {
                await ApplyReportOnceAsync(message);
                return;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "{Code} from {Machine} failed on the second try.", message.Code, message.EquipmentCode);
            }

            if (await IsStoredAsync(message))
            {
                return;
            }
        }

        // A new scope for the log, because the failed DbContext still holds the refused changes. If
        // this fails as well, ExecuteAsync logs it and goes on with the next message.
        await LogAsync(message, MessageDirection.EquipmentToHost);
    }

    // Each database action gets its own DI scope, and with it a fresh LotService and MesDbContext,
    // like a web request. This class lives as long as the app, but a DbContext must not.
    private async Task ApplyReportOnceAsync(SecsMessage message)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var lotService = scope.ServiceProvider.GetRequiredService<LotService>();

        // R3, Q13: the machine acts under its own code, with the role and source Equipment.
        var machine = new Actor(message.EquipmentCode, UserRole.Equipment, EventSource.Equipment);

        if (message is { Stream: 6, Function: 11 })
        {
            var outcome = await lotService.ReportProcessCompleteAsync(message, machine);

            // R13 last sentence: a normal outcome, not an error, e.g. the lot was held after an alarm
            // during the run. The report is stored and answered, and changes nothing else.
            if (outcome is null)
            {
                logger.LogInformation("{Code} from {Machine} about lot id {LotId} changed nothing: that lot is not in process there.",
                    message.Code, message.EquipmentCode, message.LotId);
            }
        }
        else
        {
            await lotService.ReportAlarmAsync(message, machine);
        }
    }

    // A fresh scope: the DbContext of the failed save may still hold its changes.
    private async Task<bool> IsStoredAsync(SecsMessage message)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var lotService = scope.ServiceProvider.GetRequiredService<LotService>();
        return await lotService.IsStoredAsync(message);
    }

    // Stored first, then sent, like the start command (R8: every message in both directions is in the log).
    private async Task ReplyAsync(SecsMessage reply, CancellationToken stoppingToken)
    {
        await LogAsync(reply, MessageDirection.HostToEquipment);
        await gateway.SendAsync(reply, stoppingToken);
    }

    private async Task LogAsync(SecsMessage message, MessageDirection direction)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var lotService = scope.ServiceProvider.GetRequiredService<LotService>();
        var machine = new Actor(message.EquipmentCode, UserRole.Equipment, EventSource.Equipment);
        await lotService.LogMessageAsync(message, direction, machine);
    }
}
