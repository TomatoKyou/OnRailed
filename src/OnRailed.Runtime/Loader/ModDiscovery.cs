using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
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
            Metadata = manifest.ToMetadata(environment);
        }
    }

    public static class ModDiscovery
    {
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        public static List<DiscoveredMod> Discover(string modsDirectory, IModLogger logger)
        {
            var results = new List<DiscoveredMod>();
            if (string.IsNullOrEmpty(modsDirectory) || !Directory.Exists(modsDirectory))
            {
                logger?.Info("No mods directory found at: " + modsDirectory);
                return results;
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
                    string json = File.ReadAllText(manifestPath, Utf8NoBom);
                    ModManifest manifest = JsonConvert.DeserializeObject<ModManifest>(json);
                    if (manifest == null)
                    {
                        logger?.Warn("Skipping empty manifest: " + manifestPath);
                        continue;
                    }

                    if (!manifest.TryValidate(out SemVersion parsedVersion, out ModEnvironment parsedEnv, out string error))
                    {
                        logger?.Error("Invalid manifest '" + manifestPath + "': " + error);
                        continue;
                    }

                    results.Add(new DiscoveredMod(dir, manifestPath, manifest, parsedVersion, parsedEnv));
                }
                catch (Exception ex)
                {
                    logger?.Error("Failed to parse manifest '" + manifestPath + "'.", ex);
                }
            }

            return results;
        }
    }
}
