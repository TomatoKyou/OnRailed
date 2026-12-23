using System;

namespace OnRailed.Api.Events
{
    public interface IEventBus
    {
        IDisposable Subscribe<TEvent>(Action<TEvent> handler, EventPriority priority = EventPriority.Normal)
            where TEvent : class;

        bool Unsubscribe<TEvent>(Action<TEvent> handler)
            where TEvent : class;
    }
}
