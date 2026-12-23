using System.Collections.Generic;
using OnRailed.Api.Config;

namespace OnRailed.Api
{
    public interface IModContext
    {
        string ModId { get; }
        string ModVersion { get; }
        string ModDirectory { get; }
        ModMetadata Metadata { get; }
        IModLogger Logger { get; }
        IModConfig Config { get; }
    }

    public interface IModPostContext
    {
        string ModId { get; }
        IModLogger Logger { get; }
        IReadOnlyList<ModMetadata> LoadedMods { get; }
    }
}
