using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using OnRailed.Api;
using OnRailed.Api.Content;
using OnRailed.Api.Modifiers;
using OnRailed.Runtime.Loader;
using OnRailed.Runtime.Modifiers;
using OnRailed.Runtime.Registries;

namespace OnRailed.Runtime.Hashing
{
    /// <summary>
    /// Computes the deterministic 64-bit xxHash GameplaySchemaHash specified in Design Section 6.2.
    /// Includes ONLY frozen gameplay registries and normalized assets/data/**/*.json of active non-Client mods.
    /// Explicitly excludes presentation assets (models/, textures/, sounds/, ui/, lang/), UiScreens,
    /// client-only mods, and OS/editor junk files (.DS_Store, Thumbs.db, desktop.ini, .*, *.tmp, *.bak, *.swp).
    /// </summary>
    public static class GameplaySchemaHasher
    {
        public static ulong Compute(
            ModRegistryContainer registries,
            IReadOnlyList<DiscoveredMod> activeMods,
            ISet<string> initializedModIds = null)
        {
            if (registries == null) throw new ArgumentNullException(nameof(registries));
            if (!registries.IsFrozen)
            {
                throw new InvalidOperationException("Registries must be frozen before computing GameplaySchemaHash.");
            }

            var hasher = new XxHash64(seed: 0UL);
            hasher.UpdateUtf8("OnRailed.GameplaySchema.v1");

            // 1. Frozen gameplay registries (Ordinal-sorted by ResourceId within each registry)
            hasher.UpdateUtf8("registry:wagons");
            hasher.UpdateInt32LE(registries.Wagons.Count);
            foreach (KeyValuePair<ResourceId, WagonDefinition> kvp in registries.Wagons.Entries)
            {
                hasher.UpdateUtf8(kvp.Key.ToString());
                hasher.UpdateSingleLE(kvp.Value.Footprint.X);
                hasher.UpdateSingleLE(kvp.Value.Footprint.Y);
                hasher.UpdateInt32LE(kvp.Value.MaxLevel);
                hasher.UpdateInt32LE(kvp.Value.StorageCapacity);
                hasher.UpdateSingleLE(kvp.Value.OverheatThreshold);
                hasher.UpdateInt32LE(kvp.Value.ShopRule.BaseBoltPrice);
                hasher.UpdateSingleLE(kvp.Value.ShopRule.SelectionWeight);
                hasher.UpdateInt32LE(kvp.Value.ShopRule.MinStationIndex);
                hasher.UpdateByte(kvp.Value.ShopRule.UniquePerTrain ? (byte)1 : (byte)0);
                hasher.UpdateInt32LE(kvp.Value.ShopRule.AllowedBiomes.Count);
                for (int b = 0; b < kvp.Value.ShopRule.AllowedBiomes.Count; b++)
                {
                    hasher.UpdateInt32LE((int)kvp.Value.ShopRule.AllowedBiomes[b]);
                }
                WriteSyncedProperties(hasher, kvp.Value.SyncedProperties);
            }

            hasher.UpdateUtf8("registry:locomotives");
            hasher.UpdateInt32LE(registries.Locomotives.Count);
            foreach (KeyValuePair<ResourceId, LocomotiveDefinition> kvp in registries.Locomotives.Entries)
            {
                hasher.UpdateUtf8(kvp.Key.ToString());
                hasher.UpdateSingleLE(kvp.Value.Footprint.X);
                hasher.UpdateSingleLE(kvp.Value.Footprint.Y);
                hasher.UpdateSingleLE(kvp.Value.OverheatThreshold);
                WriteSyncedProperties(hasher, kvp.Value.SyncedProperties);
            }

            hasher.UpdateUtf8("registry:items");
            hasher.UpdateInt32LE(registries.Items.Count);
            foreach (KeyValuePair<ResourceId, ItemDefinition> kvp in registries.Items.Entries)
            {
                hasher.UpdateUtf8(kvp.Key.ToString());
                hasher.UpdateSingleLE(kvp.Value.CollisionRadius);
                hasher.UpdateInt32LE(kvp.Value.MaxStackSize);
                WriteSyncedProperties(hasher, kvp.Value.SyncedProperties);
            }

            hasher.UpdateUtf8("registry:entities");
            hasher.UpdateInt32LE(registries.Entities.Count);
            foreach (KeyValuePair<ResourceId, EntityDefinition> kvp in registries.Entities.Entries)
            {
                hasher.UpdateUtf8(kvp.Key.ToString());
                hasher.UpdateSingleLE(kvp.Value.Size.X);
                hasher.UpdateSingleLE(kvp.Value.Size.Y);
                hasher.UpdateSingleLE(kvp.Value.CollisionRadius);
                hasher.UpdateInt32LE(kvp.Value.MaxHealth);
                hasher.UpdateSingleLE(kvp.Value.MoveSpeed);
                WriteSyncedProperties(hasher, kvp.Value.SyncedProperties);
            }

            hasher.UpdateUtf8("registry:tiles");
            hasher.UpdateInt32LE(registries.Tiles.Count);
            foreach (KeyValuePair<ResourceId, TileDefinition> kvp in registries.Tiles.Entries)
            {
                hasher.UpdateUtf8(kvp.Key.ToString());
                hasher.UpdateByte(kvp.Value.IsSolid ? (byte)1 : (byte)0);
                hasher.UpdateByte(kvp.Value.IsBreakable ? (byte)1 : (byte)0);
                hasher.UpdateInt32LE(kvp.Value.HitPoints);
                hasher.UpdateUtf8(kvp.Value.DropItemId.ToString());
                WriteSyncedProperties(hasher, kvp.Value.SyncedProperties);
            }

            hasher.UpdateUtf8("registry:biomes");
            hasher.UpdateInt32LE(registries.Biomes.Count);
            foreach (KeyValuePair<ResourceId, BiomeDefinition> kvp in registries.Biomes.Entries)
            {
                hasher.UpdateUtf8(kvp.Key.ToString());
                hasher.UpdateInt32LE((int)kvp.Value.VisualArchetype);
            }

            hasher.UpdateUtf8("registry:gamemodes");
            hasher.UpdateInt32LE(registries.GameModes.Count);
            foreach (KeyValuePair<ResourceId, GameModeDefinition> kvp in registries.GameModes.Entries)
            {
                hasher.UpdateUtf8(kvp.Key.ToString());
            }

            hasher.UpdateUtf8("registry:weather");
            hasher.UpdateInt32LE(registries.Weather.Count);
            foreach (KeyValuePair<ResourceId, WeatherDefinition> kvp in registries.Weather.Entries)
            {
                hasher.UpdateUtf8(kvp.Key.ToString());
            }

            // M5: Wagon modules, static modifiers, and Lv.4+ upgrade tier definitions
            hasher.UpdateUtf8("registry:wagon_modules");
            hasher.UpdateInt32LE(registries.WagonModules.Count);
            foreach (KeyValuePair<ResourceId, WagonModuleDefinition> kvp in registries.WagonModules.Entries)
            {
                WagonModuleDefinition m = kvp.Value;
                hasher.UpdateUtf8(kvp.Key.ToString());
                hasher.UpdateInt32LE(m.BoltPrice);
                hasher.UpdateSingleLE(m.ShopWeight);
                hasher.UpdateInt32LE(m.MaxPerWagon);
                hasher.UpdateInt32LE(m.CompatibleWagons.Count);
                for (int c = 0; c < m.CompatibleWagons.Count; c++)
                {
                    hasher.UpdateUtf8(m.CompatibleWagons[c].ToString());
                }
                WriteWagonStatSpecs(hasher, m.StatModifiers);
                WriteSyncedProperties(hasher, m.SyncedProperties);
            }

            IReadOnlyList<LocomotiveModifierRule> locoMods = registries.Modifiers.LocomotiveRules;
            hasher.UpdateUtf8("modifiers:locomotive");
            hasher.UpdateInt32LE(locoMods.Count);
            for (int i = 0; i < locoMods.Count; i++)
            {
                LocomotiveModifierRule r = locoMods[i];
                hasher.UpdateUtf8(r.OwnerModId);
                hasher.UpdateUtf8(r.TargetId.ToString());
                hasher.UpdateInt32LE((int)r.Stat);
                hasher.UpdateInt32LE((int)r.Operation);
                hasher.UpdateSingleLE(r.Value);
                hasher.UpdateInt32LE((int)r.Priority);
            }

            IReadOnlyList<WagonModifierRule> wagonMods = registries.Modifiers.WagonRules;
            hasher.UpdateUtf8("modifiers:wagon");
            hasher.UpdateInt32LE(wagonMods.Count);
            for (int i = 0; i < wagonMods.Count; i++)
            {
                WagonModifierRule r = wagonMods[i];
                hasher.UpdateUtf8(r.OwnerModId);
                hasher.UpdateUtf8(r.TargetId.ToString());
                hasher.UpdateInt32LE(r.OnlyAtLevel ?? 0);
                hasher.UpdateInt32LE((int)r.Stat);
                hasher.UpdateInt32LE((int)r.Operation);
                hasher.UpdateSingleLE(r.Value);
                hasher.UpdateInt32LE((int)r.Priority);
            }

            IReadOnlyList<RegisteredUpgradeTier> tiers = registries.Upgrades.Tiers;
            hasher.UpdateUtf8("upgrades:tiers");
            hasher.UpdateInt32LE(tiers.Count);
            for (int i = 0; i < tiers.Count; i++)
            {
                RegisteredUpgradeTier t = tiers[i];
                hasher.UpdateUtf8(t.OwnerModId);
                hasher.UpdateUtf8(t.WagonId.ToString());
                hasher.UpdateInt32LE(t.Level);
                hasher.UpdateInt32LE(t.Definition.BoltPrice);
                WriteWagonStatSpecs(hasher, t.Definition.StatModifiers);
            }

            IReadOnlyList<StartingTrainModifierEntry> startingMods = registries.Modifiers.StartingTrainModifiers;
            hasher.UpdateUtf8("modifiers:starting_train");
            hasher.UpdateInt32LE(startingMods.Count);
            for (int i = 0; i < startingMods.Count; i++)
            {
                StartingTrainModifierEntry e = startingMods[i];
                hasher.UpdateUtf8(e.OwnerModId);
                hasher.UpdateInt32LE((int)e.Priority);
                hasher.UpdateUtf8(e.Modifier.GetType().FullName ?? e.Modifier.GetType().Name);
            }

            // 2. Gameplay data JSONs (assets/data/**/*.json) for active "both" mods ONLY, sorted Ordinal by modId then normalized path
            var dataMods = new List<DiscoveredMod>();
            if (activeMods != null)
            {
                for (int i = 0; i < activeMods.Count; i++)
                {
                    DiscoveredMod mod = activeMods[i];
                    if (mod.Environment != ModEnvironment.Both)
                    {
                        continue;
                    }
                    if (initializedModIds != null && !initializedModIds.Contains(mod.Metadata.Id))
                    {
                        continue;
                    }
                    dataMods.Add(mod);
                }
            }

            dataMods.Sort((a, b) => string.CompareOrdinal(a.Metadata.Id, b.Metadata.Id));

            hasher.UpdateUtf8("gameplay_data_mods");
            hasher.UpdateInt32LE(dataMods.Count);

            for (int m = 0; m < dataMods.Count; m++)
            {
                DiscoveredMod mod = dataMods[m];
                hasher.UpdateUtf8(mod.Metadata.Id);
                hasher.UpdateUtf8(mod.Metadata.Version);

                List<KeyValuePair<string, byte[]>> dataFiles = CollectNormalizedDataFiles(mod);
                hasher.UpdateInt32LE(dataFiles.Count);
                for (int f = 0; f < dataFiles.Count; f++)
                {
                    hasher.UpdateUtf8(dataFiles[f].Key);
                    hasher.UpdateInt32LE(dataFiles[f].Value.Length);
                    hasher.Update(dataFiles[f].Value, 0, dataFiles[f].Value.Length);
                }
            }

            return hasher.Digest();
        }

        public static string ComputeHex(
            ModRegistryContainer registries,
            IReadOnlyList<DiscoveredMod> activeMods,
            ISet<string> initializedModIds = null)
        {
            return Compute(registries, activeMods, initializedModIds).ToString("x16");
        }

        public static bool IsIgnoredAssetPath(string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
            {
                return true;
            }

            string normalized = relativePath.Replace('\\', '/');
            string[] segments = normalized.Split('/');
            for (int i = 0; i < segments.Length; i++)
            {
                string seg = segments[i];
                if (string.IsNullOrEmpty(seg))
                {
                    continue;
                }
                if (seg[0] == '.')
                {
                    return true;
                }
                if (string.Equals(seg, "Thumbs.db", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(seg, "desktop.ini", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
                if (i < segments.Length - 1 &&
                    (string.Equals(seg, "models", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(seg, "textures", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(seg, "sounds", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(seg, "ui", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(seg, "lang", StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }

            string fileName = segments[segments.Length - 1];
            if (fileName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ||
                fileName.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) ||
                fileName.EndsWith(".swp", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return false;
        }

        private static List<KeyValuePair<string, byte[]>> CollectNormalizedDataFiles(DiscoveredMod mod)
        {
            var results = new List<KeyValuePair<string, byte[]>>();
            if (string.IsNullOrEmpty(mod.DirectoryPath) || !Directory.Exists(mod.DirectoryPath))
            {
                return results;
            }

            string fullModDir = Path.GetFullPath(mod.DirectoryPath)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string modPrefix = fullModDir + Path.DirectorySeparatorChar;

            string assetsRel = mod.Manifest != null && mod.Manifest.Assets != null && !string.IsNullOrWhiteSpace(mod.Manifest.Assets.Root)
                ? mod.Manifest.Assets.Root.Trim()
                : "assets";

            string fullAssetsRoot = Path.GetFullPath(Path.Combine(fullModDir, assetsRel))
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!string.Equals(fullAssetsRoot, fullModDir, StringComparison.OrdinalIgnoreCase) &&
                !fullAssetsRoot.StartsWith(modPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return results;
            }

            string dataDir = Path.GetFullPath(Path.Combine(fullAssetsRoot, "data"));
            if (!dataDir.StartsWith(modPrefix, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(dataDir))
            {
                return results;
            }

            if (HasReparsePoint(new DirectoryInfo(dataDir), fullModDir))
            {
                return results;
            }

            string dataPrefix = dataDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var allFiles = new List<string>();
            CollectFilesNonReparse(new DirectoryInfo(dataDir), allFiles);

            for (int i = 0; i < allFiles.Count; i++)
            {
                string filePath = Path.GetFullPath(allFiles[i]);
                if (!filePath.StartsWith(dataPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string rel = filePath.Substring(dataPrefix.Length).Replace('\\', '/');
                if (IsIgnoredAssetPath(rel))
                {
                    continue;
                }

                if (!rel.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                byte[] normalizedBytes = ReadAndNormalizeTextBytes(filePath);
                results.Add(new KeyValuePair<string, byte[]>("data/" + rel, normalizedBytes));
            }

            results.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
            return results;
        }

        private static bool HasReparsePoint(DirectoryInfo dir, string stopAtModRoot)
        {
            DirectoryInfo cur = dir;
            while (cur != null)
            {
                if (string.Equals(
                    cur.FullName.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    stopAtModRoot,
                    StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }
                if ((cur.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    return true;
                }
                cur = cur.Parent;
            }
            return false;
        }

        private static void CollectFilesNonReparse(DirectoryInfo dir, List<string> files)
        {
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                return;
            }

            FileInfo[] fileInfos = dir.GetFiles("*");
            for (int i = 0; i < fileInfos.Length; i++)
            {
                if ((fileInfos[i].Attributes & FileAttributes.ReparsePoint) == 0)
                {
                    files.Add(fileInfos[i].FullName);
                }
            }

            DirectoryInfo[] subDirs = dir.GetDirectories("*");
            for (int i = 0; i < subDirs.Length; i++)
            {
                CollectFilesNonReparse(subDirs[i], files);
            }
        }

        internal static byte[] ReadAndNormalizeTextBytes(string filePath)
        {
            byte[] raw = File.ReadAllBytes(filePath);
            int start = 0;
            // Strip UTF-8 BOM (EF BB BF)
            if (raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF)
            {
                start = 3;
            }

            // Normalize CRLF (\r\n) and standalone CR (\r) to LF (\n)
            using (var ms = new MemoryStream(raw.Length - start))
            {
                for (int i = start; i < raw.Length; i++)
                {
                    byte b = raw[i];
                    if (b == (byte)'\r')
                    {
                        if (i + 1 < raw.Length && raw[i + 1] == (byte)'\n')
                        {
                            i++;
                        }
                        ms.WriteByte((byte)'\n');
                    }
                    else
                    {
                        ms.WriteByte(b);
                    }
                }
                return ms.ToArray();
            }
        }

        private static void WriteSyncedProperties(XxHash64 hasher, IReadOnlyList<SyncedPropertySpec> props)
        {
            int count = props != null ? props.Count : 0;
            hasher.UpdateInt32LE(count);
            for (int i = 0; i < count; i++)
            {
                hasher.UpdateUtf8(props[i].Key);
                hasher.UpdateInt32LE((int)props[i].Kind);
            }
        }

        private static void WriteWagonStatSpecs(XxHash64 hasher, IReadOnlyList<WagonStatModifierSpec> specs)
        {
            int count = specs != null ? specs.Count : 0;
            hasher.UpdateInt32LE(count);
            for (int i = 0; i < count; i++)
            {
                hasher.UpdateInt32LE((int)specs[i].Stat);
                hasher.UpdateInt32LE((int)specs[i].Operation);
                hasher.UpdateSingleLE(specs[i].Value);
            }
        }
    }
}
