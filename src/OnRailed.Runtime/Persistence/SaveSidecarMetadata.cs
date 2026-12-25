using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OnRailed.Api;
using OnRailed.Runtime.Config;
using OnRailed.Runtime.Registries;

namespace OnRailed.Runtime.Persistence
{
    public sealed class SaveSidecarModEntry
    {
        [JsonProperty("id")]
        public string Id { get; set; } = string.Empty;

        [JsonProperty("version")]
        public string Version { get; set; } = string.Empty;
    }

    public sealed class VanillaCarriageExtensionEntry
    {
        [JsonProperty("trainIndex", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public int TrainIndex { get; set; }

        [JsonProperty("carriageIndex")]
        public int CarriageIndex { get; set; }

        [JsonProperty("vanillaType")]
        public string VanillaType { get; set; } = string.Empty;

        [JsonProperty("extendedLevel", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public int ExtendedLevel { get; set; }

        [JsonProperty("attachedModules")]
        public List<string> AttachedModules { get; set; } = new List<string>();

        [JsonProperty("syncedProperties")]
        public Dictionary<string, JToken> SyncedProperties { get; set; } = new Dictionary<string, JToken>(StringComparer.Ordinal);
    }

    public sealed class VanillaTrainExtensionsSaveData
    {
        [JsonProperty("carriages")]
        public List<VanillaCarriageExtensionEntry> Carriages { get; set; } = new List<VanillaCarriageExtensionEntry>();
    }

    /// <summary>
    /// Sidecar metadata file (*.sav.onrailed.json / *.rep.onrailed.json) accompanying vanilla save/replay files
    /// without altering a single byte of the vanilla binary stream.
    /// Persists required mods, entity/biome ID maps, vanilla train extensions, mod custom data, and per-save mod configs.
    /// </summary>
    public sealed class SaveSidecarMetadata
    {
        public const int CurrentSchemaVersion = 2;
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

        [JsonProperty("vanillaTrainExtensions", NullValueHandling = NullValueHandling.Ignore)]
        public VanillaTrainExtensionsSaveData VanillaTrainExtensions { get; set; }

        [JsonProperty("modCustomData", NullValueHandling = NullValueHandling.Ignore)]
        public Dictionary<string, JToken> ModCustomData { get; set; }

        /// <summary>
        /// Per-save mod configuration snapshot: modId -> section -> key -> value.
        /// Optional for backward compatibility with older schemaVersion 1/2 saves.
        /// </summary>
        [JsonProperty("modConfigs", NullValueHandling = NullValueHandling.Ignore)]
        public Dictionary<string, Dictionary<string, Dictionary<string, JToken>>> ModConfigs { get; set; }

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
            IReadOnlyDictionary<int, ResourceId> biomeIdToResource,
            VanillaTrainExtensionsSaveData vanillaTrainExtensions = null,
            Dictionary<string, JToken> modCustomData = null,
            Dictionary<string, Dictionary<string, Dictionary<string, JToken>>> modConfigs = null)
        {
            var sidecar = new SaveSidecarMetadata
            {
                SchemaVersion = CurrentSchemaVersion,
                OnRailedVersion = frameworkVersion ?? string.Empty,
                GameBuildId = gameBuildId ?? string.Empty,
                VanillaTrainExtensions = (vanillaTrainExtensions != null && vanillaTrainExtensions.Carriages.Count > 0)
                    ? vanillaTrainExtensions
                    : null,
                ModCustomData = (modCustomData != null && modCustomData.Count > 0)
                    ? modCustomData
                    : null,
                ModConfigs = (modConfigs != null && modConfigs.Count > 0)
                    ? modConfigs
                    : null
            };

            if (initializedMods != null)
            {
                var gameplayMods = new List<ModMetadata>();
                for (int i = 0; i < initializedMods.Count; i++)
                {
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

        public bool ValidateExtensionReferences(
            ModRegistryContainer registries,
            out string errorReason,
            out List<string> missingItems)
        {
            errorReason = null;
            missingItems = new List<string>();
            if (VanillaTrainExtensions == null || VanillaTrainExtensions.Carriages == null || VanillaTrainExtensions.Carriages.Count == 0)
            {
                return true;
            }

            for (int i = 0; i < VanillaTrainExtensions.Carriages.Count; i++)
            {
                VanillaCarriageExtensionEntry entry = VanillaTrainExtensions.Carriages[i];
                if (entry == null) continue;

                // Verify extended Lv.4+ upgrade tier is still registered (prevents silent downgrade to Lv.3)
                if (entry.ExtendedLevel >= 4)
                {
                    bool tierValid = false;
                    if (!string.IsNullOrWhiteSpace(entry.VanillaType) && ResourceId.TryParse(entry.VanillaType, out ResourceId wagonId))
                    {
                        if (registries.Upgrades.TryGetTier(wagonId, entry.ExtendedLevel, out _))
                        {
                            tierValid = true;
                        }
                        else if (registries.Wagons.TryGet(wagonId, out OnRailed.Api.Content.WagonDefinition wd) && wd.MaxLevel >= entry.ExtendedLevel)
                        {
                            tierValid = true;
                        }
                    }

                    if (!tierValid)
                    {
                        string missingTier = (entry.VanillaType ?? "<invalid>") + "@Lv." + entry.ExtendedLevel;
                        if (!missingItems.Contains(missingTier))
                        {
                            missingItems.Add(missingTier);
                        }
                    }
                }

                if (entry.AttachedModules == null) continue;
                for (int m = 0; m < entry.AttachedModules.Count; m++)
                {
                    string modStr = entry.AttachedModules[m];
                    if (!ResourceId.TryParse(modStr, out ResourceId modId) || !registries.WagonModules.Contains(modId))
                    {
                        if (!missingItems.Contains(modStr))
                        {
                            missingItems.Add(modStr ?? "<invalid>");
                        }
                    }
                }
            }

            if (missingItems.Count > 0)
            {
                errorReason = "Missing registered wagon module(s) or extended tier(s) required by save file: " + string.Join(", ", missingItems);
                return false;
            }

            return true;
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

            if (metadata.VanillaTrainExtensions != null)
            {
                if (metadata.VanillaTrainExtensions.Carriages == null)
                {
                    metadata.VanillaTrainExtensions.Carriages = new List<VanillaCarriageExtensionEntry>();
                }
                else
                {
                    metadata.VanillaTrainExtensions.Carriages.RemoveAll(c => c == null);
                    for (int i = 0; i < metadata.VanillaTrainExtensions.Carriages.Count; i++)
                    {
                        var c = metadata.VanillaTrainExtensions.Carriages[i];
                        if (c.AttachedModules == null) c.AttachedModules = new List<string>();
                        if (c.SyncedProperties == null) c.SyncedProperties = new Dictionary<string, JToken>(StringComparer.Ordinal);
                    }
                }
            }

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
