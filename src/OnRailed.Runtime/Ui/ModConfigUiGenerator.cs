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
    /// a keyboard + gamepad accessible in-game Settings tab.
    /// </summary>
    public static class ModConfigUiGenerator
    {
        public const string SettingsMenuTabId = "onrailed_mods";
        public const string SettingsMenuLabelKey = "onrailed:mods_settings";
        public const string SettingsDocumentName = "onrailed_mods.settings.json";

        public const string WidgetToggle = "OnRailedToggle";
        public const string WidgetNumber = "OnRailedNumber";
        public const string WidgetEnum = "OnRailedEnum";

        public const int MaxSliderRawValue = 1000000;
        public const double FloatSliderScale = 100.0;
        public const double MaxSafeFloatSliderValue = MaxSliderRawValue / FloatSliderScale; // 10,000.0

        public static string GenerateSettingsUiJson(RuntimeSession session)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));

            List<KeyValuePair<ModMetadata, JsonModConfig>> configs = session.SnapshotModConfigsForUi();
            var rows = new List<string>();
            string hostBadge = session.Localization.Get("onrailed:host_enforced_badge");

            for (int m = 0; m < configs.Count; m++)
            {
                ModMetadata meta = configs[m].Key;
                JsonModConfig cfg = configs[m].Value;
                IReadOnlyCollection<IConfigEntry> entries = cfg.Entries;
                if (entries == null || entries.Count == 0)
                {
                    continue;
                }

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

                string modTitle = (string.IsNullOrWhiteSpace(meta.Name) ? meta.Id : meta.Name) + " v" + meta.Version;
                rows.Add("[\"text\"," + J(modTitle) + "]");

                foreach (KeyValuePair<string, List<IConfigEntry>> sec in sections)
                {
                    sec.Value.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
                    rows.Add("[\"text\"," + J("[" + sec.Key + "]") + "]");

                    for (int e = 0; e < sec.Value.Count; e++)
                    {
                        IConfigEntry entry = sec.Value[e];
                        string label = entry.Key;
                        bool lockedByHost = entry.SyncPolicy == SyncPolicy.HostEnforced && session.Multiplayer.IsClientSyncCompleted;
                        if (entry.SyncPolicy == SyncPolicy.HostEnforced)
                        {
                            label = label + " " + hostBadge;
                        }

                        rows.Add(BuildEntryWidgetJson(meta.Id, entry, label, lockedByHost));
                    }
                }
            }

            if (rows.Count == 0)
            {
                rows.Add("[\"textL\"," + J("onrailed:no_mod_configs") + "]");
            }

            var sb = new StringBuilder(512 + rows.Count * 128);
            sb.Append("[\n");
            sb.Append("  [],\n");
            sb.Append("  [],\n");
            sb.Append("  [\"div:ContentNoLeft\",{\"OnFocus\":\"SetSwitch:legend:3\"},[\n");
            for (int i = 0; i < rows.Count; i++)
            {
                sb.Append("    ");
                sb.Append(rows[i]);
                if (i < rows.Count - 1) sb.Append(',');
                sb.Append('\n');
            }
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
                    return "[\"div:strongE;paddingDiv\",{\"AxisMatch\":\"Horizontal\"},[[\"lr\",{},[[\"text\"," + J(label) + "],[" +
                           J(WidgetNumber) + "," + J(modId) + "," + J(entry.Section) + "," + J(entry.Key) + "]]]]]";
                }

                if (vt != null && vt.IsEnum && Enum.GetValues(vt).Length > 0)
                {
                    return "[\"div:strongE;paddingDiv\",{\"AxisMatch\":\"Horizontal\"},[[\"lr\",{},[[\"text\"," + J(label) + "],[" +
                           J(WidgetEnum) + "," + J(modId) + "," + J(entry.Section) + "," + J(entry.Key) + "]]]]]";
                }
            }

            string valueText = FormatDisplayValue(entry.BoxedValue);
            return "[\"div:strongE;paddingDiv\",{\"AxisMatch\":\"Horizontal\"},[[\"lr\",{},[[\"text\"," + J(label) + "],[\"text\"," + J(valueText) + "]]]]]";
        }

        private static string FormatDisplayValue(object value)
        {
            if (value == null) return "<null>";
            if (value is IFormattable formattable)
            {
                return formattable.ToString(null, CultureInfo.InvariantCulture);
            }
            return value.ToString();
        }

        private static string J(string s)
        {
            return JsonConvert.ToString(s ?? string.Empty);
        }
    }
}
