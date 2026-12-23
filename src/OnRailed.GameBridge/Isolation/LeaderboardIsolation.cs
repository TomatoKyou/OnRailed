using System;
using System.Reflection;
using System.Threading.Tasks;
using HarmonyLib;
using OnRailed.Api;

namespace OnRailed.GameBridge.Isolation
{
    internal static class LeaderboardIsolation
    {
        private static IModLogger _logger;

        internal static int Install(Harmony harmony, Assembly unrailedPc, IModLogger logger)
        {
            _logger = logger;
            int patched = 0;

            // 1. M.Mr::A(string, L.LO, bool) -> Task<bool> (high-level replay/leaderboard upload)
            Type loType = unrailedPc.GetType("L.LO", throwOnError: false);
            MethodInfo uploadReplayHigh = MethodLookup.FindMethod(
                unrailedPc,
                "M.Mr",
                "A",
                isStatic: false,
                returnType: typeof(Task<bool>),
                typeof(string), loType, typeof(bool));
            if (uploadReplayHigh != null)
            {
                harmony.Patch(
                    uploadReplayHigh,
                    prefix: new HarmonyMethod(typeof(LeaderboardIsolation), nameof(BlockTaskBoolPrefix)));
                logger.Info("LeaderboardGuard: Patched M.Mr::A(string, L.LO, bool) to block replay/leaderboard uploads.");
                patched++;
            }
            else
            {
                logger.Warn("LeaderboardGuard: Could not find M.Mr::A(string, L.LO, bool).");
            }

            // 2. M.Mr::A(string, string, string, byte[]) -> string (HTTP POST /uploadReplay)
            MethodInfo uploadReplayRaw = MethodLookup.FindMethod(
                unrailedPc,
                "M.Mr",
                "A",
                isStatic: false,
                returnType: typeof(string),
                typeof(string), typeof(string), typeof(string), typeof(byte[]));
            if (uploadReplayRaw != null)
            {
                harmony.Patch(
                    uploadReplayRaw,
                    prefix: new HarmonyMethod(typeof(LeaderboardIsolation), nameof(BlockStringReturnPrefix)));
                logger.Info("LeaderboardGuard: Patched M.Mr::A(string, string, string, byte[]) to block /uploadReplay POST.");
                patched++;
            }
            else
            {
                logger.Warn("LeaderboardGuard: Could not find M.Mr::A(string, string, string, byte[]).");
            }

            // 3. M.Mr::a() -> void (startup .notsubmitted uploader)
            MethodInfo startupUpload = MethodLookup.FindMethod(
                unrailedPc,
                "M.Mr",
                "a",
                isStatic: false,
                returnType: typeof(void));
            if (startupUpload != null)
            {
                harmony.Patch(
                    startupUpload,
                    prefix: new HarmonyMethod(typeof(LeaderboardIsolation), nameof(BlockVoidPrefix)));
                logger.Info("LeaderboardGuard: Patched M.Mr::a() to block background replay queue upload.");
                patched++;
            }

            // 4. g.gy::C() -> static void (.notsubmitted retry uploader)
            MethodInfo retryUpload = MethodLookup.FindMethod(
                unrailedPc,
                "g.gy",
                "C",
                isStatic: true,
                returnType: typeof(void));
            if (retryUpload != null)
            {
                harmony.Patch(
                    retryUpload,
                    prefix: new HarmonyMethod(typeof(LeaderboardIsolation), nameof(BlockVoidPrefix)));
                logger.Info("LeaderboardGuard: Patched g.gy::C() to block .notsubmitted replay retry upload.");
                patched++;
            }

            return patched;
        }

        private static bool BlockTaskBoolPrefix(ref Task<bool> __result)
        {
            _logger?.Info("LeaderboardGuard: Blocked official leaderboard/replay upload while modded.");
            __result = Task.FromResult(false);
            return false;
        }

        private static bool BlockStringReturnPrefix(ref string __result)
        {
            _logger?.Info("LeaderboardGuard: Blocked raw /uploadReplay HTTP POST while modded.");
            __result = string.Empty;
            return false;
        }

        private static bool BlockVoidPrefix()
        {
            _logger?.Debug("LeaderboardGuard: Blocked background .notsubmitted replay upload while modded.");
            return false;
        }
    }
}
