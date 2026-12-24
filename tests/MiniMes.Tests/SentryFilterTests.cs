using Microsoft.Extensions.Logging;
using MiniMes.Web.Domain;
using MiniMes.Web.Observability;
using ModelContextProtocol;
using Sentry;

namespace MiniMes.Tests;

// Task 09 (PLAN.md section 11): a rule's "no" is a business event and never reaches Sentry; a real
// code error does. The filter is a plain function, so it is tested without starting Sentry.
public class SentryFilterTests
{
    [Fact]
    public void Task09_SentryFilter_DropsADomainException()
    {
        var sentryEvent = new SentryEvent(new DomainException("The role Operator is not allowed to clear a machine."));

        Assert.Null(SentryFilter.DropBusinessEvents(sentryEvent, new SentryHint()));
    }

    [Fact]
    public void Task09_SentryFilter_DropsAConflict()
    {
        var conflict = new DomainException("This lot was changed by someone else. Reload and try again.") { IsConflict = true };

        Assert.Null(SentryFilter.DropBusinessEvents(new SentryEvent(conflict), new SentryHint()));
    }

    [Fact]
    public void Task09_SentryFilter_DropsAWrappedDomainException()
    {
        var wrapped = new InvalidOperationException("outer", new DomainException("There is no lot L9999."));

        Assert.Null(SentryFilter.DropBusinessEvents(new SentryEvent(wrapped), new SentryHint()));
    }

    // The MCP tools turn a rule's "no" into an McpException (the AI reads its message).
    [Fact]
    public void Task09_SentryFilter_DropsAnMcpToolError()
    {
        var toolError = new McpException("L0003 is already on hold.");

        Assert.Null(SentryFilter.DropBusinessEvents(new SentryEvent(toolError), new SentryHint()));
    }

    [Fact]
    public void Task09_SentryFilter_KeepsACodeError()
    {
        var sentryEvent = new SentryEvent(new InvalidOperationException("Test exception from /debug/boom"));

        Assert.Same(sentryEvent, SentryFilter.DropBusinessEvents(sentryEvent, new SentryHint()));
    }

    // Fix round 1: EF Core logs a duplicate-key SQL command at Error before LotService (R1, R10) or
    // MasterDataService turns it into a DomainException. That log line must not become a Sentry event.
    [Fact]
    public void Task09_LogEntryFilter_DropsEfCoreCommandErrors()
    {
        Assert.True(SentryFilter.DropDatabaseCommandErrors(
            "Microsoft.EntityFrameworkCore.Database.Command", LogLevel.Error, new EventId(20102), new InvalidOperationException()));
    }

    // The Information lines of the same category ("Executed DbCommand") stay as breadcrumbs.
    [Fact]
    public void Task09_LogEntryFilter_KeepsEfCoreCommandInformation()
    {
        Assert.False(SentryFilter.DropDatabaseCommandErrors(
            "Microsoft.EntityFrameworkCore.Database.Command", LogLevel.Information, new EventId(20101), null));
    }

    // The app's own Error lines (e.g. the equipment handler's "failed") still reach Sentry.
    [Fact]
    public void Task09_LogEntryFilter_KeepsTheAppsOwnErrors()
    {
        Assert.False(SentryFilter.DropDatabaseCommandErrors(
            "MiniMes.Web.Equipment.EquipmentMessageHandler", LogLevel.Error, new EventId(0), new InvalidOperationException()));
    }

    // A log line at Error without an exception (e.g. "S6F11 from SPT-02 failed.") is kept.
    [Fact]
    public void Task09_SentryFilter_KeepsAnEventWithoutException()
    {
        var sentryEvent = new SentryEvent();

        Assert.Same(sentryEvent, SentryFilter.DropBusinessEvents(sentryEvent, new SentryHint()));
    }
}
