using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using OnRailed.Api;
using OnRailed.Api.Content;
using OnRailed.Api.Modifiers;
using OnRailed.GameBridge.Entities;
using OnRailed.GameBridge.Symbols;
using OnRailed.Runtime;
using OnRailed.Runtime.Modifiers;

namespace OnRailed.GameBridge.Modifiers
{
    /// <summary>
    /// Host-authoritative Harmony hooks applying registered <see cref="StartingTrainModifier"/> instances
    /// whenever a new run's initial train composition is assembled (excluding Tutorial and background trains).
    /// </summary>
    internal static class StartingTrainHooks
    {
        private static readonly ConditionalWeakTable<object, object> AppliedTrains =
            new ConditionalWeakTable<object, object>();

        private static RuntimeSession _session;
        private static IModLogger _logger;
        private static Type _wagonTypeEnum;
        private static Type _simContextType;
        private static Type _gameModeEnumType;
        private static int _repositionGuardSiteCount;
        internal static int LastRepositionGuardSiteCount => _repositionGuardSiteCount;
        private static Dictionary<Type, string> _modeTypeToName;
        private static FieldInfo _savedCarriagesField;
        private static FieldInfo _trainProgressField;
        private static MethodInfo _getCarriages;
        private static MethodInfo _appendCarriage;
        private static MethodInfo _removeCarriage;
        private static MethodInfo _createWagonByType;
        private static MethodInfo _fillInitialCommodities;

        internal static int Install(Harmony harmony, RuntimeSession session, SymbolBindingManager symbols, IModLogger logger)
        {
            _session = session;
            _logger = logger;
            if (harmony == null || session == null || symbols == null) return 0;

            Type trainType = symbols.ResolveType(SymbolKeys.Types.TrainEntity);
            Type wagonBaseType = symbols.ResolveType(SymbolKeys.Types.WagonBase);
            _wagonTypeEnum = symbols.ResolveType(SymbolKeys.Types.WagonTypeEnum);
            _simContextType = symbols.ResolveType(SymbolKeys.Types.SimContext);
            _getCarriages = symbols.ResolveMethod(SymbolKeys.Methods.TrainEntityGetCarriages);
            _createWagonByType = symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseCreateByType);

            if (trainType == null || wagonBaseType == null || _wagonTypeEnum == null || _getCarriages == null || _createWagonByType == null)
            {
                logger?.Warn("StartingTrainHooks: Core train/wagon symbols unavailable; skipping install.");
                return 0;
            }

            _gameModeEnumType = trainType.Assembly.GetType("GameEngine.GameMode", throwOnError: false);
            _modeTypeToName = BuildGameModeTypeLookup(trainType.Assembly, _gameModeEnumType);
            _savedCarriagesField = trainType.GetField("CHu", BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _trainProgressField = trainType.GetField("CHo", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _appendCarriage = trainType.GetMethod("a", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { wagonBaseType }, null);
            _removeCarriage = trainType.GetMethod("A", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { wagonBaseType }, null);
            _fillInitialCommodities = wagonBaseType.GetMethod("aY", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);

            if (_appendCarriage == null || _removeCarriage == null)
            {
                logger?.Warn("StartingTrainHooks: AppendCarriage/RemoveCarriage not resolved; skipping install.");
                return 0;
            }
            if (_savedCarriagesField == null)
            {
                logger?.Warn("StartingTrainHooks: SavedCarriages field (CHu) not resolved; Sandbox saved-train check will be skipped.");
            }
            if (_modeTypeToName.Count == 0)
            {
                logger?.Warn("StartingTrainHooks: GameEngine.GameMode lookup map is empty; Tutorial/MenuBackground filtering may be incomplete.");
            }

            int patched = 0;
            MethodInfo sandboxPrefix = typeof(StartingTrainHooks).GetMethod(nameof(SetupSavedOrFreshPrefix), BindingFlags.Static | BindingFlags.NonPublic);
            MethodInfo sandboxPostfix = typeof(StartingTrainHooks).GetMethod(nameof(SetupSavedOrFreshPostfix), BindingFlags.Static | BindingFlags.NonPublic);
            MethodInfo standardPostfix = typeof(StartingTrainHooks).GetMethod(nameof(SetupStandardPostfix), BindingFlags.Static | BindingFlags.NonPublic);
            MethodInfo presetPostfix = typeof(StartingTrainHooks).GetMethod(nameof(SetupPresetPostfix), BindingFlags.Static | BindingFlags.NonPublic);

            MethodInfo setupSavedOrFresh = trainType.GetMethod("aO", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
            if (MethodLookup.TryPatch(
                harmony,
                setupSavedOrFresh,
                prefix: new HarmonyMethod(sandboxPrefix),
                postfix: new HarmonyMethod(sandboxPostfix),
                logger,
                "M5StartingTrain: TrainEntity::aO() [saved-or-fresh initial setup]"))
            {
                patched++;
            }

            MethodInfo setupStandardA = trainType.GetMethod("ao", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
            if (MethodLookup.TryPatch(
                harmony,
                setupStandardA,
                prefix: null,
                postfix: new HarmonyMethod(standardPostfix),
                logger,
                "M5StartingTrain: TrainEntity::ao() [standard/endless/challenge/versus initial setup]"))
            {
                patched++;
            }

            MethodInfo setupStandardB = trainType.GetMethod("aP", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
            if (MethodLookup.TryPatch(
                harmony,
                setupStandardB,
                prefix: null,
                postfix: new HarmonyMethod(standardPostfix),
                logger,
                "M5StartingTrain: TrainEntity::aP() [alternate initial setup]"))
            {
                patched++;
            }

            Type enumEnumerable = typeof(IEnumerable<>).MakeGenericType(_wagonTypeEnum);
            MethodInfo setupPreset = trainType.GetMethod("A", BindingFlags.Instance | BindingFlags.Public, null, new[] { enumEnumerable }, null);
            if (MethodLookup.TryPatch(
                harmony,
                setupPreset,
                prefix: null,
                postfix: new HarmonyMethod(presetPostfix),
                logger,
                "M5StartingTrain: TrainEntity::A(IEnumerable<WagonType>) [preset initial setup]"))
            {
                patched++;
            }

            // Null-safety guards for vanilla m.mF::a(Io) & m.mF::ar() when starting trains have 5+ wagons
            // (aT() >= initial rail count CHQ causes client frame-1 n.nN::Z() -> m.mF::aR() -> m.mF::a(null)
            // to dereference P_0.axW in vanilla IL, or ar() to index null un-replicated carriages).
            if (_simContextType != null)
            {
                MethodInfo repositionMethod = trainType.GetMethod(
                    "a",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                    null,
                    new[] { _simContextType },
                    null);
                if (repositionMethod != null && repositionMethod.ReturnType == typeof(void))
                {
                    _repositionGuardSiteCount = 0;
                    MethodInfo transpiler = typeof(StartingTrainHooks).GetMethod(
                        nameof(RepositionNullSimContextTranspiler),
                        BindingFlags.Static | BindingFlags.NonPublic);
                    if (MethodLookup.TryPatch(
                        harmony,
                        repositionMethod,
                        prefix: null,
                        postfix: null,
                        logger,
                        "M5Guard: " + trainType.FullName + "::a(" + _simContextType.Name + ") [null-safe SimContext rail traversal]",
                        transpiler: new HarmonyMethod(transpiler)))
                    {
                        patched++;
                        if (_repositionGuardSiteCount == 0)
                        {
                            logger?.Warn("StartingTrainHooks: TrainEntity::a(Io) transpiler matched 0 rail-traversal site(s); verify IL pattern.");
                        }
                        else
                        {
                            logger?.Info("StartingTrainHooks: Guarded " + _repositionGuardSiteCount + " null-SimContext rail traversal site(s) in " + trainType.FullName + "::a(Io).");
                        }
                    }
                }
            }

            MethodInfo statsTickMethod = trainType.GetMethod(
                "ar",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null,
                Type.EmptyTypes,
                null);
            if (statsTickMethod != null && statsTickMethod.ReturnType == typeof(void))
            {
                MethodInfo statsPrefix = typeof(StartingTrainHooks).GetMethod(
                    nameof(GuardTrainStatsTickPrefix),
                    BindingFlags.Static | BindingFlags.NonPublic);
                if (MethodLookup.TryPatch(
                    harmony,
                    statsTickMethod,
                    prefix: new HarmonyMethod(statsPrefix),
                    postfix: null,
                    logger,
                    "M5Guard: " + trainType.FullName + "::ar() [null-carriage replication guard]"))
                {
                    patched++;
                }
            }

            // Unify Host & Client to rear-overhang placement for 5+ carriage starting trains:
            // Host naturally keeps CHo at the front of the initial rail runway (extra wagons overhang behind rail 0),
            // whereas vanilla's Client CHD deserializer (m.mF/A::A(jF, float)) clamps CHo up to >= aT(), pushing
            // the train forward and causing Host/Client desync. Restore Host's exact CHo on Client instead.
            Type entityBaseForSync = symbols.ResolveType(SymbolKeys.Types.EntityBase);
            MethodInfo clientProgressSetter = FindClientProgressSyncSetter(trainType, entityBaseForSync);
            if (clientProgressSetter != null && _trainProgressField != null)
            {
                MethodInfo unclampPostfix = typeof(StartingTrainHooks).GetMethod(
                    nameof(UnclampClientTrainProgressPostfix),
                    BindingFlags.Static | BindingFlags.NonPublic);
                if (MethodLookup.TryPatch(
                    harmony,
                    clientProgressSetter,
                    prefix: null,
                    postfix: new HarmonyMethod(unclampPostfix),
                    logger,
                    "M5StartingTrain: " + clientProgressSetter.DeclaringType.FullName + "::" + clientProgressSetter.Name + "(jF, Single) [allow Client rear-overhang CHo < aT()]"))
                {
                    patched++;
                }
            }

            if (patched > 0)
            {
                logger?.Info("StartingTrainHooks: Installed " + patched + " starting-train hook(s) (mapped " + _modeTypeToName.Count + " GameMode types).");
            }
            return patched;
        }

        private static bool IsLdarg1(CodeInstruction ci)
        {
            if (ci.opcode == OpCodes.Ldarg_1) return true;
            if ((ci.opcode == OpCodes.Ldarg_S || ci.opcode == OpCodes.Ldarg) && ci.operand != null)
            {
                try { return Convert.ToInt32(ci.operand) == 1; }
                catch { return false; }
            }
            return false;
        }

        /// <summary>
        /// Replaces every `rail.D(P_0.axW)` sequence inside <c>m.mF::a(Io)</c> with a null-safe check on
        /// <c>P_0</c>, <c>rail</c>, and <c>P_0.axW</c> so <c>m.mF::aR() -> a(null)</c> falls back to the
        /// existing vanilla `if (or2 == null) or2 = or3/or5;` path instead of crashing with NullReferenceException
        /// when a 5+ carriage starting train spans past initial rail count CHQ.
        /// </summary>
        internal static IEnumerable<CodeInstruction> RepositionNullSimContextTranspiler(
            IEnumerable<CodeInstruction> instructions,
            ILGenerator il)
        {
            var list = new List<CodeInstruction>(instructions);
            if (_simContextType == null || il == null) return list;

            var output = new List<CodeInstruction>(list.Count + 36);
            int guarded = 0;

            for (int i = 0; i < list.Count; i++)
            {
                if (i + 2 < list.Count &&
                    list[i + 1].labels.Count == 0 &&
                    list[i + 2].labels.Count == 0 &&
                    IsLdarg1(list[i]) &&
                    list[i + 1].opcode == OpCodes.Ldfld &&
                    list[i + 1].operand is FieldInfo gridField &&
                    gridField.DeclaringType == _simContextType &&
                    (list[i + 2].opcode == OpCodes.Callvirt || list[i + 2].opcode == OpCodes.Call) &&
                    list[i + 2].operand is MethodInfo nextRailMethod &&
                    !nextRailMethod.IsStatic &&
                    nextRailMethod.ReturnType == nextRailMethod.DeclaringType)
                {
                    ParameterInfo[] mps = nextRailMethod.GetParameters();
                    if (mps.Length == 1 && mps[0].ParameterType == gridField.FieldType)
                    {
                        Label skipPopBoth = il.DefineLabel();
                        Label skipPopRail = il.DefineLabel();
                        Label done = il.DefineLabel();

                        // Stack on entry: [rail]
                        var first = new CodeInstruction(OpCodes.Ldarg_1);
                        first.labels.AddRange(list[i].labels);
                        first.blocks.AddRange(list[i].blocks);
                        output.Add(first);
                        output.Add(new CodeInstruction(OpCodes.Brfalse, skipPopRail));

                        output.Add(new CodeInstruction(OpCodes.Dup));
                        output.Add(new CodeInstruction(OpCodes.Brfalse, skipPopRail));

                        output.Add(new CodeInstruction(OpCodes.Ldarg_1));
                        output.Add(new CodeInstruction(OpCodes.Ldfld, gridField));
                        output.Add(new CodeInstruction(OpCodes.Dup));
                        output.Add(new CodeInstruction(OpCodes.Brfalse, skipPopBoth));

                        output.Add(new CodeInstruction(list[i + 2].opcode, nextRailMethod));
                        output.Add(new CodeInstruction(OpCodes.Br, done));

                        var popBoth = new CodeInstruction(OpCodes.Pop);
                        popBoth.labels.Add(skipPopBoth);
                        output.Add(popBoth);

                        var popRail = new CodeInstruction(OpCodes.Pop);
                        popRail.labels.Add(skipPopRail);
                        output.Add(popRail);
                        output.Add(new CodeInstruction(OpCodes.Ldnull));

                        var doneInst = new CodeInstruction(OpCodes.Nop);
                        doneInst.labels.Add(done);
                        doneInst.blocks.AddRange(list[i + 2].blocks);
                        output.Add(doneInst);

                        guarded++;
                        i += 2;
                        continue;
                    }
                }

                output.Add(list[i]);
            }

            _repositionGuardSiteCount = guarded;
            return output;
        }

        private static MethodInfo FindClientProgressSyncSetter(Type trainType, Type entityBaseType)
        {
            if (trainType == null || entityBaseType == null) return null;
            const BindingFlags AnyInst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            foreach (Type nt in trainType.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
            {
                foreach (MethodInfo mi in nt.GetMethods(AnyInst | BindingFlags.DeclaredOnly))
                {
                    if (mi.ReturnType != typeof(void)) continue;
                    ParameterInfo[] ps = mi.GetParameters();
                    if (ps.Length == 2 && ps[0].ParameterType == entityBaseType && ps[1].ParameterType == typeof(float))
                    {
                        int bodyLen = mi.GetMethodBody()?.GetILAsByteArray()?.Length ?? 0;
                        if (bodyLen >= 25)
                        {
                            return mi;
                        }
                    }
                }
            }
            return null;
        }

        private static void UnclampClientTrainProgressPostfix(object __0, float __1, bool __runOriginal)
        {
            if (!__runOriginal || __0 == null || _trainProgressField == null) return;
            if (float.IsNaN(__1) || float.IsInfinity(__1) || __1 < 0f) return;
            try
            {
                float cur = (float)_trainProgressField.GetValue(__0);
                if (cur > __1)
                {
                    _trainProgressField.SetValue(__0, __1);
                }
            }
            catch
            {
            }
        }

        private static bool GuardTrainStatsTickPrefix(object __instance)
        {
            if (__instance == null || _getCarriages == null) return true;
            try
            {
                if (!(_getCarriages.Invoke(__instance, null) is IList list)) return false;
                for (int i = 1; i < list.Count; i++)
                {
                    if (list[i] == null) return false;
                }
            }
            catch
            {
                return false;
            }
            return true;
        }

        private static void SetupSavedOrFreshPrefix(object __instance, out bool __state)
        {
            __state = false;
            if (__instance == null || _savedCarriagesField == null) return;
            try
            {
                object saved = _savedCarriagesField.GetValue(_savedCarriagesField.IsStatic ? null : __instance);
                __state = saved == null || (saved is ICollection col && col.Count == 0);
            }
            catch (Exception ex)
            {
                _logger?.Warn("StartingTrainHooks: Failed reading saved carriages (CHu); skipping aO hook. " + ex.Message);
                __state = false;
            }
        }

        private static void SetupSavedOrFreshPostfix(object __instance, bool __state)
        {
            if (__state)
            {
                ApplyModifiers(__instance, StartingTrainTrigger.Standard, fillInitialCommoditiesOnVanilla: true);
            }
        }

        private static void SetupStandardPostfix(object __instance)
        {
            ApplyModifiers(__instance, StartingTrainTrigger.Standard, fillInitialCommoditiesOnVanilla: false);
        }

        private static void SetupPresetPostfix(object __instance)
        {
            ApplyModifiers(__instance, StartingTrainTrigger.Preset, fillInitialCommoditiesOnVanilla: false);
        }

        private static void ApplyModifiers(object nativeTrain, StartingTrainTrigger defaultTrigger, bool fillInitialCommoditiesOnVanilla)
        {
            if (nativeTrain == null || _session == null) return;
            IReadOnlyList<StartingTrainModifierEntry> modifiers = _session.Registries.Modifiers.StartingTrainModifiers;
            if (modifiers == null || modifiers.Count == 0) return;

            // 1. Host authority only (clients receive replicated train composition from host).
            if (!ModdedEntityRuntimeBridge.IsHostAuthority(nativeTrain)) return;

            // 2. Prevent duplicate execution on the same train instance.
            if (AppliedTrains.TryGetValue(nativeTrain, out _)) return;

            // 3. Identify the calling GameMode structurally via GameEngine.GameMode (m.mI::U())
            //    and exclude non-gameplay modes (Tutorial, MenuBackground, DebugPlayground, None).
            string gameModeName = DetectCallingGameModeName();
            if (IsExcludedGameMode(gameModeName))
            {
                return;
            }

            StartingTrainTrigger trigger = RefineTriggerForGameMode(gameModeName, defaultTrigger);

            if (!(_getCarriages.Invoke(nativeTrain, null) is IList nativeCarriages) || nativeCarriages.Count == 0)
            {
                return;
            }

            try
            {
                AppliedTrains.Add(nativeTrain, new object());
            }
            catch (ArgumentException)
            {
                return;
            }

            // Snapshot initial non-locomotive wagons (index 0 is the locomotive).
            var initialNativeWagons = new List<object>();
            var initialEntries = new List<StartingWagonEntry>();
            for (int i = 1; i < nativeCarriages.Count; i++)
            {
                object w = nativeCarriages[i];
                if (w == null)
                {
                    _logger?.Warn("StartingTrainHooks: Encountered null initial carriage at index " + i + "; aborting modification.");
                    return;
                }
                GameWagonWrapper gw = GameWagonWrapper.Wrap(w);
                ResourceId id = gw != null ? gw.DefinitionId : default(ResourceId);
                if (!id.IsValid)
                {
                    _logger?.Warn("StartingTrainHooks: Unidentified initial carriage at index " + i + " (" + w.GetType().FullName + "); aborting modification to avoid desync.");
                    return;
                }
                initialNativeWagons.Add(w);
                initialEntries.Add(new StartingWagonEntry(id, Math.Max(1, gw.Level)));
            }

            GameTrainWrapper trainWrapper = GameTrainWrapper.Wrap(nativeTrain);
            int maxCapacity = trainWrapper != null ? trainWrapper.MaxCarriageCapacity : 0;
            var ctx = new StartingTrainContextImpl(trigger, trainWrapper, initialEntries, maxCapacity);

            for (int i = 0; i < modifiers.Count; i++)
            {
                StartingTrainModifierEntry entry = modifiers[i];
                try
                {
                    entry.Modifier.OnBuildStartingTrain(ctx);
                }
                catch (Exception ex)
                {
                    _logger?.Error("StartingTrainHooks: Modifier from mod '" + entry.OwnerModId + "' failed.", ex);
                }
            }

            if (!ctx.HasChanged(initialEntries)) return;

            IReadOnlyList<StartingWagonEntry> desired = ctx.Wagons;
            if (maxCapacity > 0 && desired.Count + 1 > maxCapacity)
            {
                _logger?.Warn(
                    "StartingTrainHooks[" + trigger + "]: Resulting starting train has " +
                    (desired.Count + 1) + " carriages (exceeds locomotive MaxCarriageCapacity=" + maxCapacity + ").");
            }

            // Keep matching prefix of existing wagons untouched to avoid unnecessary destroy/recreate churn.
            int prefix = 0;
            int minLen = Math.Min(initialEntries.Count, desired.Count);
            while (prefix < minLen && initialEntries[prefix].Equals(desired[prefix]))
            {
                prefix++;
            }

            // Remove diverged trailing wagons from tail to head.
            for (int i = initialNativeWagons.Count - 1; i >= prefix; i--)
            {
                try
                {
                    _removeCarriage.Invoke(nativeTrain, new[] { initialNativeWagons[i] });
                }
                catch (Exception ex)
                {
                    _logger?.Error("StartingTrainHooks: Failed removing initial wagon at index " + i + ".", ex);
                }
            }

            // Append new or replacement wagons from prefix onward.
            for (int i = prefix; i < desired.Count; i++)
            {
                StartingWagonEntry spec = desired[i];
                if (!GameWagonWrapper.TryResourceIdToWagonByte(spec.WagonId, out byte hh))
                {
                    _logger?.Warn("StartingTrainHooks: Unknown or unallocated wagon ID '" + spec.WagonId + "'; skipping.");
                    continue;
                }

                try
                {
                    object enumVal = Enum.ToObject(_wagonTypeEnum, hh);
                    object wagon = _createWagonByType.Invoke(null, new[] { enumVal });
                    if (wagon == null)
                    {
                        _logger?.Warn("StartingTrainHooks: CreateByType returned null for '" + spec.WagonId + "' (byte=" + hh + ").");
                        continue;
                    }

                    // Attach first so train context, MaxLevel overrides, and sync slots are initialized.
                    _appendCarriage.Invoke(nativeTrain, new[] { wagon });

                    // Set level via GameWagonWrapper.Level so clamping to MaxLevel, Lv.4+ extended tier sync,
                    // and model refresh (P.PL::c -> BD) all work uniformly for vanilla and custom wagons.
                    if (spec.Level > 1)
                    {
                        GameWagonWrapper gw = GameWagonWrapper.Wrap(wagon);
                        if (gw != null)
                        {
                            gw.Level = spec.Level;
                        }
                    }

                    // Match vanilla m.mF::aO() (fresh Sandbox setup) which fills vanilla starting wagons
                    // with initial commodities via P.PL::aY(). Never invoke aY() on ao()/preset runs or custom proxies.
                    if (fillInitialCommoditiesOnVanilla && !(wagon is IModdedEntityProxy) && _fillInitialCommodities != null)
                    {
                        _fillInitialCommodities.Invoke(wagon, null);
                    }
                }
                catch (Exception ex)
                {
                    _logger?.Error("StartingTrainHooks: Failed creating/appending wagon '" + spec.WagonId + "'.", ex);
                }
            }
        }

        private static Dictionary<Type, string> BuildGameModeTypeLookup(Assembly gameAsm, Type gameModeEnumType)
        {
            var map = new Dictionary<Type, string>();
            if (gameAsm == null || gameModeEnumType == null || !gameModeEnumType.IsEnum) return map;

            Type[] types;
            try { types = gameAsm.GetTypes(); }
            catch (ReflectionTypeLoadException ex) { types = ex.Types; }
            if (types == null) return map;

            for (int i = 0; i < types.Length; i++)
            {
                Type t = types[i];
                if (t == null || t.IsAbstract || !t.IsClass) continue;
                MethodInfo[] methods = t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                for (int m = 0; m < methods.Length; m++)
                {
                    MethodInfo mi = methods[m];
                    if (mi.ReturnType != gameModeEnumType || mi.GetParameters().Length != 0) continue;
                    if (TryReadConstantIntReturn(mi, out int enumVal))
                    {
                        string name = Enum.GetName(gameModeEnumType, enumVal);
                        if (!string.IsNullOrEmpty(name))
                        {
                            map[t] = name;
                            break;
                        }
                    }
                }
            }
            return map;
        }

        private static bool TryReadConstantIntReturn(MethodInfo method, out int value)
        {
            value = 0;
            try
            {
                byte[] il = method.GetMethodBody()?.GetILAsByteArray();
                if (il == null || il.Length < 2) return false;
                byte op = il[0];
                if (il.Length == 2 && il[1] == 0x2A && op >= 0x16 && op <= 0x1E)
                {
                    value = op - 0x16; // ldc.i4.0 .. ldc.i4.8
                    return true;
                }
                if (il.Length == 3 && op == 0x1F && il[2] == 0x2A)
                {
                    value = unchecked((sbyte)il[1]); // ldc.i4.s
                    return true;
                }
                if (il.Length == 6 && op == 0x20 && il[5] == 0x2A)
                {
                    value = BitConverter.ToInt32(il, 1); // ldc.i4
                    return true;
                }
            }
            catch
            {
            }
            return false;
        }

        private static string DetectCallingGameModeName()
        {
            if (_modeTypeToName == null || _modeTypeToName.Count == 0) return null;
            try
            {
                StackTrace st = new StackTrace(false);
                int count = st.FrameCount;
                for (int i = 0; i < count; i++)
                {
                    Type dt = st.GetFrame(i)?.GetMethod()?.DeclaringType;
                    while (dt != null)
                    {
                        if (_modeTypeToName.TryGetValue(dt, out string modeName))
                        {
                            return modeName;
                        }
                        dt = dt.DeclaringType;
                    }
                }
            }
            catch
            {
            }
            return null;
        }

        private static bool IsExcludedGameMode(string gameModeName)
        {
            if (string.IsNullOrEmpty(gameModeName)) return false;
            return string.Equals(gameModeName, "Tutorial", StringComparison.Ordinal) ||
                   string.Equals(gameModeName, "MenuBackground", StringComparison.Ordinal) ||
                   string.Equals(gameModeName, "DebugPlayground", StringComparison.Ordinal) ||
                   string.Equals(gameModeName, "None", StringComparison.Ordinal);
        }

        private static StartingTrainTrigger RefineTriggerForGameMode(string gameModeName, StartingTrainTrigger fallback)
        {
            if (string.Equals(gameModeName, "Endless", StringComparison.Ordinal) ||
                string.Equals(gameModeName, "EndlessRouge", StringComparison.Ordinal))
            {
                return StartingTrainTrigger.Endless;
            }
            if (string.Equals(gameModeName, "Quick", StringComparison.Ordinal))
            {
                return StartingTrainTrigger.Preset;
            }
            return fallback;
        }

        private sealed class StartingTrainContextImpl : IStartingTrainContext
        {
            private readonly List<StartingWagonEntry> _wagons;
            private readonly ReadOnlyCollection<StartingWagonEntry> _readOnlyWagons;

            public StartingTrainTrigger Trigger { get; }
            public ITrain Train { get; }
            public IReadOnlyList<StartingWagonEntry> Wagons => _readOnlyWagons;
            public int MaxCarriageCapacity { get; }

            public StartingTrainContextImpl(StartingTrainTrigger trigger, ITrain train, List<StartingWagonEntry> initial, int maxCapacity)
            {
                Trigger = trigger;
                Train = train;
                _wagons = new List<StartingWagonEntry>(initial);
                _readOnlyWagons = new ReadOnlyCollection<StartingWagonEntry>(_wagons);
                MaxCarriageCapacity = maxCapacity;
            }

            public void AppendWagon(ResourceId wagonId)
            {
                _wagons.Add(new StartingWagonEntry(wagonId));
            }

            public void AppendWagon(ResourceId wagonId, int level)
            {
                _wagons.Add(new StartingWagonEntry(wagonId, level));
            }

            public void InsertWagon(int index, ResourceId wagonId)
            {
                InsertWagon(index, wagonId, 1);
            }

            public void InsertWagon(int index, ResourceId wagonId, int level)
            {
                if (index < 0 || index > _wagons.Count)
                    throw new ArgumentOutOfRangeException(nameof(index));
                _wagons.Insert(index, new StartingWagonEntry(wagonId, level));
            }

            public void ReplaceWagon(int index, ResourceId wagonId)
            {
                ReplaceWagon(index, wagonId, 1);
            }

            public void ReplaceWagon(int index, ResourceId wagonId, int level)
            {
                if (index < 0 || index >= _wagons.Count)
                    throw new ArgumentOutOfRangeException(nameof(index));
                _wagons[index] = new StartingWagonEntry(wagonId, level);
            }

            public bool RemoveWagonAt(int index)
            {
                if (index < 0 || index >= _wagons.Count) return false;
                _wagons.RemoveAt(index);
                return true;
            }

            public int RemoveWagons(ResourceId wagonId)
            {
                if (!wagonId.IsValid) throw new ArgumentException("wagonId must be valid.", nameof(wagonId));
                ResourceId norm = VanillaContentIds.NormalizeWagonId(wagonId);
                return _wagons.RemoveAll(e => e.WagonId == norm);
            }

            public void ClearWagons()
            {
                _wagons.Clear();
            }

            public bool HasChanged(List<StartingWagonEntry> initial)
            {
                if (_wagons.Count != initial.Count) return true;
                for (int i = 0; i < _wagons.Count; i++)
                {
                    if (!_wagons[i].Equals(initial[i])) return true;
                }
                return false;
            }
        }
    }
}
