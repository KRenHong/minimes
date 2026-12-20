using MiniMes.Web.Domain;

namespace MiniMes.Tests;

// R3, Q13 on Lot.TrackOut itself, without a database and without LotService's role check: a machine
// reports (source Equipment, user = machine code) only the lot it runs itself. Here both SPT-02 and
// SPT-03 are simulated, so being a simulated machine is not enough to report for another one.
public class EquipmentWrongMachineRulesTests
{
    private readonly TestLine _line = new();

    public EquipmentWrongMachineRulesTests()
    {
        _line.Spt02.IsSimulated = true;
        _line.Spt03.IsSimulated = true;
    }

    // R3: L0006 runs on SPT-02. The simulated SPT-03 may not report for it, not with a Pass and not with
    // a Fail. A Fail would otherwise hold the lot and block a machine.
    [Theory]
    [InlineData(1000)]
    [InlineData(1030)]
    public void R3_TrackOut_SourceEquipment_ByAnotherSimulatedMachine_IsRefusedAndChangesNothing(int measurement)
    {
        var lot = _line.CreateLotAtStep20("L0006");
        _line.TrackIn(lot, 20, _line.Spt02);
        var before = StateText.Of(lot);

        Assert.Throws<DomainException>(
            () => lot.TrackOut(measurement, _line.Route, "SPT-03", EventSource.Equipment, TestLine.Now));

        Assert.Equal(before, StateText.Of(lot));
        Assert.Equal(LotStatus.InProcess, lot.Status);
        Assert.Equal("SPT-02, needs check False, events 0", StateText.Of(_line.Spt02));
        Assert.Equal("SPT-03, needs check False, events 0", StateText.Of(_line.Spt03));
    }

    // R3: the other way round, on SPT-03, SPT-02 may not report. The machine code must be exact.
    [Theory]
    [InlineData("SPT-02")]
    [InlineData("spt-03")]
    [InlineData("SPT-03 ")]
    [InlineData("")]
    public void R3_TrackOut_SourceEquipment_WithAnyCodeButTheRunningMachine_IsRefused(string userName)
    {
        var lot = _line.CreateLotAtStep20("L0006");
        _line.TrackIn(lot, 20, _line.Spt03);
        var before = StateText.Of(lot);

        Assert.Throws<DomainException>(
            () => lot.TrackOut(1000m, _line.Route, userName, EventSource.Equipment, TestLine.Now));

        Assert.Equal(before, StateText.Of(lot));
    }

    // R3: a non-simulated machine (SPT-01) reporting with source Equipment for a lot on SPT-02 is
    // refused too.
    [Fact]
    public void R3_TrackOut_SourceEquipment_ByANormalMachine_ForALotOnASimulatedOne_IsRefused()
    {
        var lot = _line.CreateLotAtStep20("L0006");
        _line.TrackIn(lot, 20, _line.Spt02);
        var before = StateText.Of(lot);

        Assert.Throws<DomainException>(
            () => lot.TrackOut(1000m, _line.Route, "SPT-01", EventSource.Equipment, TestLine.Now));

        Assert.Equal(before, StateText.Of(lot));
    }

    // R3: the running machine itself still reports, also when another machine is simulated too.
    [Fact]
    public void R3_TrackOut_SourceEquipment_ByTheRunningSimulatedMachine_Works()
    {
        var lot = _line.CreateLotAtStep20("L0006");
        _line.TrackIn(lot, 20, _line.Spt03);

        var result = lot.TrackOut(1000m, _line.Route, "SPT-03", EventSource.Equipment, TestLine.Now);

        Assert.Equal(MeasurementResult.Pass, result);
        var trackOut = lot.Events.Last(e => e.Type == LotEventType.TrackOut);
        Assert.Equal(("SPT-03", EventSource.Equipment, _line.Spt03.Id), (trackOut.UserName, trackOut.Source, trackOut.EquipmentId));
    }
}
