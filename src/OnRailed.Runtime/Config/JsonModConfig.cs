using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OnRailed.Api;
using OnRailed.Api.Config;

namespace OnRailed.Runtime.Config
{
    public sealed class JsonModConfig : IModConfig
    {
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        private readonly object _sync = new object();
        private readonly string _filePath;
        private readonly IModLogger _logger;
        private readonly Dictionary<string, IConfigEntry> _entries = new Dictionary<string, IConfigEntry>(StringComparer.Ordinal);
        private JObject _root = new JObject();

        public string FilePath => _filePath;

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

                T initialValue = ReadValueOrDefault(section, key, defaultValue);
                var entry = new ConfigEntry<T>(section, key, defaultValue, initialValue, description ?? string.Empty, syncPolicy);
                _entries[compositeKey] = entry;
                UpdateRootEntry(entry);
                return entry;
            }
        }

        public void Save()
        {
            string json;
            lock (_sync)
            {
                foreach (IConfigEntry entry in _entries.Values)
                {
                    UpdateRootEntry(entry);
                }
                json = _root.ToString(Formatting.Indented);
            }

            CoreConfig.WriteAtomic(_filePath, json);
        }

        public void Reload()
        {
            lock (_sync)
            {
                LoadFromDisk();
                foreach (IConfigEntry entry in _entries.Values)
                {
                    if (TryReadBoxedValue(entry.Section, entry.Key, entry.ValueType, out object value))
                    {
                        entry.BoxedValue = value;
                    }
                    else
                    {
                        entry.ResetToDefault();
                    }
                }
            }
        }

        private void LoadFromDisk()
        {
            if (!File.Exists(_filePath))
            {
                _root = new JObject();
                return;
            }

            try
            {
                string raw = File.ReadAllText(_filePath, Utf8NoBom);
                _root = string.IsNullOrWhiteSpace(raw) ? new JObject() : JObject.Parse(raw);
            }
            catch (Exception ex)
            {
                if (_logger != null)
                {
                    _logger.Warn("Failed to parse config '" + _filePath + "'; using defaults: " + ex.Message);
                }
                _root = new JObject();
            }
        }

        private T ReadValueOrDefault<T>(string section, string key, T defaultValue)
        {
            if (TryReadBoxedValue(section, key, typeof(T), out object value))
            {
                return (T)value;
            }
            return defaultValue;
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
                value = valueToken.ToObject(valueType);
                return true;
            }
            catch (Exception ex)
            {
                if (_logger != null)
                {
                    _logger.Warn("Config value '" + section + "." + key + "' could not convert to " + valueType.Name + ": " + ex.Message);
                }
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

        private sealed class ConfigEntry<T> : IConfigEntry<T>
        {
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
                    ValueChanged?.Invoke(this, value);
                }
            }

            public object BoxedValue
            {
                get => Value;
                set => Value = value is T typed ? typed : (T)Convert.ChangeType(value, typeof(T));
            }

            public ConfigEntry(string section, string key, T defaultValue, T initialValue, string description, SyncPolicy syncPolicy)
            {
                Section = section;
                Key = key;
                DefaultValue = defaultValue;
                _value = initialValue;
                Description = description;
                SyncPolicy = syncPolicy;
            }

            public void ResetToDefault()
            {
                Value = DefaultValue;
            }
        }
    }
}
