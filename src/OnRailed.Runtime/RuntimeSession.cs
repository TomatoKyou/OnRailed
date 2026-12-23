using System.Collections.Generic;
using System.Collections.ObjectModel;
using OnRailed.Api;
using OnRailed.Runtime.Config;
using OnRailed.Runtime.Loader;
using OnRailed.Runtime.Logging;
using OnRailed.Runtime.Versioning;

namespace OnRailed.Runtime
{
    public sealed class RuntimeSession
    {
        public string GameRoot { get; }
        public SemVersion FrameworkVersion { get; }
        public string GameBuildId { get; }
        public CoreConfig CoreConfig { get; }
        public LogManager LogManager { get; }
        public ModResolutionResult Resolution { get; }
        public IReadOnlyList<ModMetadata> OrderedModMetadata { get; }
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
            Resolution = resolution;

            var metadata = new List<ModMetadata>(resolution.OrderedMods.Count);
            bool mpIsolation = false;
            for (int i = 0; i < resolution.OrderedMods.Count; i++)
            {
                ModMetadata meta = resolution.OrderedMods[i].Metadata;
                metadata.Add(meta);
                if (meta.Environment == ModEnvironment.Both || meta.Environment == ModEnvironment.Host)
                {
                    mpIsolation = true;
                }
            }

            OrderedModMetadata = new ReadOnlyCollection<ModMetadata>(metadata);
            HasAnyActiveMods = metadata.Count > 0;
            ShouldIsolateSaves = HasAnyActiveMods || coreConfig.ForceSaveIsolation;
            RequiresMultiplayerIsolation = mpIsolation;
        }

        public IModLogger CreateLogger(string source)
        {
            return LogManager.CreateLogger(source);
        }

        public string WriteCrashReport(string context, object exceptionObject)
        {
            return LogManager.WriteCrashReport(
                context,
                exceptionObject,
                GameBuildId,
                FrameworkVersion.ToString(),
                OrderedModMetadata);
        }
    }
}
