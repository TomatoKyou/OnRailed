using System;
using System.Reflection;
using HarmonyLib;
using OnRailed.Api;
using OnRailed.Api.Config;

namespace PocHello
{
    public sealed class PocHelloMod : IModEntrypoint
    {
        private const string HarmonyId = "onrailed.poc.hello";
        private const string DefaultWindowTitle = "Unrailed! [OnRailed PoC Verified]";

        private static IModLogger _logger;
        private static IConfigEntry<string> _windowTitleConfig;
        private static MethodInfo _versionMethod;
        private static Harmony _harmony;

        public void OnInitialize(IModContext context)
        {
            _logger = context.Logger;
            _windowTitleConfig = context.Config.Bind(
                "General",
                "WindowTitle",
                DefaultWindowTitle,
                "Window title applied when the game loads content.",
                SyncPolicy.LocalOnly);

            Type gSType = Type.GetType("g.gS, UnrailedPC", throwOnError: true);
            MethodInfo[] methods = gSType.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            for (int i = 0; i < methods.Length; i++)
            {
                if (string.Equals(methods[i].Name, "E", StringComparison.Ordinal) &&
                    methods[i].GetParameters().Length == 0)
                {
                    _versionMethod = methods[i];
                    break;
                }
            }

            if (_versionMethod == null)
            {
                throw new MissingMethodException("g.gS", "E");
            }

            _logger.Info("Resolved g.gS.E() via Bootstrap AssemblyResolve.");

            Type inType = Type.GetType("I.In, UnrailedPC", throwOnError: true);
            MethodInfo loadContent = AccessTools.Method(inType, "LoadContent", Type.EmptyTypes);
            if (loadContent == null)
            {
                throw new MissingMethodException("I.In", "LoadContent");
            }

            _harmony = new Harmony(HarmonyId);
            _harmony.Patch(
                loadContent,
                postfix: new HarmonyMethod(typeof(PocHelloMod), nameof(OnLoadContentPostfix)));

            MethodInfo initialize = inType.GetMethod(
                "Initialize",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly,
                null,
                Type.EmptyTypes,
                null);

            if (initialize != null)
            {
                _harmony.Patch(
                    initialize,
                    postfix: new HarmonyMethod(typeof(PocHelloMod), nameof(EnsureVerifiedWindowTitle)));
            }

            _logger.Info(
                "Patched I.In.LoadContent" +
                (initialize != null ? " and I.In.Initialize" : string.Empty) +
                " via HarmonyX.");
        }

        public void OnPostInitialize(IModPostContext context)
        {
            context.Logger.Info("OnPostInitialize completed (loadedMods=" + context.LoadedMods.Count + ").");
        }

        public void OnShutdown()
        {
            if (_harmony != null)
            {
                _harmony.UnpatchSelf();
                _harmony = null;
            }
        }

        private static void OnLoadContentPostfix(object __instance)
        {
            try
            {
                string versionText = QueryGameVersion();
                _logger.Info("I.In.LoadContent Postfix fired. Game version via g.gS.E() = \"" + versionText + "\"");
            }
            catch (Exception ex)
            {
                _logger.Error("Failed querying g.gS.E() in I.In.LoadContent Postfix.", ex);
            }

            ApplyWindowTitle(__instance, logAlways: true);
        }

        private static void EnsureVerifiedWindowTitle(object __instance)
        {
            ApplyWindowTitle(__instance, logAlways: false);
        }

        private static string QueryGameVersion()
        {
            if (_versionMethod == null)
            {
                return "<missing>";
            }

            object result = _versionMethod.Invoke(null, null);
            return result != null ? result.ToString() : "<null>";
        }

        private static void ApplyWindowTitle(object gameInstance, bool logAlways)
        {
            try
            {
                if (gameInstance == null)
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
