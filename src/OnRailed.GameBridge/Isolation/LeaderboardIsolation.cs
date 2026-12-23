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

        internal static int Install(Harmony harmony, Assembly unrailedPc, IModLogger logger, out bool essentialOk)
        {
            _logger = logger;
            int patched = 0;
            bool highOk = false;
            bool rawOk = false;

            // 1. M.Mr::A(string, L.LO, bool) -> Task<bool> (high-level replay/leaderboard upload)
            Type loType = unrailedPc.GetType("L.LO", throwOnError: false);
            if (loType != null)
            {
                MethodInfo uploadReplayHigh = MethodLookup.FindMethod(
                    unrailedPc,
                    "M.Mr",
                    "A",
                    isStatic: false,
                    returnType: typeof(Task<bool>),
                    typeof(string), loType, typeof(bool));
                highOk = MethodLookup.TryPatch(
                    harmony,
                    uploadReplayHigh,
                    prefix: new HarmonyMethod(typeof(LeaderboardIsolation), nameof(BlockTaskBoolPrefix)),
                    postfix: null,
                    logger,
                    "LeaderboardGuard: M.Mr::A(string, L.LO, bool) [block replay/leaderboard upload]");
                if (highOk)
                {
                    patched++;
                }
            }
            else
            {
                logger.Warn("LeaderboardGuard: Could not find type L.LO; skipping M.Mr::A(string, L.LO, bool).");
            }

            // 2. M.Mr::A(string, string, string, byte[]) -> string (HTTP POST /uploadReplay)
            MethodInfo uploadReplayRaw = MethodLookup.FindMethod(
                unrailedPc,
                "M.Mr",
                "A",
                isStatic: false,
                returnType: typeof(string),
                typeof(string), typeof(string), typeof(string), typeof(byte[]));
            rawOk = MethodLookup.TryPatch(
                harmony,
                uploadReplayRaw,
                prefix: new HarmonyMethod(typeof(LeaderboardIsolation), nameof(BlockStringReturnPrefix)),
                postfix: null,
                logger,
                "LeaderboardGuard: M.Mr::A(string, string, string, byte[]) [block /uploadReplay POST]");
            if (rawOk)
            {
                patched++;
            }

            // 3. M.Mr::a() -> void (startup .notsubmitted uploader)
            MethodInfo startupUpload = MethodLookup.FindMethod(
                unrailedPc,
                "M.Mr",
                "a",
                isStatic: false,
                returnType: typeof(void));
            if (MethodLookup.TryPatch(
                harmony,
                startupUpload,
                prefix: new HarmonyMethod(typeof(LeaderboardIsolation), nameof(BlockVoidPrefix)),
                postfix: null,
                logger,
                "LeaderboardGuard: M.Mr::a() [block background replay queue upload]"))
            {
                patched++;
            }

            // 4. g.gy::C() -> static void (.notsubmitted retry uploader)
            MethodInfo retryUpload = MethodLookup.FindMethod(
                unrailedPc,
                "g.gy",
                "C",
                isStatic: true,
                returnType: typeof(void));
            if (MethodLookup.TryPatch(
                harmony,
                retryUpload,
                prefix: new HarmonyMethod(typeof(LeaderboardIsolation), nameof(BlockVoidPrefix)),
                postfix: null,
                logger,
                "LeaderboardGuard: g.gy::C() [block .notsubmitted replay retry upload]"))
            {
                patched++;
            }

            essentialOk = highOk && rawOk;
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
