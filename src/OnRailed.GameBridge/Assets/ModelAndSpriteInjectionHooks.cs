using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using OnRailed.Api;
using OnRailed.GameBridge.Symbols;
using OnRailed.Runtime;
using OnRailed.Runtime.Assets;

namespace OnRailed.GameBridge.Assets
{
    /// <summary>
    /// Injects mod 3D models (.vox / .obj / .model.json -> h.hU -> K.Kc -> h.hl -> h.hM into L.Lg.Bsj & BsK)
    /// and packs mod 2D PNG sprites into dynamic runtime Texture2D atlases (-> K.KH into L.Lg.Bsl).
    /// </summary>
    internal static class ModelAndSpriteInjectionHooks
    {
        private static readonly object AtlasSync = new object();
        private static readonly List<Texture2D> OwnedTextures = new List<Texture2D>();
        private static readonly List<Texture2D> RetiredTextures = new List<Texture2D>();
        private static bool _shutdownRegistered;

        private static RuntimeSession _session;
        private static SymbolBindingManager _symbols;
        private static IModLogger _logger;

        private static Type _vertexType;
        private static ConstructorInfo _vertexCtor;
        private static Type _meshDataType;
        private static ConstructorInfo _meshDataCtor;
        private static MethodInfo _meshDataGetVertices;
        private static MethodInfo _meshDataAddIndex;
        private static Type _meshPartType;
        private static ConstructorInfo _meshPartCtor;
        private static MethodInfo _meshPartSetId;
        private static Type _animEnumType;
        private static FieldInfo _animFrameDurationsField;
        private static Type _gameModelType;
        private static ConstructorInfo _gameModelCtor;
        private static FieldInfo _modelsDictField;
        private static FieldInfo _meshPartListField;

        private static Type _spriteEntryType;
        private static ConstructorInfo _spriteEntryCtor;
        private static FieldInfo _spritesDictField;

        internal static int Install(
            Harmony harmony,
            RuntimeSession session,
            SymbolBindingManager symbols,
            IModLogger logger,
            out bool essentialOk)
        {
            _session = session;
            _symbols = symbols;
            _logger = logger;

            _vertexType = symbols.ResolveType(SymbolKeys.Types.VertexPositionColorNormal);
            _vertexCtor = symbols.ResolveConstructor(SymbolKeys.Methods.VertexCtor);
            _meshDataType = symbols.ResolveType(SymbolKeys.Types.MeshData);
            _meshDataCtor = symbols.ResolveConstructor(SymbolKeys.Methods.MeshDataCtor);
            _meshDataGetVertices = symbols.ResolveMethod(SymbolKeys.Methods.MeshDataGetVertices);
            _meshDataAddIndex = symbols.ResolveMethod(SymbolKeys.Methods.MeshDataAddIndex);
            _meshPartType = symbols.ResolveType(SymbolKeys.Types.MeshPart);
            _meshPartCtor = symbols.ResolveConstructor(SymbolKeys.Methods.MeshPartCtor);
            _meshPartSetId = ResolveMeshPartSetId(_meshPartType, symbols.ResolveMethod(SymbolKeys.Methods.MeshPartSetId), logger);
            _animEnumType = symbols.ResolveType(SymbolKeys.Types.ModelAnimationType);
            _animFrameDurationsField = ResolveAnimFrameDurationsField(_animEnumType);
            _gameModelType = symbols.ResolveType(SymbolKeys.Types.GameModel);
            _gameModelCtor = symbols.ResolveConstructor(SymbolKeys.Methods.GameModelCtor);
            _modelsDictField = symbols.ResolveField(SymbolKeys.Fields.AssetModelsDict);
            _meshPartListField = symbols.ResolveField(SymbolKeys.Fields.AssetMeshPartList);

            _spriteEntryType = symbols.ResolveType(SymbolKeys.Types.SpriteEntry);
            _spriteEntryCtor = symbols.ResolveConstructor(SymbolKeys.Methods.SpriteEntryCtor);
            _spritesDictField = symbols.ResolveField(SymbolKeys.Fields.AssetSpritesDict);

            int patched = 0;

            bool modelsOk = MethodLookup.TryPatch(
                harmony,
                symbols.ResolveMethod(SymbolKeys.Methods.AssetLoadModels),
                prefix: null,
                postfix: new HarmonyMethod(typeof(ModelAndSpriteInjectionHooks), nameof(OnLoadModelsPostfix)),
                logger,
                "AssetModels: " + symbols.DescribeMethod(SymbolKeys.Methods.AssetLoadModels) + " [inject .vox/.obj -> h.hM into L.Lg]");
            if (modelsOk) patched++;

            bool spritesOk = MethodLookup.TryPatch(
                harmony,
                symbols.ResolveMethod(SymbolKeys.Methods.AssetLoadSprites),
                prefix: null,
                postfix: new HarmonyMethod(typeof(ModelAndSpriteInjectionHooks), nameof(OnLoadSpritesPostfix)),
                logger,
                "AssetSprites: " + symbols.DescribeMethod(SymbolKeys.Methods.AssetLoadSprites) + " [dynamic PNG atlas -> K.KH into L.Lg.Bsl]");
            if (spritesOk) patched++;

            if (!_shutdownRegistered)
            {
                _shutdownRegistered = true;
                AppDomain.CurrentDomain.ProcessExit += (s, e) => DisposeOwnedTextures();
            }

            essentialOk = modelsOk &&
                          spritesOk &&
                          _vertexCtor != null &&
                          _meshDataCtor != null &&
                          _meshDataGetVertices != null &&
                          _meshDataAddIndex != null &&
                          _meshPartCtor != null &&
                          _meshPartSetId != null &&
                          !_meshPartSetId.IsPrivate &&
                          _animEnumType != null &&
                          _gameModelCtor != null &&
                          _modelsDictField != null &&
                          _meshPartListField != null &&
                          _spriteEntryCtor != null &&
                          _spritesDictField != null;

            return patched;
        }

        private static void OnLoadModelsPostfix(object __instance)
        {
            if (__instance == null || _session == null) return;
            OnRailed.GameBridge.Entities.ModdedEntityRuntimeBridge.ActiveAssetManager = __instance;

            List<DiscoveredModelAsset> models = _session.Assets.SnapshotModels();
            if (models.Count == 0) return;

            IDictionary modelsDict = _modelsDictField?.GetValue(__instance) as IDictionary;
            IList meshPartList = _meshPartListField?.GetValue(__instance) as IList;
            if (modelsDict == null || meshPartList == null)
            {
                _logger?.Warn("AssetModels: Could not access L.Lg model dictionary or mesh part list.");
                return;
            }

            int injected = 0;
            for (int i = 0; i < models.Count; i++)
            {
                DiscoveredModelAsset asset = models[i];
                try
                {
                    ParsedModelData parsed = _session.Assets.ParseModelAsset(asset);
                    object gameModel = BuildGameModel(parsed, out List<object> createdParts);
                    if (gameModel == null) continue;

                    lock (meshPartList)
                    {
                        for (int p = 0; p < createdParts.Count; p++)
                        {
                            int nextId = meshPartList.Count;
                            _meshPartSetId.Invoke(createdParts[p], new object[] { nextId });
                            meshPartList.Add(createdParts[p]);
                        }
                    }

                    lock (modelsDict)
                    {
                        modelsDict[parsed.ModelKey] = gameModel;
                        if (parsed.Id.IsValid &&
                            !parsed.Id.Path.StartsWith("models/", StringComparison.OrdinalIgnoreCase))
                        {
                            string prefixedAlias = parsed.Id.Namespace + ":models/" + parsed.Id.Path;
                            if (!modelsDict.Contains(prefixedAlias))
                            {
                                modelsDict[prefixedAlias] = gameModel;
                            }
                        }
                        if (!string.IsNullOrEmpty(parsed.VanillaOverrideKey))
                        {
                            modelsDict[parsed.VanillaOverrideKey] = gameModel;
                        }
                    }

                    injected++;
                }
                catch (Exception ex)
                {
                    _logger?.Error("AssetModels: Failed injecting 3D model '" + asset.Id + "'.", ex);
                }
            }

            _logger?.Info("AssetModels: Injected " + injected + "/" + models.Count + " custom 3D model(s) into L.Lg.");
        }

        internal static object BuildGameModel(ParsedModelData parsed, out List<object> allParts)
        {
            allParts = new List<object>();
            if (parsed == null || parsed.Animations.Count == 0) return null;

            Type listPartType = typeof(List<>).MakeGenericType(_meshPartType);
            Type dictType = typeof(Dictionary<,>).MakeGenericType(_animEnumType, listPartType);
            IDictionary animDict = (IDictionary)Activator.CreateInstance(dictType);

            foreach (KeyValuePair<string, List<MeshFrameData>> kvp in parsed.Animations)
            {
                object animKey;
                try
                {
                    animKey = Enum.Parse(_animEnumType, kvp.Key, ignoreCase: true);
                }
                catch
                {
                    _logger?.Warn("AssetModels: Skipping unknown animation state '" + kvp.Key + "' on model '" + parsed.Id + "'.");
                    continue;
                }

                IList partList = animDict.Contains(animKey)
                    ? (IList)animDict[animKey]
                    : (IList)Activator.CreateInstance(listPartType);

                for (int f = 0; f < kvp.Value.Count; f++)
                {
                    MeshFrameData frame = kvp.Value[f];
                    if (frame.Vertices.Count == 0 || frame.Indices.Count < 3) continue;

                    object kc = _meshDataCtor.Invoke(new object[] { 0 });
                    IList verts = (IList)_meshDataGetVertices.Invoke(kc, null);
                    for (int v = 0; v < frame.Vertices.Count; v++)
                    {
                        MeshVertex mv = frame.Vertices[v];
                        object nativeVert = _vertexCtor.Invoke(new object[]
                        {
                            new Vector3(mv.X, mv.Y, mv.Z),
                            new Vector3(mv.Nx, mv.Ny, mv.Nz),
                            new Color(mv.R, mv.G, mv.B, mv.A)
                        });
                        verts.Add(nativeVert);
                    }

                    for (int idx = 0; idx < frame.Indices.Count; idx++)
                    {
                        _meshDataAddIndex.Invoke(kc, new object[] { frame.Indices[idx] });
                    }

                    object part = _meshPartCtor.Invoke(new object[] { kc, (Matrix?)Matrix.Identity });
                    partList.Add(part);
                }

                if (partList.Count > 0)
                {
                    EnsureAnimationFrameDurations(animKey, partList.Count);
                    animDict[animKey] = partList;
                }
            }

            if (animDict.Count == 0) return null;

            // Collect allParts only from final retained animation entries (zero orphaned parts in L.Lg.BsK)
            foreach (object listObj in animDict.Values)
            {
                if (listObj is IList pl)
                {
                    for (int i = 0; i < pl.Count; i++) allParts.Add(pl[i]);
                }
            }

            return _gameModelCtor.Invoke(new object[]
            {
                animDict,
                (Color?)null,
                parsed.ModelKey,
                parsed.Group ?? string.Empty
            });
        }

        private static MethodInfo ResolveMeshPartSetId(Type meshPartType, MethodInfo symbolResolved, IModLogger logger)
        {
            // h.hl declares TWO void(int) instance methods:
            //   private void A(int)  -> sets atz (triangle count, overwritten lazily by f())
            //   internal void a(int) -> sets aUE (mesh ID index into L.Lg.BsK / g.gr.aOF)
            // Guard against stale/unfiltered symbol bindings resolving to private A(int), which leaves
            // aUE == 0 and causes every custom .vox/.obj model to draw BsK[0] instead of its own mesh!
            if (symbolResolved != null && !symbolResolved.IsPrivate)
            {
                return symbolResolved;
            }

            if (meshPartType != null)
            {
                MethodInfo[] methods = meshPartType.GetMethods(
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                for (int i = 0; i < methods.Length; i++)
                {
                    MethodInfo m = methods[i];
                    if (m.IsPrivate || m.ReturnType != typeof(void)) continue;
                    ParameterInfo[] ps = m.GetParameters();
                    if (ps.Length == 1 && ps[0].ParameterType == typeof(int))
                    {
                        if (symbolResolved != null && symbolResolved != m)
                        {
                            logger?.Warn(
                                "AssetModels: Overriding private MeshPart.SetId binding '" +
                                symbolResolved.DeclaringType?.FullName + "::" + symbolResolved.Name +
                                "' with non-private mesh ID setter '" + m.DeclaringType?.FullName + "::" + m.Name + "'.");
                        }
                        return m;
                    }
                }
            }

            return symbolResolved;
        }

        private static FieldInfo ResolveAnimFrameDurationsField(Type animEnumType)
        {
            Type containerType = animEnumType?.DeclaringType;
            if (containerType == null) return null;

            Type expectedDictType = typeof(Dictionary<,>).MakeGenericType(animEnumType, typeof(float[]));
            FieldInfo[] fields = containerType.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            for (int i = 0; i < fields.Length; i++)
            {
                if (fields[i].FieldType == expectedDictType)
                {
                    return fields[i];
                }
            }
            return null;
        }

        private static void EnsureAnimationFrameDurations(object animKey, int frameCount)
        {
            if (frameCount <= 1 || _animFrameDurationsField == null || animKey == null) return;
            try
            {
                if (!(_animFrameDurationsField.GetValue(null) is IDictionary durationsDict)) return;
                lock (durationsDict)
                {
                    if (durationsDict.Contains(animKey) && durationsDict[animKey] is float[] existing)
                    {
                        if (existing.Length < frameCount)
                        {
                            var expanded = new float[frameCount];
                            Array.Copy(existing, expanded, existing.Length);
                            for (int i = existing.Length; i < frameCount; i++) expanded[i] = 1f;
                            durationsDict[animKey] = expanded;
                        }
                    }
                    else
                    {
                        var created = new float[frameCount];
                        for (int i = 0; i < frameCount; i++) created[i] = 1f;
                        durationsDict[animKey] = created;
                    }
                }
            }
            catch
            {
            }
        }

        private static void OnLoadSpritesPostfix(object __instance)
        {
            if (__instance == null || _session == null) return;

            List<DiscoveredSpriteAsset> sprites = _session.Assets.SnapshotSprites();
            if (sprites.Count == 0) return;

            IDictionary spritesDict = _spritesDictField?.GetValue(__instance) as IDictionary;
            if (spritesDict == null)
            {
                _logger?.Warn("AssetSprites: Could not access L.Lg.Bsl sprite dictionary.");
                return;
            }

            GraphicsDevice device;
            lock (spritesDict)
            {
                device = TryExtractGraphicsDevice(spritesDict);
            }
            if (device == null)
            {
                _logger?.Warn("AssetSprites: Could not obtain active FNA GraphicsDevice; skipping dynamic sprite atlas injection.");
                return;
            }

            var loaded = new Dictionary<string, LoadedSpriteBitmap>(StringComparer.Ordinal);
            var inputs = new List<AtlasInputRect>();
            var newOwnedTextures = new List<Texture2D>();
            var pendingEntries = new List<KeyValuePair<string, object>>();
            bool committed = false;

            try
            {
                for (int i = 0; i < sprites.Count; i++)
                {
                    DiscoveredSpriteAsset asset = sprites[i];
                    try
                    {
                        Texture2D tex;
                        using (FileStream fs = File.OpenRead(asset.FilePath))
                        {
                            tex = Texture2D.FromStream(device, fs);
                        }

                        SpriteMetadataDescriptor meta = _session.Assets.LoadSpriteMetadata(asset);
                        string key = asset.Id.ToString();
                        loaded[key] = new LoadedSpriteBitmap(asset, meta, tex);
                        inputs.Add(new AtlasInputRect(key, tex.Width, tex.Height));
                    }
                    catch (Exception ex)
                    {
                        _logger?.Error("AssetSprites: Failed loading PNG '" + asset.FilePath + "' for '" + asset.Id + "'.", ex);
                    }
                }

                if (inputs.Count == 0) return;

                AtlasPackResult pack = ShelfAtlasPacker.Pack(inputs, ShelfAtlasPacker.DefaultMaxAtlasSize, ShelfAtlasPacker.DefaultPadding);
                int injected = 0;

                // 1. Build dynamic runtime atlas pages and blit packed sprites with 1px border & 4-corner extrusion
                for (int p = 0; p < pack.Pages.Count; p++)
                {
                    AtlasPagePlan page = pack.Pages[p];
                    Color[] atlasPixels = new Color[page.Width * page.Height];

                    for (int k = 0; k < page.Placements.Count; k++)
                    {
                        AtlasPlacement pl = page.Placements[k];
                        LoadedSpriteBitmap bmp = loaded[pl.Key];
                        Color[] src = new Color[bmp.Texture.Width * bmp.Texture.Height];
                        bmp.Texture.GetData(src);
                        PremultiplyAlphaInPlace(src);
                        BlitWithBorderExtrusion(src, bmp.Texture.Width, bmp.Texture.Height, atlasPixels, page.Width, page.Height, pl.X, pl.Y);
                    }

                    var atlasTex = new Texture2D(device, page.Width, page.Height, false, SurfaceFormat.Color);
                    atlasTex.SetData(atlasPixels);
                    newOwnedTextures.Add(atlasTex);

                    for (int k = 0; k < page.Placements.Count; k++)
                    {
                        AtlasPlacement pl = page.Placements[k];
                        LoadedSpriteBitmap bmp = loaded[pl.Key];
                        BuildPendingSpriteEntries(
                            pendingEntries,
                            bmp,
                            atlasTex,
                            new Rectangle(pl.X, pl.Y, pl.Width, pl.Height));
                        injected++;
                    }
                }

                // 2. Prepare oversized sprites as standalone Texture2D entries (premultiplied alpha)
                for (int s = 0; s < pack.StandaloneKeys.Count; s++)
                {
                    string key = pack.StandaloneKeys[s];
                    LoadedSpriteBitmap bmp = loaded[key];
                    Color[] standalonePixels = new Color[bmp.Texture.Width * bmp.Texture.Height];
                    bmp.Texture.GetData(standalonePixels);
                    PremultiplyAlphaInPlace(standalonePixels);
                    bmp.Texture.SetData(standalonePixels);

                    bmp.KeepStandalone = true;
                    newOwnedTextures.Add(bmp.Texture);

                    BuildPendingSpriteEntries(
                        pendingEntries,
                        bmp,
                        bmp.Texture,
                        new Rectangle(0, 0, bmp.Texture.Width, bmp.Texture.Height));
                    injected++;
                }

                // 3. Atomically commit all new K.KH entries BEFORE retiring previous atlases
                //    so in-flight render frames, empty inputs, or mid-build exceptions never see disposed textures.
                lock (spritesDict)
                {
                    for (int i = 0; i < pendingEntries.Count; i++)
                    {
                        spritesDict[pendingEntries[i].Key] = pendingEntries[i].Value;
                    }
                }

                SwapOwnedTexturesAndRetirePrevious(newOwnedTextures);
                committed = true;

                _logger?.Info(
                    "AssetSprites: Injected " + injected + " sprite(s) into L.Lg.Bsl (" +
                    pack.Pages.Count + " dynamic atlas page(s), " + pack.StandaloneKeys.Count + " standalone).");
            }
            finally
            {
                if (!committed)
                {
                    DisposeTextureList(newOwnedTextures);
                }

                // Dispose temporary staging textures that were blitted into atlases (or failed before commit)
                foreach (LoadedSpriteBitmap bmp in loaded.Values)
                {
                    if ((!committed || !bmp.KeepStandalone) && bmp.Texture != null && !bmp.Texture.IsDisposed)
                    {
                        try { bmp.Texture.Dispose(); } catch { }
                    }
                }
            }
        }

        private static void BuildPendingSpriteEntries(
            List<KeyValuePair<string, object>> pendingEntries,
            LoadedSpriteBitmap bmp,
            Texture2D targetTex,
            Rectangle srcRect)
        {
            float rawScale = bmp.Meta != null ? bmp.Meta.Scale : 1.0f;
            float scale = rawScale > 0f && !float.IsNaN(rawScale) && !float.IsInfinity(rawScale) ? rawScale : 1.0f;
            int offX = bmp.Meta != null ? bmp.Meta.OffsetX : 0;
            int offY = bmp.Meta != null ? bmp.Meta.OffsetY : 0;
            var trimRect = new Rectangle(offX, offY, srcRect.Width, srcRect.Height);

            string key = bmp.Asset.Id.ToString();
            object entry = _spriteEntryCtor.Invoke(new object[]
            {
                targetTex,
                srcRect,
                trimRect,
                key,
                false, // OwnedTextures manages atlas lifetime; do NOT let K.KH finalizer dispose shared atlas!
                scale
            });

            pendingEntries.Add(new KeyValuePair<string, object>(key, entry));
            if (bmp.Asset.AllowVanillaOverride && bmp.Meta != null && !string.IsNullOrWhiteSpace(bmp.Meta.OverrideVanilla))
            {
                pendingEntries.Add(new KeyValuePair<string, object>(bmp.Meta.OverrideVanilla.Trim(), entry));
            }
        }

        private static void PremultiplyAlphaInPlace(Color[] pixels)
        {
            for (int i = 0; i < pixels.Length; i++)
            {
                Color c = pixels[i];
                if (c.A == 255) continue;
                if (c.A == 0)
                {
                    pixels[i] = Color.Transparent;
                }
                else
                {
                    int a = c.A;
                    pixels[i] = new Color(
                        (c.R * a + 127) / 255,
                        (c.G * a + 127) / 255,
                        (c.B * a + 127) / 255,
                        a);
                }
            }
        }

        private static void BlitWithBorderExtrusion(
            Color[] src, int sw, int sh,
            Color[] dst, int dw, int dh,
            int dx, int dy)
        {
            for (int y = 0; y < sh; y++)
            {
                int srcRow = y * sw;
                int dstRow = (dy + y) * dw + dx;
                Array.Copy(src, srcRow, dst, dstRow, sw);
            }

            // 1px border & 4-corner extrusion into shelf padding to avoid bilinear filtering seams
            if (dy > 0)
            {
                Array.Copy(src, 0, dst, (dy - 1) * dw + dx, sw);
            }
            if (dy + sh < dh)
            {
                Array.Copy(src, (sh - 1) * sw, dst, (dy + sh) * dw + dx, sw);
            }
            if (dx > 0)
            {
                for (int y = 0; y < sh; y++)
                {
                    dst[(dy + y) * dw + (dx - 1)] = src[y * sw];
                }
            }
            if (dx + sw < dw)
            {
                for (int y = 0; y < sh; y++)
                {
                    dst[(dy + y) * dw + (dx + sw)] = src[y * sw + (sw - 1)];
                }
            }
            if (dx > 0 && dy > 0) dst[(dy - 1) * dw + (dx - 1)] = src[0];
            if (dx + sw < dw && dy > 0) dst[(dy - 1) * dw + (dx + sw)] = src[sw - 1];
            if (dx > 0 && dy + sh < dh) dst[(dy + sh) * dw + (dx - 1)] = src[(sh - 1) * sw];
            if (dx + sw < dw && dy + sh < dh) dst[(dy + sh) * dw + (dx + sw)] = src[(sh - 1) * sw + (sw - 1)];
        }

        private static GraphicsDevice TryExtractGraphicsDevice(IDictionary spritesDict)
        {
            if (_spriteEntryType == null) return null;

            // K.KH has a readonly Texture2D field (BgC)
            FieldInfo texField = null;
            FieldInfo[] fields = _spriteEntryType.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            for (int i = 0; i < fields.Length; i++)
            {
                if (fields[i].FieldType == typeof(Texture2D))
                {
                    texField = fields[i];
                    break;
                }
            }
            if (texField == null) return null;

            foreach (object val in spritesDict.Values)
            {
                if (val == null) continue;
                if (texField.GetValue(val) is Texture2D tex && !tex.IsDisposed && tex.GraphicsDevice != null)
                {
                    return tex.GraphicsDevice;
                }
            }
            return null;
        }

        private static void SwapOwnedTexturesAndRetirePrevious(List<Texture2D> newOwned)
        {
            List<Texture2D> staleToDispose = null;
            lock (AtlasSync)
            {
                // Dispose textures retired from a previous reload cycle (no longer referenced by any in-flight draw)
                if (RetiredTextures.Count > 0)
                {
                    staleToDispose = new List<Texture2D>(RetiredTextures);
                    RetiredTextures.Clear();
                }

                // Defer disposal of just-replaced active textures until next reload or process exit
                if (OwnedTextures.Count > 0)
                {
                    RetiredTextures.AddRange(OwnedTextures);
                    OwnedTextures.Clear();
                }

                OwnedTextures.AddRange(newOwned);
            }

            if (staleToDispose != null)
            {
                DisposeTextureList(staleToDispose);
            }
        }

        internal static void DisposeOwnedTextures()
        {
            List<Texture2D> allToDispose;
            lock (AtlasSync)
            {
                allToDispose = new List<Texture2D>(OwnedTextures.Count + RetiredTextures.Count);
                allToDispose.AddRange(OwnedTextures);
                allToDispose.AddRange(RetiredTextures);
                OwnedTextures.Clear();
                RetiredTextures.Clear();
            }

            DisposeTextureList(allToDispose);
        }

        private static void DisposeTextureList(List<Texture2D> list)
        {
            if (list == null) return;
            for (int i = 0; i < list.Count; i++)
            {
                Texture2D tex = list[i];
                if (tex != null && !tex.IsDisposed)
                {
                    try { tex.Dispose(); } catch { }
                }
            }
        }

        private sealed class LoadedSpriteBitmap
        {
            public DiscoveredSpriteAsset Asset { get; }
            public SpriteMetadataDescriptor Meta { get; }
            public Texture2D Texture { get; }
            public bool KeepStandalone { get; set; }

            public LoadedSpriteBitmap(DiscoveredSpriteAsset asset, SpriteMetadataDescriptor meta, Texture2D texture)
            {
                Asset = asset;
                Meta = meta;
                Texture = texture;
            }
        }
    }
}
