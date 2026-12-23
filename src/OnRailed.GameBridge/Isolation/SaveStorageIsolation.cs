using System;
using System.IO;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework.Storage;
using OnRailed.Api;

namespace OnRailed.GameBridge.Isolation
{
    internal static class SaveStorageIsolation
    {
        private static readonly string ModdedContainerName = Path.Combine("GameState", "Modded");
        private static IModLogger _logger;
        private static bool _loggedOnce;

        internal static int Install(Harmony harmony, IModLogger logger)
        {
            _logger = logger;

            MethodInfo beginOpen = typeof(StorageDevice).GetMethod(
                "BeginOpenContainer",
                BindingFlags.Public | BindingFlags.Instance,
                null,
                new[] { typeof(string), typeof(AsyncCallback), typeof(object) },
                null);

            if (beginOpen == null)
            {
                logger.Warn("SaveIsolation: Could not find StorageDevice.BeginOpenContainer.");
                return 0;
            }

            harmony.Patch(
                beginOpen,
                prefix: new HarmonyMethod(typeof(SaveStorageIsolation), nameof(RedirectGameStatePrefix)));
            logger.Info("SaveIsolation: Patched StorageDevice.BeginOpenContainer ('GameState' -> 'GameState\\Modded').");
            return 1;
        }

        private static void RedirectGameStatePrefix(ref string __0)
        {
            if (string.Equals(__0, "GameState", StringComparison.Ordinal))
            {
                __0 = ModdedContainerName;
                if (!_loggedOnce)
                {
                    _loggedOnce = true;
                    _logger?.Info(
                        "SaveIsolation: Redirected FNA StorageContainer 'GameState' -> " +
                        "'%LOCALAPPDATA%\\Daedalic Entertainment GmbH\\Unrailed\\GameState\\Modded\\AllPlayers'.");
                }
            }
        }
    }
}
