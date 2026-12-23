using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using OnRailed.Api;
using OnRailed.Api.Events;
using OnRailed.GameBridge.Symbols;
using OnRailed.Runtime;
using OnRailed.Runtime.Events;

namespace OnRailed.GameBridge.Events
{
    internal static class GameEventHooks
    {
        private const int StatStationReachedQuick = 107;
        private const int StatStationReachedVersus = 108;
        private const int StatStationReachedEndless = 109;
        private const int StatEndStationReached = 239;

        private static RuntimeSession _session;
        private static ModEventBus _eventBus;
        private static IModLogger _logger;
        private static MethodInfo _versionDisplayMethod;
        private static Type _biomeEnumType;
        private static long _tickCount;

        internal static int Install(Harmony harmony, RuntimeSession session, SymbolBindingManager symbols, IModLogger logger)
        {
            _session = session;
            _eventBus = session.EventBus;
            _logger = logger;
            _versionDisplayMethod = symbols.ResolveMethod(SymbolKeys.Methods.VersionGetDisplay);
            _biomeEnumType = symbols.ResolveType(SymbolKeys.Types.BiomeEnum);
            _tickCount = 0;

            int patched = 0;

            // 1. Lifecycle: Game.Initialize, Game.LoadContent, Game.Update
            if (MethodLookup.TryPatch(
                harmony,
                symbols.ResolveMethod(SymbolKeys.Methods.GameInitialize),
                prefix: null,
                postfix: new HarmonyMethod(typeof(GameEventHooks), nameof(OnGameInitializePostfix)),
                logger,
                "EventHook: " + symbols.DescribeMethod(SymbolKeys.Methods.GameInitialize) + " -> GameInitializedEvent"))
            {
                patched++;
            }

            if (MethodLookup.TryPatch(
                harmony,
                symbols.ResolveMethod(SymbolKeys.Methods.GameLoadContent),
                prefix: null,
                postfix: new HarmonyMethod(typeof(GameEventHooks), nameof(OnGameLoadContentPostfix)),
                logger,
                "EventHook: " + symbols.DescribeMethod(SymbolKeys.Methods.GameLoadContent) + " -> GameContentLoadedEvent"))
            {
                patched++;
            }

            if (MethodLookup.TryPatch(
                harmony,
                symbols.ResolveMethod(SymbolKeys.Methods.GameUpdate),
                prefix: null,
                postfix: new HarmonyMethod(typeof(GameEventHooks), nameof(OnGameUpdatePostfix)),
                logger,
                "EventHook: " + symbols.DescribeMethod(SymbolKeys.Methods.GameUpdate) + " -> GameTickEvent"))
            {
                patched++;
            }

            // 2. Train speed calculation
            if (MethodLookup.TryPatch(
                harmony,
                symbols.ResolveMethod(SymbolKeys.Methods.TrainCalculateSpeed),
                prefix: null,
                postfix: new HarmonyMethod(typeof(GameEventHooks), nameof(OnTrainSpeedPostfix)),
                logger,
                "EventHook: " + symbols.DescribeMethod(SymbolKeys.Methods.TrainCalculateSpeed) + " -> TrainSpeedCalculatingEvent"))
            {
                patched++;
            }

            // 3. Game-over check (cancellable)
            if (MethodLookup.TryPatch(
                harmony,
                symbols.ResolveMethod(SymbolKeys.Methods.TrainSetGameOver),
                prefix: new HarmonyMethod(typeof(GameEventHooks), nameof(OnSetGameOverPrefix)),
                postfix: null,
                logger,
                "EventHook: " + symbols.DescribeMethod(SymbolKeys.Methods.TrainSetGameOver) + " -> GameOverCheckingEvent"))
            {
                patched++;
            }

            // 4. Station reached
            if (MethodLookup.TryPatch(
                harmony,
                symbols.ResolveMethod(SymbolKeys.Methods.StatisticsRecord),
                prefix: new HarmonyMethod(typeof(GameEventHooks), nameof(OnStatisticsRecordPrefix)),
                postfix: null,
                logger,
                "EventHook: " + symbols.DescribeMethod(SymbolKeys.Methods.StatisticsRecord) + " -> StationReachedEvent"))
            {
                patched++;
            }

            // 5. Shop generation
            if (MethodLookup.TryPatch(
                harmony,
                symbols.ResolveMethod(SymbolKeys.Methods.ShopGenerate),
                prefix: null,
                postfix: new HarmonyMethod(typeof(GameEventHooks), nameof(OnShopGeneratePostfix)),
                logger,
                "EventHook: " + symbols.DescribeMethod(SymbolKeys.Methods.ShopGenerate) + " -> ShopGeneratingEvent"))
            {
                patched++;
            }

            // 6. Biome selection (Endless / Quick / Versus)
            if (MethodLookup.TryPatch(
                harmony,
                symbols.ResolveMethod(SymbolKeys.Methods.BiomeSelectEndless),
                prefix: null,
                postfix: new HarmonyMethod(typeof(GameEventHooks), nameof(OnBiomeSelectEndlessPostfix)),
                logger,
                "EventHook: " + symbols.DescribeMethod(SymbolKeys.Methods.BiomeSelectEndless) + " -> BiomeSelectingEvent(endless)"))
            {
                patched++;
            }

            MethodInfo quickBiome = symbols.ResolveMethod(SymbolKeys.Methods.BiomeSelectQuick);
            if (quickBiome != null &&
                MethodLookup.TryPatch(
                    harmony,
                    quickBiome,
                    prefix: null,
                    postfix: new HarmonyMethod(typeof(GameEventHooks), nameof(OnBiomeSelectQuickPostfix)),
                    logger,
                    "EventHook: " + symbols.DescribeMethod(SymbolKeys.Methods.BiomeSelectQuick) + " -> BiomeSelectingEvent(quick)"))
            {
                patched++;
            }

            MethodInfo versusBiome = symbols.ResolveMethod(SymbolKeys.Methods.BiomeSelectVersus);
            if (versusBiome != null &&
                MethodLookup.TryPatch(
                    harmony,
                    versusBiome,
                    prefix: null,
                    postfix: new HarmonyMethod(typeof(GameEventHooks), nameof(OnBiomeSelectVersusPostfix)),
                    logger,
                    "EventHook: " + symbols.DescribeMethod(SymbolKeys.Methods.BiomeSelectVersus) + " -> BiomeSelectingEvent(versus)"))
            {
                patched++;
            }

            // 7. Chunk generation
            if (MethodLookup.TryPatch(
                harmony,
                symbols.ResolveConstructor(SymbolKeys.Methods.MapChunkCtor),
                prefix: null,
                postfix: new HarmonyMethod(typeof(GameEventHooks), nameof(OnChunkCtorPostfix)),
                logger,
                "EventHook: " + symbols.DescribeMethod(SymbolKeys.Methods.MapChunkCtor) + " -> ChunkGeneratingEvent"))
            {
                patched++;
            }

            // 8. UI building (.ui.json)
            if (MethodLookup.TryPatch(
                harmony,
                symbols.ResolveMethod(SymbolKeys.Methods.AssetLoadUiJson),
                prefix: null,
                postfix: new HarmonyMethod(typeof(GameEventHooks), nameof(OnLoadUiJsonPostfix)),
                logger,
                "EventHook: " + symbols.DescribeMethod(SymbolKeys.Methods.AssetLoadUiJson) + " -> UiBuildingEvent"))
            {
                patched++;
            }

            logger?.Info("GameEventHooks: Installed " + patched + " lifecycle & gameplay event hook(s).");
            return patched;
        }

        private static void OnGameInitializePostfix(object __instance)
        {
            if (_eventBus == null || !_eventBus.HasSubscribers<GameInitializedEvent>())
            {
                return;
            }

            _eventBus.Publish(new GameInitializedEvent(
                _session != null ? _session.GameBuildId : string.Empty,
                _session != null ? _session.FrameworkVersion.ToString() : string.Empty,
                __instance));
        }

        private static void OnGameLoadContentPostfix(object __instance)
        {
            if (_eventBus == null || !_eventBus.HasSubscribers<GameContentLoadedEvent>())
            {
                return;
            }

            string gameVersion = QueryGameVersion();
            _eventBus.Publish(new GameContentLoadedEvent(
                gameVersion,
                _session != null ? _session.GameBuildId : string.Empty,
                __instance));
        }

        private static void OnGameUpdatePostfix(GameTime __0)
        {
            long tick = ++_tickCount;
            _session?.Multiplayer.PumpPendingEvents();

            if (_eventBus == null || !_eventBus.HasSubscribers<GameTickEvent>())
            {
                return;
            }

            TimeSpan total = __0 != null ? __0.TotalGameTime : TimeSpan.Zero;
            TimeSpan elapsed = __0 != null ? __0.ElapsedGameTime : TimeSpan.Zero;
            _eventBus.Publish(new GameTickEvent(total, elapsed, tick));
        }

        private static void OnTrainSpeedPostfix(ref float __result)
        {
            if (_eventBus == null || !_eventBus.HasSubscribers<TrainSpeedCalculatingEvent>())
            {
                return;
            }

            var evt = new TrainSpeedCalculatingEvent(__result);
            _eventBus.Publish(evt);

            if (evt.CalculatedSpeed == evt.BaseSpeed)
            {
                return;
            }

            if (!float.IsNaN(evt.CalculatedSpeed) && !float.IsInfinity(evt.CalculatedSpeed) && evt.CalculatedSpeed >= 0f)
            {
                __result = evt.CalculatedSpeed;
            }
            else
            {
                _logger?.Warn("GameEventHooks: Ignored invalid TrainSpeedCalculatingEvent.CalculatedSpeed=" + evt.CalculatedSpeed + ".");
            }
        }

        private static bool OnSetGameOverPrefix(object __instance, bool __0)
        {
            if (!__0 || _eventBus == null || !_eventBus.HasSubscribers<GameOverCheckingEvent>())
            {
                return true;
            }

            var evt = new GameOverCheckingEvent(__instance);
            _eventBus.Publish(evt);
            return !evt.IsCancelled;
        }

        private static void OnStatisticsRecordPrefix(object __1, float __3)
        {
            if (_eventBus == null || __1 == null || !_eventBus.HasSubscribers<StationReachedEvent>())
            {
                return;
            }

            int statId;
            try
            {
                statId = Convert.ToInt32(__1);
            }
            catch
            {
                return;
            }

            string modeHint;
            switch (statId)
            {
                case StatStationReachedQuick:
                    modeHint = "Quick";
                    break;
                case StatStationReachedVersus:
                    modeHint = "Versus";
                    break;
                case StatStationReachedEndless:
                    modeHint = "Endless";
                    break;
                case StatEndStationReached:
                    modeHint = "EndStation";
                    break;
                default:
                    return;
            }

            _eventBus.Publish(new StationReachedEvent(statId, modeHint, __3));
        }

        private static void OnShopGeneratePostfix(object __instance, object __1, object __result)
        {
            if (_eventBus == null || !_eventBus.HasSubscribers<ShopGeneratingEvent>())
            {
                return;
            }

            int biomeId = SafeToInt32(__1, -1);
            _eventBus.Publish(new ShopGeneratingEvent(biomeId, __instance, __result));
        }

        private static void OnBiomeSelectEndlessPostfix(object __result)
        {
            DispatchBiomeSelecting("endless", __result);
        }

        private static void OnBiomeSelectQuickPostfix(object __result)
        {
            DispatchBiomeSelecting("quick", __result);
        }

        private static void OnBiomeSelectVersusPostfix(object __result)
        {
            DispatchBiomeSelecting("versus", __result);
        }

        private static void DispatchBiomeSelecting(string selectorTag, object resultListObj)
        {
            if (_eventBus == null || _biomeEnumType == null || !(resultListObj is IList rawList) ||
                !_eventBus.HasSubscribers<BiomeSelectingEvent>())
            {
                return;
            }

            var original = new List<int>(rawList.Count);
            var mutable = new List<int>(rawList.Count);
            for (int i = 0; i < rawList.Count; i++)
            {
                int id = SafeToInt32(rawList[i], 0);
                original.Add(id);
                mutable.Add(id);
            }

            var evt = new BiomeSelectingEvent(selectorTag, mutable);
            _eventBus.Publish(evt);

            bool changed = original.Count != mutable.Count;
            if (!changed)
            {
                for (int i = 0; i < original.Count; i++)
                {
                    if (original[i] != mutable[i])
                    {
                        changed = true;
                        break;
                    }
                }
            }

            if (changed && mutable.Count > 0)
            {
                rawList.Clear();
                for (int i = 0; i < mutable.Count; i++)
                {
                    rawList.Add(Enum.ToObject(_biomeEnumType, mutable[i]));
                }
            }
        }

        private static void OnChunkCtorPostfix(object __instance, int __0, int __1, bool __2, object __3)
        {
            if (_eventBus == null || !_eventBus.HasSubscribers<ChunkGeneratingEvent>())
            {
                return;
            }

            int biomeId = SafeToInt32(__3, -1);
            _eventBus.Publish(new ChunkGeneratingEvent(__0, __1, __2, biomeId, __instance));
        }

        private static void OnLoadUiJsonPostfix(string __0, ref string __result)
        {
            if (_eventBus == null || !_eventBus.HasSubscribers<UiBuildingEvent>())
            {
                return;
            }

            string initialContent = __result ?? string.Empty;
            var evt = new UiBuildingEvent(__0, initialContent);
            _eventBus.Publish(evt);
            if (evt.JsonContent != null && !string.Equals(evt.JsonContent, initialContent, StringComparison.Ordinal))
            {
                __result = evt.JsonContent;
            }
        }

        private static string QueryGameVersion()
        {
            if (_versionDisplayMethod == null)
            {
                return string.Empty;
            }

            try
            {
                object val = _versionDisplayMethod.Invoke(null, null);
                return val != null ? val.ToString() : string.Empty;
            }
            catch (Exception ex)
            {
                _logger?.Warn("GameEventHooks: Failed querying display game version: " + ex.Message);
                return string.Empty;
            }
        }

        private static int SafeToInt32(object value, int fallback)
        {
            if (value == null) return fallback;
            try
            {
                return Convert.ToInt32(value);
            }
            catch
            {
                return fallback;
            }
        }
    }
}
