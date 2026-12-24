using System;
using System.Collections.Generic;
using System.Reflection;
using OnRailed.Api;
using OnRailed.Api.Config;
using OnRailed.Api.Content;
using OnRailed.Api.Events;
using OnRailed.Api.Network;

namespace PocHello
{
    public interface IPocGreetingService
    {
        string GetGreeting();
    }

    internal sealed class PocGreetingService : IPocGreetingService
    {
        public string GetGreeting() => "Hello from OnRailed M2 EventBus & Services!";
    }

    public sealed class PocHelloMod : IModEntrypoint
    {
        private const string DefaultWindowTitle = "Unrailed! [OnRailed M2 Verified]";

        private readonly List<IDisposable> _subscriptions = new List<IDisposable>();
        private IModLogger _logger;
        private IConfigEntry<string> _windowTitleConfig;
        private IConfigEntry<bool> _enableCustomTitleConfig;
        private int _uiScreensObserved;

        public void OnInitialize(IModContext context)
        {
            _logger = context.Logger;
            _windowTitleConfig = context.Config.Bind(
                "General",
                "WindowTitle",
                DefaultWindowTitle,
                "Window title applied when the game loads content.",
                SyncPolicy.LocalOnly);
            _enableCustomTitleConfig = context.Config.Bind(
                "General",
                "EnableCustomTitle",
                true,
                "When enabled, sets the game window title on content load.",
                SyncPolicy.LocalOnly);

            context.Services.Publish<IPocGreetingService>(new PocGreetingService());
            context.Registries.UiScreens.Register(
                new ResourceId(context.ModId, "hello_overlay"),
                new UiScreenDefinition("ui/hello_overlay.ui.json"));

            _subscriptions.Add(context.Network.RegisterChannel(
                new ResourceId(context.ModId, "ping"),
                OnPingMessage));

            _subscriptions.Add(context.Events.Subscribe<GameInitializedEvent>(OnGameInitialized, EventPriority.Normal));
            _subscriptions.Add(context.Events.Subscribe<GameContentLoadedEvent>(OnGameContentLoaded, EventPriority.Normal));
            _subscriptions.Add(context.Events.Subscribe<UiBuildingEvent>(OnUiBuilding, EventPriority.Monitor));

            _logger.Info("Subscribed to lifecycle events, registered UiScreen 'poc_hello:hello_overlay', and bound channel 'poc_hello:ping'.");
        }

        public void OnPostInitialize(IModPostContext context)
        {
            bool resolved = context.Services.TryGet<IPocGreetingService>(out IPocGreetingService svc);
            bool hasScreen = context.Registries.UiScreens.Contains(new ResourceId(context.ModId, "hello_overlay"));
            string modsTabLabel = context.Localization.Get("onrailed:mods_settings");
            context.Logger.Info(
                "OnPostInitialize completed (loadedMods=" + context.LoadedMods.Count +
                ", registriesFrozen=" + context.Registries.IsFrozen +
                ", uiScreenRegistered=" + hasScreen +
                ", locale=" + context.Localization.CurrentLocale +
                ", modsTabLabel='" + modsTabLabel + "'" +
                ", models=" + context.Assets.RegisteredModels.Count +
                ", sprites=" + context.Assets.RegisteredSprites.Count +
                ", sounds=" + context.Assets.RegisteredSounds.Count +
                ", greetingService=" + (resolved ? svc.GetGreeting() : "<missing>") + ").");
        }

        public void OnShutdown()
        {
            for (int i = 0; i < _subscriptions.Count; i++)
            {
                _subscriptions[i].Dispose();
            }
            _subscriptions.Clear();
        }

        private void OnPingMessage(NetworkMessageContext ctx, byte[] payload)
        {
            _logger.Debug("Received ping packet from peer " + ctx.SenderPeerId + " (" + (payload != null ? payload.Length : 0) + " bytes).");
        }

        private void OnGameInitialized(GameInitializedEvent evt)
        {
            _logger.Info("GameInitializedEvent received (BuildID=" + evt.GameBuildId + ", Framework=" + evt.FrameworkVersion + ").");
            ApplyWindowTitle(evt.GameInstance, logAlways: false);
        }

        private void OnGameContentLoaded(GameContentLoadedEvent evt)
        {
            _logger.Info("GameContentLoadedEvent received. Game version = \"" + evt.GameVersion + "\" (BuildID=" + evt.GameBuildId + ").");
            ApplyWindowTitle(evt.GameInstance, logAlways: true);
        }

        private void OnUiBuilding(UiBuildingEvent evt)
        {
            _uiScreensObserved++;
            if (_uiScreensObserved == 1)
            {
                _logger.Info(
                    "UiBuildingEvent received (first screen='" + evt.ScreenPath +
                    "', jsonLength=" + (evt.JsonContent != null ? evt.JsonContent.Length : 0) + ").");
            }
        }

        private void ApplyWindowTitle(object gameInstance, bool logAlways)
        {
            try
            {
                if (gameInstance == null || (_enableCustomTitleConfig != null && !_enableCustomTitleConfig.Value))
                {
                    return;
                }

                string targetTitle = _windowTitleConfig != null && !string.IsNullOrEmpty(_windowTitleConfig.Value)
                    ? _windowTitleConfig.Value
                    : DefaultWindowTitle;

                PropertyInfo windowProp = gameInstance.GetType().GetProperty("Window", BindingFlags.Public | BindingFlags.Instance);
                object window = windowProp != null ? windowProp.GetValue(gameInstance, null) : null;
                if (window == null)
                {
                    return;
                }

                PropertyInfo titleProp = window.GetType().GetProperty("Title", BindingFlags.Public | BindingFlags.Instance);
                if (titleProp == null || !titleProp.CanWrite)
                {
                    return;
                }

                string currentTitle = titleProp.GetValue(window, null) as string;
                if (logAlways || !string.Equals(currentTitle, targetTitle, StringComparison.Ordinal))
                {
                    titleProp.SetValue(window, targetTitle, null);
                    string actualTitle = titleProp.GetValue(window, null) as string;
                    _logger.Info("Set Game.Window.Title = \"" + actualTitle + "\"");
                }
            }
            catch (Exception ex)
            {
                _logger.Error("Failed to set Game.Window.Title.", ex);
            }
        }
    }
}
