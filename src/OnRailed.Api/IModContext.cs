using System.Collections.Generic;
using OnRailed.Api.Assets;
using OnRailed.Api.Audio;
using OnRailed.Api.Config;
using OnRailed.Api.Events;
using OnRailed.Api.Localization;
using OnRailed.Api.Network;
using OnRailed.Api.Registries;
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
        IModRegistries Registries { get; }
        INetworkService Network { get; }
        IModServiceRegistry Services { get; }
        IAssetService Assets { get; }
        IAudioService Audio { get; }
        ILocalizationService Localization { get; }
    }

    public interface IModPostContext
    {
        string ModId { get; }
        IModLogger Logger { get; }
        IReadOnlyList<ModMetadata> LoadedMods { get; }
        IEventBus Events { get; }
        IModRegistries Registries { get; }
        INetworkService Network { get; }
        IModServiceRegistry Services { get; }
        IAssetService Assets { get; }
        IAudioService Audio { get; }
        ILocalizationService Localization { get; }
    }
}
