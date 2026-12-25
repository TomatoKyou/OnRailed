using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using OnRailed.Api;
using OnRailed.Api.Assets;
using OnRailed.Api.Content;
using OnRailed.Runtime.Loader;
using OnRailed.Runtime.Localization;
using OnRailed.Runtime.Registries;

namespace OnRailed.Runtime.Assets
{
    public sealed class DiscoveredModelAsset
    {
        public ResourceId Id { get; }
        public string ModId { get; }
        public string ModRootPath { get; }
        public string FilePath { get; }
        public string DescriptorPath { get; }
        public bool AllowVanillaOverride { get; }

        public DiscoveredModelAsset(ResourceId id, string modId, string modRootPath, string filePath, string descriptorPath, bool allowVanillaOverride)
        {
            Id = id;
            ModId = modId;
            ModRootPath = modRootPath;
            FilePath = filePath;
            DescriptorPath = descriptorPath;
            AllowVanillaOverride = allowVanillaOverride;
        }
    }

    public sealed class DiscoveredSpriteAsset
    {
        public ResourceId Id { get; }
        public string ModId { get; }
        public string FilePath { get; }
        public string DescriptorPath { get; }
        public bool AllowVanillaOverride { get; }

        public DiscoveredSpriteAsset(ResourceId id, string modId, string filePath, string descriptorPath, bool allowVanillaOverride)
        {
            Id = id;
            ModId = modId;
            FilePath = filePath;
            DescriptorPath = descriptorPath;
            AllowVanillaOverride = allowVanillaOverride;
        }
    }

    public sealed class DiscoveredSoundAsset
    {
        public ResourceId Id { get; }
        public string ModId { get; }
        public string FilePath { get; }

        public DiscoveredSoundAsset(ResourceId id, string modId, string filePath)
        {
            Id = id;
            ModId = modId;
            FilePath = filePath;
        }
    }

    public sealed class DiscoveredUiAsset
    {
        public ResourceId Id { get; }
        public string ModId { get; }
        public string DocumentName { get; }
        public string FilePath { get; }
        public bool AllowVanillaOverride { get; }

        public DiscoveredUiAsset(ResourceId id, string modId, string documentName, string filePath, bool allowVanillaOverride)
        {
            Id = id;
            ModId = modId;
            DocumentName = documentName;
            FilePath = filePath;
            AllowVanillaOverride = allowVanillaOverride;
        }
    }

    /// <summary>
    /// Discovers, validates, and indexes all mod presentation assets (models, textures, sounds, ui, lang)
    /// while ignoring OS/editor junk files and blocking path traversal / internal reparse points.
    /// Presentation assets are explicitly excluded from GameplaySchemaHash.
    /// </summary>
    public sealed class ModAssetCatalog : IAssetService
    {
        private readonly object _sync = new object();
        private readonly IModLogger _logger;

        private readonly Dictionary<ResourceId, DiscoveredModelAsset> _models = new Dictionary<ResourceId, DiscoveredModelAsset>();
        private readonly Dictionary<string, ResourceId> _modelKeyLookup = new Dictionary<string, ResourceId>(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<ResourceId, DiscoveredSpriteAsset> _sprites = new Dictionary<ResourceId, DiscoveredSpriteAsset>();
        private readonly Dictionary<string, ResourceId> _spriteKeyLookup = new Dictionary<string, ResourceId>(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<ResourceId, DiscoveredSoundAsset> _sounds = new Dictionary<ResourceId, DiscoveredSoundAsset>();

        private readonly Dictionary<ResourceId, DiscoveredUiAsset> _uiDocs = new Dictionary<ResourceId, DiscoveredUiAsset>();
        private readonly Dictionary<string, string> _uiDocPathByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public ModAssetCatalog(IModLogger logger = null)
        {
            _logger = logger;
        }

        public IReadOnlyCollection<ResourceId> RegisteredModels
        {
            get { lock (_sync) { return new ReadOnlyCollection<ResourceId>(new List<ResourceId>(_models.Keys)); } }
        }

        public IReadOnlyCollection<ResourceId> RegisteredSprites
        {
            get { lock (_sync) { return new ReadOnlyCollection<ResourceId>(new List<ResourceId>(_sprites.Keys)); } }
        }

        public IReadOnlyCollection<ResourceId> RegisteredSounds
        {
            get { lock (_sync) { return new ReadOnlyCollection<ResourceId>(new List<ResourceId>(_sounds.Keys)); } }
        }

        public IReadOnlyCollection<ResourceId> RegisteredUiDocuments
        {
            get { lock (_sync) { return new ReadOnlyCollection<ResourceId>(new List<ResourceId>(_uiDocs.Keys)); } }
        }

        public void ScanActiveMods(
            IReadOnlyList<DiscoveredMod> activeMods,
            ISet<string> initializedModIds,
            ModRegistryContainer registries,
            LocalizationManager localization)
        {
            if (activeMods == null) return;

            int modelCount = 0;
            int spriteCount = 0;
            int soundCount = 0;
            int uiCount = 0;
            int langEntries = 0;

            for (int i = 0; i < activeMods.Count; i++)
            {
                DiscoveredMod mod = activeMods[i];
                string modId = mod.Metadata.Id;
                if (initializedModIds != null && !initializedModIds.Contains(modId))
                {
                    continue;
                }

                string fullModDir = Path.GetFullPath(mod.DirectoryPath)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!Directory.Exists(fullModDir)) continue;

                string modPrefix = fullModDir + Path.DirectorySeparatorChar;
                string assetsRel = mod.Manifest != null && mod.Manifest.Assets != null && !string.IsNullOrWhiteSpace(mod.Manifest.Assets.Root)
                    ? mod.Manifest.Assets.Root.Trim()
                    : "assets";
                bool overridesVanilla = mod.Manifest != null && mod.Manifest.Assets != null && mod.Manifest.Assets.OverridesVanilla;

                string fullAssetsRoot = Path.GetFullPath(Path.Combine(fullModDir, assetsRel))
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!string.Equals(fullAssetsRoot, fullModDir, StringComparison.OrdinalIgnoreCase) &&
                    !fullAssetsRoot.StartsWith(modPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    _logger?.Warn("Assets: Rejected out-of-bounds assets.root '" + assetsRel + "' for mod '" + modId + "'.");
                    continue;
                }

                if (!Directory.Exists(fullAssetsRoot)) continue;

                modelCount += ScanModels(modId, fullModDir, fullAssetsRoot, overridesVanilla);
                spriteCount += ScanSprites(modId, fullModDir, fullAssetsRoot, overridesVanilla);
                soundCount += ScanSounds(modId, fullModDir, fullAssetsRoot);
                uiCount += ScanUiDocuments(modId, fullModDir, fullAssetsRoot, overridesVanilla);
                langEntries += ScanLanguages(modId, fullModDir, fullAssetsRoot, localization);
            }

            // Also index any explicitly registered UiScreenDefinition paths from Registries.UiScreens
            if (registries != null)
            {
                var modDirs = new Dictionary<string, DiscoveredMod>(StringComparer.Ordinal);
                for (int i = 0; i < activeMods.Count; i++)
                {
                    modDirs[activeMods[i].Metadata.Id] = activeMods[i];
                }

                foreach (KeyValuePair<ResourceId, UiScreenDefinition> kvp in registries.UiScreens.Entries)
                {
                    if (!modDirs.TryGetValue(kvp.Key.Namespace, out DiscoveredMod mod)) continue;
                    string fullModDir = Path.GetFullPath(mod.DirectoryPath)
                        .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    string modPrefix = fullModDir + Path.DirectorySeparatorChar;

                    string relPath = kvp.Value.RelativeJsonPath.Replace('/', Path.DirectorySeparatorChar);
                    string fullPath = Path.GetFullPath(Path.Combine(fullModDir, relPath));
                    if (!fullPath.StartsWith(modPrefix, StringComparison.OrdinalIgnoreCase) ||
                        !File.Exists(fullPath) ||
                        HasReparsePointBelowRoot(fullPath, fullModDir))
                    {
                        continue;
                    }

                    bool allowOverride = mod.Manifest != null && mod.Manifest.Assets != null && mod.Manifest.Assets.OverridesVanilla;
                    string docName = kvp.Key.ToString() + ".ui.json";
                    RegisterUiAsset(kvp.Key, mod.Metadata.Id, docName, fullPath, allowOverride);
                }
            }

            _logger?.Info(
                "Assets: Discovered " + modelCount + " model(s), " + spriteCount + " sprite(s), " +
                soundCount + " sound(s), " + uiCount + " UI doc(s), " + langEntries + " lang string(s).");
        }

        public bool HasModel(ResourceId modelId)
        {
            lock (_sync) { return _models.ContainsKey(modelId); }
        }

        public bool HasModel(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return false;
            lock (_sync) { return _modelKeyLookup.ContainsKey(key); }
        }

        public bool HasSprite(ResourceId spriteId)
        {
            lock (_sync) { return _sprites.ContainsKey(spriteId); }
        }

        public bool HasSprite(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return false;
            lock (_sync) { return _spriteKeyLookup.ContainsKey(key); }
        }

        public bool HasSound(ResourceId soundId)
        {
            lock (_sync) { return _sounds.ContainsKey(soundId); }
        }

        public bool TryGetSoundPath(ResourceId soundId, out string filePath)
        {
            lock (_sync)
            {
                if (_sounds.TryGetValue(soundId, out DiscoveredSoundAsset asset))
                {
                    filePath = asset.FilePath;
                    return true;
                }
            }
            filePath = null;
            return false;
        }

        public bool HasUiDocument(ResourceId uiId)
        {
            lock (_sync) { return _uiDocs.ContainsKey(uiId); }
        }

        public bool TryGetUiJson(string documentName, out string json)
        {
            json = null;
            if (string.IsNullOrWhiteSpace(documentName)) return false;

            string normalized = documentName.Trim().Replace('\\', '/');
            string path = null;
            lock (_sync)
            {
                if (!_uiDocPathByName.TryGetValue(normalized, out path) &&
                    !normalized.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    _uiDocPathByName.TryGetValue(normalized + ".json", out path);
                }
            }

            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return false;
            }

            try
            {
                json = File.ReadAllText(path, Encoding.UTF8);
                return true;
            }
            catch (Exception ex)
            {
                _logger?.Warn("Assets: Failed reading UI document '" + documentName + "': " + ex.Message);
                return false;
            }
        }

        public List<DiscoveredModelAsset> SnapshotModels()
        {
            lock (_sync) { return new List<DiscoveredModelAsset>(_models.Values); }
        }

        public List<DiscoveredSpriteAsset> SnapshotSprites()
        {
            lock (_sync) { return new List<DiscoveredSpriteAsset>(_sprites.Values); }
        }

        public ParsedModelData ParseModelAsset(DiscoveredModelAsset asset)
        {
            if (asset == null) throw new ArgumentNullException(nameof(asset));

            ModelMetadataDescriptor meta = null;
            if (!string.IsNullOrEmpty(asset.DescriptorPath) && File.Exists(asset.DescriptorPath))
            {
                string metaJson = File.ReadAllText(asset.DescriptorPath, Encoding.UTF8);
                meta = JsonConvert.DeserializeObject<ModelMetadataDescriptor>(metaJson);
            }

            float scale = meta != null && meta.Scale.HasValue ? meta.Scale.Value : 0f;
            float ox = meta != null && meta.Offset != null && meta.Offset.Length > 0 ? meta.Offset[0] : 0f;
            float oy = meta != null && meta.Offset != null && meta.Offset.Length > 1 ? meta.Offset[1] : 0f;
            float oz = meta != null && meta.Offset != null && meta.Offset.Length > 2 ? meta.Offset[2] : 0f;
            bool flip = meta != null && meta.FlipWinding;

            var animations = new Dictionary<string, List<MeshFrameData>>(StringComparer.OrdinalIgnoreCase);

            if (meta != null && meta.Animations != null && meta.Animations.Count > 0)
            {
                string baseDir = Path.GetDirectoryName(asset.DescriptorPath ?? asset.FilePath);
                foreach (KeyValuePair<string, List<string>> kvp in meta.Animations)
                {
                    if (string.IsNullOrWhiteSpace(kvp.Key) || kvp.Value == null) continue;
                    var frames = new List<MeshFrameData>();
                    for (int f = 0; f < kvp.Value.Count; f++)
                    {
                        string frameRel = kvp.Value[f];
                        if (string.IsNullOrWhiteSpace(frameRel)) continue;
                        string frameFull = ResolveSiblingSafePath(baseDir, frameRel, asset.ModRootPath);
                        if (frameFull == null || !File.Exists(frameFull)) continue;
                        frames.AddRange(ParseGeometryFile(frameFull, asset.Id + "_" + kvp.Key + "_" + f, scale, ox, oy, oz, flip));
                    }
                    if (frames.Count > 0)
                    {
                        animations[kvp.Key] = frames;
                    }
                }
            }

            if (animations.Count == 0)
            {
                string geomFile = asset.FilePath;
                if (meta != null && !string.IsNullOrWhiteSpace(meta.Source))
                {
                    string baseDir = Path.GetDirectoryName(asset.DescriptorPath ?? asset.FilePath);
                    string resolved = ResolveSiblingSafePath(baseDir, meta.Source, asset.ModRootPath);
                    if (resolved != null && File.Exists(resolved))
                    {
                        geomFile = resolved;
                    }
                }

                if (string.IsNullOrEmpty(geomFile) || !File.Exists(geomFile))
                {
                    throw new FileNotFoundException("Model geometry file not found for '" + asset.Id + "'.", geomFile);
                }

                List<MeshFrameData> idleFrames = ParseGeometryFile(geomFile, asset.Id.ToString(), scale, ox, oy, oz, flip);
                animations["Idle"] = idleFrames;
            }

            string vanillaOverride = asset.AllowVanillaOverride && meta != null && !string.IsNullOrWhiteSpace(meta.OverrideVanilla)
                ? meta.OverrideVanilla.Trim()
                : null;
            string group = meta != null && !string.IsNullOrWhiteSpace(meta.Group) ? meta.Group.Trim() : asset.ModId;

            if (!string.IsNullOrEmpty(vanillaOverride))
            {
                lock (_sync) { _modelKeyLookup[vanillaOverride] = asset.Id; }
            }

            return new ParsedModelData(asset.Id, asset.Id.ToString(), vanillaOverride, group, animations);
        }

        public SpriteMetadataDescriptor LoadSpriteMetadata(DiscoveredSpriteAsset asset)
        {
            if (asset == null || string.IsNullOrEmpty(asset.DescriptorPath) || !File.Exists(asset.DescriptorPath))
            {
                return new SpriteMetadataDescriptor();
            }

            try
            {
                string json = File.ReadAllText(asset.DescriptorPath, Encoding.UTF8);
                SpriteMetadataDescriptor meta = JsonConvert.DeserializeObject<SpriteMetadataDescriptor>(json) ?? new SpriteMetadataDescriptor();
                if (!asset.AllowVanillaOverride)
                {
                    meta.OverrideVanilla = null;
                }
                else if (!string.IsNullOrWhiteSpace(meta.OverrideVanilla))
                {
                    lock (_sync) { _spriteKeyLookup[meta.OverrideVanilla.Trim()] = asset.Id; }
                }
                return meta;
            }
            catch (Exception ex)
            {
                _logger?.Warn("Assets: Invalid sprite metadata '" + asset.DescriptorPath + "': " + ex.Message);
                return new SpriteMetadataDescriptor();
            }
        }

        private static List<MeshFrameData> ParseGeometryFile(
            string filePath,
            string baseName,
            float scale,
            float ox,
            float oy,
            float oz,
            bool flipWinding)
        {
            if (filePath.EndsWith(".vox", StringComparison.OrdinalIgnoreCase))
            {
                float effScale = scale > 0f ? scale : VoxModelParser.DefaultVoxelScale;
                return VoxModelParser.ParseFile(filePath, baseName, effScale, ox, oy, oz, flipWinding);
            }
            if (filePath.EndsWith(".obj", StringComparison.OrdinalIgnoreCase))
            {
                float effScale = scale > 0f ? scale : 1.0f;
                return new List<MeshFrameData>
                {
                    ObjModelParser.ParseFile(filePath, baseName, effScale, ox, oy, oz, flipWinding)
                };
            }
            throw new NotSupportedException("Unsupported 3D model format: " + Path.GetExtension(filePath));
        }

        private int ScanModels(string modId, string fullModDir, string fullAssetsRoot, bool overridesVanilla)
        {
            string modelsDir = Path.Combine(fullAssetsRoot, "models");
            List<string> files = CollectSafeFiles(modelsDir, fullModDir);
            if (files.Count == 0) return 0;

            string dirPrefix = Path.GetFullPath(modelsDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var descriptors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var geomFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < files.Count; i++)
            {
                string f = files[i];
                string rel = f.Substring(dirPrefix.Length).Replace('\\', '/');
                if (IsJunkFile(rel)) continue;

                if (rel.EndsWith(".model.json", StringComparison.OrdinalIgnoreCase))
                {
                    string stem = rel.Substring(0, rel.Length - ".model.json".Length);
                    descriptors[stem] = f;
                }
                else if (rel.EndsWith(".vox", StringComparison.OrdinalIgnoreCase) ||
                         rel.EndsWith(".obj", StringComparison.OrdinalIgnoreCase))
                {
                    string stem = rel.Substring(0, rel.Length - 4);
                    // Prefer .vox over .obj if both share a stem
                    if (!geomFiles.ContainsKey(stem) || rel.EndsWith(".vox", StringComparison.OrdinalIgnoreCase))
                    {
                        geomFiles[stem] = f;
                    }
                }
            }

            var allStems = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string k in geomFiles.Keys) allStems.Add(k);
            foreach (string k in descriptors.Keys) allStems.Add(k);

            int added = 0;
            foreach (string stem in allStems)
            {
                string pathId = NormalizeResourcePath(stem);
                if (!ResourceId.TryParse(modId + ":" + pathId, out ResourceId resId))
                {
                    _logger?.Warn("Assets: Skipped model with invalid ResourceId path '" + stem + "' in mod '" + modId + "'.");
                    continue;
                }

                geomFiles.TryGetValue(stem, out string geomPath);
                descriptors.TryGetValue(stem, out string descPath);
                var asset = new DiscoveredModelAsset(resId, modId, fullModDir, geomPath, descPath, overridesVanilla);

                string eagerOverrideKey = null;
                if (overridesVanilla && !string.IsNullOrEmpty(descPath) && File.Exists(descPath))
                {
                    try
                    {
                        var desc = JsonConvert.DeserializeObject<ModelMetadataDescriptor>(File.ReadAllText(descPath, Encoding.UTF8));
                        if (desc != null && !string.IsNullOrWhiteSpace(desc.OverrideVanilla))
                        {
                            eagerOverrideKey = desc.OverrideVanilla.Trim();
                        }
                    }
                    catch { }
                }

                lock (_sync)
                {
                    _models[resId] = asset;
                    _modelKeyLookup[resId.ToString()] = resId;
                    if (!string.IsNullOrEmpty(eagerOverrideKey))
                    {
                        _modelKeyLookup[eagerOverrideKey] = resId;
                    }
                }
                added++;
            }

            return added;
        }

        private int ScanSprites(string modId, string fullModDir, string fullAssetsRoot, bool overridesVanilla)
        {
            string texturesDir = Path.Combine(fullAssetsRoot, "textures");
            List<string> files = CollectSafeFiles(texturesDir, fullModDir);
            if (files.Count == 0) return 0;

            string dirPrefix = Path.GetFullPath(texturesDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            int added = 0;

            for (int i = 0; i < files.Count; i++)
            {
                string f = files[i];
                string rel = f.Substring(dirPrefix.Length).Replace('\\', '/');
                if (IsJunkFile(rel) || !rel.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) continue;

                string stem = rel.Substring(0, rel.Length - 4);
                string pathId = NormalizeResourcePath(stem);
                if (!ResourceId.TryParse(modId + ":" + pathId, out ResourceId resId))
                {
                    _logger?.Warn("Assets: Skipped sprite with invalid ResourceId path '" + stem + "' in mod '" + modId + "'.");
                    continue;
                }

                string descPath = f.Substring(0, f.Length - 4) + ".sprite.json";
                if (!File.Exists(descPath) || HasReparsePointBelowRoot(descPath, fullModDir))
                {
                    descPath = null;
                }

                var asset = new DiscoveredSpriteAsset(resId, modId, f, descPath, overridesVanilla);
                string eagerOverrideKey = null;
                if (overridesVanilla && !string.IsNullOrEmpty(descPath))
                {
                    try
                    {
                        var desc = JsonConvert.DeserializeObject<SpriteMetadataDescriptor>(File.ReadAllText(descPath, Encoding.UTF8));
                        if (desc != null && !string.IsNullOrWhiteSpace(desc.OverrideVanilla))
                        {
                            eagerOverrideKey = desc.OverrideVanilla.Trim();
                        }
                    }
                    catch { }
                }

                lock (_sync)
                {
                    _sprites[resId] = asset;
                    _spriteKeyLookup[resId.ToString()] = resId;
                    if (!string.IsNullOrEmpty(eagerOverrideKey))
                    {
                        _spriteKeyLookup[eagerOverrideKey] = resId;
                    }
                }
                added++;
            }

            return added;
        }

        private static readonly string[] SoundSubdirectories = { "sounds", "audio" };

        private int ScanSounds(string modId, string fullModDir, string fullAssetsRoot)
        {
            int added = 0;
            var seenForMod = new HashSet<ResourceId>();

            for (int d = 0; d < SoundSubdirectories.Length; d++)
            {
                string soundsDir = Path.Combine(fullAssetsRoot, SoundSubdirectories[d]);
                List<string> files = CollectSafeFiles(soundsDir, fullModDir);
                if (files.Count == 0) continue;

                string dirPrefix = Path.GetFullPath(soundsDir)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

                for (int i = 0; i < files.Count; i++)
                {
                    string f = files[i];
                    string rel = f.Substring(dirPrefix.Length).Replace('\\', '/');
                    if (IsJunkFile(rel)) continue;
                    if (!rel.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase) &&
                        !rel.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string stem = rel.Substring(0, rel.Length - 4);
                    string pathId = NormalizeResourcePath(stem);
                    if (!ResourceId.TryParse(modId + ":" + pathId, out ResourceId resId))
                    {
                        _logger?.Warn("Assets: Skipped sound with invalid ResourceId path '" + stem + "' in mod '" + modId + "'.");
                        continue;
                    }

                    if (!seenForMod.Add(resId)) continue;

                    var asset = new DiscoveredSoundAsset(resId, modId, f);
                    lock (_sync)
                    {
                        _sounds[resId] = asset;
                    }
                    added++;
                }
            }

            return added;
        }

        private int ScanUiDocuments(string modId, string fullModDir, string fullAssetsRoot, bool overridesVanilla)
        {
            string uiDir = Path.Combine(fullAssetsRoot, "ui");
            List<string> files = CollectSafeFiles(uiDir, fullModDir);
            if (files.Count == 0) return 0;

            string dirPrefix = Path.GetFullPath(uiDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            int added = 0;

            for (int i = 0; i < files.Count; i++)
            {
                string f = files[i];
                string rel = f.Substring(dirPrefix.Length).Replace('\\', '/');
                if (IsJunkFile(rel) || !rel.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;

                string stem = rel.EndsWith(".ui.json", StringComparison.OrdinalIgnoreCase)
                    ? rel.Substring(0, rel.Length - ".ui.json".Length)
                    : rel.EndsWith(".settings.json", StringComparison.OrdinalIgnoreCase)
                        ? rel.Substring(0, rel.Length - ".settings.json".Length) + "_settings"
                        : rel.Substring(0, rel.Length - ".json".Length);

                string pathId = NormalizeResourcePath(stem);
                if (!ResourceId.TryParse(modId + ":" + pathId, out ResourceId resId))
                {
                    _logger?.Warn("Assets: Skipped UI document with invalid ResourceId path '" + rel + "' in mod '" + modId + "'.");
                    continue;
                }

                RegisterUiAsset(resId, modId, modId + ":" + rel, f, overridesVanilla);
                if (overridesVanilla)
                {
                    lock (_sync)
                    {
                        _uiDocPathByName[rel] = f;
                    }
                }
                added++;
            }

            return added;
        }

        private void RegisterUiAsset(ResourceId id, string modId, string docName, string fullPath, bool allowOverride)
        {
            lock (_sync)
            {
                _uiDocs[id] = new DiscoveredUiAsset(id, modId, docName, fullPath, allowOverride);
                _uiDocPathByName[docName] = fullPath;
                _uiDocPathByName[id.ToString()] = fullPath;
                _uiDocPathByName[id.ToString() + ".ui.json"] = fullPath;
                _uiDocPathByName[id.ToString() + ".json"] = fullPath;
            }
        }

        private int ScanLanguages(string modId, string fullModDir, string fullAssetsRoot, LocalizationManager localization)
        {
            if (localization == null) return 0;

            string langDir = Path.Combine(fullAssetsRoot, "lang");
            List<string> files = CollectSafeFiles(langDir, fullModDir);
            if (files.Count == 0) return 0;

            string dirPrefix = Path.GetFullPath(langDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            int totalEntries = 0;

            for (int i = 0; i < files.Count; i++)
            {
                string f = files[i];
                string rel = f.Substring(dirPrefix.Length).Replace('\\', '/');
                if (IsJunkFile(rel) || !rel.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;

                string locale = Path.GetFileNameWithoutExtension(rel);
                totalEntries += localization.LoadJsonFile(locale, f, modId + "/lang/" + rel);
            }

            return totalEntries;
        }

        private static List<string> CollectSafeFiles(string subDir, string fullModDir)
        {
            var results = new List<string>();
            if (!Directory.Exists(subDir)) return results;

            string fullSub = Path.GetFullPath(subDir);
            string modPrefix = fullModDir + Path.DirectorySeparatorChar;
            if (!fullSub.StartsWith(modPrefix, StringComparison.OrdinalIgnoreCase)) return results;
            if (HasReparsePointBelowRoot(fullSub, fullModDir)) return results;

            CollectNonReparseFilesRecursive(new DirectoryInfo(fullSub), results);
            results.Sort(StringComparer.Ordinal);
            return results;
        }

        private static void CollectNonReparseFilesRecursive(DirectoryInfo dir, List<string> files)
        {
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) return;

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
                CollectNonReparseFilesRecursive(subDirs[i], files);
            }
        }

        private static bool HasReparsePointBelowRoot(string targetPath, string stopAtModRoot)
        {
            string full = Path.GetFullPath(targetPath);
            if (File.Exists(full) && (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
            {
                return true;
            }

            DirectoryInfo cur = Directory.Exists(full) ? new DirectoryInfo(full) : new DirectoryInfo(Path.GetDirectoryName(full));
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

        private static string ResolveSiblingSafePath(string baseDir, string relPath, string stopAtModRoot)
        {
            if (string.IsNullOrWhiteSpace(baseDir) || string.IsNullOrWhiteSpace(relPath)) return null;
            string fullBase = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string fullTarget = Path.GetFullPath(Path.Combine(fullBase, relPath.Replace('/', Path.DirectorySeparatorChar)));
            if (!fullTarget.StartsWith(fullBase + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            if (!string.IsNullOrEmpty(stopAtModRoot) && HasReparsePointBelowRoot(fullTarget, stopAtModRoot))
            {
                return null;
            }
            return fullTarget;
        }

        private static bool IsJunkFile(string relPath)
        {
            if (string.IsNullOrWhiteSpace(relPath)) return true;
            string[] segs = relPath.Replace('\\', '/').Split('/');
            for (int i = 0; i < segs.Length; i++)
            {
                string s = segs[i];
                if (s.Length == 0) continue;
                if (s[0] == '.') return true;
                if (string.Equals(s, "Thumbs.db", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(s, "desktop.ini", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            string leaf = segs[segs.Length - 1];
            return leaf.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ||
                   leaf.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) ||
                   leaf.EndsWith(".swp", StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeResourcePath(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            string[] segments = raw.Replace('\\', '/').Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            var cleanSegments = new List<string>(segments.Length);

            for (int s = 0; s < segments.Length; s++)
            {
                string seg = segments[s];
                var sb = new StringBuilder(seg.Length);
                for (int i = 0; i < seg.Length; i++)
                {
                    char c = char.ToLowerInvariant(seg[i]);
                    if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_')
                    {
                        sb.Append(c);
                    }
                    else
                    {
                        sb.Append('_');
                    }
                }
                if (sb.Length > 0)
                {
                    cleanSegments.Add(sb.ToString());
                }
            }
            return string.Join("/", cleanSegments);
        }
    }
}
