using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using Microsoft.Xna.Framework;
using OnRailed.Api;
using OnRailed.Api.LowLevel;

namespace OnRailed.Mods.TimeRewindWagon
{
    /// <summary>
    /// Raw 8-byte representation of Unrailed's L.Lq struct (Byi: 1-based backing store index, Ayk: i.iE handle).
    /// </summary>
    internal struct LqSlotKey : IEquatable<LqSlotKey>
    {
        public int Byi;
        public int Ayk;

        public LqSlotKey(int byi, int ayk)
        {
            Byi = byi;
            Ayk = ayk;
        }

        public bool IsValid => Byi > 0;

        public bool Equals(LqSlotKey other) => Byi == other.Byi && Ayk == other.Ayk;
        public override bool Equals(object obj) => obj is LqSlotKey other && Equals(other);
        public override int GetHashCode() => (Byi * 397) ^ Ayk;
    }

    /// <summary>
    /// Zero-boxing Reflection.Emit bridge into Unrailed's native L.Lq / i.iG / I.IX / n.na / j.jc sync engine.
    /// Allows reading and restoring EVERY gameplay entity's native synced properties without touching N.Nb or N.NB listener slots.
    /// </summary>
    internal sealed class LqRuntimeBridge
    {
        private delegate int CollectSlotsDelegate(object entity, LqSlotKey[] outSlots);
        private delegate bool SlotHasValueDelegate(int byi, int ayk);
        private delegate void WriteSlotDelegate(int byi, int ayk, object entity, BinaryWriter writer);
        private delegate void RestoreSlotSingleDelegate(int byi, int ayk, object entity, BinaryReader reader, double timeMs);
        private delegate void MarkSlotDirtyDelegate(int byi, int ayk, object entity);
        private delegate LqSlotKey ReadLqFieldDelegate(object entity);
        private delegate LqSlotKey ReadLpOwnerSlotDelegate(object entity);

        private readonly IModLogger _logger;
        private readonly Assembly _gameAsm;

        // Core engine types
        public Type EntityBaseType { get; private set; }       // j.jF
        public Type EntityManagerType { get; private set; }    // n.na
        public Type EntityCreatorType { get; private set; }    // j.jc
        public Type EntityTimelineType { get; private set; }   // I.IX
        public Type SyncedSlotType { get; private set; }       // L.Lq
        public Type SyncedCollectorType { get; private set; }  // i.iG
        public Type SyncHandleType { get; private set; }       // i.iE
        public Type SpatialBaseType { get; private set; }      // M.Mc
        public Type WorldType { get; private set; }            // N.NV
        public Type MapPartType { get; private set; }          // o.Oy (or O.Oy)
        public Type GameModeType { get; private set; }         // m.mI
        public Type TrainType { get; private set; }            // m.mF
        public Type PlayerType { get; private set; }           // P.PK
        public Type WagonBaseType { get; private set; }        // P.PL
        public Type TileCellBaseType { get; private set; }     // N.NW

        // Hook targets
        public MethodInfo EntityManagerAddMethod { get; private set; }      // n.na::A(jF, bool)
        public MethodInfo EntityManagerRemoveMethod { get; private set; }   // n.na::A(int, bool)
        public MethodInfo EntityTimelineDirtyMethod { get; private set; }   // I.IX::A(Lq, bool, bool)
        public MethodInfo UpdateSystemTickMethod { get; private set; }      // N.ND::A(GameTime, GameTime)
        public MethodInfo PhysicsSystemTickMethod { get; private set; }     // N.Nd::A(GameTime, GameTime)
        public MethodInfo RailSystemTickMethod { get; private set; }        // N.Nc::A(GameTime, GameTime)
        public MethodInfo NetReplSendMethod { get; private set; }           // N.NB::A(GameTime)
        public MethodInfo NetReplReceiveUpdateMethod { get; private set; }  // N.NB::A(iP)

        private FieldInfo _updateSystemIoField;                             // N.ND::ClM (I.Io)
        private MethodInfo _netReplGetTimelineMethod;                       // N.NB::b() -> i.iJ
        private MethodInfo _stateTimelineClearDirtyMethod;                  // i.iJ::A()
        private volatile object _lastNetReplInstance;

        // EntityManager & EntityCreator accessors
        private FieldInfo _entityManagerField;             // j.jF::BEf (n.na)
        private MethodInfo _naGetAllMethod;                // n.na::b() -> IEnumerable<jF>
        private MethodInfo _naContainsMethod;              // n.na::a(int) -> bool
        private MethodInfo _naTryGetMethod;                // n.na::C(int) -> jF
        private MethodInfo _naUpdateMethod;                // n.na::A(GameTime, GameTime)
        private object _entityCreator;                     // j.jc instance (populated via OnRailed EntityCreatorInjectionHook)
        private Dictionary<Type, ushort> _typeToId;        // j.jc::BEC
        private Dictionary<ushort, Type> _idToType;        // j.jc::BEb
        private MethodInfo _jcCreateEntityMethod;          // j.jc::a(Type) -> jF

        // j.jF fields/properties/methods
        private PropertyInfo _entityIdProp;                // j.jF::DCT
        private PropertyInfo _entitySyncedProp;            // j.jF::DCQ
        private PropertyInfo _entityDisposedProp;          // j.jF::DCs
        private FieldInfo _entityShadowField;              // j.jF::BEF
        private FieldInfo _entitySyncInitField;            // j.jF::BEI
        private MethodInfo _entityInitSyncedMethod;        // j.jF::F()
        private MethodInfo _entitySetRemoteMethod;         // j.jF::E(bool)
        private MethodInfo _entityDestroyMethod;           // j.jF::F(bool)
        private MethodInfo _entityAdvanceIdMethod;         // static j.jF::c(int)
        private FieldInfo _entityOwnerField;               // j.jF::BEE (LP<int>)
        private MethodInfo _lpClearMethod;                 // LP<int>::a()
        private MethodInfo _lpSetOwnerMethod;              // LP<int>::A(int, jF)
        private MethodInfo _lpResetOwnerMethod;            // LP<int>::b(jF) or similar
        private MethodInfo _netMgrGetMethod;               // I.In::B()
        private MethodInfo _netMgrGetLocalIdMethod;        // iQ::J() -> int

        // I.IX entity getter
        private FieldInfo _ixEntityField;                  // I.IX::ayA

        // L.Lq.ByH static backing store table (for O(1) float type checks)
        private FieldInfo _lqStoreArrayField;              // static L.Lq::ByH (@if[])
        private readonly sbyte[] _floatStoreCache = new sbyte[256]; // 0 = unknown, 1 = float, -1 = non-float

        // Fast IL delegates
        private CollectSlotsDelegate _collectSlots;
        private SlotHasValueDelegate _slotHasValue;
        private WriteSlotDelegate _writeSlot;
        private RestoreSlotSingleDelegate _restoreSlotSingle;
        private MarkSlotDirtyDelegate _markSlotDirty;
        private ReadLqFieldDelegate _readSpatialRotSlot;
        private ReadLqFieldDelegate _readSpatialParentSlot;
        private ReadLpOwnerSlotDelegate _readEntityOwnerSlot;

        public bool IsReady { get; private set; }

        public LqRuntimeBridge(ILowLevelSymbolResolver symbols, GameReflectionBridge gameBridge, IModLogger logger)
        {
            _logger = logger;
            _gameAsm = symbols?.GameAssembly ?? gameBridge?.GameType?.Assembly;
            if (_gameAsm == null) return;

            try
            {
                ResolveAll(symbols, gameBridge);
            }
            catch (Exception ex)
            {
                _logger?.Error("LqRuntimeBridge: Failed initializing native L.Lq bridge: " + ex.Message, ex);
                IsReady = false;
            }
        }

        private void ResolveAll(ILowLevelSymbolResolver symbols, GameReflectionBridge gb)
        {
            const BindingFlags AnyInst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            const BindingFlags AnyStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

            EntityBaseType = gb?.EntityBaseType ?? _gameAsm.GetType("j.jF", false);
            EntityManagerType = _gameAsm.GetType("n.na", false);
            EntityCreatorType = ResolveSymType(symbols, "EntityCreator") ?? _gameAsm.GetType("j.jc", false);
            EntityTimelineType = _gameAsm.GetType("I.IX", false);
            SyncedSlotType = ResolveSymType(symbols, "SyncedSlot") ?? _gameAsm.GetType("L.Lq", false);
            SyncedCollectorType = ResolveSymType(symbols, "SyncedPropCollector") ?? _gameAsm.GetType("i.iG", false);
            SyncHandleType = _gameAsm.GetType("i.iE", false);
            SpatialBaseType = gb?.SpatialBaseType ?? _gameAsm.GetType("M.Mc", false);
            WorldType = gb?.TrainSystemType ?? _gameAsm.GetType("N.NV", false);
            MapPartType = _gameAsm.GetType("o.Oy", false) ?? _gameAsm.GetType("O.Oy", false);
            GameModeType = _gameAsm.GetType("m.mI", false);
            TrainType = gb?.TrainType ?? _gameAsm.GetType("m.mF", false);
            PlayerType = gb?.PlayerType ?? _gameAsm.GetType("P.PK", false);
            WagonBaseType = gb?.WagonBaseType ?? _gameAsm.GetType("P.PL", false);
            TileCellBaseType = gb?.TileCellBaseType ?? _gameAsm.GetType("N.NW", false);

            if (EntityBaseType == null || EntityManagerType == null || EntityCreatorType == null ||
                SyncedSlotType == null || SyncedCollectorType == null || SyncHandleType == null)
            {
                _logger?.Warn("LqRuntimeBridge: Missing one or more core Unrailed L.Lq/EntityManager types.");
                return;
            }

            // j.jF members
            _entityIdProp = EntityBaseType.GetProperty("DCT", AnyInst);
            _entitySyncedProp = EntityBaseType.GetProperty("DCQ", AnyInst);
            _entityDisposedProp = EntityBaseType.GetProperty("DCs", AnyInst);
            _entityShadowField = EntityBaseType.GetField("BEF", AnyInst);
            _entitySyncInitField = EntityBaseType.GetField("BEI", AnyInst);
            _entityManagerField = EntityBaseType.GetField("BEf", AnyInst);
            if (_entityManagerField == null)
            {
                foreach (FieldInfo f in EntityBaseType.GetFields(AnyInst))
                {
                    if (f.FieldType == EntityManagerType) { _entityManagerField = f; break; }
                }
            }
            _entityInitSyncedMethod = FindMethod(EntityBaseType, "F", AnyInst, typeof(void));
            _entitySetRemoteMethod = FindMethod(EntityBaseType, "E", AnyInst, typeof(void), typeof(bool));
            _entityDestroyMethod = FindMethod(EntityBaseType, "F", AnyInst, typeof(void), typeof(bool));
            _entityAdvanceIdMethod = FindMethod(EntityBaseType, "c", AnyStatic, typeof(void), typeof(int));
            _entityOwnerField = EntityBaseType.GetField("BEE", AnyInst);
            if (_entityOwnerField != null)
            {
                Type lpIntType = _entityOwnerField.FieldType;
                _lpClearMethod = FindMethod(lpIntType, "a", AnyInst, typeof(void));
                _lpSetOwnerMethod = FindMethod(lpIntType, "A", AnyInst, typeof(void), typeof(int), EntityBaseType);
                _lpResetOwnerMethod = FindMethod(lpIntType, "b", AnyInst, typeof(void), EntityBaseType);
            }

            // I.In::B() -> iQ::J() for local network player ID
            Type gameType = gb?.GameType ?? _gameAsm.GetType("I.In", false);
            if (gameType != null)
            {
                _netMgrGetMethod = FindMethod(gameType, "B", AnyStatic, null);
                if (_netMgrGetMethod != null)
                {
                    _netMgrGetLocalIdMethod = FindMethod(_netMgrGetMethod.ReturnType, "J", AnyInst, typeof(int));
                }
            }

            // n.na (EntityManager) methods
            EntityManagerAddMethod = FindMethod(EntityManagerType, "A", AnyInst, typeof(void), EntityBaseType, typeof(bool));
            EntityManagerRemoveMethod = FindMethod(EntityManagerType, "A", AnyInst, typeof(void), typeof(int), typeof(bool));
            _naGetAllMethod = FindMethod(EntityManagerType, "b", AnyInst, typeof(IEnumerable<>).MakeGenericType(EntityBaseType));
            _naContainsMethod = FindMethod(EntityManagerType, "a", AnyInst, typeof(bool), typeof(int));
            _naTryGetMethod = FindMethod(EntityManagerType, "C", AnyInst, EntityBaseType, typeof(int));
            _naUpdateMethod = FindMethod(EntityManagerType, "A", AnyInst, typeof(void), typeof(GameTime), typeof(GameTime));

            // N.ND (UpdateSystem) Postfix hook — runs L.Lq rewind/flush AFTER N.ND's HashSet<lZ> foreach finishes!
            Type simCtxType = gb?.SimContextType ?? _gameAsm.GetType("I.Io", false);
            Type updateSystemType = _gameAsm.GetType("N.ND", false);
            if (updateSystemType != null)
            {
                UpdateSystemTickMethod = FindMethod(updateSystemType, "A", AnyInst | BindingFlags.DeclaredOnly, typeof(void), typeof(GameTime), typeof(GameTime));
                if (simCtxType != null)
                {
                    foreach (FieldInfo f in updateSystemType.GetFields(AnyInst | BindingFlags.DeclaredOnly))
                    {
                        if (f.FieldType == simCtxType) { _updateSystemIoField = f; break; }
                    }
                }
            }
            if (UpdateSystemTickMethod == null)
            {
                // Structural fallback: find system class containing I.Io field + void A(GameTime, GameTime)
                foreach (Type t in _gameAsm.GetTypes())
                {
                    if (!t.IsClass || t.IsAbstract || simCtxType == null) continue;
                    FieldInfo ioField = null;
                    foreach (FieldInfo f in t.GetFields(AnyInst | BindingFlags.DeclaredOnly))
                    {
                        if (f.FieldType == simCtxType) { ioField = f; break; }
                    }
                    if (ioField == null) continue;
                    MethodInfo tickM = FindMethod(t, "A", AnyInst | BindingFlags.DeclaredOnly, typeof(void), typeof(GameTime), typeof(GameTime));
                    if (tickM != null)
                    {
                        UpdateSystemTickMethod = tickM;
                        _updateSystemIoField = ioField;
                        break;
                    }
                }
            }

            // N.Nd (PhysicsSystem), N.Nc (RailGraphSystem), & N.NB (NetworkReplication) hooks for multiplayer rewind stability
            Type physSysType = _gameAsm.GetType("N.Nd", false);
            if (physSysType != null)
            {
                PhysicsSystemTickMethod = FindMethod(physSysType, "A", AnyInst | BindingFlags.DeclaredOnly, typeof(void), typeof(GameTime), typeof(GameTime));
            }
            Type railSysType = _gameAsm.GetType("N.Nc", false);
            if (railSysType != null)
            {
                RailSystemTickMethod = FindMethod(railSysType, "A", AnyInst | BindingFlags.DeclaredOnly, typeof(void), typeof(GameTime), typeof(GameTime));
            }
            Type netReplType = _gameAsm.GetType("N.NB", false);
            Type netMsgType = _gameAsm.GetType("i.iP", false);
            if (netReplType != null)
            {
                NetReplSendMethod = FindMethod(netReplType, "A", AnyInst | BindingFlags.DeclaredOnly, typeof(void), typeof(GameTime));
                if (netMsgType != null)
                {
                    NetReplReceiveUpdateMethod = FindMethod(netReplType, "A", AnyInst | BindingFlags.DeclaredOnly, typeof(void), netMsgType);
                }
                _netReplGetTimelineMethod = FindMethod(netReplType, "b", AnyInst | BindingFlags.DeclaredOnly, null);
                if (_netReplGetTimelineMethod != null)
                {
                    _stateTimelineClearDirtyMethod = FindMethod(_netReplGetTimelineMethod.ReturnType, "A", AnyInst | BindingFlags.DeclaredOnly, typeof(void));
                }
            }

            // I.IX (EntityTimeline) dirty hook
            if (EntityTimelineType != null)
            {
                EntityTimelineDirtyMethod = FindMethod(
                    EntityTimelineType,
                    "A",
                    AnyInst | BindingFlags.DeclaredOnly,
                    typeof(void),
                    SyncedSlotType, typeof(bool), typeof(bool));
                _ixEntityField = EntityTimelineType.GetField("ayA", AnyInst);
                if (_ixEntityField == null)
                {
                    foreach (FieldInfo f in EntityTimelineType.GetFields(AnyInst))
                    {
                        if (f.FieldType == EntityBaseType) { _ixEntityField = f; break; }
                    }
                }
            }

            // j.jc (EntityCreator) instance — creating new jc() triggers OnRailed's EntityCreatorInjectionHook so all mod types are included!
            _entityCreator = Activator.CreateInstance(EntityCreatorType);
            foreach (FieldInfo f in EntityCreatorType.GetFields(AnyInst))
            {
                if (f.FieldType == typeof(Dictionary<Type, ushort>))
                    _typeToId = f.GetValue(_entityCreator) as Dictionary<Type, ushort>;
                else if (f.FieldType == typeof(Dictionary<ushort, Type>))
                    _idToType = f.GetValue(_entityCreator) as Dictionary<ushort, Type>;
            }
            _jcCreateEntityMethod = FindMethod(EntityCreatorType, "a", AnyInst, EntityBaseType, typeof(Type));

            // L.Lq internals
            _lqStoreArrayField = SyncedSlotType.GetField("ByH", AnyStatic);
            FieldInfo lqByiField = SyncedSlotType.GetField("Byi", AnyInst);
            FieldInfo lqByIField = SyncedSlotType.GetField("ByI", AnyInst);
            FieldInfo ieAykField = SyncHandleType.GetField("ayK", AnyInst);
            ConstructorInfo ieCtor = SyncHandleType.GetConstructor(AnyInst, null, new[] { typeof(int) }, null);
            ConstructorInfo lqCtor = SyncedSlotType.GetConstructor(AnyInst, null, new[] { typeof(int), SyncHandleType }, null);

            MethodInfo collectSyncedMethod = FindMethod(EntityBaseType, "A", AnyInst, typeof(void), SyncedCollectorType.MakeByRefType());
            FieldInfo igCountField = SyncedCollectorType.GetField("ayo", AnyInst);
            MethodInfo igGetItemMethod = FindMethod(SyncedCollectorType, "A", AnyInst, SyncedSlotType, typeof(int));

            MethodInfo lqHasValueMethod = FindMethod(SyncedSlotType, "E", AnyInst, typeof(bool));
            MethodInfo lqWriteMethod = FindMethod(SyncedSlotType, "A", AnyInst, typeof(void), EntityBaseType, typeof(BinaryWriter));
            MethodInfo lqClearBufMethod = FindMethod(SyncedSlotType, "b", AnyInst, typeof(void));
            MethodInfo lqReadMethod = FindMethod(SyncedSlotType, "A", AnyInst, typeof(void), typeof(BinaryReader), typeof(double), typeof(bool));
            MethodInfo lqApplyMethod = FindMethod(SyncedSlotType, "a", AnyInst, typeof(bool), EntityBaseType, typeof(double));
            MethodInfo lqMarkDirtyMethod = FindMethod(SyncedSlotType, "A", AnyInst, typeof(void), EntityBaseType);

            if (lqByiField == null || lqByIField == null || ieAykField == null || ieCtor == null || lqCtor == null ||
                collectSyncedMethod == null || igCountField == null || igGetItemMethod == null ||
                lqHasValueMethod == null || lqWriteMethod == null || lqClearBufMethod == null ||
                lqReadMethod == null || lqApplyMethod == null || _typeToId == null || _idToType == null || _jcCreateEntityMethod == null)
            {
                _logger?.Warn("LqRuntimeBridge: Failed resolving required L.Lq / i.iG / j.jc IL targets.");
                return;
            }

            // Compile zero-boxing IL helpers
            _collectSlots = CompileCollectSlots(
                EntityBaseType, _entitySyncInitField, _entityInitSyncedMethod,
                SyncedCollectorType, collectSyncedMethod, igCountField, igGetItemMethod,
                SyncedSlotType, lqByiField, lqByIField, ieAykField);

            _slotHasValue = CompileSlotHasValue(SyncedSlotType, lqCtor, ieCtor, lqHasValueMethod);
            _writeSlot = CompileWriteSlot(EntityBaseType, SyncedSlotType, lqCtor, ieCtor, lqWriteMethod);
            _restoreSlotSingle = CompileRestoreSlotSingle(
                EntityBaseType, SyncedSlotType, lqCtor, ieCtor, lqClearBufMethod, lqReadMethod, lqApplyMethod);
            if (lqMarkDirtyMethod != null)
            {
                _markSlotDirty = CompileMarkSlotDirty(EntityBaseType, SyncedSlotType, lqCtor, ieCtor, lqMarkDirtyMethod);
            }

            if (SpatialBaseType != null)
            {
                FieldInfo byR = SpatialBaseType.GetField("byR", AnyInst);
                FieldInfo byr = SpatialBaseType.GetField("byr", AnyInst);
                if (byR != null && byR.FieldType == SyncedSlotType)
                    _readSpatialRotSlot = CompileReadLqField(SpatialBaseType, byR, lqByiField, lqByIField, ieAykField);
                if (byr != null && byr.FieldType == SyncedSlotType)
                    _readSpatialParentSlot = CompileReadLqField(SpatialBaseType, byr, lqByiField, lqByIField, ieAykField);
            }

            if (_entityOwnerField != null)
            {
                MethodInfo lpToLq = FindMethod(_entityOwnerField.FieldType, "op_Implicit", AnyStatic, SyncedSlotType, _entityOwnerField.FieldType);
                if (lpToLq != null)
                {
                    _readEntityOwnerSlot = CompileReadLpOwnerSlot(EntityBaseType, _entityOwnerField, lpToLq, lqByiField, lqByIField, ieAykField);
                }
            }

            IsReady = _collectSlots != null && _slotHasValue != null && _writeSlot != null && _restoreSlotSingle != null;
            _logger?.Info("LqRuntimeBridge: Initialized native L.Lq/i.iG/j.jc bridge (IsReady=" + IsReady +
                          ", jcTypes=" + _typeToId.Count + ", ixHook=" + (EntityTimelineDirtyMethod != null) +
                          ", ndHook=" + (UpdateSystemTickMethod != null) +
                          ", physHook=" + (PhysicsSystemTickMethod != null) +
                          ", railHook=" + (RailSystemTickMethod != null) +
                          ", nbSendHook=" + (NetReplSendMethod != null) +
                          ", nbRecvHook=" + (NetReplReceiveUpdateMethod != null) + ").");
        }

        private static MethodInfo FindMethod(Type type, string name, BindingFlags flags, Type requiredReturnType, params Type[] paramTypes)
        {
            if (type == null || string.IsNullOrEmpty(name)) return null;
            MethodInfo[] methods = type.GetMethods(flags);
            for (int i = 0; i < methods.Length; i++)
            {
                MethodInfo m = methods[i];
                if (m.Name != name || m.IsGenericMethodDefinition) continue;
                if (requiredReturnType != null && m.ReturnType != requiredReturnType) continue;
                ParameterInfo[] ps = m.GetParameters();
                if (ps.Length != paramTypes.Length) continue;
                bool match = true;
                for (int p = 0; p < ps.Length; p++)
                {
                    if (ps[p].ParameterType != paramTypes[p]) { match = false; break; }
                }
                if (match) return m;
            }
            return null;
        }

        private static Type ResolveSymType(ILowLevelSymbolResolver symbols, string key) =>
            symbols != null && symbols.TryResolveType(key, out Type t) ? t : null;

        // ---- IL Delegate Compilers (Zero Boxing, Native Speed) ----

        private static CollectSlotsDelegate CompileCollectSlots(
            Type jFType, FieldInfo beiField, MethodInfo initFMethod,
            Type iGType, MethodInfo collectMethod, FieldInfo ayoField, MethodInfo igGetItem,
            Type lqType, FieldInfo lqByi, FieldInfo lqByI, FieldInfo ieAyk)
        {
            var dm = new DynamicMethod(
                "OnRailed_LqCollectSlots",
                typeof(int),
                new[] { typeof(object), typeof(LqSlotKey[]) },
                typeof(LqRuntimeBridge).Module,
                skipVisibility: true);

            ILGenerator il = dm.GetILGenerator();
            LocalBuilder entLoc = il.DeclareLocal(jFType);
            LocalBuilder igLoc = il.DeclareLocal(iGType);
            LocalBuilder countLoc = il.DeclareLocal(typeof(int));
            LocalBuilder iLoc = il.DeclareLocal(typeof(int));
            LocalBuilder lqLoc = il.DeclareLocal(lqType);

            Label alreadyInit = il.DefineLabel();
            Label loopCheck = il.DefineLabel();
            Label loopBody = il.DefineLabel();

            // ent = (jF)arg0
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, jFType);
            il.Emit(OpCodes.Stloc, entLoc);

            // if (!ent.BEI) ent.F();
            if (beiField != null && initFMethod != null)
            {
                il.Emit(OpCodes.Ldloc, entLoc);
                il.Emit(OpCodes.Ldfld, beiField);
                il.Emit(OpCodes.Brtrue_S, alreadyInit);
                il.Emit(OpCodes.Ldloc, entLoc);
                il.Emit(OpCodes.Callvirt, initFMethod);
                il.MarkLabel(alreadyInit);
            }

            // ig = default(iG); ent.A(ref ig);
            il.Emit(OpCodes.Ldloca, igLoc);
            il.Emit(OpCodes.Initobj, iGType);
            il.Emit(OpCodes.Ldloc, entLoc);
            il.Emit(OpCodes.Ldloca, igLoc);
            il.Emit(OpCodes.Callvirt, collectMethod);

            // count = Math.Min(ig.ayo, outSlots.Length)
            il.Emit(OpCodes.Ldloca, igLoc);
            il.Emit(OpCodes.Ldfld, ayoField);
            il.Emit(OpCodes.Stloc, countLoc);

            Label noClamp = il.DefineLabel();
            il.Emit(OpCodes.Ldloc, countLoc);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldlen);
            il.Emit(OpCodes.Conv_I4);
            il.Emit(OpCodes.Ble_S, noClamp);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldlen);
            il.Emit(OpCodes.Conv_I4);
            il.Emit(OpCodes.Stloc, countLoc);
            il.MarkLabel(noClamp);

            // for (i = 0; i < count; i++)
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Stloc, iLoc);
            il.Emit(OpCodes.Br_S, loopCheck);

            il.MarkLabel(loopBody);
            // lq = ig.A(i)
            il.Emit(OpCodes.Ldloca, igLoc);
            il.Emit(OpCodes.Ldloc, iLoc);
            il.Emit(OpCodes.Call, igGetItem);
            il.Emit(OpCodes.Stloc, lqLoc);

            // outSlots[i].Byi = lq.Byi
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldloc, iLoc);
            il.Emit(OpCodes.Ldelema, typeof(LqSlotKey));
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Ldloca, lqLoc);
            il.Emit(OpCodes.Ldfld, lqByi);
            il.Emit(OpCodes.Stfld, typeof(LqSlotKey).GetField(nameof(LqSlotKey.Byi)));

            // outSlots[i].Ayk = lq.ByI.ayK
            il.Emit(OpCodes.Ldloca, lqLoc);
            il.Emit(OpCodes.Ldflda, lqByI);
            il.Emit(OpCodes.Ldfld, ieAyk);
            il.Emit(OpCodes.Stfld, typeof(LqSlotKey).GetField(nameof(LqSlotKey.Ayk)));

            // i++
            il.Emit(OpCodes.Ldloc, iLoc);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stloc, iLoc);

            il.MarkLabel(loopCheck);
            il.Emit(OpCodes.Ldloc, iLoc);
            il.Emit(OpCodes.Ldloc, countLoc);
            il.Emit(OpCodes.Blt_S, loopBody);

            il.Emit(OpCodes.Ldloc, countLoc);
            il.Emit(OpCodes.Ret);

            return (CollectSlotsDelegate)dm.CreateDelegate(typeof(CollectSlotsDelegate));
        }

        private static SlotHasValueDelegate CompileSlotHasValue(
            Type lqType, ConstructorInfo lqCtor, ConstructorInfo ieCtor, MethodInfo lqHasValueMethod)
        {
            var dm = new DynamicMethod(
                "OnRailed_LqHasValue",
                typeof(bool),
                new[] { typeof(int), typeof(int) },
                typeof(LqRuntimeBridge).Module,
                skipVisibility: true);

            ILGenerator il = dm.GetILGenerator();
            LocalBuilder lqLoc = il.DeclareLocal(lqType);
            // lq = new Lq(byi - 1, new iE(ayk))
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Sub);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Newobj, ieCtor);
            il.Emit(OpCodes.Newobj, lqCtor);
            il.Emit(OpCodes.Stloc, lqLoc);
            // return lq.E()
            il.Emit(OpCodes.Ldloca, lqLoc);
            il.Emit(OpCodes.Call, lqHasValueMethod);
            il.Emit(OpCodes.Ret);

            return (SlotHasValueDelegate)dm.CreateDelegate(typeof(SlotHasValueDelegate));
        }

        private static WriteSlotDelegate CompileWriteSlot(
            Type jFType, Type lqType, ConstructorInfo lqCtor, ConstructorInfo ieCtor, MethodInfo lqWriteMethod)
        {
            var dm = new DynamicMethod(
                "OnRailed_LqWriteSlot",
                typeof(void),
                new[] { typeof(int), typeof(int), typeof(object), typeof(BinaryWriter) },
                typeof(LqRuntimeBridge).Module,
                skipVisibility: true);

            ILGenerator il = dm.GetILGenerator();
            LocalBuilder lqLoc = il.DeclareLocal(lqType);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Sub);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Newobj, ieCtor);
            il.Emit(OpCodes.Newobj, lqCtor);
            il.Emit(OpCodes.Stloc, lqLoc);

            il.Emit(OpCodes.Ldloca, lqLoc);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Castclass, jFType);
            il.Emit(OpCodes.Ldarg_3);
            il.Emit(OpCodes.Call, lqWriteMethod);
            il.Emit(OpCodes.Ret);

            return (WriteSlotDelegate)dm.CreateDelegate(typeof(WriteSlotDelegate));
        }

        private static RestoreSlotSingleDelegate CompileRestoreSlotSingle(
            Type jFType, Type lqType, ConstructorInfo lqCtor, ConstructorInfo ieCtor,
            MethodInfo lqClearBuf, MethodInfo lqRead, MethodInfo lqApply)
        {
            var dm = new DynamicMethod(
                "OnRailed_LqRestoreSingle",
                typeof(void),
                new[] { typeof(int), typeof(int), typeof(object), typeof(BinaryReader), typeof(double) },
                typeof(LqRuntimeBridge).Module,
                skipVisibility: true);

            ILGenerator il = dm.GetILGenerator();
            LocalBuilder lqLoc = il.DeclareLocal(lqType);
            LocalBuilder entLoc = il.DeclareLocal(jFType);

            // ent = (jF)arg2
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Castclass, jFType);
            il.Emit(OpCodes.Stloc, entLoc);

            // lq = new Lq(byi - 1, new iE(ayk))
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Sub);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Newobj, ieCtor);
            il.Emit(OpCodes.Newobj, lqCtor);
            il.Emit(OpCodes.Stloc, lqLoc);

            // 1. lq.b() -> clears 3-slot history ring buffer so Cmn/CmW == 0
            il.Emit(OpCodes.Ldloca, lqLoc);
            il.Emit(OpCodes.Call, lqClearBuf);

            // 2. lq.A(reader, timeMs, false) -> deserializes single value at timeMs into slot 0
            il.Emit(OpCodes.Ldloca, lqLoc);
            il.Emit(OpCodes.Ldarg_3);
            il.Emit(OpCodes.Ldarg_S, (byte)4);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Call, lqRead);

            // 3. lq.a(ent, timeMs) -> calls native setter cleanly (flag==false -> Cmu snaps cleanly!) & marks N.NB/N.Nb dirty
            il.Emit(OpCodes.Ldloca, lqLoc);
            il.Emit(OpCodes.Ldloc, entLoc);
            il.Emit(OpCodes.Ldarg_S, (byte)4);
            il.Emit(OpCodes.Call, lqApply);
            il.Emit(OpCodes.Pop); // discard bool return

            // 4. lq.b() -> clear the 3-slot history ring buffer & Cmu immediately after applying so synthetic
            //    rewind timestamps NEVER linger in Cmt[0] and poison vanilla N.NB's real CLj interpolation!
            il.Emit(OpCodes.Ldloca, lqLoc);
            il.Emit(OpCodes.Call, lqClearBuf);
            il.Emit(OpCodes.Ret);

            return (RestoreSlotSingleDelegate)dm.CreateDelegate(typeof(RestoreSlotSingleDelegate));
        }

        private static MarkSlotDirtyDelegate CompileMarkSlotDirty(
            Type jFType, Type lqType, ConstructorInfo lqCtor, ConstructorInfo ieCtor, MethodInfo lqMarkDirty)
        {
            var dm = new DynamicMethod(
                "OnRailed_LqMarkDirty",
                typeof(void),
                new[] { typeof(int), typeof(int), typeof(object) },
                typeof(LqRuntimeBridge).Module,
                skipVisibility: true);

            ILGenerator il = dm.GetILGenerator();
            LocalBuilder lqLoc = il.DeclareLocal(lqType);

            // lq = new Lq(byi - 1, new iE(ayk))
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Sub);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Newobj, ieCtor);
            il.Emit(OpCodes.Newobj, lqCtor);
            il.Emit(OpCodes.Stloc, lqLoc);

            // lq.A((jF)entity) -> marks slot dirty in entity's I.IX timeline for N.NB replication
            il.Emit(OpCodes.Ldloca, lqLoc);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Castclass, jFType);
            il.Emit(OpCodes.Call, lqMarkDirty);
            il.Emit(OpCodes.Ret);

            return (MarkSlotDirtyDelegate)dm.CreateDelegate(typeof(MarkSlotDirtyDelegate));
        }

        private static ReadLqFieldDelegate CompileReadLqField(
            Type ownerType, FieldInfo lqField, FieldInfo lqByi, FieldInfo lqByI, FieldInfo ieAyk)
        {
            var dm = new DynamicMethod(
                "OnRailed_ReadLq_" + lqField.Name,
                typeof(LqSlotKey),
                new[] { typeof(object) },
                typeof(LqRuntimeBridge).Module,
                skipVisibility: true);

            ILGenerator il = dm.GetILGenerator();
            LocalBuilder lqLoc = il.DeclareLocal(lqField.FieldType);
            LocalBuilder resLoc = il.DeclareLocal(typeof(LqSlotKey));

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, ownerType);
            il.Emit(OpCodes.Ldfld, lqField);
            il.Emit(OpCodes.Stloc, lqLoc);

            il.Emit(OpCodes.Ldloca, resLoc);
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Ldloca, lqLoc);
            il.Emit(OpCodes.Ldfld, lqByi);
            il.Emit(OpCodes.Stfld, typeof(LqSlotKey).GetField(nameof(LqSlotKey.Byi)));

            il.Emit(OpCodes.Ldloca, lqLoc);
            il.Emit(OpCodes.Ldflda, lqByI);
            il.Emit(OpCodes.Ldfld, ieAyk);
            il.Emit(OpCodes.Stfld, typeof(LqSlotKey).GetField(nameof(LqSlotKey.Ayk)));

            il.Emit(OpCodes.Ldloc, resLoc);
            il.Emit(OpCodes.Ret);

            return (ReadLqFieldDelegate)dm.CreateDelegate(typeof(ReadLqFieldDelegate));
        }

        private static ReadLpOwnerSlotDelegate CompileReadLpOwnerSlot(
            Type jFType, FieldInfo lpField, MethodInfo opImplicit, FieldInfo lqByi, FieldInfo lqByI, FieldInfo ieAyk)
        {
            var dm = new DynamicMethod(
                "OnRailed_ReadLpOwner",
                typeof(LqSlotKey),
                new[] { typeof(object) },
                typeof(LqRuntimeBridge).Module,
                skipVisibility: true);

            ILGenerator il = dm.GetILGenerator();
            LocalBuilder lqLoc = il.DeclareLocal(opImplicit.ReturnType);
            LocalBuilder resLoc = il.DeclareLocal(typeof(LqSlotKey));

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, jFType);
            il.Emit(OpCodes.Ldfld, lpField);
            il.Emit(OpCodes.Call, opImplicit);
            il.Emit(OpCodes.Stloc, lqLoc);

            il.Emit(OpCodes.Ldloca, resLoc);
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Ldloca, lqLoc);
            il.Emit(OpCodes.Ldfld, lqByi);
            il.Emit(OpCodes.Stfld, typeof(LqSlotKey).GetField(nameof(LqSlotKey.Byi)));

            il.Emit(OpCodes.Ldloca, lqLoc);
            il.Emit(OpCodes.Ldflda, lqByI);
            il.Emit(OpCodes.Ldfld, ieAyk);
            il.Emit(OpCodes.Stfld, typeof(LqSlotKey).GetField(nameof(LqSlotKey.Ayk)));

            il.Emit(OpCodes.Ldloc, resLoc);
            il.Emit(OpCodes.Ret);

            return (ReadLpOwnerSlotDelegate)dm.CreateDelegate(typeof(ReadLpOwnerSlotDelegate));
        }

        // ---- Public Runtime API ----

        public object GetEntityManagerFromEntity(object entity)
        {
            if (entity == null || _entityManagerField == null) return null;
            try { return _entityManagerField.GetValue(entity); }
            catch { return null; }
        }

        public IEnumerable EnumerateAllEntities(object entityManager)
        {
            if (entityManager == null || _naGetAllMethod == null) return null;
            try { return _naGetAllMethod.Invoke(entityManager, null) as IEnumerable; }
            catch { return null; }
        }

        public bool EntityManagerContains(object entityManager, int entityId)
        {
            if (entityManager == null || _naContainsMethod == null) return false;
            try { return (bool)_naContainsMethod.Invoke(entityManager, new object[] { entityId }); }
            catch { return false; }
        }

        public object TryGetEntity(object entityManager, int entityId)
        {
            if (entityManager == null || _naTryGetMethod == null) return null;
            try { return _naTryGetMethod.Invoke(entityManager, new object[] { entityId }); }
            catch { return null; }
        }

        public void AddEntityToManager(object entityManager, object entity, bool spawnChildren = false)
        {
            if (entityManager == null || entity == null || EntityManagerAddMethod == null) return;
            EntityManagerAddMethod.Invoke(entityManager, new object[] { entity, spawnChildren });
        }

        public void FlushEntityManager(object entityManager)
        {
            if (entityManager == null || _naUpdateMethod == null) return;
            _naUpdateMethod.Invoke(entityManager, new object[] { null, null });
        }

        public int GetEntityId(object entity)
        {
            if (entity == null || _entityIdProp == null) return 0;
            try { return (int)_entityIdProp.GetValue(entity); }
            catch { return 0; }
        }

        public void SetEntityId(object entity, int id)
        {
            if (entity == null || _entityIdProp == null) return;
            _entityIdProp.SetValue(entity, id);
            try { _entityAdvanceIdMethod?.Invoke(null, new object[] { id + 1 }); } catch { }
        }

        public bool IsSyncedEntity(object entity)
        {
            if (entity == null || _entitySyncedProp == null) return false;
            try { return (bool)_entitySyncedProp.GetValue(entity); }
            catch { return false; }
        }

        public bool IsDisposed(object entity)
        {
            if (entity == null || _entityDisposedProp == null) return true;
            try { return (bool)_entityDisposedProp.GetValue(entity); }
            catch { return true; }
        }

        public bool GetShadowFlag(object entity)
        {
            if (entity == null || _entityShadowField == null) return false;
            try { return (bool)_entityShadowField.GetValue(entity); }
            catch { return false; }
        }

        public void SetShadowFlag(object entity, bool isShadow)
        {
            if (entity == null || _entityShadowField == null) return;
            try { _entityShadowField.SetValue(entity, isShadow); } catch { }
        }

        public object ExtractSimContextFromUpdateSystem(object ndInstance)
        {
            if (ndInstance == null || _updateSystemIoField == null) return null;
            try { return _updateSystemIoField.GetValue(ndInstance); }
            catch { return null; }
        }

        public void CaptureNetReplInstance(object nbInstance)
        {
            if (nbInstance != null) _lastNetReplInstance = nbInstance;
        }

        public void ClearNetReplDirty()
        {
            object nb = _lastNetReplInstance;
            if (nb == null || _netReplGetTimelineMethod == null || _stateTimelineClearDirtyMethod == null) return;
            try
            {
                object timeline = _netReplGetTimelineMethod.Invoke(nb, null);
                if (timeline != null)
                {
                    _stateTimelineClearDirtyMethod.Invoke(timeline, null);
                }
            }
            catch { }
        }

        public void SetRemoteFlag(object entity, bool isRemote)
        {
            if (entity == null || _entitySetRemoteMethod == null) return;
            try { _entitySetRemoteMethod.Invoke(entity, new object[] { isRemote }); } catch { }
        }

        public void EnsureSyncInitialized(object entity)
        {
            if (entity == null || _entitySyncInitField == null || _entityInitSyncedMethod == null) return;
            try
            {
                if (!(bool)_entitySyncInitField.GetValue(entity))
                {
                    _entityInitSyncedMethod.Invoke(entity, null);
                }
            }
            catch { }
        }

        public void DestroyEntity(object entity)
        {
            if (entity == null || _entityDestroyMethod == null) return;
            try { _entityDestroyMethod.Invoke(entity, new object[] { false }); } catch { }
        }

        public void InitializeRecreatedOwnership(object entity)
        {
            if (entity == null || _entityOwnerField == null) return;
            try
            {
                int localNetId = -1;
                if (_netMgrGetMethod != null && _netMgrGetLocalIdMethod != null)
                {
                    object netMgr = _netMgrGetMethod.Invoke(null, null);
                    if (netMgr != null) localNetId = (int)_netMgrGetLocalIdMethod.Invoke(netMgr, null);
                }

                object dco = _entityOwnerField.GetValue(entity);
                if (dco == null) return;
                _lpClearMethod?.Invoke(dco, null);
                if (localNetId >= 0)
                {
                    _lpSetOwnerMethod?.Invoke(dco, new object[] { localNetId, entity });
                }
                else
                {
                    _lpResetOwnerMethod?.Invoke(dco, new object[] { entity });
                }
            }
            catch { }
        }

        public bool TryGetTypeId(Type type, out ushort typeId)
        {
            typeId = 0;
            if (type == null || _typeToId == null) return false;
            return _typeToId.TryGetValue(type, out typeId);
        }

        public bool TryGetType(ushort typeId, out Type type)
        {
            type = null;
            if (_idToType == null) return false;
            return _idToType.TryGetValue(typeId, out type);
        }

        public object CreateEntityByTypeId(ushort typeId)
        {
            if (_entityCreator == null || _jcCreateEntityMethod == null || !TryGetType(typeId, out Type t) || t == null)
            {
                return null;
            }
            return _jcCreateEntityMethod.Invoke(_entityCreator, new object[] { t });
        }

        public object GetTimelineEntity(object ixInstance)
        {
            if (ixInstance == null || _ixEntityField == null) return null;
            try { return _ixEntityField.GetValue(ixInstance); }
            catch { return null; }
        }

        public int CollectSlots(object entity, LqSlotKey[] outSlots)
        {
            if (!IsReady || entity == null || outSlots == null) return 0;
            return _collectSlots(entity, outSlots);
        }

        public bool SlotHasValue(LqSlotKey key)
        {
            if (!IsReady || !key.IsValid) return false;
            return _slotHasValue(key.Byi, key.Ayk);
        }

        public void WriteSlot(LqSlotKey key, object entity, BinaryWriter writer)
        {
            if (!IsReady || !key.IsValid) return;
            _writeSlot(key.Byi, key.Ayk, entity, writer);
        }

        public void RestoreSlotSingle(LqSlotKey key, object entity, BinaryReader reader, double timeMs)
        {
            if (!IsReady || !key.IsValid) return;
            _restoreSlotSingle(key.Byi, key.Ayk, entity, reader, timeMs);
        }

        public void MarkSlotDirty(LqSlotKey key, object entity)
        {
            if (!IsReady || !key.IsValid || entity == null || _markSlotDirty == null) return;
            _markSlotDirty(key.Byi, key.Ayk, entity);
        }

        public LqSlotKey GetSpatialRotationSlot(object entity)
        {
            if (_readSpatialRotSlot == null || entity == null || SpatialBaseType == null || !SpatialBaseType.IsInstanceOfType(entity))
                return default;
            return _readSpatialRotSlot(entity);
        }

        public LqSlotKey GetSpatialParentSlot(object entity)
        {
            if (_readSpatialParentSlot == null || entity == null || SpatialBaseType == null || !SpatialBaseType.IsInstanceOfType(entity))
                return default;
            return _readSpatialParentSlot(entity);
        }

        public LqSlotKey GetEntityOwnerSlot(object entity)
        {
            if (_readEntityOwnerSlot == null || entity == null) return default;
            return _readEntityOwnerSlot(entity);
        }

        public bool IsFloatSlot(int byi)
        {
            if (byi <= 0 || byi >= _floatStoreCache.Length) return false;
            sbyte cached = _floatStoreCache[byi];
            if (cached != 0) return cached > 0;

            bool isFloat = false;
            try
            {
                if (_lqStoreArrayField?.GetValue(null) is Array arr && byi - 1 < arr.Length)
                {
                    object store = arr.GetValue(byi - 1);
                    if (store != null)
                    {
                        Type st = store.GetType();
                        if (st.IsGenericType)
                        {
                            Type[] args = st.GetGenericArguments();
                            if (args.Length == 1 && args[0] == typeof(float))
                            {
                                isFloat = true;
                            }
                        }
                    }
                }
            }
            catch
            {
                isFloat = false;
            }

            _floatStoreCache[byi] = isFloat ? (sbyte)1 : (sbyte)-1;
            return isFloat;
        }

        public bool IsProtectedEntity(object entity)
        {
            if (entity == null) return true;
            if (WorldType != null && WorldType.IsInstanceOfType(entity)) return true;
            if (MapPartType != null && MapPartType.IsInstanceOfType(entity)) return true;
            if (GameModeType != null && GameModeType.IsInstanceOfType(entity)) return true;
            if (TrainType != null && TrainType.IsInstanceOfType(entity)) return true;
            if (PlayerType != null && PlayerType.IsInstanceOfType(entity)) return true;
            if (WagonBaseType != null && WagonBaseType.IsInstanceOfType(entity)) return true;
            if (TileCellBaseType != null && TileCellBaseType.IsInstanceOfType(entity)) return true;
            return false;
        }

        public bool ShouldSkipAllLq(object entity)
        {
            if (entity == null) return true;
            // Never overwrite structural world/map-chunk containers (individual N.NW tiles & entities handle gameplay state)
            if (WorldType != null && WorldType.IsInstanceOfType(entity)) return true;
            if (MapPartType != null && MapPartType.IsInstanceOfType(entity)) return true;
            return false;
        }

        public bool IsTileCell(object entity) =>
            entity != null && TileCellBaseType != null && TileCellBaseType.IsInstanceOfType(entity);
    }
}
