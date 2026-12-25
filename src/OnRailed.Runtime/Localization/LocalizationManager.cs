using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using OnRailed.Api;
using OnRailed.Api.Localization;

namespace OnRailed.Runtime.Localization
{
    /// <summary>
    /// Thread-safe localization store integrating mod assets/lang/<locale>.json files with Unrailed's H.HU.
    /// Supports both standard BCP-47 locale codes (en, ja, zh-cn, zh-tw, pt-br, cs, tr, etc.) and
    /// Unrailed's internal LanguageID/aRR codes (JP, chs, cht, CZ, tur, sg, Japanese, ChineseSimpl, etc.).
    /// </summary>
    public sealed class LocalizationManager : ILocalizationService
    {
        private const long MaxLangFileBytes = 4 * 1024 * 1024;

        private readonly object _sync = new object();
        private readonly Dictionary<string, Dictionary<string, string>> _tables =
            new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        private readonly IModLogger _logger;

        private string _currentLocale = "en";
        private Func<string, string, string> _vanillaFallbackLookup;

        public LocalizationManager(IModLogger logger = null)
        {
            _logger = logger;
            SeedBuiltInStrings();
        }

        public string CurrentLocale
        {
            get
            {
                lock (_sync)
                {
                    return _currentLocale;
                }
            }
        }

        public void SetCurrentLocale(string rawLocale)
        {
            string normalized = NormalizeLocale(rawLocale);
            lock (_sync)
            {
                _currentLocale = normalized;
            }
        }

        public void AttachVanillaFallback(Func<string, string, string> lookupByKeyAndLocale)
        {
            lock (_sync)
            {
                _vanillaFallbackLookup = lookupByKeyAndLocale;
            }
        }

        public string Get(ResourceId key)
        {
            return Get(key.ToString());
        }

        public string Get(string key)
        {
            if (string.IsNullOrEmpty(key)) return string.Empty;
            return TryGet(key, out string value) ? value : key;
        }

        public string Format(string key, params object[] args)
        {
            string template = Get(key);
            if (args == null || args.Length == 0)
            {
                return template;
            }

            try
            {
                return string.Format(template, args);
            }
            catch (FormatException)
            {
                return template;
            }
        }

        public bool TryGet(string key, out string value)
        {
            return TryGetForLocale(key, CurrentLocale, out value);
        }

        public bool TryGetModExact(string key, string locale, out string value)
        {
            value = null;
            if (string.IsNullOrEmpty(key)) return false;

            string normLocale = NormalizeLocale(locale);
            lock (_sync)
            {
                if (_tables.TryGetValue(normLocale, out Dictionary<string, string> activeTable) &&
                    activeTable.TryGetValue(key, out string hit) &&
                    !string.IsNullOrEmpty(hit))
                {
                    value = hit;
                    return true;
                }
            }

            return false;
        }

        public bool TryGetModEnglishFallback(string key, out string value)
        {
            value = null;
            if (string.IsNullOrEmpty(key)) return false;

            lock (_sync)
            {
                if (_tables.TryGetValue("en", out Dictionary<string, string> enTable) &&
                    enTable.TryGetValue(key, out string enHit) &&
                    !string.IsNullOrEmpty(enHit))
                {
                    value = enHit;
                    return true;
                }
            }

            return false;
        }

        public bool TryGetModOnly(string key, string locale, out string value)
        {
            if (TryGetModExact(key, locale, out value))
            {
                return true;
            }
            if (!string.Equals(NormalizeLocale(locale), "en", StringComparison.OrdinalIgnoreCase) &&
                TryGetModEnglishFallback(key, out value))
            {
                return true;
            }
            value = null;
            return false;
        }

        public bool TryGetForLocale(string key, string locale, out string value)
        {
            string normLocale = NormalizeLocale(locale);

            // 1. Exact mod translation for requested locale
            if (TryGetModExact(key, normLocale, out value))
            {
                return true;
            }

            // 2. Vanilla H.HU translation for requested locale (so a mod's en.json never clobbers vanilla ja/de/fr!)
            Func<string, string, string> fallback;
            lock (_sync)
            {
                fallback = _vanillaFallbackLookup;
            }

            if (fallback != null)
            {
                try
                {
                    string vanilla = fallback(key, normLocale);
                    if (!string.IsNullOrEmpty(vanilla))
                    {
                        value = vanilla;
                        return true;
                    }
                }
                catch
                {
                }
            }

            // 3. Mod "en" fallback for mod-only keys missing in requested locale
            if (!string.Equals(normLocale, "en", StringComparison.OrdinalIgnoreCase) &&
                TryGetModEnglishFallback(key, out value))
            {
                return true;
            }

            value = null;
            return false;
        }

        public void RegisterTranslation(string locale, string key, string value)
        {
            if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("Localization key cannot be empty.", nameof(key));
            if (value == null) throw new ArgumentNullException(nameof(value));

            string normLocale = NormalizeLocale(locale);
            lock (_sync)
            {
                if (!_tables.TryGetValue(normLocale, out Dictionary<string, string> table))
                {
                    table = new Dictionary<string, string>(StringComparer.Ordinal);
                    _tables[normLocale] = table;
                }
                table[key] = value;
            }
        }

        public int LoadJsonFile(string locale, string jsonFilePath, string modIdForLog = null)
        {
            if (string.IsNullOrEmpty(jsonFilePath) || !File.Exists(jsonFilePath))
            {
                return 0;
            }

            try
            {
                var info = new FileInfo(jsonFilePath);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || info.Length > MaxLangFileBytes)
                {
                    _logger?.Warn("Localization: Skipped oversized or reparse-point lang file '" + (modIdForLog ?? jsonFilePath) + "'.");
                    return 0;
                }

                string json = File.ReadAllText(jsonFilePath, Encoding.UTF8);
                return LoadJsonText(locale, json, modIdForLog ?? Path.GetFileName(jsonFilePath));
            }
            catch (Exception ex)
            {
                _logger?.Warn("Localization: Failed reading lang file '" + (modIdForLog ?? jsonFilePath) + "': " + ex.Message);
                return 0;
            }
        }

        public int LoadJsonText(string locale, string jsonText, string sourceName = null)
        {
            if (string.IsNullOrWhiteSpace(jsonText)) return 0;

            string normLocale = NormalizeLocale(locale);
            Dictionary<string, string> parsed;
            try
            {
                parsed = JsonConvert.DeserializeObject<Dictionary<string, string>>(jsonText);
            }
            catch (Exception ex)
            {
                _logger?.Warn("Localization: Failed parsing lang JSON '" + (sourceName ?? normLocale) + "': " + ex.Message);
                return 0;
            }

            if (parsed == null || parsed.Count == 0) return 0;

            int count = 0;
            lock (_sync)
            {
                if (!_tables.TryGetValue(normLocale, out Dictionary<string, string> table))
                {
                    table = new Dictionary<string, string>(StringComparer.Ordinal);
                    _tables[normLocale] = table;
                }

                foreach (KeyValuePair<string, string> kvp in parsed)
                {
                    if (!string.IsNullOrWhiteSpace(kvp.Key) && kvp.Value != null)
                    {
                        table[kvp.Key] = kvp.Value;
                        count++;
                    }
                }
            }

            return count;
        }

        public static string NormalizeLocale(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "en";

            string cleaned = raw.Trim().Replace('_', '-').ToLowerInvariant();
            switch (cleaned)
            {
                case "en":
                case "en-us":
                case "en-gb":
                case "english":
                    return "en";
                case "ja":
                case "jp":
                case "ja-jp":
                case "japanese":
                    return "ja";
                case "de":
                case "de-de":
                case "german":
                    return "de";
                case "de-ch":
                case "sg":
                case "gsw":
                case "swissgerman":
                    return "de-ch";
                case "fr":
                case "fr-fr":
                case "french":
                    return "fr";
                case "ru":
                case "ru-ru":
                case "russian":
                    return "ru";
                case "pt":
                case "pt-br":
                case "brazilianportuguese":
                    return "pt-br";
                case "ko":
                case "ko-kr":
                case "korean":
                    return "ko";
                case "zh":
                case "zh-cn":
                case "zh-hans":
                case "chs":
                case "chinesesimpl":
                    return "zh-cn";
                case "zh-tw":
                case "zh-hant":
                case "cht":
                case "chinesetrad":
                    return "zh-tw";
                case "tr":
                case "tur":
                case "turkish":
                    return "tr";
                case "it":
                case "italian":
                    return "it";
                case "pl":
                case "polish":
                    return "pl";
                case "es":
                case "es-es":
                case "spanish":
                    return "es";
                case "es-latam":
                case "es-419":
                case "spanishlat":
                    return "es-419";
                case "th":
                case "thai":
                    return "th";
                case "cs":
                case "cz":
                case "czech":
                    return "cs";
                case "sk":
                case "slovak":
                    return "sk";
                default:
                    return cleaned;
            }
        }

        private void SeedBuiltInStrings()
        {
            RegisterTranslation("en", "onrailed:mods_settings", "Mods");
            RegisterTranslation("en", "onrailed:no_mod_configs", "No configurable mods loaded.");
            RegisterTranslation("en", "onrailed:lobby_mod_settings", "Mod Settings");
            RegisterTranslation("en", "onrailed:lobby_shared_mods_header", "Active Mods");
            RegisterTranslation("en", "onrailed:ui_readonly_host_banner", "Using Host's settings (View only)");
            RegisterTranslation("en", "onrailed:ui_save_scoped_banner", "Settings for this world");
            RegisterTranslation("en", "onrailed:ui_default_scoped_banner", "Default settings (for new worlds)");
            RegisterTranslation("en", "onrailed:ui_default_prefix", "Default");
            RegisterTranslation("en", "onrailed:ui_readonly_hint", "View only");

            RegisterTranslation("ja", "onrailed:mods_settings", "Mod設定");
            RegisterTranslation("ja", "onrailed:no_mod_configs", "設定できるModはありません。");
            RegisterTranslation("ja", "onrailed:lobby_mod_settings", "MOD設定");
            RegisterTranslation("ja", "onrailed:lobby_shared_mods_header", "導入MOD");
            RegisterTranslation("ja", "onrailed:ui_readonly_host_banner", "ホストの設定が適用されています (閲覧専用)");
            RegisterTranslation("ja", "onrailed:ui_save_scoped_banner", "このワールド専用の設定");
            RegisterTranslation("ja", "onrailed:ui_default_scoped_banner", "デフォルト設定 (新しいワールドに適用)");
            RegisterTranslation("ja", "onrailed:ui_default_prefix", "標準");
            RegisterTranslation("ja", "onrailed:ui_readonly_hint", "閲覧専用");
        }
    }
}
