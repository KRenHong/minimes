using System.Threading.Channels;

namespace MiniMes.Web.Equipment;

// Two in-memory queues instead of a network connection: one for each direction. A Channel is a
// queue that is safe to use from several threads, and a reader can wait for the next item without
// blocking a thread.
// The interface is the MES's side. The two extra methods are the machine's side, and only
// EquipmentSimulator uses them.
public class SimulatedEquipmentGateway : IEquipmentGateway
{
    // Unbounded: writing never waits. The demo sends a handful of messages.
    private readonly Channel<SecsMessage> _toEquipment = Channel.CreateUnbounded<SecsMessage>();
    private readonly Channel<SecsMessage> _toHost = Channel.CreateUnbounded<SecsMessage>();

    public async Task SendAsync(SecsMessage message, CancellationToken cancellationToken = default)
    {
        await _toEquipment.Writer.WriteAsync(message, cancellationToken);
    }

    public IAsyncEnumerable<SecsMessage> ReadFromEquipmentAsync(CancellationToken cancellationToken)
    {
        return _toHost.Reader.ReadAllAsync(cancellationToken);
    }

    // The machine reads what the MES sent.
    public IAsyncEnumerable<SecsMessage> ReadFromHostAsync(CancellationToken cancellationToken)
    {
        return _toEquipment.Reader.ReadAllAsync(cancellationToken);
    }

    // The machine sends to the MES.
    public async Task SendToHostAsync(SecsMessage message, CancellationToken cancellationToken = default)
    {
        await _toHost.Writer.WriteAsync(message, cancellationToken);
    }
}
