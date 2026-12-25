using System;
using System.IO;
using OnRailed.Api;
using OnRailed.Api.Audio;
using OnRailed.Api.Config;
using OnRailed.Api.Content;
using OnRailed.Api.Events;
using OnRailed.Api.LowLevel;
using OnRailed.Api.Modifiers;

namespace OnRailed.Mods.TimeRewindWagon
{
    /// <summary>
    /// Entrypoint for the multiplayer-compatible Time Rewind Wagon (Rubik's Cube Wagon) mod.
    /// </summary>
    public sealed class TimeRewindWagonMod : IModEntrypoint
    {
        public const string ModId = "time_rewind_wagon";

        public static readonly ResourceId RubiksWagonId = new ResourceId(ModId, "rubiks_wagon");
        public static readonly ResourceId WagonBaseModelId = new ResourceId(ModId, "rubiks_wagon_base");
        public static readonly ResourceId WagonUpgradeLv2ModelId = new ResourceId(ModId, "rubiks_wagon_upgrade_lv2");
        public static readonly ResourceId WagonUpgradeLv3ModelId = new ResourceId(ModId, "rubiks_wagon_upgrade_lv3");
        public static readonly ResourceId RewindStartSeId = new ResourceId(ModId, "rewind_start");
        public static readonly ResourceId RewindEndSeId = new ResourceId(ModId, "rewind_end");
        public static readonly ResourceId CubeSolveLockSeId = new ResourceId(ModId, "cube_solve_lock");
        public static readonly ResourceId[] CubeTurnSeIds = BuildCubeTurnSeIds();
        public static readonly ResourceId[] CubieModelIds = BuildCubieModelIds();

        private IModLogger _logger;
        private IAudioService _audio;
        private IConfigEntry<bool> _cfgAddToStartingTrain;
        private IConfigEntry<bool> _cfgStartAtMaxUpgrade;
        private IConfigEntry<bool> _cfgPauseDuringSolving;
        private IConfigEntry<float> _cfgRewindHistorySeconds;
        private IConfigEntry<float> _cfgArmedWindowSeconds;
        private IConfigEntry<float> _cfgCooldownSeconds;
        private IConfigEntry<float> _cfgCooldownBoostSecondsPerMaterial;
        private IConfigEntry<float> _cfgCooldownBoostMultiplier;
        private IConfigEntry<float> _cfgSeVolume;
        private string _modRootDirectory;
        private TimeRewindController _controller;

        private static Func<bool> _startAtMaxUpgradeGetter;
        internal static bool IsStartAtMaxUpgradeEnabled() => _startAtMaxUpgradeGetter != null && _startAtMaxUpgradeGetter();

        private static ResourceId[] BuildCubeTurnSeIds()
        {
            var ids = new ResourceId[5];
            for (int i = 0; i < 5; i++)
            {
                ids[i] = new ResourceId(ModId, "cube_turn_" + i);
            }
            return ids;
        }

        private static ResourceId[] BuildCubieModelIds()
        {
            var ids = new ResourceId[27];
            for (int i = 0; i < 27; i++)
            {
                ids[i] = new ResourceId(ModId, "cubie_" + i.ToString("D2"));
            }
            return ids;
        }

        public void OnInitialize(IModContext context)
        {
            _logger = context.Logger;
            _audio = context.Audio;
            _modRootDirectory = Path.GetDirectoryName(typeof(TimeRewindWagonMod).Assembly.Location);

            // 1. Bind configuration (HostEnforced for gameplay rules, LocalOnly for SE volume)
            _cfgAddToStartingTrain = context.Config.Bind(
                "Gameplay",
                "add_to_starting_train",
                false,
                "Append the Time Rewind Wagon to the starting train tail (off by default for normal shop progression).",
                SyncPolicy.HostEnforced);
            _cfgStartAtMaxUpgrade = context.Config.Bind(
                "Gameplay",
                "start_at_max_upgrade",
                false,
                "Spawn the Time Rewind Wagon at maximum upgrade level (Lv.3) from the start.",
                SyncPolicy.HostEnforced);
            _startAtMaxUpgradeGetter = () => _cfgStartAtMaxUpgrade != null && _cfgStartAtMaxUpgrade.Value;
            _cfgPauseDuringSolving = context.Config.Bind(
                "Gameplay",
                "pause_simulation_during_solving",
                true,
                "Pause train movement, overheat, and AI during the 2-second grayscale solve phase so the train cannot derail while inputs are locked.",
                SyncPolicy.HostEnforced);
            _cfgRewindHistorySeconds = context.Config.Bind(
                "Gameplay",
                "rewind_history_seconds",
                60.0f,
                "Number of seconds of gameplay history rewound during the 5-second rewind phase (60s => 12x speed).",
                SyncPolicy.HostEnforced);
            _cfgArmedWindowSeconds = context.Config.Bind(
                "Gameplay",
                "armed_window_seconds",
                5.0f,
                "Seconds the wagon remains interactable after a player dashes into it.",
                SyncPolicy.HostEnforced);
            _cfgCooldownSeconds = context.Config.Bind(
                "Gameplay",
                "cooldown_seconds",
                600.0f,
                "Cooldown duration in seconds after each time rewind.",
                SyncPolicy.HostEnforced);
            _cfgCooldownBoostSecondsPerMaterial = context.Config.Bind(
                "Gameplay",
                "cooldown_boost_seconds_per_material",
                5.0f,
                "Seconds of accelerated cooldown gained per Wood or Iron fed into the wagon.",
                SyncPolicy.HostEnforced);
            _cfgCooldownBoostMultiplier = context.Config.Bind(
                "Gameplay",
                "cooldown_boost_multiplier",
                3.0f,
                "Cooldown timer speed multiplier while material acceleration is active.",
                SyncPolicy.HostEnforced);
            _cfgSeVolume = context.Config.Bind(
                "Audio",
                "se_volume",
                1.0f,
                "Volume multiplier for rewind start and end sound effects.",
                SyncPolicy.LocalOnly);
            context.Config.Save();

            // 2. Register the custom Rubik's Cube Time Rewind Wagon
            WagonDefinition def = new WagonDefinition.Builder(WagonBaseModelId, () => new RubiksWagonBehavior())
                .WithFootprint(1.6f, 0.9f)
                .WithMaxLevel(3)
                .WithStorageCapacity(1)
                .WithOverheatThreshold(25f)
                .WithLightRadius(0f)
                .WithBotArchetype(BotInteractionArchetype.None)
                .WithShopRule(new WagonShopRule.Builder(1)
                    .WithSelectionWeight(1.0f)
                    .WithMinStationIndex(0)
                    .WithUniquePerTrain(true)
                    .Build())
                .WithDisplayNameKey("time_rewind_wagon.rubiks_wagon.name")
                .WithDescriptionKey("time_rewind_wagon.rubiks_wagon.desc")
                .Build();
            context.Registries.Wagons.Register(RubiksWagonId, def);

            // 3. Register high-level StartingTrainModifier so the wagon is ready from the start when enabled in config
            context.Modifiers.RegisterStartingTrainModifier(
                new TimeRewindStartingTrainModifier(
                    () => _cfgAddToStartingTrain.Value,
                    () => _cfgStartAtMaxUpgrade.Value),
                EventPriority.Normal);

            _logger.Info("TimeRewindWagon initialized (addToStartingTrain=" + _cfgAddToStartingTrain.Value + ", startAtMaxUpgrade=" + _cfgStartAtMaxUpgrade.Value + ").");
        }

        public void OnPostInitialize(IModPostContext context)
        {
            if (!context.TryGetLowLevel(out ILowLevelModContext lowLevel))
            {
                _logger?.Error("TimeRewindWagon requires usesLowLevelApi: true in onrailed.mod.json.");
                return;
            }

            _controller = new TimeRewindController(
                lowLevel,
                _audio,
                _modRootDirectory,
                () => _cfgPauseDuringSolving.Value,
                () => _cfgRewindHistorySeconds.Value,
                () => _cfgArmedWindowSeconds.Value,
                () => _cfgCooldownSeconds.Value,
                () => _cfgCooldownBoostSecondsPerMaterial.Value,
                () => _cfgCooldownBoostMultiplier.Value,
                () => _cfgSeVolume.Value,
                _logger);

            _logger?.Info("TimeRewindWagon post-initialization complete.");
        }

        public void OnShutdown()
        {
            try { _controller?.Dispose(); } catch { }
            _controller = null;
        }
    }

    internal sealed class TimeRewindStartingTrainModifier : StartingTrainModifier
    {
        private readonly Func<bool> _isEnabled;
        private readonly Func<bool> _startAtMaxUpgrade;

        public TimeRewindStartingTrainModifier(Func<bool> isEnabled, Func<bool> startAtMaxUpgrade)
        {
            _isEnabled = isEnabled;
            _startAtMaxUpgrade = startAtMaxUpgrade;
        }

        public override void OnBuildStartingTrain(IStartingTrainContext context)
        {
            if (_isEnabled == null || !_isEnabled()) return;

            for (int i = 0; i < context.Wagons.Count; i++)
            {
                if (context.Wagons[i].WagonId == TimeRewindWagonMod.RubiksWagonId)
                {
                    return;
                }
            }
            int initialLevel = (_startAtMaxUpgrade != null && _startAtMaxUpgrade()) ? 3 : 1;
            context.AppendWagon(TimeRewindWagonMod.RubiksWagonId, initialLevel);
        }
    }

    public sealed class RubiksWagonBehavior : WagonBehavior
    {
        public override void OnAttached(IWagonInstance self, ITrain train)
        {
            if (TimeRewindWagonMod.IsStartAtMaxUpgradeEnabled() && self != null && self.Level < self.MaxLevel)
            {
                self.Level = self.MaxLevel;
            }
            TimeRewindController.Instance?.RegisterWagon(self);
        }

        public override void OnTick(IWagonInstance self, IWorldContext world, GameTick tick)
        {
            TimeRewindController.Instance?.OnWagonTick(self, world, tick);
        }

        public override bool CanAcceptItem(IWagonInstance self, ResourceId itemId)
        {
            TimeRewindController ctrl = TimeRewindController.Instance;
            return ctrl != null && ctrl.CanAcceptCooldownMaterial(itemId);
        }

        public override void OnItemStored(IWagonInstance self, ResourceId itemId)
        {
            TimeRewindController.Instance?.OnCooldownMaterialStored(self, itemId);
        }

        public override bool CanPlayerInteract(IWagonInstance self, IPlayer player, IItemStack handItem)
        {
            TimeRewindController ctrl = TimeRewindController.Instance;
            return player != null && ctrl != null && ctrl.Phase == RewindPhase.Armed;
        }

        public override void OnPlayerInteract(IWagonInstance self, IPlayer player, IItemStack handItem)
        {
            TimeRewindController.Instance?.OnInteractRequested(self);
        }

        public override void OnRenderParts(IWagonInstance self, IModelRenderer renderer)
        {
            TimeRewindController ctrl = TimeRewindController.Instance;
            if (ctrl != null)
            {
                ctrl.EnsureWagonReference(self);
                ctrl.OnRenderWagonParts(self, renderer);
            }
        }

        public override void OnRemoved(IWagonInstance self)
        {
            self.ClearFloatingText();
            self.SetParticleEmitter(ParticlePreset.Sparks, false, Float3.Zero, Float3.Zero);
            TimeRewindController.Instance?.UnregisterWagon(self);
        }
    }
}
