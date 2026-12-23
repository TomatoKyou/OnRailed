namespace OnRailed.Api.Events
{
    public interface ICancellableEvent
    {
        bool IsCancelled { get; set; }
    }
}
