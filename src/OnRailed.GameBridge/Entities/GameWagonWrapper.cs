using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using OnRailed.Api;
using OnRailed.Api.Audio;
using OnRailed.Api.Content;
using OnRailed.Api.Modifiers;
using OnRailed.GameBridge.Symbols;
using OnRailed.Runtime;
using OnRailed.Runtime.Modifiers;
using OnRailed.Runtime.Network;
using OnRailed.Runtime.Persistence;

namespace OnRailed.GameBridge.Entities
{
    /// <summary>
    /// Tracks an attached WagonModuleBehavior instance and its replicated primitive properties.
    /// </summary>
    internal sealed class AttachedWagonModuleInstance
    {
        public ResourceId ModuleId { get; }
        public WagonModuleDefinition Definition { get; }
        public WagonModuleBehavior Behavior { get; }
        public Dictionary<string, IModuleSyncedPropertyAccessor> SyncedProps { get; }

        public AttachedWagonModuleInstance(
            ResourceId moduleId,
            WagonModuleDefinition definition,
            WagonModuleBehavior behavior,
            Dictionary<string, IModuleSyncedPropertyAccessor> syncedProps)
        {
            ModuleId = moduleId;
            Definition = definition;
            Behavior = behavior;
            SyncedProps = syncedProps;
        }

        public Dictionary<string, SyncedWireValue> SnapshotWireValues()
        {
            var dict = new Dictionary<string, SyncedWireValue>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, IModuleSyncedPropertyAccessor> kvp in SyncedProps)
            {
                dict[kvp.Key] = kvp.Value.ToWireValue();
            }
            return dict;
        }

        public Dictionary<string, string> SnapshotSaveValues()
        {
            var dict = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, IModuleSyncedPropertyAccessor> kvp in SyncedProps)
            {
                dict[kvp.Key] = kvp.Value.ToSaveString();
            }
            return dict;
        }

        public void ApplyWireValues(IReadOnlyDictionary<string, SyncedWireValue> values)
        {
            if (values == null) return;
            foreach (KeyValuePair<string, SyncedWireValue> kvp in values)
            {
                if (SyncedProps.TryGetValue(kvp.Key, out IModuleSyncedPropertyAccessor acc))
                {
                    acc.FromWireValue(kvp.Value);
                }
            }
        }

        public void ApplySaveValues(IReadOnlyDictionary<string, string> values)
        {
            if (values == null) return;
            foreach (KeyValuePair<string, string> kvp in values)
            {
                if (SyncedProps.TryGetValue(kvp.Key, out IModuleSyncedPropertyAccessor acc))
                {
                    acc.FromSaveString(kvp.Value);
                }
            }
        }
    }

    internal interface IModuleSyncedPropertyAccessor
    {
        string Key { get; }
        SyncedPropertyValueKind Kind { get; }
        SyncedWireValue ToWireValue();
        void FromWireValue(SyncedWireValue wireValue);
        string ToSaveString();
        void FromSaveString(string text);
    }

    internal sealed class ModuleSyncedProperty<T> : ISyncedProperty<T>, IModuleSyncedPropertyAccessor where T : struct
    {
        private readonly Action _onDirty;
        private T _value;

        public string Key { get; }
        public T DefaultValue { get; }
        public SyncedPropertyValueKind Kind { get; }

        public T Value
        {
            get { return _value; }
            set
            {
                if (!EqualityComparer<T>.Default.Equals(_value, value))
                {
                    _value = value;
                    _onDirty?.Invoke();
                }
            }
        }

        public ModuleSyncedProperty(string key, T defaultValue, Action onDirty)
        {
            Key = key;
            DefaultValue = defaultValue;
            Kind = SyncedPropertySpec.ResolveKind<T>();
            _value = defaultValue;
            _onDirty = onDirty;
        }

        public SyncedWireValue ToWireValue()
        {
            switch (Kind)
            {
                case SyncedPropertyValueKind.Bool: return SyncedWireValue.FromBool(Convert.ToBoolean(_value));
                case SyncedPropertyValueKind.Int32: return SyncedWireValue.FromInt32(Convert.ToInt32(_value));
                case SyncedPropertyValueKind.UInt32: return SyncedWireValue.FromUInt32(Convert.ToUInt32(_value));
                case SyncedPropertyValueKind.Int64: return SyncedWireValue.FromInt64(Convert.ToInt64(_value));
                case SyncedPropertyValueKind.Single: return SyncedWireValue.FromSingle(Convert.ToSingle(_value));
                case SyncedPropertyValueKind.Double: return SyncedWireValue.FromDouble(Convert.ToDouble(_value));
                default: return SyncedWireValue.FromInt32(0);
            }
        }

        public void FromWireValue(SyncedWireValue wireValue)
        {
            if (wireValue == null) return;
            object boxed;
            switch (wireValue.Kind)
            {
                case SyncedPropertyValueKind.Bool: boxed = wireValue.AsBool(); break;
                case SyncedPropertyValueKind.Int32: boxed = wireValue.AsInt32(); break;
                case SyncedPropertyValueKind.UInt32: boxed = wireValue.AsUInt32(); break;
                case SyncedPropertyValueKind.Int64: boxed = wireValue.AsInt64(); break;
                case SyncedPropertyValueKind.Single: boxed = wireValue.AsSingle(); break;
                case SyncedPropertyValueKind.Double: boxed = wireValue.AsDouble(); break;
                default: return;
            }
            if (boxed is T typed)
            {
                _value = typed;
            }
            else
            {
                try { _value = (T)Convert.ChangeType(boxed, typeof(T), System.Globalization.CultureInfo.InvariantCulture); }
                catch { }
            }
        }

        public string ToSaveString()
        {
            return Convert.ToString(_value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        }

        public void FromSaveString(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            try
            {
                object parsed;
                switch (Kind)
                {
                    case SyncedPropertyValueKind.Bool: parsed = bool.Parse(text); break;
                    case SyncedPropertyValueKind.Int32: parsed = int.Parse(text, System.Globalization.CultureInfo.InvariantCulture); break;
                    case SyncedPropertyValueKind.UInt32: parsed = uint.Parse(text, System.Globalization.CultureInfo.InvariantCulture); break;
                    case SyncedPropertyValueKind.Int64: parsed = long.Parse(text, System.Globalization.CultureInfo.InvariantCulture); break;
                    case SyncedPropertyValueKind.Single: parsed = float.Parse(text, System.Globalization.CultureInfo.InvariantCulture); break;
                    case SyncedPropertyValueKind.Double: parsed = double.Parse(text, System.Globalization.CultureInfo.InvariantCulture); break;
                    default: return;
                }
                _value = (T)parsed;
            }
            catch { }
        }
    }

    internal sealed class ModuleSyncedBinder : ISyncedPropertyBinder
    {
        private readonly Action _onDirty;
        public Dictionary<string, IModuleSyncedPropertyAccessor> Accessors { get; } =
            new Dictionary<string, IModuleSyncedPropertyAccessor>(StringComparer.Ordinal);

        public ModuleSyncedBinder(Action onDirty)
        {
            _onDirty = onDirty;
        }

        public ISyncedProperty<T> Bind<T>(string key, T defaultValue) where T : struct
        {
            var prop = new ModuleSyncedProperty<T>(key, defaultValue, _onDirty);
            Accessors[prop.Key] = prop;
            return prop;
        }
    }

    internal sealed class ActiveParticleEmitterState
    {
        public object NativeEmitter;
        public bool Active;
        public Float3 LocalOffset;
        public Float3 Scale;
    }

    /// <summary>
    /// Per-carriage runtime state storing temporary modifiers, attached modules, lighting, particles, and HUD overlays.
    /// </summary>
    internal sealed class WagonInstanceExtensionState
    {
        public readonly object Sync = new object();
        public readonly List<RuntimeModifierEntry> RuntimeModifiers = new List<RuntimeModifierEntry>();
        public readonly List<AttachedWagonModuleInstance> Modules = new List<AttachedWagonModuleInstance>();
        public readonly Dictionary<ParticlePreset, ActiveParticleEmitterState> Emitters =
            new Dictionary<ParticlePreset, ActiveParticleEmitterState>();

        public long NextModifierHandle = 1;
        public bool DirtyForNetwork;

        public float LightRadius;
        public float LightIntensity = 1.0f;

        public bool HasProgressIndicator;
        public float ProgressValue;
        public Float3 ProgressOffset = new Float3(0f, 0f, 1.85f);

        public bool HasFloatingText;
        public string FloatingText = string.Empty;
        public Float3 FloatingTextOffset = new Float3(0f, 0f, 2.25f);
        public ColorRgba FloatingTextColor = ColorRgba.White;

        public int LastRenderedModelLevel = -1;
        public float LastAppliedMaxOverheatDelta;
        public float BaseMaxOverheat = -1f;
        public bool HasActiveVisualOverlay => HasProgressIndicator || HasFloatingText || Emitters.Count > 0;
    }

    /// <summary>
    /// Concrete IWagonInstance wrapper over Unrailed's P.PL carriage base class.
    /// Converts 1-indexed public API levels to/from 0-indexed internal levels cleanly at this boundary.
    /// </summary>
    internal class GameWagonWrapper : IWagonInstance
    {
        private static readonly ConditionalWeakTable<object, GameWagonWrapper> Cache =
            new ConditionalWeakTable<object, GameWagonWrapper>();
        private static readonly ConditionalWeakTable<object, WagonInstanceExtensionState> Extensions =
            new ConditionalWeakTable<object, WagonInstanceExtensionState>();

        private static RuntimeSession _session;
        private static MethodInfo _getTypeEnum;
        private static MethodInfo _getFrontNeighbor;
        private static MethodInfo _getBackNeighbor;
        private static MethodInfo _getTrain;
        private static MethodInfo _getLevel;
        private static MethodInfo _setLevel;
        private static MethodInfo _getEffectiveLevel;
        private static MethodInfo _getOverheat;
        private static MethodInfo _setOverheat;
        private static MethodInfo _getMaxOverheat;
        private static MethodInfo _setMaxOverheat;
        private static MethodInfo _isBurning;
        private static MethodInfo _isDestroyed;
        private static MethodInfo _ignite;
        private static MethodInfo _canAcceptItem;
        private static MethodInfo _tryInsertItem;
        private static MethodInfo _layoutChildren;
        private static MethodInfo _recalcAdjacency;
        private static FieldInfo _maxLevelField;
        private static FieldInfo _modelField;
        private static FieldInfo _passThroughFieldDck;
        private static FieldInfo _passThroughFieldDcQ;
        private static PropertyInfo _passThroughPropDck;
        private static PropertyInfo _passThroughPropDcQ;
        private static FieldInfo _parentField;
        private static Type _shopOfferBaseType;
        private static ConstructorInfo _particleCtor;
        private static MethodInfo _particleSetPreset;
        private static MethodInfo _particleStart;
        private static MethodInfo _particleStop;
        private static MethodInfo _particleSetOffset;
        private static MethodInfo _particleSetScale;
        private static MethodInfo _particleUpdate;
        private static MethodInfo _particleDraw;
        private static FieldInfo _particleOwnerField;
        private static Type _particlePresetEnum;
        private static MethodInfo _emitSteamBurstMethod;
        private static MethodInfo _modelSetAnim;
        private static MethodInfo _modelSetAnimProgress;
        private static Type _animEnumType;

        protected readonly object _native;

        internal object NativeWagon => _native;

        internal static void Initialize(RuntimeSession session, SymbolBindingManager symbols)
        {
            _session = session;
            if (symbols == null) return;

            Type wagonBase = symbols.ResolveType(SymbolKeys.Types.WagonBase);
            if (wagonBase != null)
            {
                _getTypeEnum = symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseGetTypeEnum);
                _getFrontNeighbor = wagonBase.GetMethod("Bf", BindingFlags.Instance | BindingFlags.Public);
                _getBackNeighbor = wagonBase.GetMethod("BG", BindingFlags.Instance | BindingFlags.Public);
                _getTrain = wagonBase.GetMethod("Bg", BindingFlags.Instance | BindingFlags.Public);
                _getLevel = wagonBase.GetMethod("BE", BindingFlags.Instance | BindingFlags.Public);
                _setLevel = wagonBase.GetMethod("c", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(int) }, null);
                _getEffectiveLevel = wagonBase.GetMethod("Be", BindingFlags.Instance | BindingFlags.Public);
                _getOverheat = wagonBase.GetMethod("BJ", BindingFlags.Instance | BindingFlags.Public);
                _setOverheat = symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseSetOverheat);
                _getMaxOverheat = wagonBase.GetMethod("Bi", BindingFlags.Instance | BindingFlags.Public);
                _setMaxOverheat = symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseSetMaxOverheat);
                _isBurning = wagonBase.GetMethod("B", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                _isDestroyed = wagonBase.GetMethod("b", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                _ignite = symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseIgnite);
                _canAcceptItem = symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseCanAcceptItem);
                _tryInsertItem = symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseTryInsertItem);
                _layoutChildren = symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseLayoutChildren);
                _recalcAdjacency = symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseRecalculateAdjacency);
                _maxLevelField = symbols.ResolveField(SymbolKeys.Fields.WagonBaseMaxLevel);
                _emitSteamBurstMethod = wagonBase.GetMethod("Bl", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
            }

            _modelField = symbols.ResolveField(SymbolKeys.Fields.DynamicObjectModel);
            _shopOfferBaseType = symbols.ResolveType(SymbolKeys.Types.ShopOfferBase);

            Type physBase = symbols.ResolveType(SymbolKeys.Types.PhysicsActorBase);
            if (physBase != null)
            {
                _passThroughPropDck = physBase.GetProperty("Dck", BindingFlags.Instance | BindingFlags.Public);
                _passThroughFieldDck = physBase.GetField("Dck", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                _passThroughPropDcQ = physBase.GetProperty("DcQ", BindingFlags.Instance | BindingFlags.Public);
                _passThroughFieldDcQ = physBase.GetField("DcQ", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            }
            Type dynBase = symbols.ResolveType(SymbolKeys.Types.DynamicObjectBase);
            if (dynBase != null && _passThroughPropDck == null && _passThroughFieldDck == null)
            {
                _passThroughPropDck = dynBase.GetProperty("Dck", BindingFlags.Instance | BindingFlags.Public);
                _passThroughFieldDck = dynBase.GetField("Dck", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            }
            Type spatialBase = symbols.ResolveType(SymbolKeys.Types.SpatialBase);
            if (spatialBase != null)
            {
                _parentField = spatialBase.GetField("DCW", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            }

            Type pType = symbols.ResolveType(SymbolKeys.Types.ParticleEmitter);
            _particlePresetEnum = symbols.ResolveType(SymbolKeys.Types.ParticlePresetEnum);
            _particleCtor = symbols.ResolveConstructor(SymbolKeys.Methods.ParticleEmitterCtor);
            _particleSetPreset = symbols.ResolveMethod(SymbolKeys.Methods.ParticleEmitterSetPreset);
            _particleStart = symbols.ResolveMethod(SymbolKeys.Methods.ParticleEmitterStart);
            _particleStop = symbols.ResolveMethod(SymbolKeys.Methods.ParticleEmitterStop);
            _particleUpdate = symbols.ResolveMethod(SymbolKeys.Methods.ParticleEmitterUpdate);
            _particleDraw = symbols.ResolveMethod(SymbolKeys.Methods.ParticleEmitterDraw);
            if (pType != null)
            {
                _particleSetOffset = pType.GetMethod("A", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(Vector3) }, null);
                _particleSetScale = pType.GetMethod("b", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(Vector3) }, null);
                _particleOwnerField = pType.GetField("DCn", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            }

            Type gameModel = symbols.ResolveType(SymbolKeys.Types.GameModel);
            _animEnumType = symbols.ResolveType(SymbolKeys.Types.ModelAnimationType);
            if (gameModel != null && _animEnumType != null)
            {
                _modelSetAnim = gameModel.GetMethod("A", BindingFlags.Instance | BindingFlags.Public, null, new[] { _animEnumType }, null);
                _modelSetAnimProgress = gameModel.GetMethod("A", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(float) }, null);
            }
        }

        internal static GameWagonWrapper Wrap(object nativeWagon)
        {
            if (nativeWagon == null) return null;
            return Cache.GetValue(nativeWagon, w =>
            {
                if (ModdedEntityRuntimeBridge.IsLocomotive(w))
                {
                    return new GameLocomotiveWrapper(w);
                }
                return new GameWagonWrapper(w);
            });
        }

        internal static ILocomotiveInstance WrapLocomotive(object nativeLoco)
        {
            if (nativeLoco == null) return null;
            return Wrap(nativeLoco) as ILocomotiveInstance ?? new GameLocomotiveWrapper(nativeLoco);
        }

        internal static bool TryGetExtensionState(object nativeWagon, out WagonInstanceExtensionState state)
        {
            state = null;
            if (nativeWagon == null) return false;
            return Extensions.TryGetValue(nativeWagon, out state);
        }

        internal static WagonInstanceExtensionState GetOrCreateExtensionState(object nativeWagon)
        {
            return Extensions.GetValue(nativeWagon, _ => new WagonInstanceExtensionState());
        }

        internal static ResourceId ResolveWagonId(object nativeWagon)
        {
            if (nativeWagon == null) return default(ResourceId);
            if (nativeWagon is IModdedEntityProxy proxy) return proxy.DefinitionId;
            if (ModdedEntityRuntimeBridge.IsLocomotive(nativeWagon)) return VanillaContentIds.SteamEngine;
            if (_getTypeEnum == null) return default(ResourceId);
            try
            {
                byte hh = Convert.ToByte(_getTypeEnum.Invoke(nativeWagon, null));
                return VanillaByteToResourceId(hh);
            }
            catch
            {
                return default(ResourceId);
            }
        }

        internal static ResourceId VanillaByteToResourceId(byte hh)
        {
            if (_session != null && _session.IdMapping.TryGetWagonResourceByVirtualByte(hh, out ResourceId customId))
            {
                return customId;
            }
            switch (hh)
            {
                case 0: return VanillaContentIds.CraftingWagon;
                case 1: return VanillaContentIds.DynamiteWagon;
                case 2: return VanillaContentIds.TankWagon;
                case 3: return VanillaContentIds.GhostWagon;
                case 4: return VanillaContentIds.SuperchargerWagon;
                case 5: return VanillaContentIds.SeedWagon;
                case 6: return VanillaContentIds.CompassWagon;
                case 7: return VanillaContentIds.LightWagon;
                case 9: return VanillaContentIds.StorageWagon;
                case 10: return VanillaContentIds.MilkWagon;
                case 12: return VanillaContentIds.TransformerWagon;
                case 15: return VanillaContentIds.BrakeWagon;
                case 16: return VanillaContentIds.VersusCannonWagon;
                case 17: return VanillaContentIds.CollectorWagon;
                case 18: return VanillaContentIds.MinerWagon;
                case 19: return VanillaContentIds.SlotWagon;
                case 20: return VanillaContentIds.BucketBuffWagon;
                default: return default(ResourceId);
            }
        }

        internal static bool TryResourceIdToWagonByte(ResourceId wagonId, out byte hh)
        {
            hh = 0;
            if (!wagonId.IsValid) return false;
            ResourceId norm = VanillaContentIds.NormalizeWagonId(wagonId);
            if (_session?.IdMapping != null && _session.IdMapping.TryGetVirtualWagonByte(norm, out byte virtualByte))
            {
                hh = virtualByte;
                return true;
            }
            if (norm == VanillaContentIds.CraftingWagon) { hh = 0; return true; }
            if (norm == VanillaContentIds.DynamiteWagon) { hh = 1; return true; }
            if (norm == VanillaContentIds.TankWagon) { hh = 2; return true; }
            if (norm == VanillaContentIds.GhostWagon) { hh = 3; return true; }
            if (norm == VanillaContentIds.SuperchargerWagon) { hh = 4; return true; }
            if (norm == VanillaContentIds.SeedWagon) { hh = 5; return true; }
            if (norm == VanillaContentIds.CompassWagon) { hh = 6; return true; }
            if (norm == VanillaContentIds.LightWagon) { hh = 7; return true; }
            if (norm == VanillaContentIds.StorageWagon) { hh = 9; return true; }
            if (norm == VanillaContentIds.MilkWagon) { hh = 10; return true; }
            if (norm == VanillaContentIds.TransformerWagon) { hh = 12; return true; }
            if (norm == VanillaContentIds.BrakeWagon) { hh = 15; return true; }
            if (norm == VanillaContentIds.VersusCannonWagon) { hh = 16; return true; }
            if (norm == VanillaContentIds.CollectorWagon) { hh = 17; return true; }
            if (norm == VanillaContentIds.MinerWagon) { hh = 18; return true; }
            if (norm == VanillaContentIds.SlotWagon) { hh = 19; return true; }
            if (norm == VanillaContentIds.BucketBuffWagon) { hh = 20; return true; }
            return false;
        }

        protected GameWagonWrapper(object native)
        {
            _native = native;
        }

        public int EntityId => ModdedEntityRuntimeBridge.GetEntityId(_native);
        public ResourceId DefinitionId => ResolveWagonId(_native);
        public bool IsCustomWagon => _native is IModdedEntityProxy;
        public virtual bool IsLocomotive => ModdedEntityRuntimeBridge.IsLocomotive(_native);

        public bool IsInShop
        {
            get
            {
                if (_shopOfferBaseType == null) return false;
                object parent = ModdedEntityRuntimeBridge.GetParent(_native);
                return parent != null && _shopOfferBaseType.IsInstanceOfType(parent);
            }
        }

        public ITrain Train
        {
            get
            {
                if (_getTrain == null) return null;
                try
                {
                    object t = _getTrain.Invoke(_native, null);
                    return t != null ? GameTrainWrapper.Wrap(t) : null;
                }
                catch { return null; }
            }
        }

        public int CarriageIndex
        {
            get
            {
                if (!(Train is GameTrainWrapper gt)) return -1;
                return gt.IndexOfCarriage(_native);
            }
        }

        public Float3 WorldPosition => ModdedEntityRuntimeBridge.GetEntityWorldPosition(_native);
        public Float3 RotationRadians => ModdedEntityRuntimeBridge.GetEntityRotation(_native);

        public IWagonInstance FrontNeighbor
        {
            get
            {
                if (_getFrontNeighbor == null) return null;
                try
                {
                    object n = _getFrontNeighbor.Invoke(_native, null);
                    return n != null ? Wrap(n) : null;
                }
                catch { return null; }
            }
        }

        public IWagonInstance BackNeighbor
        {
            get
            {
                if (_getBackNeighbor == null) return null;
                try
                {
                    object n = _getBackNeighbor.Invoke(_native, null);
                    return n != null ? Wrap(n) : null;
                }
                catch { return null; }
            }
        }

        public IWagonInstance GetRelativeWagon(int signedOffset)
        {
            if (signedOffset == 0) return this;
            IWagonInstance cur = this;
            int steps = Math.Abs(signedOffset);
            for (int i = 0; i < steps && cur != null; i++)
            {
                cur = signedOffset < 0 ? cur.FrontNeighbor : cur.BackNeighbor;
            }
            return cur;
        }

        public IReadOnlyList<IWagonInstance> GetNeighborsWithinDistance(int maxCarriageDistance)
        {
            if (maxCarriageDistance < 0)
                throw new ArgumentOutOfRangeException(nameof(maxCarriageDistance), "Distance must be >= 0.");

            var result = new List<IWagonInstance>();
            if (maxCarriageDistance == 0) return new ReadOnlyCollection<IWagonInstance>(result);

            IWagonInstance cur = FrontNeighbor;
            for (int i = 1; i <= maxCarriageDistance && cur != null; i++)
            {
                result.Add(cur);
                cur = cur.FrontNeighbor;
            }
            cur = BackNeighbor;
            for (int i = 1; i <= maxCarriageDistance && cur != null; i++)
            {
                result.Add(cur);
                cur = cur.BackNeighbor;
            }
            return new ReadOnlyCollection<IWagonInstance>(result);
        }

        public int Level
        {
            get
            {
                if (_getLevel == null) return 1;
                try { return Convert.ToInt32(_getLevel.Invoke(_native, null)) + 1; } catch { return 1; }
            }
            set
            {
                if (_setLevel == null) return;
                int prev = Level;
                int clamped = Math.Max(1, Math.Min(MaxLevel, value));
                try { _setLevel.Invoke(_native, new object[] { clamped - 1 }); } catch { return; }
                if (clamped != prev && (clamped >= 4 || prev >= 4) && ModdedEntityRuntimeBridge.IsHostAuthority(_native))
                {
                    WagonInstanceExtensionState ext = GetOrCreateExtensionState(_native);
                    lock (ext.Sync) { ext.DirtyForNetwork = true; }
                }
            }
        }

        internal void SetLevelSilently(int levelOneIndexed)
        {
            if (_setLevel == null) return;
            int clamped = Math.Max(1, Math.Min(MaxLevel, levelOneIndexed));
            try { _setLevel.Invoke(_native, new object[] { clamped - 1 }); } catch { }
        }

        public int EffectiveLevel
        {
            get
            {
                if (_getEffectiveLevel == null) return Level;
                try { return Convert.ToInt32(_getEffectiveLevel.Invoke(_native, null)) + 1; } catch { return Level; }
            }
        }

        public int MaxLevel
        {
            get
            {
                if (_maxLevelField == null) return 3;
                try { return Convert.ToInt32(_maxLevelField.GetValue(_native)) + 1; } catch { return 3; }
            }
        }

        public float Overheat
        {
            get
            {
                if (_getOverheat == null) return 0f;
                try { return Convert.ToSingle(_getOverheat.Invoke(_native, null)); } catch { return 0f; }
            }
            set
            {
                if (float.IsNaN(value) || float.IsInfinity(value))
                    throw new ArgumentOutOfRangeException(nameof(value), "Overheat must be finite.");
                if (_setOverheat == null) return;
                float clamped = Math.Max(0f, Math.Min(MaxOverheat, value));
                try { _setOverheat.Invoke(_native, new object[] { clamped }); } catch { }
            }
        }

        public float MaxOverheat
        {
            get
            {
                if (_getMaxOverheat == null) return 15f;
                try { return Convert.ToSingle(_getMaxOverheat.Invoke(_native, null)); } catch { return 15f; }
            }
            set
            {
                if (float.IsNaN(value) || float.IsInfinity(value) || value <= 0f)
                    throw new ArgumentOutOfRangeException(nameof(value), "MaxOverheat must be finite and > 0.");
                if (_setMaxOverheat == null) return;
                try { _setMaxOverheat.Invoke(_native, new object[] { value }); } catch { }
            }
        }

        public bool IsBurning
        {
            get
            {
                if (_isBurning == null) return false;
                try { return Convert.ToBoolean(_isBurning.Invoke(_native, null)); } catch { return false; }
            }
        }

        public bool IsDestroyed
        {
            get
            {
                if (_isDestroyed == null) return false;
                try { return Convert.ToBoolean(_isDestroyed.Invoke(_native, null)); } catch { return false; }
            }
        }

        public void AddOverheat(float delta)
        {
            if (float.IsNaN(delta) || float.IsInfinity(delta))
                throw new ArgumentOutOfRangeException(nameof(delta), "delta must be finite.");
            Overheat = Overheat + delta;
        }

        public void CoolDown(float amount)
        {
            if (float.IsNaN(amount) || float.IsInfinity(amount) || amount < 0f)
                throw new ArgumentOutOfRangeException(nameof(amount), "amount must be finite and >= 0.");
            Overheat = Math.Max(0f, Overheat - amount);
        }

        public void Extinguish()
        {
            Overheat = 0f;
        }

        public void Ignite()
        {
            try
            {
                Overheat = MaxOverheat;
                _ignite?.Invoke(_native, null);
            }
            catch { }
        }

        public bool IsPassThrough
        {
            get
            {
                try
                {
                    if (_passThroughPropDck != null) return Convert.ToBoolean(_passThroughPropDck.GetValue(_native, null));
                    if (_passThroughFieldDck != null) return Convert.ToBoolean(_passThroughFieldDck.GetValue(_native));
                }
                catch { }
                return false;
            }
            set
            {
                try
                {
                    if (_passThroughPropDck != null && _passThroughPropDck.CanWrite) _passThroughPropDck.SetValue(_native, value, null);
                    else if (_passThroughFieldDck != null) _passThroughFieldDck.SetValue(_native, value);

                    if (_passThroughPropDcQ != null && _passThroughPropDcQ.CanWrite) _passThroughPropDcQ.SetValue(_native, value, null);
                    else if (_passThroughFieldDcQ != null) _passThroughFieldDcQ.SetValue(_native, value);
                }
                catch { }
            }
        }

        public int GetStoredItemCount()
        {
            IList children = ModdedEntityRuntimeBridge.GetChildrenList(_native);
            if (children == null) return 0;
            int count = 0;
            for (int i = 0; i < children.Count; i++)
            {
                if (children[i] != null && GameItemStackWrapper.ClassifyItemId(children[i]).IsValid)
                {
                    count++;
                }
            }
            return count;
        }

        public int GetStoredItemCount(ResourceId itemId)
        {
            if (!itemId.IsValid) throw new ArgumentException("itemId must be valid.", nameof(itemId));
            IList children = ModdedEntityRuntimeBridge.GetChildrenList(_native);
            if (children == null) return 0;
            int count = 0;
            for (int i = 0; i < children.Count; i++)
            {
                if (children[i] != null && GameItemStackWrapper.ClassifyItemId(children[i]) == itemId)
                {
                    count++;
                }
            }
            return count;
        }

        public IReadOnlyList<IItemStack> GetStoredItems()
        {
            var list = new List<IItemStack>();
            IList children = ModdedEntityRuntimeBridge.GetChildrenList(_native);
            if (children != null)
            {
                for (int i = 0; i < children.Count; i++)
                {
                    object c = children[i];
                    if (c == null) continue;
                    if (GameItemStackWrapper.ClassifyItemId(c).IsValid)
                    {
                        list.Add(GameItemStackWrapper.Wrap(c));
                    }
                }
            }
            return new ReadOnlyCollection<IItemStack>(list);
        }

        public bool CanAcceptItem(ResourceId itemId)
        {
            if (!itemId.IsValid) throw new ArgumentException("itemId must be valid.", nameof(itemId));
            if (IsCustomWagon)
            {
                return ModdedEntityRuntimeBridge.CheckCustomWagonAcceptsItem(_native, itemId);
            }
            object probe = GameWorldContextWrapper.InstantiateItemObject(itemId);
            if (probe == null || _canAcceptItem == null) return false;
            try
            {
                return Convert.ToBoolean(_canAcceptItem.Invoke(_native, new[] { probe }));
            }
            catch { return false; }
            finally
            {
                ModdedEntityRuntimeBridge.DestroyEntity(probe, true);
            }
        }

        internal bool CanAcceptExistingNativeItem(object nativeItem)
        {
            if (nativeItem == null) return false;
            if (IsCustomWagon)
            {
                return ModdedEntityRuntimeBridge.OnWagonCanAcceptItem(_native, nativeItem);
            }
            if (_canAcceptItem == null) return false;
            try { return Convert.ToBoolean(_canAcceptItem.Invoke(_native, new[] { nativeItem })); }
            catch { return false; }
        }

        public int TryStoreNewItem(ResourceId itemId, int count)
        {
            if (!itemId.IsValid) throw new ArgumentException("itemId must be valid.", nameof(itemId));
            if (count < 1) throw new ArgumentOutOfRangeException(nameof(count), "count must be >= 1.");

            int stored = 0;
            for (int i = 0; i < count; i++)
            {
                object itemObj = GameWorldContextWrapper.InstantiateItemObject(itemId);
                if (itemObj == null) break;
                if (TryInsertExistingNativeItem(itemObj))
                {
                    stored++;
                }
                else
                {
                    ModdedEntityRuntimeBridge.DestroyEntity(itemObj, true);
                    break;
                }
            }
            return stored;
        }

        internal bool TryInsertExistingNativeItem(object nativeItem)
        {
            if (nativeItem == null || IsBurning || IsDestroyed) return false;
            if (_tryInsertItem != null)
            {
                try
                {
                    return Convert.ToBoolean(_tryInsertItem.Invoke(_native, new object[] { nativeItem, false }));
                }
                catch { return false; }
            }
            if (ModdedEntityRuntimeBridge.SetParent(_native, nativeItem))
            {
                try { _layoutChildren?.Invoke(_native, null); } catch { }
                return true;
            }
            return false;
        }

        internal object TryExtractExistingNativeItem(ResourceId itemId)
        {
            if (IsBurning || IsDestroyed) return null;
            IList children = ModdedEntityRuntimeBridge.GetChildrenList(_native);
            if (children == null) return null;
            for (int i = children.Count - 1; i >= 0; i--)
            {
                object c = children[i];
                if (c != null && GameItemStackWrapper.ClassifyItemId(c) == itemId)
                {
                    ModdedEntityRuntimeBridge.SetParent(null, c);
                    try { _layoutChildren?.Invoke(_native, null); } catch { }
                    if (IsCustomWagon)
                    {
                        ModdedEntityRuntimeBridge.NotifyCustomWagonItemExtracted(_native, c, itemId);
                    }
                    return c;
                }
            }
            return null;
        }

        public int TryConsumeItem(ResourceId itemId, int count)
        {
            if (!itemId.IsValid) throw new ArgumentException("itemId must be valid.", nameof(itemId));
            if (count < 1) throw new ArgumentOutOfRangeException(nameof(count), "count must be >= 1.");

            int consumed = 0;
            for (int i = 0; i < count; i++)
            {
                object item = TryExtractExistingNativeItem(itemId);
                if (item == null) break;
                ModdedEntityRuntimeBridge.DestroyEntity(item, false);
                consumed++;
            }
            return consumed;
        }

        public int TryTransferItemTo(IWagonInstance targetWagon, ResourceId itemId, int maxCount)
        {
            if (targetWagon == null) throw new ArgumentNullException(nameof(targetWagon));
            if (!itemId.IsValid) throw new ArgumentException("itemId must be valid.", nameof(itemId));
            if (maxCount < 1) throw new ArgumentOutOfRangeException(nameof(maxCount), "maxCount must be >= 1.");
            if (!(targetWagon is GameWagonWrapper target)) return 0;

            int moved = 0;
            for (int i = 0; i < maxCount; i++)
            {
                if (!target.CanAcceptItem(itemId)) break;
                object extracted = TryExtractExistingNativeItem(itemId);
                if (extracted == null) break;
                if (target.TryInsertExistingNativeItem(extracted))
                {
                    moved++;
                }
                else
                {
                    if (!TryInsertExistingNativeItem(extracted))
                    {
                        _session?.CreateLogger("WagonTransfer").Warn(
                            "Failed rolling back extracted item '" + itemId + "' onto wagon '" + DefinitionId + "'; destroying to avoid orphan.");
                        ModdedEntityRuntimeBridge.DestroyEntity(extracted, false);
                    }
                    break;
                }
            }
            return moved;
        }

        public int TryPullItemFromNeighbors(ResourceId itemId, int maxCount, int maxCarriageDistance)
        {
            if (!itemId.IsValid) throw new ArgumentException("itemId must be valid.", nameof(itemId));
            if (maxCount < 1) throw new ArgumentOutOfRangeException(nameof(maxCount), "maxCount must be >= 1.");
            if (maxCarriageDistance < 1) throw new ArgumentOutOfRangeException(nameof(maxCarriageDistance), "Distance must be >= 1.");

            int pulled = 0;
            IReadOnlyList<IWagonInstance> neighbors = GetNeighborsWithinDistance(maxCarriageDistance);
            for (int i = 0; i < neighbors.Count && pulled < maxCount; i++)
            {
                if (neighbors[i] is GameWagonWrapper nw)
                {
                    pulled += nw.TryTransferItemTo(this, itemId, maxCount - pulled);
                }
            }
            return pulled;
        }

        public int TryPushItemToNeighbors(ResourceId itemId, int maxCount, int maxCarriageDistance)
        {
            if (!itemId.IsValid) throw new ArgumentException("itemId must be valid.", nameof(itemId));
            if (maxCount < 1) throw new ArgumentOutOfRangeException(nameof(maxCount), "maxCount must be >= 1.");
            if (maxCarriageDistance < 1) throw new ArgumentOutOfRangeException(nameof(maxCarriageDistance), "Distance must be >= 1.");

            int pushed = 0;
            IReadOnlyList<IWagonInstance> neighbors = GetNeighborsWithinDistance(maxCarriageDistance);
            for (int i = 0; i < neighbors.Count && pushed < maxCount; i++)
            {
                pushed += TryTransferItemTo(neighbors[i], itemId, maxCount - pushed);
            }
            return pushed;
        }

        public void SetProgressIndicator(float normalizedProgress)
        {
            SetProgressIndicator(normalizedProgress, new Float3(0f, 0f, 1.85f));
        }

        public void SetProgressIndicator(float normalizedProgress, Float3 localOffset)
        {
            if (float.IsNaN(normalizedProgress) || float.IsInfinity(normalizedProgress))
                throw new ArgumentOutOfRangeException(nameof(normalizedProgress), "Progress must be finite.");
            WagonInstanceExtensionState ext = GetOrCreateExtensionState(_native);
            lock (ext.Sync)
            {
                ext.HasProgressIndicator = true;
                ext.ProgressValue = Math.Max(0f, Math.Min(1f, normalizedProgress));
                ext.ProgressOffset = localOffset;
            }
        }

        public void ClearProgressIndicator()
        {
            if (!TryGetExtensionState(_native, out WagonInstanceExtensionState ext)) return;
            lock (ext.Sync) { ext.HasProgressIndicator = false; }
        }

        public void SetFloatingText(string text, Float3 localOffset, ColorRgba color)
        {
            if (text == null) throw new ArgumentNullException(nameof(text));
            WagonInstanceExtensionState ext = GetOrCreateExtensionState(_native);
            lock (ext.Sync)
            {
                ext.HasFloatingText = text.Length > 0;
                ext.FloatingText = text;
                ext.FloatingTextOffset = localOffset;
                ext.FloatingTextColor = color;
            }
        }

        public void ClearFloatingText()
        {
            if (!TryGetExtensionState(_native, out WagonInstanceExtensionState ext)) return;
            lock (ext.Sync)
            {
                ext.HasFloatingText = false;
                ext.FloatingText = string.Empty;
            }
        }

        public void SetStatusIcon(string vanillaIconKey)
        {
            if (string.IsNullOrEmpty(vanillaIconKey)) throw new ArgumentException("vanillaIconKey must be non-empty.", nameof(vanillaIconKey));
            ModdedEntityRuntimeBridge.SetEntityStatusIcon(_native, vanillaIconKey);
        }

        public void ClearStatusIcon()
        {
            ModdedEntityRuntimeBridge.ClearEntityStatusIcon(_native);
        }

        public float EvaluateStat(WagonStat stat, float baseValue)
        {
            if (!Enum.IsDefined(typeof(WagonStat), stat)) throw new ArgumentOutOfRangeException(nameof(stat));
            if (_session == null) return baseValue;
            return EvaluateStatInternal(_native, DefinitionId, Level, stat, baseValue);
        }

        internal static float EvaluateStatInternal(object nativeWagon, ResourceId wagonId, int levelOneIndexed, WagonStat stat, float baseValue)
        {
            if (_session == null) return baseValue;
            List<WagonStatModifierSpec> tierAndModule = null;
            List<RuntimeModifierEntry> runtime = null;

            if (levelOneIndexed >= 4)
            {
                tierAndModule = new List<WagonStatModifierSpec>();
                _session.Registries.Upgrades.CollectCumulativeTierModifiers(wagonId, levelOneIndexed, tierAndModule);
            }

            if (TryGetExtensionState(nativeWagon, out WagonInstanceExtensionState ext))
            {
                lock (ext.Sync)
                {
                    if (ext.Modules.Count > 0)
                    {
                        if (tierAndModule == null) tierAndModule = new List<WagonStatModifierSpec>();
                        for (int i = 0; i < ext.Modules.Count; i++)
                        {
                            IReadOnlyList<WagonStatModifierSpec> ms = ext.Modules[i].Definition.StatModifiers;
                            for (int k = 0; k < ms.Count; k++) tierAndModule.Add(ms[k]);
                        }
                    }
                    if (ext.RuntimeModifiers.Count > 0)
                    {
                        runtime = new List<RuntimeModifierEntry>(ext.RuntimeModifiers);
                    }
                }
            }

            if ((tierAndModule == null || tierAndModule.Count == 0) &&
                (runtime == null || runtime.Count == 0) &&
                !_session.Registries.Modifiers.HasAnyWagonModifier(wagonId, stat))
            {
                return baseValue;
            }

            return _session.Registries.Modifiers.EvaluateWagonStat(wagonId, levelOneIndexed, stat, baseValue, tierAndModule, runtime);
        }

        public TemporaryModifierHandle ApplyTemporaryModifier(WagonStat stat, ModifierOp operation, float value, float durationSeconds)
        {
            ValidateWagonMod(stat, operation, value);
            if (float.IsNaN(durationSeconds) || float.IsInfinity(durationSeconds) || durationSeconds <= 0f)
                throw new ArgumentOutOfRangeException(nameof(durationSeconds), "durationSeconds must be finite and > 0.");

            WagonInstanceExtensionState ext = GetOrCreateExtensionState(_native);
            TemporaryModifierHandle handle;
            lock (ext.Sync)
            {
                long id = ext.NextModifierHandle++;
                ext.RuntimeModifiers.Add(new RuntimeModifierEntry(id, (int)stat, operation, value, durationSeconds, isPersistent: false));
                handle = new TemporaryModifierHandle(id);
            }
            if (stat == WagonStat.EffectiveLevelBonus || stat == WagonStat.OverheatThreshold)
            {
                try { _recalcAdjacency?.Invoke(_native, null); } catch { }
            }
            return handle;
        }

        public TemporaryModifierHandle ApplyPersistentModifier(WagonStat stat, ModifierOp operation, float value)
        {
            ValidateWagonMod(stat, operation, value);
            WagonInstanceExtensionState ext = GetOrCreateExtensionState(_native);
            TemporaryModifierHandle handle;
            lock (ext.Sync)
            {
                long id = ext.NextModifierHandle++;
                ext.RuntimeModifiers.Add(new RuntimeModifierEntry(id, (int)stat, operation, value, 0f, isPersistent: true));
                handle = new TemporaryModifierHandle(id);
            }
            if (stat == WagonStat.EffectiveLevelBonus || stat == WagonStat.OverheatThreshold)
            {
                try { _recalcAdjacency?.Invoke(_native, null); } catch { }
            }
            return handle;
        }

        public bool RemoveTemporaryModifier(TemporaryModifierHandle handle)
        {
            if (!handle.IsValid || !TryGetExtensionState(_native, out WagonInstanceExtensionState ext)) return false;
            bool removed = false;
            lock (ext.Sync)
            {
                for (int i = ext.RuntimeModifiers.Count - 1; i >= 0; i--)
                {
                    if (ext.RuntimeModifiers[i].HandleId == handle.Id)
                    {
                        ext.RuntimeModifiers.RemoveAt(i);
                        removed = true;
                        break;
                    }
                }
            }
            if (removed)
            {
                try { _recalcAdjacency?.Invoke(_native, null); } catch { }
            }
            return removed;
        }

        public IReadOnlyList<ResourceId> AttachedModuleIds
        {
            get
            {
                if (!TryGetExtensionState(_native, out WagonInstanceExtensionState ext))
                {
                    return new ReadOnlyCollection<ResourceId>(new ResourceId[0]);
                }
                lock (ext.Sync)
                {
                    var ids = new ResourceId[ext.Modules.Count];
                    for (int i = 0; i < ext.Modules.Count; i++) ids[i] = ext.Modules[i].ModuleId;
                    return new ReadOnlyCollection<ResourceId>(ids);
                }
            }
        }

        public bool HasModule(ResourceId moduleId)
        {
            if (!moduleId.IsValid || !TryGetExtensionState(_native, out WagonInstanceExtensionState ext)) return false;
            lock (ext.Sync)
            {
                for (int i = 0; i < ext.Modules.Count; i++)
                {
                    if (ext.Modules[i].ModuleId == moduleId) return true;
                }
            }
            return false;
        }

        public bool CanAttachModule(ResourceId moduleId)
        {
            if (!moduleId.IsValid || _session == null || IsLocomotive) return false;
            if (!_session.Registries.WagonModules.TryGet(moduleId, out WagonModuleDefinition def)) return false;
            if (!def.IsCompatibleWith(DefinitionId)) return false;

            int count = 0;
            if (TryGetExtensionState(_native, out WagonInstanceExtensionState ext))
            {
                lock (ext.Sync)
                {
                    for (int i = 0; i < ext.Modules.Count; i++)
                    {
                        if (ext.Modules[i].ModuleId == moduleId) count++;
                    }
                }
            }
            return count < def.MaxPerWagon;
        }

        public bool TryAttachModule(ResourceId moduleId)
        {
            if (!CanAttachModule(moduleId)) return false;
            return AttachModuleInternal(moduleId, null, null, markDirty: true);
        }

        internal bool AttachModuleInternal(
            ResourceId moduleId,
            IReadOnlyDictionary<string, SyncedWireValue> wireValues,
            IReadOnlyDictionary<string, string> saveValues,
            bool markDirty)
        {
            if (_session == null || !_session.Registries.WagonModules.TryGet(moduleId, out WagonModuleDefinition def))
            {
                return false;
            }

            WagonInstanceExtensionState ext = GetOrCreateExtensionState(_native);
            var binder = new ModuleSyncedBinder(() =>
            {
                lock (ext.Sync) { ext.DirtyForNetwork = true; }
            });

            WagonModuleBehavior behavior;
            try
            {
                using (SyncedPropertyBindingScope.Enter(binder))
                {
                    behavior = def.BehaviorFactory();
                }
            }
            catch (Exception ex)
            {
                _session?.CreateLogger("WagonModules").Error(
                    "BehaviorFactory threw for module '" + moduleId + "' on wagon '" + DefinitionId + "'.", ex);
                return false;
            }

            if (behavior == null)
            {
                _session?.CreateLogger("WagonModules").Warn(
                    "BehaviorFactory returned null for module '" + moduleId + "' on wagon '" + DefinitionId + "'.");
                return false;
            }

            var inst = new AttachedWagonModuleInstance(moduleId, def, behavior, binder.Accessors);
            if (wireValues != null) inst.ApplyWireValues(wireValues);
            if (saveValues != null) inst.ApplySaveValues(saveValues);

            lock (ext.Sync)
            {
                ext.Modules.Add(inst);
                if (markDirty) ext.DirtyForNetwork = true;
            }

            try { behavior.OnAttached(this); } catch { }
            try { _recalcAdjacency?.Invoke(_native, null); } catch { }
            return true;
        }

        public bool TryDetachModule(ResourceId moduleId)
        {
            if (!moduleId.IsValid || !TryGetExtensionState(_native, out WagonInstanceExtensionState ext)) return false;
            AttachedWagonModuleInstance removed = null;
            lock (ext.Sync)
            {
                for (int i = ext.Modules.Count - 1; i >= 0; i--)
                {
                    if (ext.Modules[i].ModuleId == moduleId)
                    {
                        removed = ext.Modules[i];
                        ext.Modules.RemoveAt(i);
                        ext.DirtyForNetwork = true;
                        break;
                    }
                }
            }
            if (removed == null) return false;
            try { removed.Behavior.OnDetached(this); } catch { }
            try { _recalcAdjacency?.Invoke(_native, null); } catch { }
            return true;
        }

        public float LightRadius
        {
            get
            {
                if (!TryGetExtensionState(_native, out WagonInstanceExtensionState ext)) return 0f;
                lock (ext.Sync) { return ext.LightRadius; }
            }
            set
            {
                if (float.IsNaN(value) || float.IsInfinity(value) || value < 0f)
                    throw new ArgumentOutOfRangeException(nameof(value), "LightRadius must be finite and >= 0.");
                WagonInstanceExtensionState ext = GetOrCreateExtensionState(_native);
                lock (ext.Sync) { ext.LightRadius = value; }
            }
        }

        public float LightIntensity
        {
            get
            {
                if (!TryGetExtensionState(_native, out WagonInstanceExtensionState ext)) return 1.0f;
                lock (ext.Sync) { return ext.LightIntensity; }
            }
            set
            {
                if (float.IsNaN(value) || float.IsInfinity(value) || value < 0f)
                    throw new ArgumentOutOfRangeException(nameof(value), "LightIntensity must be finite and >= 0.");
                WagonInstanceExtensionState ext = GetOrCreateExtensionState(_native);
                lock (ext.Sync) { ext.LightIntensity = value; }
            }
        }

        public void SetMainModel(ResourceId modelId)
        {
            if (!modelId.IsValid) throw new ArgumentException("modelId must be valid.", nameof(modelId));
            object m = GameModelRendererWrapper.ResolveModel(modelId);
            if (m != null && _modelField != null)
            {
                try { _modelField.SetValue(_native, m); } catch { }
            }
        }

        public void SetMainModel(string vanillaModelName)
        {
            if (string.IsNullOrEmpty(vanillaModelName)) throw new ArgumentException("vanillaModelName must be non-empty.", nameof(vanillaModelName));
            object m = GameModelRendererWrapper.ResolveModelByKey(vanillaModelName);
            if (m != null && _modelField != null)
            {
                try { _modelField.SetValue(_native, m); } catch { }
            }
        }

        public void SetAnimation(string animationName)
        {
            if (string.IsNullOrEmpty(animationName) || _modelField == null || _modelSetAnim == null || _animEnumType == null) return;
            try
            {
                object model = _modelField.GetValue(_native);
                if (model == null) return;
                object enumVal = Enum.Parse(_animEnumType, animationName, ignoreCase: true);
                _modelSetAnim.Invoke(model, new[] { enumVal });
            }
            catch { }
        }

        public void SetAnimationProgress(float normalizedProgress)
        {
            if (float.IsNaN(normalizedProgress) || float.IsInfinity(normalizedProgress))
                throw new ArgumentOutOfRangeException(nameof(normalizedProgress));
            if (_modelField == null || _modelSetAnimProgress == null) return;
            try
            {
                object model = _modelField.GetValue(_native);
                if (model == null) return;
                _modelSetAnimProgress.Invoke(model, new object[] { Math.Max(0f, Math.Min(1f, normalizedProgress)) });
            }
            catch { }
        }

        public void SetParticleEmitter(ParticlePreset preset, bool active, Float3 localOffset, Float3 scale)
        {
            if (_particleCtor == null || _particlePresetEnum == null) return;
            WagonInstanceExtensionState ext = GetOrCreateExtensionState(_native);
            lock (ext.Sync)
            {
                if (!ext.Emitters.TryGetValue(preset, out ActiveParticleEmitterState st))
                {
                    if (!active) return;
                    try
                    {
                        object emitter = _particleCtor.Invoke(new object[] { null, 0.2f });
                        _particleOwnerField?.SetValue(emitter, _native);
                        int nativePresetOrdinal = MapParticlePresetOrdinal(preset);
                        object presetVal = Enum.ToObject(_particlePresetEnum, nativePresetOrdinal);
                        _particleSetPreset?.Invoke(emitter, new[] { presetVal });
                        st = new ActiveParticleEmitterState { NativeEmitter = emitter };
                        ext.Emitters[preset] = st;
                    }
                    catch { return; }
                }

                st.LocalOffset = localOffset;
                st.Scale = scale;
                st.Active = active;
                try
                {
                    _particleSetOffset?.Invoke(st.NativeEmitter, new object[] { new Vector3(localOffset.X, localOffset.Y, localOffset.Z) });
                    _particleSetScale?.Invoke(st.NativeEmitter, new object[] { new Vector3(scale.X, scale.Y, scale.Z) });
                    if (active) _particleStart?.Invoke(st.NativeEmitter, null);
                    else _particleStop?.Invoke(st.NativeEmitter, null);
                }
                catch { }
            }
        }

        public void EmitSteamBurst()
        {
            try { _emitSteamBurstMethod?.Invoke(_native, null); } catch { }
        }

        public AudioPlaybackHandle PlayModSound(ResourceId soundId, float volume)
        {
            if (!soundId.IsValid) throw new ArgumentException("soundId must be valid.", nameof(soundId));
            if (_session == null) return AudioPlaybackHandle.Invalid;
            return _session.Audio.Play(soundId, AudioBus.Effects, volume, false);
        }

        public void PlayVanillaSound(string vanillaSoundEventName)
        {
            if (string.IsNullOrEmpty(vanillaSoundEventName)) throw new ArgumentException("vanillaSoundEventName must be non-empty.", nameof(vanillaSoundEventName));
            ModdedEntityRuntimeBridge.PlayVanillaSound(vanillaSoundEventName, WorldPosition);
        }

        internal static void TickParticles(WagonInstanceExtensionState ext, object simContext)
        {
            if (ext == null || simContext == null || _particleUpdate == null) return;
            List<object> emitters = null;
            lock (ext.Sync)
            {
                if (ext.Emitters.Count == 0) return;
                emitters = new List<object>(ext.Emitters.Count);
                foreach (KeyValuePair<ParticlePreset, ActiveParticleEmitterState> kvp in ext.Emitters)
                {
                    emitters.Add(kvp.Value.NativeEmitter);
                }
            }
            for (int i = 0; i < emitters.Count; i++)
            {
                try { _particleUpdate.Invoke(emitters[i], new object[] { simContext, true }); } catch { }
            }
        }

        internal static void DrawParticles(WagonInstanceExtensionState ext, object grInstance)
        {
            if (ext == null || grInstance == null || _particleDraw == null) return;
            List<object> emitters = null;
            lock (ext.Sync)
            {
                if (ext.Emitters.Count == 0) return;
                emitters = new List<object>(ext.Emitters.Count);
                foreach (KeyValuePair<ParticlePreset, ActiveParticleEmitterState> kvp in ext.Emitters)
                {
                    emitters.Add(kvp.Value.NativeEmitter);
                }
            }
            for (int i = 0; i < emitters.Count; i++)
            {
                try { _particleDraw.Invoke(emitters[i], new object[] { grInstance }); } catch { }
            }
        }

        private static int MapParticlePresetOrdinal(ParticlePreset preset)
        {
            switch (preset)
            {
                case ParticlePreset.Smoke: return 0; // hG.A.BQX
                case ParticlePreset.Fire: return 1; // hG.A.BQx
                case ParticlePreset.Steam: return 2; // hG.A.BQY
                case ParticlePreset.Sparks: return 3; // hG.A.BQy
                case ParticlePreset.MiningBeam: return 4; // hG.A.BQZ
                case ParticlePreset.UnderwaterBubbles: return 5; // hG.A.BQz
                case ParticlePreset.Dust: return 6; // hG.A.BqA
                default: return 0;
            }
        }

        private static void ValidateWagonMod(WagonStat stat, ModifierOp op, float value)
        {
            if (!Enum.IsDefined(typeof(WagonStat), stat)) throw new ArgumentOutOfRangeException(nameof(stat));
            if (!Enum.IsDefined(typeof(ModifierOp), op)) throw new ArgumentOutOfRangeException(nameof(op));
            if (float.IsNaN(value) || float.IsInfinity(value)) throw new ArgumentOutOfRangeException(nameof(value));
            if ((op == ModifierOp.Multiply || op == ModifierOp.Clamp) && value < 0f) throw new ArgumentOutOfRangeException(nameof(value));
        }
    }

    /// <summary>
    /// Concrete ILocomotiveInstance wrapper over Unrailed's p.ps / Q.QL locomotive engine.
    /// </summary>
    internal sealed class GameLocomotiveWrapper : GameWagonWrapper, ILocomotiveInstance
    {
        private static MethodInfo _getOverheatEnabled;
        private static MethodInfo _setOverheatEnabled;
        private static FieldInfo _crashWarningField;
        private static MethodInfo _setCrashWarningMethod;
        private static MethodInfo _warningIsShowingMethod;

        internal static void InitializeLoco(SymbolBindingManager symbols)
        {
            Type locoEngine = symbols.ResolveType(SymbolKeys.Types.LocomotiveEngine);
            if (locoEngine != null)
            {
                _getOverheatEnabled = locoEngine.GetMethod("BJ", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                _setOverheatEnabled = locoEngine.GetMethod("D", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(bool) }, null);
            }
            Type locoBase = symbols.ResolveType(SymbolKeys.Types.LocomotiveBase);
            if (locoBase != null)
            {
                _crashWarningField = locoBase.GetField("cvo", BindingFlags.Instance | BindingFlags.NonPublic);
                _setCrashWarningMethod = locoBase.GetMethod("D", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(bool) }, null);
                if (_crashWarningField != null)
                {
                    _warningIsShowingMethod = _crashWarningField.FieldType.GetMethod("P", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                }
            }
        }

        internal GameLocomotiveWrapper(object native) : base(native) { }

        public override bool IsLocomotive => true;

        public bool IsOverheatingEnabled
        {
            get
            {
                if (_getOverheatEnabled == null || !_getOverheatEnabled.DeclaringType.IsInstanceOfType(_native)) return false;
                try { return Convert.ToBoolean(_getOverheatEnabled.Invoke(_native, null)); } catch { return false; }
            }
            set
            {
                if (_setOverheatEnabled == null || !_setOverheatEnabled.DeclaringType.IsInstanceOfType(_native)) return;
                try { _setOverheatEnabled.Invoke(_native, new object[] { value }); } catch { }
            }
        }

        public bool IsCrashWarningActive
        {
            get
            {
                if (_crashWarningField == null || !_crashWarningField.DeclaringType.IsInstanceOfType(_native)) return false;
                try
                {
                    object kv = _crashWarningField.GetValue(_native);
                    if (kv == null || ModdedEntityRuntimeBridge.IsEntityDisposed(kv)) return false;
                    return _warningIsShowingMethod != null && Convert.ToBoolean(_warningIsShowingMethod.Invoke(kv, null));
                }
                catch { return false; }
            }
            set
            {
                if (_setCrashWarningMethod == null || !_setCrashWarningMethod.DeclaringType.IsInstanceOfType(_native)) return;
                try { _setCrashWarningMethod.Invoke(_native, new object[] { value }); } catch { }
            }
        }

        public float EvaluateLocomotiveStat(LocomotiveStat stat, float baseValue)
        {
            if (!Enum.IsDefined(typeof(LocomotiveStat), stat)) throw new ArgumentOutOfRangeException(nameof(stat));
            return ModdedEntityRuntimeBridge.EvaluateLocomotiveStat(DefinitionId, stat, baseValue, Train as GameTrainWrapper);
        }
    }
}
