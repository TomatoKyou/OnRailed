namespace OnRailed.Api.Services
{
    public interface IModServiceRegistry
    {
        void Publish<TApi>(TApi instance) where TApi : class;

        bool TryGet<TApi>(out TApi api) where TApi : class;

        bool Contains<TApi>() where TApi : class;
    }
}
