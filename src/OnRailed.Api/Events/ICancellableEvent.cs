namespace OnRailed.Api.Events
{
    /// <summary>
    /// Implemented by events whose default game action can be cancelled by a subscriber.
    /// </summary>
    public interface ICancellableEvent
    {
        /// <summary>Gets or sets whether the underlying game action should be cancelled.</summary>
        bool IsCancelled { get; set; }
    }
}
