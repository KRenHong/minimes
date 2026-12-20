namespace MiniMes.Web.Equipment;

// The MES's end of the connection to the machines. The app has one of it (a singleton).
// SimulatedEquipmentGateway is the only implementation. A real one would use an HSMS/SECS library
// with TCP connections; LotService and EquipmentMessageHandler would not change.
public interface IEquipmentGateway
{
    // MES → machine, e.g. S2F41 (start) or S6F12 (acknowledged).
    Task SendAsync(SecsMessage message, CancellationToken cancellationToken = default);

    // Machine → MES: every message the machines send, in the order they sent it. The loop over it
    // waits for the next message and ends only when the app stops.
    IAsyncEnumerable<SecsMessage> ReadFromEquipmentAsync(CancellationToken cancellationToken);
}
