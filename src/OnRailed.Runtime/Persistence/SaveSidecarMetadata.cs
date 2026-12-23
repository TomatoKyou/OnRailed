using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using OnRailed.Api;
using OnRailed.Runtime.Config;

namespace OnRailed.Runtime.Persistence
{
    public sealed class SaveSidecarModEntry
    {
        [JsonProperty("id")]
        public string Id { get; set; } = string.Empty;

        [JsonProperty("version")]
        public string Version { get; set; } = string.Empty;
    }

    /// <summary>
    /// Sidecar metadata file (*.sav.onrailed.json / *.rep.onrailed.json) accompanying vanilla save/replay files
    /// without altering a single byte of the vanilla binary stream (Design Section 10.1).
    /// </summary>
    public sealed class SaveSidecarMetadata
    {
        public const int CurrentSchemaVersion = 1;
        public const string SidecarSuffix = ".onrailed.json";

        [JsonProperty("schemaVersion")]
        public int SchemaVersion { get; set; } = CurrentSchemaVersion;

        [JsonProperty("onRailedVersion")]
        public string OnRailedVersion { get; set; } = string.Empty;

        [JsonProperty("gameBuildId")]
        public string GameBuildId { get; set; } = string.Empty;

        [JsonProperty("mods")]
        public List<SaveSidecarModEntry> Mods { get; set; } = new List<SaveSidecarModEntry>();

        [JsonProperty("entityTypeMap")]
        public Dictionary<string, string> EntityTypeMap { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);

        [JsonProperty("biomeIdMap")]
        public Dictionary<string, string> BiomeIdMap { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);

        public static string GetSidecarPath(string saveOrReplayFilePath)
        {
            if (string.IsNullOrWhiteSpace(saveOrReplayFilePath))
            {
                throw new ArgumentException("Target file path must be non-empty.", nameof(saveOrReplayFilePath));
            }

            return saveOrReplayFilePath + SidecarSuffix;
        }

        public static SaveSidecarMetadata Create(
            string frameworkVersion,
            string gameBuildId,
            IReadOnlyList<ModMetadata> initializedMods,
            IReadOnlyDictionary<ushort, ResourceId> entityIdToResource,
            IReadOnlyDictionary<int, ResourceId> biomeIdToResource)
        {
            var sidecar = new SaveSidecarMetadata
            {
                SchemaVersion = CurrentSchemaVersion,
                OnRailedVersion = frameworkVersion ?? string.Empty,
                GameBuildId = gameBuildId ?? string.Empty
            };

            if (initializedMods != null)
            {
                var gameplayMods = new List<ModMetadata>();
                for (int i = 0; i < initializedMods.Count; i++)
                {
                    // Only "both" mods can register custom saved entities/biomes (Design Sections 8 & 10.1)
                    if (initializedMods[i].Environment == ModEnvironment.Both)
                    {
                        gameplayMods.Add(initializedMods[i]);
                    }
                }

                gameplayMods.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
                for (int i = 0; i < gameplayMods.Count; i++)
                {
                    sidecar.Mods.Add(new SaveSidecarModEntry
                    {
                        Id = gameplayMods[i].Id,
                        Version = gameplayMods[i].Version
                    });
                }
            }

            if (entityIdToResource != null)
            {
                var sortedKeys = new List<ushort>(entityIdToResource.Keys);
                sortedKeys.Sort();
                for (int i = 0; i < sortedKeys.Count; i++)
                {
                    ushort id = sortedKeys[i];
                    sidecar.EntityTypeMap[id.ToString(CultureInfo.InvariantCulture)] = entityIdToResource[id].ToString();
                }
            }

            if (biomeIdToResource != null)
            {
                var sortedBiomes = new List<int>(biomeIdToResource.Keys);
                sortedBiomes.Sort();
                for (int i = 0; i < sortedBiomes.Count; i++)
                {
                    int id = sortedBiomes[i];
                    sidecar.BiomeIdMap[id.ToString(CultureInfo.InvariantCulture)] = biomeIdToResource[id].ToString();
                }
            }

            return sidecar;
        }

        public static SaveSidecarMetadata Load(string sidecarPath)
        {
            if (string.IsNullOrEmpty(sidecarPath) || !File.Exists(sidecarPath))
            {
                return null;
            }

            string json = File.ReadAllText(sidecarPath, Encoding.UTF8);
            SaveSidecarMetadata metadata = JsonConvert.DeserializeObject<SaveSidecarMetadata>(json);
            if (metadata == null || metadata.SchemaVersion != CurrentSchemaVersion)
            {
                throw new InvalidDataException(
                    "Unsupported or corrupt OnRailed save sidecar schema at '" + sidecarPath + "'.");
            }

            if (metadata.Mods == null)
            {
                metadata.Mods = new List<SaveSidecarModEntry>();
            }
            else
            {
                metadata.Mods.RemoveAll(m => m == null);
            }

            if (metadata.EntityTypeMap == null) metadata.EntityTypeMap = new Dictionary<string, string>(StringComparer.Ordinal);
            if (metadata.BiomeIdMap == null) metadata.BiomeIdMap = new Dictionary<string, string>(StringComparer.Ordinal);
            return metadata;
        }

        public void SaveAtomic(string sidecarPath)
        {
            if (string.IsNullOrWhiteSpace(sidecarPath))
            {
                throw new ArgumentException("Sidecar output path must be non-empty.", nameof(sidecarPath));
            }

            string json = JsonConvert.SerializeObject(this, Formatting.Indented);
            CoreConfig.WriteAtomic(sidecarPath, json);
        }
    }
}
