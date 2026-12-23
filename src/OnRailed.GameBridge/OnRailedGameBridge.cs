using System;
using System.Reflection;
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
        private static bool _deferredInstalled;

        public static void Initialize(RuntimeSession session, Assembly unrailedPcAssembly)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));
            if (unrailedPcAssembly == null) throw new ArgumentNullException(nameof(unrailedPcAssembly));

            _session = session;
            _unrailedPc = unrailedPcAssembly;
            _logger = session.CreateLogger("GameBridge");
            _harmony = new Harmony(GameBridgeHarmonyId);
            _deferredInstalled = false;

            // Phase 1 (immediate): CrashGuard, TelemetryGuard, and SaveIsolation
            // (none of these trigger M.Mr..cctor() / FNAPlatform..cctor()).
            int earlyCount = CrashAndTelemetryIsolation.Install(_harmony, session, unrailedPcAssembly, _logger);
            if (session.ShouldIsolateSaves)
            {
                earlyCount += SaveStorageIsolation.Install(_harmony, _logger);
            }
            else
            {
                _logger.Info("SaveIsolation: Inactive (no active mods and forceSaveIsolation=false).");
            }

            // Phase 2 (deferred): Run at k.kM::A(string[], bool) Prefix, AFTER k.kL::A(string[]) configures
            // FNA env vars and SetDllDirectory("<GameRoot>\\windows"), and BEFORE k.kq / I.In.Run() / uploads.
            MethodInfo gameBootMethod = MethodLookup.FindMethod(
                unrailedPcAssembly,
                "k.kM",
                "A",
                isStatic: true,
                returnType: typeof(void),
                typeof(string[]), typeof(bool));

            if (gameBootMethod != null)
            {
                _harmony.Patch(
                    gameBootMethod,
                    prefix: new HarmonyMethod(typeof(OnRailedGameBridge), nameof(InstallDeferredIsolationPrefix)));
                _logger.Info(
                    "OnRailed.GameBridge phase 1 ready (" + earlyCount +
                    " patch(es)); deferred FNA/storage/leaderboard/lobby isolation to k.kM::A Prefix.");
            }
            else
            {
                _logger.Warn("Could not find k.kM::A(string[], bool); installing deferred isolation patches immediately.");
                InstallDeferredIsolation();
            }
        }

        private static void InstallDeferredIsolationPrefix()
        {
            if (_deferredInstalled)
            {
                return;
            }
            _deferredInstalled = true;

            try
            {
                InstallDeferredIsolation();
            }
            catch (Exception ex)
            {
                _logger?.Fatal("Failed installing deferred GameBridge safety isolation hooks.", ex);
                _session?.WriteCrashReport("GameBridge.InstallDeferredIsolation", ex);
                throw;
            }
        }

        private static void InstallDeferredIsolation()
        {
            int total = 0;

            if (_session.HasAnyActiveMods)
            {
                total += LeaderboardIsolation.Install(_harmony, _unrailedPc, _logger);
            }
            else
            {
                _logger.Info("LeaderboardGuard: Inactive (no active mods).");
            }

            if (_session.RequiresMultiplayerIsolation)
            {
                total += MultiplayerLobbyIsolation.Install(_harmony, _unrailedPc, _logger);
            }
            else
            {
                _logger.Info("LobbyGuard: Inactive (all active mods are client-only or none loaded).");
            }

            _logger.Info("OnRailed.GameBridge phase 2 complete (" + total + " deferred safety isolation patch(es) applied).");
        }
    }
}
