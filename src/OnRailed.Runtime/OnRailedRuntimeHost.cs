using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using OnRailed.Api;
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
using OnRailed.Runtime.Config;
using OnRailed.Runtime.Loader;
using OnRailed.Runtime.Logging;
using OnRailed.Runtime.Versioning;

namespace OnRailed.Runtime
{
    public static class OnRailedRuntimeHost
    {
        public static readonly SemVersion CurrentFrameworkVersion = new SemVersion(0, 1, 0);

        private static readonly List<LoadedModHandle> LoadedMods = new List<LoadedModHandle>();
        private static readonly List<JsonModConfig> LoadedConfigs = new List<JsonModConfig>();
        private static RuntimeSession _activeSession;
        private static LogManager _activeLogManager;
        private static bool _shutdownRegistered;
        private static IModLogger _runtimeLogger;

        public static RuntimeSession PrepareSession(string gameRoot, IEnumerable<string> earlyBootstrapLines)
        {
            CoreConfig coreConfig = CoreConfig.LoadOrCreate(gameRoot);
            LogManager logManager = LogManager.Initialize(
                gameRoot,
                coreConfig.GetParsedLogLevel(),
                coreConfig.MaxArchivedLogs,
                earlyBootstrapLines);

            _activeLogManager = logManager;
            _runtimeLogger = logManager.CreateLogger("Runtime");

            string buildId = GameBuildDetector.DetectBuildId(gameRoot, out bool fromSteamManifest);
            SemVersion buildVersion = GameBuildDetector.BuildIdToSemVersion(buildId);

            _runtimeLogger.Info(
                "OnRailed.Runtime v" + CurrentFrameworkVersion +
                " started (BuildID=" + buildId + " [" + (fromSteamManifest ? "SteamACF" : "Fallback") + "]" +
                ", MinLogLevel=" + coreConfig.GetParsedLogLevel() +
                ", LatestLog=" + logManager.LatestLogPath + ").");

            string modsDir = Path.Combine(gameRoot, "mods");
            ModDiscoveryResult discovery = ModDiscovery.DiscoverWithRejections(modsDir, _runtimeLogger);
            ModResolutionResult resolution = ModDependencyResolver.Resolve(
                discovery.DiscoveredMods,
                CurrentFrameworkVersion,
                buildVersion,
                discovery.RejectedMods);

            for (int i = 0; i < resolution.Warnings.Count; i++)
            {
                _runtimeLogger.Warn(resolution.Warnings[i]);
            }

            for (int i = 0; i < resolution.RejectedMods.Count; i++)
            {
                RejectedMod rej = resolution.RejectedMods[i];
                _runtimeLogger.Error("Rejected mod '" + rej.ModId + "': " + rej.Reason);
            }

            var orderedNames = new List<string>(resolution.OrderedMods.Count);
            for (int i = 0; i < resolution.OrderedMods.Count; i++)
            {
                DiscoveredMod m = resolution.OrderedMods[i];
                orderedNames.Add(m.Metadata.Id + "@" + m.Version + "(" + m.Environment + ")");
            }

            _runtimeLogger.Info(
                "Resolved " + resolution.OrderedMods.Count + " active mod(s) [" +
                string.Join(", ", orderedNames) + "], " +
                resolution.RejectedMods.Count + " rejected.");

            var session = new RuntimeSession(
                gameRoot,
                CurrentFrameworkVersion,
                buildId,
                coreConfig,
                logManager,
                resolution);
            _activeSession = session;

            string lowLevelBanner = session.FormatLowLevelActiveBanner(session.OrderedModMetadata);
            if (!string.IsNullOrEmpty(lowLevelBanner))
            {
                _runtimeLogger.Info(lowLevelBanner);
            }

            if (coreConfig.StrictModLoading && resolution.RejectedMods.Count > 0)
            {
                _runtimeLogger.Fatal("strictModLoading is enabled and " + resolution.RejectedMods.Count + " mod(s) failed validation.");
                throw new StrictModLoadException("Strict mod loading aborted startup due to rejected mods.");
            }

            return session;
        }

        public static void LoadAndInitializeMods(RuntimeSession session, Action<RuntimeSession> onRegistriesFrozen = null)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));

            LoadedMods.Clear();
            LoadedConfigs.Clear();

            IModLogger logger = session.CreateLogger("Runtime");
            string modConfigDir = Path.Combine(session.GameRoot, "mods", "config");
            Directory.CreateDirectory(modConfigDir);

            var failedModIds = new HashSet<string>(StringComparer.Ordinal);
            var initializedMetadata = new List<ModMetadata>();

            IReadOnlyList<DiscoveredMod> ordered = session.Resolution.OrderedMods;
            for (int i = 0; i < ordered.Count; i++)
            {
                DiscoveredMod mod = ordered[i];
                string modId = mod.Metadata.Id;

                // Cascade skip if a hard dependency failed to initialize earlier in this phase
                string failedDep = FindFailedHardDependency(mod, failedModIds);
                if (failedDep != null)
                {
                    failedModIds.Add(modId);
                    logger.Error("Skipping mod '" + modId + "' because required dependency '" + failedDep + "' failed to initialize.");
                    CheckStrictAbort(session, logger, modId);
                    continue;
                }

                if (mod.Manifest.Entrypoints == null)
                {
                    logger.Info("Mod '" + modId + "' declares no entrypoints block (treated as library/asset-only mod).");
                    initializedMetadata.Add(mod.Metadata);
                    session.SetInitializedMods(initializedMetadata);
                    continue;
                }

                List<string> mainEntries = mod.Manifest.Entrypoints.Main;
                if (mainEntries == null || mainEntries.Count == 0)
                {
                    failedModIds.Add(modId);
                    logger.Error("Skipping mod '" + modId + "' because entrypoints.main is empty.");
                    CheckStrictAbort(session, logger, modId);
                    continue;
                }

                IModLogger modLogger = session.CreateLogger("Mod:" + modId);
                var modConfig = new JsonModConfig(Path.Combine(modConfigDir, modId + ".json"), modLogger);
                IEventBus scopedEvents = session.EventBus.CreateScopedBus(modId);
                IModRegistries scopedRegistries = session.Registries.CreateScopedRegistries(modId, mod.Metadata.Environment);
                INetworkService scopedNetwork = session.Multiplayer.CreateScopedNetworkService(modId);
                IModServiceRegistry scopedServices = session.ServiceRegistry.CreateScopedRegistry(modId);
                ILowLevelModContext lazyLowLevel = null;
                Func<ILowLevelModContext> lowLevelFactory = () =>
                {
                    if (!mod.Metadata.UsesLowLevelApi || session.LowLevelBackend == null)
                    {
                        return null;
                    }
                    if (lazyLowLevel == null)
                    {
                        lazyLowLevel = new LowLevelModContextImpl(
                            modId,
                            session.LowLevelBackend.CreateSymbolResolver(modId),
                            session.LowLevelBackend.CreatePatchService(modId),
                            session.Multiplayer.CreateScopedLowLevelNetworkService(modId),
                            session.LowLevelSaveData.CreateScopedService(modId),
                            session.LowLevelBackend.CreateRenderInputService(modId),
                            session.LowLevelInterop.CreateScopedRegistry(modId));
                    }
                    return lazyLowLevel;
                };
                var context = new ModContextImpl(
                    mod.Metadata,
                    mod.DirectoryPath,
                    modLogger,
                    modConfig,
                    scopedEvents,
                    scopedRegistries,
                    scopedNetwork,
                    scopedServices,
                    session.Assets,
                    session.Audio.CreateScopedService(modId),
                    session.Localization,
                    lowLevelFactory);

                string fullModDir = Path.GetFullPath(mod.DirectoryPath)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string modDirPrefix = fullModDir + Path.DirectorySeparatorChar;

                var pendingHandles = new List<LoadedModHandle>(mainEntries.Count);
                bool modFailed = false;

                for (int j = 0; j < mainEntries.Count; j++)
                {
                    string spec = mainEntries[j];
                    if (string.IsNullOrWhiteSpace(spec)) continue;

                    try
                    {
                        int comma = spec.IndexOf(',');
                        if (comma <= 0 || comma == spec.Length - 1)
                        {
                            throw new FormatException("Invalid entrypoint spec (expected 'Type, Assembly.dll'): " + spec);
                        }

                        string typeName = spec.Substring(0, comma).Trim();
                        string asmName = spec.Substring(comma + 1).Trim();
                        string dllFile = asmName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? asmName : asmName + ".dll";
                        string fullDllPath = Path.GetFullPath(Path.Combine(fullModDir, dllFile));

                        if (!fullDllPath.StartsWith(modDirPrefix, StringComparison.OrdinalIgnoreCase))
                        {
                            throw new UnauthorizedAccessException("Mod entrypoint assembly path escapes mod directory: " + dllFile);
                        }

                        if (!File.Exists(fullDllPath))
                        {
                            throw new FileNotFoundException("Mod assembly not found.", fullDllPath);
                        }

                        Assembly modAsm = Assembly.LoadFrom(fullDllPath);
                        session.RegisterModAssembly(modAsm, mod.Metadata);
                        Type entryType = modAsm.GetType(typeName, throwOnError: true);
                        if (entryType.IsAbstract || entryType.IsInterface || !typeof(IModEntrypoint).IsAssignableFrom(entryType))
                        {
                            throw new InvalidOperationException(
                                "Entrypoint type '" + entryType.FullName + "' must be a concrete class implementing IModEntrypoint.");
                        }

                        var entrypoint = (IModEntrypoint)Activator.CreateInstance(entryType);
                        logger.Info("Initializing mod '" + modId + "' v" + mod.Version + " -> " + typeName);
                        entrypoint.OnInitialize(context);

                        pendingHandles.Add(new LoadedModHandle(mod.Metadata, modLogger, entrypoint));
                    }
                    catch (Exception ex)
                    {
                        modFailed = true;
                        logger.Error("Failed to initialize entrypoint '" + spec + "' for mod '" + modId + "'.", ex);
                        break;
                    }
                }

                if (modFailed)
                {
                    // Roll back earlier entrypoints, event subscriptions, and published services to avoid half-initialized state
                    for (int k = pendingHandles.Count - 1; k >= 0; k--)
                    {
                        try
                        {
                            pendingHandles[k].Entrypoint.OnShutdown();
                        }
                        catch (Exception shutdownEx)
                        {
                            logger.Warn("Rollback OnShutdown failed for mod '" + modId + "': " + shutdownEx.Message);
                        }
                    }

                    session.EventBus.UnsubscribeAllForMod(modId);
                    session.Registries.UnregisterAllForMod(modId);
                    session.Audio.ReleaseAllForMod(modId);
                    session.Multiplayer.UnregisterAllChannelsForMod(modId);
                    session.ServiceRegistry.UnpublishAllForMod(modId);
                    session.LowLevelInterop.UnpublishAllForMod(modId);
                    session.LowLevelSaveData.UnregisterMod(modId);
                    try { session.LowLevelBackend?.UnregisterAllForMod(modId); } catch { }

                    failedModIds.Add(modId);
                    CheckStrictAbort(session, logger, modId);
                    continue;
                }

                LoadedMods.AddRange(pendingHandles);
                LoadedConfigs.Add(modConfig);
                session.RegisterModConfig(modId, modConfig);
                initializedMetadata.Add(mod.Metadata);
                session.SetInitializedMods(initializedMetadata);

                try
                {
                    modConfig.SaveIfDirty();
                }
                catch (Exception ex)
                {
                    logger.Warn("Could not persist initial config for mod '" + modId + "': " + ex.Message);
                }
            }

            // Freeze all content registries, allocate default IDs (4096..65535), compute GameplaySchemaHash,
            // and invoke GameBridge dynamic entity generation BEFORE OnPostInitialize (Design Section 5.3).
            session.FreezeRegistriesAndComputeSchema();
            onRegistriesFrozen?.Invoke(session);

            IReadOnlyList<ModMetadata> loadedList = session.InitializedModMetadata;
            for (int i = 0; i < LoadedMods.Count; i++)
            {
                LoadedModHandle handle = LoadedMods[i];
                try
                {
                    string modId = handle.Metadata.Id;
                    ILowLevelModContext lazyPostLowLevel = null;
                    Func<ILowLevelModContext> postLowLevelFactory = () =>
                    {
                        if (!handle.Metadata.UsesLowLevelApi || session.LowLevelBackend == null)
                        {
                            return null;
                        }
                        if (lazyPostLowLevel == null)
                        {
                            lazyPostLowLevel = new LowLevelModContextImpl(
                                modId,
                                session.LowLevelBackend.CreateSymbolResolver(modId),
                                session.LowLevelBackend.CreatePatchService(modId),
                                session.Multiplayer.CreateScopedLowLevelNetworkService(modId),
                                session.LowLevelSaveData.CreateScopedService(modId),
                                session.LowLevelBackend.CreateRenderInputService(modId),
                                session.LowLevelInterop.CreateScopedRegistry(modId));
                        }
                        return lazyPostLowLevel;
                    };

                    handle.Entrypoint.OnPostInitialize(new ModPostContextImpl(
                        modId,
                        handle.Logger,
                        loadedList,
                        session.EventBus.CreateScopedBus(modId),
                        session.Registries.CreateScopedRegistries(modId, handle.Metadata.Environment),
                        session.Multiplayer.CreateScopedNetworkService(modId),
                        session.ServiceRegistry.CreateScopedRegistry(modId),
                        session.Assets,
                        session.Audio.CreateScopedService(modId),
                        session.Localization,
                        postLowLevelFactory));
                }
                catch (Exception ex)
                {
                    string modId = handle.Metadata.Id;
                    logger.Error("OnPostInitialize failed for mod '" + modId + "'; rolling back mod hooks and registrations.", ex);
                    try { handle.Entrypoint.OnShutdown(); } catch { }
                    session.EventBus.UnsubscribeAllForMod(modId);
                    session.Registries.UnregisterAllForMod(modId);
                    session.Audio.ReleaseAllForMod(modId);
                    session.Multiplayer.UnregisterAllChannelsForMod(modId);
                    session.ServiceRegistry.UnpublishAllForMod(modId);
                    session.LowLevelInterop.UnpublishAllForMod(modId);
                    session.LowLevelSaveData.UnregisterMod(modId);
                    try { session.LowLevelBackend?.UnregisterAllForMod(modId); } catch { }
                    CheckStrictAbort(session, logger, modId);
                }
            }

            if (!_shutdownRegistered)
            {
                _shutdownRegistered = true;
                AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
            }
        }

        private static string FindFailedHardDependency(DiscoveredMod mod, HashSet<string> failedModIds)
        {
            if (failedModIds.Count == 0 || mod.Manifest.Depends == null)
            {
                return null;
            }

            foreach (string depId in mod.Manifest.Depends.Keys)
            {
                if (failedModIds.Contains(depId))
                {
                    return depId;
                }
            }

            return null;
        }

        private static void CheckStrictAbort(RuntimeSession session, IModLogger logger, string modId)
        {
            if (session.CoreConfig.StrictModLoading)
            {
                logger.Fatal("strictModLoading is enabled and mod '" + modId + "' failed to initialize.");
                throw new StrictModLoadException("Strict mod loading aborted startup due to initialization failure in '" + modId + "'.");
            }
        }

        private static void OnProcessExit(object sender, EventArgs e)
        {
            for (int i = LoadedMods.Count - 1; i >= 0; i--)
            {
                LoadedModHandle handle = LoadedMods[i];
                try
                {
                    handle.Entrypoint.OnShutdown();
                }
                catch (Exception ex)
                {
                    _runtimeLogger?.Error("OnShutdown failed for mod '" + handle.Metadata.Id + "'.", ex);
                }
            }

            for (int i = 0; i < LoadedConfigs.Count; i++)
            {
                try
                {
                    LoadedConfigs[i].SaveIfDirty();
                }
                catch (Exception ex)
                {
                    _runtimeLogger?.Error("Config flush failed during shutdown.", ex);
                }
            }

            try { _activeSession?.LowLevelBackend?.Shutdown(); } catch { }
            _activeSession?.Audio.Shutdown();
            _activeSession?.Multiplayer.ClearAllChannels();
            _activeSession?.EventBus.Clear();
            _activeSession?.ServiceRegistry.Clear();
            _activeSession?.LowLevelInterop.Clear();
            _activeLogManager?.FlushAndClose();
        }

        private sealed class LoadedModHandle
        {
            public ModMetadata Metadata { get; }
            public IModLogger Logger { get; }
            public IModEntrypoint Entrypoint { get; }

            public LoadedModHandle(ModMetadata metadata, IModLogger logger, IModEntrypoint entrypoint)
            {
                Metadata = metadata;
                Logger = logger;
                Entrypoint = entrypoint;
            }
        }

        private sealed class ModContextImpl : IModContext
        {
            public string ModId => Metadata.Id;
            public string ModVersion => Metadata.Version;
            public string ModDirectory { get; }
            public ModMetadata Metadata { get; }
            public IModLogger Logger { get; }
            public IModConfig Config { get; }
            public IEventBus Events { get; }
            public IModRegistries Registries { get; }
            public IVanillaTrainModifierRegistry Modifiers => Registries.Modifiers;
            public IVanillaWagonUpgradeRegistry Upgrades => Registries.Upgrades;
            public INetworkService Network { get; }
            public IModServiceRegistry Services { get; }
            public IAssetService Assets { get; }
            public IAudioService Audio { get; }
            public ILocalizationService Localization { get; }
            private readonly Func<ILowLevelModContext> _lowLevelFactory;

            public ModContextImpl(
                ModMetadata metadata,
                string modDirectory,
                IModLogger logger,
                IModConfig config,
                IEventBus events,
                IModRegistries registries,
                INetworkService network,
                IModServiceRegistry services,
                IAssetService assets,
                IAudioService audio,
                ILocalizationService localization,
                Func<ILowLevelModContext> lowLevelFactory)
            {
                Metadata = metadata;
                ModDirectory = modDirectory;
                Logger = logger;
                Config = config;
                Events = events;
                Registries = registries;
                Network = network;
                Services = services;
                Assets = assets;
                Audio = audio;
                Localization = localization;
                _lowLevelFactory = lowLevelFactory;
            }

            public bool TryGetLowLevel(out ILowLevelModContext lowLevel)
            {
                lowLevel = _lowLevelFactory != null ? _lowLevelFactory() : null;
                return lowLevel != null;
            }
        }

        private sealed class ModPostContextImpl : IModPostContext
        {
            public string ModId { get; }
            public IModLogger Logger { get; }
            public IReadOnlyList<ModMetadata> LoadedMods { get; }
            public IEventBus Events { get; }
            public IModRegistries Registries { get; }
            public IVanillaTrainModifierRegistry Modifiers => Registries.Modifiers;
            public IVanillaWagonUpgradeRegistry Upgrades => Registries.Upgrades;
            public INetworkService Network { get; }
            public IModServiceRegistry Services { get; }
            public IAssetService Assets { get; }
            public IAudioService Audio { get; }
            public ILocalizationService Localization { get; }
            private readonly Func<ILowLevelModContext> _lowLevelFactory;

            public ModPostContextImpl(
                string modId,
                IModLogger logger,
                IReadOnlyList<ModMetadata> loadedMods,
                IEventBus events,
                IModRegistries registries,
                INetworkService network,
                IModServiceRegistry services,
                IAssetService assets,
                IAudioService audio,
                ILocalizationService localization,
                Func<ILowLevelModContext> lowLevelFactory)
            {
                ModId = modId;
                Logger = logger;
                LoadedMods = loadedMods;
                Events = events;
                Registries = registries;
                Network = network;
                Services = services;
                Assets = assets;
                Audio = audio;
                Localization = localization;
                _lowLevelFactory = lowLevelFactory;
            }

            public bool TryGetLowLevel(out ILowLevelModContext lowLevel)
            {
                lowLevel = _lowLevelFactory != null ? _lowLevelFactory() : null;
                return lowLevel != null;
            }
        }

        private sealed class LowLevelModContextImpl : ILowLevelModContext
        {
            public string ModId { get; }
            public ILowLevelSymbolResolver Symbols { get; }
            public ILowLevelPatchService Patches { get; }
            public ILowLevelNetworkService RawNetwork { get; }
            public ILowLevelSaveDataService RawSaveData { get; }
            public ILowLevelRenderInputService RenderInput { get; }
            public ILowLevelInteropRegistry Interop { get; }

            public LowLevelModContextImpl(
                string modId,
                ILowLevelSymbolResolver symbols,
                ILowLevelPatchService patches,
                ILowLevelNetworkService rawNetwork,
                ILowLevelSaveDataService rawSaveData,
                ILowLevelRenderInputService renderInput,
                ILowLevelInteropRegistry interop)
            {
                ModId = modId;
                Symbols = symbols;
                Patches = patches;
                RawNetwork = rawNetwork;
                RawSaveData = rawSaveData;
                RenderInput = renderInput;
                Interop = interop;
            }
        }
    }
}
