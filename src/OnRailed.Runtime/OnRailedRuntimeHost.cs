using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using OnRailed.Api;
using OnRailed.Api.Config;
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

            _runtimeLogger = logManager.CreateLogger("Runtime");
            string buildId = GameBuildDetector.DetectBuildId(gameRoot);
            SemVersion buildVersion = GameBuildDetector.BuildIdToSemVersion(buildId);

            _runtimeLogger.Info(
                "OnRailed.Runtime v" + CurrentFrameworkVersion +
                " started (BuildID=" + buildId +
                ", MinLogLevel=" + coreConfig.GetParsedLogLevel() +
                ", LatestLog=" + logManager.LatestLogPath + ").");

            string modsDir = Path.Combine(gameRoot, "mods");
            List<DiscoveredMod> discovered = ModDiscovery.Discover(modsDir, _runtimeLogger);
            ModResolutionResult resolution = ModDependencyResolver.Resolve(discovered, CurrentFrameworkVersion, buildVersion);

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

            if (coreConfig.StrictModLoading && resolution.RejectedMods.Count > 0)
            {
                _runtimeLogger.Fatal("strictModLoading is enabled and " + resolution.RejectedMods.Count + " mod(s) failed validation.");
                throw new InvalidOperationException("Strict mod loading aborted startup due to rejected mods.");
            }

            return session;
        }

        public static void LoadAndInitializeMods(RuntimeSession session)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));

            IModLogger logger = session.CreateLogger("Runtime");
            string modConfigDir = Path.Combine(session.GameRoot, "mods", "config");
            Directory.CreateDirectory(modConfigDir);

            IReadOnlyList<DiscoveredMod> ordered = session.Resolution.OrderedMods;
            for (int i = 0; i < ordered.Count; i++)
            {
                DiscoveredMod mod = ordered[i];
                List<string> mainEntries = mod.Manifest.Entrypoints != null ? mod.Manifest.Entrypoints.Main : null;
                if (mainEntries == null || mainEntries.Count == 0)
                {
                    logger.Warn("Mod '" + mod.Metadata.Id + "' declares no entrypoints.main.");
                    continue;
                }

                IModLogger modLogger = session.CreateLogger("Mod:" + mod.Metadata.Id);
                var modConfig = new JsonModConfig(Path.Combine(modConfigDir, mod.Metadata.Id + ".json"), modLogger);
                var context = new ModContextImpl(mod.Metadata, mod.DirectoryPath, modLogger, modConfig);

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
                        string dllPath = Path.Combine(mod.DirectoryPath, dllFile);

                        if (!File.Exists(dllPath))
                        {
                            throw new FileNotFoundException("Mod assembly not found.", dllPath);
                        }

                        Assembly modAsm = Assembly.LoadFrom(dllPath);
                        Type entryType = modAsm.GetType(typeName, throwOnError: true);
                        var entrypoint = (IModEntrypoint)Activator.CreateInstance(entryType);

                        logger.Info("Initializing mod '" + mod.Metadata.Id + "' v" + mod.Version + " -> " + typeName);
                        entrypoint.OnInitialize(context);
                        modConfig.Save();

                        LoadedMods.Add(new LoadedModHandle(mod.Metadata, modLogger, modConfig, entrypoint));
                    }
                    catch (Exception ex)
                    {
                        logger.Error("Failed to initialize entrypoint '" + spec + "' for mod '" + mod.Metadata.Id + "'.", ex);
                    }
                }
            }

            for (int i = 0; i < LoadedMods.Count; i++)
            {
                LoadedModHandle handle = LoadedMods[i];
                try
                {
                    handle.Entrypoint.OnPostInitialize(new ModPostContextImpl(handle.Metadata.Id, handle.Logger, session.OrderedModMetadata));
                }
                catch (Exception ex)
                {
                    logger.Error("OnPostInitialize failed for mod '" + handle.Metadata.Id + "'.", ex);
                }
            }

            if (!_shutdownRegistered)
            {
                _shutdownRegistered = true;
                AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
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

                try
                {
                    handle.Config.Save();
                }
                catch (Exception ex)
                {
                    _runtimeLogger?.Error("Config flush failed for mod '" + handle.Metadata.Id + "'.", ex);
                }
            }
        }

        private sealed class LoadedModHandle
        {
            public ModMetadata Metadata { get; }
            public IModLogger Logger { get; }
            public JsonModConfig Config { get; }
            public IModEntrypoint Entrypoint { get; }

            public LoadedModHandle(ModMetadata metadata, IModLogger logger, JsonModConfig config, IModEntrypoint entrypoint)
            {
                Metadata = metadata;
                Logger = logger;
                Config = config;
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

            public ModContextImpl(ModMetadata metadata, string modDirectory, IModLogger logger, IModConfig config)
            {
                Metadata = metadata;
                ModDirectory = modDirectory;
                Logger = logger;
                Config = config;
            }
        }

        private sealed class ModPostContextImpl : IModPostContext
        {
            public string ModId { get; }
            public IModLogger Logger { get; }
            public IReadOnlyList<ModMetadata> LoadedMods { get; }

            public ModPostContextImpl(string modId, IModLogger logger, IReadOnlyList<ModMetadata> loadedMods)
            {
                ModId = modId;
                Logger = logger;
                LoadedMods = loadedMods;
            }
        }
    }
}
