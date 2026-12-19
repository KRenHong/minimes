namespace MiniMes.Web.Services;

// The number of track-outs in one hour of the day, local time. Hour 9 is 09:00 to 09:59.
public record HourCount(int Hour, int Count);
