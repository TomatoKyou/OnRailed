using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Reflection;
using Microsoft.Xna.Framework;
using OnRailed.Api;
using OnRailed.Api.Audio;
using OnRailed.Api.Content;
using OnRailed.GameBridge.Symbols;
using OnRailed.Runtime;
using OnRailed.Runtime.Network;
using OnRailed.Runtime.World;

namespace OnRailed.GameBridge.Entities
{
    internal sealed class GameTileInfoSnapshot : ITileInfo
    {
        public TileCoord Coord { get; }
        public Float3 WorldCenter { get; }
        public TileKind Kind { get; }
        public bool IsWalkable { get; }
        public bool IsBuildable { get; }
        public bool HasRail { get; }
        public bool HasBridge { get; }
        public int RemainingHitPoints { get; }
        public float SnowDepth { get; }
        public int SnowLayers { get; }
        public ResourceId CustomTileId { get; }

        public GameTileInfoSnapshot(
            TileCoord coord,
            Float3 worldCenter,
            TileKind kind,
            bool isWalkable,
            bool isBuildable,
            bool hasRail,
            bool hasBridge,
            int remainingHitPoints,
            float snowDepth,
            int snowLayers,
            ResourceId customTileId)
        {
            Coord = coord;
            WorldCenter = worldCenter;
            Kind = kind;
            IsWalkable = isWalkable;
            IsBuildable = isBuildable;
            HasRail = hasRail;
            HasBridge = hasBridge;
            RemainingHitPoints = remainingHitPoints;
            SnowDepth = snowDepth;
            SnowLayers = snowLayers;
            CustomTileId = customTileId;
        }
    }

    internal sealed class GameWorldEntityWrapper : IWorldEntity
    {
        private readonly object _native;

        public object NativeEntity => _native;
        public int EntityId => ModdedEntityRuntimeBridge.GetEntityId(_native);
        public WorldEntityKind Kind { get; }
        public ResourceId DefinitionId { get; }

        public Float3 WorldPosition
        {
            get { return ModdedEntityRuntimeBridge.GetEntityWorldPosition(_native); }
            set
            {
                object parent = ModdedEntityRuntimeBridge.GetParent(_native);
                if (parent != null)
                {
                    Float3 parentPos = ModdedEntityRuntimeBridge.GetEntityWorldPosition(parent);
                    ModdedEntityRuntimeBridge.SetEntityLocalPosition(_native, value - parentPos);
                }
                else
                {
                    ModdedEntityRuntimeBridge.SetEntityLocalPosition(_native, value);
                }
            }
        }

        public Float3 Velocity
        {
            get { return ModdedEntityRuntimeBridge.GetEntityVelocity(_native); }
            set { ModdedEntityRuntimeBridge.SetEntityVelocity(_native, value); }
        }

        public bool IsHeldOrStored => GameWorldContextWrapper.IsHeldOrStoredNative(_native);
        public bool IsAlive => !ModdedEntityRuntimeBridge.IsEntityDisposed(_native);
        public int HitPoints => GameWorldContextWrapper.GetCreatureHitPoints(_native);
        public bool IsDead => !IsAlive || GameWorldContextWrapper.IsCreatureDead(_native);

        public GameWorldEntityWrapper(object native, WorldEntityKind kind, ResourceId defId)
        {
            _native = native;
            Kind = kind;
            DefinitionId = defId;
        }

        public bool TryDamage(int amount = 1)
        {
            if (amount < 1) throw new ArgumentOutOfRangeException(nameof(amount), "amount must be >= 1.");
            return GameWorldContextWrapper.TryDamageCreature(_native, amount);
        }

        public bool TryKill()
        {
            return GameWorldContextWrapper.TryKillCreature(_native);
        }

        public void Destroy()
        {
            ModdedEntityRuntimeBridge.DestroyEntity(_native, false);
        }
    }

    /// <summary>
    /// Concrete IWorldContext wrapper over Unrailed's N.NV (TrainSystem) and I.Io (SimContext).
    /// Provides real tile queries/mutation, entity queries/spawning/arc-ejection/explosions, and audio.
    /// </summary>
    internal sealed class GameWorldContextWrapper : IWorldContext
    {
        private static RuntimeSession _session;
        private static Type _trainSystemType;
        private static FieldInfo _simWorldField;
        private static FieldInfo _trainsField;
        private static MethodInfo _getPlayersMethod;
        private static MethodInfo _worldToTileMethod;
        private static MethodInfo _tileToWorldMethod;
        private static MethodInfo _getTileCellMethod;
        private static MethodInfo _getTileObjectMethod;
        private static MethodInfo _getRailMethod;
        private static MethodInfo _placeOnTileMethod;
        private static MethodInfo _dropInWorldMethod;
        private static MethodInfo _placeRailMethod;
        private static MethodInfo _queryNearestEntityMethod;
        private static MethodInfo _queryTileObjectsMethod;
        private static Type _dynamicBaseType;
        private static Type _groundContainerType;
        private static Type _tileGridCoordType;
        private static ConstructorInfo _tileGridCoordCtor;
        private static FieldInfo _coordXField;
        private static FieldInfo _coordYField;
        private static PropertyInfo _walkableProp;
        private static PropertyInfo _buildableProp;
        private static PropertyInfo _snowDepthProp;
        private static MethodInfo _snowLayersMethod;
        private static Type _waterTileType;
        private static Type _bridgeType;
        private static ConstructorInfo _bridgeCtor;
        private static Type _railType;
        private static ConstructorInfo _railCtor;
        private static Type _commodityType;
        private static ConstructorInfo _commodityCtor;
        private static Type _commodityEnumType;
        private static PropertyInfo _canPickUpProp;
        private static PropertyInfo _railTrainProp;
        private static PropertyInfo _railIsPlacedProp;
        private static PropertyInfo _railLockedProp;
        private static Type _dynamiteType;
        private static ConstructorInfo _dynamiteCtor;
        private static Type _bucketType;
        private static ConstructorInfo _bucketCtor;
        private static Type _treeType;
        private static ConstructorInfo _treeCtor;
        private static MethodInfo _treeHitMethod;
        private static MethodInfo _treeBreakMethod;
        private static MethodInfo _treeSetHitsMethod;
        private static PropertyInfo _treeDepletedProp;
        private static FieldInfo _treeHitsField;
        private static Type _rockType;
        private static ConstructorInfo _rockCtor;
        private static MethodInfo _rockHitMethod;
        private static MethodInfo _rockBreakMethod;
        private static PropertyInfo _rockDepletedProp;
        private static FieldInfo _rockHitsField;
        private static ConstructorInfo _tileBreakEffectCtor;
        private static ConstructorInfo _explosionCtor;
        private static ConstructorInfo _arcLauncherCtor;
        private static FieldInfo _arcVelocityField;
        private static MethodInfo _shopGetBoltsMethod;
        private static MethodInfo _shopSetBoltsMethod;
        private static Type _shopManagerType;
        private static Type _playerType;
        private static Type _wagonBaseType;
        private static Type _creatureBaseType;
        private static Type _animalMarkerInterface;
        private static FieldInfo _creatureHpField;
        private static PropertyInfo _creatureIsDeadProp;
        private static MethodInfo _creatureSetHpMethod;
        private static MethodInfo _creatureHitOnceMethod;
        private static MethodInfo _creatureKillMethod;
        private static MethodInfo _dynamicKillMethod;
        private static ConstructorInfo _creatureHitEffectCtor;
        private static Dictionary<Type, WorldEntityKind> _creatureKindByType;
        private static PhotonMultiplayerCoordinator _subscribedCoordinator;

        private static volatile object _activeTrainSystem;
        private static volatile object _activeSimContext;

        internal static object ActiveTrainSystem => _activeTrainSystem;
        internal static object ActiveSimContext => _activeSimContext;

        private readonly object _trainSystem;

        internal static void Initialize(RuntimeSession session, SymbolBindingManager symbols)
        {
            _session = session;
            if (symbols == null) return;

            _trainSystemType = symbols.ResolveType(SymbolKeys.Types.TrainSystem);
            _dynamicBaseType = symbols.ResolveType(SymbolKeys.Types.DynamicObjectBase);
            _groundContainerType = symbols.ResolveType(SymbolKeys.Types.TileCellBase);
            _trainsField = symbols.ResolveField(SymbolKeys.Fields.TrainSystemTrains);
            _tileGridCoordType = symbols.ResolveType(SymbolKeys.Types.TileGridCoord);
            _waterTileType = symbols.ResolveType(SymbolKeys.Types.WaterTileCell);
            _bridgeType = symbols.ResolveType(SymbolKeys.Types.BridgeEntity);
            _bridgeCtor = symbols.ResolveConstructor(SymbolKeys.Methods.BridgeEntityCtor);
            _railType = symbols.ResolveType(SymbolKeys.Types.RailTrack);
            _railCtor = symbols.ResolveConstructor(SymbolKeys.Methods.RailTrackCtor);
            if (_dynamicBaseType != null)
            {
                // On n.nn (DynamicObjectBase), CanPickUp is virtual bool DcM (getter aP),
                // which o.or overrides under the obfuscated property name DcY (same virtual slot aP).
                _canPickUpProp = _dynamicBaseType.GetProperty("DcM", BindingFlags.Instance | BindingFlags.Public);
                if (_canPickUpProp == null)
                {
                    _session?.CreateLogger("GameWorldContext").Warn(
                        "Failed to resolve DynamicObjectBase.DcM (CanPickUp); non-pickable vanilla items may not be excluded from IsDroppedOnGround.");
                }
            }
            if (_railType != null)
            {
                _railTrainProp = _railType.GetProperty("DcW", BindingFlags.Instance | BindingFlags.Public);
                _railIsPlacedProp = _railType.GetProperty("Dcx", BindingFlags.Instance | BindingFlags.Public);
                _railLockedProp = _railType.GetProperty("DDa", BindingFlags.Instance | BindingFlags.Public);
            }
            _commodityType = symbols.ResolveType(SymbolKeys.Types.CommodityItem);
            _commodityCtor = symbols.ResolveConstructor(SymbolKeys.Methods.CommodityItemCtor);
            _commodityEnumType = symbols.ResolveType(SymbolKeys.Types.CommodityTypeEnum);
            _dynamiteType = symbols.ResolveType(SymbolKeys.Types.DynamiteEntity);
            _dynamiteCtor = symbols.ResolveConstructor(SymbolKeys.Methods.DynamiteEntityCtor);
            _bucketType = symbols.ResolveType(SymbolKeys.Types.BucketEntity);
            _bucketCtor = symbols.ResolveConstructor(SymbolKeys.Methods.BucketEntityCtor);
            _treeType = symbols.ResolveType(SymbolKeys.Types.TreeEntity);
            _treeCtor = symbols.ResolveConstructor(SymbolKeys.Methods.TreeEntityCtor);
            _rockType = symbols.ResolveType(SymbolKeys.Types.RockEntity);
            _rockCtor = symbols.ResolveConstructor(SymbolKeys.Methods.RockEntityCtor);
            _tileBreakEffectCtor = symbols.ResolveConstructor(SymbolKeys.Methods.TileBreakEffectCtor);
            _explosionCtor = symbols.ResolveConstructor(SymbolKeys.Methods.ExplosionEffectCtor);
            _arcLauncherCtor = symbols.ResolveConstructor(SymbolKeys.Methods.ArcLauncherEntityCtor);
            _shopManagerType = symbols.ResolveType(SymbolKeys.Types.ShopManager);

            Type simCtx = symbols.ResolveType(SymbolKeys.Types.SimContext);
            if (simCtx != null && _trainSystemType != null)
            {
                _simWorldField = simCtx.GetField("axW", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            }

            if (_trainSystemType != null)
            {
                _getPlayersMethod = _trainSystemType.GetMethod("aG", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                _worldToTileMethod = _trainSystemType.GetMethod("d", BindingFlags.Static | BindingFlags.Public, null, new[] { typeof(Vector3) }, null);
                if (_tileGridCoordType != null)
                {
                    _tileToWorldMethod = _trainSystemType.GetMethod("D", BindingFlags.Static | BindingFlags.Public, null, new[] { _tileGridCoordType }, null);
                    _getRailMethod = _trainSystemType.GetMethod("E", BindingFlags.Instance | BindingFlags.Public, null, new[] { _tileGridCoordType }, null);
                    _tileGridCoordCtor = _tileGridCoordType.GetConstructor(new[] { typeof(int), typeof(int) });
                    _coordXField = _tileGridCoordType.GetField("BGo", BindingFlags.Instance | BindingFlags.Public);
                    _coordYField = _tileGridCoordType.GetField("BGP", BindingFlags.Instance | BindingFlags.Public);
                }
                _getTileCellMethod = _trainSystemType.GetMethod("B", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(int), typeof(int) }, null);
                _getTileObjectMethod = _trainSystemType.GetMethod("a", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(int), typeof(int) }, null);
                if (_dynamicBaseType != null)
                {
                    _placeOnTileMethod = _trainSystemType.GetMethod("A", BindingFlags.Instance | BindingFlags.Public, null, new[] { _dynamicBaseType, typeof(int), typeof(int), typeof(bool) }, null);
                    Type playerType = symbols.ResolveType(SymbolKeys.Types.PlayerEntity);
                    if (playerType != null)
                    {
                        _dropInWorldMethod = _trainSystemType.GetMethod("A", BindingFlags.Instance | BindingFlags.Public, null, new[] { _dynamicBaseType, typeof(Vector3), typeof(bool), typeof(bool), playerType }, null);
                    }
                    Type funcType = typeof(Func<,>).MakeGenericType(_dynamicBaseType, typeof(bool));
                    _queryNearestEntityMethod = _trainSystemType.GetMethod("A", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(Vector3), funcType, typeof(float) }, null);
                    _queryTileObjectsMethod = _trainSystemType.GetMethod("A", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(Vector3), typeof(int), funcType }, null);
                }
                Type trainType = symbols.ResolveType(SymbolKeys.Types.TrainEntity);
                if (_railType != null && trainType != null)
                {
                    _placeRailMethod = _trainSystemType.GetMethod("A", BindingFlags.Instance | BindingFlags.Public, null, new[] { _railType, typeof(Vector3), trainType, _railType, typeof(bool) }, null);
                }
            }

            Type tileCell = symbols.ResolveType(SymbolKeys.Types.TileCellBase);
            if (tileCell != null)
            {
                _walkableProp = tileCell.GetProperty("Dca", BindingFlags.Instance | BindingFlags.Public);
                _buildableProp = tileCell.GetProperty("DcB", BindingFlags.Instance | BindingFlags.Public);
                _snowDepthProp = tileCell.GetProperty("DCY", BindingFlags.Instance | BindingFlags.Public);
                _snowLayersMethod = tileCell.GetMethod("aJ", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
            }

            if (_treeType != null)
            {
                _treeHitMethod = _treeType.GetMethod("Bi", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                _treeBreakMethod = _treeType.GetMethod("BI", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                _treeSetHitsMethod = _treeType.GetMethod("c", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(int) }, null);
                _treeDepletedProp = _treeType.GetProperty("DDE", BindingFlags.Instance | BindingFlags.Public);
                _treeHitsField = _treeType.GetField("cpz", BindingFlags.Instance | BindingFlags.NonPublic);
            }
            if (_rockType != null)
            {
                _rockHitMethod = _rockType.GetMethod("Bi", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                _rockBreakMethod = _rockType.GetMethod("D", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(bool) }, null);
                _rockDepletedProp = _rockType.GetProperty("DDc", BindingFlags.Instance | BindingFlags.Public);
                _rockHitsField = _rockType.GetField("cPy", BindingFlags.Instance | BindingFlags.NonPublic);
            }

            Type arcType = symbols.ResolveType(SymbolKeys.Types.ArcLauncherEntity);
            if (arcType != null)
            {
                _arcVelocityField = arcType.GetField("Dbk", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            }
            if (_shopManagerType != null)
            {
                _shopGetBoltsMethod = _shopManagerType.GetMethod("aR", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                _shopSetBoltsMethod = _shopManagerType.GetMethod("c", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(int) }, null);
            }

            _playerType = symbols.ResolveType(SymbolKeys.Types.PlayerEntity);
            _wagonBaseType = symbols.ResolveType(SymbolKeys.Types.WagonBase);
            _creatureBaseType = symbols.ResolveType(SymbolKeys.Types.CreatureBase);
            _animalMarkerInterface = symbols.ResolveType(SymbolKeys.Types.AnimalMarkerInterface);
            _creatureHitEffectCtor = symbols.ResolveConstructor(SymbolKeys.Methods.CreatureHitEffectCtor);

            if (_dynamicBaseType != null && _trainSystemType != null)
            {
                _dynamicKillMethod = _dynamicBaseType.GetMethod("B", BindingFlags.Instance | BindingFlags.Public, null, new[] { _trainSystemType }, null);
            }
            if (_creatureBaseType != null)
            {
                _creatureHpField = _creatureBaseType.GetField("cOu", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                _creatureIsDeadProp = _creatureBaseType.GetProperty("DDb", BindingFlags.Instance | BindingFlags.Public);
                _creatureSetHpMethod = _creatureBaseType.GetMethod("c", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null, new[] { typeof(int) }, null);
                _creatureHitOnceMethod = _creatureBaseType.GetMethod("aZ", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                if (_trainSystemType != null)
                {
                    _creatureKillMethod = _creatureBaseType.GetMethod("B", BindingFlags.Instance | BindingFlags.Public, null, new[] { _trainSystemType }, null);
                }
            }

            _creatureKindByType = BuildCreatureKindMap(symbols);

            if (_subscribedCoordinator != null)
            {
                _subscribedCoordinator.RemotePlayerKillRequested -= HandleRemotePlayerKillRequested;
                _subscribedCoordinator = null;
            }
            if (_session != null && _session.Multiplayer != null)
            {
                _subscribedCoordinator = _session.Multiplayer;
                _subscribedCoordinator.RemotePlayerKillRequested += HandleRemotePlayerKillRequested;
            }
        }

        private static Dictionary<Type, WorldEntityKind> BuildCreatureKindMap(SymbolBindingManager symbols)
        {
            var map = new Dictionary<Type, WorldEntityKind>();
            void AddKey(string key, WorldEntityKind kind)
            {
                Type t = symbols.ResolveType(key);
                if (t != null) map[t] = kind;
            }

            AddKey(SymbolKeys.Types.CreatureEnemyCreep, WorldEntityKind.Enemy);
            AddKey(SymbolKeys.Types.CreatureEnemyGhost1, WorldEntityKind.Enemy);
            AddKey(SymbolKeys.Types.CreatureEnemyGhost2, WorldEntityKind.Enemy);
            AddKey(SymbolKeys.Types.CreatureEnemyBandit, WorldEntityKind.Enemy);
            AddKey(SymbolKeys.Types.CreatureEnemyBlob, WorldEntityKind.Enemy);
            AddKey(SymbolKeys.Types.CreatureEnemyYeti, WorldEntityKind.Enemy);

            AddKey(SymbolKeys.Types.CreatureNpcSheriff, WorldEntityKind.Npc);
            AddKey(SymbolKeys.Types.CreatureNpcShopRobot, WorldEntityKind.Npc);
            AddKey(SymbolKeys.Types.CreatureNpcSupplyPlane, WorldEntityKind.Npc);

            AddKey(SymbolKeys.Types.CreatureAnimalGoatSheep, WorldEntityKind.Animal);
            AddKey(SymbolKeys.Types.CreatureAnimalSheep, WorldEntityKind.Animal);
            AddKey(SymbolKeys.Types.CreatureAnimalSquirrel, WorldEntityKind.Animal);
            return map;
        }

        internal static bool TryRelayRemotePlayerKill(int playerEntityId)
        {
            if (playerEntityId == 0 || _session == null || _session.Multiplayer == null) return false;
            return _session.Multiplayer.BroadcastPlayerKillRequest(playerEntityId);
        }

        private static void HandleRemotePlayerKillRequested(int playerEntityId)
        {
            if (playerEntityId == 0 || _activeTrainSystem == null) return;
            IReadOnlyList<IPlayer> players = Current().Players;
            for (int i = 0; i < players.Count; i++)
            {
                if (players[i] is GamePlayerWrapper pw && pw.EntityId == playerEntityId)
                {
                    if (pw.HasLocalAuthority)
                    {
                        pw.TryKillLocalOnly();
                    }
                    break;
                }
            }
        }

        internal static int GetCreatureHitPoints(object native)
        {
            if (native == null || _creatureBaseType == null || _creatureHpField == null) return -1;
            if (!_creatureBaseType.IsInstanceOfType(native)) return -1;
            try { return Convert.ToInt32(_creatureHpField.GetValue(native)); } catch { return -1; }
        }

        internal static bool IsCreatureDead(object native)
        {
            if (native == null) return true;
            if (ModdedEntityRuntimeBridge.IsEntityDisposed(native)) return true;
            if (_creatureBaseType != null && _creatureBaseType.IsInstanceOfType(native))
            {
                if (_creatureIsDeadProp != null)
                {
                    try { return Convert.ToBoolean(_creatureIsDeadProp.GetValue(native, null)); } catch { }
                }
                if (_creatureHpField != null)
                {
                    try { return Convert.ToInt32(_creatureHpField.GetValue(native)) <= 0; } catch { }
                }
            }
            return false;
        }

        internal static bool TryDamageCreature(object native, int amount)
        {
            if (native == null || amount < 1 || IsCreatureDead(native)) return false;
            if (_creatureBaseType == null || !_creatureBaseType.IsInstanceOfType(native)) return false;
            try
            {
                // Prefer direct HP setter c(int) so amount == 1 and amount > 1 behave symmetrically
                // (immediate HP update, debris, sfx_enemy_debris, and Lq cOo MP sync).
                if (_creatureHpField != null && _creatureSetHpMethod != null)
                {
                    int currentHp = Convert.ToInt32(_creatureHpField.GetValue(native));
                    int nextHp = Math.Max(0, currentHp - amount);
                    _creatureSetHpMethod.Invoke(native, new object[] { nextHp });
                    if (nextHp <= 0 && _creatureKillMethod != null && _activeTrainSystem != null)
                    {
                        _creatureKillMethod.Invoke(native, new[] { _activeTrainSystem });
                    }
                    return true;
                }

                // Fallback: single-hit native replicated effect (executes on next tick)
                if (amount == 1 && _creatureHitEffectCtor != null && _activeTrainSystem != null)
                {
                    object fx = _creatureHitEffectCtor.Invoke(new object[] { native, null });
                    ModdedEntityRuntimeBridge.AddEntityChild(_activeTrainSystem, fx);
                    return true;
                }

                if (_creatureHitOnceMethod != null)
                {
                    for (int i = 0; i < amount && !IsCreatureDead(native); i++)
                    {
                        _creatureHitOnceMethod.Invoke(native, null);
                    }
                    return true;
                }
            }
            catch { }
            return false;
        }

        internal static bool TryKillCreature(object native)
        {
            if (native == null || IsCreatureDead(native)) return false;
            try
            {
                if (_creatureBaseType != null && _creatureBaseType.IsInstanceOfType(native))
                {
                    // Trigger native debris, sfx_enemy_debris, and Lq cOo sync before instant disposal
                    if (_creatureSetHpMethod != null)
                    {
                        _creatureSetHpMethod.Invoke(native, new object[] { 0 });
                    }
                    if (_creatureKillMethod != null && _activeTrainSystem != null)
                    {
                        return Convert.ToBoolean(_creatureKillMethod.Invoke(native, new[] { _activeTrainSystem }));
                    }
                    ModdedEntityRuntimeBridge.DestroyEntity(native, false);
                    return true;
                }

                // Ambient HF animals (e.g. o.oH Bird/Fish/UFO) derive from n.nn and override B(NV)
                if (_animalMarkerInterface != null && _animalMarkerInterface.IsInstanceOfType(native) &&
                    _dynamicKillMethod != null && _activeTrainSystem != null)
                {
                    return Convert.ToBoolean(_dynamicKillMethod.Invoke(native, new[] { _activeTrainSystem }));
                }
            }
            catch { }
            return false;
        }

        internal static void ClearActiveContext()
        {
            _activeTrainSystem = null;
            _activeSimContext = null;
        }

        internal static void SetActiveTrainSystem(object trainSystem)
        {
            if (trainSystem != null && _trainSystemType != null && _trainSystemType.IsInstanceOfType(trainSystem))
            {
                _activeTrainSystem = trainSystem;
            }
        }

        internal static GameWorldContextWrapper TryFromSessionLoaderWorld(object sessionWorld)
        {
            if (sessionWorld == null || _trainSystemType == null) return null;
            object found = ExtractTrainSystemRecursive(sessionWorld, depth: 0, new HashSet<object>());
            if (found != null)
            {
                _activeTrainSystem = found;
                return new GameWorldContextWrapper(found);
            }
            return null;
        }

        private static object ExtractTrainSystemRecursive(object node, int depth, HashSet<object> visited)
        {
            if (node == null || depth > 2 || !visited.Add(node)) return null;
            if (_trainSystemType.IsInstanceOfType(node)) return node;
            if (node is string) return null;

            Type t = node.GetType();
            if (t.IsPrimitive || t.IsEnum || t.IsValueType) return null;

            if (node is IEnumerable enumerable)
            {
                foreach (object item in enumerable)
                {
                    object r = ExtractTrainSystemRecursive(item, depth + 1, visited);
                    if (r != null) return r;
                }
                return null;
            }

            if (depth >= 2) return null;

            // Prefer j.jh::A() root-entity enumerable when present
            MethodInfo enumMethod = t.GetMethod("A", BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
            if (enumMethod != null && typeof(IEnumerable).IsAssignableFrom(enumMethod.ReturnType))
            {
                try
                {
                    if (enumMethod.Invoke(node, null) is IEnumerable rootItems)
                    {
                        foreach (object item in rootItems)
                        {
                            object r = ExtractTrainSystemRecursive(item, depth + 1, visited);
                            if (r != null) return r;
                        }
                    }
                }
                catch { }
            }

            foreach (FieldInfo f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (f.FieldType.IsPrimitive || f.FieldType.IsEnum || f.FieldType.IsValueType || f.FieldType == typeof(string))
                    continue;
                if (!_trainSystemType.IsAssignableFrom(f.FieldType) && !typeof(IEnumerable).IsAssignableFrom(f.FieldType))
                    continue;
                try
                {
                    object val = f.GetValue(node);
                    object r = ExtractTrainSystemRecursive(val, depth + 1, visited);
                    if (r != null) return r;
                }
                catch { }
            }
            return null;
        }

        internal static void UpdateActiveContext(object simContext)
        {
            if (simContext == null) return;
            _activeSimContext = simContext;
            if (_simWorldField != null)
            {
                try
                {
                    object ts = _simWorldField.GetValue(simContext);
                    if (ts != null) _activeTrainSystem = ts;
                }
                catch { }
            }
        }

        internal static GameWorldContextWrapper FromSimContext(object simContext)
        {
            UpdateActiveContext(simContext);
            return new GameWorldContextWrapper(_activeTrainSystem);
        }

        internal static GameWorldContextWrapper Current()
        {
            return new GameWorldContextWrapper(_activeTrainSystem);
        }

        internal GameWorldContextWrapper(object trainSystem)
        {
            _trainSystem = trainSystem;
        }

        public bool IsHostAuthority => ModdedEntityRuntimeBridge.IsHostAuthority(_trainSystem);

        public IReadOnlyList<ITrain> Trains
        {
            get
            {
                var list = new List<ITrain>();
                if (_trainSystem == null || _trainsField == null) return new ReadOnlyCollection<ITrain>(list);
                try
                {
                    if (_trainsField.GetValue(_trainSystem) is IList raw)
                    {
                        for (int i = 0; i < raw.Count; i++)
                        {
                            if (raw[i] != null) list.Add(GameTrainWrapper.Wrap(raw[i]));
                        }
                    }
                }
                catch { }
                return new ReadOnlyCollection<ITrain>(list);
            }
        }

        public IReadOnlyList<IPlayer> Players
        {
            get
            {
                var list = new List<IPlayer>();
                if (_trainSystem == null || _getPlayersMethod == null) return new ReadOnlyCollection<IPlayer>(list);
                try
                {
                    if (_getPlayersMethod.Invoke(_trainSystem, null) is IList raw)
                    {
                        for (int i = 0; i < raw.Count; i++)
                        {
                            if (raw[i] != null) list.Add(GamePlayerWrapper.Wrap(raw[i]));
                        }
                    }
                }
                catch { }
                return new ReadOnlyCollection<IPlayer>(list);
            }
        }

        public int ShopBolts
        {
            get
            {
                object shop = FindActiveShopManager();
                if (shop == null || _shopGetBoltsMethod == null) return 0;
                try { return Convert.ToInt32(_shopGetBoltsMethod.Invoke(shop, null)); } catch { return 0; }
            }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(value), "ShopBolts must be >= 0.");
                object shop = FindActiveShopManager();
                if (shop == null || _shopSetBoltsMethod == null) return;
                try { _shopSetBoltsMethod.Invoke(shop, new object[] { value }); } catch { }
            }
        }

        private object FindActiveShopManager()
        {
            if (_trainSystem == null || _shopManagerType == null) return null;
            IList children = ModdedEntityRuntimeBridge.GetChildrenList(_trainSystem);
            if (children == null) return null;
            for (int i = children.Count - 1; i >= 0; i--)
            {
                if (children[i] != null && _shopManagerType.IsInstanceOfType(children[i])) return children[i];
            }
            return null;
        }

        public TileCoord WorldToTile(Float3 worldPosition)
        {
            if (_worldToTileMethod != null && _coordXField != null && _coordYField != null)
            {
                try
                {
                    object kf = _worldToTileMethod.Invoke(null, new object[] { new Vector3(worldPosition.X, worldPosition.Y, worldPosition.Z) });
                    return new TileCoord(Convert.ToInt32(_coordXField.GetValue(kf)), Convert.ToInt32(_coordYField.GetValue(kf)));
                }
                catch { }
            }
            return new TileCoord((int)Math.Floor(worldPosition.X + 0.5f), (int)Math.Floor(worldPosition.Y + 0.5f));
        }

        public Float3 TileToWorldCenter(TileCoord coord)
        {
            if (_tileToWorldMethod != null && _tileGridCoordCtor != null)
            {
                try
                {
                    object kf = _tileGridCoordCtor.Invoke(new object[] { coord.X, coord.Y });
                    Vector3 v = (Vector3)_tileToWorldMethod.Invoke(null, new[] { kf });
                    return new Float3(v.X, v.Y, v.Z);
                }
                catch { }
            }
            return new Float3(coord.X, coord.Y, 0f);
        }

        public ITileInfo GetTile(int x, int y) => GetTile(new TileCoord(x, y));

        public ITileInfo GetTile(TileCoord coord)
        {
            Float3 center = TileToWorldCenter(coord);
            if (_trainSystem == null || _getTileCellMethod == null)
            {
                return new GameTileInfoSnapshot(coord, center, TileKind.EmptyGround, false, false, false, false, 0, 0f, 0, default(ResourceId));
            }

            object cell = null;
            object obj = null;
            object rail = null;
            try
            {
                cell = _getTileCellMethod.Invoke(_trainSystem, new object[] { coord.X, coord.Y });
                obj = _getTileObjectMethod?.Invoke(_trainSystem, new object[] { coord.X, coord.Y });
                if (_getRailMethod != null && _tileGridCoordCtor != null)
                {
                    rail = _getRailMethod.Invoke(_trainSystem, new[] { _tileGridCoordCtor.Invoke(new object[] { coord.X, coord.Y }) });
                }
            }
            catch { }

            bool walkable = cell != null && _walkableProp != null && SafeBool(_walkableProp.GetValue(cell, null));
            bool buildable = cell != null && _buildableProp != null && SafeBool(_buildableProp.GetValue(cell, null));
            float snow = cell != null && _snowDepthProp != null ? SafeFloat(_snowDepthProp.GetValue(cell, null)) : 0f;
            int snowLayers = 0;
            if (cell != null)
            {
                if (_snowLayersMethod != null)
                {
                    try { snowLayers = Math.Max(0, Convert.ToInt32(_snowLayersMethod.Invoke(cell, null))); } catch { snowLayers = 0; }
                }
                else if (snow > 0f)
                {
                    snowLayers = (int)Math.Round(snow / 0.14f);
                }
            }
            bool hasBridge = obj != null && _bridgeType != null && _bridgeType.IsInstanceOfType(obj);
            bool hasRail = rail != null;
            ResourceId customTileId = default(ResourceId);
            int hp = 0;
            TileKind kind = TileKind.EmptyGround;

            if (obj is IModdedEntityProxy proxy && proxy.Category == OnRailed.Runtime.Network.ReplicableEntityCategory.Tile)
            {
                kind = TileKind.CustomTile;
                customTileId = proxy.DefinitionId;
            }
            else if (obj != null && _treeType != null && _treeType.IsInstanceOfType(obj))
            {
                bool depleted = _treeDepletedProp != null && SafeBool(_treeDepletedProp.GetValue(obj, null));
                kind = depleted ? TileKind.EmptyGround : TileKind.Tree;
                int hitsTaken = _treeHitsField != null ? SafeInt(_treeHitsField.GetValue(obj)) : 0;
                hp = depleted ? 0 : Math.Max(1, 3 - hitsTaken);
            }
            else if (obj != null && _rockType != null && _rockType.IsInstanceOfType(obj))
            {
                bool depleted = _rockDepletedProp != null && SafeBool(_rockDepletedProp.GetValue(obj, null));
                kind = depleted ? TileKind.EmptyGround : TileKind.Rock;
                int hitsTaken = _rockHitsField != null ? SafeInt(_rockHitsField.GetValue(obj)) : 0;
                hp = depleted ? 0 : Math.Max(1, 3 - hitsTaken);
            }
            else if (hasBridge) kind = TileKind.Bridge;
            else if (hasRail) kind = TileKind.Rail;
            else if (cell != null && _waterTileType != null && _waterTileType.IsInstanceOfType(cell)) kind = TileKind.Water;
            else if (obj != null) kind = TileKind.Obstacle;

            return new GameTileInfoSnapshot(coord, center, kind, walkable, buildable, hasRail, hasBridge, hp, snow, snowLayers, customTileId);
        }

        public IReadOnlyList<ITileInfo> QueryTilesInRadius(Float3 center, float radius)
        {
            if (float.IsNaN(radius) || float.IsInfinity(radius) || radius < 0f)
                throw new ArgumentOutOfRangeException(nameof(radius));

            var results = new List<ITileInfo>();
            TileCoord c = WorldToTile(center);
            int r = (int)Math.Ceiling(radius);
            float rSq = radius * radius;
            for (int dx = -r; dx <= r; dx++)
            {
                for (int dy = -r; dy <= r; dy++)
                {
                    var tc = new TileCoord(c.X + dx, c.Y + dy);
                    Float3 tcWorld = TileToWorldCenter(tc);
                    float ddx = tcWorld.X - center.X;
                    float ddy = tcWorld.Y - center.Y;
                    if (ddx * ddx + ddy * ddy <= rSq)
                    {
                        results.Add(GetTile(tc));
                    }
                }
            }
            return new ReadOnlyCollection<ITileInfo>(results);
        }

        public IReadOnlyList<ITileInfo> QueryTilesAroundWagon(IWagonInstance wagon, float radius)
        {
            if (wagon == null) throw new ArgumentNullException(nameof(wagon));
            return QueryTilesInRadius(wagon.WorldPosition, radius);
        }

        public bool DamageResourceTile(TileCoord coord, int hitAmount)
        {
            if (hitAmount < 1) throw new ArgumentOutOfRangeException(nameof(hitAmount));
            if (_trainSystem == null || _getTileObjectMethod == null) return false;
            try
            {
                object obj = _getTileObjectMethod.Invoke(_trainSystem, new object[] { coord.X, coord.Y });
                if (obj == null) return false;
                if (_treeType != null && _treeType.IsInstanceOfType(obj) && _treeHitMethod != null)
                {
                    if (_treeDepletedProp != null && SafeBool(_treeDepletedProp.GetValue(obj, null))) return false;
                    for (int i = 0; i < hitAmount; i++)
                    {
                        _treeHitMethod.Invoke(obj, null);
                        if (_treeDepletedProp != null && SafeBool(_treeDepletedProp.GetValue(obj, null))) break;
                    }
                    return true;
                }
                if (_rockType != null && _rockType.IsInstanceOfType(obj) && _rockHitMethod != null)
                {
                    if (_rockDepletedProp != null && SafeBool(_rockDepletedProp.GetValue(obj, null))) return false;
                    for (int i = 0; i < hitAmount; i++)
                    {
                        _rockHitMethod.Invoke(obj, null);
                        if (_rockDepletedProp != null && SafeBool(_rockDepletedProp.GetValue(obj, null))) break;
                    }
                    return true;
                }
            }
            catch { }
            return false;
        }

        public bool HarvestResourceTileImmediate(TileCoord coord, bool spawnDrop)
        {
            if (_trainSystem == null || _getTileObjectMethod == null) return false;
            try
            {
                object obj = _getTileObjectMethod.Invoke(_trainSystem, new object[] { coord.X, coord.Y });
                if (obj == null) return false;
                if (_treeType != null && _treeType.IsInstanceOfType(obj))
                {
                    if (_treeDepletedProp != null && SafeBool(_treeDepletedProp.GetValue(obj, null))) return false;
                    // PS.BI() already spawns wood natively when called; avoid double-drops.
                    // When spawnDrop == false, mirror BI() without creating the wood item: clear tile occupant,
                    // update hits/debris/SFX/sync via c(int), then dispose.
                    if (spawnDrop)
                    {
                        _treeBreakMethod?.Invoke(obj, null);
                    }
                    else
                    {
                        // PS.c(int) spawns (P_0 - cpz) debris particles; keep delta small (matching vanilla 4-hit tree)
                        // and invoke before clearing the tile occupant.
                        if (_treeSetHitsMethod != null)
                        {
                            try
                            {
                                int currentHits = _treeHitsField != null ? Convert.ToInt32(_treeHitsField.GetValue(obj)) : 0;
                                int targetHits = Math.Max(currentHits + 1, 4);
                                _treeSetHitsMethod.Invoke(obj, new object[] { targetHits });
                            }
                            catch { }
                        }
                        ClearTileOccupantForEntity(obj);
                        ModdedEntityRuntimeBridge.DestroyEntity(obj, true);
                    }
                    return true;
                }
                if (_rockType != null && _rockType.IsInstanceOfType(obj))
                {
                    if (_rockDepletedProp != null && SafeBool(_rockDepletedProp.GetValue(obj, null))) return false;
                    // PO.D(bool spawnDrop) already spawns iron when spawnDrop == true; avoid double-drops
                    _rockBreakMethod?.Invoke(obj, new object[] { spawnDrop });
                    return true;
                }
            }
            catch { }
            return false;
        }

        public int MineResourcesInRadius(Float3 center, float radius, int hitAmount)
        {
            if (hitAmount < 1) throw new ArgumentOutOfRangeException(nameof(hitAmount));
            IReadOnlyList<ITileInfo> tiles = QueryTilesInRadius(center, radius);
            int hit = 0;
            for (int i = 0; i < tiles.Count; i++)
            {
                if (tiles[i].Kind == TileKind.Tree || tiles[i].Kind == TileKind.Rock)
                {
                    if (DamageResourceTile(tiles[i].Coord, hitAmount)) hit++;
                }
            }
            return hit;
        }

        private static void ClearTileOccupantForEntity(object entity)
        {
            if (entity == null || _dynamicBaseType == null) return;
            object parent = ModdedEntityRuntimeBridge.GetParent(entity);
            if (parent == null) return;
            try
            {
                MethodInfo clearMethod = parent.GetType().GetMethod("a", BindingFlags.Instance | BindingFlags.Public, null, new[] { _dynamicBaseType }, null);
                clearMethod?.Invoke(parent, new object[] { null });
            }
            catch { }
        }

        public bool ClearSnowAt(TileCoord coord) => ClearSnowAt(coord, clearAllLayers: false);

        public bool ClearSnowAt(TileCoord coord, bool clearAllLayers)
        {
            if (_trainSystem == null || _tileBreakEffectCtor == null || _tileGridCoordCtor == null) return false;
            ITileInfo tile = GetTile(coord);
            if (tile.SnowLayers <= 0 && tile.SnowDepth <= 0f) return false;
            try
            {
                object kf = _tileGridCoordCtor.Invoke(new object[] { coord.X, coord.Y });
                object fx = _tileBreakEffectCtor.Invoke(new object[] { kf, clearAllLayers });
                ModdedEntityRuntimeBridge.AddEntityChild(_trainSystem, fx);
                return true;
            }
            catch { return false; }
        }

        public IReadOnlyList<ITileInfo> QueryTilesAlongSegment(Float3 start, Float3 end, float width = 0f)
        {
            List<TileCoord> coords = SegmentQueryGeometry.GetTilesAlongSegment(start, end, width);
            var results = new List<ITileInfo>(coords.Count);
            for (int i = 0; i < coords.Count; i++)
            {
                results.Add(GetTile(coords[i]));
            }
            return new ReadOnlyCollection<ITileInfo>(results);
        }

        public IReadOnlyList<IWorldEntity> QueryEntitiesAlongSegment(Float3 start, Float3 end, float halfWidth, WorldEntityKind? kindFilter = null)
        {
            if (float.IsNaN(halfWidth) || float.IsInfinity(halfWidth) || halfWidth < 0f)
                throw new ArgumentOutOfRangeException(nameof(halfWidth), "halfWidth must be finite and >= 0.");

            var midpoint = new Float3((start.X + end.X) * 0.5f, (start.Y + end.Y) * 0.5f, (start.Z + end.Z) * 0.5f);
            float halfLen = Float3.Distance(start, end) * 0.5f;
            float queryRadius = halfLen + halfWidth + 1f;

            IReadOnlyList<IWorldEntity> candidates = QueryEntitiesInRadius(midpoint, queryRadius);
            var matched = new List<KeyValuePair<float, IWorldEntity>>();
            for (int i = 0; i < candidates.Count; i++)
            {
                IWorldEntity ent = candidates[i];
                if (kindFilter.HasValue && ent.Kind != kindFilter.Value) continue;
                float dist = SegmentQueryGeometry.DistancePointToSegment2D(start, end, ent.WorldPosition, out float t);
                if (dist <= halfWidth)
                {
                    matched.Add(new KeyValuePair<float, IWorldEntity>(t, ent));
                }
            }

            matched.Sort((a, b) => a.Key.CompareTo(b.Key));
            var results = new List<IWorldEntity>(matched.Count);
            for (int i = 0; i < matched.Count; i++) results.Add(matched[i].Value);
            return new ReadOnlyCollection<IWorldEntity>(results);
        }

        public IReadOnlyList<IPlayer> QueryPlayersAlongSegment(Float3 start, Float3 end, float halfWidth)
        {
            if (float.IsNaN(halfWidth) || float.IsInfinity(halfWidth) || halfWidth < 0f)
                throw new ArgumentOutOfRangeException(nameof(halfWidth), "halfWidth must be finite and >= 0.");

            IReadOnlyList<IPlayer> allPlayers = Players;
            var matched = new List<KeyValuePair<float, IPlayer>>();
            for (int i = 0; i < allPlayers.Count; i++)
            {
                IPlayer p = allPlayers[i];
                float dist = SegmentQueryGeometry.DistancePointToSegment2D(start, end, p.WorldPosition, out float t);
                if (dist <= halfWidth)
                {
                    matched.Add(new KeyValuePair<float, IPlayer>(t, p));
                }
            }

            matched.Sort((a, b) => a.Key.CompareTo(b.Key));
            var results = new List<IPlayer>(matched.Count);
            for (int i = 0; i < matched.Count; i++) results.Add(matched[i].Value);
            return new ReadOnlyCollection<IPlayer>(results);
        }

        public bool TryPlaceRail(TileCoord coord, ITrain connectToTrain)
        {
            if (_trainSystem == null || _railCtor == null || _placeRailMethod == null) return false;
            try
            {
                object rail = _railCtor.Invoke(null);
                Float3 wp = TileToWorldCenter(coord);
                object nativeTrain = (connectToTrain as GameTrainWrapper)?.NativeTrain;
                return Convert.ToBoolean(_placeRailMethod.Invoke(_trainSystem, new object[] { rail, new Vector3(wp.X, wp.Y, wp.Z), nativeTrain, null, false }));
            }
            catch { return false; }
        }

        public bool TryPlaceBridge(TileCoord coord)
        {
            if (_trainSystem == null || _bridgeCtor == null || _placeOnTileMethod == null) return false;
            ITileInfo tile = GetTile(coord);
            if (tile.Kind != TileKind.Water || tile.HasBridge || tile.HasRail) return false;
            try
            {
                object bridge = _bridgeCtor.Invoke(new object[] { true });
                return Convert.ToBoolean(_placeOnTileMethod.Invoke(_trainSystem, new object[] { bridge, coord.X, coord.Y, true }));
            }
            catch { return false; }
        }

        public bool TrySpawnResourceTile(TileCoord coord, TileKind resourceKind)
        {
            if (_trainSystem == null || _placeOnTileMethod == null) return false;
            object tileObj = null;
            if (resourceKind == TileKind.Tree && _treeCtor != null) tileObj = _treeCtor.Invoke(null);
            else if (resourceKind == TileKind.Rock && _rockCtor != null) tileObj = _rockCtor.Invoke(null);
            if (tileObj == null) return false;
            try
            {
                return Convert.ToBoolean(_placeOnTileMethod.Invoke(_trainSystem, new object[] { tileObj, coord.X, coord.Y, true }));
            }
            catch { return false; }
        }

        public bool TryPlaceCustomTile(TileCoord coord, ResourceId customTileId)
        {
            if (!customTileId.IsValid) throw new ArgumentException("customTileId must be valid.", nameof(customTileId));
            if (_trainSystem == null || _placeOnTileMethod == null) return false;
            object tileObj = ModdedEntityRuntimeBridge.CreateCustomEntity(customTileId);
            if (tileObj == null) return false;
            try
            {
                return Convert.ToBoolean(_placeOnTileMethod.Invoke(_trainSystem, new object[] { tileObj, coord.X, coord.Y, true }));
            }
            catch { return false; }
        }

        public bool SetTilePassability(TileCoord coord, bool walkable, bool buildable)
        {
            if (_trainSystem == null || _getTileCellMethod == null) return false;
            try
            {
                object cell = _getTileCellMethod.Invoke(_trainSystem, new object[] { coord.X, coord.Y });
                if (cell == null) return false;
                bool updated = false;
                if (_walkableProp != null && _walkableProp.CanWrite)
                {
                    _walkableProp.SetValue(cell, walkable, null);
                    updated = true;
                }
                if (_buildableProp != null && _buildableProp.CanWrite)
                {
                    _buildableProp.SetValue(cell, buildable, null);
                    updated = true;
                }
                return updated;
            }
            catch { return false; }
        }

        public IReadOnlyList<IWorldEntity> QueryEntitiesInRadius(Float3 center, float radius)
        {
            return QueryEntitiesFiltered(center, radius, scanPhysicsActors: true, scanTileObjects: true, filter: null);
        }

        internal static bool IsHeldOrStoredNative(object native)
        {
            if (native == null) return false;
            object parent = ModdedEntityRuntimeBridge.GetParent(native);
            if (parent == null) return false;
            return _groundContainerType == null || !_groundContainerType.IsInstanceOfType(parent);
        }

        internal static bool IsDroppedOnGround(object native)
        {
            if (native == null) return false;
            if (IsHeldOrStoredNative(native)) return false;

            // Never treat placed/connected/station rails (o.or and subclasses like PQ) as loose dropped items.
            if (_railType != null && _railType.IsInstanceOfType(native))
            {
                if (native.GetType() != _railType) return false;
                try
                {
                    if (_railTrainProp != null && _railTrainProp.GetValue(native, null) != null) return false;
                    if (_railIsPlacedProp != null && Convert.ToBoolean(_railIsPlacedProp.GetValue(native, null))) return false;
                    if (_railLockedProp != null && Convert.ToBoolean(_railLockedProp.GetValue(native, null))) return false;
                }
                catch { return false; }
            }

            // Respect native CanPickUp (n.nn::DcM, overridden by o.or::DcY) on vanilla entities so placed tracks,
            // lit dynamite, or locked objects are excluded. Custom mod items default DcM=false on n.nn, so skip for proxies.
            if (_canPickUpProp != null && !(native is IModdedEntityProxy))
            {
                try
                {
                    if (!Convert.ToBoolean(_canPickUpProp.GetValue(native, null))) return false;
                }
                catch { return false; }
            }

            return true;
        }

        public IReadOnlyList<IWorldEntity> QueryDroppedItemsInRadius(Float3 center, float radius)
        {
            HashSet<object> excluded = CollectHeldOrStoredNativeItems();
            return QueryEntitiesFiltered(center, radius, scanPhysicsActors: false, scanTileObjects: true, (kind, native) =>
                kind == WorldEntityKind.DroppedItem &&
                IsDroppedOnGround(native) &&
                !excluded.Contains(native));
        }

        public IReadOnlyList<IWorldEntity> QueryAnimalsInRadius(Float3 center, float radius)
        {
            return QueryEntitiesFiltered(center, radius, scanPhysicsActors: true, scanTileObjects: false, (kind, _) => kind == WorldEntityKind.Animal);
        }

        public IReadOnlyList<IWorldEntity> QueryEnemiesInRadius(Float3 center, float radius)
        {
            return QueryEntitiesFiltered(center, radius, scanPhysicsActors: true, scanTileObjects: false, (kind, _) => kind == WorldEntityKind.Enemy);
        }

        public IReadOnlyList<IPlayer> QueryPlayersInRadius(Float3 center, float radius)
        {
            if (float.IsNaN(radius) || float.IsInfinity(radius) || radius < 0f)
                throw new ArgumentOutOfRangeException(nameof(radius));

            var results = new List<IPlayer>();
            IReadOnlyList<IPlayer> all = Players;
            float rSq = radius * radius;
            for (int i = 0; i < all.Count; i++)
            {
                Float3 p = all[i].WorldPosition;
                float dx = p.X - center.X;
                float dy = p.Y - center.Y;
                if (dx * dx + dy * dy <= rSq) results.Add(all[i]);
            }
            return new ReadOnlyCollection<IPlayer>(results);
        }

        private IReadOnlyList<IWorldEntity> QueryEntitiesFiltered(Float3 center, float radius, bool scanPhysicsActors, bool scanTileObjects, Func<WorldEntityKind, object, bool> filter)
        {
            if (float.IsNaN(radius) || float.IsInfinity(radius) || radius < 0f)
                throw new ArgumentOutOfRangeException(nameof(radius));

            var results = new List<IWorldEntity>();
            bool canPhysics = scanPhysicsActors && _queryNearestEntityMethod != null;
            bool canTiles = scanTileObjects && _queryTileObjectsMethod != null;
            if (_trainSystem == null || (!canPhysics && !canTiles) || _dynamicBaseType == null)
            {
                return new ReadOnlyCollection<IWorldEntity>(results);
            }

            float rSq = radius * radius;
            var seen = new HashSet<object>();
            Action<object> collector = obj =>
            {
                if (obj == null || !seen.Add(obj)) return;
                if (ModdedEntityRuntimeBridge.IsEntityDisposed(obj)) return;
                Float3 pos = ModdedEntityRuntimeBridge.GetEntityWorldPosition(obj);
                float dx = pos.X - center.X;
                float dy = pos.Y - center.Y;
                if (dx * dx + dy * dy > rSq) return;
                WorldEntityKind kind = ClassifyEntityKind(obj, out ResourceId defId);
                if (filter == null || filter(kind, obj))
                {
                    results.Add(new GameWorldEntityWrapper(obj, kind, defId));
                }
            };

            try
            {
                MethodInfo helper = typeof(GameWorldContextWrapper).GetMethod(nameof(CollectPredicateHelper), BindingFlags.Static | BindingFlags.NonPublic);
                // Use DynamicMethod / typed delegate wrapper via helper class
                Type visitorType = typeof(EntityCollector<>).MakeGenericType(_dynamicBaseType);
                object visitor = Activator.CreateInstance(visitorType, new object[] { collector });
                MethodInfo visitMethod = visitorType.GetMethod("Visit");
                Type funcType = typeof(Func<,>).MakeGenericType(_dynamicBaseType, typeof(bool));
                Delegate del = Delegate.CreateDelegate(funcType, visitor, visitMethod);
                Vector3 centerVec = new Vector3(center.X, center.Y, center.Z);
                if (canPhysics)
                {
                    _queryNearestEntityMethod.Invoke(_trainSystem, new object[] { centerVec, del, radius });
                }
                if (canTiles)
                {
                    int tileRadius = Math.Max(1, (int)Math.Ceiling(radius));
                    _queryTileObjectsMethod.Invoke(_trainSystem, new object[] { centerVec, tileRadius, del });
                }
                GC.KeepAlive(helper);
            }
            catch { }
            return new ReadOnlyCollection<IWorldEntity>(results);
        }

        private sealed class EntityCollector<T> where T : class
        {
            private readonly Action<object> _onVisit;
            public EntityCollector(Action<object> onVisit) { _onVisit = onVisit; }
            public bool Visit(T entity)
            {
                _onVisit(entity);
                return false; // return false so NV.A visits EVERY entity in range without selecting a single winner
            }
        }

        private static bool CollectPredicateHelper() => false;

        private HashSet<object> CollectHeldOrStoredNativeItems()
        {
            var excluded = new HashSet<object>();
            IReadOnlyList<IPlayer> players = Players;
            for (int i = 0; i < players.Count; i++)
            {
                if (players[i] is GamePlayerWrapper pw)
                {
                    AddEntitySubtree(pw.GetNativeHeldItem(), excluded);
                    AddChildrenSubtree(pw.NativePlayer, excluded);
                }
            }
            IReadOnlyList<ITrain> trains = Trains;
            for (int i = 0; i < trains.Count; i++)
            {
                IReadOnlyList<IWagonInstance> carriages = trains[i].Carriages;
                for (int j = 0; j < carriages.Count; j++)
                {
                    if (carriages[j] is GameWagonWrapper gw)
                    {
                        AddChildrenSubtree(gw.NativeWagon, excluded);
                    }
                }
            }
            return excluded;
        }

        private static void AddEntitySubtree(object entity, HashSet<object> set)
        {
            if (entity == null || !set.Add(entity)) return;
            AddChildrenSubtree(entity, set);
        }

        private static void AddChildrenSubtree(object parent, HashSet<object> set)
        {
            if (parent == null) return;
            IList children = ModdedEntityRuntimeBridge.GetChildrenList(parent);
            if (children == null) return;
            for (int i = 0; i < children.Count; i++)
            {
                object child = children[i];
                if (child != null && set.Add(child))
                {
                    AddChildrenSubtree(child, set);
                }
            }
        }

        private static WorldEntityKind ClassifyEntityKind(object entity, out ResourceId defId)
        {
            defId = default(ResourceId);
            if (entity == null) return WorldEntityKind.Other;
            if (entity is IModdedEntityProxy proxy)
            {
                defId = proxy.DefinitionId;
                switch (proxy.Category)
                {
                    case OnRailed.Runtime.Network.ReplicableEntityCategory.Item: return WorldEntityKind.DroppedItem;
                    case OnRailed.Runtime.Network.ReplicableEntityCategory.Entity: return WorldEntityKind.CustomEntity;
                    case OnRailed.Runtime.Network.ReplicableEntityCategory.Wagon:
                    case OnRailed.Runtime.Network.ReplicableEntityCategory.Locomotive: return WorldEntityKind.Wagon;
                    default: return WorldEntityKind.Other;
                }
            }

            ResourceId itemId = GameItemStackWrapper.ClassifyItemId(entity);
            if (itemId.IsValid)
            {
                defId = itemId;
                return WorldEntityKind.DroppedItem;
            }

            Type entityType = entity.GetType();
            if (_playerType != null && _playerType.IsInstanceOfType(entity)) return WorldEntityKind.Player;
            if (_wagonBaseType != null && _wagonBaseType.IsInstanceOfType(entity)) return WorldEntityKind.Wagon;

            if (_creatureKindByType != null)
            {
                for (Type cur = entityType; cur != null && cur != typeof(object); cur = cur.BaseType)
                {
                    if (_creatureKindByType.TryGetValue(cur, out WorldEntityKind mappedKind))
                    {
                        return mappedKind;
                    }
                }
            }
            if (_animalMarkerInterface != null && _animalMarkerInterface.IsInstanceOfType(entity))
            {
                return WorldEntityKind.Animal;
            }
            return WorldEntityKind.Other;
        }

        public int AttractDroppedItemsToWagon(Float3 center, float radius, IWagonInstance targetWagon, int maxItems)
        {
            if (targetWagon == null) throw new ArgumentNullException(nameof(targetWagon));
            if (maxItems < 1) throw new ArgumentOutOfRangeException(nameof(maxItems));
            if (!(targetWagon is GameWagonWrapper gw)) return 0;

            IReadOnlyList<IWorldEntity> items = QueryDroppedItemsInRadius(center, radius);
            int collected = 0;
            for (int i = 0; i < items.Count && collected < maxItems; i++)
            {
                if (items[i] is GameWorldEntityWrapper ent && ent.DefinitionId.IsValid && gw.CanAcceptExistingNativeItem(ent.NativeEntity))
                {
                    if (gw.TryInsertExistingNativeItem(ent.NativeEntity))
                    {
                        collected++;
                    }
                }
            }
            return collected;
        }

        public int PullEntitiesToward(Float3 targetCenter, float radius, float pullSpeed)
        {
            if (float.IsNaN(pullSpeed) || float.IsInfinity(pullSpeed) || pullSpeed < 0f)
                throw new ArgumentOutOfRangeException(nameof(pullSpeed));

            HashSet<object> excluded = CollectHeldOrStoredNativeItems();
            IReadOnlyList<IWorldEntity> entities = QueryEntitiesInRadius(targetCenter, radius);
            int pulled = 0;
            for (int i = 0; i < entities.Count; i++)
            {
                IWorldEntity ent = entities[i];
                if (ent.IsHeldOrStored || ent.Kind == WorldEntityKind.Wagon || ent.Kind == WorldEntityKind.Player || ent.Kind == WorldEntityKind.Other) continue;
                if (ent is GameWorldEntityWrapper gew)
                {
                    if (excluded.Contains(gew.NativeEntity)) continue;
                    if (ent.Kind == WorldEntityKind.DroppedItem && !IsDroppedOnGround(gew.NativeEntity)) continue;
                }
                Float3 pos = ent.WorldPosition;
                float dx = targetCenter.X - pos.X;
                float dy = targetCenter.Y - pos.Y;
                float dz = targetCenter.Z - pos.Z;
                float len = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
                if (len < 0.01f) continue;
                float inv = pullSpeed / len;
                ent.Velocity = new Float3(dx * inv, dy * inv, dz * inv);
                pulled++;
            }
            return pulled;
        }

        internal static object InstantiateItemObject(ResourceId itemId)
        {
            if (!itemId.IsValid) return null;
            if (itemId == VanillaContentIds.Wood && _commodityCtor != null && _commodityEnumType != null)
            {
                return _commodityCtor.Invoke(new object[] { Enum.ToObject(_commodityEnumType, 0), Enum.ToObject(_commodityCtor.GetParameters()[1].ParameterType, 0) });
            }
            if (itemId == VanillaContentIds.Iron && _commodityCtor != null && _commodityEnumType != null)
            {
                return _commodityCtor.Invoke(new object[] { Enum.ToObject(_commodityEnumType, 1), Enum.ToObject(_commodityCtor.GetParameters()[1].ParameterType, 0) });
            }
            if (itemId == VanillaContentIds.Track && _railCtor != null) return _railCtor.Invoke(null);
            if (itemId == VanillaContentIds.Dynamite && _dynamiteCtor != null) return _dynamiteCtor.Invoke(new object[] { 0 });
            if (itemId == VanillaContentIds.Bucket && _bucketCtor != null) return _bucketCtor.Invoke(null);
            return ModdedEntityRuntimeBridge.CreateCustomEntity(itemId);
        }

        public IWorldEntity SpawnItem(ResourceId itemId, Float3 worldPosition)
        {
            if (!itemId.IsValid) throw new ArgumentException("itemId must be valid.", nameof(itemId));
            if (_trainSystem == null || _dropInWorldMethod == null) return null;
            object item = InstantiateItemObject(itemId);
            if (item == null) return null;
            try
            {
                _dropInWorldMethod.Invoke(_trainSystem, new object[] { item, new Vector3(worldPosition.X, worldPosition.Y, worldPosition.Z), true, false, null });
                return new GameWorldEntityWrapper(item, WorldEntityKind.DroppedItem, itemId);
            }
            catch { return null; }
        }

        public IWorldEntity EjectItemArc(ResourceId itemId, Float3 origin, Float3 targetPosition)
        {
            if (!itemId.IsValid) throw new ArgumentException("itemId must be valid.", nameof(itemId));
            IWorldEntity spawned = SpawnItem(itemId, origin);
            if (spawned == null || !(spawned is GameWorldEntityWrapper gw)) return spawned;

            float flightTime = 0.6f;
            float gravity = 9.8f;
            Vector3 vel = new Vector3(
                (targetPosition.X - origin.X) / flightTime,
                (targetPosition.Y - origin.Y) / flightTime,
                ((targetPosition.Z - origin.Z) + 0.5f * gravity * flightTime * flightTime) / flightTime);

            if (_arcLauncherCtor != null && _arcVelocityField != null)
            {
                try
                {
                    object arc = _arcLauncherCtor.Invoke(null);
                    _arcVelocityField.SetValue(arc, vel);
                    ModdedEntityRuntimeBridge.SetParent(arc, gw.NativeEntity);
                    ModdedEntityRuntimeBridge.AddEntityChild(_trainSystem, arc);
                    return spawned;
                }
                catch { }
            }
            gw.Velocity = new Float3(vel.X, vel.Y, vel.Z);
            return spawned;
        }

        public IWorldEntity SpawnCustomEntity(ResourceId entityId, Float3 worldPosition)
        {
            if (!entityId.IsValid) throw new ArgumentException("entityId must be valid.", nameof(entityId));
            if (_trainSystem == null) return null;
            object ent = ModdedEntityRuntimeBridge.CreateCustomEntity(entityId);
            if (ent == null) return null;
            ModdedEntityRuntimeBridge.SetEntityLocalPosition(ent, worldPosition);
            ModdedEntityRuntimeBridge.AddEntityChild(_trainSystem, ent);
            return new GameWorldEntityWrapper(ent, WorldEntityKind.CustomEntity, entityId);
        }

        public int TriggerExplosion(Float3 center, float radius, bool breakResources, bool damageEntities)
        {
            if (float.IsNaN(radius) || float.IsInfinity(radius) || radius <= 0f)
                throw new ArgumentOutOfRangeException(nameof(radius));

            int affected = 0;
            if (_trainSystem != null && _explosionCtor != null)
            {
                try
                {
                    object fx = _explosionCtor.Invoke(new object[] { new Vector3(center.X, center.Y, center.Z), radius });
                    ModdedEntityRuntimeBridge.AddEntityChild(_trainSystem, fx);
                }
                catch { }
            }
            if (breakResources)
            {
                IReadOnlyList<ITileInfo> tiles = QueryTilesInRadius(center, radius);
                for (int i = 0; i < tiles.Count; i++)
                {
                    if ((tiles[i].Kind == TileKind.Tree || tiles[i].Kind == TileKind.Rock) &&
                        HarvestResourceTileImmediate(tiles[i].Coord, spawnDrop: true))
                    {
                        affected++;
                    }
                }
            }
            if (damageEntities)
            {
                IReadOnlyList<IWorldEntity> entities = QueryEntitiesInRadius(center, radius);
                for (int i = 0; i < entities.Count; i++)
                {
                    IWorldEntity e = entities[i];
                    if (e.IsDead) continue;
                    if (e.Kind == WorldEntityKind.Enemy || e.Kind == WorldEntityKind.Animal)
                    {
                        if (!e.TryKill()) e.Destroy();
                        affected++;
                    }
                    else if (e.Kind == WorldEntityKind.CustomEntity)
                    {
                        e.Destroy();
                        affected++;
                    }
                }
            }
            return affected;
        }

        public AudioPlaybackHandle PlayModSound(ResourceId soundId, float volume)
        {
            if (!soundId.IsValid) throw new ArgumentException("soundId must be valid.", nameof(soundId));
            return _session != null ? _session.Audio.Play(soundId, AudioBus.Effects, volume, false) : AudioPlaybackHandle.Invalid;
        }

        public void PlayVanillaSound(string vanillaSoundEventName, Float3 worldPosition)
        {
            if (string.IsNullOrEmpty(vanillaSoundEventName)) throw new ArgumentException("vanillaSoundEventName must be non-empty.", nameof(vanillaSoundEventName));
            ModdedEntityRuntimeBridge.PlayVanillaSound(vanillaSoundEventName, worldPosition);
        }

        private static bool SafeBool(object v) { try { return Convert.ToBoolean(v); } catch { return false; } }
        private static float SafeFloat(object v) { try { return Convert.ToSingle(v); } catch { return 0f; } }
        private static int SafeInt(object v) { try { return Convert.ToInt32(v); } catch { return 0; } }
    }
}
