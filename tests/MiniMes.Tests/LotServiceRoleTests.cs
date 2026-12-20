using MiniMes.Web.Domain;
using MiniMes.Web.Services;

namespace MiniMes.Tests;

// R9 and R10: every role against every write method of LotService. The service itself must refuse,
// because a machine or the AI assistant never goes through a web page.
[Collection(DatabaseCollection.Name)]
public class LotServiceRoleTests(MesTestDatabase database) : IAsyncLifetime
{
    private readonly LotServiceCalls _calls = new(database);

    public Task InitializeAsync()
    {
        return database.ResetAsync();
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    [Theory]
    [InlineData(UserRole.Operator, "create")]
    [InlineData(UserRole.Operator, "track in")]
    [InlineData(UserRole.Operator, "track out")]
    [InlineData(UserRole.Engineer, "create")]
    [InlineData(UserRole.Engineer, "track in")]
    [InlineData(UserRole.Engineer, "track out")]
    public async Task R9_AllowedRole_DoesTheActionUnderItsOwnName(UserRole role, string action)
    {
        var actor = ActorFor(role);

        var lotNumber = await DoAsync(action, actor);

        var lotEvent = (await _calls.LoadLotAsync(lotNumber)).Events.Last();
        Assert.Equal(actor.UserName, lotEvent.UserName);
        Assert.Equal(actor.Source, lotEvent.Source);
    }

    [Theory]
    [InlineData(UserRole.Equipment, "create")]
    [InlineData(UserRole.Equipment, "track in")]

    // Q13: a machine never types a value; its only track-out is its own S6F11 report
    // (EquipmentReportTests).
    [InlineData(UserRole.Equipment, "track out")]
    [InlineData(UserRole.Assistant, "create")]
    [InlineData(UserRole.Assistant, "track in")]
    [InlineData(UserRole.Assistant, "track out")]
    public async Task R9_RoleThatIsNotAllowed_IsRefusedAndSavesNothing(UserRole role, string action)
    {
        var before = await _calls.ReadEverythingAsync();

        var exception = await Assert.ThrowsAsync<DomainException>(() => DoAsync(action, ActorFor(role)));

        Assert.Contains("not allowed", exception.Message);
        Assert.Equal(before, await _calls.ReadEverythingAsync());
    }

    private static Actor ActorFor(UserRole role)
    {
        return role switch
        {
            UserRole.Operator => new Actor("op.lim", role, EventSource.Web),
            UserRole.Engineer => new Actor("eng.tan", role, EventSource.Web),
            UserRole.Equipment => new Actor("TRM-01", role, EventSource.Equipment),
            UserRole.Assistant => new Actor("ai-assistant", role, EventSource.Mcp),
            _ => throw new ArgumentOutOfRangeException(nameof(role))
        };
    }

    // Each action would succeed with an allowed role. Returns the lot it was done to.
    private async Task<string> DoAsync(string action, Actor actor)
    {
        switch (action)
        {
            case "create":
                return await _calls.CreateLotAsync(25, actor);

            case "track in":
                await _calls.TrackInAsync("L0005", 10, "SPT-01", actor);
                return "L0005";

            case "track out":
                await _calls.TrackOutAsync("L0004", 2600m, actor);
                return "L0004";

            default:
                throw new ArgumentOutOfRangeException(nameof(action));
        }
    }
}
