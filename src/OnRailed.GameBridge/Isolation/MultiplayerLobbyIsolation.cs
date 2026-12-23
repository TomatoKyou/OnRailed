using System;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using HarmonyLib;
using OnRailed.Api;
using OnRailed.GameBridge.Symbols;

namespace OnRailed.GameBridge.Isolation
{
    internal static class MultiplayerLobbyIsolation
    {
        private const string AppVersionSuffix = "_onrailed_modded";
        private const string RoomPrefix = "onrailed_modded_";
        private const int MaxRoomNameUtf8Bytes = 59; // Fixed 60-byte NUL-terminated buffer in PhotonRoomInfo

        private static IModLogger _logger;

        internal static int Install(Harmony harmony, SymbolBindingManager symbols, IModLogger logger, out bool essentialOk)
        {
            _logger = logger;
            int patched = 0;

            // 1. Tag Photon appVersion (defense in depth: version getter + Photon init)
            MethodInfo appVersionMethod = symbols.ResolveMethod(SymbolKeys.Methods.VersionGetPhotonApp);
            bool appVerOk = MethodLookup.TryPatch(
                harmony,
                appVersionMethod,
                prefix: null,
                postfix: new HarmonyMethod(typeof(MultiplayerLobbyIsolation), nameof(TagAppVersionPostfix)),
                logger,
                "LobbyGuard: " + symbols.DescribeMethod(SymbolKeys.Methods.VersionGetPhotonApp) + " [append '" + AppVersionSuffix + "']");
            if (appVerOk)
            {
                patched++;
            }

            MethodInfo photonInit = symbols.ResolveMethod(SymbolKeys.Methods.PhotonInit);
            bool photonInitOk = MethodLookup.TryPatch(
                harmony,
                photonInit,
                prefix: new HarmonyMethod(typeof(MultiplayerLobbyIsolation), nameof(TagPhotonInitAppVersionPrefix)),
                postfix: null,
                logger,
                "LobbyGuard: " + symbols.DescribeMethod(SymbolKeys.Methods.PhotonInit) + " [enforce appVersion suffix]");
            if (photonInitOk)
            {
                patched++;
            }

            // 2. Prefix Photon room names with onrailed_modded_ (bounded to 59 UTF-8 bytes)
            MethodInfo joinOrCreate = symbols.ResolveMethod(SymbolKeys.Methods.PhotonJoinOrCreateRoom);
            bool joinCreateOk = MethodLookup.TryPatch(
                harmony,
                joinOrCreate,
                prefix: new HarmonyMethod(typeof(MultiplayerLobbyIsolation), nameof(PrefixRoomNamePrefix)),
                postfix: null,
                logger,
                "LobbyGuard: " + symbols.DescribeMethod(SymbolKeys.Methods.PhotonJoinOrCreateRoom) + " [opJoinOrCreateRoom]");
            if (joinCreateOk)
            {
                patched++;
            }

            MethodInfo joinRoom = symbols.ResolveMethod(SymbolKeys.Methods.PhotonJoinRoom);
            bool joinOk = MethodLookup.TryPatch(
                harmony,
                joinRoom,
                prefix: new HarmonyMethod(typeof(MultiplayerLobbyIsolation), nameof(PrefixRoomNamePrefix)),
                postfix: null,
                logger,
                "LobbyGuard: " + symbols.DescribeMethod(SymbolKeys.Methods.PhotonJoinRoom) + " [opJoinRoom]");
            if (joinOk)
            {
                patched++;
            }

            MethodInfo setRoomSettings = symbols.ResolveMethod(SymbolKeys.Methods.PhotonSetRoomSettings);
            if (MethodLookup.TryPatch(
                harmony,
                setRoomSettings,
                prefix: new HarmonyMethod(typeof(MultiplayerLobbyIsolation), nameof(PrefixRoomNamePrefix)),
                postfix: null,
                logger,
                "LobbyGuard: " + symbols.DescribeMethod(SymbolKeys.Methods.PhotonSetRoomSettings) + " [setRoomSettings]"))
            {
                patched++;
            }

            // 3. Strip internal prefix when reading current room name for UI display
            MethodInfo getRoomName = symbols.ResolveMethod(SymbolKeys.Methods.PhotonGetRoomName);
            if (MethodLookup.TryPatch(
                harmony,
                getRoomName,
                prefix: null,
                postfix: new HarmonyMethod(typeof(MultiplayerLobbyIsolation), nameof(StripRoomPrefixPostfix)),
                logger,
                "LobbyGuard: " + symbols.DescribeMethod(SymbolKeys.Methods.PhotonGetRoomName) + " [strip room prefix for UI]"))
            {
                patched++;
            }

            // 4. Force crossplay disabled via SettingsStore
            MethodInfo readBool2 = symbols.ResolveMethod(SymbolKeys.Methods.SettingsGetBool2);
            bool crossplay2Ok = MethodLookup.TryPatch(
                harmony,
                readBool2,
                prefix: new HarmonyMethod(typeof(MultiplayerLobbyIsolation), nameof(DisableCrossplaySettingPrefix)),
                postfix: null,
                logger,
                "LobbyGuard: " + symbols.DescribeMethod(SymbolKeys.Methods.SettingsGetBool2) + " [disable crossplay]");
            if (crossplay2Ok)
            {
                patched++;
            }

            MethodInfo readBool3 = symbols.ResolveMethod(SymbolKeys.Methods.SettingsGetBool3);
            if (MethodLookup.TryPatch(
                harmony,
                readBool3,
                prefix: new HarmonyMethod(typeof(MultiplayerLobbyIsolation), nameof(DisableCrossplaySettingPrefix)),
                postfix: null,
                logger,
                "LobbyGuard: " + symbols.DescribeMethod(SymbolKeys.Methods.SettingsGetBool3) + " [disable crossplay]"))
            {
                patched++;
            }

            // 5. Hide crossplay.enable marker file check
            MethodInfo fileExists = symbols.ResolveMethod(SymbolKeys.Methods.StorageFileExists);
            if (MethodLookup.TryPatch(
                harmony,
                fileExists,
                prefix: new HarmonyMethod(typeof(MultiplayerLobbyIsolation), nameof(DisableCrossplayMarkerPrefix)),
                postfix: null,
                logger,
                "LobbyGuard: " + symbols.DescribeMethod(SymbolKeys.Methods.StorageFileExists) + " [hide crossplay.enable]"))
            {
                patched++;
            }

            // 6. Block crossplay toggle/restart handler
            MethodInfo toggleCrossplay = symbols.ResolveMethod(SymbolKeys.Methods.CrossplayToggleExecute);
            if (MethodLookup.TryPatch(
                harmony,
                toggleCrossplay,
                prefix: new HarmonyMethod(typeof(MultiplayerLobbyIsolation), nameof(BlockCrossplayTogglePrefix)),
                postfix: null,
                logger,
                "LobbyGuard: " + symbols.DescribeMethod(SymbolKeys.Methods.CrossplayToggleExecute) + " [block crossplay toggle/restart]"))
            {
                patched++;
            }

            essentialOk = appVerOk && photonInitOk && joinCreateOk && joinOk && crossplay2Ok;
            logger.Info("LobbyGuard: Installed " + patched + " multiplayer isolation patch(es) (essentialOk=" + essentialOk + ").");
            return patched;
        }

        private static void TagAppVersionPostfix(ref string __result)
        {
            if (!string.IsNullOrEmpty(__result) && !__result.EndsWith(AppVersionSuffix, StringComparison.Ordinal))
            {
                __result += AppVersionSuffix;
            }
        }

        private static void TagPhotonInitAppVersionPrefix(ref string __1)
        {
            if (!string.IsNullOrEmpty(__1) && !__1.EndsWith(AppVersionSuffix, StringComparison.Ordinal))
            {
                __1 += AppVersionSuffix;
            }
        }

        private static void PrefixRoomNamePrefix(ref string __0)
        {
            if (string.IsNullOrEmpty(__0) || __0.StartsWith(RoomPrefix, StringComparison.Ordinal))
            {
                return;
            }

            string candidate = RoomPrefix + __0;
            if (Encoding.UTF8.GetByteCount(candidate) <= MaxRoomNameUtf8Bytes)
            {
                __0 = candidate;
                return;
            }

            // Truncate cleanly on UTF-8 char boundary and append deterministic 8-hex FNV-1a hash suffix
            string hashSuffix = "_" + ComputeFnv1a32Hex(__0);
            int maxBodyBytes = MaxRoomNameUtf8Bytes - Encoding.UTF8.GetByteCount(RoomPrefix) - Encoding.UTF8.GetByteCount(hashSuffix);
            string truncated = TruncateUtf8(__0, maxBodyBytes);
            __0 = RoomPrefix + truncated + hashSuffix;
        }

        private static string TruncateUtf8(string value, int maxBytes)
        {
            if (maxBytes <= 0 || string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            var sb = new StringBuilder();
            int used = 0;
            int i = 0;
            while (i < value.Length)
            {
                int charLen = char.IsHighSurrogate(value[i]) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]) ? 2 : 1;
                string cluster = value.Substring(i, charLen);
                int bytes = Encoding.UTF8.GetByteCount(cluster);
                if (used + bytes > maxBytes)
                {
                    break;
                }
                sb.Append(cluster);
                used += bytes;
                i += charLen;
            }
            return sb.ToString();
        }

        private static string ComputeFnv1a32Hex(string value)
        {
            unchecked
            {
                const uint offsetBasis = 2166136261u;
                const uint prime = 16777619u;
                uint hash = offsetBasis;
                byte[] bytes = Encoding.UTF8.GetBytes(value);
                for (int i = 0; i < bytes.Length; i++)
                {
                    hash ^= bytes[i];
                    hash *= prime;
                }
                return hash.ToString("x8");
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

        private static bool BlockCrossplayTogglePrefix()
        {
            _logger?.Warn("LobbyGuard: Blocked crossplay toggle/restart while multiplayer-isolated mods are active.");
            return false;
        }
    }
}
