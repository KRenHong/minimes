using Microsoft.EntityFrameworkCore;
using MiniMes.Web.Data;
using MiniMes.Web.Domain;
using MiniMes.Web.Equipment;

namespace MiniMes.Web.Services;

// For the Equipment page: the simulator's controls and the message log. The settings live in the
// singleton SimulatorState; this service checks the role and the machine before it changes them.
public class EquipmentService(MesDbContext db, SimulatorState simulatorState)
{
    public SimulatedResult GetNextResult(string machineCode)
    {
        return simulatorState.GetNextResult(machineCode);
    }

    // Runs that a simulated machine has started and not reported yet.
    public List<PendingRun> GetPendingRuns()
    {
        return simulatorState.GetPendingRuns();
    }

    // R9, R13: only an engineer chooses what the simulated machine measures next.
    public async Task SetNextResultAsync(string machineCode, SimulatedResult result, Actor actor)
    {
        EngineerCheck.Require(actor, "change what the simulated machine measures next");

        // A form can post any text. Enum.IsDefined refuses a number that is not one of the three.
        if (!Enum.IsDefined(result))
        {
            throw new DomainException("Choose Normal, Drift or Out of spec.");
        }

        await CheckSimulatedAsync(machineCode);
        simulatorState.SetNextResult(machineCode, result);
    }

    // R9, R14: only an engineer can make the simulated machine send an alarm.
    public async Task SendAlarmAsync(string machineCode, Actor actor)
    {
        EngineerCheck.Require(actor, "make the simulated machine send an alarm");
        await CheckSimulatedAsync(machineCode);
        simulatorState.RequestAlarm(machineCode);
    }

    // R8: the log, newest first. The Id is the order in which the rows were added.
    public async Task<List<EquipmentMessage>> GetMessagesAsync(int count)
    {
        return await db.EquipmentMessages
            .AsNoTracking()
            .Include(m => m.Equipment)
            .Include(m => m.Lot)
            .OrderByDescending(m => m.Id)
            .Take(count)
            .ToListAsync();
    }

    private async Task CheckSimulatedAsync(string machineCode)
    {
        var machine = await db.Equipment.AsNoTracking().SingleOrDefaultAsync(e => e.Code == machineCode)
            ?? throw new DomainException($"There is no machine {machineCode}.");

        if (!machine.IsSimulated)
        {
            throw new DomainException($"{machineCode} is a real machine. Only a simulated machine has these controls.");
        }
    }
}
