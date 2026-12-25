using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using OnRailed.Api;
using OnRailed.Api.Content;
using OnRailed.Api.Modifiers;
using OnRailed.GameBridge.Symbols;
using OnRailed.Runtime;
using OnRailed.Runtime.Modifiers;
using OnRailed.Runtime.Network;

namespace OnRailed.GameBridge.Entities
{
    /// <summary>
    /// Static runtime dispatch bridge called directly by IL emitted in OnRailed.DynamicEntities.
    /// Manages native LP&lt;T&gt; synced property bindings, behavior lifecycles, item stacking, overlays, lighting, and world helpers.
    /// </summary>
    public static class ModdedEntityRuntimeBridge
    {
        private static readonly ConditionalWeakTable<object, EntityBehaviorState> EntityStates =
            new ConditionalWeakTable<object, EntityBehaviorState>();

        private static RuntimeSession _session;
        private static SymbolBindingManager _symbols;
        private static DynamicEntityTypeGenerator _generator;
        private static IModLogger _logger;

        private static Type _entityBaseType;
        private static Type _spatialBaseType;
        private static Type _dynamicBaseType;
        private static Type _physicsBaseType;
        private static Type _locomotiveBaseType;
        private static Type _syncedSlotType;
        private static Type _syncedFactoryType;
        private static Type _syncedRateEnumType;
        private static MethodInfo _syncedFactoryCreateWithDefault;
        private static PropertyInfo _parentProp;
        private static FieldInfo _parentField;
        private static PropertyInfo _childrenProp;
        private static FieldInfo _childrenField;
        private static PropertyInfo _localPosProp;
        private static FieldInfo _localPosField;
        private static PropertyInfo _worldPosProp;
        private static PropertyInfo _worldMatrixProp;
        private static PropertyInfo _entityIdProp;
        private static FieldInfo _isHostField;
        private static PropertyInfo _isHostProp;
        private static FieldInfo _isDisposedField;
        private static PropertyInfo _isDisposedProp;
        private static FieldInfo _modelField;
        private static MethodInfo _modelHeightMethod;
        private static MethodInfo _modelSetAnimMethod;
        private static object _animIdleValue;
        private static FieldInfo _solidFieldOi;
        private static PropertyInfo _solidPropOi;
        private static FieldInfo _statusIconsField;
        private static MethodInfo _removeStatusIconMethod;
        private static MethodInfo _addChildMethod;
        private static MethodInfo _destroyMethod;
        private static MethodInfo _getVelMethod;
        private static MethodInfo _setVelMethod;
        private static MethodInfo _layoutChildrenMethod;
        private static MethodInfo _setMaxOverheatMethod;
        private static MethodInfo _lightAddMethod;
        private static MethodInfo _gameMgrGetInstance;
        private static MethodInfo _gameMgrGetAssets;
        private static MethodInfo _gameMgrGetSound;
        private static MethodInfo _soundPlayAtMethod;
        private static Type _biomeEnumType;
        private static FieldInfo _dynamicBiomeField;
        private static MethodInfo _hudDrawBarMethod;
        private static MethodInfo _hudDrawTextMethod;
        private static Type _barStyleEnumType;
        private static MethodInfo _renderCtxGetHudMethod;
        private static MethodInfo _getFontMethod;
        private static Type _fontAlignEnumType;
        private static bool _loggedOverlayTextFailure;
        private static long _lastTickCounter;

        private static readonly Dictionary<Type, FieldInfo[]> PrivateSlotFieldCache = new Dictionary<Type, FieldInfo[]>();
        private static readonly object SlotFieldCacheLock = new object();

        public static object ActiveAssetManager { get; set; }
        internal static RuntimeSession ActiveSession => _session;

        private interface INativeSyncedSlotHolder
        {
            string Key { get; }
            object SlotObject { get; }
            void DisposeSlot();
        }

        private sealed class NativeSyncedProperty<T> : ISyncedProperty<T>, INativeSyncedSlotHolder where T : struct
        {
            private readonly object _entity;
            private readonly object _boxedLp;
            private readonly MethodInfo _getMethod;
            private readonly MethodInfo _setMethod;
            private readonly MethodInfo _freeMethod;
            private bool _disposed;

            public string Key { get; }
            public T DefaultValue { get; }
            public object SlotObject { get; }

            public NativeSyncedProperty(string key, T defaultValue, object entity, object boxedLp)
            {
                Key = key;
                DefaultValue = defaultValue;
                _entity = entity;
                _boxedLp = boxedLp;

                Type lpType = boxedLp.GetType();
                MethodInfo toSlot = lpType.GetMethod("A", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                SlotObject = toSlot?.Invoke(_boxedLp, null);
                _getMethod = lpType.GetMethod("a", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(T), _entityBaseType }, null);
                _setMethod = lpType.GetMethod("A", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(T), _entityBaseType }, null);
                _freeMethod = lpType.GetMethod("a", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
            }

            public T Value
            {
                get
                {
                    if (_disposed || _getMethod == null) return DefaultValue;
                    try { return (T)_getMethod.Invoke(_boxedLp, new object[] { DefaultValue, _entity }); }
                    catch { return DefaultValue; }
                }
                set
                {
                    if (_disposed || _setMethod == null) return;
                    try { _setMethod.Invoke(_boxedLp, new object[] { value, _entity }); }
                    catch { }
                }
            }

            public void DisposeSlot()
            {
                if (_disposed) return;
                _disposed = true;
                try { _freeMethod?.Invoke(_boxedLp, null); } catch { }
            }
        }

        private sealed class NativeEntitySyncedBinder : ISyncedPropertyBinder
        {
            private readonly object _entity;
            private readonly int _maxAllowed;
            public List<INativeSyncedSlotHolder> Holders { get; } = new List<INativeSyncedSlotHolder>();

            public NativeEntitySyncedBinder(object entity, int maxAllowed)
            {
                _entity = entity;
                _maxAllowed = maxAllowed;
            }

            public ISyncedProperty<T> Bind<T>(string key, T defaultValue) where T : struct
            {
                if (_syncedFactoryCreateWithDefault == null || _syncedRateEnumType == null || _entityBaseType == null)
                {
                    throw new InvalidOperationException("Native synced property factory symbols are unavailable.");
                }
                if (Holders.Count >= _maxAllowed)
                {
                    throw new InvalidOperationException(
                        "Entity exceeded maximum runtime synced properties (" + _maxAllowed + ") while binding '" + key + "'.");
                }

                // ic.ayI = 1 (frequent/replicated sync rate)
                object rateVal = Enum.ToObject(_syncedRateEnumType, 1);
                MethodInfo closed = _syncedFactoryCreateWithDefault.MakeGenericMethod(typeof(T));
                object boxedLp = closed.Invoke(null, new object[] { rateVal, defaultValue });
                var prop = new NativeSyncedProperty<T>(key, defaultValue, _entity, boxedLp);
                Holders.Add(prop);
                return prop;
            }
        }

        private sealed class EntityBehaviorState
        {
            public bool SyncInitialized;
            public bool SpawnNotified;
            public bool PendingAttached;
            public bool Disposed;
            public object Behavior;
            public List<INativeSyncedSlotHolder> SyncHolders = new List<INativeSyncedSlotHolder>();
            public Dictionary<object, ResourceId> TrackedStoredItems;
        }

        public static void Initialize(
            RuntimeSession session,
            SymbolBindingManager symbols,
            DynamicEntityTypeGenerator generator,
            IModLogger logger)
        {
            _session = session;
            _symbols = symbols;
            _generator = generator;
            _logger = logger;

            _entityBaseType = symbols.ResolveType(SymbolKeys.Types.EntityBase);
            _spatialBaseType = symbols.ResolveType(SymbolKeys.Types.SpatialBase);
            _dynamicBaseType = symbols.ResolveType(SymbolKeys.Types.DynamicObjectBase);
            _physicsBaseType = symbols.ResolveType(SymbolKeys.Types.PhysicsActorBase);
            _locomotiveBaseType = symbols.ResolveType(SymbolKeys.Types.LocomotiveBase);
            _syncedSlotType = symbols.ResolveType(SymbolKeys.Types.SyncedSlot);
            _syncedFactoryType = symbols.ResolveType(SymbolKeys.Types.SyncedPropFactory);
            _syncedRateEnumType = symbols.ResolveType(SymbolKeys.Types.SyncedRateEnum);
            _modelField = symbols.ResolveField(SymbolKeys.Fields.DynamicObjectModel);
            if (_modelField != null && _modelField.FieldType != null)
            {
                _modelHeightMethod = _modelField.FieldType.GetMethod("d", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                foreach (MethodInfo m in _modelField.FieldType.GetMethods(BindingFlags.Instance | BindingFlags.Public))
                {
                    if (m.Name != "A" || m.ReturnType != typeof(void)) continue;
                    ParameterInfo[] ps = m.GetParameters();
                    if (ps.Length == 1 && ps[0].ParameterType.IsEnum && ps[0].ParameterType.Name == "Type")
                    {
                        _modelSetAnimMethod = m;
                        try { _animIdleValue = Enum.ToObject(ps[0].ParameterType, 0); } catch { }
                        break;
                    }
                }
            }
            _dynamicBiomeField = symbols.ResolveField(SymbolKeys.Fields.DynamicObjectBiome);
            _biomeEnumType = symbols.ResolveType(SymbolKeys.Types.BiomeEnum);
            _addChildMethod = symbols.ResolveMethod(SymbolKeys.Methods.EntityBaseAddChild);
            _destroyMethod = symbols.ResolveMethod(SymbolKeys.Methods.EntityBaseDestroy);
            _layoutChildrenMethod = symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseLayoutChildren);
            _setMaxOverheatMethod = symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseSetMaxOverheat);
            _lightAddMethod = symbols.ResolveMethod(SymbolKeys.Methods.LightSystemAddLight);
            _barStyleEnumType = symbols.ResolveType(SymbolKeys.Types.ProgressBarStyleEnum);

            if (_syncedFactoryType != null && _syncedRateEnumType != null)
            {
                foreach (MethodInfo m in _syncedFactoryType.GetMethods(BindingFlags.Static | BindingFlags.Public))
                {
                    if (m.IsGenericMethodDefinition && m.GetGenericArguments().Length == 1 && m.GetParameters().Length == 2)
                    {
                        _syncedFactoryCreateWithDefault = m;
                        break;
                    }
                }
            }

            if (_entityBaseType != null)
            {
                _entityIdProp = _entityBaseType.GetProperty("DCT", BindingFlags.Instance | BindingFlags.Public);
                _isHostProp = _entityBaseType.GetProperty("DCq", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                _isHostField = _entityBaseType.GetField("DCq", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                _isDisposedProp = _entityBaseType.GetProperty("DCs", BindingFlags.Instance | BindingFlags.Public);
                _isDisposedField = _entityBaseType.GetField("DCs", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            }

            if (_spatialBaseType != null)
            {
                _parentProp = _spatialBaseType.GetProperty("DCW", BindingFlags.Instance | BindingFlags.Public);
                if (_parentProp == null)
                {
                    _parentField = _spatialBaseType.GetField("DCW", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                }
                _childrenProp = _spatialBaseType.GetProperty("DCw", BindingFlags.Instance | BindingFlags.Public);
                _childrenField = _spatialBaseType.GetField("DCw", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                _localPosProp = _spatialBaseType.GetProperty("DCU", BindingFlags.Instance | BindingFlags.Public);
                _localPosField = _spatialBaseType.GetField("DCU", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                _worldPosProp = _spatialBaseType.GetProperty("DCV", BindingFlags.Instance | BindingFlags.Public);
                _worldMatrixProp = _spatialBaseType.GetProperty("DCX", BindingFlags.Instance | BindingFlags.Public);
                _statusIconsField = _spatialBaseType.GetField("byx", BindingFlags.Instance | BindingFlags.NonPublic);
                foreach (MethodInfo m in _spatialBaseType.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
                {
                    if (m.Name == "a" && m.ReturnType == typeof(void) && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType.Name == "kV")
                    {
                        _removeStatusIconMethod = m;
                        break;
                    }
                }
            }

            if (_physicsBaseType != null)
            {
                _solidPropOi = _physicsBaseType.GetProperty("Dcq", BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);
                _solidFieldOi = _physicsBaseType.GetField("Dcq", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                _getVelMethod = _physicsBaseType.GetMethod("d", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                _setVelMethod = _physicsBaseType.GetMethod("B", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(Vector3) }, null);
            }

            Type gameMgr = symbols.ResolveType(SymbolKeys.Types.GameManager);
            if (gameMgr != null)
            {
                _gameMgrGetInstance = gameMgr.GetMethod("A", BindingFlags.Static | BindingFlags.Public, null, Type.EmptyTypes, null);
                _gameMgrGetSound = gameMgr.GetMethod("g", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                MethodInfo getAssets = gameMgr.GetMethod("F", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                _gameMgrGetAssets = getAssets;
                if (getAssets != null)
                {
                    _getFontMethod = getAssets.ReturnType.GetMethod("c", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                }
            }
            if (_gameMgrGetSound != null && _biomeEnumType != null)
            {
                _soundPlayAtMethod = _gameMgrGetSound.ReturnType.GetMethod(
                    "A",
                    BindingFlags.Instance | BindingFlags.Public,
                    null,
                    new[] { typeof(string), typeof(Vector3?), _biomeEnumType, typeof(string) },
                    null);
            }

            Type hudDrawer = symbols.ResolveType(SymbolKeys.Types.HudDrawer);
            if (hudDrawer != null)
            {
                if (_barStyleEnumType != null)
                {
                    _hudDrawBarMethod = hudDrawer.GetMethod(
                        "A",
                        BindingFlags.Instance | BindingFlags.Public,
                        null,
                        new[] { typeof(float), typeof(Vector3), _barStyleEnumType, typeof(int) },
                        null);
                }
                foreach (MethodInfo m in hudDrawer.GetMethods(BindingFlags.Instance | BindingFlags.Public))
                {
                    if (m.Name != "A") continue;
                    ParameterInfo[] ps = m.GetParameters();
                    if (ps.Length == 6 && ps[0].ParameterType == typeof(string) && ps[1].ParameterType == typeof(Vector3) &&
                        ps[3].ParameterType == typeof(float) && ps[4].ParameterType == typeof(Color) && ps[5].ParameterType.IsEnum)
                    {
                        _hudDrawTextMethod = m;
                        _fontAlignEnumType = ps[5].ParameterType;
                        break;
                    }
                }
            }

            Type renderCtx = symbols.ResolveType(SymbolKeys.Types.RenderContext);
            if (renderCtx != null)
            {
                FieldInfo bpm = renderCtx.GetField("Bpm", BindingFlags.Instance | BindingFlags.Public);
                if (bpm != null)
                {
                    _renderCtxGetHudMethod = bpm.FieldType.GetMethod("b", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                }
            }

            GameModelRendererWrapper.Initialize(symbols);
            GameItemStackWrapper.Initialize(symbols);
            GamePlayerWrapper.Initialize(symbols);
            GameTrainWrapper.Initialize(session, symbols);
            GameWagonWrapper.Initialize(session, symbols);
            GameLocomotiveWrapper.InitializeLoco(symbols);
            GameWorldContextWrapper.Initialize(session, symbols);
        }

        // ---- Emitted IL Entrypoints ----

        public static void OnWagonConstructed(object instance)
        {
            if (!(instance is IModdedEntityProxy proxy) || _session == null) return;
            if (!_session.Registries.Wagons.TryGet(proxy.DefinitionId, out WagonDefinition def)) return;

            try
            {
                object model = GameModelRendererWrapper.ResolveModel(def.BaseModel);
                if (model != null && _modelField != null)
                {
                    _modelField.SetValue(instance, model);
                }
                if (_setMaxOverheatMethod != null)
                {
                    _setMaxOverheatMethod.Invoke(instance, new object[] { def.OverheatThreshold });
                }
                if (def.LightRadius > 0f)
                {
                    GameWagonWrapper.GetOrCreateExtensionState(instance).LightRadius = def.LightRadius;
                }
            }
            catch (Exception ex)
            {
                _logger?.Warn("ModdedEntity: OnWagonConstructed failed for '" + proxy.DefinitionId + "': " + ex.Message);
            }
        }

        public static void OnEntityConstructed(object instance)
        {
            if (!(instance is IModdedEntityProxy proxy) || _session == null) return;
            try
            {
                ResourceId baseModel = default(ResourceId);
                switch (proxy.Category)
                {
                    case ReplicableEntityCategory.Locomotive:
                        if (_session.Registries.Locomotives.TryGet(proxy.DefinitionId, out LocomotiveDefinition ld))
                        {
                            baseModel = ld.BaseModel;
                            if (_setMaxOverheatMethod != null && ld.OverheatThreshold > 0f)
                            {
                                _setMaxOverheatMethod.Invoke(instance, new object[] { ld.OverheatThreshold });
                            }
                        }
                        break;
                    case ReplicableEntityCategory.Item:
                        if (_session.Registries.Items.TryGet(proxy.DefinitionId, out ItemDefinition idDef))
                        {
                            baseModel = idDef.BaseModel;
                        }
                        break;
                    case ReplicableEntityCategory.Entity:
                        if (_session.Registries.Entities.TryGet(proxy.DefinitionId, out EntityDefinition ed))
                        {
                            baseModel = ed.BaseModel;
                        }
                        break;
                    case ReplicableEntityCategory.Tile:
                        if (_session.Registries.Tiles.TryGet(proxy.DefinitionId, out TileDefinition td))
                        {
                            baseModel = td.BaseModel;
                            if (_solidPropOi != null && _solidPropOi.CanWrite && _solidPropOi.DeclaringType.IsInstanceOfType(instance))
                                _solidPropOi.SetValue(instance, td.IsSolid, null);
                            else if (_solidFieldOi != null && _solidFieldOi.DeclaringType.IsInstanceOfType(instance))
                                _solidFieldOi.SetValue(instance, td.IsSolid);
                        }
                        break;
                }

                if (baseModel.IsValid && _modelField != null)
                {
                    object model = GameModelRendererWrapper.ResolveModel(baseModel);
                    if (model != null) _modelField.SetValue(instance, model);
                }
            }
            catch (Exception ex)
            {
                _logger?.Warn("ModdedEntity: OnEntityConstructed failed for '" + proxy.DefinitionId + "': " + ex.Message);
            }
        }

        public static void OnEntityInitSynced(object instance)
        {
            if (!(instance is IModdedEntityProxy proxy) || _session == null) return;
            EntityBehaviorState state = EntityStates.GetValue(instance, _ => new EntityBehaviorState());
            if (state.SyncInitialized) return;
            state.SyncInitialized = true;

            try
            {
                int maxRuntimeSlots = Math.Min(WagonDefinition.MaxSyncedProperties, Math.Max(0, 32 - CountDeclaredBaseSlots(instance.GetType().BaseType, _syncedSlotType)));
                var binder = new NativeEntitySyncedBinder(instance, maxRuntimeSlots);
                IReadOnlyList<SyncedPropertySpec> declaredSpecs = null;
                object behavior = null;

                using (SyncedPropertyBindingScope.Enter(binder))
                {
                    switch (proxy.Category)
                    {
                        case ReplicableEntityCategory.Wagon:
                            if (_session.Registries.Wagons.TryGet(proxy.DefinitionId, out WagonDefinition wd))
                            {
                                declaredSpecs = wd.SyncedProperties;
                                if (wd.BehaviorFactory != null) behavior = wd.BehaviorFactory();
                            }
                            break;
                        case ReplicableEntityCategory.Locomotive:
                            if (_session.Registries.Locomotives.TryGet(proxy.DefinitionId, out LocomotiveDefinition ld))
                            {
                                declaredSpecs = ld.SyncedProperties;
                                if (ld.BehaviorFactory != null) behavior = ld.BehaviorFactory();
                            }
                            break;
                        case ReplicableEntityCategory.Item:
                            if (_session.Registries.Items.TryGet(proxy.DefinitionId, out ItemDefinition idDef))
                            {
                                declaredSpecs = idDef.SyncedProperties;
                                if (idDef.BehaviorFactory != null) behavior = idDef.BehaviorFactory();
                            }
                            break;
                        case ReplicableEntityCategory.Entity:
                            if (_session.Registries.Entities.TryGet(proxy.DefinitionId, out EntityDefinition ed))
                            {
                                declaredSpecs = ed.SyncedProperties;
                                if (ed.BehaviorFactory != null) behavior = ed.BehaviorFactory();
                            }
                            break;
                        case ReplicableEntityCategory.Tile:
                            if (_session.Registries.Tiles.TryGet(proxy.DefinitionId, out TileDefinition td))
                            {
                                declaredSpecs = td.SyncedProperties;
                                if (td.BehaviorFactory != null) behavior = td.BehaviorFactory();
                            }
                            break;
                    }
                }

                state.Behavior = behavior;
                state.SyncHolders = binder.Holders;

                if (_syncedSlotType != null && binder.Holders.Count > 0)
                {
                    // Order slots deterministically matching declaredSpecs keys first, then any extras
                    var ordered = new List<object>(binder.Holders.Count);
                    var used = new HashSet<int>();
                    if (declaredSpecs != null)
                    {
                        for (int s = 0; s < declaredSpecs.Count; s++)
                        {
                            for (int h = 0; h < binder.Holders.Count; h++)
                            {
                                if (!used.Contains(h) && string.Equals(binder.Holders[h].Key, declaredSpecs[s].Key, StringComparison.Ordinal))
                                {
                                    used.Add(h);
                                    if (binder.Holders[h].SlotObject != null) ordered.Add(binder.Holders[h].SlotObject);
                                    break;
                                }
                            }
                        }
                    }
                    for (int h = 0; h < binder.Holders.Count; h++)
                    {
                        if (!used.Contains(h) && binder.Holders[h].SlotObject != null)
                        {
                            ordered.Add(binder.Holders[h].SlotObject);
                        }
                    }

                    Array slotArray = Array.CreateInstance(_syncedSlotType, ordered.Count);
                    for (int i = 0; i < ordered.Count; i++) slotArray.SetValue(ordered[i], i);
                    proxy.SetModdedSyncSlots(slotArray);
                }

                // Vanilla m.mF::A(int, PL) invokes P_1.Bc() (OnAttached) before A((jF)P_1) (F() / InitSynced).
                // Flush any deferred attach notification now that Behavior is initialized.
                if (state.PendingAttached && state.Behavior is WagonBehavior attachedWb)
                {
                    state.PendingAttached = false;
                    try
                    {
                        GameWagonWrapper gw = GameWagonWrapper.Wrap(instance);
                        attachedWb.OnAttached(gw, gw.Train);
                    }
                    catch (Exception ex)
                    {
                        _logger?.Error("ModdedEntity: Deferred WagonBehavior.OnAttached failed for '" + proxy.DefinitionId + "'.", ex);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.Error("ModdedEntity: OnEntityInitSynced failed for '" + proxy.DefinitionId + "'.", ex);
            }
        }

        public static Array GetPrivateBaseSyncSlots(object instance)
        {
            if (instance == null || _syncedSlotType == null) return null;
            Type baseType = instance.GetType().BaseType;
            if (baseType == null) return null;

            FieldInfo[] fields;
            lock (SlotFieldCacheLock)
            {
                if (!PrivateSlotFieldCache.TryGetValue(baseType, out fields))
                {
                    var found = new List<FieldInfo>();
                    for (Type cur = baseType; cur != null && cur != typeof(object); cur = cur.BaseType)
                    {
                        FieldInfo[] all = cur.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                        for (int i = 0; i < all.Length; i++)
                        {
                            FieldInfo f = all[i];
                            if (f.IsFamily || f.IsFamilyOrAssembly) continue; // already emitted directly as ldfld
                            if (IsSyncedSlotOrLpField(f.FieldType, _syncedSlotType)) found.Add(f);
                        }
                    }
                    fields = found.ToArray();
                    PrivateSlotFieldCache[baseType] = fields;
                }
            }

            if (fields.Length == 0) return null;
            Array arr = Array.CreateInstance(_syncedSlotType, fields.Length);
            int write = 0;
            for (int i = 0; i < fields.Length; i++)
            {
                object val = fields[i].GetValue(instance);
                if (val == null) continue;
                if (_syncedSlotType.IsInstanceOfType(val))
                {
                    arr.SetValue(val, write++);
                }
                else
                {
                    MethodInfo toLq = val.GetType().GetMethod("A", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                    object lq = toLq?.Invoke(val, null);
                    if (lq != null) arr.SetValue(lq, write++);
                }
            }
            if (write == fields.Length) return arr;
            Array trimmed = Array.CreateInstance(_syncedSlotType, write);
            Array.Copy(arr, trimmed, write);
            return trimmed;
        }

        internal static bool IsSyncedSlotOrLpField(Type fieldType, Type syncedSlotType)
        {
            if (fieldType == null) return false;
            if (syncedSlotType != null && fieldType == syncedSlotType) return true;
            return fieldType.IsValueType && fieldType.IsGenericType && fieldType.Name.StartsWith("LP`1", StringComparison.Ordinal);
        }

        private static int CountDeclaredBaseSlots(Type baseType, Type syncedSlotType)
        {
            int count = 0;
            for (Type cur = baseType; cur != null && cur != typeof(object); cur = cur.BaseType)
            {
                FieldInfo[] all = cur.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                for (int i = 0; i < all.Length; i++)
                {
                    if (IsSyncedSlotOrLpField(all[i].FieldType, syncedSlotType)) count++;
                }
            }
            return count;
        }

        public static void OnEntityDisposed(object instance)
        {
            if (!(instance is IModdedEntityProxy proxy)) return;
            if (!EntityStates.TryGetValue(instance, out EntityBehaviorState state) || state.Disposed) return;
            state.Disposed = true;

            try
            {
                if (state.Behavior is WagonBehavior wb) wb.OnRemoved(GameWagonWrapper.Wrap(instance));
                else if (state.Behavior is EntityBehavior eb) eb.OnDefeated(new GameWorldEntityWrapper(instance, WorldEntityKind.CustomEntity, proxy.DefinitionId), GameWorldContextWrapper.Current());
            }
            catch (Exception ex)
            {
                _logger?.Error("ModdedEntity: OnRemoved/OnDefeated failed for '" + proxy.DefinitionId + "'.", ex);
            }

            for (int i = 0; i < state.SyncHolders.Count; i++)
            {
                state.SyncHolders[i].DisposeSlot();
            }
            state.SyncHolders.Clear();
            state.TrackedStoredItems?.Clear();
            CleanupWagonExtensionsOnDispose(instance);
        }

        internal static void CleanupWagonExtensionsOnDispose(object instance)
        {
            if (instance == null || !GameWagonWrapper.TryGetExtensionState(instance, out WagonInstanceExtensionState ext))
            {
                return;
            }

            List<AttachedWagonModuleInstance> detached = null;
            lock (ext.Sync)
            {
                if (ext.Modules.Count > 0)
                {
                    detached = new List<AttachedWagonModuleInstance>(ext.Modules);
                    ext.Modules.Clear();
                }
                ext.RuntimeModifiers.Clear();
                ext.Emitters.Clear();
                ext.HasProgressIndicator = false;
                ext.HasFloatingText = false;
                ext.DirtyForNetwork = false;
            }

            if (detached != null)
            {
                GameWagonWrapper gw = GameWagonWrapper.Wrap(instance);
                for (int i = 0; i < detached.Count; i++)
                {
                    try { detached[i].Behavior.OnDetached(gw); } catch { }
                }
            }
        }

        public static void OnWagonAttached(object instance)
        {
            if (!(instance is IModdedEntityProxy proxy)) return;
            EntityBehaviorState state = EntityStates.GetValue(instance, _ => new EntityBehaviorState());
            if (!state.SyncInitialized)
            {
                state.PendingAttached = true;
                return;
            }
            if (!(state.Behavior is WagonBehavior wb)) return;
            try
            {
                GameWagonWrapper gw = GameWagonWrapper.Wrap(instance);
                wb.OnAttached(gw, gw.Train);
            }
            catch (Exception ex)
            {
                _logger?.Error("ModdedEntity: WagonBehavior.OnAttached failed for '" + proxy.DefinitionId + "'.", ex);
            }
        }

        public static void OnWagonLevelChanged(object instance)
        {
            if (!(instance is IModdedEntityProxy proxy) || !EntityStates.TryGetValue(instance, out EntityBehaviorState state)) return;
            if (!(state.Behavior is WagonBehavior wb)) return;
            try
            {
                GameWagonWrapper gw = GameWagonWrapper.Wrap(instance);
                wb.OnLevelChanged(gw, gw.Level);
            }
            catch (Exception ex)
            {
                _logger?.Error("ModdedEntity: WagonBehavior.OnLevelChanged failed for '" + proxy.DefinitionId + "'.", ex);
            }
        }

        public static void OnWagonTick(object instance, object simContext)
        {
            GameWorldContextWrapper world = GameWorldContextWrapper.FromSimContext(simContext);
            if (!(instance is IModdedEntityProxy proxy) || !EntityStates.TryGetValue(instance, out EntityBehaviorState state)) return;
            if (!(state.Behavior is WagonBehavior wb)) return;
            try
            {
                GameWagonWrapper gw = GameWagonWrapper.Wrap(instance);
                wb.OnTick(gw, world, NextGameTick(simContext));
            }
            catch (Exception ex)
            {
                _logger?.Error("ModdedEntity: WagonBehavior.OnTick failed for '" + proxy.DefinitionId + "'.", ex);
            }
        }

        public static bool OnWagonInteract(object instance, bool isProbe, bool secondary, object nativePlayer)
        {
            if (!(instance is IModdedEntityProxy proxy) || !EntityStates.TryGetValue(instance, out EntityBehaviorState state)) return false;
            if (!(state.Behavior is WagonBehavior wb)) return false;
            try
            {
                GameWagonWrapper gw = GameWagonWrapper.Wrap(instance);
                GamePlayerWrapper gp = GamePlayerWrapper.Wrap(nativePlayer);
                IItemStack hand = gp != null ? gp.HeldItem : GameItemStackWrapper.Empty;
                bool can = wb.CanPlayerInteract(gw, gp, hand);
                if (isProbe || !can) return can;
                wb.OnPlayerInteract(gw, gp, hand);
                return true;
            }
            catch (Exception ex)
            {
                _logger?.Error("ModdedEntity: WagonBehavior interact failed for '" + proxy.DefinitionId + "'.", ex);
                return false;
            }
        }

        public static bool OnWagonCanAcceptItem(object instance, object nativeItem)
        {
            ResourceId itemId = GameItemStackWrapper.ClassifyItemId(nativeItem);
            if (!itemId.IsValid) return false;
            return CheckCustomWagonAcceptsItem(instance, itemId);
        }

        public static bool OnWagonCanAcceptCommodity(object instance, int commodityType)
        {
            ResourceId itemId = commodityType == 0 ? VanillaContentIds.Wood : (commodityType == 1 ? VanillaContentIds.Iron : default(ResourceId));
            if (!itemId.IsValid) return false;
            return CheckCustomWagonAcceptsItem(instance, itemId);
        }

        internal static bool CheckCustomWagonAcceptsItem(object instance, ResourceId itemId)
        {
            if (!(instance is IModdedEntityProxy proxy) || _session == null) return false;
            if (!_session.Registries.Wagons.TryGet(proxy.DefinitionId, out WagonDefinition def)) return false;
            GameWagonWrapper gw = GameWagonWrapper.Wrap(instance);
            if (gw.IsBurning || gw.IsDestroyed) return false;
            int cap = (int)Math.Round(gw.EvaluateStat(WagonStat.StorageCapacity, def.StorageCapacity));
            if (gw.GetStoredItemCount() >= cap) return false;

            if (EntityStates.TryGetValue(instance, out EntityBehaviorState state) && state.Behavior is WagonBehavior wb)
            {
                try { return wb.CanAcceptItem(gw, itemId); }
                catch (Exception ex)
                {
                    _logger?.Error("ModdedEntity: CanAcceptItem failed for '" + proxy.DefinitionId + "'.", ex);
                    return false;
                }
            }
            return cap > 0;
        }

        public static bool OnWagonTryInsertItem(object instance, object nativeItem, bool isProbe)
        {
            if (nativeItem == null || !OnWagonCanAcceptItem(instance, nativeItem)) return false;
            if (isProbe) return true;
            if (!SetParent(instance, nativeItem)) return false;
            OnWagonLayoutChildren(instance);

            ResourceId storedId = GameItemStackWrapper.ClassifyItemId(nativeItem);
            if (instance is IModdedEntityProxy proxy && EntityStates.TryGetValue(instance, out EntityBehaviorState state))
            {
                if (storedId.IsValid)
                {
                    if (state.TrackedStoredItems == null) state.TrackedStoredItems = new Dictionary<object, ResourceId>();
                    state.TrackedStoredItems[nativeItem] = storedId;
                }
                if (state.Behavior is WagonBehavior wb)
                {
                    try { wb.OnItemStored(GameWagonWrapper.Wrap(instance), storedId); }
                    catch (Exception ex) { _logger?.Error("ModdedEntity: OnItemStored failed for '" + proxy.DefinitionId + "'.", ex); }
                }
            }
            return true;
        }

        public static object OnWagonExtractItemAt(object instance, Vector3 worldPos)
        {
            // Native n.nn::c(Vector3) (e.g. p.pQ::c) is a read-only peek queried every frame
            // for hover/targeting and pickup selection; callers (P.PK) reparent the returned item
            // themselves (item.DCW = player), which triggers H() -> OnWagonLayoutChildren automatically.
            if (instance == null) return null;
            GameWagonWrapper gw = GameWagonWrapper.Wrap(instance);
            if (gw.IsBurning || gw.IsDestroyed) return null;

            IList children = GetChildrenList(instance);
            if (children == null || children.Count == 0) return null;

            // Match vanilla BoxWagon (p.pQ::c): select the stored item closest to worldPos on XY.
            // Iterating from top to bottom with strict `<` keeps the top item of the closest stack.
            object best = null;
            float bestDistSq = float.PositiveInfinity;
            for (int i = children.Count - 1; i >= 0; i--)
            {
                object c = children[i];
                if (c == null) continue;
                ResourceId itemId = GameItemStackWrapper.ClassifyItemId(c);
                if (!itemId.IsValid) continue;

                Float3 pos = GetEntityWorldPosition(c);
                float dx = pos.X - worldPos.X;
                float dy = pos.Y - worldPos.Y;
                float distSq = dx * dx + dy * dy;
                if (distSq < bestDistSq)
                {
                    bestDistSq = distSq;
                    best = c;
                }
            }
            return best;
        }

        public static void OnWagonExploded(object instance)
        {
            if (instance == null) return;
            // Match vanilla BoxWagon (p.pQ::Ba): destroy all stored child entities when the wagon explodes/breaks.
            if (EntityStates.TryGetValue(instance, out EntityBehaviorState state))
            {
                state.TrackedStoredItems?.Clear();
            }
            ClearEntityStatusIcon(instance);
            IList children = GetChildrenList(instance);
            if (children == null || children.Count == 0) return;

            var snapshot = new object[children.Count];
            for (int i = 0; i < children.Count; i++)
            {
                snapshot[i] = children[i];
            }
            for (int i = 0; i < snapshot.Length; i++)
            {
                if (snapshot[i] != null)
                {
                    DestroyEntity(snapshot[i], false);
                }
            }
        }

        internal static void NotifyCustomWagonItemExtracted(object instance, ResourceId itemId)
        {
            NotifyCustomWagonItemExtracted(instance, null, itemId);
        }

        internal static void NotifyCustomWagonItemExtracted(object instance, object nativeItem, ResourceId itemId)
        {
            if (!(instance is IModdedEntityProxy proxy) || !EntityStates.TryGetValue(instance, out EntityBehaviorState state)) return;
            if (nativeItem != null && state.TrackedStoredItems != null)
            {
                // If already removed and notified during OnWagonLayoutChildren (triggered by SetParent), avoid double-firing.
                if (!state.TrackedStoredItems.Remove(nativeItem))
                {
                    return;
                }
            }
            if (state.Behavior is WagonBehavior wb)
            {
                try { wb.OnItemExtracted(GameWagonWrapper.Wrap(instance), itemId); }
                catch (Exception ex) { _logger?.Error("ModdedEntity: OnItemExtracted failed for '" + proxy.DefinitionId + "'.", ex); }
            }
        }

        public static void OnWagonLayoutChildren(object instance)
        {
            if (!(instance is IModdedEntityProxy proxy) || _session == null) return;
            if (!_session.Registries.Wagons.TryGet(proxy.DefinitionId, out WagonDefinition def)) return;
            IList children = GetChildrenList(instance);
            if (children == null) return;

            // Match vanilla BoxWagon (p.pQ::H): Wood at (baseX-0.27, baseY, baseZ), Iron at (baseX+0.27, baseY, baseZ),
            // respecting def.ItemStackOffset (e.g. (0,0,0.55) matches BoxWagon exactly),
            // stepping Z by each item's model height (DcJ.d()) and switching animation to Idle.
            float baseX = def.ItemStackOffset.X;
            float baseY = def.ItemStackOffset.Y;
            float woodZ = def.ItemStackOffset.Z;
            float ironZ = def.ItemStackOffset.Z;
            float otherZ = def.ItemStackOffset.Z;

            HashSet<object> presentItems = null;
            List<KeyValuePair<object, ResourceId>> newlyTracked = null;
            EntityBehaviorState state = null;
            bool trackDiff = EntityStates.TryGetValue(instance, out state) && !state.Disposed;
            if (trackDiff)
            {
                presentItems = new HashSet<object>();
            }

            for (int i = 0; i < children.Count; i++)
            {
                object c = children[i];
                if (c == null) continue;
                ResourceId itemId = GameItemStackWrapper.ClassifyItemId(c);
                if (!itemId.IsValid) continue;

                if (presentItems != null)
                {
                    presentItems.Add(c);
                    if (state.TrackedStoredItems == null || !state.TrackedStoredItems.ContainsKey(c))
                    {
                        if (newlyTracked == null) newlyTracked = new List<KeyValuePair<object, ResourceId>>();
                        newlyTracked.Add(new KeyValuePair<object, ResourceId>(c, itemId));
                    }
                }

                float stepH = GetItemModelHeight(c, 0.18f);
                if (itemId == VanillaContentIds.Wood)
                {
                    SetEntityLocalPosition(c, new Float3(baseX - 0.27f, baseY, woodZ));
                    SetItemModelIdle(c);
                    woodZ += stepH;
                }
                else if (itemId == VanillaContentIds.Iron)
                {
                    SetEntityLocalPosition(c, new Float3(baseX + 0.27f, baseY, ironZ));
                    SetItemModelIdle(c);
                    ironZ += stepH;
                }
                else
                {
                    SetEntityLocalPosition(c, new Float3(baseX, baseY, otherZ));
                    SetItemModelIdle(c);
                    otherZ += stepH;
                }
            }

            // Detect items removed natively (e.g., player pickup item.DCW = player -> H())
            // and fire WagonBehavior.OnItemExtracted once per removed item.
            if (trackDiff)
            {
                List<ResourceId> extractedIds = null;
                if (state.TrackedStoredItems != null && state.TrackedStoredItems.Count > 0)
                {
                    List<object> removedKeys = null;
                    foreach (KeyValuePair<object, ResourceId> kv in state.TrackedStoredItems)
                    {
                        if (!presentItems.Contains(kv.Key))
                        {
                            if (removedKeys == null) removedKeys = new List<object>();
                            if (extractedIds == null) extractedIds = new List<ResourceId>();
                            removedKeys.Add(kv.Key);
                            extractedIds.Add(kv.Value);
                        }
                    }
                    if (removedKeys != null)
                    {
                        for (int r = 0; r < removedKeys.Count; r++)
                        {
                            state.TrackedStoredItems.Remove(removedKeys[r]);
                        }
                    }
                }
                if (newlyTracked != null)
                {
                    if (state.TrackedStoredItems == null) state.TrackedStoredItems = new Dictionary<object, ResourceId>();
                    for (int n = 0; n < newlyTracked.Count; n++)
                    {
                        state.TrackedStoredItems[newlyTracked[n].Key] = newlyTracked[n].Value;
                    }
                }
                if (extractedIds != null && state.Behavior is WagonBehavior wb)
                {
                    GameWagonWrapper gw = GameWagonWrapper.Wrap(instance);
                    for (int e = 0; e < extractedIds.Count; e++)
                    {
                        try { wb.OnItemExtracted(gw, extractedIds[e]); }
                        catch (Exception ex) { _logger?.Error("ModdedEntity: OnItemExtracted failed for '" + proxy.DefinitionId + "'.", ex); }
                    }
                }
            }
        }

        private static float GetItemModelHeight(object nativeItem, float fallback)
        {
            if (nativeItem == null || _modelField == null || _modelHeightMethod == null) return fallback;
            try
            {
                object model = _modelField.GetValue(nativeItem);
                if (model == null) return fallback;
                float h = Convert.ToSingle(_modelHeightMethod.Invoke(model, null));
                return h > 0.01f ? h : fallback;
            }
            catch
            {
                return fallback;
            }
        }

        private static void SetItemModelIdle(object nativeItem)
        {
            if (nativeItem == null || _modelField == null || _modelSetAnimMethod == null || _animIdleValue == null) return;
            try
            {
                object model = _modelField.GetValue(nativeItem);
                if (model != null) _modelSetAnimMethod.Invoke(model, new[] { _animIdleValue });
            }
            catch { }
        }

        public static void OnWagonRenderModel(object instance, Matrix baseMatrix, Matrix worldMatrix, object renderCtx, int renderFlagsRaw)
        {
            if (!(instance is IModdedEntityProxy proxy) || !EntityStates.TryGetValue(instance, out EntityBehaviorState state)) return;
            if (!(state.Behavior is WagonBehavior wb)) return;
            try
            {
                var renderer = new GameModelRendererWrapper(worldMatrix, renderCtx, renderFlagsRaw);
                wb.OnRenderParts(GameWagonWrapper.Wrap(instance), renderer);
            }
            catch (Exception ex)
            {
                _logger?.Error("ModdedEntity: WagonBehavior.OnRenderParts failed for '" + proxy.DefinitionId + "'.", ex);
            }
        }

        public static void OnWagonEmitLight(object instance, object lightSystem, float factor)
        {
            if (lightSystem == null || _lightAddMethod == null) return;
            if (!GameWagonWrapper.TryGetExtensionState(instance, out WagonInstanceExtensionState ext)) return;
            float radius;
            float intensity;
            lock (ext.Sync)
            {
                radius = ext.LightRadius;
                intensity = ext.LightIntensity;
            }
            if (radius <= 0f || intensity <= 0f) return;
            Float3 wp = GetEntityWorldPosition(instance);
            try
            {
                _lightAddMethod.Invoke(lightSystem, new object[] { new Vector3(wp.X, wp.Y, wp.Z + 0.8f), radius * 0.35f, radius, intensity * factor });
            }
            catch { }
        }

        public static void OnWagonDrawHud(object instance, object renderCtx)
        {
            if (renderCtx == null) return;
            if (!GameWagonWrapper.TryGetExtensionState(instance, out WagonInstanceExtensionState ext)) return;
            DrawWagonOverlays(instance, ext, renderCtx);
        }

        public static void OnLocomotiveTick(object instance, object simContext)
        {
            GameWorldContextWrapper world = GameWorldContextWrapper.FromSimContext(simContext);
            if (!(instance is IModdedEntityProxy proxy) || !EntityStates.TryGetValue(instance, out EntityBehaviorState state)) return;
            if (!(state.Behavior is LocomotiveBehavior lb)) return;
            try { lb.OnTick(GameWagonWrapper.WrapLocomotive(instance), world, NextGameTick(simContext)); }
            catch (Exception ex) { _logger?.Error("ModdedEntity: LocomotiveBehavior.OnTick failed for '" + proxy.DefinitionId + "'.", ex); }
        }

        public static void OnLocomotiveRenderModel(object instance, Matrix baseMatrix, Matrix worldMatrix, object renderCtx, int renderFlagsRaw)
        {
            if (!(instance is IModdedEntityProxy proxy) || !EntityStates.TryGetValue(instance, out EntityBehaviorState state)) return;
            if (!(state.Behavior is LocomotiveBehavior lb)) return;
            try
            {
                lb.OnRenderParts(GameWagonWrapper.WrapLocomotive(instance), new GameModelRendererWrapper(worldMatrix, renderCtx, renderFlagsRaw));
            }
            catch (Exception ex) { _logger?.Error("ModdedEntity: LocomotiveBehavior.OnRenderParts failed for '" + proxy.DefinitionId + "'.", ex); }
        }

        public static void DispatchLocomotiveMovingChanged(object nativeLoco, bool isMoving)
        {
            if (nativeLoco == null || !EntityStates.TryGetValue(nativeLoco, out EntityBehaviorState state)) return;
            if (!(state.Behavior is LocomotiveBehavior lb)) return;
            try
            {
                ILocomotiveInstance loco = GameWagonWrapper.WrapLocomotive(nativeLoco);
                if (isMoving) lb.OnStartMoving(loco);
                else lb.OnStopMoving(loco);
            }
            catch { }
        }

        public static void OnItemTick(object instance, object simContext)
        {
            GameWorldContextWrapper world = GameWorldContextWrapper.FromSimContext(simContext);
            if (!(instance is IModdedEntityProxy proxy) || !EntityStates.TryGetValue(instance, out EntityBehaviorState state)) return;
            if (!(state.Behavior is ItemBehavior ib)) return;
            try { ib.OnTick(new GameWorldEntityWrapper(instance, WorldEntityKind.DroppedItem, proxy.DefinitionId), world, NextGameTick(simContext)); }
            catch { }
        }

        public static void OnEntityTick(object instance, object simContext)
        {
            GameWorldContextWrapper world = GameWorldContextWrapper.FromSimContext(simContext);
            if (!(instance is IModdedEntityProxy proxy) || !EntityStates.TryGetValue(instance, out EntityBehaviorState state)) return;
            if (!(state.Behavior is EntityBehavior eb)) return;
            var wrap = new GameWorldEntityWrapper(instance, WorldEntityKind.CustomEntity, proxy.DefinitionId);
            if (!state.SpawnNotified)
            {
                state.SpawnNotified = true;
                try { eb.OnSpawned(wrap, world); } catch { }
            }
            try { eb.OnTick(wrap, world, NextGameTick(simContext)); } catch { }
        }

        public static void OnTileTick(object instance, object simContext)
        {
            GameWorldContextWrapper world = GameWorldContextWrapper.FromSimContext(simContext);
            if (!(instance is IModdedEntityProxy proxy) || !EntityStates.TryGetValue(instance, out EntityBehaviorState state)) return;
            if (!(state.Behavior is TileBehavior tb)) return;
            try { tb.OnTick(new GameWorldEntityWrapper(instance, WorldEntityKind.CustomEntity, proxy.DefinitionId), world, NextGameTick(simContext)); }
            catch { }
        }

        // ---- Shared Helpers ----

        internal static void DrawWagonOverlays(object nativeWagon, WagonInstanceExtensionState ext, object renderCtx)
        {
            if (ext == null || renderCtx == null || _renderCtxGetHudMethod == null) return;
            bool hasBar;
            float barVal;
            Float3 barOffset;
            bool hasText;
            string text;
            Float3 textOffset;
            ColorRgba textColor;
            lock (ext.Sync)
            {
                hasBar = ext.HasProgressIndicator;
                barVal = ext.ProgressValue;
                barOffset = ext.ProgressOffset;
                hasText = ext.HasFloatingText;
                text = ext.FloatingText;
                textOffset = ext.FloatingTextOffset;
                textColor = ext.FloatingTextColor;
            }
            if (!hasBar && !hasText) return;

            object gr = GameModelRendererWrapper.ExtractGr(renderCtx);
            if (gr == null) return;
            object hud = null;
            try { hud = _renderCtxGetHudMethod.Invoke(gr, null); } catch { return; }
            if (hud == null) return;

            Float3 wp = GetEntityWorldPosition(nativeWagon);
            if (hasBar && _hudDrawBarMethod != null && _barStyleEnumType != null)
            {
                try
                {
                    Vector3 pos = new Vector3(wp.X + barOffset.X, wp.Y + barOffset.Y, wp.Z + barOffset.Z);
                    _hudDrawBarMethod.Invoke(hud, new object[] { barVal, pos, Enum.ToObject(_barStyleEnumType, 0), 255 });
                }
                catch { }
            }

            if (hasText && _hudDrawTextMethod != null && _gameMgrGetInstance != null && _gameMgrGetAssets != null && _getFontMethod != null)
            {
                try
                {
                    object mgr = _gameMgrGetInstance.Invoke(null, null);
                    object assets = mgr != null ? _gameMgrGetAssets.Invoke(mgr, null) : null;
                    object font = assets != null ? _getFontMethod.Invoke(assets, null) : null;
                    if (font != null)
                    {
                        Vector3 pos = new Vector3(wp.X + textOffset.X, wp.Y + textOffset.Y, wp.Z + textOffset.Z);
                        var color = new Color(textColor.R, textColor.G, textColor.B, textColor.A);
                        // Align = 1 (hn.aUY, centered) matches vanilla Dynamite Wagon countdown rendering (p.pS::B).
                        _hudDrawTextMethod.Invoke(hud, new object[] { text, pos, font, 0.0026f, color, Enum.ToObject(_fontAlignEnumType, 1) });
                    }
                }
                catch (Exception ex)
                {
                    if (!_loggedOverlayTextFailure)
                    {
                        _loggedOverlayTextFailure = true;
                        _logger?.Warn("ModdedEntity: DrawWagonOverlays floating text failed: " + ex.Message);
                    }
                }
            }
        }

        internal static bool IsLocomotive(object instance) =>
            instance != null && _locomotiveBaseType != null && _locomotiveBaseType.IsInstanceOfType(instance);

        internal static bool IsHostAuthority(object entityOrWorld)
        {
            if (_session != null && _session.Multiplayer.IsClientSyncCompleted)
            {
                return false;
            }

            if (entityOrWorld != null && _entityBaseType != null && _entityBaseType.IsInstanceOfType(entityOrWorld))
            {
                try
                {
                    if (_isHostProp != null) return Convert.ToBoolean(_isHostProp.GetValue(entityOrWorld, null));
                    if (_isHostField != null) return Convert.ToBoolean(_isHostField.GetValue(entityOrWorld));
                }
                catch
                {
                    return false;
                }
            }

            // World / non-entity query: fail closed if connected client, otherwise local offline/host authority
            return _session == null || !_session.Multiplayer.IsClientSyncCompleted;
        }

        internal static bool IsEntityDisposed(object entity)
        {
            if (entity == null) return true;
            try
            {
                if (_isDisposedProp != null) return Convert.ToBoolean(_isDisposedProp.GetValue(entity, null));
                if (_isDisposedField != null) return Convert.ToBoolean(_isDisposedField.GetValue(entity));
            }
            catch { }
            return false;
        }

        internal static int GetEntityId(object entity)
        {
            if (entity == null || _entityIdProp == null) return 0;
            try { return Convert.ToInt32(_entityIdProp.GetValue(entity, null)); } catch { return 0; }
        }

        internal static Float3 GetEntityWorldPosition(object entity)
        {
            if (entity == null || _worldPosProp == null) return Float3.Zero;
            try
            {
                Vector3 v = (Vector3)_worldPosProp.GetValue(entity, null);
                return new Float3(v.X, v.Y, v.Z);
            }
            catch { return Float3.Zero; }
        }

        internal static Matrix GetEntityWorldMatrix(object entity)
        {
            if (entity == null || _worldMatrixProp == null) return Matrix.Identity;
            try { return (Matrix)_worldMatrixProp.GetValue(entity, null); } catch { return Matrix.Identity; }
        }

        internal static Float3 GetEntityRotation(object entity)
        {
            Matrix m = GetEntityWorldMatrix(entity);
            float pitch = (float)Math.Asin(Math.Max(-1.0, Math.Min(1.0, -m.M32)));
            float yaw = (float)Math.Atan2(m.M31, m.M33);
            float roll = (float)Math.Atan2(m.M12, m.M22);
            return new Float3(pitch, yaw, roll);
        }

        internal static void SetEntityLocalPosition(object entity, Float3 pos)
        {
            if (entity == null) return;
            var v = new Vector3(pos.X, pos.Y, pos.Z);
            try
            {
                if (_localPosProp != null && _localPosProp.CanWrite) _localPosProp.SetValue(entity, v, null);
                else if (_localPosField != null) _localPosField.SetValue(entity, v);
            }
            catch { }
        }

        internal static Float3 GetEntityVelocity(object entity)
        {
            if (entity == null || _getVelMethod == null || !_getVelMethod.DeclaringType.IsInstanceOfType(entity)) return Float3.Zero;
            try
            {
                Vector3 v = (Vector3)_getVelMethod.Invoke(entity, null);
                return new Float3(v.X, v.Y, v.Z);
            }
            catch { return Float3.Zero; }
        }

        internal static void SetEntityVelocity(object entity, Float3 vel)
        {
            if (entity == null || _setVelMethod == null || !_setVelMethod.DeclaringType.IsInstanceOfType(entity)) return;
            try { _setVelMethod.Invoke(entity, new object[] { new Vector3(vel.X, vel.Y, vel.Z) }); } catch { }
        }

        internal static IList GetChildrenList(object entity)
        {
            if (entity == null) return null;
            try
            {
                if (_childrenProp != null) return _childrenProp.GetValue(entity, null) as IList;
                if (_childrenField != null) return _childrenField.GetValue(entity) as IList;
            }
            catch { }
            return null;
        }

        internal static object GetParent(object entity)
        {
            if (entity == null) return null;
            try
            {
                if (_parentProp != null) return _parentProp.GetValue(entity, null);
                if (_parentField != null) return _parentField.GetValue(entity);
            }
            catch { }
            return null;
        }

        internal static bool HasParent(object entity) => GetParent(entity) != null;

        internal static bool SetParent(object newParent, object child)
        {
            if (child == null) return false;
            try
            {
                if (_parentProp != null && _parentProp.CanWrite)
                {
                    _parentProp.SetValue(child, newParent, null);
                    return true;
                }
                if (_parentField != null)
                {
                    _parentField.SetValue(child, newParent);
                    return true;
                }
                return false;
            }
            catch { return false; }
        }

        internal static object PopTopMatchingChild(object container, ResourceId itemId)
        {
            IList children = GetChildrenList(container);
            if (children == null || children.Count == 0) return null;
            for (int i = children.Count - 1; i >= 0; i--)
            {
                if (children[i] != null && GameItemStackWrapper.ClassifyItemId(children[i]) == itemId)
                {
                    object c = children[i];
                    SetParent(null, c);
                    return c;
                }
            }
            return null;
        }

        internal static void AddEntityChild(object parent, object child)
        {
            if (parent == null || child == null || _addChildMethod == null) return;
            try { _addChildMethod.Invoke(parent, new[] { child }); } catch { }
        }

        internal static void DestroyEntity(object entity, bool silent)
        {
            if (entity == null || _destroyMethod == null) return;
            try { _destroyMethod.Invoke(entity, new object[] { silent }); } catch { }
        }

        internal static void SetEntityStatusIcon(object entity, string iconKey)
        {
            if (entity == null || string.IsNullOrEmpty(iconKey)) return;
            try
            {
                MethodInfo m = entity.GetType().GetMethod("A", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(string), typeof(float) }, null);
                m?.Invoke(entity, new object[] { iconKey, 2.0f });
            }
            catch { }
        }

        internal static void ClearEntityStatusIcon(object entity)
        {
            if (entity == null || _statusIconsField == null) return;
            try
            {
                if (!(_statusIconsField.GetValue(entity) is IList icons) || icons.Count == 0) return;
                var snapshot = new object[icons.Count];
                icons.CopyTo(snapshot, 0);
                for (int i = 0; i < snapshot.Length; i++)
                {
                    object kv = snapshot[i];
                    if (kv == null) continue;
                    _removeStatusIconMethod?.Invoke(entity, new[] { kv });
                    DestroyEntity(kv, true);
                }
            }
            catch { }
        }

        internal static void PlayVanillaSound(string eventName, Float3 worldPosition)
        {
            if (string.IsNullOrEmpty(eventName) || _gameMgrGetInstance == null || _gameMgrGetSound == null || _soundPlayAtMethod == null || _biomeEnumType == null) return;
            try
            {
                object mgr = _gameMgrGetInstance.Invoke(null, null);
                object sound = mgr != null ? _gameMgrGetSound.Invoke(mgr, null) : null;
                if (sound == null) return;
                object biomeVal = Enum.ToObject(_biomeEnumType, 0);
                _soundPlayAtMethod.Invoke(sound, new object[] { eventName, (Vector3?)new Vector3(worldPosition.X, worldPosition.Y, worldPosition.Z), biomeVal, null });
            }
            catch { }
        }

        internal static object CreateCustomEntity(ResourceId id)
        {
            if (_generator == null || !_generator.TryGetBinding(id, out GeneratedEntityBinding binding)) return null;
            try { return binding.FactoryDelegate.DynamicInvoke(); }
            catch { return null; }
        }

        internal static float EvaluateLocomotiveStat(ResourceId locoId, LocomotiveStat stat, float baseValue, GameTrainWrapper train)
        {
            if (_session == null) return baseValue;
            List<RuntimeModifierEntry> runtime = stat == LocomotiveStat.SpeedCurveBase && train != null
                ? train.SnapshotSpeedModifiers()
                : null;
            if ((runtime == null || runtime.Count == 0) && !_session.Registries.Modifiers.HasAnyLocomotiveModifier(locoId, stat))
            {
                return baseValue;
            }
            return _session.Registries.Modifiers.EvaluateLocomotiveStat(locoId, stat, baseValue, runtime);
        }

        private static GameTick NextGameTick(object simContext)
        {
            float dt = 1f / 60f;
            if (simContext != null)
            {
                try
                {
                    FieldInfo f = simContext.GetType().GetField("axw", BindingFlags.Instance | BindingFlags.Public);
                    if (f != null && f.GetValue(simContext) is GameTime gt)
                    {
                        dt = (float)gt.ElapsedGameTime.TotalSeconds;
                        return new GameTick(++_lastTickCounter, dt, (float)gt.TotalGameTime.TotalSeconds);
                    }
                }
                catch { }
            }
            long tick = ++_lastTickCounter;
            return new GameTick(tick, dt, tick * dt);
        }
    }
}
