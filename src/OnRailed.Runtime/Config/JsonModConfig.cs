using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OnRailed.Api;
using OnRailed.Api.Config;

namespace OnRailed.Runtime.Config
{
    public sealed class JsonModConfig : IModConfig
    {
        private const int MaxRemoteJsonChars = 8192;
        private const int MaxRemoteJsonDepth = 16;

        private readonly object _sync = new object();
        private readonly string _filePath;
        private readonly IModLogger _logger;
        private readonly Dictionary<string, IConfigEntry> _entries = new Dictionary<string, IConfigEntry>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _pendingRemoteOverrides = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, JToken> _pendingSaveOverrides = new Dictionary<string, JToken>(StringComparer.Ordinal);
        private JObject _root = new JObject();
        private bool _isDirty;
        private bool _hadCorruptLoad;
        private bool _pendingRemoteIncludeLocalOnly;
        private bool _saveScopeActive;

        public string FilePath => _filePath;

        public bool IsDirty
        {
            get
            {
                lock (_sync)
                {
                    return _isDirty;
                }
            }
        }

        public IReadOnlyCollection<IConfigEntry> Entries
        {
            get
            {
                lock (_sync)
                {
                    return new ReadOnlyCollection<IConfigEntry>(new List<IConfigEntry>(_entries.Values));
                }
            }
        }

        public JsonModConfig(string filePath, IModLogger logger = null)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                throw new ArgumentException("Config file path cannot be null or empty.", nameof(filePath));
            }

            _filePath = filePath;
            _logger = logger;
            LoadFromDisk();
        }

        public IConfigEntry<T> Bind<T>(
            string section,
            string key,
            T defaultValue,
            string description = "",
            SyncPolicy syncPolicy = SyncPolicy.LocalOnly)
        {
            if (string.IsNullOrWhiteSpace(section) || section.IndexOf('\0') >= 0)
            {
                throw new ArgumentException("Config section cannot be null, empty, or contain NUL.", nameof(section));
            }
            if (string.IsNullOrWhiteSpace(key) || key.IndexOf('\0') >= 0)
            {
                throw new ArgumentException("Config key cannot be null, empty, or contain NUL.", nameof(key));
            }

            string compositeKey = section + "\0" + key;
            lock (_sync)
            {
                if (_entries.TryGetValue(compositeKey, out IConfigEntry existing))
                {
                    if (existing is ConfigEntry<T> typed)
                    {
                        return typed;
                    }
                    throw new InvalidOperationException(
                        "Config entry '" + section + "." + key + "' is already bound as " + existing.ValueType.FullName +
                        ", not " + typeof(T).FullName + ".");
                }

                bool loadedFromDisk = TryReadBoxedValue(section, key, typeof(T), out object diskValue);
                T initialValue = loadedFromDisk ? (T)diskValue : CloneValue(defaultValue);
                var entry = new ConfigEntry<T>(this, section, key, defaultValue, initialValue, description ?? string.Empty, syncPolicy);
                _entries[compositeKey] = entry;

                if ((syncPolicy == SyncPolicy.HostEnforced || _pendingRemoteIncludeLocalOnly) &&
                    _pendingRemoteOverrides.TryGetValue(compositeKey, out string pendingRaw))
                {
                    try
                    {
                        JToken tok = ParseBoundedRemoteJson(pendingRaw);
                        object converted = tok.Type == JTokenType.Null ? null : tok.ToObject(typeof(T));
                        entry.SetRemoteOverride(converted);
                    }
                    catch (Exception ex)
                    {
                        _logger?.Warn("Failed applying pending remote override for '" + section + "." + key + "': " + ex.Message);
                    }
                }

                if (_saveScopeActive && _pendingSaveOverrides.TryGetValue(compositeKey, out JToken pendingSaveTok))
                {
                    try
                    {
                        object converted = pendingSaveTok == null || pendingSaveTok.Type == JTokenType.Null
                            ? null
                            : pendingSaveTok.ToObject(typeof(T));
                        entry.SetSaveOverride(converted);
                    }
                    catch (Exception ex)
                    {
                        _logger?.Warn("Failed applying pending save override for '" + section + "." + key + "': " + ex.Message);
                    }
                }

                if (!loadedFromDisk && !_hadCorruptLoad)
                {
                    _isDirty = true;
                }

                UpdateRootEntry(entry);
                return entry;
            }
        }

        public void Save()
        {
            lock (_sync)
            {
                foreach (IConfigEntry entry in _entries.Values)
                {
                    UpdateRootEntry(entry);
                }

                string json = _root.ToString(Formatting.Indented);
                CoreConfig.WriteAtomic(_filePath, json);
                _isDirty = false;
                _hadCorruptLoad = false;
            }
        }

        internal void SaveIfDirty()
        {
            lock (_sync)
            {
                if (!_isDirty || _hadCorruptLoad)
                {
                    return;
                }

                foreach (IConfigEntry entry in _entries.Values)
                {
                    UpdateRootEntry(entry);
                }

                string json = _root.ToString(Formatting.Indented);
                CoreConfig.WriteAtomic(_filePath, json);
                _isDirty = false;
            }
        }

        public void Reload()
        {
            var callbacks = new List<Action>();

            lock (_sync)
            {
                LoadFromDisk();
                foreach (IConfigEntry entry in _entries.Values)
                {
                    if (TryReadBoxedValue(entry.Section, entry.Key, entry.ValueType, out object value))
                    {
                        if (entry is IConfigEntryInternal internalEntry)
                        {
                            Action cb = internalEntry.SetValueSilently(value);
                            if (cb != null) callbacks.Add(cb);
                        }
                    }
                    else
                    {
                        if (entry is IConfigEntryInternal internalEntry)
                        {
                            Action cb = internalEntry.ResetToDefaultSilently();
                            if (cb != null) callbacks.Add(cb);
                        }
                    }
                }
                _isDirty = false;
            }

            // Invoke ValueChanged outside _sync lock to prevent lock-inversion deadlocks
            for (int i = 0; i < callbacks.Count; i++)
            {
                try
                {
                    callbacks[i]();
                }
                catch (Exception ex)
                {
                    _logger?.Warn("Config ValueChanged handler threw during Reload(): " + ex.Message);
                }
            }
        }

        public Dictionary<string, string> ExportHostEnforcedValues()
        {
            return ExportValuesInternal(includeLocalOnly: false);
        }

        public Dictionary<string, string> ExportAllEffectiveValues()
        {
            return ExportValuesInternal(includeLocalOnly: true);
        }

        private Dictionary<string, string> ExportValuesInternal(bool includeLocalOnly)
        {
            var exported = new Dictionary<string, string>(StringComparer.Ordinal);
            lock (_sync)
            {
                foreach (KeyValuePair<string, IConfigEntry> kvp in _entries)
                {
                    if (!includeLocalOnly && kvp.Value.SyncPolicy != SyncPolicy.HostEnforced)
                    {
                        continue;
                    }

                    object val = kvp.Value.BoxedValue;
                    JToken token = val != null ? JToken.FromObject(val) : JValue.CreateNull();
                    exported[kvp.Key] = token.ToString(Formatting.None);
                }
            }
            return exported;
        }

        public Dictionary<string, Dictionary<string, JToken>> ExportForSaveSidecar()
        {
            var sections = new Dictionary<string, Dictionary<string, JToken>>(StringComparer.Ordinal);
            lock (_sync)
            {
                foreach (IConfigEntry entry in _entries.Values)
                {
                    if (!sections.TryGetValue(entry.Section, out Dictionary<string, JToken> keys))
                    {
                        keys = new Dictionary<string, JToken>(StringComparer.Ordinal);
                        sections[entry.Section] = keys;
                    }

                    object val = entry.BoxedValue;
                    keys[entry.Key] = val != null ? JToken.FromObject(val) : JValue.CreateNull();
                }
            }
            return sections;
        }

        public void EnterSaveScope()
        {
            lock (_sync)
            {
                _saveScopeActive = true;
            }
        }

        public void ApplySaveOverrides(IReadOnlyDictionary<string, Dictionary<string, JToken>> saveSections)
        {
            var callbacks = new List<Action>();
            lock (_sync)
            {
                _saveScopeActive = true;
                _pendingSaveOverrides.Clear();

                foreach (IConfigEntry entry in _entries.Values)
                {
                    if (entry is IConfigEntryInternal internalEntry)
                    {
                        Action cb = internalEntry.ClearSaveOverride();
                        if (cb != null) callbacks.Add(cb);
                    }
                }

                if (saveSections != null)
                {
                    foreach (KeyValuePair<string, Dictionary<string, JToken>> sec in saveSections)
                    {
                        if (string.IsNullOrEmpty(sec.Key) || sec.Value == null) continue;
                        foreach (KeyValuePair<string, JToken> kv in sec.Value)
                        {
                            if (string.IsNullOrEmpty(kv.Key)) continue;
                            string compositeKey = sec.Key + "\0" + kv.Key;
                            if (!_entries.TryGetValue(compositeKey, out IConfigEntry entry))
                            {
                                if (_pendingSaveOverrides.Count < 1024)
                                {
                                    _pendingSaveOverrides[compositeKey] = kv.Value != null ? kv.Value.DeepClone() : JValue.CreateNull();
                                }
                                continue;
                            }

                            if (entry is IConfigEntryInternal internalEntry)
                            {
                                try
                                {
                                    object converted = kv.Value == null || kv.Value.Type == JTokenType.Null
                                        ? null
                                        : kv.Value.ToObject(entry.ValueType);
                                    Action cb = internalEntry.SetSaveOverride(converted);
                                    if (cb != null) callbacks.Add(cb);
                                }
                                catch (Exception ex)
                                {
                                    _logger?.Warn("Failed applying per-save config override for '" + entry.Section + "." + entry.Key + "': " + ex.Message);
                                }
                            }
                        }
                    }
                }
            }

            for (int i = 0; i < callbacks.Count; i++)
            {
                try { callbacks[i](); }
                catch (Exception ex) { _logger?.Warn("Config ValueChanged handler threw during ApplySaveOverrides(): " + ex.Message); }
            }
        }

        public void ClearSaveOverrides()
        {
            var callbacks = new List<Action>();
            lock (_sync)
            {
                _saveScopeActive = false;
                _pendingSaveOverrides.Clear();
                foreach (IConfigEntry entry in _entries.Values)
                {
                    if (entry is IConfigEntryInternal internalEntry)
                    {
                        Action cb = internalEntry.ClearSaveOverride();
                        if (cb != null) callbacks.Add(cb);
                    }
                }
            }

            for (int i = 0; i < callbacks.Count; i++)
            {
                try { callbacks[i](); }
                catch (Exception ex) { _logger?.Warn("Config ValueChanged handler threw during ClearSaveOverrides(): " + ex.Message); }
            }
        }

        public bool TrySetValueRespectingSaveScope(IConfigEntry entry, object value)
        {
            if (entry == null) return false;
            if (entry is IConfigEntryInternal internalEntry)
            {
                Action cb = null;
                lock (_sync)
                {
                    if (_saveScopeActive)
                    {
                        cb = internalEntry.SetSaveOverride(value);
                    }
                }

                if (_saveScopeActive)
                {
                    if (cb != null)
                    {
                        try { cb(); }
                        catch (Exception ex) { _logger?.Warn("Config ValueChanged handler threw during save-scoped edit: " + ex.Message); }
                    }
                    return true;
                }
            }

            entry.BoxedValue = value;
            return true;
        }

        public void ApplyRemoteHostOverrides(IReadOnlyDictionary<string, string> rawJsonOverrides)
        {
            ApplyRemoteHostOverrides(rawJsonOverrides, includeLocalOnly: false);
        }

        public void ApplyRemoteHostOverrides(IReadOnlyDictionary<string, string> rawJsonOverrides, bool includeLocalOnly)
        {
            if (rawJsonOverrides == null)
            {
                return;
            }

            var callbacks = new List<Action>();
            lock (_sync)
            {
                if (includeLocalOnly)
                {
                    _pendingRemoteIncludeLocalOnly = true;
                }

                foreach (KeyValuePair<string, string> kvp in rawJsonOverrides)
                {
                    if (string.IsNullOrEmpty(kvp.Key) || (kvp.Value != null && kvp.Value.Length > MaxRemoteJsonChars))
                    {
                        _logger?.Warn("Rejected oversized or invalid remote config override entry.");
                        continue;
                    }

                    if (!_entries.TryGetValue(kvp.Key, out IConfigEntry entry))
                    {
                        if (_pendingRemoteOverrides.Count < 1024)
                        {
                            _pendingRemoteOverrides[kvp.Key] = kvp.Value;
                        }
                        continue;
                    }

                    // Respect SyncPolicy unless caller explicitly opts into host-authoritative full session sync
                    if (!includeLocalOnly && entry.SyncPolicy != SyncPolicy.HostEnforced)
                    {
                        _logger?.Warn("Ignored remote config override for LocalOnly entry '" + entry.Section + "." + entry.Key + "'.");
                        continue;
                    }

                    if (entry is IConfigEntryInternal internalEntry)
                    {
                        try
                        {
                            JToken token = ParseBoundedRemoteJson(kvp.Value);
                            object converted = token.Type == JTokenType.Null ? null : token.ToObject(entry.ValueType);
                            Action cb = internalEntry.SetRemoteOverride(converted);
                            if (cb != null) callbacks.Add(cb);
                        }
                        catch (Exception ex)
                        {
                            _logger?.Warn("Failed applying remote config override for '" + entry.Section + "." + entry.Key + "': " + ex.Message);
                        }
                    }
                }
            }

            for (int i = 0; i < callbacks.Count; i++)
            {
                try { callbacks[i](); }
                catch (Exception ex) { _logger?.Warn("Config ValueChanged handler threw during ApplyRemoteHostOverrides(): " + ex.Message); }
            }
        }

        public void ClearRemoteHostOverrides()
        {
            var callbacks = new List<Action>();
            lock (_sync)
            {
                _pendingRemoteIncludeLocalOnly = false;
                _pendingRemoteOverrides.Clear();
                foreach (IConfigEntry entry in _entries.Values)
                {
                    if (entry is IConfigEntryInternal internalEntry)
                    {
                        Action cb = internalEntry.ClearRemoteOverride();
                        if (cb != null) callbacks.Add(cb);
                    }
                }
            }

            for (int i = 0; i < callbacks.Count; i++)
            {
                try { callbacks[i](); }
                catch (Exception ex) { _logger?.Warn("Config ValueChanged handler threw during ClearRemoteHostOverrides(): " + ex.Message); }
            }
        }

        private void MarkDirty()
        {
            lock (_sync)
            {
                _isDirty = true;
            }
        }

        private void LoadFromDisk()
        {
            _hadCorruptLoad = false;
            if (!File.Exists(_filePath))
            {
                _root = new JObject();
                return;
            }

            try
            {
                // Default UTF-8 encoding handles optional UTF-8 BOM safely.
                string raw = File.ReadAllText(_filePath);
                _root = string.IsNullOrWhiteSpace(raw) ? new JObject() : JObject.Parse(raw);
            }
            catch (Exception ex)
            {
                _hadCorruptLoad = true;
                BackupCorruptFile();
                _logger?.Warn("Failed to parse config '" + _filePath + "'; backed up corrupt file and using defaults: " + ex.Message);
                _root = new JObject();
            }
        }

        private void BackupCorruptFile()
        {
            try
            {
                string backupPath = _filePath + ".corrupt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".bak";
                File.Copy(_filePath, backupPath, overwrite: false);
            }
            catch
            {
            }
        }

        private bool TryReadBoxedValue(string section, string key, Type valueType, out object value)
        {
            value = null;
            if (!(_root[section] is JObject sectionObj))
            {
                return false;
            }

            JToken entryToken = sectionObj[key];
            if (entryToken == null)
            {
                return false;
            }

            JToken valueToken = entryToken is JObject entryObj && entryObj.ContainsKey("value")
                ? entryObj["value"]
                : entryToken;

            try
            {
                value = valueToken.Type == JTokenType.Null ? null : valueToken.ToObject(valueType);
                if (value == null && valueType.IsValueType && Nullable.GetUnderlyingType(valueType) == null)
                {
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                _logger?.Warn("Config value '" + section + "." + key + "' could not convert to " + valueType.Name + ": " + ex.Message);
                return false;
            }
        }

        private void UpdateRootEntry(IConfigEntry entry)
        {
            if (!(_root[entry.Section] is JObject sectionObj))
            {
                sectionObj = new JObject();
                _root[entry.Section] = sectionObj;
            }

            object persistedValue = entry is IConfigEntryInternal internalEntry
                ? internalEntry.LocalBoxedValue
                : entry.BoxedValue;

            var entryObj = new JObject
            {
                ["value"] = persistedValue != null ? JToken.FromObject(persistedValue) : JValue.CreateNull(),
                ["default"] = entry.BoxedDefaultValue != null ? JToken.FromObject(entry.BoxedDefaultValue) : JValue.CreateNull(),
                ["description"] = entry.Description ?? string.Empty,
                ["syncPolicy"] = entry.SyncPolicy.ToString()
            };

            sectionObj[entry.Key] = entryObj;
        }

        private static JToken ParseBoundedRemoteJson(string rawJson)
        {
            if (string.IsNullOrEmpty(rawJson))
            {
                return JValue.CreateNull();
            }
            if (rawJson.Length > MaxRemoteJsonChars)
            {
                throw new InvalidDataException("Remote config JSON exceeds maximum length (" + MaxRemoteJsonChars + ").");
            }

            using (var sr = new StringReader(rawJson))
            using (var jr = new JsonTextReader(sr) { MaxDepth = MaxRemoteJsonDepth, DateParseHandling = DateParseHandling.None })
            {
                return JToken.ReadFrom(jr);
            }
        }

        private static T CloneValue<T>(T value)
        {
            if (value == null || typeof(T).IsValueType || typeof(T) == typeof(string))
            {
                return value;
            }

            return JToken.FromObject(value).ToObject<T>();
        }

        private interface IConfigEntryInternal
        {
            object LocalBoxedValue { get; }
            Action SetValueSilently(object value);
            Action ResetToDefaultSilently();
            Action SetSaveOverride(object value);
            Action ClearSaveOverride();
            Action SetRemoteOverride(object value);
            Action ClearRemoteOverride();
        }

        private sealed class ConfigEntry<T> : IConfigEntry<T>, IConfigEntryInternal
        {
            private readonly JsonModConfig _owner;
            private T _localValue;
            private T _saveValue;
            private bool _hasSaveOverride;
            private T _remoteValue;
            private bool _hasRemoteOverride;

            public string Section { get; }
            public string Key { get; }
            public string Description { get; }
            public SyncPolicy SyncPolicy { get; }
            public Type ValueType => typeof(T);
            public T DefaultValue { get; }
            public object BoxedDefaultValue => DefaultValue;
            public object LocalBoxedValue => _localValue;

            public event EventHandler<T> ValueChanged;

            private T EffectiveUnlocked()
            {
                if (_hasRemoteOverride) return _remoteValue;
                if (_hasSaveOverride) return _saveValue;
                return _localValue;
            }

            public T Value
            {
                get
                {
                    lock (_owner._sync)
                    {
                        return EffectiveUnlocked();
                    }
                }
                set
                {
                    bool notify = false;
                    EventHandler<T> handler = null;
                    lock (_owner._sync)
                    {
                        if (EqualityComparer<T>.Default.Equals(_localValue, value))
                        {
                            return;
                        }
                        _localValue = value;
                        _owner._isDirty = true;
                        if (!_hasRemoteOverride && !_hasSaveOverride)
                        {
                            handler = ValueChanged;
                            notify = handler != null;
                        }
                    }

                    if (notify)
                    {
                        handler(this, value);
                    }
                }
            }

            public object BoxedValue
            {
                get => Value;
                set => Value = ConvertToType(value);
            }

            public ConfigEntry(
                JsonModConfig owner,
                string section,
                string key,
                T defaultValue,
                T initialValue,
                string description,
                SyncPolicy syncPolicy)
            {
                _owner = owner;
                Section = section;
                Key = key;
                DefaultValue = defaultValue;
                _localValue = initialValue;
                Description = description;
                SyncPolicy = syncPolicy;
            }

            public void ResetToDefault()
            {
                Value = CloneValue(DefaultValue);
            }

            public Action SetValueSilently(object value)
            {
                T converted = ConvertToType(value);
                T previousEffective = EffectiveUnlocked();
                _localValue = converted;
                T currentEffective = EffectiveUnlocked();
                if (EqualityComparer<T>.Default.Equals(previousEffective, currentEffective))
                {
                    return null;
                }
                EventHandler<T> handler = ValueChanged;
                if (handler == null) return null;
                return () => handler(this, currentEffective);
            }

            public Action ResetToDefaultSilently()
            {
                return SetValueSilently(CloneValue(DefaultValue));
            }

            public Action SetSaveOverride(object value)
            {
                T converted = ConvertToType(value);
                T previousEffective = EffectiveUnlocked();
                _saveValue = converted;
                _hasSaveOverride = true;
                T currentEffective = EffectiveUnlocked();
                if (EqualityComparer<T>.Default.Equals(previousEffective, currentEffective))
                {
                    return null;
                }
                EventHandler<T> handler = ValueChanged;
                if (handler == null) return null;
                return () => handler(this, currentEffective);
            }

            public Action ClearSaveOverride()
            {
                if (!_hasSaveOverride)
                {
                    return null;
                }
                T previousEffective = EffectiveUnlocked();
                _hasSaveOverride = false;
                _saveValue = default(T);
                T currentEffective = EffectiveUnlocked();
                if (EqualityComparer<T>.Default.Equals(previousEffective, currentEffective))
                {
                    return null;
                }
                EventHandler<T> handler = ValueChanged;
                if (handler == null) return null;
                return () => handler(this, currentEffective);
            }

            public Action SetRemoteOverride(object value)
            {
                T converted = ConvertToType(value);
                T previousEffective = EffectiveUnlocked();
                _remoteValue = converted;
                _hasRemoteOverride = true;
                if (EqualityComparer<T>.Default.Equals(previousEffective, converted))
                {
                    return null;
                }
                EventHandler<T> handler = ValueChanged;
                if (handler == null) return null;
                return () => handler(this, converted);
            }

            public Action ClearRemoteOverride()
            {
                if (!_hasRemoteOverride)
                {
                    return null;
                }
                T previousEffective = _remoteValue;
                _hasRemoteOverride = false;
                _remoteValue = default(T);
                T restored = EffectiveUnlocked();
                if (EqualityComparer<T>.Default.Equals(previousEffective, restored))
                {
                    return null;
                }
                EventHandler<T> handler = ValueChanged;
                if (handler == null) return null;
                return () => handler(this, restored);
            }

            private static T ConvertToType(object value)
            {
                if (value == null)
                {
                    if (!typeof(T).IsValueType || Nullable.GetUnderlyingType(typeof(T)) != null)
                    {
                        return default(T);
                    }
                    throw new InvalidCastException("Cannot assign null to non-nullable value type " + typeof(T).FullName + ".");
                }

                if (value is T direct)
                {
                    return direct;
                }

                Type underlying = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);

                if (underlying.IsEnum)
                {
                    if (value is string enumText)
                    {
                        return (T)Enum.Parse(underlying, enumText, ignoreCase: true);
                    }
                    object numeric = Convert.ChangeType(value, Enum.GetUnderlyingType(underlying), CultureInfo.InvariantCulture);
                    return (T)Enum.ToObject(underlying, numeric);
                }

                if (value is JToken token)
                {
                    return token.ToObject<T>();
                }

                if (typeof(IConvertible).IsAssignableFrom(underlying) && value is IConvertible)
                {
                    return (T)Convert.ChangeType(value, underlying, CultureInfo.InvariantCulture);
                }

                return JToken.FromObject(value).ToObject<T>();
            }
        }
    }
}
