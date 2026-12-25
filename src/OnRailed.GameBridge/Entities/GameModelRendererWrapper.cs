using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using Microsoft.Xna.Framework;
using OnRailed.Api;
using OnRailed.Api.Content;
using OnRailed.GameBridge.Symbols;

namespace OnRailed.GameBridge.Entities
{
    /// <summary>
    /// Concrete IModelRenderer backed by Unrailed's active L.Lg.Bsj model dictionary and h.hM::A draw methods.
    /// </summary>
    internal sealed class GameModelRendererWrapper : IModelRenderer
    {
        private static FieldInfo _modelsDictField;
        private static MethodInfo _drawMethod;
        private static MethodInfo _drawTintedMethod;
        private static Type _renderFlagsEnumType;
        private static FieldInfo _renderContextGrField;

        private static readonly object NormalizedCacheLock = new object();
        private static object _cachedAssetManager;
        private static int _cachedModelCount = -1;
        private static Dictionary<string, object> _normalizedModelCache;

        private readonly Matrix _parentWorldMatrix;
        private readonly object _grInstance;
        private readonly object _renderFlagsValue;
        private readonly object _assetManager;

        internal static void Initialize(SymbolBindingManager symbols)
        {
            if (symbols == null) return;
            _modelsDictField = symbols.ResolveField(SymbolKeys.Fields.AssetModelsDict);
            _drawMethod = symbols.ResolveMethod(SymbolKeys.Methods.GameModelDraw);
            _drawTintedMethod = symbols.ResolveMethod(SymbolKeys.Methods.GameModelDrawTinted);
            _renderFlagsEnumType = symbols.ResolveType(SymbolKeys.Types.RenderFlagsEnum);
            Type renderCtx = symbols.ResolveType(SymbolKeys.Types.RenderContext);
            if (renderCtx != null)
            {
                foreach (FieldInfo f in renderCtx.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (!f.FieldType.IsPrimitive && f.FieldType != typeof(string) && !f.FieldType.IsValueType &&
                        f.FieldType.Name == "gr")
                    {
                        _renderContextGrField = f;
                        break;
                    }
                }
            }
        }

        internal static object ExtractGr(object renderContext)
        {
            if (renderContext == null || _renderContextGrField == null) return null;
            try { return _renderContextGrField.GetValue(renderContext); } catch { return null; }
        }

        internal static object ResolveActiveAssetManager()
        {
            return ModdedEntityRuntimeBridge.ActiveAssetManager;
        }

        internal GameModelRendererWrapper(Matrix parentWorldMatrix, object renderContext, int renderFlagsRaw)
        {
            _parentWorldMatrix = parentWorldMatrix;
            _grInstance = ExtractGr(renderContext);
            _renderFlagsValue = _renderFlagsEnumType != null
                ? Enum.ToObject(_renderFlagsEnumType, renderFlagsRaw)
                : (object)renderFlagsRaw;
            _assetManager = ResolveActiveAssetManager();
        }

        internal GameModelRendererWrapper(Matrix parentWorldMatrix, object renderContext, object renderFlagsValue)
        {
            _parentWorldMatrix = parentWorldMatrix;
            _grInstance = ExtractGr(renderContext);
            _renderFlagsValue = renderFlagsValue;
            _assetManager = ResolveActiveAssetManager();
        }

        public void DrawModel(ResourceId modelId, Float3 localOffset, Float3 localRotationRadians, Float3 localScale)
        {
            object model = ResolveModel(modelId);
            if (model == null) return;
            DrawInternal(model, localOffset, localRotationRadians, localScale, null);
        }

        public void DrawModel(string modelKey, Float3 localOffset, Float3 localRotationRadians, Float3 localScale)
        {
            if (string.IsNullOrEmpty(modelKey)) return;
            object model = ResolveModelByKey(modelKey);
            if (model == null) return;
            DrawInternal(model, localOffset, localRotationRadians, localScale, null);
        }

        public void DrawModelTinted(ResourceId modelId, Float3 localOffset, Float3 localRotationRadians, Float3 localScale, ColorRgba tint)
        {
            object model = ResolveModel(modelId);
            if (model == null) return;
            DrawInternal(model, localOffset, localRotationRadians, localScale, new Vector4(tint.R / 255f, tint.G / 255f, tint.B / 255f, tint.A / 255f));
        }

        public void DrawModelTinted(string modelKey, Float3 localOffset, Float3 localRotationRadians, Float3 localScale, ColorRgba tint)
        {
            if (string.IsNullOrEmpty(modelKey)) return;
            object model = ResolveModelByKey(modelKey);
            if (model == null) return;
            DrawInternal(model, localOffset, localRotationRadians, localScale, new Vector4(tint.R / 255f, tint.G / 255f, tint.B / 255f, tint.A / 255f));
        }

        internal static object ResolveModel(ResourceId modelId)
        {
            if (!modelId.IsValid) return null;
            object m = ResolveModelByKey(modelId.ToString());
            if (m != null) return m;
            m = ResolveModelByKey(modelId.Namespace + "/" + modelId.Path);
            if (m != null) return m;
            return ResolveModelByKey(modelId.Path);
        }

        internal static object ResolveModelByKey(string key)
        {
            if (string.IsNullOrEmpty(key) || _modelsDictField == null) return null;
            object assetMgr = ModdedEntityRuntimeBridge.ActiveAssetManager;
            if (assetMgr == null) return null;

            if (!(_modelsDictField.GetValue(assetMgr) is IDictionary dict)) return null;
            if (dict.Contains(key)) return dict[key];

            string normalized = NormalizeModelKey(key);
            if (normalized.Length == 0) return null;

            lock (NormalizedCacheLock)
            {
                if (!ReferenceEquals(_cachedAssetManager, assetMgr) || _cachedModelCount != dict.Count || _normalizedModelCache == null)
                {
                    var index = new Dictionary<string, object>(StringComparer.Ordinal);
                    foreach (DictionaryEntry entry in dict)
                    {
                        if (entry.Key is string existingKey && entry.Value != null)
                        {
                            string existingNorm = NormalizeModelKey(existingKey);
                            if (existingNorm.Length > 0 && !index.ContainsKey(existingNorm))
                            {
                                index[existingNorm] = entry.Value;
                            }
                        }
                    }
                    _cachedAssetManager = assetMgr;
                    _cachedModelCount = dict.Count;
                    _normalizedModelCache = index;
                }

                return _normalizedModelCache.TryGetValue(normalized, out object matched) ? matched : null;
            }
        }

        private static string NormalizeModelKey(string key)
        {
            var sb = new StringBuilder(key.Length);
            for (int i = 0; i < key.Length; i++)
            {
                char ch = key[i];
                if (ch == '_') continue;
                sb.Append(char.ToLowerInvariant(ch));
            }
            return sb.ToString();
        }

        private void DrawInternal(object model, Float3 offset, Float3 rot, Float3 scale, Vector4? tint)
        {
            if (_grInstance == null || _renderFlagsValue == null) return;

            Matrix local = Matrix.CreateScale(scale.X, scale.Y, scale.Z) *
                           Matrix.CreateFromYawPitchRoll(rot.Y, rot.X, rot.Z) *
                           Matrix.CreateTranslation(offset.X, offset.Y, offset.Z);
            Matrix world = local * _parentWorldMatrix;

            try
            {
                if (tint.HasValue && _drawTintedMethod != null)
                {
                    _drawTintedMethod.Invoke(model, new object[] { world, tint.Value, _grInstance, _renderFlagsValue });
                }
                else if (_drawMethod != null)
                {
                    _drawMethod.Invoke(model, new object[] { world, _grInstance, _renderFlagsValue });
                }
            }
            catch
            {
            }
        }
    }
}
