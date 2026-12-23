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
        private readonly object _sync = new object();
        private readonly string _filePath;
        private readonly IModLogger _logger;
        private readonly Dictionary<string, IConfigEntry> _entries = new Dictionary<string, IConfigEntry>(StringComparer.Ordinal);
        private JObject _root = new JObject();
        private bool _isDirty;
        private bool _hadCorruptLoad;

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
            if (string.IsNullOrWhiteSpace(section))
            {
                throw new ArgumentException("Config section cannot be null or empty.", nameof(section));
            }
            if (string.IsNullOrWhiteSpace(key))
            {
                throw new ArgumentException("Config key cannot be null or empty.", nameof(key));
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

            var entryObj = new JObject
            {
                ["value"] = entry.BoxedValue != null ? JToken.FromObject(entry.BoxedValue) : JValue.CreateNull(),
                ["default"] = entry.BoxedDefaultValue != null ? JToken.FromObject(entry.BoxedDefaultValue) : JValue.CreateNull(),
                ["description"] = entry.Description ?? string.Empty,
                ["syncPolicy"] = entry.SyncPolicy.ToString()
            };

            sectionObj[entry.Key] = entryObj;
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
            Action SetValueSilently(object value);
            Action ResetToDefaultSilently();
        }

        private sealed class ConfigEntry<T> : IConfigEntry<T>, IConfigEntryInternal
        {
            private readonly JsonModConfig _owner;
            private T _value;

            public string Section { get; }
            public string Key { get; }
            public string Description { get; }
            public SyncPolicy SyncPolicy { get; }
            public Type ValueType => typeof(T);
            public T DefaultValue { get; }
            public object BoxedDefaultValue => DefaultValue;

            public event EventHandler<T> ValueChanged;

            public T Value
            {
                get => _value;
                set
                {
                    if (EqualityComparer<T>.Default.Equals(_value, value))
                    {
                        return;
                    }
                    _value = value;
                    _owner.MarkDirty();
                    ValueChanged?.Invoke(this, value);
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
                _value = initialValue;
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
                if (EqualityComparer<T>.Default.Equals(_value, converted))
                {
                    return null;
                }
                _value = converted;
                EventHandler<T> handler = ValueChanged;
                if (handler == null) return null;
                return () => handler(this, converted);
            }

            public Action ResetToDefaultSilently()
            {
                return SetValueSilently(CloneValue(DefaultValue));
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
