using MiniMes.Web.Equipment;

namespace MiniMes.Tests;

// A gateway without a machine behind it. It only remembers what the MES sent, so a test can check
// that LotService sends the start command (R13) after its save (R7). Nothing ever comes back.
public class RecordingGateway : IEquipmentGateway
{
    public List<SecsMessage> Sent { get; } = [];

    public Task SendAsync(SecsMessage message, CancellationToken cancellationToken = default)
    {
        Sent.Add(message);
        return Task.CompletedTask;
    }

    public IAsyncEnumerable<SecsMessage> ReadFromEquipmentAsync(CancellationToken cancellationToken)
    {
        throw new NotSupportedException("No machine answers in these tests.");
    }
}
