using System;

namespace OnRailed.Api.Content
{
    /// <summary>
    /// Canonical <see cref="ResourceId"/> constants for vanilla Unrailed! locomotives, wagons, items, and modifier wildcards.
    /// </summary>
    public static class VanillaContentIds
    {
        /// <summary>Wildcard matching every locomotive when registering modifiers.</summary>
        public static readonly ResourceId AnyLocomotive = new ResourceId("unrailed", "any_locomotive");

        /// <summary>Wildcard matching every wagon when registering modifiers.</summary>
        public static readonly ResourceId AnyWagon = new ResourceId("unrailed", "any_wagon");

        /// <summary>The vanilla steam/train engine locomotive.</summary>
        public static readonly ResourceId SteamEngine = new ResourceId("unrailed", "steam_engine");

        /// <summary>Track crafting wagon (internal byte 0).</summary>
        public static readonly ResourceId CraftingWagon = new ResourceId("unrailed", "crafting_wagon");

        /// <summary>Dynamite wagon (internal byte 1).</summary>
        public static readonly ResourceId DynamiteWagon = new ResourceId("unrailed", "dynamite_wagon");

        /// <summary>Water tank wagon (internal byte 2).</summary>
        public static readonly ResourceId TankWagon = new ResourceId("unrailed", "tank_wagon");

        /// <summary>Ghost pass-through wagon (internal byte 3).</summary>
        public static readonly ResourceId GhostWagon = new ResourceId("unrailed", "ghost_wagon");

        /// <summary>Supercharger wagon (internal byte 4).</summary>
        public static readonly ResourceId SuperchargerWagon = new ResourceId("unrailed", "supercharger_wagon");

        /// <summary>Seed/terraforming wagon (internal byte 5).</summary>
        public static readonly ResourceId SeedWagon = new ResourceId("unrailed", "seed_wagon");

        /// <summary>Compass wagon (internal byte 6).</summary>
        public static readonly ResourceId CompassWagon = new ResourceId("unrailed", "compass_wagon");

        /// <summary>Light wagon (internal byte 7).</summary>
        public static readonly ResourceId LightWagon = new ResourceId("unrailed", "light_wagon");

        /// <summary>Storage wagon (canonical ID for internal byte 9).</summary>
        public static readonly ResourceId StorageWagon = new ResourceId("unrailed", "storage_wagon");

        /// <summary>Alias for <see cref="StorageWagon"/> matching the debug menu name <c>box_wagon</c>.</summary>
        public static readonly ResourceId BoxWagon = new ResourceId("unrailed", "box_wagon");

        /// <summary>Milk wagon (internal byte 10).</summary>
        public static readonly ResourceId MilkWagon = new ResourceId("unrailed", "milk_wagon");

        /// <summary>Transformer wagon (internal byte 12).</summary>
        public static readonly ResourceId TransformerWagon = new ResourceId("unrailed", "transformer_wagon");

        /// <summary>Brake wagon (internal byte 15).</summary>
        public static readonly ResourceId BrakeWagon = new ResourceId("unrailed", "brake_wagon");

        /// <summary>Versus cannon wagon (internal byte 16).</summary>
        public static readonly ResourceId VersusCannonWagon = new ResourceId("unrailed", "versus_cannon_wagon");

        /// <summary>Collector wagon (internal byte 17).</summary>
        public static readonly ResourceId CollectorWagon = new ResourceId("unrailed", "collector_wagon");

        /// <summary>Miner wagon (internal byte 18).</summary>
        public static readonly ResourceId MinerWagon = new ResourceId("unrailed", "miner_wagon");

        /// <summary>Slot machine wagon (internal byte 19).</summary>
        public static readonly ResourceId SlotWagon = new ResourceId("unrailed", "slot_wagon");

        /// <summary>Bucket buff wagon (internal byte 20).</summary>
        public static readonly ResourceId BucketBuffWagon = new ResourceId("unrailed", "bucket_buff_wagon");

        /// <summary>Wood commodity item.</summary>
        public static readonly ResourceId Wood = new ResourceId("unrailed", "wood");

        /// <summary>Iron commodity item.</summary>
        public static readonly ResourceId Iron = new ResourceId("unrailed", "iron");

        /// <summary>Rail track item.</summary>
        public static readonly ResourceId Track = new ResourceId("unrailed", "track");

        /// <summary>Dynamite explosive item.</summary>
        public static readonly ResourceId Dynamite = new ResourceId("unrailed", "dynamite");

        /// <summary>Water bucket tool item.</summary>
        public static readonly ResourceId Bucket = new ResourceId("unrailed", "bucket");

        /// <summary>Wood-chopping axe tool item.</summary>
        public static readonly ResourceId Axe = new ResourceId("unrailed", "axe");

        /// <summary>Rock-mining pickaxe tool item.</summary>
        public static readonly ResourceId Pickaxe = new ResourceId("unrailed", "pickaxe");

        /// <summary>
        /// Normalizes known vanilla wagon ID aliases (such as <c>unrailed:box_wagon</c> to <c>unrailed:storage_wagon</c>).
        /// </summary>
        /// <param name="id">The input wagon <see cref="ResourceId"/>.</param>
        /// <returns>The canonical <see cref="ResourceId"/>.</returns>
        public static ResourceId NormalizeWagonId(ResourceId id)
        {
            if (id == BoxWagon)
            {
                return StorageWagon;
            }
            return id;
        }
    }
}
