using System;
using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using OnRailed.Api;
using OnRailed.Api.Content;
using OnRailed.GameBridge.Symbols;

namespace OnRailed.GameBridge.Entities
{
    /// <summary>
    /// Concrete IItemStack view over vanilla or custom Unrailed item entities.
    /// </summary>
    internal sealed class GameItemStackWrapper : IItemStack
    {
        public static readonly GameItemStackWrapper Empty = new GameItemStackWrapper(null, default(ResourceId), 0);

        private static Type _commodityType;
        private static MethodInfo _commodityGetType;
        private static Type _railType;
        private static Type _dynamiteType;
        private static Type _bucketType;
        private static MethodInfo _bucketGetFilled;
        private static MethodInfo _bucketSetFilled;
        private static MethodInfo _bucketPlayUseSound;
        private static FieldInfo _childrenField;

        private readonly object _entity;
        public ResourceId ItemId { get; }
        public int Count { get; }
        public bool IsEmpty => Count <= 0 || !ItemId.IsValid;
        public bool IsWaterBucket => _entity != null && _bucketType != null && _bucketType.IsInstanceOfType(_entity);

        public bool IsWaterBucketFilled
        {
            get
            {
                if (!IsWaterBucket || _bucketGetFilled == null) return false;
                try { return Convert.ToBoolean(_bucketGetFilled.Invoke(_entity, null)); } catch { return false; }
            }
        }

        internal object NativeEntity => _entity;

        internal static void Initialize(SymbolBindingManager symbols)
        {
            if (symbols == null) return;
            _commodityType = symbols.ResolveType(SymbolKeys.Types.CommodityItem);
            if (_commodityType != null)
            {
                _commodityGetType = _commodityType.GetMethod("at", BindingFlags.Instance | BindingFlags.Public);
            }
            _railType = symbols.ResolveType(SymbolKeys.Types.RailTrack);
            _dynamiteType = symbols.ResolveType(SymbolKeys.Types.DynamiteEntity);
            _bucketType = symbols.ResolveType(SymbolKeys.Types.BucketEntity);
            if (_bucketType != null)
            {
                _bucketGetFilled = _bucketType.GetMethod("Bg", BindingFlags.Instance | BindingFlags.Public);
                _bucketSetFilled = _bucketType.GetMethod("D", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(bool) }, null);
                _bucketPlayUseSound = _bucketType.GetMethod("BH", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
            }
            Type spatialBase = symbols.ResolveType(SymbolKeys.Types.SpatialBase);
            if (spatialBase != null)
            {
                PropertyInfo dcwProp = spatialBase.GetProperty("DCw", BindingFlags.Instance | BindingFlags.Public);
                if (dcwProp == null)
                {
                    _childrenField = spatialBase.GetField("DCw", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                }
            }
        }

        private GameItemStackWrapper(object entity, ResourceId itemId, int count)
        {
            _entity = entity;
            ItemId = itemId;
            Count = count;
        }

        internal static ResourceId ClassifyItemId(object entity)
        {
            if (entity == null) return default(ResourceId);
            if (entity is IModdedEntityProxy proxy)
            {
                return proxy.DefinitionId;
            }
            if (_commodityType != null && _commodityType.IsInstanceOfType(entity) && _commodityGetType != null)
            {
                try
                {
                    int c = Convert.ToInt32(_commodityGetType.Invoke(entity, null));
                    if (c == 0) return VanillaContentIds.Wood;
                    if (c == 1) return VanillaContentIds.Iron;
                }
                catch { }
            }
            if (_railType != null && _railType.IsInstanceOfType(entity)) return VanillaContentIds.Track;
            if (_dynamiteType != null && _dynamiteType.IsInstanceOfType(entity)) return VanillaContentIds.Dynamite;
            if (_bucketType != null && _bucketType.IsInstanceOfType(entity)) return VanillaContentIds.Bucket;

            string tName = entity.GetType().Name;
            if (string.Equals(tName, "PU", StringComparison.Ordinal) || string.Equals(tName, "Pu", StringComparison.Ordinal))
                return VanillaContentIds.Axe;
            return default(ResourceId);
        }

        internal static GameItemStackWrapper Wrap(object entity)
        {
            if (entity == null) return Empty;
            ResourceId id = ClassifyItemId(entity);
            if (!id.IsValid) return Empty;

            int count = 1;
            if (ModdedEntityRuntimeBridge.GetChildrenList(entity) is IList children)
            {
                for (int i = 0; i < children.Count; i++)
                {
                    if (children[i] != null && ClassifyItemId(children[i]) == id)
                    {
                        count++;
                    }
                }
            }
            return new GameItemStackWrapper(entity, id, count);
        }

        public bool TrySetWaterBucketFilled(bool filled)
        {
            if (!IsWaterBucket || _bucketSetFilled == null) return false;
            try
            {
                _bucketSetFilled.Invoke(_entity, new object[] { filled });
                return true;
            }
            catch
            {
                return false;
            }
        }

        public bool TryConsumeWater(bool playSound = true)
        {
            if (!IsWaterBucket || !IsWaterBucketFilled) return false;
            if (!TrySetWaterBucketFilled(false)) return false;
            if (playSound && _bucketPlayUseSound != null)
            {
                try { _bucketPlayUseSound.Invoke(_entity, null); } catch { }
            }
            return true;
        }
    }

    /// <summary>
    /// Concrete IPlayer wrapper around Unrailed's P.PK player entity.
    /// </summary>
    internal sealed class GamePlayerWrapper : IPlayer
    {
        private static readonly ConditionalWeakTable<object, GamePlayerWrapper> Cache =
            new ConditionalWeakTable<object, GamePlayerWrapper>();

        private static MethodInfo _getPlayerIndexMethod;
        private static MethodInfo _getFacingMethod;
        private static MethodInfo _getHeldItemMethod;
        private static FieldInfo _botField;
        private static MethodInfo _botIsActiveMethod;
        private static MethodInfo _showIconMethod;
        private static MethodInfo _isDeadMethod;
        private static MethodInfo _killMethod;
        private static PropertyInfo _hasLocalAuthorityProp;
        private static PropertyInfo _entityIdProp;
        private static PropertyInfo _worldPosProp;

        private readonly object _native;

        internal object NativePlayer => _native;

        internal static void Initialize(SymbolBindingManager symbols)
        {
            if (symbols == null) return;
            Type playerType = symbols.ResolveType(SymbolKeys.Types.PlayerEntity);
            if (playerType != null)
            {
                _getPlayerIndexMethod = playerType.GetMethod("BF", BindingFlags.Instance | BindingFlags.Public);
                _getFacingMethod = playerType.GetMethod("BD", BindingFlags.Instance | BindingFlags.Public);
                _getHeldItemMethod = playerType.GetMethod("BK", BindingFlags.Instance | BindingFlags.Public);
                _botField = playerType.GetField("cng", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (_botField != null)
                {
                    Type t = _botField.FieldType;
                    while (t != null && _botIsActiveMethod == null)
                    {
                        _botIsActiveMethod = t.GetMethod("A", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                        t = t.BaseType;
                    }
                }
                _showIconMethod = playerType.GetMethod("A", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(string), typeof(float) }, null);
                _isDeadMethod = playerType.GetMethod("BP", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                Type trainSystemType = symbols.ResolveType(SymbolKeys.Types.TrainSystem);
                if (trainSystemType != null)
                {
                    _killMethod = playerType.GetMethod("B", BindingFlags.Instance | BindingFlags.Public, null, new[] { trainSystemType }, null);
                }
            }
            Type entityBase = symbols.ResolveType(SymbolKeys.Types.EntityBase);
            if (entityBase != null)
            {
                _entityIdProp = entityBase.GetProperty("DCT", BindingFlags.Instance | BindingFlags.Public);
                _hasLocalAuthorityProp = entityBase.GetProperty("DCP", BindingFlags.Instance | BindingFlags.Public);
            }
            Type spatialBase = symbols.ResolveType(SymbolKeys.Types.SpatialBase);
            if (spatialBase != null)
            {
                _worldPosProp = spatialBase.GetProperty("DCV", BindingFlags.Instance | BindingFlags.Public);
            }
        }

        internal static GamePlayerWrapper Wrap(object nativePlayer)
        {
            if (nativePlayer == null) return null;
            return Cache.GetValue(nativePlayer, p => new GamePlayerWrapper(p));
        }

        private GamePlayerWrapper(object native)
        {
            _native = native;
        }

        public int EntityId
        {
            get
            {
                if (_entityIdProp == null) return 0;
                try { return Convert.ToInt32(_entityIdProp.GetValue(_native, null)); } catch { return 0; }
            }
        }

        public int PlayerIndex
        {
            get
            {
                if (_getPlayerIndexMethod == null) return 0;
                try { return Convert.ToInt32(_getPlayerIndexMethod.Invoke(_native, null)); } catch { return 0; }
            }
        }

        public bool IsBot
        {
            get
            {
                if (_botField == null || _botIsActiveMethod == null) return false;
                try
                {
                    object bot = _botField.GetValue(_native);
                    if (bot == null) return false;
                    return Convert.ToBoolean(_botIsActiveMethod.Invoke(bot, null));
                }
                catch { return false; }
            }
        }

        public bool IsDead
        {
            get
            {
                if (_isDeadMethod == null) return false;
                try { return Convert.ToBoolean(_isDeadMethod.Invoke(_native, null)); } catch { return false; }
            }
        }

        internal bool HasLocalAuthority
        {
            get
            {
                if (_hasLocalAuthorityProp == null) return false;
                try { return Convert.ToBoolean(_hasLocalAuthorityProp.GetValue(_native, null)); } catch { return false; }
            }
        }

        public Float3 WorldPosition
        {
            get
            {
                if (_worldPosProp == null) return Float3.Zero;
                try
                {
                    Vector3 v = (Vector3)_worldPosProp.GetValue(_native, null);
                    return new Float3(v.X, v.Y, v.Z);
                }
                catch { return Float3.Zero; }
            }
        }

        public Float3 FacingDirection
        {
            get
            {
                if (_getFacingMethod == null) return new Float3(1f, 0f, 0f);
                try
                {
                    Vector3 v = (Vector3)_getFacingMethod.Invoke(_native, null);
                    return new Float3(v.X, v.Y, v.Z);
                }
                catch { return new Float3(1f, 0f, 0f); }
            }
        }

        internal object GetNativeHeldItem()
        {
            if (_getHeldItemMethod == null) return null;
            try
            {
                return _getHeldItemMethod.Invoke(_native, null);
            }
            catch { return null; }
        }

        public IItemStack HeldItem
        {
            get
            {
                return GameItemStackWrapper.Wrap(GetNativeHeldItem());
            }
        }

        public bool TryGiveItem(ResourceId itemId, int count)
        {
            if (!itemId.IsValid) throw new ArgumentException("itemId must be valid.", nameof(itemId));
            if (count < 1) throw new ArgumentOutOfRangeException(nameof(count), "count must be >= 1.");

            int gave = 0;
            object heldRoot = _getHeldItemMethod != null ? _getHeldItemMethod.Invoke(_native, null) : null;
            if (heldRoot != null && GameItemStackWrapper.ClassifyItemId(heldRoot) != itemId)
            {
                return false;
            }

            for (int i = 0; i < count; i++)
            {
                object spawned = GameWorldContextWrapper.InstantiateItemObject(itemId);
                if (spawned == null) break;
                object parentTarget = heldRoot ?? _native;
                if (ModdedEntityRuntimeBridge.SetParent(parentTarget, spawned))
                {
                    if (heldRoot == null) heldRoot = spawned;
                    gave++;
                }
                else
                {
                    ModdedEntityRuntimeBridge.DestroyEntity(spawned, false);
                    break;
                }
            }
            return gave > 0;
        }

        public int TryTakeHeldItem(ResourceId itemId, int maxCount)
        {
            if (!itemId.IsValid) throw new ArgumentException("itemId must be valid.", nameof(itemId));
            if (maxCount < 1) throw new ArgumentOutOfRangeException(nameof(maxCount), "maxCount must be >= 1.");

            int taken = 0;
            for (int i = 0; i < maxCount; i++)
            {
                if (_getHeldItemMethod == null) break;
                object held = _getHeldItemMethod.Invoke(_native, null);
                if (held == null || GameItemStackWrapper.ClassifyItemId(held) != itemId) break;
                object top = ModdedEntityRuntimeBridge.PopTopMatchingChild(held, itemId) ?? held;
                ModdedEntityRuntimeBridge.SetParent(null, top);
                ModdedEntityRuntimeBridge.DestroyEntity(top, false);
                taken++;
            }
            return taken;
        }

        public int TryTransferHeldToWagon(IWagonInstance targetWagon, int maxCount)
        {
            if (targetWagon == null) throw new ArgumentNullException(nameof(targetWagon));
            if (maxCount < 1) throw new ArgumentOutOfRangeException(nameof(maxCount), "maxCount must be >= 1.");
            if (!(targetWagon is GameWagonWrapper gw)) return 0;

            int moved = 0;
            for (int i = 0; i < maxCount; i++)
            {
                if (_getHeldItemMethod == null) break;
                object held = _getHeldItemMethod.Invoke(_native, null);
                if (held == null) break;
                ResourceId itemId = GameItemStackWrapper.ClassifyItemId(held);
                if (!itemId.IsValid || !gw.CanAcceptExistingNativeItem(held)) break;
                object top = ModdedEntityRuntimeBridge.PopTopMatchingChild(held, itemId) ?? held;
                bool detachedFromStack = !ReferenceEquals(top, held);
                if (gw.TryInsertExistingNativeItem(top))
                {
                    moved++;
                }
                else
                {
                    if (detachedFromStack && !ModdedEntityRuntimeBridge.SetParent(held, top))
                    {
                        ModdedEntityRuntimeBridge.DestroyEntity(top, false);
                    }
                    break;
                }
            }
            return moved;
        }

        public int TryTransferFromWagonToHand(IWagonInstance sourceWagon, ResourceId itemId, int maxCount)
        {
            if (sourceWagon == null) throw new ArgumentNullException(nameof(sourceWagon));
            if (!itemId.IsValid) throw new ArgumentException("itemId must be valid.", nameof(itemId));
            if (maxCount < 1) throw new ArgumentOutOfRangeException(nameof(maxCount), "maxCount must be >= 1.");
            if (!(sourceWagon is GameWagonWrapper gw)) return 0;

            int moved = 0;
            object heldRoot = _getHeldItemMethod != null ? _getHeldItemMethod.Invoke(_native, null) : null;
            if (heldRoot != null && GameItemStackWrapper.ClassifyItemId(heldRoot) != itemId)
            {
                return 0;
            }

            for (int i = 0; i < maxCount; i++)
            {
                object extracted = gw.TryExtractExistingNativeItem(itemId);
                if (extracted == null) break;
                object parentTarget = heldRoot ?? _native;
                if (ModdedEntityRuntimeBridge.SetParent(parentTarget, extracted))
                {
                    if (heldRoot == null) heldRoot = extracted;
                    moved++;
                }
                else
                {
                    if (!gw.TryInsertExistingNativeItem(extracted))
                    {
                        ModdedEntityRuntimeBridge.DestroyEntity(extracted, false);
                    }
                    break;
                }
            }
            return moved;
        }

        public void ShowSpeechIcon(string vanillaIconKey, float durationSeconds)
        {
            if (string.IsNullOrEmpty(vanillaIconKey)) throw new ArgumentException("vanillaIconKey must be non-empty.", nameof(vanillaIconKey));
            if (durationSeconds <= 0f || float.IsNaN(durationSeconds) || float.IsInfinity(durationSeconds))
                throw new ArgumentOutOfRangeException(nameof(durationSeconds), "durationSeconds must be positive and finite.");
            if (_showIconMethod == null) return;
            try
            {
                _showIconMethod.Invoke(_native, new object[] { vanillaIconKey, durationSeconds });
            }
            catch
            {
            }
        }

        internal bool TryKillLocalOnly()
        {
            if (_killMethod == null || IsDead) return false;
            object ts = GameWorldContextWrapper.ActiveTrainSystem;
            if (ts == null) return false;
            try
            {
                return Convert.ToBoolean(_killMethod.Invoke(_native, new[] { ts }));
            }
            catch
            {
                return false;
            }
        }

        public bool TryKill()
        {
            if (IsDead) return false;
            if (HasLocalAuthority)
            {
                return TryKillLocalOnly();
            }

            // P.PK.B(NV) is guarded by DCP (local/owner authority). Relay from host to owning peer.
            return GameWorldContextWrapper.TryRelayRemotePlayerKill(EntityId);
        }
    }
}
