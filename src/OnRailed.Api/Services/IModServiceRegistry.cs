namespace OnRailed.Api.Services
{
    /// <summary>
    /// Typed service locator enabling decoupled inter-mod API sharing.
    /// </summary>
    public interface IModServiceRegistry
    {
        /// <summary>Publishes a singleton API implementation under <typeparamref name="TApi"/>.</summary>
        void Publish<TApi>(TApi instance) where TApi : class;

        /// <summary>Attempts to resolve a published service implementing <typeparamref name="TApi"/>.</summary>
        bool TryGet<TApi>(out TApi api) where TApi : class;

        /// <summary>Returns whether a service implementing <typeparamref name="TApi"/> is registered.</summary>
        bool Contains<TApi>() where TApi : class;
    }
}
