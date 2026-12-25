using System;
using System.Collections.Generic;
using OnRailed.Api;
using OnRailed.Api.Config;
using OnRailed.Api.Events;

namespace MyOnRailedMod
{
    public sealed class MyOnRailedModEntrypoint : IModEntrypoint
    {
        private readonly List<IDisposable> _subscriptions = new List<IDisposable>();
        private IModLogger _logger;
        private IConfigEntry<bool> _enabledConfig;

        public void OnInitialize(IModContext context)
        {
            _logger = context.Logger;
            _enabledConfig = context.Config.Bind(
                "General",
                "enabled",
                true,
                "Enable or disable this mod's behavior.",
                SyncPolicy.HostEnforced);
            context.Config.Save();

            _subscriptions.Add(context.Events.Subscribe<GameInitializedEvent>(OnGameInitialized, EventPriority.Normal));
            _logger.Info("MyOnRailedMod initialized (enabled=" + _enabledConfig.Value + ").");
        }

        public void OnPostInitialize(IModPostContext context)
        {
            _logger.Info("MyOnRailedMod post-initialized (" + context.LoadedMods.Count + " active mod(s)).");
        }

        public void OnShutdown()
        {
            for (int i = 0; i < _subscriptions.Count; i++)
            {
                _subscriptions[i].Dispose();
            }
            _subscriptions.Clear();
        }

        private void OnGameInitialized(GameInitializedEvent evt)
        {
            if (!_enabledConfig.Value)
            {
                return;
            }

            _logger.Info("Game initialized (BuildID=" + evt.GameBuildId + ", OnRailed=" + evt.FrameworkVersion + ").");
        }
    }
}
