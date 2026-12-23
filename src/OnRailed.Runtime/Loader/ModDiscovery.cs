using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using Newtonsoft.Json;
using OnRailed.Api;
using OnRailed.Runtime.Manifest;
using OnRailed.Runtime.Versioning;

namespace OnRailed.Runtime.Loader
{
    public sealed class DiscoveredMod
    {
        public string DirectoryPath { get; }
        public string ManifestPath { get; }
        public ModManifest Manifest { get; }
        public SemVersion Version { get; }
        public ModEnvironment Environment { get; }
        public ModMetadata Metadata { get; }

        public DiscoveredMod(
            string directoryPath,
            string manifestPath,
            ModManifest manifest,
            SemVersion version,
            ModEnvironment environment)
        {
            DirectoryPath = directoryPath;
            ManifestPath = manifestPath;
            Manifest = manifest;
            Version = version;
            Environment = environment;
            Metadata = manifest.ToMetadata(version, environment);
        }
    }

    public sealed class ModDiscoveryResult
    {
        public IReadOnlyList<DiscoveredMod> DiscoveredMods { get; }
        public IReadOnlyList<RejectedMod> RejectedMods { get; }

        public ModDiscoveryResult(List<DiscoveredMod> discoveredMods, List<RejectedMod> rejectedMods)
        {
            DiscoveredMods = new ReadOnlyCollection<DiscoveredMod>(discoveredMods);
            RejectedMods = new ReadOnlyCollection<RejectedMod>(rejectedMods);
        }
    }

    public static class ModDiscovery
    {
        public static List<DiscoveredMod> Discover(string modsDirectory, IModLogger logger)
        {
            return new List<DiscoveredMod>(DiscoverWithRejections(modsDirectory, logger).DiscoveredMods);
        }

        public static ModDiscoveryResult DiscoverWithRejections(string modsDirectory, IModLogger logger)
        {
            var results = new List<DiscoveredMod>();
            var rejected = new List<RejectedMod>();

            if (string.IsNullOrEmpty(modsDirectory) || !Directory.Exists(modsDirectory))
            {
                logger?.Info("No mods directory found at: " + modsDirectory);
                return new ModDiscoveryResult(results, rejected);
            }

            string[] subDirs = Directory.GetDirectories(modsDirectory);
            Array.Sort(subDirs, StringComparer.Ordinal);

            for (int i = 0; i < subDirs.Length; i++)
            {
                string dir = subDirs[i];
                string folderName = Path.GetFileName(dir);
                if (string.Equals(folderName, "config", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string manifestPath = Path.Combine(dir, "onrailed.mod.json");
                if (!File.Exists(manifestPath))
                {
                    continue;
                }

                try
                {
                    // Default UTF-8 encoding handles optional UTF-8 BOM safely.
                    string json = File.ReadAllText(manifestPath);
                    ModManifest manifest = JsonConvert.DeserializeObject<ModManifest>(json);
                    if (manifest == null)
                    {
                        rejected.Add(new RejectedMod(folderName, "Empty manifest at '" + manifestPath + "'."));
                        continue;
                    }

                    if (!manifest.TryValidate(out SemVersion parsedVersion, out ModEnvironment parsedEnv, out string error))
                    {
                        string displayId = ModManifest.IsValidModId(manifest.Id) ? manifest.Id : folderName;
                        rejected.Add(new RejectedMod(displayId, "Invalid manifest '" + manifestPath + "': " + error));
                        continue;
                    }

                    results.Add(new DiscoveredMod(dir, manifestPath, manifest, parsedVersion, parsedEnv));
                }
                catch (Exception ex)
                {
                    rejected.Add(new RejectedMod(folderName, "Failed to parse manifest '" + manifestPath + "': " + ex.Message));
                }
            }

            return new ModDiscoveryResult(results, rejected);
        }
    }
}
