using System;
using System.IO;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework.Storage;
using OnRailed.Api;
using OnRailed.Runtime;

namespace OnRailed.GameBridge.Isolation
{
    internal static class SaveStorageIsolation
    {
        private static readonly string ModdedContainerName = ResolveModdedContainerName();
        private static IModLogger _logger;
        private static bool _loggedOnce;

        private static string ResolveModdedContainerName()
        {
            string tag = SanitizeInstanceTag(Environment.GetEnvironmentVariable("ONRAILED_INSTANCE_TAG"));
            if (!string.IsNullOrEmpty(tag) &&
                !string.Equals(tag, "host", StringComparison.OrdinalIgnoreCase))
            {
                return Path.Combine("GameState", "Modded_" + tag);
            }
            return Path.Combine("GameState", "Modded");
        }

        private static string SanitizeInstanceTag(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            var chars = new char[raw.Length];
            int len = 0;
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (char.IsLetterOrDigit(c) || c == '_' || c == '-')
                {
                    chars[len++] = char.ToLowerInvariant(c);
                }
            }
            return len > 0 ? new string(chars, 0, len) : string.Empty;
        }

        internal static string ResolveActiveAllPlayersDirectory(RuntimeSession session)
        {
            string storageRoot = ResolveStorageRoot();
            return session != null && session.ShouldIsolateSaves
                ? Path.Combine(storageRoot, ModdedContainerName, "AllPlayers")
                : Path.Combine(storageRoot, "GameState", "AllPlayers");
        }

        internal static int Install(Harmony harmony, IModLogger logger)
        {
            _logger = logger;

            MethodInfo beginOpen = typeof(StorageDevice).GetMethod(
                "BeginOpenContainer",
                BindingFlags.Public | BindingFlags.Instance,
                null,
                new[] { typeof(string), typeof(AsyncCallback), typeof(object) },
                null);

            return MethodLookup.TryPatch(
                harmony,
                beginOpen,
                prefix: new HarmonyMethod(typeof(SaveStorageIsolation), nameof(RedirectGameStatePrefix)),
                postfix: null,
                logger,
                "SaveIsolation: StorageDevice.BeginOpenContainer ('GameState' -> 'GameState\\Modded')") ? 1 : 0;
        }

        private static void RedirectGameStatePrefix(ref string __0)
        {
            if (!string.Equals(__0, "GameState", StringComparison.Ordinal))
            {
                return;
            }

            // Ensure empty vanilla GameState\AllPlayers exists on fresh installs so k.kL::A's
            // Directory.GetFiles("...\\GameState\\AllPlayers\\", "*.dmp") never triggers a crash/relaunch loop.
            EnsureVanillaAllPlayersExists();

            __0 = ModdedContainerName;
            if (!_loggedOnce)
            {
                _loggedOnce = true;
                _logger?.Info(
                    "SaveIsolation: Redirected FNA StorageContainer 'GameState' -> " +
                    "'%LOCALAPPDATA%\\Daedalic Entertainment GmbH\\Unrailed\\" + ModdedContainerName + "\\AllPlayers'.");
            }
        }

        private static string ResolveStorageRoot()
        {
            FieldInfo rootField = typeof(StorageDevice).GetField("storageRoot", BindingFlags.Static | BindingFlags.NonPublic);
            string storageRoot = rootField != null ? rootField.GetValue(null) as string : null;
            if (string.IsNullOrEmpty(storageRoot))
            {
                storageRoot = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Daedalic Entertainment GmbH",
                    "Unrailed");
            }
            return storageRoot;
        }

        private static void EnsureVanillaAllPlayersExists()
        {
            try
            {
                string storageRoot = ResolveStorageRoot();
                string vanillaAllPlayers = Path.Combine(storageRoot, "GameState", "AllPlayers");
                if (!Directory.Exists(vanillaAllPlayers))
                {
                    Directory.CreateDirectory(vanillaAllPlayers);
                }
            }
            catch (Exception ex)
            {
                _logger?.Warn("SaveIsolation: Could not ensure vanilla GameState\\AllPlayers directory: " + ex.Message);
            }
        }
    }
}
