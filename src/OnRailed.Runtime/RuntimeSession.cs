using System.Collections.Generic;
using System.Collections.ObjectModel;
using OnRailed.Api;
using OnRailed.Runtime.Config;
using OnRailed.Runtime.Events;
using OnRailed.Runtime.Loader;
using OnRailed.Runtime.Logging;
using OnRailed.Runtime.Services;
using OnRailed.Runtime.Versioning;

namespace OnRailed.Runtime
{
    public sealed class RuntimeSession
    {
        private static readonly IReadOnlyList<ModMetadata> EmptyMods = new ReadOnlyCollection<ModMetadata>(new ModMetadata[0]);

        public string GameRoot { get; }
        public SemVersion FrameworkVersion { get; }
        public string GameBuildId { get; }
        public CoreConfig CoreConfig { get; }
        public LogManager LogManager { get; }
        public ModEventBus EventBus { get; }
        public ModServiceRegistry ServiceRegistry { get; }
        public ModResolutionResult Resolution { get; }
        public IReadOnlyList<ModMetadata> OrderedModMetadata { get; }
        public IReadOnlyList<ModMetadata> InitializedModMetadata { get; private set; }
        public IReadOnlyList<string> ActiveModDirectories { get; }
        public bool HasAnyActiveMods { get; }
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
            Resolution = resolution;

            var metadata = new List<ModMetadata>(resolution.OrderedMods.Count);
            var directories = new List<string>(resolution.OrderedMods.Count);
            bool mpIsolation = false;
            for (int i = 0; i < resolution.OrderedMods.Count; i++)
            {
                DiscoveredMod mod = resolution.OrderedMods[i];
                metadata.Add(mod.Metadata);
                directories.Add(mod.DirectoryPath);
                if (mod.Metadata.Environment == ModEnvironment.Both || mod.Metadata.Environment == ModEnvironment.Host)
                {
                    mpIsolation = true;
                }
            }

            OrderedModMetadata = new ReadOnlyCollection<ModMetadata>(metadata);
            InitializedModMetadata = EmptyMods;
            ActiveModDirectories = new ReadOnlyCollection<string>(directories);
            HasAnyActiveMods = metadata.Count > 0;
            ShouldIsolateSaves = HasAnyActiveMods || coreConfig.ForceSaveIsolation;
            RequiresMultiplayerIsolation = mpIsolation;
        }

        internal void SetInitializedMods(List<ModMetadata> initializedMods)
        {
            InitializedModMetadata = new ReadOnlyCollection<ModMetadata>(new List<ModMetadata>(initializedMods));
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
