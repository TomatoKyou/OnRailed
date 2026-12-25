using OnRailed.Api.Content;
using OnRailed.Api.Modifiers;

namespace OnRailed.Api.Registries
{
    /// <summary>
    /// Root container exposing all content, modifier, and upgrade registries for a mod.
    /// Registrations are only permitted during <see cref="IModEntrypoint.OnInitialize"/>.
    /// </summary>
    public interface IModRegistries
    {
        /// <summary>Gets whether all registries have been frozen after initialization.</summary>
        bool IsFrozen { get; }

        /// <summary>Gets the custom item registry.</summary>
        IModRegistry<ItemDefinition> Items { get; }

        /// <summary>Gets the custom wagon registry.</summary>
        IModRegistry<WagonDefinition> Wagons { get; }

        /// <summary>Gets the custom locomotive registry.</summary>
        IModRegistry<LocomotiveDefinition> Locomotives { get; }

        /// <summary>Gets the custom biome registry.</summary>
        IModRegistry<BiomeDefinition> Biomes { get; }

        /// <summary>Gets the custom entity registry.</summary>
        IModRegistry<EntityDefinition> Entities { get; }

        /// <summary>Gets the custom tile registry.</summary>
        IModRegistry<TileDefinition> Tiles { get; }

        /// <summary>Gets the custom game mode registry.</summary>
        IModRegistry<GameModeDefinition> GameModes { get; }

        /// <summary>Gets the custom weather registry.</summary>
        IModRegistry<WeatherDefinition> Weather { get; }

        /// <summary>Gets the custom JSON UI screen registry.</summary>
        IModRegistry<UiScreenDefinition> UiScreens { get; }

        /// <summary>Gets the attachable wagon module registry.</summary>
        IModRegistry<WagonModuleDefinition> WagonModules { get; }

        /// <summary>Gets the vanilla and custom locomotive/wagon stat modifier registry.</summary>
        IVanillaTrainModifierRegistry Modifiers { get; }

        /// <summary>Gets the extended Lv.4+ wagon upgrade tier and shop offer modifier registry.</summary>
        IVanillaWagonUpgradeRegistry Upgrades { get; }
    }
}
