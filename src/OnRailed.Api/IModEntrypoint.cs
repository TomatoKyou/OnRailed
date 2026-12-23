namespace OnRailed.Api
{
    public interface IModEntrypoint
    {
        void OnInitialize(IModContext context);
        void OnPostInitialize(IModPostContext context);
        void OnShutdown();
    }
}
