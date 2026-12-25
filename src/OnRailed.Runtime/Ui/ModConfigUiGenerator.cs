using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Newtonsoft.Json;
using OnRailed.Api;
using OnRailed.Api.Config;
using OnRailed.Runtime.Config;

namespace OnRailed.Runtime.Ui
{
    /// <summary>
    /// Dynamically generates Unrailed's native JSON UI DSL ("onrailed_mods.settings.json")
    /// from all loaded mods' bound IModConfig entries so every mod automatically receives
    /// a keyboard + gamepad accessible in-game Settings tab with non-focusable headers,
    /// clean formatting, per-save / read-only banners, and a live description footer.
    /// </summary>
    public static class ModConfigUiGenerator
    {
        public const string SettingsMenuTabId = "onrailed_mods";
        public const string SettingsMenuLabelKey = "onrailed:mods_settings";
        public const string SettingsDocumentName = "onrailed_mods.settings.json";
        public const string ContentFormId = "OnRailedModsContent";

        public const string WidgetModHeader = "OnRailedModHeader";
        public const string WidgetSectionHeader = "OnRailedSectionHeader";
        public const string WidgetNoticeBanner = "OnRailedNoticeBanner";
        public const string WidgetToggle = "OnRailedToggle";
        public const string WidgetNumber = "OnRailedNumber";
        public const string WidgetEnum = "OnRailedEnum";
        public const string WidgetReadOnlyRow = "OnRailedReadOnlyRow";
        public const string WidgetHelpFooter = "OnRailedHelpFooter";

        public const int MaxSliderRawValue = 1000000;
        public const double FloatSliderScale = 100.0;
        public const double MaxSafeFloatSliderValue = MaxSliderRawValue / FloatSliderScale; // 10,000.0
        private const int MaxReadOnlyValueChars = 26;

        public static string GenerateSettingsUiJson(RuntimeSession session)
        {
            return GenerateSettingsUiJson(session, forceReadOnly: false, lobbyDirectMode: false);
        }

        public static string GenerateSettingsUiJson(
            RuntimeSession session,
            bool forceReadOnly,
            bool lobbyDirectMode)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));

            bool isNonHostClient = forceReadOnly || session.Multiplayer.IsConnectedNonHostClient;
            List<KeyValuePair<ModMetadata, JsonModConfig>> configs = session.SnapshotModConfigsForUi();
            var rows = new List<string>();

            if (isNonHostClient)
            {
                string bannerText = session.Localization.Get("onrailed:ui_readonly_host_banner");
                rows.Add("[" + J(WidgetNoticeBanner) + ",\"readonly\"," + J(bannerText) + "]");
            }
            else if (session.HasActiveSaveConfigScope)
            {
                string saveBannerText = session.Localization.Get("onrailed:ui_save_scoped_banner");
                rows.Add("[" + J(WidgetNoticeBanner) + ",\"save\"," + J(saveBannerText) + "]");
            }
            else
            {
                string defaultBannerText = session.Localization.Get("onrailed:ui_default_scoped_banner");
                rows.Add("[" + J(WidgetNoticeBanner) + ",\"default\"," + J(defaultBannerText) + "]");
            }

            bool hasAnyModEntry = false;
            for (int m = 0; m < configs.Count; m++)
            {
                ModMetadata meta = configs[m].Key;
                JsonModConfig cfg = configs[m].Value;
                IReadOnlyCollection<IConfigEntry> entries = cfg.Entries;
                if (entries == null || entries.Count == 0)
                {
                    continue;
                }
                hasAnyModEntry = true;

                // Group entries by Section in deterministic Ordinal order
                var sections = new SortedDictionary<string, List<IConfigEntry>>(StringComparer.Ordinal);
                foreach (IConfigEntry entry in entries)
                {
                    if (!sections.TryGetValue(entry.Section, out List<IConfigEntry> list))
                    {
                        list = new List<IConfigEntry>();
                        sections[entry.Section] = list;
                    }
                    list.Add(entry);
                }

                string modTitle = (string.IsNullOrWhiteSpace(meta.Name) ? meta.Id : meta.Name) + "  v" + meta.Version;
                rows.Add("[" + J(WidgetModHeader) + "," + J(modTitle) + "]");

                bool showSectionHeaders = sections.Count > 1 || !sections.ContainsKey("General");
                foreach (KeyValuePair<string, List<IConfigEntry>> sec in sections)
                {
                    sec.Value.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
                    if (showSectionHeaders)
                    {
                        rows.Add("[" + J(WidgetSectionHeader) + "," + J(sec.Key) + "]");
                    }

                    for (int e = 0; e < sec.Value.Count; e++)
                    {
                        IConfigEntry entry = sec.Value[e];
                        string label = FormatDisplayLabel(session, meta.Id, entry);
                        rows.Add(BuildEntryWidgetJson(meta.Id, entry, label, isNonHostClient));
                    }
                }
            }

            if (!hasAnyModEntry)
            {
                rows.Add("[\"textL\"," + J("onrailed:no_mod_configs") + "]");
            }

            string contentClass = lobbyDirectMode ? "OnRailedLobbyContent" : "ContentNoLeft";
            string contentProps = lobbyDirectMode
                ? "{\"FormId\":" + J(ContentFormId) + ",\"EnableNavigation\":true,\"EnableUnevenScroll\":true,\"AxisMatch\":\"Vertical,Horizontal\",\"Align\":\"Left,Up\",\"MaxSize\":0.50,\"OnFocus\":\"SetSwitch:legend:2\"}"
                : "{\"FormId\":" + J(ContentFormId) + ",\"EnableUnevenScroll\":true,\"MaxSize\":0.50,\"OnFocus\":\"SetSwitch:legend:2\"}";

            var sb = new StringBuilder(768 + rows.Count * 160);
            sb.Append("[\n");
            sb.Append("  [\n");
            sb.Append("    \"OnRailedRow\",{\"EnabledColor\":\"#FF2D2D2D\",\"Padding\":\"0.012;0.006;0.012;0.006\",\"AxisMatch\":\"Horizontal\"},\n");
            sb.Append("    \"OnRailedLobbyContent\",{\"EnableNavigation\":true,\"EnableUnevenScroll\":true,\"AxisMatch\":\"Vertical,Horizontal\",\"Align\":\"Left,Up\",\"MaxSize\":0.50}\n");
            sb.Append("  ],\n");
            sb.Append("  [],\n");
            sb.Append("  [\"lr\",{\"Stacking\":\"Vertical\",\"AxisMatch\":\"Horizontal,Vertical\",\"Align\":\"Left,Up\",\"AxisMatchChildren\":true},[\n");
            sb.Append("    [\"div:" + contentClass + "\"," + contentProps + ",[\n");
            for (int i = 0; i < rows.Count; i++)
            {
                sb.Append("      ");
                sb.Append(rows[i]);
                if (i < rows.Count - 1) sb.Append(',');
                sb.Append('\n');
            }
            sb.Append("    ]],\n");
            sb.Append("    [" + J(WidgetHelpFooter) + "]\n");
            sb.Append("  ]]\n");
            sb.Append("]\n");
            return sb.ToString();
        }

        public static bool IsSupportedNumberType(Type valueType)
        {
            return valueType == typeof(int) ||
                   valueType == typeof(float) ||
                   valueType == typeof(double);
        }

        public static bool IsSafeSliderNumber(IConfigEntry entry)
        {
            if (entry == null || !IsSupportedNumberType(entry.ValueType)) return false;
            try
            {
                double val = Convert.ToDouble(entry.BoxedValue ?? 0.0, CultureInfo.InvariantCulture);
                double defVal = Convert.ToDouble(entry.BoxedDefaultValue ?? 0.0, CultureInfo.InvariantCulture);
                if (double.IsNaN(val) || double.IsInfinity(val) || double.IsNaN(defVal) || double.IsInfinity(defVal))
                {
                    return false;
                }
                // Vanilla n.nx slider has min=0 and integer steps up to MaxSliderRawValue;
                // float/double entries are scaled by 100x so their effective slider ceiling is 10,000.0.
                double maxAllowed = entry.ValueType == typeof(int)
                    ? MaxSliderRawValue
                    : MaxSafeFloatSliderValue;
                if (val < 0.0 || defVal < 0.0 || val > maxAllowed || defVal > maxAllowed)
                {
                    return false;
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static string FormatDisplayLabel(RuntimeSession session, string modId, IConfigEntry entry)
        {
            if (entry == null) return string.Empty;
            if (session != null && !string.IsNullOrEmpty(modId))
            {
                string exactKey = modId + ":config." + entry.Section + "." + entry.Key;
                if (session.Localization.TryGet(exactKey, out string localized) && !string.IsNullOrWhiteSpace(localized))
                {
                    return localized;
                }
                string shortKey = modId + ":config." + entry.Key;
                if (session.Localization.TryGet(shortKey, out string shortLoc) && !string.IsNullOrWhiteSpace(shortLoc))
                {
                    return shortLoc;
                }
            }

            return HumanizeKey(entry.Key);
        }

        public static string HumanizeKey(string rawKey)
        {
            if (string.IsNullOrWhiteSpace(rawKey)) return string.Empty;
            var sb = new StringBuilder(rawKey.Length + 8);
            bool capitalizeNext = true;
            for (int i = 0; i < rawKey.Length; i++)
            {
                char c = rawKey[i];
                if (c == '_' || c == '-' || c == '.')
                {
                    if (sb.Length > 0 && sb[sb.Length - 1] != ' ')
                    {
                        sb.Append(' ');
                    }
                    capitalizeNext = true;
                    continue;
                }

                if (char.IsUpper(c) && sb.Length > 0 && sb[sb.Length - 1] != ' ' &&
                    i > 0 && !char.IsUpper(rawKey[i - 1]))
                {
                    sb.Append(' ');
                }

                sb.Append(capitalizeNext ? char.ToUpperInvariant(c) : c);
                capitalizeNext = false;
            }

            string result = sb.ToString().Trim();
            // Tidy common uppercase acronyms
            if (result.StartsWith("Se ", StringComparison.Ordinal))
            {
                result = "SE " + result.Substring(3);
            }
            else if (result.StartsWith("Ui ", StringComparison.Ordinal))
            {
                result = "UI " + result.Substring(3);
            }
            return result;
        }

        public static string FormatSliderNumberDisplay(Type valueType, int rawSliderValue)
        {
            if (valueType == typeof(int))
            {
                return rawSliderValue.ToString(CultureInfo.InvariantCulture);
            }
            double realVal = rawSliderValue / FloatSliderScale;
            return realVal.ToString("0.00", CultureInfo.InvariantCulture);
        }

        public static string FormatDisplayValue(object value)
        {
            if (value == null) return "<null>";
            if (value is bool b) return b ? "ON" : "OFF";
            if (value is float f) return f.ToString("0.##", CultureInfo.InvariantCulture);
            if (value is double d) return d.ToString("0.##", CultureInfo.InvariantCulture);
            string text = value is IFormattable formattable
                ? formattable.ToString(null, CultureInfo.InvariantCulture)
                : value.ToString();
            if (text.Length > MaxReadOnlyValueChars)
            {
                return text.Substring(0, MaxReadOnlyValueChars - 3) + "...";
            }
            return text;
        }

        public static string BuildHelpText(RuntimeSession session, string modId, IConfigEntry entry, bool readOnly)
        {
            if (entry == null) return string.Empty;
            string desc = null;
            if (session != null && !string.IsNullOrEmpty(modId))
            {
                string exactDescKey = modId + ":config." + entry.Section + "." + entry.Key + ".desc";
                if (session.Localization.TryGet(exactDescKey, out string locDesc) && !string.IsNullOrWhiteSpace(locDesc))
                {
                    desc = locDesc.Trim();
                }
            }
            if (string.IsNullOrWhiteSpace(desc))
            {
                desc = !string.IsNullOrWhiteSpace(entry.Description)
                    ? entry.Description.Trim()
                    : FormatDisplayLabel(session, modId, entry);
            }

            var sb = new StringBuilder(128);
            sb.Append(desc);

            string defPrefix = session != null ? session.Localization.Get("onrailed:ui_default_prefix") : "Default";
            sb.Append("  (").Append(defPrefix).Append(": ").Append(FormatDisplayValue(entry.BoxedDefaultValue)).Append(')');
            if (readOnly)
            {
                string roHint = session != null ? session.Localization.Get("onrailed:ui_readonly_hint") : "View only";
                sb.Append("  [").Append(roHint).Append(']');
            }
            return sb.ToString();
        }

        private static string BuildEntryWidgetJson(string modId, IConfigEntry entry, string label, bool readOnly)
        {
            if (!readOnly)
            {
                Type vt = entry.ValueType;
                if (vt == typeof(bool))
                {
                    return "[" + J(WidgetToggle) + "," + J(modId) + "," + J(entry.Section) + "," + J(entry.Key) + "," + J(label) + "]";
                }

                if (IsSafeSliderNumber(entry))
                {
                    return "[\"div:OnRailedRow\",{},[[\"lr\",{},[[\"text\"," + J(label) + "],[" +
                           J(WidgetNumber) + "," + J(modId) + "," + J(entry.Section) + "," + J(entry.Key) + "]]]]]";
                }

                if (vt != null && vt.IsEnum && Enum.GetValues(vt).Length > 0)
                {
                    return "[\"div:OnRailedRow\",{},[[\"lr\",{},[[\"text\"," + J(label) + "],[" +
                           J(WidgetEnum) + "," + J(modId) + "," + J(entry.Section) + "," + J(entry.Key) + "]]]]]";
                }
            }

            string valueText = FormatDisplayValue(entry.BoxedValue);
            return "[\"div:OnRailedRow\",{},[[\"lr\",{},[[\"text\"," + J(label) + "],[" +
                   J(WidgetReadOnlyRow) + "," + J(modId) + "," + J(entry.Section) + "," + J(entry.Key) + "," +
                   J(valueText) + "," + J(readOnly ? "1" : "0") + "]]]]]";
        }

        private static string J(string s)
        {
            return JsonConvert.ToString(s ?? string.Empty);
        }
    }
}
