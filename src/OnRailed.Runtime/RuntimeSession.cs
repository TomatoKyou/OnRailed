using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using OnRailed.Api;
using OnRailed.Runtime.Config;
using OnRailed.Runtime.Events;
using OnRailed.Runtime.Hashing;
using OnRailed.Runtime.Loader;
using OnRailed.Runtime.Logging;
using OnRailed.Runtime.Network;
using OnRailed.Runtime.Persistence;
using OnRailed.Runtime.Registries;
using OnRailed.Runtime.Services;
using OnRailed.Runtime.Versioning;

[assembly: InternalsVisibleTo("OnRailed.Runtime.Tests")]
[assembly: InternalsVisibleTo("OnRailed.NetSim.Tests")]

namespace OnRailed.Runtime
{
    public sealed class RuntimeSession
    {
        private static readonly IReadOnlyList<ModMetadata> EmptyMods = new ReadOnlyCollection<ModMetadata>(new ModMetadata[0]);

        private readonly object _configSync = new object();
        private readonly Dictionary<string, JsonModConfig> _modConfigs =
            new Dictionary<string, JsonModConfig>(StringComparer.Ordinal);
        private volatile IReadOnlyList<ModMetadata> _initializedModMetadata = EmptyMods;

        public string GameRoot { get; }
        public SemVersion FrameworkVersion { get; }
        public string GameBuildId { get; }
        public CoreConfig CoreConfig { get; }
        public LogManager LogManager { get; }
        public ModEventBus EventBus { get; }
        public ModServiceRegistry ServiceRegistry { get; }
        public ModRegistryContainer Registries { get; }
        public SessionIdMapping IdMapping { get; }
        public PhotonMultiplayerCoordinator Multiplayer { get; }
        public string GameplaySchemaHash { get; private set; } = string.Empty;
        public ModResolutionResult Resolution { get; }
        public IReadOnlyList<ModMetadata> OrderedModMetadata { get; }
        public IReadOnlyList<ModMetadata> InitializedModMetadata => _initializedModMetadata;
        public IReadOnlyList<string> ActiveModDirectories { get; }
        public bool HasAnyActiveMods { get; }
        public bool HasAnyBothMods { get; }
        public bool ShouldIsolateSaves { get; }
        public bool RequiresMultiplayerIsolation { get; }

        public RuntimeSession(
            string gameRoot,
            SemVersion frameworkVersion,
            string gameBuildId,
            CoreConfig coreConfig,
            LogManager logManager,
            ModResolutionResult resolution)
        {
            GameRoot = gameRoot;
            FrameworkVersion = frameworkVersion;
            GameBuildId = gameBuildId;
            CoreConfig = coreConfig;
            LogManager = logManager;
            EventBus = new ModEventBus(logManager.CreateLogger("EventBus"));
            ServiceRegistry = new ModServiceRegistry(logManager.CreateLogger("Services"));
            Registries = new ModRegistryContainer(logManager.CreateLogger("Registries"));
            IdMapping = new SessionIdMapping();
            Multiplayer = new PhotonMultiplayerCoordinator(this, logManager.CreateLogger("NetSync"));
            Resolution = resolution;

            var metadata = new List<ModMetadata>(resolution.OrderedMods.Count);
            var directories = new List<string>(resolution.OrderedMods.Count);
            bool mpIsolation = false;
            bool hasBoth = false;
            for (int i = 0; i < resolution.OrderedMods.Count; i++)
            {
                DiscoveredMod mod = resolution.OrderedMods[i];
                metadata.Add(mod.Metadata);
                directories.Add(mod.DirectoryPath);
                if (mod.Metadata.Environment == ModEnvironment.Both)
                {
                    hasBoth = true;
                    mpIsolation = true;
                }
                else if (mod.Metadata.Environment == ModEnvironment.Host)
                {
                    mpIsolation = true;
                }
            }

            OrderedModMetadata = new ReadOnlyCollection<ModMetadata>(metadata);
            _initializedModMetadata = EmptyMods;
            ActiveModDirectories = new ReadOnlyCollection<string>(directories);
            HasAnyActiveMods = metadata.Count > 0;
            HasAnyBothMods = hasBoth;
            ShouldIsolateSaves = HasAnyActiveMods || coreConfig.ForceSaveIsolation;
            RequiresMultiplayerIsolation = mpIsolation;
        }

        internal void SetInitializedMods(List<ModMetadata> initializedMods)
        {
            _initializedModMetadata = new ReadOnlyCollection<ModMetadata>(new List<ModMetadata>(initializedMods));
        }

        internal void RegisterModConfig(string modId, JsonModConfig config)
        {
            if (string.IsNullOrEmpty(modId) || config == null) return;
            lock (_configSync)
            {
                _modConfigs[modId] = config;
            }
        }

        public void FreezeRegistriesAndComputeSchema()
        {
            Registries.Freeze();
            IdMapping.InitializeDefaults(Registries);

            var initIds = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < InitializedModMetadata.Count; i++)
            {
                initIds.Add(InitializedModMetadata[i].Id);
            }

            GameplaySchemaHash = GameplaySchemaHasher.ComputeHex(Registries, Resolution.OrderedMods, initIds);
            CreateLogger("Registries").Info(
                "Computed GameplaySchemaHash=" + GameplaySchemaHash +
                " (replicableEntities=" + Registries.TotalReplicableEntityCount +
                ", biomes=" + Registries.Biomes.Count + ").");
        }

        public Dictionary<string, Dictionary<string, string>> ExportAllHostEnforcedConfigs()
        {
            var bothModIds = new HashSet<string>(StringComparer.Ordinal);
            IReadOnlyList<ModMetadata> initMods = _initializedModMetadata;
            for (int i = 0; i < initMods.Count; i++)
            {
                if (initMods[i].Environment == ModEnvironment.Both)
                {
                    bothModIds.Add(initMods[i].Id);
                }
            }

            var snapshot = new List<KeyValuePair<string, JsonModConfig>>();
            lock (_configSync)
            {
                foreach (KeyValuePair<string, JsonModConfig> kvp in _modConfigs)
                {
                    if (bothModIds.Contains(kvp.Key))
                    {
                        snapshot.Add(kvp);
                    }
                }
            }

            var all = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            for (int i = 0; i < snapshot.Count; i++)
            {
                Dictionary<string, string> exported = snapshot[i].Value.ExportHostEnforcedValues();
                if (exported.Count > 0)
                {
                    all[snapshot[i].Key] = exported;
                }
            }
            return all;
        }

        public void ApplyRemoteHostEnforcedConfigs(IReadOnlyDictionary<string, Dictionary<string, string>> hostConfigs)
        {
            if (hostConfigs == null) return;

            var pairs = new List<KeyValuePair<JsonModConfig, Dictionary<string, string>>>();
            lock (_configSync)
            {
                foreach (KeyValuePair<string, Dictionary<string, string>> kvp in hostConfigs)
                {
                    if (_modConfigs.TryGetValue(kvp.Key, out JsonModConfig cfg))
                    {
                        pairs.Add(new KeyValuePair<JsonModConfig, Dictionary<string, string>>(cfg, kvp.Value));
                    }
                }
            }

            for (int i = 0; i < pairs.Count; i++)
            {
                pairs[i].Key.ApplyRemoteHostOverrides(pairs[i].Value);
            }
        }

        public void ClearAllRemoteConfigOverrides()
        {
            List<JsonModConfig> cfgs;
            lock (_configSync)
            {
                cfgs = new List<JsonModConfig>(_modConfigs.Values);
            }

            for (int i = 0; i < cfgs.Count; i++)
            {
                cfgs[i].ClearRemoteHostOverrides();
            }
        }

        public SaveSidecarMetadata CreateSaveSidecar()
        {
            IdMapping.SnapshotIdMappings(
                out Dictionary<ushort, ResourceId> entityIds,
                out Dictionary<int, ResourceId> biomeIds);

            return SaveSidecarMetadata.Create(
                FrameworkVersion.ToString(),
                GameBuildId,
                _initializedModMetadata,
                entityIds,
                biomeIds);
        }

        public IModLogger CreateLogger(string source)
        {
            return LogManager.CreateLogger(source);
        }

        public string WriteCrashReport(string context, object exceptionObject)
        {
            IReadOnlyList<ModMetadata> mods = InitializedModMetadata.Count > 0
                ? InitializedModMetadata
                : OrderedModMetadata;

            return LogManager.WriteCrashReport(
                context,
                exceptionObject,
                GameBuildId,
                FrameworkVersion.ToString(),
                mods);
        }
    }
}
