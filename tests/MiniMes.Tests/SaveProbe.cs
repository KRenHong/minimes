using Microsoft.EntityFrameworkCore.Diagnostics;

namespace MiniMes.Tests;

// EF Core calls this just before each SaveChanges. It counts the saves (R7: one per action), and a
// test can let "another user" change the database at the last possible moment.
public class SaveProbe(Func<Task>? beforeSave = null) : SaveChangesInterceptor
{
    public int SaveCount { get; private set; }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        SaveCount++;
        if (beforeSave is not null)
        {
            await beforeSave();
        }

        return result;
    }
}
