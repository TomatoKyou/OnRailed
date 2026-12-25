using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using OnRailed.Api;
using OnRailed.Api.Config;
using OnRailed.Runtime.Assets;
using OnRailed.Runtime.Audio;
using OnRailed.Runtime.Config;
using OnRailed.Runtime.Events;
using OnRailed.Runtime.Hashing;
using OnRailed.Runtime.Loader;
using OnRailed.Runtime.Localization;
using OnRailed.Runtime.Logging;
using OnRailed.Runtime.LowLevel;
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
        private readonly Dictionary<string, ModMetadata> _assemblyToMod =
            new Dictionary<string, ModMetadata>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _modDirToLabel =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private volatile IReadOnlyList<ModMetadata> _initializedModMetadata = EmptyMods;

        // M5 hooks wired by GameBridge for live vanilla wagon extension persistence & Event 181/182 replication
        public Func<VanillaTrainExtensionsSaveData> VanillaExtensionSaveSnapshotProvider { get; set; }
        public Func<List<VanillaCarriageExtensionWireEntry>> VanillaExtensionWireExporter { get; set; }
        public Action<IReadOnlyList<VanillaCarriageExtensionWireEntry>> VanillaExtensionWireApplier { get; set; }
        public Action VanillaExtensionClearHandler { get; set; }
        public Action<VanillaTrainExtensionsSaveData> PendingSaveExtensionRestorer { get; set; }
        public Func<Dictionary<string, Newtonsoft.Json.Linq.JToken>> ModCustomDataSaveSnapshotProvider { get; set; }
        public Action<Dictionary<string, Newtonsoft.Json.Linq.JToken>> ModCustomDataLoadHandler { get; set; }
        public ILowLevelBridgeBackend LowLevelBackend { get; set; }

        public string GameRoot { get; }
        public SemVersion FrameworkVersion { get; }
        public string GameBuildId { get; }
        public CoreConfig CoreConfig { get; }
        public LogManager LogManager { get; }
        public ModEventBus EventBus { get; }
        public ModServiceRegistry ServiceRegistry { get; }
        public LowLevelInteropStore LowLevelInterop { get; }
        public LowLevelSaveDataStore LowLevelSaveData { get; }
        public ModRegistryContainer Registries { get; }
        public ModAssetCatalog Assets { get; }
        public LocalizationManager Localization { get; }
        public ModAudioCoordinator Audio { get; }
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
        public bool HasActiveSaveConfigScope
        {
            get { lock (_configSync) { return _hasActiveSaveConfigScope; } }
        }
        private bool _hasActiveSaveConfigScope;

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
            LowLevelInterop = new LowLevelInteropStore(logManager.CreateLogger("Interop"));
            LowLevelSaveData = new LowLevelSaveDataStore(logManager.CreateLogger("LowLevelSaveData"));
            ModCustomDataSaveSnapshotProvider = LowLevelSaveData.ExportForSidecar;
            ModCustomDataLoadHandler = LowLevelSaveData.ImportFromSidecar;
            Registries = new ModRegistryContainer(logManager.CreateLogger("Registries"));
            Assets = new ModAssetCatalog(logManager.CreateLogger("Assets"));
            Localization = new LocalizationManager(logManager.CreateLogger("Localization"));
            Audio = new ModAudioCoordinator(Assets, logManager.CreateLogger("Audio"));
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
                try
                {
                    string normDir = Path.GetFullPath(mod.DirectoryPath)
                        .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                    _modDirToLabel[normDir] = mod.Metadata.Id + "@" + mod.Metadata.Version + (mod.Metadata.UsesLowLevelApi ? "[LowLevel]" : string.Empty);
                }
                catch { }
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
            Assets.ScanActiveMods(Resolution.OrderedMods, initIds, Registries, Localization);
            CreateLogger("Registries").Info(
                "Computed GameplaySchemaHash=" + GameplaySchemaHash +
                " (replicableEntities=" + Registries.TotalReplicableEntityCount +
                ", biomes=" + Registries.Biomes.Count + ").");
        }

        public List<KeyValuePair<ModMetadata, JsonModConfig>> SnapshotModConfigsForUi()
        {
            var result = new List<KeyValuePair<ModMetadata, JsonModConfig>>();
            IReadOnlyList<ModMetadata> mods = _initializedModMetadata;
            lock (_configSync)
            {
                for (int i = 0; i < mods.Count; i++)
                {
                    if (_modConfigs.TryGetValue(mods[i].Id, out JsonModConfig cfg))
                    {
                        result.Add(new KeyValuePair<ModMetadata, JsonModConfig>(mods[i], cfg));
                    }
                }
            }
            return result;
        }

        public bool TryFindConfigEntry(string modId, string section, string key, out JsonModConfig config, out IConfigEntry entry)
        {
            config = null;
            entry = null;
            if (string.IsNullOrEmpty(modId) || string.IsNullOrEmpty(section) || string.IsNullOrEmpty(key))
            {
                return false;
            }

            lock (_configSync)
            {
                if (!_modConfigs.TryGetValue(modId, out config))
                {
                    return false;
                }
            }

            foreach (IConfigEntry e in config.Entries)
            {
                if (string.Equals(e.Section, section, StringComparison.Ordinal) &&
                    string.Equals(e.Key, key, StringComparison.Ordinal))
                {
                    entry = e;
                    return true;
                }
            }

            return false;
        }

        public void SaveAllDirtyConfigs()
        {
            List<JsonModConfig> snapshot;
            lock (_configSync)
            {
                snapshot = new List<JsonModConfig>(_modConfigs.Values);
            }

            for (int i = 0; i < snapshot.Count; i++)
            {
                try
                {
                    snapshot[i].SaveIfDirty();
                }
                catch
                {
                }
            }
        }

        public Dictionary<string, Dictionary<string, string>> ExportAllHostEnforcedConfigs()
        {
            // Follow-host multiplayer policy: Host exports ALL active config entries for shared mods
            // (including entries declared LocalOnly) so non-host clients mirror the Host's exact settings.
            var snapshot = new List<KeyValuePair<string, JsonModConfig>>();
            lock (_configSync)
            {
                foreach (KeyValuePair<string, JsonModConfig> kvp in _modConfigs)
                {
                    snapshot.Add(kvp);
                }
            }

            var all = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            for (int i = 0; i < snapshot.Count; i++)
            {
                Dictionary<string, string> exported = snapshot[i].Value.ExportAllEffectiveValues();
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
                pairs[i].Key.ApplyRemoteHostOverrides(pairs[i].Value, includeLocalOnly: true);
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

        public Dictionary<string, Dictionary<string, Dictionary<string, Newtonsoft.Json.Linq.JToken>>> ExportAllModConfigsForSave()
        {
            var snapshot = new List<KeyValuePair<string, JsonModConfig>>();
            lock (_configSync)
            {
                foreach (KeyValuePair<string, JsonModConfig> kvp in _modConfigs)
                {
                    snapshot.Add(kvp);
                }
            }

            var result = new Dictionary<string, Dictionary<string, Dictionary<string, Newtonsoft.Json.Linq.JToken>>>(StringComparer.Ordinal);
            for (int i = 0; i < snapshot.Count; i++)
            {
                Dictionary<string, Dictionary<string, Newtonsoft.Json.Linq.JToken>> sections = snapshot[i].Value.ExportForSaveSidecar();
                if (sections.Count > 0)
                {
                    result[snapshot[i].Key] = sections;
                }
            }
            return result;
        }

        public void ApplySaveConfigOverrides(Dictionary<string, Dictionary<string, Dictionary<string, Newtonsoft.Json.Linq.JToken>>> saveModConfigs)
        {
            var snapshot = new List<KeyValuePair<string, JsonModConfig>>();
            lock (_configSync)
            {
                _hasActiveSaveConfigScope = true;
                foreach (KeyValuePair<string, JsonModConfig> kvp in _modConfigs)
                {
                    snapshot.Add(kvp);
                }
            }

            for (int i = 0; i < snapshot.Count; i++)
            {
                Dictionary<string, Dictionary<string, Newtonsoft.Json.Linq.JToken>> modSections = null;
                if (saveModConfigs != null)
                {
                    saveModConfigs.TryGetValue(snapshot[i].Key, out modSections);
                }
                snapshot[i].Value.ApplySaveOverrides(modSections);
            }
        }

        public void EnterSaveConfigScope()
        {
            List<JsonModConfig> cfgs;
            lock (_configSync)
            {
                _hasActiveSaveConfigScope = true;
                cfgs = new List<JsonModConfig>(_modConfigs.Values);
            }

            for (int i = 0; i < cfgs.Count; i++)
            {
                cfgs[i].EnterSaveScope();
            }
        }

        public void ClearSaveConfigOverrides()
        {
            List<JsonModConfig> cfgs;
            lock (_configSync)
            {
                _hasActiveSaveConfigScope = false;
                cfgs = new List<JsonModConfig>(_modConfigs.Values);
            }

            for (int i = 0; i < cfgs.Count; i++)
            {
                cfgs[i].ClearSaveOverrides();
            }
        }

        public SaveSidecarMetadata CreateSaveSidecar()
        {
            IdMapping.SnapshotIdMappings(
                out Dictionary<ushort, ResourceId> entityIds,
                out Dictionary<int, ResourceId> biomeIds);

            VanillaTrainExtensionsSaveData extensions = null;
            try
            {
                extensions = VanillaExtensionSaveSnapshotProvider?.Invoke();
            }
            catch (Exception ex)
            {
                CreateLogger("SaveSidecar").Error("Failed snapshotting vanilla train extensions for save sidecar.", ex);
                throw;
            }

            Dictionary<string, Newtonsoft.Json.Linq.JToken> customData = null;
            try
            {
                customData = ModCustomDataSaveSnapshotProvider?.Invoke();
            }
            catch (Exception ex)
            {
                CreateLogger("SaveSidecar").Error("Failed snapshotting modCustomData for save sidecar.", ex);
                throw;
            }

            return SaveSidecarMetadata.Create(
                FrameworkVersion.ToString(),
                GameBuildId,
                _initializedModMetadata,
                entityIds,
                biomeIds,
                extensions,
                customData,
                ExportAllModConfigsForSave());
        }

        public List<VanillaCarriageExtensionWireEntry> ExportVanillaTrainExtensionsForWire()
        {
            try
            {
                return VanillaExtensionWireExporter?.Invoke() ?? new List<VanillaCarriageExtensionWireEntry>();
            }
            catch (Exception ex)
            {
                CreateLogger("NetSync").Error("Failed exporting vanilla train extensions for Event 181 wire sync.", ex);
                return new List<VanillaCarriageExtensionWireEntry>();
            }
        }

        public void ApplyRemoteVanillaTrainExtensions(IReadOnlyList<VanillaCarriageExtensionWireEntry> entries)
        {
            if (entries == null || entries.Count == 0) return;
            try
            {
                VanillaExtensionWireApplier?.Invoke(entries);
            }
            catch (Exception ex)
            {
                CreateLogger("NetSync").Warn("Failed applying remote vanilla wagon extensions: " + ex.Message);
            }
        }

        public void ClearRemoteVanillaTrainExtensions()
        {
            try
            {
                VanillaExtensionClearHandler?.Invoke();
            }
            catch
            {
            }
        }

        public IModLogger CreateLogger(string source)
        {
            return LogManager.CreateLogger(source);
        }

        internal void RegisterModAssembly(Assembly assembly, ModMetadata metadata)
        {
            if (assembly == null || metadata == null) return;
            string simpleName = assembly.GetName().Name;
            if (string.IsNullOrEmpty(simpleName)) return;
            lock (_configSync)
            {
                _assemblyToMod[simpleName] = metadata;
            }
        }

        public void ImportModCustomDataFromSave(Dictionary<string, Newtonsoft.Json.Linq.JToken> modCustomData)
        {
            try
            {
                ModCustomDataLoadHandler?.Invoke(modCustomData);
            }
            catch (Exception ex)
            {
                CreateLogger("SaveSidecar").Error("Failed importing modCustomData from sidecar.", ex);
                throw;
            }
        }

        public string FormatLowLevelActiveBanner(IReadOnlyList<ModMetadata> mods = null)
        {
            IReadOnlyList<ModMetadata> list = mods ?? (InitializedModMetadata.Count > 0 ? InitializedModMetadata : OrderedModMetadata);
            var lowLevelMods = new List<string>();
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].UsesLowLevelApi)
                {
                    lowLevelMods.Add(list[i].Id + "@" + list[i].Version);
                }
            }
            if (lowLevelMods.Count == 0)
            {
                return null;
            }
            return "[LOW-LEVEL MODS ACTIVE: " + string.Join(", ", lowLevelMods) + "]";
        }

        public IReadOnlyList<string> DetectSuspectedModsInException(object exceptionObject)
        {
            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (exceptionObject == null) return new string[0];

            string text = exceptionObject.ToString() ?? string.Empty;
            var allModAssemblies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            lock (_configSync)
            {
                foreach (KeyValuePair<string, ModMetadata> kvp in _assemblyToMod)
                {
                    allModAssemblies[kvp.Key] = kvp.Key + " (" + kvp.Value.Id + "@" + kvp.Value.Version +
                                                (kvp.Value.UsesLowLevelApi ? ", LowLevel" : string.Empty) + ")";
                }
            }

            try
            {
                Assembly[] loaded = AppDomain.CurrentDomain.GetAssemblies();
                for (int i = 0; i < loaded.Length; i++)
                {
                    Assembly asm = loaded[i];
                    if (asm.IsDynamic) continue;
                    string loc;
                    try { loc = asm.Location; } catch { continue; }
                    if (string.IsNullOrEmpty(loc)) continue;
                    foreach (KeyValuePair<string, string> dirEntry in _modDirToLabel)
                    {
                        if (loc.StartsWith(dirEntry.Key, StringComparison.OrdinalIgnoreCase))
                        {
                            string simple = asm.GetName().Name;
                            if (!string.IsNullOrEmpty(simple) && !allModAssemblies.ContainsKey(simple))
                            {
                                allModAssemblies[simple] = simple + " (" + dirEntry.Value + ")";
                            }
                            break;
                        }
                    }
                }
            }
            catch { }

            var current = exceptionObject as Exception;
            while (current != null)
            {
                if (current.TargetSite != null && current.TargetSite.DeclaringType != null)
                {
                    string asmName = current.TargetSite.DeclaringType.Assembly.GetName().Name;
                    if (!string.IsNullOrEmpty(asmName) && allModAssemblies.TryGetValue(asmName, out string desc))
                    {
                        found.Add(desc);
                    }
                }
                current = current.InnerException;
            }

            foreach (KeyValuePair<string, string> kvp in allModAssemblies)
            {
                if (text.IndexOf(kvp.Key + ".", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    text.IndexOf(kvp.Key + ".dll", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    found.Add(kvp.Value);
                }
            }

            var result = new List<string>(found);
            result.Sort(StringComparer.OrdinalIgnoreCase);
            return result;
        }

        public string WriteCrashReport(string context, object exceptionObject)
        {
            IReadOnlyList<ModMetadata> mods = InitializedModMetadata.Count > 0
                ? InitializedModMetadata
                : OrderedModMetadata;

            string banner = FormatLowLevelActiveBanner(mods);
            IReadOnlyList<string> activePatches = null;
            try { activePatches = LowLevelBackend?.FormatActivePatchesReport(); } catch { }
            IReadOnlyList<string> suspected = DetectSuspectedModsInException(exceptionObject);

            return LogManager.WriteCrashReport(
                context,
                exceptionObject,
                GameBuildId,
                FrameworkVersion.ToString(),
                mods,
                banner,
                activePatches,
                suspected);
        }
    }
}
