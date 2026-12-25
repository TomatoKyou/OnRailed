using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Reflection;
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
        private static Type _trainSystemType;
        private static FieldInfo _trainSystemTrainsField;
        private static Type _tutorialModeType;
        private static Type _wagonTypeEnum;
        private static FieldInfo _savedCarriagesField;
        private static MethodInfo _getCarriages;
        private static MethodInfo _appendCarriage;
        private static MethodInfo _removeCarriage;
        private static MethodInfo _createWagonByType;
        private static MethodInfo _setWagonLevel;
        private static MethodInfo _refreshWagonLevel;

        internal static int Install(Harmony harmony, RuntimeSession session, SymbolBindingManager symbols, IModLogger logger)
        {
            _session = session;
            _logger = logger;
            if (harmony == null || session == null || symbols == null) return 0;

            Type trainType = symbols.ResolveType(SymbolKeys.Types.TrainEntity);
            Type wagonBaseType = symbols.ResolveType(SymbolKeys.Types.WagonBase);
            _wagonTypeEnum = symbols.ResolveType(SymbolKeys.Types.WagonTypeEnum);
            _trainSystemType = symbols.ResolveType(SymbolKeys.Types.TrainSystem);
            _trainSystemTrainsField = symbols.ResolveField(SymbolKeys.Fields.TrainSystemTrains);
            _getCarriages = symbols.ResolveMethod(SymbolKeys.Methods.TrainEntityGetCarriages);
            _createWagonByType = symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseCreateByType);

            if (trainType == null || wagonBaseType == null || _wagonTypeEnum == null || _getCarriages == null || _createWagonByType == null)
            {
                logger?.Warn("StartingTrainHooks: Core train/wagon symbols unavailable; skipping install.");
                return 0;
            }

            _tutorialModeType = trainType.Assembly.GetType("n.nO", throwOnError: false);
            _savedCarriagesField = trainType.GetField("CHu", BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _appendCarriage = trainType.GetMethod("a", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { wagonBaseType }, null);
            _removeCarriage = trainType.GetMethod("A", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { wagonBaseType }, null);
            _setWagonLevel = wagonBaseType.GetMethod("c", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(int) }, null);
            _refreshWagonLevel = wagonBaseType.GetMethod("aY", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);

            if (_appendCarriage == null || _removeCarriage == null)
            {
                logger?.Warn("StartingTrainHooks: AppendCarriage/RemoveCarriage not resolved; skipping install.");
                return 0;
            }
            if (_savedCarriagesField == null)
            {
                logger?.Warn("StartingTrainHooks: SavedCarriages field (CHu) not resolved; Endless starting-train hook will not trigger.");
            }
            if (_setWagonLevel == null || _refreshWagonLevel == null)
            {
                logger?.Warn("StartingTrainHooks: Wagon level setter/refresh not fully resolved; Level > 1 entries may stay at Lv.1.");
            }

            int patched = 0;
            MethodInfo endlessPrefix = typeof(StartingTrainHooks).GetMethod(nameof(SetupEndlessPrefix), BindingFlags.Static | BindingFlags.NonPublic);
            MethodInfo endlessPostfix = typeof(StartingTrainHooks).GetMethod(nameof(SetupEndlessPostfix), BindingFlags.Static | BindingFlags.NonPublic);
            MethodInfo standardPostfix = typeof(StartingTrainHooks).GetMethod(nameof(SetupStandardPostfix), BindingFlags.Static | BindingFlags.NonPublic);
            MethodInfo presetPostfix = typeof(StartingTrainHooks).GetMethod(nameof(SetupPresetPostfix), BindingFlags.Static | BindingFlags.NonPublic);

            MethodInfo setupEndless = trainType.GetMethod("aO", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
            if (setupEndless != null)
            {
                harmony.Patch(setupEndless, prefix: new HarmonyMethod(endlessPrefix), postfix: new HarmonyMethod(endlessPostfix));
                patched++;
            }

            MethodInfo setupStandardA = trainType.GetMethod("ao", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
            if (setupStandardA != null)
            {
                harmony.Patch(setupStandardA, postfix: new HarmonyMethod(standardPostfix));
                patched++;
            }

            MethodInfo setupStandardB = trainType.GetMethod("aP", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
            if (setupStandardB != null)
            {
                harmony.Patch(setupStandardB, postfix: new HarmonyMethod(standardPostfix));
                patched++;
            }

            Type enumEnumerable = typeof(IEnumerable<>).MakeGenericType(_wagonTypeEnum);
            MethodInfo setupPreset = trainType.GetMethod("A", BindingFlags.Instance | BindingFlags.Public, null, new[] { enumEnumerable }, null);
            if (setupPreset != null)
            {
                harmony.Patch(setupPreset, postfix: new HarmonyMethod(presetPostfix));
                patched++;
            }

            if (patched > 0)
            {
                logger?.Info("StartingTrainHooks: Installed " + patched + " starting-train hook(s).");
            }
            return patched;
        }

        private static void SetupEndlessPrefix(object __instance, out bool __state)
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
                _logger?.Warn("StartingTrainHooks: Failed reading saved carriages (CHu); skipping Endless hook. " + ex.Message);
                __state = false;
            }
        }

        private static void SetupEndlessPostfix(object __instance, bool __state)
        {
            if (__state)
            {
                ApplyModifiers(__instance, StartingTrainTrigger.Endless);
            }
        }

        private static void SetupStandardPostfix(object __instance)
        {
            ApplyModifiers(__instance, StartingTrainTrigger.Standard);
        }

        private static void SetupPresetPostfix(object __instance)
        {
            ApplyModifiers(__instance, StartingTrainTrigger.Preset);
        }

        private static void ApplyModifiers(object nativeTrain, StartingTrainTrigger trigger)
        {
            if (nativeTrain == null || _session == null) return;
            IReadOnlyList<StartingTrainModifierEntry> modifiers = _session.Registries.Modifiers.StartingTrainModifiers;
            if (modifiers == null || modifiers.Count == 0) return;

            // 1. Host authority only (clients receive replicated train composition from host).
            if (!ModdedEntityRuntimeBridge.IsHostAuthority(nativeTrain)) return;

            // 2. Prevent duplicate execution on the same train instance.
            if (AppliedTrains.TryGetValue(nativeTrain, out _)) return;

            // 3. Exclude Tutorial and background menu/credits trains.
            object parentMode = ModdedEntityRuntimeBridge.GetParent(nativeTrain);
            if (parentMode != null)
            {
                if (_tutorialModeType != null && _tutorialModeType.IsInstanceOfType(parentMode)) return;
                if (!IsTrainRegisteredInActiveWorld(parentMode, nativeTrain)) return;
            }
            else if (IsCalledFromTutorial())
            {
                return;
            }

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

                    if (spec.Level > 1 && _setWagonLevel != null)
                    {
                        _setWagonLevel.Invoke(wagon, new object[] { spec.Level - 1 });
                        _refreshWagonLevel?.Invoke(wagon, null);
                    }

                    _appendCarriage.Invoke(nativeTrain, new[] { wagon });
                }
                catch (Exception ex)
                {
                    _logger?.Error("StartingTrainHooks: Failed creating/appending wagon '" + spec.WagonId + "'.", ex);
                }
            }
        }

        private static bool IsCalledFromTutorial()
        {
            if (_tutorialModeType == null) return false;
            try
            {
                StackTrace st = new StackTrace(false);
                int count = st.FrameCount;
                for (int i = 0; i < count; i++)
                {
                    Type dt = st.GetFrame(i)?.GetMethod()?.DeclaringType;
                    if (dt != null && _tutorialModeType.IsAssignableFrom(dt))
                    {
                        return true;
                    }
                }
            }
            catch
            {
            }
            return false;
        }

        private static bool IsTrainRegisteredInActiveWorld(object parentMode, object train)
        {
            if (_trainSystemType == null || _trainSystemTrainsField == null) return false;
            if (_trainSystemType.IsInstanceOfType(parentMode))
            {
                return ContainsTrainInSystem(parentMode, train);
            }

            Type cur = parentMode.GetType();
            while (cur != null && cur != typeof(object))
            {
                FieldInfo[] fields = cur.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                for (int i = 0; i < fields.Length; i++)
                {
                    if (_trainSystemType.IsAssignableFrom(fields[i].FieldType))
                    {
                        object world = fields[i].GetValue(parentMode);
                        if (world != null && ContainsTrainInSystem(world, train))
                        {
                            return true;
                        }
                    }
                }
                cur = cur.BaseType;
            }
            return false;
        }

        private static bool ContainsTrainInSystem(object trainSystem, object train)
        {
            if (trainSystem == null || _trainSystemTrainsField == null) return false;
            if (_trainSystemTrainsField.GetValue(trainSystem) is IList trains)
            {
                for (int i = 0; i < trains.Count; i++)
                {
                    if (ReferenceEquals(trains[i], train)) return true;
                }
            }
            return false;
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

            public void AppendWagon(ResourceId wagonId, int level = 1)
            {
                _wagons.Add(new StartingWagonEntry(wagonId, level));
            }

            public void InsertWagon(int index, ResourceId wagonId, int level = 1)
            {
                if (index < 0 || index > _wagons.Count)
                    throw new ArgumentOutOfRangeException(nameof(index));
                _wagons.Insert(index, new StartingWagonEntry(wagonId, level));
            }

            public void ReplaceWagon(int index, ResourceId wagonId, int level = 1)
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
