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

    // One machine with the steps it is qualified for. Null when there is no such machine.
    public async Task<Domain.Equipment?> GetMachineAsync(string machineCode)
    {
        return await db.Equipment
            .AsNoTracking()
            .Include(e => e.Qualifications).ThenInclude(q => q.RouteStep)
            .SingleOrDefaultAsync(e => e.Code == machineCode);
    }

    // The log of one machine, newest first.
    public async Task<List<EquipmentMessage>> GetMessagesAsync(string machineCode, int count)
    {
        return await db.EquipmentMessages
            .AsNoTracking()
            .Include(m => m.Lot)
            .Where(m => m.Equipment.Code == machineCode)
            .OrderByDescending(m => m.Id)
            .Take(count)
            .ToListAsync();
    }

    // R14: the newest alarm of a machine, also when it was cleared since. Null when it never had one.
    public async Task<EquipmentEvent?> GetLastAlarmAsync(string machineCode)
    {
        return await db.EquipmentEvents
            .AsNoTracking()
            .Where(e => e.Equipment.Code == machineCode && e.Type == EquipmentEventType.Alarm)
            .OrderByDescending(e => e.Id)
            .FirstOrDefaultAsync();
    }

    // The lots in process on a machine. A machine runs one lot at a time in this demo, but nothing
    // in the data model says so, so this is a list.
    public async Task<List<string>> GetRunningLotNumbersAsync(int machineId)
    {
        return await db.Lots
            .Where(l => l.Status == LotStatus.InProcess && l.CurrentEquipmentId == machineId)
            .OrderBy(l => l.LotNumber)
            .Select(l => l.LotNumber)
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
