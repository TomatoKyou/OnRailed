using System;
using System.Reflection;
using System.Threading.Tasks;
using HarmonyLib;
using OnRailed.Api;
using OnRailed.GameBridge.Symbols;

namespace OnRailed.GameBridge.Isolation
{
    internal static class LeaderboardIsolation
    {
        private static IModLogger _logger;

        internal static int Install(Harmony harmony, SymbolBindingManager symbols, IModLogger logger, out bool essentialOk)
        {
            _logger = logger;
            int patched = 0;

            // 1. High-level replay/leaderboard upload
            MethodInfo uploadReplayHigh = symbols.ResolveMethod(SymbolKeys.Methods.StorageUploadReplayHigh);
            bool highOk = MethodLookup.TryPatch(
                harmony,
                uploadReplayHigh,
                prefix: new HarmonyMethod(typeof(LeaderboardIsolation), nameof(BlockTaskBoolPrefix)),
                postfix: null,
                logger,
                "LeaderboardGuard: " + symbols.DescribeMethod(SymbolKeys.Methods.StorageUploadReplayHigh) + " [block replay/leaderboard upload]");
            if (highOk)
            {
                patched++;
            }

            // 2. Raw HTTP POST /uploadReplay
            MethodInfo uploadReplayRaw = symbols.ResolveMethod(SymbolKeys.Methods.StorageUploadReplayRaw);
            bool rawOk = MethodLookup.TryPatch(
                harmony,
                uploadReplayRaw,
                prefix: new HarmonyMethod(typeof(LeaderboardIsolation), nameof(BlockStringReturnPrefix)),
                postfix: null,
                logger,
                "LeaderboardGuard: " + symbols.DescribeMethod(SymbolKeys.Methods.StorageUploadReplayRaw) + " [block /uploadReplay POST]");
            if (rawOk)
            {
                patched++;
            }

            // 3. Startup .notsubmitted background queue uploader
            MethodInfo startupUpload = symbols.ResolveMethod(SymbolKeys.Methods.StorageUploadPendingQueue);
            if (MethodLookup.TryPatch(
                harmony,
                startupUpload,
                prefix: new HarmonyMethod(typeof(LeaderboardIsolation), nameof(BlockVoidPrefix)),
                postfix: null,
                logger,
                "LeaderboardGuard: " + symbols.DescribeMethod(SymbolKeys.Methods.StorageUploadPendingQueue) + " [block background replay queue upload]"))
            {
                patched++;
            }

            // 4. .notsubmitted retry uploader
            MethodInfo retryUpload = symbols.ResolveMethod(SymbolKeys.Methods.ReplayRetryPending);
            if (MethodLookup.TryPatch(
                harmony,
                retryUpload,
                prefix: new HarmonyMethod(typeof(LeaderboardIsolation), nameof(BlockVoidPrefix)),
                postfix: null,
                logger,
                "LeaderboardGuard: " + symbols.DescribeMethod(SymbolKeys.Methods.ReplayRetryPending) + " [block .notsubmitted replay retry upload]"))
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
