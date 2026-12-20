using ModelContextProtocol;

namespace MiniMes.Web.Mcp;

// Checks for tool arguments that the AI did not fill in. The parameters are non-nullable strings, so
// the schema marks them required, but a client can still send null or "". Without these checks the
// answer would be "There is no lot ." instead of saying what is missing.
public static class McpInput
{
    public static void CheckLotNumber(string lotNumber)
    {
        if (string.IsNullOrWhiteSpace(lotNumber))
        {
            throw new McpException("Give a lot number, e.g. L0003.");
        }
    }

    public static void CheckMachineCode(string machineCode)
    {
        if (string.IsNullOrWhiteSpace(machineCode))
        {
            throw new McpException("Give a machine code, e.g. SPT-02.");
        }
    }
}
