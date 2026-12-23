using System;
using System.Reflection;
using System.Threading.Tasks;
using HarmonyLib;
using OnRailed.Api;

namespace OnRailed.GameBridge.Isolation
{
    internal static class MultiplayerLobbyIsolation
    {
        private const string AppVersionSuffix = "_onrailed_modded";
        private const string RoomPrefix = "onrailed_modded_";

        private static IModLogger _logger;

        internal static int Install(Harmony harmony, Assembly unrailedPc, IModLogger logger)
        {
            _logger = logger;
            int patched = 0;

            // 1. Tag Photon appVersion via g.gS::a()
            MethodInfo appVersionMethod = MethodLookup.FindMethod(
                unrailedPc,
                "g.gS",
                "a",
                isStatic: true,
                returnType: typeof(string));
            if (appVersionMethod != null)
            {
                harmony.Patch(
                    appVersionMethod,
                    postfix: new HarmonyMethod(typeof(MultiplayerLobbyIsolation), nameof(TagAppVersionPostfix)));
                logger.Info("LobbyGuard: Patched g.gS::a() to append '" + AppVersionSuffix + "'.");
                patched++;
            }

            // 2. Prefix Photon room names with onrailed_modded_
            MethodInfo joinOrCreate = MethodLookup.FindMethod(
                unrailedPc,
                "a.aP",
                "A",
                isStatic: false,
                returnType: typeof(bool),
                typeof(string), typeof(bool), typeof(int), typeof(int), typeof(int), typeof(int));
            if (joinOrCreate != null)
            {
                harmony.Patch(
                    joinOrCreate,
                    prefix: new HarmonyMethod(typeof(MultiplayerLobbyIsolation), nameof(PrefixRoomNamePrefix)));
                patched++;
            }

            MethodInfo joinRoom = MethodLookup.FindMethod(
                unrailedPc,
                "a.aP",
                "a",
                isStatic: false,
                returnType: typeof(bool),
                typeof(string));
            if (joinRoom != null)
            {
                harmony.Patch(
                    joinRoom,
                    prefix: new HarmonyMethod(typeof(MultiplayerLobbyIsolation), nameof(PrefixRoomNamePrefix)));
                patched++;
            }

            MethodInfo setRoomSettings = MethodLookup.FindMethod(
                unrailedPc,
                "a.aP",
                "A",
                isStatic: false,
                returnType: typeof(bool),
                typeof(string), typeof(bool), typeof(bool), typeof(int), typeof(int), typeof(int), typeof(int), typeof(int));
            if (setRoomSettings != null)
            {
                harmony.Patch(
                    setRoomSettings,
                    prefix: new HarmonyMethod(typeof(MultiplayerLobbyIsolation), nameof(PrefixRoomNamePrefix)));
                patched++;
            }

            // 3. Strip internal prefix when reading current room name for UI display: a.aO::A()
            MethodInfo getRoomName = MethodLookup.FindMethod(
                unrailedPc,
                "a.aO",
                "A",
                isStatic: false,
                returnType: typeof(string));
            if (getRoomName != null)
            {
                harmony.Patch(
                    getRoomName,
                    postfix: new HarmonyMethod(typeof(MultiplayerLobbyIsolation), nameof(StripRoomPrefixPostfix)));
                patched++;
            }

            // 4. Force crossplay disabled via h.hZ::A(string, bool) ("enable_cross" -> false)
            MethodInfo readBoolSetting = MethodLookup.FindMethod(
                unrailedPc,
                "h.hZ",
                "A",
                isStatic: false,
                returnType: typeof(bool),
                typeof(string), typeof(bool));
            if (readBoolSetting != null)
            {
                harmony.Patch(
                    readBoolSetting,
                    prefix: new HarmonyMethod(typeof(MultiplayerLobbyIsolation), nameof(DisableCrossplaySettingPrefix)));
                logger.Info("LobbyGuard: Patched h.hZ::A(string, bool) to disable crossplay.");
                patched++;
            }

            // 5. Hide crossplay.enable marker file check: M.Mr::A(string) -> Task<bool>
            MethodInfo fileExists = MethodLookup.FindMethod(
                unrailedPc,
                "M.Mr",
                "A",
                isStatic: false,
                returnType: typeof(Task<bool>),
                typeof(string));
            if (fileExists != null)
            {
                harmony.Patch(
                    fileExists,
                    prefix: new HarmonyMethod(typeof(MultiplayerLobbyIsolation), nameof(DisableCrossplayMarkerPrefix)));
                patched++;
            }

            logger.Info("LobbyGuard: Installed " + patched + " multiplayer isolation patch(es).");
            return patched;
        }

        private static void TagAppVersionPostfix(ref string __result)
        {
            if (!string.IsNullOrEmpty(__result) && !__result.EndsWith(AppVersionSuffix, StringComparison.Ordinal))
            {
                __result += AppVersionSuffix;
            }
        }

        private static void PrefixRoomNamePrefix(ref string __0)
        {
            if (!string.IsNullOrEmpty(__0) && !__0.StartsWith(RoomPrefix, StringComparison.Ordinal))
            {
                __0 = RoomPrefix + __0;
            }
        }

        private static void StripRoomPrefixPostfix(ref string __result)
        {
            if (!string.IsNullOrEmpty(__result) && __result.StartsWith(RoomPrefix, StringComparison.Ordinal))
            {
                __result = __result.Substring(RoomPrefix.Length);
            }
        }

        private static bool DisableCrossplaySettingPrefix(string __0, ref bool __result)
        {
            if (string.Equals(__0, "enable_cross", StringComparison.Ordinal))
            {
                __result = false;
                return false;
            }
            return true;
        }

        private static bool DisableCrossplayMarkerPrefix(string __0, ref Task<bool> __result)
        {
            if (string.Equals(__0, "crossplay.enable", StringComparison.Ordinal))
            {
                __result = Task.FromResult(false);
                return false;
            }
            return true;
        }
    }
}
