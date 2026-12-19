namespace MiniMes.Web.Domain;

// Which way an action entered the MES.
public enum EventSource
{
    Web,
    Mcp,
    System,
    Equipment
}
