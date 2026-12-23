using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text.RegularExpressions;
using OnRailed.Api;

namespace OnRailed.Bootstrap
{
    internal static class OnRailedKernel
    {
        private static readonly Regex ModIdPattern = new Regex("^[a-z][a-z0-9_]{1,62}$", RegexOptions.Compiled);
        private static readonly List<LoadedMod> LoadedMods = new List<LoadedMod>();
        private static bool _shutdownHooked;

        internal static void Boot(string gameRoot, Assembly unrailedPcAssembly)
        {
            string modsDir = Path.Combine(gameRoot, "mods");
            if (!Directory.Exists(modsDir))
            {
                BootstrapLog.Info("Kernel", "No mods directory found at: " + modsDir);
                return;
            }

            string[] subDirs = Directory.GetDirectories(modsDir);
            Array.Sort(subDirs, StringComparer.Ordinal);

            BootstrapLog.Info("Kernel", "Scanning mods directory: " + modsDir + " (" + subDirs.Length + " entries)");

            for (int i = 0; i < subDirs.Length; i++)
            {
                string modDir = subDirs[i];
                string manifestPath = Path.Combine(modDir, "onrailed.mod.json");
                if (!File.Exists(manifestPath))
                {
                    continue;
                }

                LoadModFromDirectory(modDir, manifestPath);
            }

            for (int i = 0; i < LoadedMods.Count; i++)
            {
                LoadedMod mod = LoadedMods[i];
                try
                {
                    mod.Entrypoint.OnPostInitialize(new PoCModPostContext(mod.Id, mod.Logger));
                }
                catch (Exception ex)
                {
                    BootstrapLog.Error("Kernel", "OnPostInitialize failed for mod '" + mod.Id + "'.", ex);
                }
            }

            if (!_shutdownHooked)
            {
                _shutdownHooked = true;
                AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
            }
        }

        private static void LoadModFromDirectory(string modDir, string manifestPath)
        {
            ModManifest manifest;
            try
            {
                var serializer = new DataContractJsonSerializer(typeof(ModManifest));
                using (var fs = File.OpenRead(manifestPath))
                {
                    manifest = (ModManifest)serializer.ReadObject(fs);
                }
            }
            catch (Exception ex)
            {
                BootstrapLog.Error("Kernel", "Failed to parse manifest: " + manifestPath, ex);
                return;
            }

            if (manifest == null || !IsValidModId(manifest.Id))
            {
                BootstrapLog.Warn("Kernel", "Skipping mod with invalid or reserved id in: " + manifestPath);
                return;
            }

            string[] entrySpecs = manifest.Entrypoints != null ? manifest.Entrypoints.Main : null;
            if (entrySpecs == null || entrySpecs.Length == 0)
            {
                BootstrapLog.Warn("Kernel", "Skipping mod '" + manifest.Id + "' with no entrypoints.main.");
                return;
            }

            var logger = new PoCModLogger(manifest.Id);
            var context = new PoCModContext(manifest.Id, manifest.Version ?? "0.0.0", modDir, logger);

            for (int i = 0; i < entrySpecs.Length; i++)
            {
                string spec = entrySpecs[i];
                if (string.IsNullOrWhiteSpace(spec))
                {
                    continue;
                }

                try
                {
                    int commaIndex = spec.IndexOf(',');
                    if (commaIndex <= 0 || commaIndex == spec.Length - 1)
                    {
                        throw new FormatException("Invalid entrypoint spec (expected 'Type, Assembly.dll'): " + spec);
                    }

                    string typeName = spec.Substring(0, commaIndex).Trim();
                    string asmPart = spec.Substring(commaIndex + 1).Trim();
                    string dllFile = asmPart.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                        ? asmPart
                        : asmPart + ".dll";

                    string dllPath = Path.Combine(modDir, dllFile);
                    if (!File.Exists(dllPath))
                    {
                        throw new FileNotFoundException("Mod assembly not found.", dllPath);
                    }

                    Assembly modAssembly = Assembly.LoadFrom(dllPath);
                    Type entryType = modAssembly.GetType(typeName, throwOnError: true);
                    var instance = (IModEntrypoint)Activator.CreateInstance(entryType);

                    BootstrapLog.Info(
                        "Kernel",
                        "Initializing mod '" + manifest.Id + "' v" + (manifest.Version ?? "0.0.0") + " -> " + typeName);

                    instance.OnInitialize(context);
                    LoadedMods.Add(new LoadedMod(manifest.Id, logger, instance));
                }
                catch (Exception ex)
                {
                    BootstrapLog.Error("Kernel", "Failed to load entrypoint '" + spec + "' for mod '" + manifest.Id + "'.", ex);
                }
            }
        }

        private static bool IsValidModId(string id)
        {
            if (string.IsNullOrEmpty(id) || !ModIdPattern.IsMatch(id))
            {
                return false;
            }

            return !string.Equals(id, "onrailed", StringComparison.Ordinal) &&
                   !string.Equals(id, "unrailed", StringComparison.Ordinal);
        }

        private static void OnProcessExit(object sender, EventArgs e)
        {
            for (int i = LoadedMods.Count - 1; i >= 0; i--)
            {
                LoadedMod mod = LoadedMods[i];
                try
                {
                    mod.Entrypoint.OnShutdown();
                }
                catch (Exception ex)
                {
                    BootstrapLog.Error("Kernel", "OnShutdown failed for mod '" + mod.Id + "'.", ex);
                }
            }
        }

        private sealed class LoadedMod
        {
            public string Id { get; }
            public IModLogger Logger { get; }
            public IModEntrypoint Entrypoint { get; }

            public LoadedMod(string id, IModLogger logger, IModEntrypoint entrypoint)
            {
                Id = id;
                Logger = logger;
                Entrypoint = entrypoint;
            }
        }

        private sealed class PoCModLogger : IModLogger
        {
            private readonly string _source;

            public PoCModLogger(string modId)
            {
                _source = "Mod:" + modId;
            }

            public void Info(string message)
            {
                BootstrapLog.Info(_source, message);
            }

            public void Warn(string message)
            {
                BootstrapLog.Warn(_source, message);
            }

            public void Error(string message, Exception exception = null)
            {
                BootstrapLog.Error(_source, message, exception);
            }
        }

        private sealed class PoCModContext : IModContext
        {
            public string ModId { get; }
            public string ModVersion { get; }
            public string ModDirectory { get; }
            public IModLogger Logger { get; }

            public PoCModContext(string modId, string modVersion, string modDirectory, IModLogger logger)
            {
                ModId = modId;
                ModVersion = modVersion;
                ModDirectory = modDirectory;
                Logger = logger;
            }
        }

        private sealed class PoCModPostContext : IModPostContext
        {
            public string ModId { get; }
            public IModLogger Logger { get; }

            public PoCModPostContext(string modId, IModLogger logger)
            {
                ModId = modId;
                Logger = logger;
            }
        }

        [DataContract]
        private sealed class ModManifest
        {
            [DataMember(Name = "schemaVersion")]
            public int SchemaVersion { get; set; }

            [DataMember(Name = "id")]
            public string Id { get; set; }

            [DataMember(Name = "version")]
            public string Version { get; set; }

            [DataMember(Name = "name")]
            public string Name { get; set; }

            [DataMember(Name = "entrypoints")]
            public ModEntrypoints Entrypoints { get; set; }
        }

        [DataContract]
        private sealed class ModEntrypoints
        {
            [DataMember(Name = "main")]
            public string[] Main { get; set; }
        }
    }
}
