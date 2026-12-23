namespace OnRailed.Api
{
    public interface IModContext
    {
        string ModId { get; }
        string ModVersion { get; }
        string ModDirectory { get; }
        IModLogger Logger { get; }
    }

    public interface IModPostContext
    {
        string ModId { get; }
        IModLogger Logger { get; }
    }
}
