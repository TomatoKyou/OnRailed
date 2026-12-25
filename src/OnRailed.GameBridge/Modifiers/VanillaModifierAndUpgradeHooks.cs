using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Newtonsoft.Json.Linq;
using OnRailed.Api;
using OnRailed.Api.Content;
using OnRailed.Api.Modifiers;
using OnRailed.GameBridge.Entities;
using OnRailed.GameBridge.Symbols;
using OnRailed.Runtime;
using OnRailed.Runtime.Network;
using OnRailed.Runtime.Persistence;

namespace OnRailed.GameBridge.Modifiers
{
    /// <summary>
    /// Installs M5 hooks for static locomotive/wagon modifiers (§5.4.1), Lv.4+ extended upgrade tiers,
    /// shop candidate injection and offer pricing (§5.4.2), attachable wagon modules (§5.4.3),
    /// runtime temporary synergy modifiers, vanilla wagon visual/light/particle/HUD overlays,
    /// save sidecar v2 snapshot/restore, and Event 181/182 wagon extension replication.
    /// </summary>
    public static class VanillaModifierAndUpgradeHooks
    {
        private static RuntimeSession _session;
        private static SymbolBindingManager _symbols;
        private static DynamicEntityTypeGenerator _generator;
        private static IModLogger _logger;

        private static FieldInfo _wagonMaxLevelField;
        private static FieldInfo _wagonMaxLevelCacheField;
        private static FieldInfo _wagonModelField;
        private static FieldInfo _wagonLevelField;
        private static FieldInfo _wagonEffectiveLevelField;
        private static FieldInfo _wagonOverheatField;
        private static MethodInfo _wagonGetTypeEnum;
        private static MethodInfo _wagonGetLevel;
        private static MethodInfo _wagonGetEffectiveLevel;
        private static MethodInfo _wagonSetMaxOverheat;
        private static MethodInfo _wagonGetMaxOverheat;
        private static MethodInfo _wagonGetOverheat;
        private static MethodInfo _wagonGetTrain;
        private static MethodInfo _wagonRecalcAdjacency;
        private static MethodInfo _wagonOnLevelChanged;

        private static Type _wagonTypeEnum;
        private static Type _shopOfferBaseType;
        private static Type _shopWagonOfferType;
        private static FieldInfo _shopOfferPriceField;
        private static FieldInfo _shopManagerOffersField;
        private static MethodInfo _shopOfferGetTargetWagonMethod;
        private static MethodInfo _shopOfferGetLevelMethod;
        private static MethodInfo _shopOfferSetLevelMethod;
        private static MethodInfo _shopOfferGetTypeEnumMethod;
        private static MethodInfo _shopOfferSetPurchasedMethod;
        private static MethodInfo _shopOfferSetTargetWagonMethod;
        private static MethodInfo _shopOfferBindPedestalMethod;
        private static MethodInfo _shopOfferRefreshMethod;
        private static MethodInfo _shopUpgradeRefreshMethod;
        private static FieldInfo _shopWagonPriceOffsetField;
        private static ConstructorInfo _shopWagonOfferCtor;
        private static ConstructorInfo _shopUpgradeOfferCtor;
        private static MethodInfo _lightAddMethod;
        private static FieldInfo _renderCtxGrField;
        private static FieldInfo _botSortFloatField;
        private static FieldInfo _botSortWagonField;
        private static Type _boxWagonType;
        private static Type _dynamiteWagonType;

        private static readonly List<VanillaCarriageExtensionWireEntry> PendingDeltaBatch =
            new List<VanillaCarriageExtensionWireEntry>();
        private static readonly object DeltaLock = new object();
        private static int _frameTicksSinceDeltaFlush;
        private static long _globalTick;
        private static MethodInfo _createByTypeTrampoline;
        private static VanillaTrainExtensionsSaveData _deferredRestoreExtensions;

        [ThreadStatic]
        private static float _locoOverheatBeforeTick;
        [ThreadStatic]
        private static bool _inVisualLevelClamp;
        [ThreadStatic]
        private static int _clampedTrueZeroIndexedLevel;

        public static object ResolveOrCreateVirtualWagon(byte hh)
        {
            if (_session == null) return null;
            if (_session.IdMapping.TryGetWagonResourceByVirtualByte(hh, out ResourceId customWagonId))
            {
                return ModdedEntityRuntimeBridge.CreateCustomEntity(customWagonId);
            }
            return null;
        }

        internal static void ResetDeltaQueue()
        {
            lock (DeltaLock)
            {
                PendingDeltaBatch.Clear();
                _frameTicksSinceDeltaFlush = 0;
                _deferredRestoreExtensions = null;
            }
        }

        internal static void DeferRestoreExtensions(VanillaTrainExtensionsSaveData data)
        {
            if (data == null || data.Carriages == null || data.Carriages.Count == 0) return;
            lock (DeltaLock)
            {
                _deferredRestoreExtensions = data;
            }
        }

        private static void TryFlushDeferredRestoreExtensions()
        {
            VanillaTrainExtensionsSaveData pending;
            lock (DeltaLock)
            {
                pending = _deferredRestoreExtensions;
                if (pending == null) return;
                if (GameWorldContextWrapper.Current().Trains.Count == 0) return;
                _deferredRestoreExtensions = null;
            }

            try
            {
                RestoreExtensionsFromSave(pending);
                _session?.Multiplayer.BroadcastUpdatedRegistrySync();
                _logger?.Info("SaveSidecar: Applied deferred restore of " + pending.Carriages.Count + " vanilla carriage extension record(s).");
            }
            catch (Exception ex)
            {
                _logger?.Warn("SaveSidecar: Deferred restore of vanilla carriage extensions failed: " + ex.Message);
            }
        }

        internal static void OnFrameTick()
        {
            TryFlushDeferredRestoreExtensions();
            if (++_frameTicksSinceDeltaFlush >= 3)
            {
                _frameTicksSinceDeltaFlush = 0;
                FlushPendingDeltas();
            }
        }

        internal static int Install(
            Harmony harmony,
            RuntimeSession session,
            SymbolBindingManager symbols,
            DynamicEntityTypeGenerator generator,
            IModLogger logger,
            out bool essentialOk)
        {
            _session = session;
            _symbols = symbols;
            _generator = generator;
            _logger = logger;
            _clampedTrueZeroIndexedLevel = -1;

            _wagonMaxLevelField = symbols.ResolveField(SymbolKeys.Fields.WagonBaseMaxLevel);
            _wagonMaxLevelCacheField = symbols.ResolveField(SymbolKeys.Fields.WagonBaseMaxLevelCache);
            _wagonModelField = symbols.ResolveField(SymbolKeys.Fields.DynamicObjectModel);
            _wagonLevelField = symbols.ResolveField(SymbolKeys.Fields.WagonBaseLevel);
            _wagonEffectiveLevelField = symbols.ResolveField(SymbolKeys.Fields.WagonBaseEffectiveLevel);
            _wagonOverheatField = symbols.ResolveField(SymbolKeys.Fields.WagonBaseOverheat);
            _wagonGetTypeEnum = symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseGetTypeEnum);
            _wagonSetMaxOverheat = symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseSetMaxOverheat);
            _wagonRecalcAdjacency = symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseRecalculateAdjacency);
            _wagonOnLevelChanged = symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseOnLevelChanged);
            _wagonTypeEnum = symbols.ResolveType(SymbolKeys.Types.WagonTypeEnum);

            Type wagonBase = symbols.ResolveType(SymbolKeys.Types.WagonBase);
            if (wagonBase != null)
            {
                _wagonGetLevel = wagonBase.GetMethod("BE", BindingFlags.Instance | BindingFlags.Public);
                _wagonGetEffectiveLevel = wagonBase.GetMethod("Be", BindingFlags.Instance | BindingFlags.Public);
                _wagonGetMaxOverheat = wagonBase.GetMethod("Bi", BindingFlags.Instance | BindingFlags.Public);
                _wagonGetOverheat = wagonBase.GetMethod("BJ", BindingFlags.Instance | BindingFlags.Public);
                _wagonGetTrain = wagonBase.GetMethod("Bg", BindingFlags.Instance | BindingFlags.Public);
            }

            _shopOfferPriceField = symbols.ResolveField(SymbolKeys.Fields.ShopOfferPrice);
            _shopManagerOffersField = symbols.ResolveField(SymbolKeys.Fields.ShopManagerOffers);
            _shopWagonOfferCtor = symbols.ResolveConstructor(SymbolKeys.Methods.ShopWagonOfferCtor);
            _shopUpgradeOfferCtor = symbols.ResolveConstructor(SymbolKeys.Methods.ShopUpgradeOfferCtor);
            _lightAddMethod = symbols.ResolveMethod(SymbolKeys.Methods.LightSystemAddLight);
            _shopOfferBaseType = symbols.ResolveType(SymbolKeys.Types.ShopOfferBase);
            _shopWagonOfferType = symbols.ResolveType(SymbolKeys.Types.ShopWagonOffer);

            if (_shopOfferBaseType != null)
            {
                _shopOfferGetLevelMethod = _shopOfferBaseType.GetMethod("BJ", BindingFlags.Instance | BindingFlags.Public);
                _shopOfferSetLevelMethod = _shopOfferBaseType.GetMethod("c", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(int) }, null);
                _shopOfferSetPurchasedMethod = _shopOfferBaseType.GetMethod("D", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(bool) }, null);
                _shopOfferBindPedestalMethod = _shopOfferBaseType.GetMethod("Bk", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                _shopOfferGetTypeEnumMethod = _shopOfferBaseType.GetMethod("Bj", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                _shopOfferGetTargetWagonMethod = _shopOfferBaseType.GetMethod("BK", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                _shopOfferSetTargetWagonMethod = _shopOfferBaseType.GetMethod("a", BindingFlags.Instance | BindingFlags.Public, null, new[] { wagonBase }, null);
            }
            if (_shopWagonOfferType != null)
            {
                if (_shopOfferGetTypeEnumMethod == null)
                    _shopOfferGetTypeEnumMethod = _shopWagonOfferType.GetMethod("Bj", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                if (_shopOfferGetTargetWagonMethod == null)
                    _shopOfferGetTargetWagonMethod = _shopWagonOfferType.GetMethod("BK", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                if (_shopOfferSetTargetWagonMethod == null)
                    _shopOfferSetTargetWagonMethod = _shopWagonOfferType.GetMethod("a", BindingFlags.Instance | BindingFlags.Public, null, new[] { wagonBase }, null);
                _shopWagonPriceOffsetField = _shopWagonOfferType.GetField("cXI", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                _shopOfferRefreshMethod = symbols.ResolveMethod(SymbolKeys.Methods.ShopWagonOfferRefresh);
            }
            _shopUpgradeRefreshMethod = symbols.ResolveMethod(SymbolKeys.Methods.ShopUpgradeOfferRefresh);

            Type renderCtx = symbols.ResolveType(SymbolKeys.Types.RenderContext);
            if (renderCtx != null)
            {
                _renderCtxGrField = renderCtx.GetField("Bpm", BindingFlags.Instance | BindingFlags.Public);
            }

            // Wire RuntimeSession save/wire/restore delegates for vanilla carriage extensions
            session.VanillaExtensionSaveSnapshotProvider = SnapshotExtensionsForSave;
            session.VanillaExtensionWireExporter = ExportExtensionsForWire;
            session.VanillaExtensionWireApplier = ApplyExtensionsFromWire;
            session.VanillaExtensionClearHandler = ClearRemoteExtensions;
            session.PendingSaveExtensionRestorer = RestoreExtensionsFromSave;

            int patched = 0;

            // 1. Train & Locomotive modifiers (Priority.High so modifiers run before EventBus TrainSpeedCalculatingEvent)
            MethodInfo trainSpeed = symbols.ResolveMethod(SymbolKeys.Methods.TrainCalculateSpeed);
            var speedPostfix = new HarmonyMethod(typeof(VanillaModifierAndUpgradeHooks), nameof(OnTrainSpeedPostfix));
            speedPostfix.priority = Priority.High;
            bool speedOk = trainSpeed != null && MethodLookup.TryPatch(
                harmony, trainSpeed, null, speedPostfix, logger,
                "M5: " + symbols.DescribeMethod(SymbolKeys.Methods.TrainCalculateSpeed) + " [locomotive speed modifiers]");
            if (speedOk) patched++;

            MethodInfo maxCars = symbols.ResolveMethod(SymbolKeys.Methods.TrainEntityGetMaxCarriages);
            bool maxCarsOk = maxCars != null && MethodLookup.TryPatch(
                harmony, maxCars, null, new HarmonyMethod(typeof(VanillaModifierAndUpgradeHooks), nameof(OnTrainMaxCarriagesPostfix)), logger,
                "M5: " + symbols.DescribeMethod(SymbolKeys.Methods.TrainEntityGetMaxCarriages) + " [MaxCarriageCount modifier]");
            if (maxCarsOk) patched++;

            MethodInfo locoTick = symbols.ResolveMethod(SymbolKeys.Methods.LocomotiveEngineTick);
            if (locoTick != null && MethodLookup.TryPatch(
                harmony, locoTick,
                new HarmonyMethod(typeof(VanillaModifierAndUpgradeHooks), nameof(OnLocoEngineTickPrefix)),
                new HarmonyMethod(typeof(VanillaModifierAndUpgradeHooks), nameof(OnLocoEngineTickPostfix)),
                logger,
                "M5: " + symbols.DescribeMethod(SymbolKeys.Methods.LocomotiveEngineTick) + " [OverheatRate/OverheatCapacity modifiers]"))
            {
                patched++;
            }

            MethodInfo setOverheat = symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseSetOverheat);
            if (setOverheat != null && MethodLookup.TryPatch(
                harmony, setOverheat,
                new HarmonyMethod(typeof(VanillaModifierAndUpgradeHooks), nameof(OnWagonSetOverheatPrefix)),
                null, logger,
                "M5: " + symbols.DescribeMethod(SymbolKeys.Methods.WagonBaseSetOverheat) + " [CoolingEfficiency modifier]"))
            {
                patched++;
            }

            MethodInfo startMove = symbols.ResolveMethod(SymbolKeys.Methods.TrainEntityStartMoving);
            if (startMove != null && MethodLookup.TryPatch(
                harmony, startMove, null,
                new HarmonyMethod(typeof(VanillaModifierAndUpgradeHooks), nameof(OnTrainStartMovingPostfix)), logger,
                "M5: " + symbols.DescribeMethod(SymbolKeys.Methods.TrainEntityStartMoving) + " [LocomotiveBehavior.OnStartMoving]"))
            {
                patched++;
            }

            MethodInfo stopMove = symbols.ResolveMethod(SymbolKeys.Methods.TrainEntityStopMoving);
            if (stopMove != null && MethodLookup.TryPatch(
                harmony, stopMove, null,
                new HarmonyMethod(typeof(VanillaModifierAndUpgradeHooks), nameof(OnTrainStopMovingPostfix)), logger,
                "M5: " + symbols.DescribeMethod(SymbolKeys.Methods.TrainEntityStopMoving) + " [LocomotiveBehavior.OnStopMoving]"))
            {
                patched++;
            }

            // Clean up modules/emitters when ANY wagon (vanilla or custom) is disposed
            MethodInfo entityDispose = symbols.ResolveMethod(SymbolKeys.Methods.EntityBaseDispose);
            if (entityDispose != null && MethodLookup.TryPatch(
                harmony, entityDispose,
                new HarmonyMethod(typeof(VanillaModifierAndUpgradeHooks), nameof(OnEntityDisposePrefix)),
                null, logger,
                "M5: " + symbols.DescribeMethod(SymbolKeys.Methods.EntityBaseDispose) + " [cleanup wagon modules & emitters]"))
            {
                patched++;
            }

            // 2. WagonBase lifecycle, Lv.4+ caps, exact-typed factory trampoline, adjacency, overlays, lights & particles
            ConstructorInfo wagonCtor = symbols.ResolveConstructor(SymbolKeys.Methods.WagonBaseCtor);
            bool wagonCtorOk = wagonCtor != null && MethodLookup.TryPatch(
                harmony, wagonCtor, null,
                new HarmonyMethod(typeof(VanillaModifierAndUpgradeHooks), nameof(OnWagonBaseCtorPostfix)), logger,
                "M5: " + symbols.DescribeMethod(SymbolKeys.Methods.WagonBaseCtor) + " [Lv.4+ MaxLevel & OverheatThreshold]");
            if (wagonCtorOk) patched++;

            MethodInfo createByType = symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseCreateByType);
            bool createByTypeOk = false;
            if (createByType != null && wagonBase != null && _wagonTypeEnum != null)
            {
                _createByTypeTrampoline = EmitCreateByTypePostfixTrampoline(wagonBase, _wagonTypeEnum);
                createByTypeOk = MethodLookup.TryPatch(
                    harmony, createByType, null,
                    new HarmonyMethod(_createByTypeTrampoline), logger,
                    "M5: " + symbols.DescribeMethod(SymbolKeys.Methods.WagonBaseCreateByType) + " [typed passthrough trampoline for virtual bytes 32..191]");
                if (createByTypeOk) patched++;
            }

            MethodInfo getMaxLvl1 = symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseGetCachedMaxLevel);
            if (getMaxLvl1 != null && MethodLookup.TryPatch(
                harmony, getMaxLvl1, null,
                new HarmonyMethod(typeof(VanillaModifierAndUpgradeHooks), nameof(OnGetCachedMaxLevelPostfix)), logger,
                "M5: " + symbols.DescribeMethod(SymbolKeys.Methods.WagonBaseGetCachedMaxLevel) + " [Lv.4+ cache]"))
            {
                patched++;
            }

            MethodInfo getMaxLvl2 = symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseGetCachedMaxLevelAlt);
            if (getMaxLvl2 != null && MethodLookup.TryPatch(
                harmony, getMaxLvl2, null,
                new HarmonyMethod(typeof(VanillaModifierAndUpgradeHooks), nameof(OnGetCachedMaxLevelPostfix)), logger,
                "M5: " + symbols.DescribeMethod(SymbolKeys.Methods.WagonBaseGetCachedMaxLevelAlt) + " [Lv.4+ cache alt]"))
            {
                patched++;
            }

            bool recalcOk = _wagonRecalcAdjacency != null && MethodLookup.TryPatch(
                harmony, _wagonRecalcAdjacency, null,
                new HarmonyMethod(typeof(VanillaModifierAndUpgradeHooks), nameof(OnWagonRecalcAdjacencyPostfix)), logger,
                "M5: " + symbols.DescribeMethod(SymbolKeys.Methods.WagonBaseRecalculateAdjacency) + " [EffectiveLevelBonus & non-compounding OverheatThreshold]");
            if (recalcOk) patched++;

            MethodInfo wagonTick = symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseTick);
            bool tickOk = wagonTick != null && MethodLookup.TryPatch(
                harmony, wagonTick, null,
                new HarmonyMethod(typeof(VanillaModifierAndUpgradeHooks), nameof(OnWagonBaseTickPostfix)), logger,
                "M5: " + symbols.DescribeMethod(SymbolKeys.Methods.WagonBaseTick) + " [modules, temp modifiers, particles & Event 182 dirty queue]");
            if (tickOk) patched++;

            MethodInfo wagonInteract = symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseOnInteract);
            if (wagonInteract != null && MethodLookup.TryPatch(
                harmony, wagonInteract, null,
                new HarmonyMethod(typeof(VanillaModifierAndUpgradeHooks), nameof(OnWagonBaseInteractPostfix)), logger,
                "M5: " + symbols.DescribeMethod(SymbolKeys.Methods.WagonBaseOnInteract) + " [module OnPlayerInteract]"))
            {
                patched++;
            }

            MethodInfo wagonRender = symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseRenderModel);
            bool renderOk = wagonRender != null && MethodLookup.TryPatch(
                harmony, wagonRender, null,
                new HarmonyMethod(typeof(VanillaModifierAndUpgradeHooks), nameof(OnWagonBaseRenderModelPostfix)), logger,
                "M5: " + symbols.DescribeMethod(SymbolKeys.Methods.WagonBaseRenderModel) + " [tier submeshes, downgrade reset & attached modules]");
            if (renderOk) patched++;

            MethodInfo wagonVisualUpdate = symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseVisualUpdate);
            if (wagonVisualUpdate != null && MethodLookup.TryPatch(
                harmony, wagonVisualUpdate, null,
                new HarmonyMethod(typeof(VanillaModifierAndUpgradeHooks), nameof(OnWagonBaseVisualUpdatePostfix)), logger,
                "M5: " + symbols.DescribeMethod(SymbolKeys.Methods.WagonBaseVisualUpdate) + " [particles & 3D progress/text overlays]"))
            {
                patched++;
            }

            MethodInfo wagonEmitLight = symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseEmitLight);
            if (wagonEmitLight != null && MethodLookup.TryPatch(
                harmony, wagonEmitLight, null,
                new HarmonyMethod(typeof(VanillaModifierAndUpgradeHooks), nameof(OnWagonBaseEmitLightPostfix)), logger,
                "M5: " + symbols.DescribeMethod(SymbolKeys.Methods.WagonBaseEmitLight) + " [custom point light]"))
            {
                patched++;
            }

            // 3. Shop hooks
            MethodInfo shopWagonRefresh = symbols.ResolveMethod(SymbolKeys.Methods.ShopWagonOfferRefresh);
            bool shopWagonOk = shopWagonRefresh != null && MethodLookup.TryPatch(
                harmony, shopWagonRefresh, null,
                new HarmonyMethod(typeof(VanillaModifierAndUpgradeHooks), nameof(OnShopWagonRefreshPostfix)), logger,
                "M5: " + symbols.DescribeMethod(SymbolKeys.Methods.ShopWagonOfferRefresh) + " [custom wagon shop pricing]");
            if (shopWagonOk) patched++;

            MethodInfo shopUpgRefresh = symbols.ResolveMethod(SymbolKeys.Methods.ShopUpgradeOfferRefresh);
            bool shopUpgRefOk = shopUpgRefresh != null && MethodLookup.TryPatch(
                harmony, shopUpgRefresh, null,
                new HarmonyMethod(typeof(VanillaModifierAndUpgradeHooks), nameof(OnShopUpgradeRefreshPostfix)), logger,
                "M5: " + symbols.DescribeMethod(SymbolKeys.Methods.ShopUpgradeOfferRefresh) + " [Lv.4+ pricing & module pedestals]");
            if (shopUpgRefOk) patched++;

            MethodInfo shopUpgCanApply = symbols.ResolveMethod(SymbolKeys.Methods.ShopUpgradeOfferCanApplyTo);
            bool shopUpgCanOk = shopUpgCanApply != null && MethodLookup.TryPatch(
                harmony, shopUpgCanApply,
                new HarmonyMethod(typeof(VanillaModifierAndUpgradeHooks), nameof(OnShopUpgradeCanApplyPrefix)),
                null, logger,
                "M5: " + symbols.DescribeMethod(SymbolKeys.Methods.ShopUpgradeOfferCanApplyTo) + " [module compatibility]");
            if (shopUpgCanOk) patched++;

            MethodInfo shopUpgApply = symbols.ResolveMethod(SymbolKeys.Methods.ShopUpgradeOfferApply);
            bool shopUpgApplyOk = shopUpgApply != null && MethodLookup.TryPatch(
                harmony, shopUpgApply,
                new HarmonyMethod(typeof(VanillaModifierAndUpgradeHooks), nameof(OnShopUpgradeApplyPrefix)),
                null, logger,
                "M5: " + symbols.DescribeMethod(SymbolKeys.Methods.ShopUpgradeOfferApply) + " [attach module on purchase]");
            if (shopUpgApplyOk) patched++;

            MethodInfo shopGen = symbols.ResolveMethod(SymbolKeys.Methods.ShopGenerate);
            var shopGenPostfix = new HarmonyMethod(typeof(VanillaModifierAndUpgradeHooks), nameof(OnShopGeneratePostfix));
            shopGenPostfix.priority = Priority.High;
            bool shopGenOk = shopGen != null && MethodLookup.TryPatch(
                harmony, shopGen, null, shopGenPostfix, logger,
                "M5: " + symbols.DescribeMethod(SymbolKeys.Methods.ShopGenerate) + " [host-auth custom wagon/module roll & ShopOfferModifier]");
            if (shopGenOk) patched++;

            // 4. Fast-path vanilla wagon stat & Lv.4+ Finalizer visual guard patches
            patched += PatchVanillaWagonStats(harmony, symbols, logger);

            essentialOk = speedOk && maxCarsOk && wagonCtorOk && createByTypeOk && recalcOk &&
                          tickOk && renderOk && shopWagonOk && shopUpgRefOk && shopUpgCanOk &&
                          shopUpgApplyOk && shopGenOk;

            logger?.Info("VanillaModifierAndUpgradeHooks: Installed " + patched + " M5 modifier/upgrade/shop/module hook(s).");
            return patched;
        }

        private static MethodInfo EmitCreateByTypePostfixTrampoline(Type wagonBase, Type wagonTypeEnum)
        {
            var asmName = new AssemblyName("OnRailed.HarmonyTrampolines");
            AssemblyBuilder ab = AppDomain.CurrentDomain.DefineDynamicAssembly(asmName, AssemblyBuilderAccess.Run);
            ModuleBuilder mb = ab.DefineDynamicModule("OnRailed.HarmonyTrampolines.dll");
            TypeBuilder tb = mb.DefineType("OnRailed.HarmonyTrampolines.WagonFactoryPatch", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);

            MethodBuilder pm = tb.DefineMethod(
                "CreateByTypePostfix",
                MethodAttributes.Public | MethodAttributes.Static,
                wagonBase,
                new[] { wagonBase, wagonTypeEnum });
            pm.DefineParameter(1, ParameterAttributes.None, "__result");
            pm.DefineParameter(2, ParameterAttributes.None, "__0");

            ILGenerator il = pm.GetILGenerator();
            Label createCustom = il.DefineLabel();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Brfalse_S, createCustom);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ret);

            il.MarkLabel(createCustom);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Conv_U1);
            il.Emit(OpCodes.Call, typeof(VanillaModifierAndUpgradeHooks).GetMethod(nameof(ResolveOrCreateVirtualWagon), BindingFlags.Public | BindingFlags.Static));
            il.Emit(OpCodes.Castclass, wagonBase);
            il.Emit(OpCodes.Ret);

            Type built = tb.CreateType();
            return built.GetMethod("CreateByTypePostfix", BindingFlags.Public | BindingFlags.Static);
        }

        private static int PatchVanillaWagonStats(Harmony harmony, SymbolBindingManager symbols, IModLogger logger)
        {
            int count = 0;

            void TryPatchIntStat(string wagonKey, string methodName, string postfixName)
            {
                Type t = ResolveWagonClass(symbols, wagonKey);
                if (t == null) return;
                MethodInfo m = t.GetMethod(methodName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
                if (m != null && m.ReturnType == typeof(int) &&
                    MethodLookup.TryPatch(harmony, m, null, new HarmonyMethod(typeof(VanillaModifierAndUpgradeHooks), postfixName), logger, "M5Stat: " + t.FullName + "::" + methodName))
                {
                    count++;
                }
            }

            void TryPatchFloatStat(string wagonKey, string methodName, string postfixName)
            {
                Type t = ResolveWagonClass(symbols, wagonKey);
                if (t == null) return;
                MethodInfo m = t.GetMethod(methodName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
                if (m != null && m.ReturnType == typeof(float) &&
                    MethodLookup.TryPatch(harmony, m, null, new HarmonyMethod(typeof(VanillaModifierAndUpgradeHooks), postfixName), logger, "M5Stat: " + t.FullName + "::" + methodName))
                {
                    count++;
                }
            }

            void TryPatchIntParamFloatStat(string wagonKey, string methodName, string postfixName)
            {
                Type t = ResolveWagonClass(symbols, wagonKey);
                if (t == null) return;
                MethodInfo m = t.GetMethod(methodName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly, null, new[] { typeof(int) }, null);
                if (m != null && m.ReturnType == typeof(float) &&
                    MethodLookup.TryPatch(harmony, m, null, new HarmonyMethod(typeof(VanillaModifierAndUpgradeHooks), postfixName), logger, "M5Stat: " + t.FullName + "::" + methodName + "(int)"))
                {
                    count++;
                }
            }

            void TryPatchDistCheck(string wagonKey, string postfixName)
            {
                Type t = ResolveWagonClass(symbols, wagonKey);
                if (t == null) return;
                MethodInfo m = t.GetMethod("c", BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly, null, new[] { typeof(int) }, null);
                if (m != null && m.ReturnType == typeof(bool) &&
                    MethodLookup.TryPatch(harmony, m, null, new HarmonyMethod(typeof(VanillaModifierAndUpgradeHooks), postfixName), logger, "M5Stat: " + t.FullName + "::c(int)"))
                {
                    count++;
                }
            }

            TryPatchIntStat("box", "BI", nameof(OnStorageCapPostfix));
            TryPatchIntStat("box", "Bi", nameof(OnStorageCapPostfix));
            TryPatchIntStat("crafting", "Bh", nameof(OnStorageCapPostfix));
            TryPatchFloatStat("crafting", "BN", nameof(OnCraftDurationPostfix));
            TryPatchFloatStat("tank", "BH", nameof(OnTankCapacityPostfix));
            TryPatchFloatStat("tank", "Bh", nameof(OnEffectRadiusPostfix));
            TryPatchFloatStat("dynamite", "Bi", nameof(OnCraftDurationPostfix));
            TryPatchIntStat("miner", "Bk", nameof(OnStorageCapPostfix));
            TryPatchFloatStat("miner", "BK", nameof(OnMiningIntervalPostfix));
            TryPatchIntStat("miner", "BL", nameof(OnEffectRadiusIntPostfix));
            TryPatchIntStat("collector", "Bk", nameof(OnStorageCapPostfix));
            TryPatchFloatStat("collector", "Bj", nameof(OnMiningIntervalPostfix));
            TryPatchIntStat("collector", "BL", nameof(OnEffectRadiusIntPostfix));
            TryPatchFloatStat("light", "Bj", nameof(OnEffectRadiusPostfix));
            TryPatchIntParamFloatStat("bucket_buff", "c", nameof(OnResourceEfficiencyDurationPostfix));
            TryPatchFloatStat("bucket_buff", "Bk", nameof(OnEffectRadiusPostfix));
            TryPatchFloatStat("brake", "Bk", nameof(OnEffectRadiusPostfix));
            TryPatchDistCheck("supercharger", nameof(OnRadiusAuraCheckPostfix));
            TryPatchDistCheck("ghost", nameof(OnRadiusAuraCheckPostfix));
            TryPatchIntStat("transformer", "BK", nameof(OnStorageCapPostfix));
            TryPatchFloatStat("transformer", "BI", nameof(OnCraftDurationPostfix));

            // MilkWagon (Q.Qh) & SlotWagon (Q.QG): Lv.4+ visual clamp using Harmony Finalizer (exception-safe!)
            MethodInfo wagonRender = symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseRenderModel);
            if (wagonRender != null)
            {
                ParameterInfo[] rps = wagonRender.GetParameters();
                Type[] sig = { rps[0].ParameterType, rps[1].ParameterType, rps[2].ParameterType, rps[3].ParameterType };
                MethodInfo clampPrefix = typeof(VanillaModifierAndUpgradeHooks).GetMethod(nameof(OnVisualClampPrefix), BindingFlags.Static | BindingFlags.NonPublic);
                MethodInfo clampFinalizer = typeof(VanillaModifierAndUpgradeHooks).GetMethod(nameof(OnVisualClampFinalizer), BindingFlags.Static | BindingFlags.NonPublic);

                foreach (string key in new[] { "milk", "slot" })
                {
                    Type wt = ResolveWagonClass(symbols, key);
                    MethodInfo render = wt?.GetMethod(wagonRender.Name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly, null, sig, null);
                    if (render == null) continue;
                    harmony.Patch(render, prefix: new HarmonyMethod(clampPrefix), finalizer: new HarmonyMethod(clampFinalizer));
                    logger?.Info("Patched M5Guard: " + wt.FullName + " Lv.4+ visual clamp [Finalizer]");
                    count++;
                }
            }

            // Vanilla Bot AI wagon-sort comparator (j.jk::A(mv<float, PL>, mv<float, PL>)) violates strict weak ordering
            // (never returns 0 when equal), causing ArraySortHelper.DepthLimitedQuickSort IndexOutOfRangeException
            // whenever 3+ resource-accepting wagons exist (e.g. BoxWagon + CraftingWagon + custom wagon).
            Type wagonBase = symbols.ResolveType(SymbolKeys.Types.WagonBase);
            Type botBehaviorType = wagonBase?.Assembly.GetType("j.jk", throwOnError: false);
            if (botBehaviorType != null && wagonBase != null)
            {
                _boxWagonType = ResolveWagonClass(symbols, "box");
                _dynamiteWagonType = ResolveWagonClass(symbols, "dynamite");
                foreach (MethodInfo m in botBehaviorType.GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly))
                {
                    if (m.ReturnType != typeof(int)) continue;
                    ParameterInfo[] ps = m.GetParameters();
                    if (ps.Length != 2 || ps[0].ParameterType != ps[1].ParameterType) continue;
                    Type pt = ps[0].ParameterType;
                    if (!pt.IsValueType || !pt.IsGenericType) continue;
                    Type[] gargs = pt.GetGenericArguments();
                    if (gargs.Length == 2 && gargs[0] == typeof(float) && gargs[1] == wagonBase)
                    {
                        _botSortFloatField = pt.GetField("Cka", BindingFlags.Instance | BindingFlags.Public);
                        _botSortWagonField = pt.GetField("CkB", BindingFlags.Instance | BindingFlags.Public);
                        if (_botSortFloatField != null && _botSortWagonField != null &&
                            MethodLookup.TryPatch(
                                harmony,
                                m,
                                prefix: new HarmonyMethod(typeof(VanillaModifierAndUpgradeHooks), nameof(OnBotWagonSortComparePrefix)),
                                postfix: null,
                                logger,
                                "M5Guard: " + botBehaviorType.FullName + "::" + m.Name + "(mv<float,PL>, mv<float,PL>) [strict weak ordering fix]"))
                        {
                            count++;
                        }
                        break;
                    }
                }
            }

            // Ignore modded entities in Bot AI wagon targeting (M.Me::A(NV, PK, PL, int))
            // so Bots treat modded wagons as collision-only and never target/interact with them.
            Type botDeliverTaskType = wagonBase?.Assembly.GetType("M.Me", throwOnError: false);
            if (botDeliverTaskType != null && wagonBase != null)
            {
                foreach (MethodInfo m in botDeliverTaskType.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.DeclaredOnly))
                {
                    if (m.ReturnType != typeof(bool)) continue;
                    ParameterInfo[] ps = m.GetParameters();
                    if (ps.Length == 4 && ps[2].ParameterType == wagonBase && ps[3].ParameterType == typeof(int))
                    {
                        if (MethodLookup.TryPatch(
                            harmony,
                            m,
                            prefix: new HarmonyMethod(typeof(VanillaModifierAndUpgradeHooks), nameof(OnBotWagonReachablePrefix)),
                            postfix: null,
                            logger,
                            "M5Guard: " + botDeliverTaskType.FullName + "::" + m.Name + "(NV, PK, PL, int) [ignore modded wagons in Bot AI]"))
                        {
                            count++;
                        }
                        break;
                    }
                }
            }

            return count;
        }

        private static Type ResolveWagonClass(SymbolBindingManager symbols, string wagonKey)
        {
            Type wagonBase = symbols.ResolveType(SymbolKeys.Types.WagonBase);
            if (symbols.Map.Wagons.TryGetValue(wagonKey, out string clr))
            {
                return wagonBase?.Assembly.GetType(clr, throwOnError: false);
            }
            if (string.Equals(wagonKey, "crafting", StringComparison.Ordinal))
            {
                return wagonBase?.Assembly.GetType("p.pn", throwOnError: false);
            }
            return null;
        }

        // ---- Train & Locomotive Hooks ----

        private static void OnTrainSpeedPostfix(object __instance, ref float __result)
        {
            if (_session == null || __instance == null) return;
            GameTrainWrapper gt = GameTrainWrapper.Wrap(__instance);
            float adjusted = gt.ApplySpeedModifiers(__result);
            if (!float.IsNaN(adjusted) && !float.IsInfinity(adjusted) && adjusted >= 0f)
            {
                __result = adjusted;
            }
        }

        private static void OnTrainMaxCarriagesPostfix(object __instance, ref int __result)
        {
            if (_session == null) return;
            ResourceId locoId = ResolveLocomotiveIdFromTrain(__instance);
            if (!_session.Registries.Modifiers.HasAnyLocomotiveModifier(locoId, LocomotiveStat.MaxCarriageCount))
                return;
            float val = _session.Registries.Modifiers.EvaluateLocomotiveStat(
                locoId, LocomotiveStat.MaxCarriageCount, __result);
            __result = Math.Max(1, (int)Math.Round(val));
        }

        private static ResourceId ResolveLocomotiveIdFromTrain(object nativeTrain)
        {
            if (nativeTrain != null)
            {
                IWagonInstance loco = GameTrainWrapper.Wrap(nativeTrain).Locomotive;
                if (loco != null && loco.DefinitionId.IsValid) return loco.DefinitionId;
            }
            return VanillaContentIds.SteamEngine;
        }

        private static void OnLocoEngineTickPrefix(object __instance)
        {
            _locoOverheatBeforeTick = 0f;
            if (__instance == null || _wagonGetOverheat == null) return;
            try { _locoOverheatBeforeTick = Convert.ToSingle(_wagonGetOverheat.Invoke(__instance, null)); } catch { }
        }

        private static void OnLocoEngineTickPostfix(object __instance)
        {
            if (_session == null || __instance == null || _wagonGetOverheat == null || _wagonOverheatField == null) return;
            try
            {
                ResourceId locoId = GameWagonWrapper.ResolveWagonId(__instance);
                if (!locoId.IsValid) locoId = VanillaContentIds.SteamEngine;

                if (_session.Registries.Modifiers.HasAnyLocomotiveModifier(locoId, LocomotiveStat.OverheatCapacity) &&
                    _wagonGetMaxOverheat != null && _wagonSetMaxOverheat != null)
                {
                    float curMax = Convert.ToSingle(_wagonGetMaxOverheat.Invoke(__instance, null));
                    WagonInstanceExtensionState ext = GameWagonWrapper.GetOrCreateExtensionState(__instance);
                    float baseMax;
                    lock (ext.Sync)
                    {
                        if (ext.BaseMaxOverheat <= 0f) ext.BaseMaxOverheat = curMax > 0f ? curMax : 60f;
                        baseMax = ext.BaseMaxOverheat;
                    }
                    float targetMax = _session.Registries.Modifiers.EvaluateLocomotiveStat(
                        locoId, LocomotiveStat.OverheatCapacity, baseMax);
                    if (targetMax > 0f && Math.Abs(curMax - targetMax) > 0.01f)
                    {
                        _wagonSetMaxOverheat.Invoke(__instance, new object[] { targetMax });
                    }
                }

                if (_session.Registries.Modifiers.HasAnyLocomotiveModifier(locoId, LocomotiveStat.OverheatRate))
                {
                    float after = Convert.ToSingle(_wagonGetOverheat.Invoke(__instance, null));
                    float delta = after - _locoOverheatBeforeTick;
                    if (delta > 0f)
                    {
                        float rate = _session.Registries.Modifiers.EvaluateLocomotiveStat(
                            locoId, LocomotiveStat.OverheatRate, 1.0f);
                        float maxCap = _wagonGetMaxOverheat != null
                            ? Convert.ToSingle(_wagonGetMaxOverheat.Invoke(__instance, null))
                            : 60f;
                        float next = Math.Max(0f, Math.Min(maxCap, _locoOverheatBeforeTick + delta * rate));
                        _wagonOverheatField.SetValue(__instance, next);
                    }
                }
            }
            catch { }
        }

        private static void OnWagonSetOverheatPrefix(object __instance, ref float __0)
        {
            if (_session == null || __instance == null || _wagonGetOverheat == null) return;
            if (!ModdedEntityRuntimeBridge.IsLocomotive(__instance)) return;
            ResourceId locoId = GameWagonWrapper.ResolveWagonId(__instance);
            if (!locoId.IsValid) locoId = VanillaContentIds.SteamEngine;
            if (!_session.Registries.Modifiers.HasAnyLocomotiveModifier(locoId, LocomotiveStat.CoolingEfficiency))
                return;
            try
            {
                float cur = Convert.ToSingle(_wagonGetOverheat.Invoke(__instance, null));
                if (__0 < cur && __0 >= 0f)
                {
                    float mult = _session.Registries.Modifiers.EvaluateLocomotiveStat(
                        locoId, LocomotiveStat.CoolingEfficiency, 1.0f);
                    __0 = Math.Max(0f, cur - (cur - __0) * mult);
                }
            }
            catch { }
        }

        private static void OnTrainStartMovingPostfix(object __instance)
        {
            if (__instance == null) return;
            if (GameTrainWrapper.Wrap(__instance).Locomotive is GameWagonWrapper loco)
                ModdedEntityRuntimeBridge.DispatchLocomotiveMovingChanged(loco.NativeWagon, isMoving: true);
        }

        private static void OnTrainStopMovingPostfix(object __instance)
        {
            if (__instance == null) return;
            if (GameTrainWrapper.Wrap(__instance).Locomotive is GameWagonWrapper loco)
                ModdedEntityRuntimeBridge.DispatchLocomotiveMovingChanged(loco.NativeWagon, isMoving: false);
        }

        private static void OnEntityDisposePrefix(object __instance)
        {
            if (__instance == null || __instance is IModdedEntityProxy) return; // custom entities clean up in OnEntityDisposed
            ModdedEntityRuntimeBridge.CleanupWagonExtensionsOnDispose(__instance);
        }

        // ---- WagonBase Hooks ----

        private static void OnWagonBaseCtorPostfix(object __instance)
        {
            if (_session == null || __instance == null || __instance is IModdedEntityProxy) return;
            ResourceId wagonId = GameWagonWrapper.ResolveWagonId(__instance);
            if (!wagonId.IsValid) return;

            int extMaxLvl = _session.Registries.Upgrades.GetMaxRegisteredLevel(wagonId);
            if (extMaxLvl >= 4 && _wagonMaxLevelField != null)
            {
                try
                {
                    int curMax = Convert.ToInt32(_wagonMaxLevelField.GetValue(__instance));
                    int desired = extMaxLvl - 1;
                    if (desired > curMax) _wagonMaxLevelField.SetValue(__instance, desired);
                    UpdateMaxLevelCache(__instance, desired);
                }
                catch { }
            }

            if (_wagonSetMaxOverheat != null && _wagonGetMaxOverheat != null &&
                _session.Registries.Modifiers.HasAnyWagonModifier(wagonId, WagonStat.OverheatThreshold))
            {
                try
                {
                    float vanillaBase = Convert.ToSingle(_wagonGetMaxOverheat.Invoke(__instance, null));
                    float newCap = GameWagonWrapper.EvaluateStatInternal(__instance, wagonId, 1, WagonStat.OverheatThreshold, vanillaBase);
                    WagonInstanceExtensionState ext = GameWagonWrapper.GetOrCreateExtensionState(__instance);
                    lock (ext.Sync) { ext.LastAppliedMaxOverheatDelta = newCap - vanillaBase; }
                    _wagonSetMaxOverheat.Invoke(__instance, new object[] { newCap });
                }
                catch { }
            }
        }

        private static void UpdateMaxLevelCache(object wagonInstance, int maxZeroIndexed)
        {
            if (_wagonMaxLevelCacheField == null || _wagonGetTypeEnum == null) return;
            try
            {
                if (_wagonMaxLevelCacheField.GetValue(null) is IDictionary dict)
                {
                    object key = _wagonGetTypeEnum.Invoke(wagonInstance, null);
                    if (dict.Contains(key))
                    {
                        if (maxZeroIndexed > Convert.ToInt32(dict[key])) dict[key] = maxZeroIndexed;
                    }
                    else
                    {
                        dict[key] = maxZeroIndexed;
                    }
                }
            }
            catch { }
        }

        private static void OnGetCachedMaxLevelPostfix(object __0, ref int __result)
        {
            if (_session == null || __0 == null) return;
            byte hh;
            try { hh = Convert.ToByte(__0); } catch { return; }

            if (_session.IdMapping.TryGetWagonResourceByVirtualByte(hh, out ResourceId customId))
            {
                if (_session.Registries.Wagons.TryGet(customId, out WagonDefinition wd))
                {
                    __result = Math.Max(0, wd.MaxLevel - 1);
                }
                return;
            }

            ResourceId vanillaId = GameWagonWrapper.VanillaByteToResourceId(hh);
            if (!vanillaId.IsValid) return;
            int extMax = _session.Registries.Upgrades.GetMaxRegisteredLevel(vanillaId);
            if (extMax >= 4 && extMax - 1 > __result)
            {
                __result = extMax - 1;
            }
        }

        private static void OnWagonRecalcAdjacencyPostfix(object __instance)
        {
            if (_session == null || __instance == null) return;
            ResourceId wagonId = GameWagonWrapper.ResolveWagonId(__instance);
            if (!wagonId.IsValid) return;

            int lvl = ReadTrueOneIndexedLevel(__instance);

            // Vanilla PL.BN() resets cof = coF + superchargers on every call, so bonus does not compound here
            if (_wagonEffectiveLevelField != null && _wagonGetEffectiveLevel != null)
            {
                try
                {
                    int vanillaEff = Convert.ToInt32(_wagonGetEffectiveLevel.Invoke(__instance, null));
                    float bonus = GameWagonWrapper.EvaluateStatInternal(__instance, wagonId, lvl, WagonStat.EffectiveLevelBonus, 0f);
                    int intBonus = (int)Math.Round(bonus);
                    if (intBonus != 0)
                    {
                        _wagonEffectiveLevelField.SetValue(__instance, Math.Max(0, vanillaEff + intBonus));
                    }
                }
                catch { }
            }

            // Vanilla PL.BN() does NOT reset col (MaxOverheat) on non-locomotives -> subtract previous delta before re-evaluating!
            if (_wagonSetMaxOverheat != null && _wagonGetMaxOverheat != null)
            {
                try
                {
                    float prevDelta = 0f;
                    if (GameWagonWrapper.TryGetExtensionState(__instance, out WagonInstanceExtensionState existingExt))
                    {
                        lock (existingExt.Sync) { prevDelta = existingExt.LastAppliedMaxOverheatDelta; }
                    }

                    float curCap = Convert.ToSingle(_wagonGetMaxOverheat.Invoke(__instance, null));
                    float vanillaBase = Math.Max(1f, curCap - prevDelta);
                    float evalCap = GameWagonWrapper.EvaluateStatInternal(__instance, wagonId, lvl, WagonStat.OverheatThreshold, vanillaBase);
                    float newDelta = evalCap - vanillaBase;

                    if (Math.Abs(newDelta) > 0.001f || Math.Abs(prevDelta) > 0.001f)
                    {
                        WagonInstanceExtensionState ext = GameWagonWrapper.GetOrCreateExtensionState(__instance);
                        lock (ext.Sync) { ext.LastAppliedMaxOverheatDelta = newDelta; }
                    }

                    if (Math.Abs(evalCap - curCap) > 0.01f)
                    {
                        _wagonSetMaxOverheat.Invoke(__instance, new object[] { evalCap });
                    }
                }
                catch { }
            }
        }

        private static void OnWagonBaseTickPostfix(object __instance, object __0)
        {
            if (_session == null || __instance == null) return;
            GameWorldContextWrapper world = GameWorldContextWrapper.FromSimContext(__0);
            float dt = 1f / 60f;
            if (__0 != null)
            {
                try
                {
                    FieldInfo f = __0.GetType().GetField("axw", BindingFlags.Instance | BindingFlags.Public);
                    if (f != null && f.GetValue(__0) is GameTime gt)
                    {
                        dt = (float)gt.ElapsedGameTime.TotalSeconds;
                    }
                }
                catch { }
            }

            if (float.IsNaN(dt) || float.IsInfinity(dt) || dt < 0f) dt = 0f;
            TryFlushDeferredRestoreExtensions();

            if (ModdedEntityRuntimeBridge.IsLocomotive(__instance) && _wagonGetTrain != null)
            {
                try
                {
                    object nativeTrain = _wagonGetTrain.Invoke(__instance, null);
                    if (nativeTrain != null) GameTrainWrapper.Wrap(nativeTrain).TickRuntimeModifiers(dt);
                }
                catch { }
            }

            if (!GameWagonWrapper.TryGetExtensionState(__instance, out WagonInstanceExtensionState ext)) return;

            bool anyModExpired = false;
            List<AttachedWagonModuleInstance> modulesSnapshot = null;
            bool isDirty = false;
            lock (ext.Sync)
            {
                for (int i = ext.RuntimeModifiers.Count - 1; i >= 0; i--)
                {
                    var rm = ext.RuntimeModifiers[i];
                    if (rm.IsPersistent) continue;
                    rm.RemainingSeconds -= dt;
                    if (rm.RemainingSeconds <= 0f)
                    {
                        ext.RuntimeModifiers.RemoveAt(i);
                        anyModExpired = true;
                    }
                }
                if (ext.Modules.Count > 0)
                {
                    modulesSnapshot = new List<AttachedWagonModuleInstance>(ext.Modules);
                }
                isDirty = ext.DirtyForNetwork;
                if (isDirty) ext.DirtyForNetwork = false;
            }

            if (anyModExpired)
            {
                try { _wagonRecalcAdjacency?.Invoke(__instance, null); } catch { }
            }

            if (modulesSnapshot != null)
            {
                GameWagonWrapper gw = GameWagonWrapper.Wrap(__instance);
                long tickNum = ++_globalTick;
                var tick = new GameTick(tickNum, dt, tickNum * dt);
                for (int i = 0; i < modulesSnapshot.Count; i++)
                {
                    try { modulesSnapshot[i].Behavior.OnTick(gw, world, tick); }
                    catch (Exception ex)
                    {
                        _logger?.Error("Module.OnTick failed for '" + modulesSnapshot[i].ModuleId + "'.", ex);
                    }
                }
            }

            GameWagonWrapper.TickParticles(ext, __0);

            if (isDirty && ModdedEntityRuntimeBridge.IsHostAuthority(__instance))
            {
                QueueDeltaForCarriage(__instance, ext);
            }
        }

        private static void OnWagonBaseInteractPostfix(object __instance, bool __0, object __2, bool __result)
        {
            if (__0 || !__result || __instance == null) return;
            if (!GameWagonWrapper.TryGetExtensionState(__instance, out WagonInstanceExtensionState ext)) return;
            List<AttachedWagonModuleInstance> mods = null;
            lock (ext.Sync)
            {
                if (ext.Modules.Count > 0) mods = new List<AttachedWagonModuleInstance>(ext.Modules);
            }
            if (mods == null) return;
            GameWagonWrapper gw = GameWagonWrapper.Wrap(__instance);
            GamePlayerWrapper gp = GamePlayerWrapper.Wrap(__2);
            IItemStack hand = gp != null ? gp.HeldItem : GameItemStackWrapper.Empty;
            for (int i = 0; i < mods.Count; i++)
            {
                try { mods[i].Behavior.OnPlayerInteract(gw, gp, hand); } catch { }
            }
        }

        private static void OnWagonBaseRenderModelPostfix(object __instance, Matrix __1, object __2, object __3)
        {
            if (_session == null || __instance == null) return;
            ResourceId wagonId = GameWagonWrapper.ResolveWagonId(__instance);
            int lvl = ReadTrueOneIndexedLevel(__instance);
            int flagsRaw = 0;
            try { flagsRaw = __3 != null ? Convert.ToInt32(__3) : 0; } catch { }

            GameWagonWrapper.TryGetExtensionState(__instance, out WagonInstanceExtensionState ext);

            if (lvl < 4 && ext != null && ext.LastRenderedModelLevel >= 4)
            {
                lock (ext.Sync) { ext.LastRenderedModelLevel = lvl; }
                try { _wagonOnLevelChanged?.Invoke(__instance, null); } catch { }
            }
            else if (lvl >= 4 && _wagonModelField != null && (ext == null || ext.LastRenderedModelLevel != lvl))
            {
                if (ext == null) ext = GameWagonWrapper.GetOrCreateExtensionState(__instance);
                lock (ext.Sync) { ext.LastRenderedModelLevel = lvl; }
                for (int checkLvl = lvl; checkLvl >= 4; checkLvl--)
                {
                    if (_session.Registries.Upgrades.TryGetTier(wagonId, checkLvl, out UpgradeTierDefinition tier) &&
                        tier.ModelOverride.IsValid)
                    {
                        object m = GameModelRendererWrapper.ResolveModel(tier.ModelOverride);
                        if (m != null)
                        {
                            try { _wagonModelField.SetValue(__instance, m); } catch { }
                            break;
                        }
                    }
                }
            }

            List<SubmeshAttachmentSpec> submeshes = null;
            if (lvl >= 4)
            {
                submeshes = new List<SubmeshAttachmentSpec>();
                _session.Registries.Upgrades.CollectCumulativeSubmeshes(wagonId, lvl, submeshes);
            }

            List<AttachedWagonModuleInstance> mods = null;
            if (ext != null)
            {
                lock (ext.Sync)
                {
                    if (ext.Modules.Count > 0) mods = new List<AttachedWagonModuleInstance>(ext.Modules);
                }
            }

            if ((submeshes == null || submeshes.Count == 0) && (mods == null || mods.Count == 0)) return;

            var renderer = new GameModelRendererWrapper(__1, __2, flagsRaw);
            if (submeshes != null)
            {
                for (int i = 0; i < submeshes.Count; i++)
                {
                    SubmeshAttachmentSpec s = submeshes[i];
                    renderer.DrawModel(s.ModelId, s.LocalOffset, s.LocalRotationRadians, s.LocalScale);
                }
            }

            if (mods != null)
            {
                GameWagonWrapper gw = GameWagonWrapper.Wrap(__instance);
                for (int i = 0; i < mods.Count; i++)
                {
                    AttachedWagonModuleInstance m = mods[i];
                    Float3 offset = new Float3(
                        m.Definition.AttachmentOffset.X,
                        m.Definition.AttachmentOffset.Y,
                        m.Definition.AttachmentOffset.Z + i * 0.25f);
                    renderer.DrawModel(m.Definition.ModelId, offset, Float3.Zero, m.Definition.AttachmentScale);
                    try { m.Behavior.OnRenderAttachment(gw, renderer); } catch { }
                }
            }
        }

        private static void OnWagonBaseVisualUpdatePostfix(object __instance, object __0)
        {
            if (__instance == null || __0 == null) return;
            if (!GameWagonWrapper.TryGetExtensionState(__instance, out WagonInstanceExtensionState ext)) return;
            if (!ext.HasActiveVisualOverlay) return;

            object gr = _renderCtxGrField?.GetValue(__0);
            if (gr != null) GameWagonWrapper.DrawParticles(ext, gr);
            ModdedEntityRuntimeBridge.DrawWagonOverlays(__instance, ext, __0);
        }

        private static void OnWagonBaseEmitLightPostfix(object __instance, object __0, float __1)
        {
            // Custom wagons already invoke ModdedEntityRuntimeBridge.OnWagonEmitLight from emitted IL
            if (__instance == null || __instance is IModdedEntityProxy || __0 == null || _lightAddMethod == null) return;
            ModdedEntityRuntimeBridge.OnWagonEmitLight(__instance, __0, __1);
        }

        // ---- Vanilla Wagon Stat Fast-Path Postfixes ----

        private static void OnStorageCapPostfix(object __instance, ref int __result)
        {
            __result = EvalWagonInt(__instance, WagonStat.StorageCapacity, __result, minVal: 1);
        }

        private static void OnCraftDurationPostfix(object __instance, ref float __result)
        {
            float mult = EvalWagonFloat(__instance, WagonStat.CraftSpeed, 1.0f);
            if (mult > 0.05f && Math.Abs(mult - 1.0f) > 0.001f) __result /= mult;
        }

        private static void OnMiningIntervalPostfix(object __instance, ref float __result)
        {
            float mult = EvalWagonFloat(__instance, WagonStat.MiningSpeed, 1.0f);
            if (mult > 0.05f && Math.Abs(mult - 1.0f) > 0.001f) __result /= mult;
        }

        private static void OnResourceEfficiencyDurationPostfix(object __instance, ref float __result)
        {
            float mult = EvalWagonFloat(__instance, WagonStat.ResourceEfficiency, 1.0f);
            if (mult > 0.05f && Math.Abs(mult - 1.0f) > 0.001f) __result *= mult;
        }

        private static void OnTankCapacityPostfix(object __instance, ref float __result)
        {
            __result = EvalWagonFloat(__instance, WagonStat.TankCapacity, __result);
        }

        private static void OnEffectRadiusPostfix(object __instance, ref float __result)
        {
            __result = EvalWagonFloat(__instance, WagonStat.EffectRadius, __result);
        }

        private static void OnEffectRadiusIntPostfix(object __instance, ref int __result)
        {
            __result = EvalWagonInt(__instance, WagonStat.EffectRadius, __result, minVal: 0);
        }

        private static void OnRadiusAuraCheckPostfix(object __instance, int __0, ref bool __result)
        {
            if (__result || _session == null || __instance == null) return;
            ResourceId id = GameWagonWrapper.ResolveWagonId(__instance);
            if (!id.IsValid) return;

            bool hasAuraMod = _session.Registries.Modifiers.HasAnyWagonModifier(id, WagonStat.EffectRadius);
            if (!hasAuraMod && GameWagonWrapper.TryGetExtensionState(__instance, out WagonInstanceExtensionState ext))
            {
                lock (ext.Sync)
                {
                    hasAuraMod = ext.Modules.Count > 0 || ext.RuntimeModifiers.Count > 0;
                }
            }
            if (!hasAuraMod) return;

            int lvl = ReadTrueOneIndexedLevel(__instance);
            int effectiveRadius = (int)Math.Round(GameWagonWrapper.EvaluateStatInternal(__instance, id, lvl, WagonStat.EffectRadius, 1f));
            if (effectiveRadius > 0 && __0 <= effectiveRadius)
            {
                __result = true;
            }
        }

        private static int ReadTrueOneIndexedLevel(object instance)
        {
            if (_clampedTrueZeroIndexedLevel >= 0) return _clampedTrueZeroIndexedLevel + 1;
            try { return _wagonGetLevel != null ? Convert.ToInt32(_wagonGetLevel.Invoke(instance, null)) + 1 : 1; }
            catch { return 1; }
        }

        private static int EvalWagonInt(object instance, WagonStat stat, int baseVal, int minVal)
        {
            if (_session == null || instance == null) return baseVal;
            ResourceId id = GameWagonWrapper.ResolveWagonId(instance);
            if (!id.IsValid) return baseVal;
            float v = GameWagonWrapper.EvaluateStatInternal(instance, id, ReadTrueOneIndexedLevel(instance), stat, baseVal);
            return Math.Max(minVal, (int)Math.Round(v));
        }

        private static float EvalWagonFloat(object instance, WagonStat stat, float baseVal)
        {
            if (_session == null || instance == null) return baseVal;
            ResourceId id = GameWagonWrapper.ResolveWagonId(instance);
            if (!id.IsValid) return baseVal;
            return GameWagonWrapper.EvaluateStatInternal(instance, id, ReadTrueOneIndexedLevel(instance), stat, baseVal);
        }

        private static bool OnBotWagonReachablePrefix(object __2, ref bool __result)
        {
            if (__2 is IModdedEntityProxy)
            {
                __result = false;
                return false;
            }
            return true;
        }

        private static bool OnBotWagonSortComparePrefix(object __0, object __1, ref int __result)
        {
            if (_botSortFloatField == null || _botSortWagonField == null || __0 == null || __1 == null)
            {
                return true;
            }
            float f0 = (float)_botSortFloatField.GetValue(__0);
            float f1 = (float)_botSortFloatField.GetValue(__1);
            int cmp = f0.CompareTo(f1);
            if (cmp != 0)
            {
                __result = cmp;
                return false;
            }
            object w0 = _botSortWagonField.GetValue(__0);
            object w1 = _botSortWagonField.GetValue(__1);
            int r0 = GetBotWagonSortRank(w0, f0);
            int r1 = GetBotWagonSortRank(w1, f1);
            __result = r0.CompareTo(r1);
            return false;
        }

        private static int GetBotWagonSortRank(object wagon, float fillRatio)
        {
            if (wagon == null) return 3;
            bool isStorage = (_boxWagonType != null && _boxWagonType.IsInstanceOfType(wagon));
            if (!isStorage && wagon is IModdedEntityProxy proxy && _session != null &&
                _session.Registries.Wagons.TryGet(proxy.DefinitionId, out WagonDefinition def))
            {
                isStorage = def.BotHint == BotInteractionArchetype.Storage;
            }
            if (fillRatio < 0.5f)
            {
                if (_dynamiteWagonType != null && _dynamiteWagonType.IsInstanceOfType(wagon)) return 0;
                return isStorage ? 2 : 1;
            }
            return isStorage ? 1 : 0;
        }

        // ---- Lv.4+ Visual Clamp Guards (MilkWagon & SlotWagon — Finalizer safe + preserves true level!) ----

        private static void OnVisualClampPrefix(object __instance, out int __state)
        {
            __state = -1;
            if (__instance == null || _wagonLevelField == null || _inVisualLevelClamp) return;
            try
            {
                int lvl = Convert.ToInt32(_wagonLevelField.GetValue(__instance));
                if (lvl >= 3)
                {
                    __state = lvl;
                    _inVisualLevelClamp = true;
                    _clampedTrueZeroIndexedLevel = lvl;
                    _wagonLevelField.SetValue(__instance, 2);
                }
            }
            catch { }
        }

        private static Exception OnVisualClampFinalizer(object __instance, int __state, Exception __exception)
        {
            if (__state >= 3 && _wagonLevelField != null)
            {
                try { _wagonLevelField.SetValue(__instance, __state); } catch { }
                _clampedTrueZeroIndexedLevel = -1;
                _inVisualLevelClamp = false;
            }
            return __exception;
        }

        // ---- Shop Hooks ----

        private static bool TryGetShopTypeByte(object offer, out byte hh)
        {
            hh = 0;
            if (offer == null || _shopOfferGetTypeEnumMethod == null || !_shopOfferGetTypeEnumMethod.DeclaringType.IsInstanceOfType(offer))
                return false;
            try
            {
                hh = Convert.ToByte(_shopOfferGetTypeEnumMethod.Invoke(offer, null));
                return true;
            }
            catch { return false; }
        }

        private static int GetSafePriceOffset(object offer)
        {
            if (offer == null || _shopWagonPriceOffsetField == null || !_shopWagonPriceOffsetField.DeclaringType.IsInstanceOfType(offer))
                return 0;
            try { return Convert.ToInt32(_shopWagonPriceOffsetField.GetValue(offer)); }
            catch { return 0; }
        }

        private static void OnShopWagonRefreshPostfix(object __instance)
        {
            if (_session == null || __instance == null || _shopOfferPriceField == null) return;
            if (!TryGetShopTypeByte(__instance, out byte hh)) return;

            if (_session.IdMapping.TryGetWagonResourceByVirtualByte(hh, out ResourceId customId) &&
                _session.Registries.Wagons.TryGet(customId, out WagonDefinition wd))
            {
                int price = Math.Max(0, wd.ShopRule.BaseBoltPrice + GetSafePriceOffset(__instance));
                try { _shopOfferPriceField.SetValue(__instance, price); } catch { }
            }
        }

        private static void OnShopUpgradeRefreshPostfix(object __instance)
        {
            if (_session == null || __instance == null || _shopOfferPriceField == null) return;
            if (!TryGetShopTypeByte(__instance, out byte hh)) return;

            int offset = GetSafePriceOffset(__instance);

            if (_session.IdMapping.TryGetModuleResourceByVirtualByte(hh, out ResourceId moduleId) &&
                _session.Registries.WagonModules.TryGet(moduleId, out WagonModuleDefinition modDef))
            {
                try
                {
                    _shopOfferPriceField.SetValue(__instance, Math.Max(0, modDef.BoltPrice + offset));
                    object model = GameModelRendererWrapper.ResolveModel(modDef.ModelId) ?? GameModelRendererWrapper.ResolveModelByKey("BoxWagon_1");
                    if (model != null && _wagonModelField != null) _wagonModelField.SetValue(__instance, model);
                }
                catch { }
                return;
            }

            int zeroIndexedLvl = _shopOfferGetLevelMethod != null && _shopOfferGetLevelMethod.DeclaringType.IsInstanceOfType(__instance)
                ? Convert.ToInt32(_shopOfferGetLevelMethod.Invoke(__instance, null))
                : 0;
            if (zeroIndexedLvl >= 3)
            {
                ResourceId wagonId = GameWagonWrapper.VanillaByteToResourceId(hh);
                if (wagonId.IsValid && _session.Registries.Upgrades.TryGetTier(wagonId, zeroIndexedLvl + 1, out UpgradeTierDefinition tierDef))
                {
                    try { _shopOfferPriceField.SetValue(__instance, Math.Max(0, tierDef.BoltPrice + offset)); } catch { }
                }
            }
        }

        private static bool OnShopUpgradeCanApplyPrefix(object __instance, object __0, ref bool __result)
        {
            if (_session == null || __instance == null || __0 == null) return true;
            if (!TryGetShopTypeByte(__instance, out byte hh)) return true;

            if (_session.IdMapping.TryGetModuleResourceByVirtualByte(hh, out ResourceId moduleId))
            {
                __result = GameWagonWrapper.Wrap(__0).CanAttachModule(moduleId);
                return false;
            }
            return true;
        }

        private static bool OnShopUpgradeApplyPrefix(object __instance)
        {
            if (_session == null || __instance == null || _shopOfferGetTargetWagonMethod == null ||
                !_shopOfferGetTargetWagonMethod.DeclaringType.IsInstanceOfType(__instance))
                return true;
            if (!TryGetShopTypeByte(__instance, out byte hh)) return true;

            if (!_session.IdMapping.TryGetModuleResourceByVirtualByte(hh, out ResourceId moduleId))
                return true;

            object targetWagon = null;
            try { targetWagon = _shopOfferGetTargetWagonMethod.Invoke(__instance, null); } catch { return false; }

            if (ModdedEntityRuntimeBridge.IsHostAuthority(__instance))
            {
                if (targetWagon != null && GameWagonWrapper.Wrap(targetWagon).TryAttachModule(moduleId))
                {
                    try
                    {
                        _shopOfferSetPurchasedMethod?.Invoke(__instance, new object[] { true });
                        if (_shopOfferSetTargetWagonMethod != null && _shopOfferSetTargetWagonMethod.DeclaringType.IsInstanceOfType(__instance))
                            _shopOfferSetTargetWagonMethod.Invoke(__instance, new object[] { null });
                        ModdedEntityRuntimeBridge.SetParent(null, __instance);
                    }
                    catch { }
                }
            }
            else
            {
                // Non-host client clears local preview; authoritative attachment arrives via Event 182
                try
                {
                    if (_shopOfferSetTargetWagonMethod != null && _shopOfferSetTargetWagonMethod.DeclaringType.IsInstanceOfType(__instance))
                        _shopOfferSetTargetWagonMethod.Invoke(__instance, new object[] { null });
                }
                catch { }
            }
            return false;
        }

        private static void OnShopGeneratePostfix(object __instance, object __0, object __1)
        {
            if (_session == null || __instance == null || _shopManagerOffersField == null) return;
            var offers = _shopManagerOffersField.GetValue(__instance) as IList;
            if (offers == null) return;

            ITrain train = __0 != null ? GameTrainWrapper.Wrap(__0) : null;
            VanillaBiomeKind biome = VanillaBiomeKind.Grassland;
            try { biome = (VanillaBiomeKind)Convert.ToInt32(__1); } catch { }

            var wagonWeights = new Dictionary<ResourceId, float>();
            var moduleWeights = new Dictionary<ResourceId, float>();
            int stationIndex = train != null ? Math.Max(0, (int)Math.Floor(Math.Max(0f, train.HeadPosition.X) / 100f)) : 0;

            HashSet<ResourceId> presentWagons = null;
            if (train != null)
            {
                presentWagons = new HashSet<ResourceId>();
                IReadOnlyList<IWagonInstance> cars = train.Carriages;
                for (int c = 0; c < cars.Count; c++)
                {
                    if (cars[c] != null && cars[c].DefinitionId.IsValid) presentWagons.Add(cars[c].DefinitionId);
                }
            }

            foreach (KeyValuePair<ResourceId, WagonDefinition> kvp in _session.Registries.Wagons.Entries)
            {
                WagonShopRule rule = kvp.Value.ShopRule;
                if (rule.SelectionWeight <= 0f || !rule.IsAllowedInBiome(biome)) continue;
                if (stationIndex < rule.MinStationIndex) continue;
                if (rule.UniquePerTrain && presentWagons != null && presentWagons.Contains(kvp.Key)) continue;
                wagonWeights[kvp.Key] = rule.SelectionWeight;
            }
            foreach (KeyValuePair<ResourceId, WagonModuleDefinition> kvp in _session.Registries.WagonModules.Entries)
            {
                if (kvp.Value.ShopWeight > 0f)
                {
                    moduleWeights[kvp.Key] = kvp.Value.ShopWeight;
                }
            }

            int bolts = 0;
            try
            {
                MethodInfo getBolts = __instance.GetType().GetMethod("aR", BindingFlags.Instance | BindingFlags.Public);
                if (getBolts != null) bolts = Convert.ToInt32(getBolts.Invoke(__instance, null));
            }
            catch { }

            var candidateCtx = new ShopCandidateContextImpl(biome, train, bolts, wagonWeights, moduleWeights);
            _session.Registries.Upgrades.InvokeCollectCandidates(candidateCtx);

            if (train != null && _wagonTypeEnum != null && offers.Count > 0 && ModdedEntityRuntimeBridge.IsHostAuthority(__instance))
            {
                int posXBucket = (int)Math.Round(train.HeadPosition.X);
                int seed = unchecked((train.TrainId * 397) ^ ((int)biome * 31) ^ (stationIndex * 1009) ^ (posXBucket * 53) ^ (offers.Count * 17) ^ 0x5A17);
                var deterministicRng = new Random(seed);
                TryInjectWeightedOffer(__instance, offers, wagonWeights, moduleWeights, train, deterministicRng);
            }

            var slotWrappers = new List<IShopOfferSlot>(offers.Count);
            for (int i = 0; i < offers.Count; i++)
            {
                object o = offers[i];
                if (o == null) continue;
                slotWrappers.Add(new ShopOfferSlotImpl(i, o));
            }
            _session.Registries.Upgrades.InvokeOffersGenerated(new ShopGeneratedContextImpl(biome, train, slotWrappers));
        }

        private static void TryInjectWeightedOffer(
            object shopMgr,
            IList offers,
            Dictionary<ResourceId, float> wagonWeights,
            Dictionary<ResourceId, float> moduleWeights,
            ITrain train,
            Random rng)
        {
            // Compete against approximate vanilla wagon pool weight (~14 wagons at weight 1.0 in O.Of::A)
            if (wagonWeights.Count > 0 && _shopWagonOfferCtor != null)
            {
                double totalWagonWeight = SumPositiveWeights(wagonWeights);
                if (totalWagonWeight > 0.0 && rng.NextDouble() < (totalWagonWeight / (totalWagonWeight + 14.0)))
                {
                    ResourceId chosenWagon = RollWeighted(wagonWeights, rng);
                    if (chosenWagon.IsValid && _session.IdMapping.TryGetVirtualWagonByte(chosenWagon, out byte wb))
                    {
                        for (int i = offers.Count - 1; i >= 0; i--)
                        {
                            object existing = offers[i];
                            if (existing == null || existing.GetType().Name != "QD") continue;
                            object newOffer = _shopWagonOfferCtor.Invoke(new object[] { shopMgr, 0, Enum.ToObject(_wagonTypeEnum, wb), 0 });
                            ReplaceShopOfferProperly(shopMgr, offers, i, existing, newOffer);
                            break;
                        }
                    }
                }
            }

            if (moduleWeights.Count > 0 && _shopUpgradeOfferCtor != null)
            {
                // Filter to modules compatible with at least one carriage before rolling
                var compatModules = new Dictionary<ResourceId, float>();
                IReadOnlyList<IWagonInstance> cars = train.Carriages;
                foreach (KeyValuePair<ResourceId, float> kvp in moduleWeights)
                {
                    if (kvp.Value <= 0f) continue;
                    for (int c = 0; c < cars.Count; c++)
                    {
                        if (cars[c].CanAttachModule(kvp.Key))
                        {
                            compatModules[kvp.Key] = kvp.Value;
                            break;
                        }
                    }
                }

                double totalModWeight = SumPositiveWeights(compatModules);
                if (totalModWeight > 0.0 && rng.NextDouble() < (totalModWeight / (totalModWeight + 3.0)))
                {
                    ResourceId chosenMod = RollWeighted(compatModules, rng);
                    if (chosenMod.IsValid && _session.IdMapping.TryGetVirtualModuleByte(chosenMod, out byte mb))
                    {
                        for (int i = offers.Count - 1; i >= 0; i--)
                        {
                            object existing = offers[i];
                            if (existing == null || existing.GetType().Name != "QO") continue;
                            object modOffer = _shopUpgradeOfferCtor.Invoke(new object[] { Enum.ToObject(_wagonTypeEnum, mb), 1, 0, shopMgr });
                            ReplaceShopOfferProperly(shopMgr, offers, i, existing, modOffer);
                            break;
                        }
                    }
                }
            }
        }

        private static void ReplaceShopOfferProperly(object shopMgr, IList offers, int index, object existing, object replacement)
        {
            object pedestal = ModdedEntityRuntimeBridge.GetParent(existing);
            int slotByte = 0;
            try
            {
                if (_shopOfferGetLevelMethod != null && _shopOfferGetLevelMethod.DeclaringType.IsInstanceOfType(existing))
                    slotByte = Convert.ToInt32(_shopOfferGetLevelMethod.Invoke(existing, null));
            }
            catch (Exception ex)
            {
                _logger?.Warn("Shop: Failed reading existing offer slot level: " + ex.Message);
            }

            ModdedEntityRuntimeBridge.SetParent(null, existing);
            ModdedEntityRuntimeBridge.DestroyEntity(existing, true);

            offers[index] = replacement;
            try
            {
                if (_shopOfferSetLevelMethod != null && _shopOfferSetLevelMethod.DeclaringType.IsInstanceOfType(replacement))
                    _shopOfferSetLevelMethod.Invoke(replacement, new object[] { slotByte });
            }
            catch (Exception ex)
            {
                _logger?.Warn("Shop: Failed applying offer slot level: " + ex.Message);
            }

            if (pedestal != null)
            {
                ModdedEntityRuntimeBridge.SetParent(pedestal, replacement);
            }
            else
            {
                ModdedEntityRuntimeBridge.AddEntityChild(shopMgr, replacement);
            }

            try
            {
                if (_shopOfferBindPedestalMethod != null && _shopOfferBindPedestalMethod.DeclaringType.IsInstanceOfType(replacement))
                    _shopOfferBindPedestalMethod.Invoke(replacement, null);

                if (_shopOfferRefreshMethod != null && _shopOfferRefreshMethod.DeclaringType.IsInstanceOfType(replacement))
                    _shopOfferRefreshMethod.Invoke(replacement, null);
                else if (_shopUpgradeRefreshMethod != null && _shopUpgradeRefreshMethod.DeclaringType.IsInstanceOfType(replacement))
                    _shopUpgradeRefreshMethod.Invoke(replacement, null);
            }
            catch (Exception ex)
            {
                _logger?.Warn("Shop: Failed refreshing replaced offer '" + replacement.GetType().FullName + "': " + ex.Message);
            }
        }

        private static double SumPositiveWeights(Dictionary<ResourceId, float> weights)
        {
            double total = 0.0;
            foreach (float w in weights.Values)
            {
                if (w > 0f) total += w;
            }
            return total;
        }

        private static ResourceId RollWeighted(Dictionary<ResourceId, float> weights, Random rng)
        {
            double total = SumPositiveWeights(weights);
            if (total <= 0.0) return default(ResourceId);
            double r = rng.NextDouble() * total;
            double acc = 0.0;
            ResourceId lastPositive = default(ResourceId);
            foreach (KeyValuePair<ResourceId, float> kvp in weights)
            {
                if (kvp.Value <= 0f) continue;
                lastPositive = kvp.Key;
                acc += kvp.Value;
                if (r <= acc) return kvp.Key;
            }
            return lastPositive;
        }

        // ---- Save v2 & Event 181/182 Extension Sync ----

        private static void QueueDeltaForCarriage(object nativeWagon, WagonInstanceExtensionState ext)
        {
            VanillaCarriageExtensionWireEntry entry = BuildWireEntryForWagon(nativeWagon, ext);
            if (entry == null) return;
            lock (DeltaLock)
            {
                for (int i = PendingDeltaBatch.Count - 1; i >= 0; i--)
                {
                    if (PendingDeltaBatch[i].TrainId == entry.TrainId && PendingDeltaBatch[i].CarriageIndex == entry.CarriageIndex)
                        PendingDeltaBatch.RemoveAt(i);
                }
                PendingDeltaBatch.Add(entry);
            }
        }

        private static void FlushPendingDeltas()
        {
            List<VanillaCarriageExtensionWireEntry> batch;
            lock (DeltaLock)
            {
                if (PendingDeltaBatch.Count == 0) return;
                batch = new List<VanillaCarriageExtensionWireEntry>(PendingDeltaBatch);
                PendingDeltaBatch.Clear();
            }
            _session?.Multiplayer.BroadcastWagonExtensionDelta(batch);
        }

        private static VanillaCarriageExtensionWireEntry BuildWireEntryForWagon(object nativeWagon, WagonInstanceExtensionState ext)
        {
            GameWagonWrapper gw = GameWagonWrapper.Wrap(nativeWagon);
            ITrain train = gw.Train;
            int idx = gw.CarriageIndex;
            if (train == null || idx < 0) return null;

            var entry = new VanillaCarriageExtensionWireEntry
            {
                TrainId = train.TrainId,
                CarriageIndex = idx,
                EntityNetId = gw.EntityId,
                WagonTypeId = gw.DefinitionId.ToString(),
                ExtendedLevel = gw.Level >= 4 ? gw.Level : 0
            };

            if (ext != null)
            {
                lock (ext.Sync)
                {
                    for (int i = 0; i < ext.Modules.Count; i++)
                    {
                        var m = ext.Modules[i];
                        entry.AttachedModules.Add(m.ModuleId.ToString());
                        Dictionary<string, SyncedWireValue> vals = m.SnapshotWireValues();
                        foreach (KeyValuePair<string, SyncedWireValue> kvp in vals)
                        {
                            entry.SyncedProperties[i + ":" + m.ModuleId + ":" + kvp.Key] = kvp.Value;
                        }
                    }
                }
            }
            return entry;
        }

        private static VanillaTrainExtensionsSaveData SnapshotExtensionsForSave()
        {
            var data = new VanillaTrainExtensionsSaveData();
            IReadOnlyList<ITrain> trains = GameWorldContextWrapper.Current().Trains;
            for (int t = 0; t < trains.Count; t++)
            {
                IReadOnlyList<IWagonInstance> cars = trains[t].Carriages;
                for (int c = 0; c < cars.Count; c++)
                {
                    if (!(cars[c] is GameWagonWrapper gw)) continue;
                    bool hasExt = GameWagonWrapper.TryGetExtensionState(gw.NativeWagon, out WagonInstanceExtensionState ext);
                    int extLvl = gw.Level >= 4 ? gw.Level : 0;
                    if (extLvl == 0 && (!hasExt || ext.Modules.Count == 0)) continue;

                    var entry = new VanillaCarriageExtensionEntry
                    {
                        TrainIndex = t,
                        CarriageIndex = c,
                        VanillaType = gw.DefinitionId.ToString(),
                        ExtendedLevel = extLvl
                    };

                    if (hasExt)
                    {
                        lock (ext.Sync)
                        {
                            for (int m = 0; m < ext.Modules.Count; m++)
                            {
                                var mod = ext.Modules[m];
                                entry.AttachedModules.Add(mod.ModuleId.ToString());
                                Dictionary<string, string> sv = mod.SnapshotSaveValues();
                                foreach (KeyValuePair<string, string> kvp in sv)
                                {
                                    entry.SyncedProperties[m + ":" + mod.ModuleId + ":" + kvp.Key] = new JValue(kvp.Value);
                                }
                            }
                        }
                    }

                    data.Carriages.Add(entry);
                }
            }
            return data;
        }

        private static void RestoreExtensionsFromSave(VanillaTrainExtensionsSaveData data)
        {
            if (data == null || data.Carriages == null || data.Carriages.Count == 0) return;
            IReadOnlyList<ITrain> trains = GameWorldContextWrapper.Current().Trains;
            for (int i = 0; i < data.Carriages.Count; i++)
            {
                VanillaCarriageExtensionEntry entry = data.Carriages[i];
                if (entry == null || entry.TrainIndex < 0 || entry.TrainIndex >= trains.Count) continue;
                IWagonInstance wagon = trains[entry.TrainIndex].GetCarriageAt(entry.CarriageIndex);
                if (!(wagon is GameWagonWrapper gw)) continue;

                if (!string.IsNullOrEmpty(entry.VanillaType) &&
                    !string.Equals(gw.DefinitionId.ToString(), entry.VanillaType, StringComparison.Ordinal))
                {
                    _logger?.Warn(
                        "SaveSidecar: Skipped restoring extension at train=" + entry.TrainIndex + " slot=" + entry.CarriageIndex +
                        " (expected '" + entry.VanillaType + "', found '" + gw.DefinitionId + "').");
                    continue;
                }

                if (entry.ExtendedLevel >= 4)
                {
                    gw.SetLevelSilently(entry.ExtendedLevel);
                }

                for (int m = 0; m < entry.AttachedModules.Count; m++)
                {
                    if (!ResourceId.TryParse(entry.AttachedModules[m], out ResourceId modId)) continue;
                    if (!gw.CanAttachModule(modId))
                    {
                        _logger?.Warn(
                            "SaveSidecar: Skipped incompatible or excess module '" + modId + "' at train=" +
                            entry.TrainIndex + " slot=" + entry.CarriageIndex + " (wagon='" + gw.DefinitionId + "').");
                        continue;
                    }
                    string prefix = m + ":" + modId + ":";
                    var saveProps = new Dictionary<string, string>(StringComparer.Ordinal);
                    if (entry.SyncedProperties != null)
                    {
                        foreach (KeyValuePair<string, JToken> kvp in entry.SyncedProperties)
                        {
                            if (kvp.Key.StartsWith(prefix, StringComparison.Ordinal))
                                saveProps[kvp.Key.Substring(prefix.Length)] = kvp.Value?.ToString() ?? string.Empty;
                        }
                    }
                    gw.AttachModuleInternal(modId, null, saveProps, markDirty: false);
                }
            }
        }

        private static List<VanillaCarriageExtensionWireEntry> ExportExtensionsForWire()
        {
            var list = new List<VanillaCarriageExtensionWireEntry>();
            IReadOnlyList<ITrain> trains = GameWorldContextWrapper.Current().Trains;
            for (int t = 0; t < trains.Count; t++)
            {
                IReadOnlyList<IWagonInstance> cars = trains[t].Carriages;
                for (int c = 0; c < cars.Count; c++)
                {
                    if (!(cars[c] is GameWagonWrapper gw)) continue;
                    bool hasExt = GameWagonWrapper.TryGetExtensionState(gw.NativeWagon, out WagonInstanceExtensionState ext);
                    if (gw.Level < 4 && (!hasExt || ext.Modules.Count == 0)) continue;
                    VanillaCarriageExtensionWireEntry entry = BuildWireEntryForWagon(gw.NativeWagon, ext);
                    if (entry != null) list.Add(entry);
                }
            }
            return list;
        }

        private static void ApplyExtensionsFromWire(IReadOnlyList<VanillaCarriageExtensionWireEntry> entries)
        {
            if (entries == null || entries.Count == 0) return;
            IReadOnlyList<ITrain> trains = GameWorldContextWrapper.Current().Trains;
            for (int i = 0; i < entries.Count; i++)
            {
                VanillaCarriageExtensionWireEntry entry = entries[i];
                GameTrainWrapper targetTrain = null;
                for (int t = 0; t < trains.Count; t++)
                {
                    if (trains[t].TrainId == entry.TrainId && trains[t] is GameTrainWrapper gt)
                    {
                        targetTrain = gt;
                        break;
                    }
                }
                if (targetTrain == null) continue;
                if (!(targetTrain.GetCarriageAt(entry.CarriageIndex) is GameWagonWrapper gw)) continue;

                if (!string.IsNullOrEmpty(entry.WagonTypeId) &&
                    !string.Equals(gw.DefinitionId.ToString(), entry.WagonTypeId, StringComparison.Ordinal))
                {
                    _logger?.Warn(
                        "NetSync: Skipped wagon extension delta at train=" + entry.TrainId + " slot=" + entry.CarriageIndex +
                        " (expected '" + entry.WagonTypeId + "', found '" + gw.DefinitionId + "').");
                    continue;
                }

                if (entry.ExtendedLevel >= 4 && gw.Level != entry.ExtendedLevel)
                {
                    gw.SetLevelSilently(entry.ExtendedLevel);
                }
                else if (entry.ExtendedLevel == 0 && gw.Level >= 4)
                {
                    gw.SetLevelSilently(3);
                }

                WagonInstanceExtensionState ext = GameWagonWrapper.GetOrCreateExtensionState(gw.NativeWagon);
                bool layoutMatches = false;
                List<AttachedWagonModuleInstance> existingSnapshot;
                lock (ext.Sync)
                {
                    existingSnapshot = new List<AttachedWagonModuleInstance>(ext.Modules);
                    if (ext.Modules.Count == entry.AttachedModules.Count)
                    {
                        layoutMatches = true;
                        for (int m = 0; m < entry.AttachedModules.Count; m++)
                        {
                            if (!string.Equals(ext.Modules[m].ModuleId.ToString(), entry.AttachedModules[m], StringComparison.Ordinal))
                            {
                                layoutMatches = false;
                                break;
                            }
                        }
                    }
                }

                if (layoutMatches)
                {
                    // Update synced properties in place so local module fields/timers stay intact!
                    for (int m = 0; m < existingSnapshot.Count; m++)
                    {
                        string prefix = m + ":" + existingSnapshot[m].ModuleId + ":";
                        var props = new Dictionary<string, SyncedWireValue>(StringComparer.Ordinal);
                        foreach (KeyValuePair<string, SyncedWireValue> kvp in entry.SyncedProperties)
                        {
                            if (kvp.Key.StartsWith(prefix, StringComparison.Ordinal))
                                props[kvp.Key.Substring(prefix.Length)] = kvp.Value;
                        }
                        if (props.Count > 0) existingSnapshot[m].ApplyWireValues(props);
                    }
                    continue;
                }

                // Module composition changed: detach outside lock, then rebuild
                lock (ext.Sync) { ext.Modules.Clear(); }
                for (int m = 0; m < existingSnapshot.Count; m++)
                {
                    try { existingSnapshot[m].Behavior.OnDetached(gw); } catch { }
                }

                for (int m = 0; m < entry.AttachedModules.Count; m++)
                {
                    if (!ResourceId.TryParse(entry.AttachedModules[m], out ResourceId modId)) continue;
                    string prefix = m + ":" + modId + ":";
                    var props = new Dictionary<string, SyncedWireValue>(StringComparer.Ordinal);
                    foreach (KeyValuePair<string, SyncedWireValue> kvp in entry.SyncedProperties)
                    {
                        if (kvp.Key.StartsWith(prefix, StringComparison.Ordinal))
                            props[kvp.Key.Substring(prefix.Length)] = kvp.Value;
                    }
                    gw.AttachModuleInternal(modId, props, null, markDirty: false);
                }
            }
        }

        private static void ClearRemoteExtensions()
        {
            ResetDeltaQueue();

            // Never wipe host-local modules on disconnect
            if (GameWorldContextWrapper.Current().IsHostAuthority) return;

            IReadOnlyList<ITrain> trains = GameWorldContextWrapper.Current().Trains;
            for (int t = 0; t < trains.Count; t++)
            {
                IReadOnlyList<IWagonInstance> cars = trains[t].Carriages;
                for (int c = 0; c < cars.Count; c++)
                {
                    if (!(cars[c] is GameWagonWrapper gw)) continue;
                    ModdedEntityRuntimeBridge.CleanupWagonExtensionsOnDispose(gw.NativeWagon);
                }
            }
            GameWorldContextWrapper.ClearActiveContext();
        }

        // ---- Shop Context Implementations ----

        private sealed class ShopCandidateContextImpl : IShopCandidateContext
        {
            private readonly Dictionary<ResourceId, float> _wagonWeights;
            private readonly Dictionary<ResourceId, float> _moduleWeights;

            public VanillaBiomeKind TargetBiome { get; }
            public ITrain Train { get; }
            public int AvailableBolts { get; }

            public ShopCandidateContextImpl(
                VanillaBiomeKind targetBiome,
                ITrain train,
                int availableBolts,
                Dictionary<ResourceId, float> wagonWeights,
                Dictionary<ResourceId, float> moduleWeights)
            {
                TargetBiome = targetBiome;
                Train = train;
                AvailableBolts = availableBolts;
                _wagonWeights = wagonWeights;
                _moduleWeights = moduleWeights;
            }

            public void SetWagonWeight(ResourceId wagonId, float weight)
            {
                if (!wagonId.IsValid) throw new ArgumentException("wagonId must be valid.", nameof(wagonId));
                if (float.IsNaN(weight) || float.IsInfinity(weight) || weight < 0f)
                    throw new ArgumentOutOfRangeException(nameof(weight));
                ResourceId norm = VanillaContentIds.NormalizeWagonId(wagonId);
                if (weight == 0f) _wagonWeights.Remove(norm);
                else _wagonWeights[norm] = weight;
            }

            public void RemoveWagonCandidate(ResourceId wagonId)
            {
                if (!wagonId.IsValid) throw new ArgumentException("wagonId must be valid.", nameof(wagonId));
                _wagonWeights.Remove(VanillaContentIds.NormalizeWagonId(wagonId));
            }

            public void SetModuleWeight(ResourceId moduleId, float weight)
            {
                if (!moduleId.IsValid) throw new ArgumentException("moduleId must be valid.", nameof(moduleId));
                if (float.IsNaN(weight) || float.IsInfinity(weight) || weight < 0f)
                    throw new ArgumentOutOfRangeException(nameof(weight));
                if (weight == 0f) _moduleWeights.Remove(moduleId);
                else _moduleWeights[moduleId] = weight;
            }

            public void RemoveModuleCandidate(ResourceId moduleId)
            {
                if (!moduleId.IsValid) throw new ArgumentException("moduleId must be valid.", nameof(moduleId));
                _moduleWeights.Remove(moduleId);
            }
        }

        private sealed class ShopOfferSlotImpl : IShopOfferSlot
        {
            private readonly object _nativeOffer;
            public int SlotIndex { get; }
            public ShopOfferKind Kind { get; }
            public ResourceId TargetId { get; }
            public int TargetLevel { get; }

            public int BoltPrice
            {
                get
                {
                    if (_shopOfferPriceField == null) return 0;
                    try { return Convert.ToInt32(_shopOfferPriceField.GetValue(_nativeOffer)); } catch { return 0; }
                }
                set
                {
                    if (value < 0) throw new ArgumentOutOfRangeException(nameof(value), "BoltPrice must be >= 0.");
                    if (_shopOfferPriceField == null) return;
                    try { _shopOfferPriceField.SetValue(_nativeOffer, value); } catch { }
                }
            }

            public ShopOfferSlotImpl(int slotIndex, object nativeOffer)
            {
                SlotIndex = slotIndex;
                _nativeOffer = nativeOffer;
                string tn = nativeOffer.GetType().Name;
                if (tn == "QO")
                {
                    TryGetShopTypeByte(nativeOffer, out byte hh);
                    if (_session.IdMapping.TryGetModuleResourceByVirtualByte(hh, out ResourceId modId))
                    {
                        Kind = ShopOfferKind.WagonModule;
                        TargetId = modId;
                    }
                    else
                    {
                        Kind = ShopOfferKind.WagonUpgrade;
                        TargetId = GameWagonWrapper.VanillaByteToResourceId(hh);
                        try
                        {
                            TargetLevel = _shopOfferGetLevelMethod != null && _shopOfferGetLevelMethod.DeclaringType.IsInstanceOfType(nativeOffer)
                                ? Convert.ToInt32(_shopOfferGetLevelMethod.Invoke(nativeOffer, null)) + 1
                                : 1;
                        }
                        catch { TargetLevel = 1; }
                    }
                }
                else if (tn == "QD")
                {
                    Kind = ShopOfferKind.NewWagon;
                    TryGetShopTypeByte(nativeOffer, out byte hh);
                    TargetId = GameWagonWrapper.VanillaByteToResourceId(hh);
                }
                else
                {
                    Kind = ShopOfferKind.EngineUpgrade;
                    TargetId = VanillaContentIds.SteamEngine;
                }
            }
        }

        private sealed class ShopGeneratedContextImpl : IShopGeneratedContext
        {
            public VanillaBiomeKind TargetBiome { get; }
            public ITrain Train { get; }
            public IReadOnlyList<IShopOfferSlot> Offers { get; }

            public ShopGeneratedContextImpl(VanillaBiomeKind targetBiome, ITrain train, List<IShopOfferSlot> offers)
            {
                TargetBiome = targetBiome;
                Train = train;
                Offers = new ReadOnlyCollection<IShopOfferSlot>(offers);
            }
        }
    }
}
