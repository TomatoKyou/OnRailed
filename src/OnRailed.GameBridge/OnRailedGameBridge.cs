using System;
using System.Reflection;
using HarmonyLib;
using OnRailed.Api;
using OnRailed.GameBridge.Events;
using OnRailed.GameBridge.Isolation;
using OnRailed.GameBridge.Symbols;
using OnRailed.Runtime;

namespace OnRailed.GameBridge
{
    public static class OnRailedGameBridge
    {
        public const string GameBridgeHarmonyId = "onrailed.gamebridge";

        private static Harmony _harmony;
        private static RuntimeSession _session;
        private static SymbolBindingManager _symbols;
        private static IModLogger _logger;
        private static Action _onDeferredBootReady;
        private static bool _deferredInstalled;

        public static SymbolBindingManager Symbols => _symbols;

        public static void Initialize(
            RuntimeSession session,
            Assembly unrailedPcAssembly,
            byte[] rawUnrailedPcBytes = null,
            Action onDeferredBootReady = null)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));
            if (unrailedPcAssembly == null) throw new ArgumentNullException(nameof(unrailedPcAssembly));

            _session = session;
            _onDeferredBootReady = onDeferredBootReady;
            _logger = session.CreateLogger("GameBridge");
            _harmony = new Harmony(GameBridgeHarmonyId);
            _deferredInstalled = false;

            // Resolve or load BuildID-keyed symbol bindings without triggering any UnrailedPC .cctor
            _symbols = SymbolBindingManager.LoadOrGenerate(session, unrailedPcAssembly, rawUnrailedPcBytes, _logger);

            // Phase 1 (immediate): CrashGuard, TelemetryGuard, and SaveIsolation
            // (none of these trigger StorageService..cctor() / FNAPlatform..cctor()).
            int earlyCount = CrashAndTelemetryIsolation.Install(_harmony, session, _symbols, _logger, out bool crashGuardOk);
            if (!crashGuardOk)
            {
                throw new InvalidOperationException("Essential CrashAndTelemetryIsolation (UnrailedCrashDumper block) failed to install.");
            }

            if (session.ShouldIsolateSaves)
            {
                int saveCount = SaveStorageIsolation.Install(_harmony, _logger);
                if (saveCount == 0)
                {
                    throw new InvalidOperationException("Essential SaveStorageIsolation failed to install.");
                }
                earlyCount += saveCount;
            }
            else
            {
                _logger.Info("SaveIsolation: Inactive (no active mods and forceSaveIsolation=false).");
            }

            // Phase 2 (deferred): Run at GameBoot.Main Prefix, AFTER EntryPoint configures
            // FNA env vars, SetDllDirectory("<GameRoot>\\windows"), Steam, and version init,
            // and BEFORE Photon transport / Game.Run().
            MethodInfo gameBootMethod = _symbols.ResolveMethod(SymbolKeys.Methods.GameBootMain);

            if (gameBootMethod == null ||
                !MethodLookup.TryPatch(
                    _harmony,
                    gameBootMethod,
                    prefix: new HarmonyMethod(typeof(OnRailedGameBridge), nameof(InstallDeferredIsolationPrefix)),
                    postfix: null,
                    _logger,
                    _symbols.DescribeMethod(SymbolKeys.Methods.GameBootMain) + " [Phase 2 deferred trigger]"))
            {
                throw new InvalidOperationException(
                    "Essential Phase 2 deferred hook (GameBoot.Main) could not be installed; aborting startup (fail-closed) to avoid Phase 1 .cctor poisoning.");
            }

            _logger.Info(
                "OnRailed.GameBridge phase 1 ready (" + earlyCount +
                " patch(es)); deferred leaderboard/lobby isolation, EventBus hooks, and mod initialization to GameBoot.Main Prefix.");
        }

        private static void InstallDeferredIsolationPrefix()
        {
            if (_deferredInstalled)
            {
                return;
            }
            _deferredInstalled = true;

            InstallDeferredIsolationAndMods();
        }

        private static void InstallDeferredIsolationAndMods()
        {
            int total = 0;

            try
            {
                if (_session.HasAnyActiveMods)
                {
                    total += LeaderboardIsolation.Install(_harmony, _symbols, _logger, out bool leaderboardOk);
                    if (!leaderboardOk)
                    {
                        throw new InvalidOperationException("Essential LeaderboardIsolation failed to install.");
                    }
                }
                else
                {
                    _logger.Info("LeaderboardGuard: Inactive (no active mods).");
                }

                if (_session.RequiresMultiplayerIsolation)
                {
                    total += MultiplayerLobbyIsolation.Install(_harmony, _symbols, _logger, out bool lobbyOk);
                    if (!lobbyOk)
                    {
                        throw new InvalidOperationException("Essential MultiplayerLobbyIsolation failed to install.");
                    }
                }
                else
                {
                    _logger.Info("LobbyGuard: Inactive (all active mods are client-only or none loaded).");
                }

                int eventHookCount = GameEventHooks.Install(_harmony, _session, _symbols, _logger);
                _logger.Info(
                    "OnRailed.GameBridge phase 2 complete (" + total +
                    " deferred safety isolation patch(es), " + eventHookCount + " EventBus hook(s) applied).");
            }
            catch (Exception ex)
            {
                _logger?.Fatal("Essential deferred GameBridge safety isolation failed; aborting startup (fail-closed).", ex);
                _session?.WriteCrashReport("GameBridge.InstallDeferredIsolation", ex);
                _session?.LogManager.FlushAndClose();
                Environment.Exit(1);
            }

            if (_onDeferredBootReady != null)
            {
                try
                {
                    _onDeferredBootReady();
                }
                catch (StrictModLoadException)
                {
                    _session?.LogManager.FlushAndClose();
                    Environment.Exit(1);
                }
                catch (Exception ex)
                {
                    _logger?.Fatal("Unexpected error during deferred mod initialization.", ex);
                    _session?.WriteCrashReport("GameBridge.DeferredModInit", ex);
                }
            }
        }
    }
}
