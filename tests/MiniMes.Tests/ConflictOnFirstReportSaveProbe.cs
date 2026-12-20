using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MiniMes.Web.Data;
using MiniMes.Web.Domain;

namespace MiniMes.Tests;

// R7 for the message handler: just before a save that stores an S6F11 about a lot, "someone else"
// changes that lot's wafer count, but only the first time per lot. The save then meets a conflict.
// When conflictEveryTime is true, it does so before every such save, so every try meets a conflict.
// Counts the save attempts per lot, so a test can see how often a report was tried.
public class ConflictOnFirstReportSaveProbe(Func<MesDbContext> createOtherContext, bool conflictEveryTime = false) : SaveChangesInterceptor
{
    public Dictionary<int, int> ReportSaveAttempts { get; } = new();

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        var lotIds = eventData.Context!.ChangeTracker.Entries<EquipmentMessage>()
            .Where(e => e.State == EntityState.Added && e.Entity.Stream == 6 && e.Entity.Function == 11 && e.Entity.LotId != null)
            .Select(e => e.Entity.LotId!.Value)
            .ToList();

        foreach (var lotId in lotIds)
        {
            ReportSaveAttempts[lotId] = ReportSaveAttempts.GetValueOrDefault(lotId) + 1;
            if (ReportSaveAttempts[lotId] == 1 || conflictEveryTime)
            {
                await using var other = createOtherContext();
                var lot = await other.Lots.SingleAsync(l => l.Id == lotId, cancellationToken);
                lot.WaferCount = lot.WaferCount == 25 ? 24 : 25;
                await other.SaveChangesAsync(cancellationToken);
            }
        }

        return result;
    }
}
