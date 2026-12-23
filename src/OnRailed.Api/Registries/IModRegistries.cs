using OnRailed.Api.Content;

namespace OnRailed.Api.Registries
{
    public interface IModRegistries
    {
        bool IsFrozen { get; }

        IModRegistry<ItemDefinition> Items { get; }
        IModRegistry<WagonDefinition> Wagons { get; }
        IModRegistry<LocomotiveDefinition> Locomotives { get; }
        IModRegistry<BiomeDefinition> Biomes { get; }
        IModRegistry<EntityDefinition> Entities { get; }
        IModRegistry<TileDefinition> Tiles { get; }
        IModRegistry<GameModeDefinition> GameModes { get; }
        IModRegistry<WeatherDefinition> Weather { get; }
        IModRegistry<UiScreenDefinition> UiScreens { get; }
    }
}
