using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MiniMes.Web.Data;

namespace MiniMes.Tests;

// Runs test code just before and just after each SaveChanges. Unlike SaveProbe it also runs after
// a save and gets the saving DbContext, so a test can look at the database between two saves of
// one transaction (R15) or make the database refuse a save.
// The int is the number of the save: 1 for the first SaveChanges of the context, 2 for the second.
public class SaveSpy(
    Func<DbContext, int, Task>? beforeSave = null,
    Func<int, Task>? afterSave = null) : SaveChangesInterceptor
{
    public int SaveCount { get; private set; }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        SaveCount++;
        if (beforeSave is not null)
        {
            // EF Core always passes the saving context here; fail loudly if it ever does not.
            var context = eventData.Context
                ?? throw new InvalidOperationException("SaveChanges was called without a DbContext.");
            await beforeSave(context, SaveCount);
        }

        return result;
    }

    public override async ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        if (afterSave is not null)
        {
            await afterSave(SaveCount);
        }

        return result;
    }

    // A context on the test database that calls this spy.
    public MesDbContext CreateContext(MesTestDatabase database)
    {
        using var plain = database.CreateContext();
        var options = new DbContextOptionsBuilder<MesDbContext>()
            .UseSqlServer(plain.Database.GetConnectionString())
            .AddInterceptors(this)
            .Options;
        return new MesDbContext(options);
    }
}
