using Microsoft.EntityFrameworkCore.Diagnostics;

namespace MiniMes.Tests;

// EF Core calls SavedChangesAsync after the save has been committed. Throwing there plays a failure
// that comes after the data is already stored (for example the connection breaks while the answer of
// the COMMIT is on its way). Only the first successful save throws; every later one works.
// Counts the committed saves, so a test can see how many really happened.
public class ThrowAfterFirstCommitProbe : SaveChangesInterceptor
{
    public int CommittedSaves { get; private set; }

    public override ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        CommittedSaves++;
        if (CommittedSaves == 1)
        {
            throw new InvalidOperationException("The connection broke after the commit.");
        }

        return ValueTask.FromResult(result);
    }
}
