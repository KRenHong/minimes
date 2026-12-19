namespace MiniMes.Web.Domain;

public enum LotEventType
{
    Created,
    TrackIn,
    TrackOut,
    Hold,
    Release,
    Rework,
    Scrap,
    Completed,
    DispositionRequested,
    DispositionRejected
}
