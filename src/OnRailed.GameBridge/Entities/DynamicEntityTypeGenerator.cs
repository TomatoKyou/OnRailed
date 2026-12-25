using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using Microsoft.Xna.Framework;
using OnRailed.Api;
using OnRailed.Api.Content;
using OnRailed.GameBridge.Symbols;
using OnRailed.Runtime.Hashing;
using OnRailed.Runtime.Network;

namespace OnRailed.GameBridge.Entities
{
    public sealed class GeneratedEntityBinding
    {
        public ResourceId Id { get; }
        public ReplicableEntityCategory Category { get; }
        public Type EmittedType { get; }
        public Delegate FactoryDelegate { get; }

        public GeneratedEntityBinding(
            ResourceId id,
            ReplicableEntityCategory category,
            Type emittedType,
            Delegate factoryDelegate)
        {
            Id = id;
            Category = category;
            EmittedType = emittedType;
            FactoryDelegate = factoryDelegate;
        }
    }

    /// <summary>
    /// Emits a unique sealed CLR subclass in dynamic assembly 'OnRailed.DynamicEntities' for every registered
    /// ResourceId so Unrailed's j.jc 1-to-1 Dictionary&lt;Type, ushort&gt; / Dictionary&lt;ushort, Type&gt; invariant
    /// holds across Multiplayer (N.NB), Save/Load (N.NA), and Replay (N.Nb) with full M5 behavior &amp; LP&lt;T&gt;
    /// synced property slot collection (17 base + up to 14 custom &lt;= 32 native slots).
    /// </summary>
    public sealed class DynamicEntityTypeGenerator
    {
        public const string DynamicAssemblyName = "OnRailed.DynamicEntities";
        public const string DynamicTypeNamespace = "OnRailed.Dynamic";
        private const string FallbackVanillaWagonModel = "BoxWagon_1";

        private readonly SymbolBindingManager _symbols;
        private readonly IModLogger _logger;
        private readonly Dictionary<ResourceId, GeneratedEntityBinding> _bindings =
            new Dictionary<ResourceId, GeneratedEntityBinding>();
        private readonly HashSet<string> _usedTypeNames = new HashSet<string>(StringComparer.Ordinal);
        private SessionIdMapping _idMapping;

        private AssemblyBuilder _assemblyBuilder;
        private ModuleBuilder _moduleBuilder;

        public IReadOnlyDictionary<ResourceId, GeneratedEntityBinding> Bindings =>
            new ReadOnlyDictionary<ResourceId, GeneratedEntityBinding>(_bindings);

        public DynamicEntityTypeGenerator(SymbolBindingManager symbols, IModLogger logger = null)
        {
            _symbols = symbols ?? throw new ArgumentNullException(nameof(symbols));
            _logger = logger;
        }

        public void SetIdMapping(SessionIdMapping idMapping)
        {
            _idMapping = idMapping;
        }

        public bool TryGetBinding(ResourceId id, out GeneratedEntityBinding binding) =>
            _bindings.TryGetValue(id, out binding);

        public int GenerateAll(IReadOnlyList<ReplicableEntityDescriptor> descriptors)
        {
            if (descriptors == null || descriptors.Count == 0)
            {
                _logger?.Info("DynamicEntities: 0 custom replicable entities registered; skipping dynamic assembly emission.");
                return 0;
            }

            EnsureModuleBuilder();

            Type entityBaseType = RequireType(SymbolKeys.Types.EntityBase);
            Type funcJfDelegateType = typeof(Func<>).MakeGenericType(entityBaseType);
            Type syncedSlotType = _symbols.ResolveType(SymbolKeys.Types.SyncedSlot);
            MethodInfo collectSyncedBase = _symbols.ResolveMethod(SymbolKeys.Methods.EntityBaseCollectSynced);
            MethodInfo collectorAdd = _symbols.ResolveMethod(SymbolKeys.Methods.SyncedCollectorAdd);
            MethodInfo initSyncedBase = _symbols.ResolveMethod(SymbolKeys.Methods.EntityBaseInitSynced);
            MethodInfo disposeBase = _symbols.ResolveMethod(SymbolKeys.Methods.EntityBaseDispose);
            Type hudOverlayIface = _symbols.ResolveType(SymbolKeys.Types.HudOverlayInterface);

            ConstructorInfo wagonBaseCtor = RequireCtor(SymbolKeys.Methods.WagonBaseCtor);
            ConstructorInfo locoBaseCtor = RequireCtor(SymbolKeys.Methods.LocomotiveBaseCtor);
            ConstructorInfo itemPropBaseCtor = RequireCtor(SymbolKeys.Methods.ItemPropBaseCtor);
            ConstructorInfo colliderRadiusCtor = RequireCtor(SymbolKeys.Methods.ColliderShapeRadiusCtor);
            ConstructorInfo tileBaseCtor = RequireCtor(SymbolKeys.Methods.TileBaseCtor);

            ConstructorInfo resourceIdCtor = typeof(ResourceId).GetConstructor(new[] { typeof(string), typeof(string) });
            MethodInfo getDefIdInterface = typeof(IModdedEntityProxy).GetProperty(nameof(IModdedEntityProxy.DefinitionId)).GetGetMethod();
            MethodInfo getCategoryInterface = typeof(IModdedEntityProxy).GetProperty(nameof(IModdedEntityProxy.Category)).GetGetMethod();
            MethodInfo getSlotsInterface = typeof(IModdedEntityProxy).GetMethod(nameof(IModdedEntityProxy.GetModdedSyncSlots));
            MethodInfo setSlotsInterface = typeof(IModdedEntityProxy).GetMethod(nameof(IModdedEntityProxy.SetModdedSyncSlots));

            int generated = 0;
            for (int i = 0; i < descriptors.Count; i++)
            {
                ReplicableEntityDescriptor desc = descriptors[i];
                if (_bindings.ContainsKey(desc.Id))
                {
                    continue;
                }

                Type parentType = ResolveParentType(desc.Category);
                if (!parentType.IsVisible || parentType.IsSealed)
                {
                    throw new InvalidOperationException(
                        "DynamicEntities: Base entity type '" + parentType.FullName + "' must be publicly visible and non-sealed.");
                }

                string fullTypeName = BuildUniqueClrTypeName(desc.Category, desc.Id);

                var interfaces = new List<Type> { typeof(IModdedEntityProxy) };
                bool implementHudOverlay = desc.Category == ReplicableEntityCategory.Wagon && hudOverlayIface != null && hudOverlayIface.IsInterface;
                if (implementHudOverlay) interfaces.Add(hudOverlayIface);

                TypeBuilder tb = _moduleBuilder.DefineType(
                    fullTypeName,
                    TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit,
                    parentType,
                    interfaces.ToArray());

                FieldBuilder syncSlotsField = syncedSlotType != null
                    ? tb.DefineField("__onrailedSyncSlots", syncedSlotType.MakeArrayType(), FieldAttributes.Private)
                    : null;

                // Emit public parameterless .ctor() calling exact UnrailedPC base ctor + setting maxLevel / OnWagonConstructed
                ConstructorBuilder ctorBuilder = tb.DefineConstructor(
                    MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName,
                    CallingConventions.Standard,
                    Type.EmptyTypes);
                EmitBaseConstructorCall(
                    ctorBuilder.GetILGenerator(),
                    desc,
                    wagonBaseCtor,
                    locoBaseCtor,
                    itemPropBaseCtor,
                    colliderRadiusCtor,
                    tileBaseCtor);

                // Emit IModdedEntityProxy members
                EmitProxyInterfaceMembers(
                    tb,
                    desc.Id,
                    desc.Category,
                    resourceIdCtor,
                    getDefIdInterface,
                    getCategoryInterface,
                    getSlotsInterface,
                    setSlotsInterface,
                    syncSlotsField,
                    syncedSlotType);

                // Override F() (InitSynced), A(ref iG) (CollectSynced), and m() (Dispose) on ALL categories
                if (initSyncedBase != null && initSyncedBase.IsVirtual)
                {
                    MethodInfo nearestInit = ResolveOverrideOnHierarchy(parentType, initSyncedBase.Name, initSyncedBase.GetParameters()) ?? initSyncedBase;
                    EmitInitSyncedOverride(tb, initSyncedBase, nearestInit);
                }
                if (collectSyncedBase != null && collectorAdd != null && syncedSlotType != null)
                {
                    EmitCollectSyncedOverride(tb, parentType, collectSyncedBase, collectorAdd, syncedSlotType, syncSlotsField);
                }
                if (disposeBase != null && disposeBase.IsVirtual)
                {
                    MethodInfo nearestDispose = ResolveOverrideOnHierarchy(parentType, disposeBase.Name, disposeBase.GetParameters()) ?? disposeBase;
                    EmitDisposeOverride(tb, disposeBase, nearestDispose);
                }

                // Category-specific behavior & render overrides
                if (desc.Category == ReplicableEntityCategory.Wagon)
                {
                    if (_idMapping == null || !_idMapping.TryGetVirtualWagonByte(desc.Id, out byte virtualByte) ||
                        virtualByte < SessionIdMapping.MinVirtualWagonByte || virtualByte > SessionIdMapping.MaxVirtualWagonByte)
                    {
                        throw new InvalidOperationException(
                            "DynamicEntities: Missing virtual HH byte allocation [32..191] for custom wagon '" + desc.Id +
                            "'. Call SetIdMapping(session.IdMapping) before GenerateAll().");
                    }
                    EmitWagonOverrides(tb, virtualByte, implementHudOverlay ? hudOverlayIface : null);
                }
                else if (desc.Category == ReplicableEntityCategory.Locomotive)
                {
                    EmitLocomotiveOverrides(tb);
                }
                else if (desc.Category == ReplicableEntityCategory.Item)
                {
                    EmitSimpleTickOverride(tb, parentType, nameof(ModdedEntityRuntimeBridge.OnItemTick));
                }
                else if (desc.Category == ReplicableEntityCategory.Entity)
                {
                    EmitSimpleTickOverride(tb, parentType, nameof(ModdedEntityRuntimeBridge.OnEntityTick));
                }
                else if (desc.Category == ReplicableEntityCategory.Tile)
                {
                    EmitSimpleTickOverride(tb, parentType, nameof(ModdedEntityRuntimeBridge.OnTileTick));
                }

                // Implement any remaining unimplemented abstract virtual methods on parentType hierarchy
                EmitAbstractMethodStubs(tb, parentType);

                Type emittedType = tb.CreateType();
                ConstructorInfo emittedCtor = emittedType.GetConstructor(Type.EmptyTypes);

                var dm = new DynamicMethod(
                    "Create__" + emittedType.Name,
                    entityBaseType,
                    Type.EmptyTypes,
                    typeof(DynamicEntityTypeGenerator).Module,
                    skipVisibility: true);
                ILGenerator dmIl = dm.GetILGenerator();
                dmIl.Emit(OpCodes.Newobj, emittedCtor);
                dmIl.Emit(OpCodes.Ret);
                Delegate factoryDelegate = dm.CreateDelegate(funcJfDelegateType);

                _bindings[desc.Id] = new GeneratedEntityBinding(desc.Id, desc.Category, emittedType, factoryDelegate);
                generated++;
            }

            _logger?.Info("DynamicEntities: Emitted " + generated + " dynamic entity proxy type(s) in '" + DynamicAssemblyName + "'.");
            return generated;
        }

        private void EmitInitSyncedOverride(TypeBuilder tb, MethodInfo slotBase, MethodInfo nearestBase)
        {
            MethodBuilder mb = tb.DefineMethod(
                slotBase.Name,
                MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig | MethodAttributes.ReuseSlot,
                typeof(void),
                Type.EmptyTypes);
            ILGenerator il = mb.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, nearestBase);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, typeof(ModdedEntityRuntimeBridge).GetMethod(nameof(ModdedEntityRuntimeBridge.OnEntityInitSynced)));
            il.Emit(OpCodes.Ret);
            tb.DefineMethodOverride(mb, slotBase);
        }

        private void EmitDisposeOverride(TypeBuilder tb, MethodInfo slotBase, MethodInfo nearestBase)
        {
            MethodBuilder mb = tb.DefineMethod(
                slotBase.Name,
                MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig | MethodAttributes.ReuseSlot,
                typeof(void),
                Type.EmptyTypes);
            ILGenerator il = mb.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, typeof(ModdedEntityRuntimeBridge).GetMethod(nameof(ModdedEntityRuntimeBridge.OnEntityDisposed)));
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, nearestBase);
            il.Emit(OpCodes.Ret);
            tb.DefineMethodOverride(mb, slotBase);
        }

        private static void EmitCollectSyncedOverride(
            TypeBuilder tb,
            Type parentType,
            MethodInfo collectSyncedBase,
            MethodInfo collectorAdd,
            Type syncedSlotType,
            FieldBuilder syncSlotsField)
        {
            ParameterInfo[] ps = collectSyncedBase.GetParameters();
            Type collectorRefType = ps[0].ParameterType;

            MethodBuilder mb = tb.DefineMethod(
                collectSyncedBase.Name,
                MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig | MethodAttributes.ReuseSlot,
                typeof(void),
                new[] { collectorRefType });
            ILGenerator il = mb.GetILGenerator();

            bool slotIsValueType = syncedSlotType.IsValueType;
            bool hasPrivateSlotFields = false;

            // 1. Collect all accessible base hierarchy Lq and LP<T> fields directly via ldfld
            for (Type cur = parentType; cur != null && cur != typeof(object); cur = cur.BaseType)
            {
                FieldInfo[] fields = cur.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                for (int i = 0; i < fields.Length; i++)
                {
                    FieldInfo f = fields[i];
                    if (!ModdedEntityRuntimeBridge.IsSyncedSlotOrLpField(f.FieldType, syncedSlotType)) continue;
                    if (!f.IsPublic && !f.IsFamily && !f.IsFamilyOrAssembly)
                    {
                        hasPrivateSlotFields = true;
                        continue;
                    }

                    if (f.FieldType == syncedSlotType)
                    {
                        il.Emit(OpCodes.Ldarg_1);
                        il.Emit(OpCodes.Ldarg_0);
                        il.Emit(OpCodes.Ldfld, f);
                        if (!slotIsValueType)
                        {
                            Label skip = il.DefineLabel();
                            Label callAdd = il.DefineLabel();
                            il.Emit(OpCodes.Dup);
                            il.Emit(OpCodes.Brtrue_S, callAdd);
                            il.Emit(OpCodes.Pop);
                            il.Emit(OpCodes.Pop);
                            il.Emit(OpCodes.Br_S, skip);
                            il.MarkLabel(callAdd);
                            il.Emit(OpCodes.Call, collectorAdd);
                            il.MarkLabel(skip);
                        }
                        else
                        {
                            il.Emit(OpCodes.Call, collectorAdd);
                        }
                    }
                    else
                    {
                        // LP<T> struct -> call instance method A() returning Lq
                        MethodInfo toLq = f.FieldType.GetMethod("A", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                        if (toLq != null)
                        {
                            il.Emit(OpCodes.Ldarg_1);
                            il.Emit(OpCodes.Ldarg_0);
                            il.Emit(OpCodes.Ldflda, f);
                            il.Emit(OpCodes.Call, toLq);
                            if (!slotIsValueType)
                            {
                                Label skip = il.DefineLabel();
                                Label callAdd = il.DefineLabel();
                                il.Emit(OpCodes.Dup);
                                il.Emit(OpCodes.Brtrue_S, callAdd);
                                il.Emit(OpCodes.Pop);
                                il.Emit(OpCodes.Pop);
                                il.Emit(OpCodes.Br_S, skip);
                                il.MarkLabel(callAdd);
                                il.Emit(OpCodes.Call, collectorAdd);
                                il.MarkLabel(skip);
                            }
                            else
                            {
                                il.Emit(OpCodes.Call, collectorAdd);
                            }
                        }
                    }
                }
            }

            // 2. Collect any private base Lq / LP<T> fields safely via ModdedEntityRuntimeBridge helper
            if (hasPrivateSlotFields)
            {
                EmitAddSlotArrayLoop(
                    il,
                    () =>
                    {
                        il.Emit(OpCodes.Ldarg_0);
                        il.Emit(OpCodes.Call, typeof(ModdedEntityRuntimeBridge).GetMethod(nameof(ModdedEntityRuntimeBridge.GetPrivateBaseSyncSlots)));
                        il.Emit(OpCodes.Castclass, syncedSlotType.MakeArrayType());
                    },
                    collectorAdd,
                    syncedSlotType);
            }

            // 3. Collect custom __onrailedSyncSlots (max 14)
            if (syncSlotsField != null)
            {
                EmitAddSlotArrayLoop(
                    il,
                    () =>
                    {
                        il.Emit(OpCodes.Ldarg_0);
                        il.Emit(OpCodes.Ldfld, syncSlotsField);
                    },
                    collectorAdd,
                    syncedSlotType);
            }

            il.Emit(OpCodes.Ret);
            tb.DefineMethodOverride(mb, collectSyncedBase);
        }

        private static void EmitAddSlotArrayLoop(
            ILGenerator il,
            Action emitLoadArray,
            MethodInfo collectorAdd,
            Type syncedSlotType)
        {
            LocalBuilder arrLoc = il.DeclareLocal(syncedSlotType.MakeArrayType());
            LocalBuilder idxLoc = il.DeclareLocal(typeof(int));
            LocalBuilder elemLoc = il.DeclareLocal(syncedSlotType);
            Label loopCheck = il.DefineLabel();
            Label loopBody = il.DefineLabel();
            Label afterLoop = il.DefineLabel();

            emitLoadArray();
            il.Emit(OpCodes.Stloc, arrLoc);
            il.Emit(OpCodes.Ldloc, arrLoc);
            il.Emit(OpCodes.Brfalse_S, afterLoop);

            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Stloc, idxLoc);
            il.Emit(OpCodes.Br_S, loopCheck);

            il.MarkLabel(loopBody);
            il.Emit(OpCodes.Ldloc, arrLoc);
            il.Emit(OpCodes.Ldloc, idxLoc);
            il.Emit(OpCodes.Ldelem, syncedSlotType);
            il.Emit(OpCodes.Stloc, elemLoc);

            if (!syncedSlotType.IsValueType)
            {
                Label nextIter = il.DefineLabel();
                il.Emit(OpCodes.Ldloc, elemLoc);
                il.Emit(OpCodes.Brfalse_S, nextIter);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldloc, elemLoc);
                il.Emit(OpCodes.Call, collectorAdd);
                il.MarkLabel(nextIter);
            }
            else
            {
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldloc, elemLoc);
                il.Emit(OpCodes.Call, collectorAdd);
            }

            il.Emit(OpCodes.Ldloc, idxLoc);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stloc, idxLoc);

            il.MarkLabel(loopCheck);
            il.Emit(OpCodes.Ldloc, idxLoc);
            il.Emit(OpCodes.Ldloc, arrLoc);
            il.Emit(OpCodes.Ldlen);
            il.Emit(OpCodes.Conv_I4);
            il.Emit(OpCodes.Blt_S, loopBody);

            il.MarkLabel(afterLoop);
        }

        private void EmitWagonOverrides(TypeBuilder tb, byte virtualByte, Type hudOverlayIface)
        {
            MethodInfo getTypeEnum = _symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseGetTypeEnum);
            if (getTypeEnum != null && getTypeEnum.IsVirtual)
            {
                MethodBuilder mb = tb.DefineMethod(
                    getTypeEnum.Name,
                    MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig | MethodAttributes.ReuseSlot,
                    getTypeEnum.ReturnType,
                    Type.EmptyTypes);
                ILGenerator il = mb.GetILGenerator();
                il.Emit(OpCodes.Ldc_I4, (int)virtualByte);
                il.Emit(OpCodes.Conv_U1);
                il.Emit(OpCodes.Ret);
                tb.DefineMethodOverride(mb, getTypeEnum);
            }

            EmitVoidHookAfterBase(tb, _symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseOnAttached), nameof(ModdedEntityRuntimeBridge.OnWagonAttached));
            EmitVoidHookAfterBase(tb, _symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseOnLevelChanged), nameof(ModdedEntityRuntimeBridge.OnWagonLevelChanged));
            EmitTickHookAfterBase(tb, _symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseTick), nameof(ModdedEntityRuntimeBridge.OnWagonTick));

            MethodInfo onInteract = _symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseOnInteract);
            if (onInteract != null && onInteract.IsVirtual)
            {
                ParameterInfo[] ps = onInteract.GetParameters();
                MethodAttributes vis = onInteract.IsPublic ? MethodAttributes.Public : MethodAttributes.Family;
                MethodBuilder mb = tb.DefineMethod(
                    onInteract.Name,
                    vis | MethodAttributes.Virtual | MethodAttributes.HideBySig | MethodAttributes.ReuseSlot,
                    typeof(bool),
                    new[] { ps[0].ParameterType, ps[1].ParameterType, ps[2].ParameterType });
                ILGenerator il = mb.GetILGenerator();
                Label retTrue = il.DefineLabel();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Ldarg_3);
                il.Emit(OpCodes.Call, onInteract);
                il.Emit(OpCodes.Brtrue_S, retTrue);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Ldarg_3);
                il.Emit(OpCodes.Call, typeof(ModdedEntityRuntimeBridge).GetMethod(nameof(ModdedEntityRuntimeBridge.OnWagonInteract)));
                il.Emit(OpCodes.Ret);
                il.MarkLabel(retTrue);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Ret);
                tb.DefineMethodOverride(mb, onInteract);
            }

            MethodInfo canAcceptItem = _symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseCanAcceptItem);
            if (canAcceptItem != null && canAcceptItem.IsVirtual)
            {
                MethodBuilder mb = tb.DefineMethod(
                    canAcceptItem.Name,
                    MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig | MethodAttributes.ReuseSlot,
                    typeof(bool),
                    new[] { canAcceptItem.GetParameters()[0].ParameterType });
                ILGenerator il = mb.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Call, typeof(ModdedEntityRuntimeBridge).GetMethod(nameof(ModdedEntityRuntimeBridge.OnWagonCanAcceptItem)));
                il.Emit(OpCodes.Ret);
                tb.DefineMethodOverride(mb, canAcceptItem);
            }

            // Match vanilla BoxWagon (p.pQ::b(nn)): override DynamicObjectBase's CanHighlightOrDropItem (P.PL::b(nn)),
            // delegating to base.b(item) first for upgrade bolts (It) and falling back to OnWagonCanAcceptItem.
            Type dynBaseType = _symbols.ResolveType(SymbolKeys.Types.DynamicObjectBase);
            if (dynBaseType != null && tb.BaseType != null)
            {
                MethodInfo canHighlightDrop = null;
                MethodInfo[] wagonMethods = tb.BaseType.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);
                for (int i = 0; i < wagonMethods.Length; i++)
                {
                    MethodInfo candidate = wagonMethods[i];
                    if (!candidate.IsVirtual || candidate.ReturnType != typeof(bool)) continue;
                    ParameterInfo[] cps = candidate.GetParameters();
                    if (cps.Length != 1 || cps[0].ParameterType != dynBaseType) continue;
                    if (canAcceptItem != null && candidate == canAcceptItem) continue;
                    if (candidate.GetBaseDefinition().DeclaringType == dynBaseType)
                    {
                        canHighlightDrop = candidate;
                        break;
                    }
                }
                if (canHighlightDrop != null)
                {
                    MethodBuilder mb = tb.DefineMethod(
                        canHighlightDrop.Name,
                        MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig | MethodAttributes.ReuseSlot,
                        typeof(bool),
                        new[] { dynBaseType });
                    ILGenerator il = mb.GetILGenerator();
                    Label retTrue = il.DefineLabel();
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Call, canHighlightDrop);
                    il.Emit(OpCodes.Brtrue_S, retTrue);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Call, typeof(ModdedEntityRuntimeBridge).GetMethod(nameof(ModdedEntityRuntimeBridge.OnWagonCanAcceptItem)));
                    il.Emit(OpCodes.Ret);
                    il.MarkLabel(retTrue);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Ret);
                    tb.DefineMethodOverride(mb, canHighlightDrop);
                }
            }

            MethodInfo canAcceptComm = _symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseCanAcceptCommodity);
            if (canAcceptComm != null && canAcceptComm.IsVirtual)
            {
                MethodBuilder mb = tb.DefineMethod(
                    canAcceptComm.Name,
                    MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig | MethodAttributes.ReuseSlot,
                    typeof(bool),
                    new[] { canAcceptComm.GetParameters()[0].ParameterType });
                ILGenerator il = mb.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Call, typeof(ModdedEntityRuntimeBridge).GetMethod(nameof(ModdedEntityRuntimeBridge.OnWagonCanAcceptCommodity)));
                il.Emit(OpCodes.Ret);
                tb.DefineMethodOverride(mb, canAcceptComm);
            }

            MethodInfo tryInsert = _symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseTryInsertItem);
            if (tryInsert != null && tryInsert.IsVirtual)
            {
                ParameterInfo[] ps = tryInsert.GetParameters();
                MethodBuilder mb = tb.DefineMethod(
                    tryInsert.Name,
                    MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig | MethodAttributes.ReuseSlot,
                    typeof(bool),
                    new[] { ps[0].ParameterType, ps[1].ParameterType });
                ILGenerator il = mb.GetILGenerator();
                // Match vanilla p.pQ::A(nn, bool): delegate to base.A(item, isProbe) first so
                // native upgrade bolts (It) and base wagon interactions work identically to vanilla.
                Label retTrue = il.DefineLabel();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Call, tryInsert);
                il.Emit(OpCodes.Brtrue_S, retTrue);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Call, typeof(ModdedEntityRuntimeBridge).GetMethod(nameof(ModdedEntityRuntimeBridge.OnWagonTryInsertItem)));
                il.Emit(OpCodes.Ret);
                il.MarkLabel(retTrue);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Ret);
                tb.DefineMethodOverride(mb, tryInsert);
            }

            MethodInfo extractAt = _symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseExtractItemAt);
            if (extractAt != null && extractAt.IsVirtual)
            {
                MethodBuilder mb = tb.DefineMethod(
                    extractAt.Name,
                    MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig | MethodAttributes.ReuseSlot,
                    extractAt.ReturnType,
                    new[] { typeof(Vector3) });
                ILGenerator il = mb.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Call, typeof(ModdedEntityRuntimeBridge).GetMethod(nameof(ModdedEntityRuntimeBridge.OnWagonExtractItemAt)));
                il.Emit(OpCodes.Castclass, extractAt.ReturnType);
                il.Emit(OpCodes.Ret);
                tb.DefineMethodOverride(mb, extractAt);
            }

            EmitVoidHookAfterBase(tb, ResolveNearest(tb.BaseType, _symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseLayoutChildren)), nameof(ModdedEntityRuntimeBridge.OnWagonLayoutChildren));
            EmitVoidHookAfterBase(tb, ResolveNearest(tb.BaseType, tb.BaseType?.GetMethod("Ba", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null)), nameof(ModdedEntityRuntimeBridge.OnWagonExploded));
            EmitRenderModelOverride(tb, ResolveNearest(tb.BaseType, _symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseRenderModel)), nameof(ModdedEntityRuntimeBridge.OnWagonRenderModel));

            MethodInfo emitLight = _symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseEmitLight);
            if (emitLight != null && emitLight.IsVirtual)
            {
                ParameterInfo[] ps = emitLight.GetParameters();
                MethodBuilder mb = tb.DefineMethod(
                    emitLight.Name,
                    MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig | MethodAttributes.ReuseSlot,
                    typeof(void),
                    new[] { ps[0].ParameterType, ps[1].ParameterType });
                ILGenerator il = mb.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Call, emitLight);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Call, typeof(ModdedEntityRuntimeBridge).GetMethod(nameof(ModdedEntityRuntimeBridge.OnWagonEmitLight)));
                il.Emit(OpCodes.Ret);
                tb.DefineMethodOverride(mb, emitLight);
            }

            if (hudOverlayIface != null)
            {
                MethodInfo[] ifaceMethods = hudOverlayIface.GetMethods();
                if (ifaceMethods.Length == 1 && ifaceMethods[0].GetParameters().Length == 1)
                {
                    MethodInfo drawHud = ifaceMethods[0];
                    MethodBuilder mb = tb.DefineMethod(
                        drawHud.Name,
                        MethodAttributes.Public | MethodAttributes.Final | MethodAttributes.HideBySig | MethodAttributes.NewSlot | MethodAttributes.Virtual,
                        typeof(void),
                        new[] { drawHud.GetParameters()[0].ParameterType });
                    ILGenerator il = mb.GetILGenerator();
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Call, typeof(ModdedEntityRuntimeBridge).GetMethod(nameof(ModdedEntityRuntimeBridge.OnWagonDrawHud)));
                    il.Emit(OpCodes.Ret);
                    tb.DefineMethodOverride(mb, drawHud);
                }
            }
        }

        private void EmitLocomotiveOverrides(TypeBuilder tb)
        {
            MethodInfo wagonTick = _symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseTick);
            if (wagonTick != null && wagonTick.IsVirtual)
            {
                MethodInfo locoTick = ResolveOverrideOnHierarchy(tb.BaseType, wagonTick.Name, wagonTick.GetParameters());
                EmitTickHookAfterBase(tb, locoTick ?? wagonTick, nameof(ModdedEntityRuntimeBridge.OnLocomotiveTick));
            }
            MethodInfo wagonRender = _symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseRenderModel);
            if (wagonRender != null && wagonRender.IsVirtual)
            {
                MethodInfo locoRender = ResolveOverrideOnHierarchy(tb.BaseType, wagonRender.Name, wagonRender.GetParameters());
                EmitRenderModelOverride(tb, locoRender ?? wagonRender, nameof(ModdedEntityRuntimeBridge.OnLocomotiveRenderModel));
            }
        }

        private void EmitSimpleTickOverride(TypeBuilder tb, Type parentType, string bridgeMethodName)
        {
            Type simCtx = _symbols.ResolveType(SymbolKeys.Types.SimContext);
            if (simCtx == null) return;
            MethodInfo tickMethod = null;
            for (Type cur = parentType; cur != null && cur != typeof(object); cur = cur.BaseType)
            {
                foreach (MethodInfo m in cur.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (!m.IsVirtual || m.ReturnType != typeof(void)) continue;
                    ParameterInfo[] ps = m.GetParameters();
                    if (ps.Length == 1 && ps[0].ParameterType == simCtx && (m.IsPublic || m.IsFamily || m.IsFamilyOrAssembly))
                    {
                        tickMethod = m;
                        break;
                    }
                }
                if (tickMethod != null) break;
            }
            if (tickMethod != null)
            {
                EmitTickHookAfterBase(tb, tickMethod, bridgeMethodName);
            }
        }

        private static MethodInfo ResolveNearest(Type startType, MethodInfo baseMethod)
        {
            if (baseMethod == null) return null;
            return ResolveOverrideOnHierarchy(startType, baseMethod.Name, baseMethod.GetParameters()) ?? baseMethod;
        }

        private static MethodInfo ResolveOverrideOnHierarchy(Type startType, string name, ParameterInfo[] matchParams)
        {
            var pTypes = new Type[matchParams.Length];
            for (int i = 0; i < matchParams.Length; i++) pTypes[i] = matchParams[i].ParameterType;
            for (Type cur = startType; cur != null && cur != typeof(object); cur = cur.BaseType)
            {
                MethodInfo m = cur.GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly, null, pTypes, null);
                if (m != null && m.IsVirtual && (m.IsPublic || m.IsFamily || m.IsFamilyOrAssembly))
                {
                    return m;
                }
            }
            return null;
        }

        private static void EmitVoidHookAfterBase(TypeBuilder tb, MethodInfo baseMethod, string bridgeMethodName)
        {
            if (baseMethod == null || !baseMethod.IsVirtual || baseMethod.GetParameters().Length != 0) return;
            if (!baseMethod.IsPublic && !baseMethod.IsFamily && !baseMethod.IsFamilyOrAssembly) return;
            MethodAttributes vis = baseMethod.IsPublic ? MethodAttributes.Public : MethodAttributes.Family;
            MethodBuilder mb = tb.DefineMethod(
                baseMethod.Name,
                vis | MethodAttributes.Virtual | MethodAttributes.HideBySig | MethodAttributes.ReuseSlot,
                typeof(void),
                Type.EmptyTypes);
            ILGenerator il = mb.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, baseMethod);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, typeof(ModdedEntityRuntimeBridge).GetMethod(bridgeMethodName));
            il.Emit(OpCodes.Ret);
            tb.DefineMethodOverride(mb, baseMethod);
        }

        private static void EmitTickHookAfterBase(TypeBuilder tb, MethodInfo baseMethod, string bridgeMethodName)
        {
            if (baseMethod == null || !baseMethod.IsVirtual || baseMethod.GetParameters().Length != 1) return;
            MethodAttributes vis = baseMethod.IsPublic ? MethodAttributes.Public : MethodAttributes.Family;
            MethodBuilder mb = tb.DefineMethod(
                baseMethod.Name,
                vis | MethodAttributes.Virtual | MethodAttributes.HideBySig | MethodAttributes.ReuseSlot,
                typeof(void),
                new[] { baseMethod.GetParameters()[0].ParameterType });
            ILGenerator il = mb.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, baseMethod);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, typeof(ModdedEntityRuntimeBridge).GetMethod(bridgeMethodName));
            il.Emit(OpCodes.Ret);
            tb.DefineMethodOverride(mb, baseMethod);
        }

        private static void EmitRenderModelOverride(TypeBuilder tb, MethodInfo baseMethod, string bridgeMethodName)
        {
            if (baseMethod == null || !baseMethod.IsVirtual) return;
            ParameterInfo[] ps = baseMethod.GetParameters();
            if (ps.Length != 4) return;
            MethodBuilder mb = tb.DefineMethod(
                baseMethod.Name,
                MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig | MethodAttributes.ReuseSlot,
                typeof(void),
                new[] { ps[0].ParameterType, ps[1].ParameterType, ps[2].ParameterType, ps[3].ParameterType });
            ILGenerator il = mb.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldarg_3);
            il.Emit(OpCodes.Ldarg, 4);
            il.Emit(OpCodes.Call, baseMethod);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldarg_3);
            il.Emit(OpCodes.Ldarg, 4);
            il.Emit(OpCodes.Conv_I4);
            il.Emit(OpCodes.Call, typeof(ModdedEntityRuntimeBridge).GetMethod(bridgeMethodName));
            il.Emit(OpCodes.Ret);
            tb.DefineMethodOverride(mb, baseMethod);
        }

        private void EnsureModuleBuilder()
        {
            if (_moduleBuilder != null) return;

            var asmName = new AssemblyName(DynamicAssemblyName)
            {
                Version = new Version(0, 1, 0, 0)
            };
            _assemblyBuilder = AppDomain.CurrentDomain.DefineDynamicAssembly(asmName, AssemblyBuilderAccess.Run);
            _moduleBuilder = _assemblyBuilder.DefineDynamicModule(DynamicAssemblyName + ".dll");
        }

        private Type ResolveParentType(ReplicableEntityCategory category)
        {
            switch (category)
            {
                case ReplicableEntityCategory.Wagon:
                    return RequireType(SymbolKeys.Types.WagonBase);
                case ReplicableEntityCategory.Locomotive:
                    return RequireType(SymbolKeys.Types.LocomotiveBase);
                case ReplicableEntityCategory.Item:
                case ReplicableEntityCategory.Entity:
                    return RequireType(SymbolKeys.Types.ItemPropBase);
                case ReplicableEntityCategory.Tile:
                    return RequireType(SymbolKeys.Types.TileBase);
                default:
                    throw new ArgumentOutOfRangeException(nameof(category), "Unsupported ReplicableEntityCategory: " + category);
            }
        }

        private void EmitBaseConstructorCall(
            ILGenerator il,
            ReplicableEntityDescriptor desc,
            ConstructorInfo wagonBaseCtor,
            ConstructorInfo locoBaseCtor,
            ConstructorInfo itemPropBaseCtor,
            ConstructorInfo colliderRadiusCtor,
            ConstructorInfo tileBaseCtor)
        {
            switch (desc.Category)
            {
                case ReplicableEntityCategory.Wagon:
                {
                    var def = (WagonDefinition)desc.Definition;
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldstr, FallbackVanillaWagonModel);
                    il.Emit(OpCodes.Ldc_R4, def.Footprint.X);
                    il.Emit(OpCodes.Ldc_R4, def.Footprint.Y);
                    il.Emit(OpCodes.Ldc_I4_1); // j.je.BEd = 1 (replicated)
                    il.Emit(OpCodes.Call, wagonBaseCtor);

                    FieldInfo maxLevelField = _symbols.ResolveField(SymbolKeys.Fields.WagonBaseMaxLevel);
                    if (maxLevelField != null && maxLevelField.IsPublic)
                    {
                        il.Emit(OpCodes.Ldarg_0);
                        il.Emit(OpCodes.Ldc_I4, Math.Max(0, def.MaxLevel - 1));
                        il.Emit(OpCodes.Stfld, maxLevelField);
                    }

                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Call, typeof(ModdedEntityRuntimeBridge).GetMethod(nameof(ModdedEntityRuntimeBridge.OnWagonConstructed)));
                    il.Emit(OpCodes.Ret);
                    break;
                }
                case ReplicableEntityCategory.Locomotive:
                {
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Call, locoBaseCtor);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Call, typeof(ModdedEntityRuntimeBridge).GetMethod(nameof(ModdedEntityRuntimeBridge.OnEntityConstructed)));
                    il.Emit(OpCodes.Ret);
                    break;
                }
                case ReplicableEntityCategory.Item:
                {
                    var def = (ItemDefinition)desc.Definition;
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldc_R4, 0f);
                    il.Emit(OpCodes.Ldc_R4, 0.5f);
                    il.Emit(OpCodes.Ldc_R4, 0f);
                    il.Emit(OpCodes.Ldc_R4, def.CollisionRadius);
                    il.Emit(OpCodes.Newobj, colliderRadiusCtor);
                    il.Emit(OpCodes.Call, itemPropBaseCtor);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Call, typeof(ModdedEntityRuntimeBridge).GetMethod(nameof(ModdedEntityRuntimeBridge.OnEntityConstructed)));
                    il.Emit(OpCodes.Ret);
                    break;
                }
                case ReplicableEntityCategory.Entity:
                {
                    var def = (EntityDefinition)desc.Definition;
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldc_R4, def.Size.X);
                    il.Emit(OpCodes.Ldc_R4, def.Size.Y);
                    il.Emit(OpCodes.Ldc_R4, 0f);
                    il.Emit(OpCodes.Ldc_R4, def.CollisionRadius);
                    il.Emit(OpCodes.Newobj, colliderRadiusCtor);
                    il.Emit(OpCodes.Call, itemPropBaseCtor);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Call, typeof(ModdedEntityRuntimeBridge).GetMethod(nameof(ModdedEntityRuntimeBridge.OnEntityConstructed)));
                    il.Emit(OpCodes.Ret);
                    break;
                }
                case ReplicableEntityCategory.Tile:
                {
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldc_I4_1); // j.je.BEd = 1 (replicated)
                    il.Emit(OpCodes.Call, tileBaseCtor);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Call, typeof(ModdedEntityRuntimeBridge).GetMethod(nameof(ModdedEntityRuntimeBridge.OnEntityConstructed)));
                    il.Emit(OpCodes.Ret);
                    break;
                }
                default:
                    throw new ArgumentOutOfRangeException();
            }
        }

        private static void EmitProxyInterfaceMembers(
            TypeBuilder tb,
            ResourceId id,
            ReplicableEntityCategory category,
            ConstructorInfo resourceIdCtor,
            MethodInfo getDefIdInterface,
            MethodInfo getCategoryInterface,
            MethodInfo getSlotsInterface,
            MethodInfo setSlotsInterface,
            FieldBuilder syncSlotsField,
            Type syncedSlotType)
        {
            MethodBuilder getDefMb = tb.DefineMethod(
                "get_DefinitionId",
                MethodAttributes.Public | MethodAttributes.Final | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.NewSlot | MethodAttributes.Virtual,
                typeof(ResourceId),
                Type.EmptyTypes);
            ILGenerator defIl = getDefMb.GetILGenerator();
            defIl.Emit(OpCodes.Ldstr, id.Namespace);
            defIl.Emit(OpCodes.Ldstr, id.Path);
            defIl.Emit(OpCodes.Newobj, resourceIdCtor);
            defIl.Emit(OpCodes.Ret);
            tb.DefineMethodOverride(getDefMb, getDefIdInterface);
            tb.DefineProperty(nameof(IModdedEntityProxy.DefinitionId), PropertyAttributes.None, typeof(ResourceId), null).SetGetMethod(getDefMb);

            MethodBuilder getCatMb = tb.DefineMethod(
                "get_Category",
                MethodAttributes.Public | MethodAttributes.Final | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.NewSlot | MethodAttributes.Virtual,
                typeof(ReplicableEntityCategory),
                Type.EmptyTypes);
            ILGenerator catIl = getCatMb.GetILGenerator();
            catIl.Emit(OpCodes.Ldc_I4, (int)category);
            catIl.Emit(OpCodes.Ret);
            tb.DefineMethodOverride(getCatMb, getCategoryInterface);
            tb.DefineProperty(nameof(IModdedEntityProxy.Category), PropertyAttributes.None, typeof(ReplicableEntityCategory), null).SetGetMethod(getCatMb);

            MethodBuilder getSlotsMb = tb.DefineMethod(
                nameof(IModdedEntityProxy.GetModdedSyncSlots),
                MethodAttributes.Public | MethodAttributes.Final | MethodAttributes.HideBySig | MethodAttributes.NewSlot | MethodAttributes.Virtual,
                typeof(Array),
                Type.EmptyTypes);
            ILGenerator gsIl = getSlotsMb.GetILGenerator();
            if (syncSlotsField != null)
            {
                gsIl.Emit(OpCodes.Ldarg_0);
                gsIl.Emit(OpCodes.Ldfld, syncSlotsField);
            }
            else
            {
                gsIl.Emit(OpCodes.Ldnull);
            }
            gsIl.Emit(OpCodes.Ret);
            tb.DefineMethodOverride(getSlotsMb, getSlotsInterface);

            MethodBuilder setSlotsMb = tb.DefineMethod(
                nameof(IModdedEntityProxy.SetModdedSyncSlots),
                MethodAttributes.Public | MethodAttributes.Final | MethodAttributes.HideBySig | MethodAttributes.NewSlot | MethodAttributes.Virtual,
                typeof(void),
                new[] { typeof(Array) });
            ILGenerator ssIl = setSlotsMb.GetILGenerator();
            if (syncSlotsField != null && syncedSlotType != null)
            {
                ssIl.Emit(OpCodes.Ldarg_0);
                ssIl.Emit(OpCodes.Ldarg_1);
                ssIl.Emit(OpCodes.Castclass, syncedSlotType.MakeArrayType());
                ssIl.Emit(OpCodes.Stfld, syncSlotsField);
            }
            ssIl.Emit(OpCodes.Ret);
            tb.DefineMethodOverride(setSlotsMb, setSlotsInterface);
        }

        private static void EmitAbstractMethodStubs(TypeBuilder tb, Type parentType)
        {
            var concreteBaseDefinitions = new HashSet<MethodInfo>();
            var abstractMethods = new List<MethodInfo>();

            for (Type cur = parentType; cur != null && cur != typeof(object); cur = cur.BaseType)
            {
                MethodInfo[] methods = cur.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                for (int i = 0; i < methods.Length; i++)
                {
                    MethodInfo m = methods[i];
                    if (!m.IsVirtual) continue;
                    MethodInfo baseDef = m.GetBaseDefinition();
                    if (!m.IsAbstract)
                    {
                        concreteBaseDefinitions.Add(baseDef);
                    }
                    else if (!concreteBaseDefinitions.Contains(baseDef))
                    {
                        abstractMethods.Add(m);
                        concreteBaseDefinitions.Add(baseDef);
                    }
                }
            }

            for (int i = 0; i < abstractMethods.Count; i++)
            {
                MethodInfo abs = abstractMethods[i];
                if (!abs.IsPublic && !abs.IsFamily && !abs.IsFamilyOrAssembly)
                {
                    throw new InvalidOperationException(
                        "DynamicEntities: Cannot override internal abstract method '" + abs.DeclaringType.FullName + "::" + abs.Name + "'.");
                }

                ParameterInfo[] ps = abs.GetParameters();
                var paramTypes = new Type[ps.Length];
                for (int p = 0; p < ps.Length; p++) paramTypes[p] = ps[p].ParameterType;

                MethodAttributes vis = abs.IsPublic
                    ? MethodAttributes.Public
                    : (abs.IsFamilyOrAssembly ? MethodAttributes.FamORAssem : MethodAttributes.Family);

                MethodBuilder mb = tb.DefineMethod(
                    abs.Name,
                    vis | MethodAttributes.Virtual | MethodAttributes.HideBySig | MethodAttributes.ReuseSlot,
                    abs.ReturnType,
                    paramTypes);

                ILGenerator il = mb.GetILGenerator();
                for (int p = 0; p < ps.Length; p++)
                {
                    if (ps[p].ParameterType.IsByRef && ps[p].IsOut)
                    {
                        Type elem = ps[p].ParameterType.GetElementType();
                        il.Emit(OpCodes.Ldarg, p + 1);
                        il.Emit(OpCodes.Initobj, elem);
                    }
                }

                if (abs.ReturnType != typeof(void))
                {
                    LocalBuilder retLocal = il.DeclareLocal(abs.ReturnType);
                    il.Emit(OpCodes.Ldloca_S, retLocal);
                    il.Emit(OpCodes.Initobj, abs.ReturnType);
                    il.Emit(OpCodes.Ldloc, retLocal);
                }

                il.Emit(OpCodes.Ret);
                tb.DefineMethodOverride(mb, abs);
            }
        }

        private string BuildUniqueClrTypeName(ReplicableEntityCategory category, ResourceId id)
        {
            var sb = new StringBuilder();
            sb.Append(DynamicTypeNamespace).Append('.').Append(category).Append("__").Append(id.Namespace).Append("__");

            for (int i = 0; i < id.Path.Length; i++)
            {
                char c = id.Path[i];
                if (char.IsLetterOrDigit(c) || c == '_')
                {
                    sb.Append(c);
                }
                else if (c == '/')
                {
                    sb.Append("__");
                }
                else
                {
                    sb.Append('_');
                }
            }

            string baseCandidate = sb.ToString();
            string candidate = baseCandidate;
            int salt = 0;
            while (!_usedTypeNames.Add(candidate))
            {
                string hash = XxHash64.ComputeHex(Encoding.UTF8.GetBytes(category + ":" + id + ":" + salt++));
                candidate = baseCandidate + "_" + hash;
            }

            return candidate;
        }

        private Type RequireType(string key)
        {
            Type t = _symbols.ResolveType(key);
            if (t == null)
            {
                throw new InvalidOperationException("DynamicEntities: Required runtime type symbol '" + key + "' could not be resolved.");
            }
            return t;
        }

        private ConstructorInfo RequireCtor(string key)
        {
            ConstructorInfo c = _symbols.ResolveConstructor(key);
            if (c == null || (!c.IsPublic && !c.IsFamily && !c.IsFamilyOrAssembly))
            {
                throw new InvalidOperationException("DynamicEntities: Required accessible constructor symbol '" + key + "' could not be resolved.");
            }
            return c;
        }
    }
}
