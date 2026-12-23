using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using HarmonyLib;
using OnRailed.Api;
using OnRailed.GameBridge.Isolation;
using OnRailed.Runtime;

namespace OnRailed.GameBridge
{
    public static class OnRailedGameBridge
    {
        public const string GameBridgeHarmonyId = "onrailed.gamebridge";

        private static Harmony _harmony;
        private static RuntimeSession _session;
        private static Assembly _unrailedPc;
        private static IModLogger _logger;
        private static Action _onDeferredBootReady;
        private static bool _deferredInstalled;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetDllDirectory(string lpPathName);

        public static void Initialize(
            RuntimeSession session,
            Assembly unrailedPcAssembly,
            Action onDeferredBootReady = null)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));
            if (unrailedPcAssembly == null) throw new ArgumentNullException(nameof(unrailedPcAssembly));

            _session = session;
            _unrailedPc = unrailedPcAssembly;
            _onDeferredBootReady = onDeferredBootReady;
            _logger = session.CreateLogger("GameBridge");
            _harmony = new Harmony(GameBridgeHarmonyId);
            _deferredInstalled = false;

            // Phase 1 (immediate): CrashGuard, TelemetryGuard, and SaveIsolation
            // (none of these trigger M.Mr..cctor() / FNAPlatform..cctor()).
            int earlyCount = CrashAndTelemetryIsolation.Install(_harmony, session, unrailedPcAssembly, _logger, out bool crashGuardOk);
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

            // Phase 2 (deferred): Run at k.kM::A(string[], bool) Prefix, AFTER k.kL::A(string[]) configures
            // FNA env vars, SetDllDirectory("<GameRoot>\\windows"), Steam, and g.gR::a(),
            // and BEFORE k.kq (Photon) / new I.In() / Game.Run().
            MethodInfo gameBootMethod = MethodLookup.FindMethod(
                unrailedPcAssembly,
                "k.kM",
                "A",
                isStatic: true,
                returnType: typeof(void),
                typeof(string[]), typeof(bool));

            if (gameBootMethod != null &&
                MethodLookup.TryPatch(
                    _harmony,
                    gameBootMethod,
                    prefix: new HarmonyMethod(typeof(OnRailedGameBridge), nameof(InstallDeferredIsolationPrefix)),
                    postfix: null,
                    _logger,
                    "k.kM::A(string[], bool) [Phase 2 deferred trigger]"))
            {
                _logger.Info(
                    "OnRailed.GameBridge phase 1 ready (" + earlyCount +
                    " patch(es)); deferred leaderboard/lobby isolation and mod initialization to k.kM::A Prefix.");
            }
            else
            {
                _logger.Warn("Could not hook k.kM::A(string[], bool); configuring native DLL path before Phase 2 fallback.");
                try
                {
                    SetDllDirectory(Path.Combine(session.GameRoot, "windows"));
                }
                catch (Exception ex)
                {
                    _logger.Warn("SetDllDirectory fallback failed: " + ex.Message);
                }

                InstallDeferredIsolationAndMods();
            }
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
                    total += LeaderboardIsolation.Install(_harmony, _unrailedPc, _logger, out bool leaderboardOk);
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
                    total += MultiplayerLobbyIsolation.Install(_harmony, _unrailedPc, _logger, out bool lobbyOk);
                    if (!lobbyOk)
                    {
                        throw new InvalidOperationException("Essential MultiplayerLobbyIsolation failed to install.");
                    }
                }
                else
                {
                    _logger.Info("LobbyGuard: Inactive (all active mods are client-only or none loaded).");
                }

                _logger.Info("OnRailed.GameBridge phase 2 complete (" + total + " deferred safety isolation patch(es) applied).");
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
