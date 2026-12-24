using System;
using System.Reflection;
using HarmonyLib;
using OnRailed.Api;
using OnRailed.GameBridge.Symbols;
using OnRailed.Runtime;

namespace OnRailed.GameBridge.Localization
{
    /// <summary>
    /// Integrates mod assets/lang/*.json dictionaries into Unrailed's H.HU string manager
    /// and H.HA JSON UI DSL "textL" label resolver.
    /// </summary>
    internal static class LocalizationHooks
    {
        [ThreadStatic] private static bool _inVanillaLookup;

        private static RuntimeSession _session;
        private static IModLogger _logger;
        private static Type _keyEnumType;
        private static Type _langEnumType;
        private static MethodInfo _getTextMethod;
        private static MethodInfo _getTextForLangMethod;
        private static MethodInfo _getCurrentLangMethod;

        internal static int Install(
            Harmony harmony,
            RuntimeSession session,
            SymbolBindingManager symbols,
            IModLogger logger,
            out bool essentialOk)
        {
            _session = session;
            _logger = logger;
            _keyEnumType = symbols.ResolveType(SymbolKeys.Types.LocalizationKeyEnum);
            _langEnumType = symbols.ResolveType(SymbolKeys.Types.LocalizationLanguageEnum);
            _getTextMethod = symbols.ResolveMethod(SymbolKeys.Methods.LocalizationGetText);
            _getTextForLangMethod = symbols.ResolveMethod(SymbolKeys.Methods.LocalizationGetTextForLang);
            _getCurrentLangMethod = symbols.ResolveMethod(SymbolKeys.Methods.LocalizationGetCurrentLanguage);

            int patched = 0;

            bool initAssetsOk = MethodLookup.TryPatch(
                harmony,
                symbols.ResolveMethod(SymbolKeys.Methods.AssetLoadInitialAssets),
                prefix: null,
                postfix: new HarmonyMethod(typeof(LocalizationHooks), nameof(OnLoadInitialAssetsPostfix)),
                logger,
                "Localization: " + symbols.DescribeMethod(SymbolKeys.Methods.AssetLoadInitialAssets) + " [sync initial H.HU locale]");
            if (initAssetsOk) patched++;

            bool setLangOk = MethodLookup.TryPatch(
                harmony,
                symbols.ResolveMethod(SymbolKeys.Methods.LocalizationSetLanguage),
                prefix: null,
                postfix: new HarmonyMethod(typeof(LocalizationHooks), nameof(OnSetLanguagePostfix)),
                logger,
                "Localization: " + symbols.DescribeMethod(SymbolKeys.Methods.LocalizationSetLanguage) + " [track H.HU locale switch]");
            if (setLangOk) patched++;

            bool getTextOk = MethodLookup.TryPatch(
                harmony,
                _getTextMethod,
                prefix: null,
                postfix: new HarmonyMethod(typeof(LocalizationHooks), nameof(OnGetTextPostfix)),
                logger,
                "Localization: " + symbols.DescribeMethod(SymbolKeys.Methods.LocalizationGetText) + " [mod translation overrides]");
            if (getTextOk) patched++;

            bool getTextLangOk = MethodLookup.TryPatch(
                harmony,
                symbols.ResolveMethod(SymbolKeys.Methods.LocalizationGetTextForLang),
                prefix: null,
                postfix: new HarmonyMethod(typeof(LocalizationHooks), nameof(OnGetTextForLangPostfix)),
                logger,
                "Localization: " + symbols.DescribeMethod(SymbolKeys.Methods.LocalizationGetTextForLang) + " [mod per-locale overrides]");
            if (getTextLangOk) patched++;

            bool resolveLabelOk = MethodLookup.TryPatch(
                harmony,
                symbols.ResolveMethod(SymbolKeys.Methods.UiParserResolveLabel),
                prefix: new HarmonyMethod(typeof(LocalizationHooks), nameof(OnResolveUiLabelPrefix)),
                postfix: null,
                logger,
                "Localization: " + symbols.DescribeMethod(SymbolKeys.Methods.UiParserResolveLabel) + " [resolve custom mod keys in textL]");
            if (resolveLabelOk) patched++;

            session.Localization.AttachVanillaFallback(LookupVanillaString);

            essentialOk = initAssetsOk && setLangOk && getTextOk && getTextLangOk && resolveLabelOk;
            return patched;
        }

        private static void OnLoadInitialAssetsPostfix()
        {
            if (_session == null || _getCurrentLangMethod == null) return;
            try
            {
                object currentLang = _getCurrentLangMethod.Invoke(null, null);
                if (currentLang != null)
                {
                    _session.Localization.SetCurrentLocale(currentLang.ToString());
                    _logger?.Info("Localization: Synced active locale -> '" + _session.Localization.CurrentLocale + "' (from H.HU." + currentLang + ").");
                }
            }
            catch (Exception ex)
            {
                _logger?.Warn("Localization: Could not read initial H.HU language: " + ex.Message);
            }
        }

        private static void OnSetLanguagePostfix(object __0)
        {
            if (_session == null || __0 == null) return;
            _session.Localization.SetCurrentLocale(__0.ToString());
        }

        private static void OnGetTextPostfix(object __0, ref string __result)
        {
            if (_inVanillaLookup || _session == null || __0 == null) return;

            // Exact locale override only — never clobber vanilla ja/de/fr with a mod's en.json fallback!
            string key = __0.ToString();
            if (_session.Localization.TryGetModExact(key, _session.Localization.CurrentLocale, out string overrideText))
            {
                __result = overrideText;
            }
        }

        private static void OnGetTextForLangPostfix(object __0, object __1, ref string __result)
        {
            if (_inVanillaLookup || _session == null || __0 == null || __1 == null) return;

            string key = __0.ToString();
            if (_session.Localization.TryGetModExact(key, __1.ToString(), out string overrideText))
            {
                __result = overrideText;
            }
        }

        private static bool OnResolveUiLabelPrefix(string __0, ref string __result)
        {
            if (_session == null || string.IsNullOrEmpty(__0)) return true;

            // 1. Exact locale mod override takes priority over everything
            if (_session.Localization.TryGetModExact(__0, _session.Localization.CurrentLocale, out string exactModText))
            {
                __result = exactModText;
                return false;
            }

            // 2. If it's a valid vanilla H.HU.ID key, let vanilla H.HU resolve its localized text
            if (_keyEnumType != null && Enum.IsDefined(_keyEnumType, __0))
            {
                return true;
            }

            // 3. Otherwise (custom mod key), fall back to mod's "en" table
            if (_session.Localization.TryGetModEnglishFallback(__0, out string fallbackModText))
            {
                __result = fallbackModText;
                return false;
            }

            return true;
        }

        private static string LookupVanillaString(string key, string normalizedLocale)
        {
            if (_inVanillaLookup || _keyEnumType == null || _getTextMethod == null || string.IsNullOrEmpty(key))
            {
                return null;
            }

            if (!Enum.IsDefined(_keyEnumType, key))
            {
                return null;
            }

            try
            {
                _inVanillaLookup = true;
                object enumVal = Enum.Parse(_keyEnumType, key, ignoreCase: false);

                if (_getTextForLangMethod != null && _langEnumType != null && TryMapLocaleToVanillaEnum(normalizedLocale, out object langEnum))
                {
                    return _getTextForLangMethod.Invoke(null, new[] { enumVal, langEnum }) as string;
                }

                return _getTextMethod.Invoke(null, new[] { enumVal }) as string;
            }
            catch
            {
                return null;
            }
            finally
            {
                _inVanillaLookup = false;
            }
        }

        private static bool TryMapLocaleToVanillaEnum(string normalizedLocale, out object langEnum)
        {
            langEnum = null;
            if (_langEnumType == null || string.IsNullOrEmpty(normalizedLocale)) return false;

            string enumName;
            switch (normalizedLocale)
            {
                case "en": enumName = "English"; break;
                case "de": enumName = "German"; break;
                case "fr": enumName = "French"; break;
                case "ru": enumName = "Russian"; break;
                case "pt-br": enumName = "BrazilianPortuguese"; break;
                case "ko": enumName = "Korean"; break;
                case "zh-cn": enumName = "ChineseSimpl"; break;
                case "zh-tw": enumName = "ChineseTrad"; break;
                case "tr": enumName = "Turkish"; break;
                case "it": enumName = "Italian"; break;
                case "pl": enumName = "Polish"; break;
                case "es": enumName = "Spanish"; break;
                case "es-419": enumName = "SpanishLat"; break;
                case "ja": enumName = "Japanese"; break;
                case "th": enumName = "Thai"; break;
                case "cs": enumName = "Czech"; break;
                case "sk": enumName = "Slovak"; break;
                case "de-ch": enumName = "SwissGerman"; break;
                default: return false;
            }

            if (!Enum.IsDefined(_langEnumType, enumName)) return false;
            langEnum = Enum.Parse(_langEnumType, enumName, ignoreCase: false);
            return true;
        }
    }
}
