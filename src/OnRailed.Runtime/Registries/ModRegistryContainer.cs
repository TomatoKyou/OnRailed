using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using OnRailed.Api;
using OnRailed.Api.Content;
using OnRailed.Api.Modifiers;
using OnRailed.Api.Registries;
using OnRailed.Runtime.Modifiers;

namespace OnRailed.Runtime.Registries
{
    public sealed class ModRegistry<TDefinition> where TDefinition : class
    {
        private readonly object _sync = new object();
        private readonly SortedDictionary<ResourceId, RegisteredItem> _items =
            new SortedDictionary<ResourceId, RegisteredItem>();
        private readonly object _sharedEntitySync;
        private readonly Dictionary<ResourceId, string> _sharedEntityOwners;
        private IReadOnlyCollection<KeyValuePair<ResourceId, TDefinition>> _frozenSnapshot;
        private volatile bool _isFrozen;

        public string RegistryKey { get; }
        public bool IsGameplayRegistry { get; }
        public bool IsFrozen => _isFrozen;

        public ModRegistry(
            string registryKey,
            bool isGameplayRegistry,
            object sharedEntitySync = null,
            Dictionary<ResourceId, string> sharedEntityOwners = null)
        {
            RegistryKey = registryKey ?? throw new ArgumentNullException(nameof(registryKey));
            IsGameplayRegistry = isGameplayRegistry;
            _sharedEntitySync = sharedEntitySync;
            _sharedEntityOwners = sharedEntityOwners;
        }

        public int Count
        {
            get
            {
                lock (_sync)
                {
                    return _items.Count;
                }
            }
        }

        public bool Contains(ResourceId id)
        {
            if (!id.IsValid) return false;
            lock (_sync)
            {
                return _items.ContainsKey(id);
            }
        }

        public bool TryGet(ResourceId id, out TDefinition definition)
        {
            if (!id.IsValid)
            {
                definition = null;
                return false;
            }

            lock (_sync)
            {
                if (_items.TryGetValue(id, out RegisteredItem item))
                {
                    definition = item.Definition;
                    return true;
                }
            }

            definition = null;
            return false;
        }

        public IReadOnlyCollection<KeyValuePair<ResourceId, TDefinition>> Entries
        {
            get
            {
                if (_isFrozen && _frozenSnapshot != null)
                {
                    return _frozenSnapshot;
                }

                lock (_sync)
                {
                    return BuildSnapshotUnsafe();
                }
            }
        }

        public void Register(string ownerModId, ModEnvironment modEnvironment, ResourceId id, TDefinition definition)
        {
            if (string.IsNullOrWhiteSpace(ownerModId))
                throw new ArgumentException("ownerModId must be non-empty.", nameof(ownerModId));
            if (!id.IsValid)
                throw new ArgumentException("ResourceId must be valid.", nameof(id));
            if (definition == null)
                throw new ArgumentNullException(nameof(definition));

            if (string.Equals(id.Namespace, "onrailed", StringComparison.Ordinal) ||
                string.Equals(id.Namespace, "unrailed", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "Registry '" + RegistryKey + "': Namespace '" + id.Namespace + "' is reserved and cannot be registered by mods.");
            }

            if (!string.Equals(id.Namespace, ownerModId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "Registry '" + RegistryKey + "': Mod '" + ownerModId + "' cannot register '" + id +
                    "' under foreign namespace '" + id.Namespace + "'.");
            }

            // Design Section 8: Only "both" mods may register custom gameplay content/entities/biomes.
            // "client" is presentation/UI only, and "host" is strictly host-authority rule changes within vanilla entity bounds.
            if (IsGameplayRegistry && modEnvironment != ModEnvironment.Both)
            {
                throw new InvalidOperationException(
                    "Registry '" + RegistryKey + "': Mod '" + ownerModId + "' (environment: \"" + modEnvironment +
                    "\") is forbidden from registering custom gameplay content ('" + id + "'); environment must be \"both\".");
            }

            lock (_sync)
            {
                if (_isFrozen)
                {
                    throw new InvalidOperationException(
                        "Registry '" + RegistryKey + "' is frozen; registration of '" + id + "' is only permitted during OnInitialize.");
                }

                if (_items.TryGetValue(id, out RegisteredItem existing))
                {
                    throw new InvalidOperationException(
                        "Registry '" + RegistryKey + "': Duplicate ResourceId '" + id + "' (already registered by '" + existing.OwnerModId + "').");
                }

                if (_sharedEntitySync != null && _sharedEntityOwners != null)
                {
                    lock (_sharedEntitySync)
                    {
                        if (_sharedEntityOwners.TryGetValue(id, out string existingRegistry))
                        {
                            throw new InvalidOperationException(
                                "Registry '" + RegistryKey + "': ResourceId '" + id +
                                "' is already registered in replicable entity registry '" + existingRegistry + "'.");
                        }
                        _sharedEntityOwners[id] = RegistryKey;
                    }
                }

                _items[id] = new RegisteredItem(ownerModId, definition);
            }
        }

        public void UnregisterAllForMod(string modId)
        {
            if (string.IsNullOrEmpty(modId)) return;

            lock (_sync)
            {
                if (_isFrozen) return;

                var toRemove = new List<ResourceId>();
                foreach (KeyValuePair<ResourceId, RegisteredItem> kvp in _items)
                {
                    if (string.Equals(kvp.Value.OwnerModId, modId, StringComparison.Ordinal))
                    {
                        toRemove.Add(kvp.Key);
                    }
                }

                for (int i = 0; i < toRemove.Count; i++)
                {
                    _items.Remove(toRemove[i]);
                }

                if (toRemove.Count > 0 && _sharedEntitySync != null && _sharedEntityOwners != null)
                {
                    lock (_sharedEntitySync)
                    {
                        for (int i = 0; i < toRemove.Count; i++)
                        {
                            _sharedEntityOwners.Remove(toRemove[i]);
                        }
                    }
                }
            }
        }

        public void Freeze()
        {
            lock (_sync)
            {
                if (_isFrozen) return;
                _frozenSnapshot = BuildSnapshotUnsafe();
                _isFrozen = true;
            }
        }

        private IReadOnlyCollection<KeyValuePair<ResourceId, TDefinition>> BuildSnapshotUnsafe()
        {
            var list = new List<KeyValuePair<ResourceId, TDefinition>>(_items.Count);
            foreach (KeyValuePair<ResourceId, RegisteredItem> kvp in _items)
            {
                list.Add(new KeyValuePair<ResourceId, TDefinition>(kvp.Key, kvp.Value.Definition));
            }
            return new ReadOnlyCollection<KeyValuePair<ResourceId, TDefinition>>(list);
        }

        private sealed class RegisteredItem
        {
            public string OwnerModId { get; }
            public TDefinition Definition { get; }

            public RegisteredItem(string ownerModId, TDefinition definition)
            {
                OwnerModId = ownerModId;
                Definition = definition;
            }
        }
    }

    public sealed class ModRegistryContainer
    {
        private readonly object _replicableIdSync = new object();
        private readonly Dictionary<ResourceId, string> _replicableIdOwners = new Dictionary<ResourceId, string>();
        private readonly IModLogger _logger;
        private volatile bool _isFrozen;

        public bool IsFrozen => _isFrozen;

        public ModRegistry<ItemDefinition> Items { get; }
        public ModRegistry<WagonDefinition> Wagons { get; }
        public ModRegistry<LocomotiveDefinition> Locomotives { get; }
        public ModRegistry<BiomeDefinition> Biomes { get; } = new ModRegistry<BiomeDefinition>("biomes", isGameplayRegistry: true);
        public ModRegistry<EntityDefinition> Entities { get; }
        public ModRegistry<TileDefinition> Tiles { get; }
        public ModRegistry<GameModeDefinition> GameModes { get; } = new ModRegistry<GameModeDefinition>("gamemodes", isGameplayRegistry: true);
        public ModRegistry<WeatherDefinition> Weather { get; } = new ModRegistry<WeatherDefinition>("weather", isGameplayRegistry: true);
        public ModRegistry<UiScreenDefinition> UiScreens { get; } = new ModRegistry<UiScreenDefinition>("uiscreens", isGameplayRegistry: false);
        public ModRegistry<WagonModuleDefinition> WagonModules { get; } = new ModRegistry<WagonModuleDefinition>("wagon_modules", isGameplayRegistry: true);
        public VanillaTrainModifierStore Modifiers { get; }
        public VanillaWagonUpgradeStore Upgrades { get; }

        public ModRegistryContainer(IModLogger logger = null)
        {
            _logger = logger;
            Items = new ModRegistry<ItemDefinition>("items", isGameplayRegistry: true, _replicableIdSync, _replicableIdOwners);
            Wagons = new ModRegistry<WagonDefinition>("wagons", isGameplayRegistry: true, _replicableIdSync, _replicableIdOwners);
            Locomotives = new ModRegistry<LocomotiveDefinition>("locomotives", isGameplayRegistry: true, _replicableIdSync, _replicableIdOwners);
            Entities = new ModRegistry<EntityDefinition>("entities", isGameplayRegistry: true, _replicableIdSync, _replicableIdOwners);
            Tiles = new ModRegistry<TileDefinition>("tiles", isGameplayRegistry: true, _replicableIdSync, _replicableIdOwners);
            Modifiers = new VanillaTrainModifierStore(logger);
            Upgrades = new VanillaWagonUpgradeStore(logger);
        }

        public IModRegistries CreateScopedRegistries(string modId, ModEnvironment modEnvironment)
        {
            if (string.IsNullOrWhiteSpace(modId))
                throw new ArgumentException("modId must be non-empty.", nameof(modId));

            return new ScopedModRegistries(this, modId, modEnvironment);
        }

        public void UnregisterAllForMod(string modId)
        {
            Items.UnregisterAllForMod(modId);
            Wagons.UnregisterAllForMod(modId);
            Locomotives.UnregisterAllForMod(modId);
            Biomes.UnregisterAllForMod(modId);
            Entities.UnregisterAllForMod(modId);
            Tiles.UnregisterAllForMod(modId);
            GameModes.UnregisterAllForMod(modId);
            Weather.UnregisterAllForMod(modId);
            UiScreens.UnregisterAllForMod(modId);
            WagonModules.UnregisterAllForMod(modId);
            Modifiers.UnregisterAllForMod(modId);
            Upgrades.UnregisterAllForMod(modId);
        }

        public void Freeze()
        {
            if (_isFrozen) return;

            Items.Freeze();
            Wagons.Freeze();
            Locomotives.Freeze();
            Biomes.Freeze();
            Entities.Freeze();
            Tiles.Freeze();
            GameModes.Freeze();
            Weather.Freeze();
            UiScreens.Freeze();
            WagonModules.Freeze();
            Modifiers.Freeze();
            Upgrades.Freeze();
            _isFrozen = true;

            _logger?.Info(
                "Registries frozen (items=" + Items.Count +
                ", wagons=" + Wagons.Count +
                ", locomotives=" + Locomotives.Count +
                ", biomes=" + Biomes.Count +
                ", entities=" + Entities.Count +
                ", tiles=" + Tiles.Count +
                ", gameModes=" + GameModes.Count +
                ", weather=" + Weather.Count +
                ", uiScreens=" + UiScreens.Count +
                ", wagonModules=" + WagonModules.Count + ").");
        }

        public int TotalReplicableEntityCount =>
            Wagons.Count + Locomotives.Count + Items.Count + Entities.Count + Tiles.Count;

        private sealed class ScopedRegistryView<TDefinition> : IModRegistry<TDefinition> where TDefinition : class
        {
            private readonly ModRegistry<TDefinition> _inner;
            private readonly string _modId;
            private readonly ModEnvironment _modEnv;
            private readonly IModLogger _logger;

            public ScopedRegistryView(ModRegistry<TDefinition> inner, string modId, ModEnvironment modEnv, IModLogger logger)
            {
                _inner = inner;
                _modId = modId;
                _modEnv = modEnv;
                _logger = logger;
            }

            public string RegistryKey => _inner.RegistryKey;
            public int Count => _inner.Count;
            public bool IsFrozen => _inner.IsFrozen;
            public bool Contains(ResourceId id) => _inner.Contains(id);
            public bool TryGet(ResourceId id, out TDefinition definition) => _inner.TryGet(id, out definition);
            public IReadOnlyCollection<KeyValuePair<ResourceId, TDefinition>> Entries => _inner.Entries;

            public void Register(ResourceId id, TDefinition definition)
            {
                _inner.Register(_modId, _modEnv, id, definition);
                _logger?.Debug("Registered " + _inner.RegistryKey + " -> '" + id + "' (mod='" + _modId + "').");
            }
        }

        private sealed class ScopedModRegistries : IModRegistries
        {
            private readonly ModRegistryContainer _root;

            public bool IsFrozen => _root.IsFrozen;
            public IModRegistry<ItemDefinition> Items { get; }
            public IModRegistry<WagonDefinition> Wagons { get; }
            public IModRegistry<LocomotiveDefinition> Locomotives { get; }
            public IModRegistry<BiomeDefinition> Biomes { get; }
            public IModRegistry<EntityDefinition> Entities { get; }
            public IModRegistry<TileDefinition> Tiles { get; }
            public IModRegistry<GameModeDefinition> GameModes { get; }
            public IModRegistry<WeatherDefinition> Weather { get; }
            public IModRegistry<UiScreenDefinition> UiScreens { get; }
            public IModRegistry<WagonModuleDefinition> WagonModules { get; }
            public IVanillaTrainModifierRegistry Modifiers { get; }
            public IVanillaWagonUpgradeRegistry Upgrades { get; }

            public ScopedModRegistries(ModRegistryContainer root, string modId, ModEnvironment modEnv)
            {
                _root = root;
                Items = new ScopedRegistryView<ItemDefinition>(root.Items, modId, modEnv, root._logger);
                Wagons = new ScopedRegistryView<WagonDefinition>(root.Wagons, modId, modEnv, root._logger);
                Locomotives = new ScopedRegistryView<LocomotiveDefinition>(root.Locomotives, modId, modEnv, root._logger);
                Biomes = new ScopedRegistryView<BiomeDefinition>(root.Biomes, modId, modEnv, root._logger);
                Entities = new ScopedRegistryView<EntityDefinition>(root.Entities, modId, modEnv, root._logger);
                Tiles = new ScopedRegistryView<TileDefinition>(root.Tiles, modId, modEnv, root._logger);
                GameModes = new ScopedRegistryView<GameModeDefinition>(root.GameModes, modId, modEnv, root._logger);
                Weather = new ScopedRegistryView<WeatherDefinition>(root.Weather, modId, modEnv, root._logger);
                UiScreens = new ScopedRegistryView<UiScreenDefinition>(root.UiScreens, modId, modEnv, root._logger);
                WagonModules = new ScopedRegistryView<WagonModuleDefinition>(root.WagonModules, modId, modEnv, root._logger);
                Modifiers = root.Modifiers.CreateScopedRegistry(modId, modEnv);
                Upgrades = root.Upgrades.CreateScopedRegistry(modId, modEnv);
            }
        }
    }
}
