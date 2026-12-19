using MiniMes.Web.Data;

namespace MiniMes.Tests;

// PLAN.md section 6: the seed date is today, or yesterday when the local time is before 09:00,
// so no seeded event is in the future.
public class SeedDateTests
{
    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(8, 40, 0)]
    [InlineData(8, 59, 59)]
    public void SeedDate_Before0900_IsYesterday(int hour, int minute, int second)
    {
        var localNow = new DateTime(2026, 5, 20, hour, minute, second, DateTimeKind.Local);

        var seedDate = SeedData.SeedDateFor(localNow);

        Assert.Equal(new DateOnly(2026, 5, 19), seedDate);
    }

    [Theory]
    [InlineData(9, 0, 0)]
    [InlineData(9, 0, 1)]
    [InlineData(23, 59, 59)]
    public void SeedDate_From0900_IsToday(int hour, int minute, int second)
    {
        var localNow = new DateTime(2026, 5, 20, hour, minute, second, DateTimeKind.Local);

        var seedDate = SeedData.SeedDateFor(localNow);

        Assert.Equal(new DateOnly(2026, 5, 20), seedDate);
    }

    [Fact]
    public void SeedDate_LastMomentBefore0900_IsYesterday()
    {
        var localNow = new DateTime(2026, 5, 20, 9, 0, 0, DateTimeKind.Local).AddTicks(-1);

        var seedDate = SeedData.SeedDateFor(localNow);

        Assert.Equal(new DateOnly(2026, 5, 19), seedDate);
    }

    [Fact]
    public void SeedDate_EarlyOnNewYearsDay_IsLastDayOfThePreviousYear()
    {
        var localNow = new DateTime(2027, 1, 1, 7, 30, 0, DateTimeKind.Local);

        var seedDate = SeedData.SeedDateFor(localNow);

        Assert.Equal(new DateOnly(2026, 12, 31), seedDate);
    }
}
