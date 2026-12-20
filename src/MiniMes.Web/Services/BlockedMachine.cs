namespace MiniMes.Web.Services;

// A machine that an engineer must check (R5, R14), why it was blocked, and the completed lots that ran on it.
// Those lots have left the line, so they cannot be held, only reviewed.
// FailReason: the newest Blocked event (R5, a failed measurement) since the machine was last cleared.
// AlarmReason: the newest Alarm event (R14) since then. Null when there is none. Both can be set: a
// machine that failed a lot can also report an alarm before anyone checks it.
public record BlockedMachine(string Code, string? FailReason, string? AlarmReason, List<string> LotsToReview)
{
    // R5: the completed lots are reviewed because of a failed measurement, not because of an alarm.
    public bool HasFail => FailReason is not null;

    public bool HasAlarm => AlarmReason is not null;

    // The first reason to show: the failed measurement, else the alarm.
    public string? Reason => FailReason ?? AlarmReason;
}
