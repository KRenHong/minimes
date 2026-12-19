using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MiniMes.Web.Domain;
using MiniMes.Web.Services;

namespace MiniMes.Tests;

// R9: all master data changes are for engineers only, checked in the service.
// R10: the AI assistant may never change master data. Q13: a machine (role Equipment) may only
// track out and report alarms. The line is emptied first, so every call below would succeed for an
// engineer; a refusal can only come from the role check.
[Collection(DatabaseCollection.Name)]
public class MasterDataRoleTests(MesTestDatabase database) : IAsyncLifetime
{
    public static readonly TheoryData<string> Methods = ["CreateVersion", "ActivateVersion", "AddStep", "RenameStep", "SaveQualifications"];

    public static readonly TheoryData<UserRole, string> RefusedCalls = BuildRefusedCalls();

    public async Task InitializeAsync()
    {
        await database.ResetAsync();

        // Test code only: an empty line, so R17 would allow adding a step.
        await using var db = database.CreateContext();
        var lots = await db.Lots.Where(l => l.Status != LotStatus.Completed && l.Status != LotStatus.Scrapped).ToListAsync();
        foreach (var lot in lots)
        {
            lot.Status = LotStatus.Scrapped;
            lot.CurrentStepId = null;
            lot.CurrentEquipmentId = null;
            lot.CurrentRecipeVersionId = null;
        }

        await db.SaveChangesAsync();
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    [Theory]
    [MemberData(nameof(RefusedCalls))]
    public async Task R9_R10_OnlyAnEngineer_MayCallAMasterDataWrite(UserRole role, string method)
    {
        var actor = role switch
        {
            UserRole.Operator => new Actor("op.lim", role, EventSource.Web),
            UserRole.Equipment => new Actor("SPT-02", role, EventSource.Equipment),
            _ => new Actor("ai-assistant", role, EventSource.Mcp)
        };
        var before = await ReadMasterDataAsync();

        var exception = await Assert.ThrowsAsync<DomainException>(() => CallAsync(method, actor));

        Assert.StartsWith("Only an engineer can", exception.Message);
        Assert.Equal(before, await ReadMasterDataAsync());
    }

    // The positive control: the same calls work for an engineer, and each one changes something.
    [Theory]
    [MemberData(nameof(Methods))]
    public async Task R9_Engineer_MayCallEveryMasterDataWrite(string method)
    {
        var before = await ReadMasterDataAsync();

        await CallAsync(method, DispositionCalls.Engineer);

        Assert.NotEqual(before, await ReadMasterDataAsync());
    }

    private static TheoryData<UserRole, string> BuildRefusedCalls()
    {
        var data = new TheoryData<UserRole, string>();
        foreach (var role in new[] { UserRole.Operator, UserRole.Equipment, UserRole.Assistant })
        {
            foreach (var method in new[] { "CreateVersion", "ActivateVersion", "AddStep", "RenameStep", "SaveQualifications" })
            {
                data.Add(role, method);
            }
        }

        return data;
    }

    private async Task CallAsync(string method, Actor actor)
    {
        await using var db = database.CreateContext();
        var service = new MasterDataService(db);
        switch (method)
        {
            case "CreateVersion":
                await service.CreateVersionAsync(20, 988m, 994m, 1000m, 1006m, 1012m, actor);
                break;
            case "ActivateVersion":
                await service.ActivateVersionAsync(20, 1, actor);
                break;
            case "AddStep":
                await service.AddStepAsync(new NewStep(60, "Final inspection", "Inspection", "INSPECT-STD", "Defect count", "defects", 0m, 0m, 0m, 3m, 5m), actor);
                break;
            case "RenameStep":
                await service.RenameStepAsync(20, "AlN piezo layer", "AlN layer", actor);
                break;
            case "SaveQualifications":
                List<MachineStep> grid =
                [
                    new("SPT-01", 10), new("SPT-02", 20), new("SPT-03", 20), new("LTH-01", 30), new("TRM-01", 40), new("PRB-01", 50), new("SPT-03", 30)
                ];
                await service.SaveQualificationsAsync(grid, actor);
                break;
            default:
                throw new ArgumentException($"Unknown method {method}");
        }
    }

    private async Task<string> ReadMasterDataAsync()
    {
        await using var db = database.CreateContext();
        return string.Join(Environment.NewLine,
            JsonSerializer.Serialize(await db.RouteSteps.AsNoTracking().OrderBy(s => s.Id).Select(s => new { s.Id, s.Sequence, s.Name, s.ShortName }).ToListAsync()),
            JsonSerializer.Serialize(await db.Recipes.AsNoTracking().OrderBy(r => r.Id).Select(r => new { r.Id, r.RouteStepId, r.Name }).ToListAsync()),
            JsonSerializer.Serialize(await db.RecipeVersions.AsNoTracking().OrderBy(v => v.Id).Select(v => new { v.Id, v.Version, v.IsActive, v.Lsl, v.Usl }).ToListAsync()),
            JsonSerializer.Serialize(await db.EquipmentQualifications.AsNoTracking().OrderBy(q => q.EquipmentId).ThenBy(q => q.RouteStepId).Select(q => new { q.EquipmentId, q.RouteStepId }).ToListAsync()));
    }
}
