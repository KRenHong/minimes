namespace MiniMes.Web.Services;

// R9, R10: who may do what. People choose Operator or Engineer in the page header. Equipment is
// a machine that reports its own result, Assistant is the AI.
public enum UserRole
{
    Operator,
    Engineer,
    Equipment,
    Assistant
}
