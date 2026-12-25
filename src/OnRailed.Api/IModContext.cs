using System.Collections.Generic;
using OnRailed.Api.Assets;
using OnRailed.Api.Audio;
using OnRailed.Api.Config;
using OnRailed.Api.Events;
using OnRailed.Api.Localization;
using OnRailed.Api.LowLevel;
using OnRailed.Api.Modifiers;
using OnRailed.Api.Network;
using OnRailed.Api.Registries;
using OnRailed.Api.Services;

namespace OnRailed.Api
{
    /// <summary>
    /// Mod-scoped initialization context passed to <see cref="IModEntrypoint.OnInitialize"/>.
    /// </summary>
    public interface IModContext
    {
        /// <summary>Gets the mod identifier from <c>onrailed.mod.json</c>.</summary>
        string ModId { get; }

        /// <summary>Gets the mod version string.</summary>
        string ModVersion { get; }

        /// <summary>Gets the absolute directory path of the mod.</summary>
        string ModDirectory { get; }

        /// <summary>Gets the immutable manifest metadata of the mod.</summary>
        ModMetadata Metadata { get; }

        /// <summary>Gets the mod-scoped structured logger.</summary>
        IModLogger Logger { get; }

        /// <summary>Gets the mod-scoped JSON configuration store.</summary>
        IModConfig Config { get; }

        /// <summary>Gets the mod-scoped event bus.</summary>
        IEventBus Events { get; }

        /// <summary>Gets the mod-scoped content, modifier, and upgrade registries.</summary>
        IModRegistries Registries { get; }

        /// <summary>Gets the vanilla train and wagon stat modifier registry (same instance as <see cref="IModRegistries.Modifiers"/>).</summary>
        IVanillaTrainModifierRegistry Modifiers { get; }

        /// <summary>Gets the extended Lv.4+ wagon upgrade and shop modifier registry (same instance as <see cref="IModRegistries.Upgrades"/>).</summary>
        IVanillaWagonUpgradeRegistry Upgrades { get; }

        /// <summary>Gets the mod-scoped Photon custom channel messaging service.</summary>
        INetworkService Network { get; }

        /// <summary>Gets the inter-mod typed service locator.</summary>
        IModServiceRegistry Services { get; }

        /// <summary>Gets the read-only mounted asset catalog service.</summary>
        IAssetService Assets { get; }

        /// <summary>Gets the libfmod-backed audio playback service.</summary>
        IAudioService Audio { get; }

        /// <summary>Gets the localization service integrated with vanilla <c>H.HU</c>.</summary>
        ILocalizationService Localization { get; }

        /// <summary>
        /// Attempts to retrieve the opt-in Low-Level Escape Hatch context for this mod.
        /// Returns <c>true</c> only when <c>onrailed.mod.json</c> declares <c>"usesLowLevelApi": true</c> and the GameBridge backend is active.
        /// </summary>
        /// <param name="lowLevel">Receives the mod-scoped <see cref="ILowLevelModContext"/> when permitted, or <c>null</c> otherwise.</param>
        /// <returns><c>true</c> if access was granted; otherwise <c>false</c>.</returns>
        bool TryGetLowLevel(out ILowLevelModContext lowLevel);
    }

    /// <summary>
    /// Mod-scoped post-initialization context passed to <see cref="IModEntrypoint.OnPostInitialize"/>
    /// after all registries have been frozen and dynamic entities emitted.
    /// </summary>
    public interface IModPostContext
    {
        /// <summary>Gets the mod identifier.</summary>
        string ModId { get; }

        /// <summary>Gets the mod-scoped structured logger.</summary>
        IModLogger Logger { get; }

        /// <summary>Gets the metadata of all successfully initialized mods.</summary>
        IReadOnlyList<ModMetadata> LoadedMods { get; }

        /// <summary>Gets the mod-scoped event bus.</summary>
        IEventBus Events { get; }

        /// <summary>Gets the frozen content registries.</summary>
        IModRegistries Registries { get; }

        /// <summary>Gets the frozen vanilla train/wagon modifier registry.</summary>
        IVanillaTrainModifierRegistry Modifiers { get; }

        /// <summary>Gets the frozen extended Lv.4+ wagon upgrade and shop modifier registry.</summary>
        IVanillaWagonUpgradeRegistry Upgrades { get; }

        /// <summary>Gets the mod-scoped Photon custom channel messaging service.</summary>
        INetworkService Network { get; }

        /// <summary>Gets the inter-mod typed service locator.</summary>
        IModServiceRegistry Services { get; }

        /// <summary>Gets the read-only mounted asset catalog service.</summary>
        IAssetService Assets { get; }

        /// <summary>Gets the libfmod-backed audio playback service.</summary>
        IAudioService Audio { get; }

        /// <summary>Gets the localization service integrated with vanilla <c>H.HU</c>.</summary>
        ILocalizationService Localization { get; }

        /// <summary>
        /// Attempts to retrieve the opt-in Low-Level Escape Hatch context for this mod.
        /// Returns <c>true</c> only when <c>onrailed.mod.json</c> declares <c>"usesLowLevelApi": true</c> and the GameBridge backend is active.
        /// </summary>
        /// <param name="lowLevel">Receives the mod-scoped <see cref="ILowLevelModContext"/> when permitted, or <c>null</c> otherwise.</param>
        /// <returns><c>true</c> if access was granted; otherwise <c>false</c>.</returns>
        bool TryGetLowLevel(out ILowLevelModContext lowLevel);
    }
}
