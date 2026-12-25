using System;

namespace OnRailed.Api.Events
{
    /// <summary>
    /// Mod-scoped publish/subscribe bus protected by per-mod exception isolation and circuit breaking.
    /// </summary>
    public interface IEventBus
    {
        /// <summary>Subscribes <paramref name="handler"/> to events of type <typeparamref name="TEvent"/>.</summary>
        IDisposable Subscribe<TEvent>(Action<TEvent> handler, EventPriority priority = EventPriority.Normal)
            where TEvent : class;

        /// <summary>Removes a previously registered handler for <typeparamref name="TEvent"/>.</summary>
        bool Unsubscribe<TEvent>(Action<TEvent> handler)
            where TEvent : class;
    }
}
