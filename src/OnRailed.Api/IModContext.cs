using System.Collections.Generic;
using OnRailed.Api.Config;
using OnRailed.Api.Events;
using OnRailed.Api.Services;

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
        IEventBus Events { get; }
        IModServiceRegistry Services { get; }
    }

    public interface IModPostContext
    {
        string ModId { get; }
        IModLogger Logger { get; }
        IReadOnlyList<ModMetadata> LoadedMods { get; }
        IEventBus Events { get; }
        IModServiceRegistry Services { get; }
    }
}
