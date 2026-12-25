using System;
using HarmonyLib;
using Microsoft.Xna.Framework;
using OnRailed.Api;
using OnRailed.Api.Events;
using OnRailed.Api.LowLevel;

namespace OnRailed.Dev.LoopbackMp
{
    /// <summary>
    /// Standalone opt-in developer mod providing 1-PC localhost TCP loopback multiplayer
    /// for testing any OnRailed mod without touching Photon Cloud or core runtime binaries.
    /// Completely dormant unless the <c>ONRAILED_LOOPBACK</c> environment variable is set.
    /// </summary>
    public sealed class LoopbackMpMod : IModEntrypoint
    {
        private IModLogger _logger;
        private Harmony _harmony;
        private IDisposable _initEventSub;

        public void OnInitialize(IModContext context)
        {
            _logger = context.Logger;
            if (!LocalLoopbackPhotonBridge.IsEnabled)
            {
                return;
            }

            _initEventSub = context.Events.Subscribe<GameInitializedEvent>(OnGameInitialized, EventPriority.Low);
        }

        public void OnPostInitialize(IModPostContext context)
        {
            if (!LocalLoopbackPhotonBridge.IsEnabled)
            {
                return;
            }

            if (!context.TryGetLowLevel(out ILowLevelModContext lowLevel))
            {
                _logger?.Error("LoopbackMpMod requires usesLowLevelApi: true in onrailed.mod.json.");
                return;
            }

            _harmony = new Harmony("onrailed.dev.loopback_mp");
            LocalLoopbackPhotonBridge.Install(_harmony, lowLevel.Symbols, _logger);
        }

        public void OnShutdown()
        {
            try { _initEventSub?.Dispose(); } catch { }
            _initEventSub = null;

            LocalLoopbackPhotonBridge.ShutdownNetworking();

            try { _harmony?.UnpatchSelf(); } catch { }
            _harmony = null;
        }

        private static void OnGameInitialized(GameInitializedEvent evt)
        {
            if (!LocalLoopbackPhotonBridge.IsEnabled) return;
            if (evt?.GameInstance is Game g && g.Window != null)
            {
                string tag = LocalLoopbackPhotonBridge.WindowTitleTag;
                if (!string.IsNullOrEmpty(tag) && (g.Window.Title == null || !g.Window.Title.Contains(tag)))
                {
                    g.Window.Title = (g.Window.Title ?? "Unrailed!") + tag;
                }
            }
        }
    }
}
