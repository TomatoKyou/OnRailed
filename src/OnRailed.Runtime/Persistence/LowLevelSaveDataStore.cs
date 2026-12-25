using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OnRailed.Api;
using OnRailed.Api.LowLevel;

namespace OnRailed.Runtime.Persistence
{
    /// <summary>
    /// Thread-safe per-mod persistence store mapped to SaveSidecarMetadata.ModCustomData["&lt;mod_id&gt;"].
    /// </summary>
    public sealed class LowLevelSaveDataStore
    {
        public const int MaxBytesPerMod = 4 * 1024 * 1024;
        private const string JsonSectionKey = "json";
        private const string BinSectionKey = "bin";

        private readonly object _sync = new object();
        private readonly IModLogger _logger;
        private readonly Dictionary<string, ModSaveBucket> _buckets =
            new Dictionary<string, ModSaveBucket>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<LowLevelSaveDataParticipant>> _participants =
            new Dictionary<string, List<LowLevelSaveDataParticipant>>(StringComparer.Ordinal);

        public LowLevelSaveDataStore(IModLogger logger)
        {
            _logger = logger;
        }

        public ILowLevelSaveDataService CreateScopedService(string modId)
        {
            if (string.IsNullOrWhiteSpace(modId))
            {
                throw new ArgumentException("modId must be non-empty.", nameof(modId));
            }
            return new ScopedSaveDataService(this, modId);
        }

        public Dictionary<string, JToken> ExportForSidecar()
        {
            List<KeyValuePair<string, LowLevelSaveDataParticipant[]>> snapshot;
            lock (_sync)
            {
                snapshot = new List<KeyValuePair<string, LowLevelSaveDataParticipant[]>>(_participants.Count);
                foreach (KeyValuePair<string, List<LowLevelSaveDataParticipant>> kvp in _participants)
                {
                    if (kvp.Value.Count > 0)
                    {
                        snapshot.Add(new KeyValuePair<string, LowLevelSaveDataParticipant[]>(kvp.Key, kvp.Value.ToArray()));
                    }
                }
            }

            for (int i = 0; i < snapshot.Count; i++)
            {
                string modId = snapshot[i].Key;
                var writer = new ScopedSaveDataService(this, modId);
                LowLevelSaveDataParticipant[] list = snapshot[i].Value;
                for (int p = 0; p < list.Length; p++)
                {
                    try
                    {
                        list[p].OnBeforeSave(writer);
                    }
                    catch (Exception ex)
                    {
                        _logger?.Error("LowLevelSaveData: OnBeforeSave threw for mod '" + modId + "'.", ex);
                    }
                }
            }

            var result = new Dictionary<string, JToken>(StringComparer.Ordinal);
            lock (_sync)
            {
                foreach (KeyValuePair<string, ModSaveBucket> kvp in _buckets)
                {
                    ModSaveBucket b = kvp.Value;
                    if (b.JsonEntries.Count == 0 && b.BinaryEntries.Count == 0)
                    {
                        continue;
                    }

                    var root = new JObject();
                    if (b.JsonEntries.Count > 0)
                    {
                        var jsonObj = new JObject();
                        var keys = new List<string>(b.JsonEntries.Keys);
                        keys.Sort(StringComparer.Ordinal);
                        for (int k = 0; k < keys.Count; k++)
                        {
                            jsonObj[keys[k]] = b.JsonEntries[keys[k]].DeepClone();
                        }
                        root[JsonSectionKey] = jsonObj;
                    }

                    if (b.BinaryEntries.Count > 0)
                    {
                        var binObj = new JObject();
                        var keys = new List<string>(b.BinaryEntries.Keys);
                        keys.Sort(StringComparer.Ordinal);
                        for (int k = 0; k < keys.Count; k++)
                        {
                            binObj[keys[k]] = Convert.ToBase64String(b.BinaryEntries[keys[k]]);
                        }
                        root[BinSectionKey] = binObj;
                    }

                    result[kvp.Key] = root;
                }
            }

            return result;
        }

        public void ImportFromSidecar(Dictionary<string, JToken> modCustomData)
        {
            List<KeyValuePair<string, LowLevelSaveDataParticipant[]>> participantSnapshot;
            lock (_sync)
            {
                _buckets.Clear();

                if (modCustomData != null)
                {
                    foreach (KeyValuePair<string, JToken> kvp in modCustomData)
                    {
                        if (string.IsNullOrWhiteSpace(kvp.Key) || kvp.Value == null) continue;
                        var bucket = new ModSaveBucket();
                        if (kvp.Value is JObject obj)
                        {
                            bool hasStructuredEnvelope = obj.Count > 0;
                            foreach (JProperty prop in obj.Properties())
                            {
                                bool isSectionKey = string.Equals(prop.Name, JsonSectionKey, StringComparison.Ordinal) ||
                                                    string.Equals(prop.Name, BinSectionKey, StringComparison.Ordinal);
                                if (!isSectionKey || !(prop.Value is JObject))
                                {
                                    hasStructuredEnvelope = false;
                                    break;
                                }
                            }
                            if (hasStructuredEnvelope)
                            {
                                if (obj[JsonSectionKey] is JObject jsonObj)
                                {
                                    foreach (JProperty prop in jsonObj.Properties())
                                    {
                                        bucket.JsonEntries[prop.Name] = prop.Value != null ? prop.Value.DeepClone() : JValue.CreateNull();
                                    }
                                }
                                if (obj[BinSectionKey] is JObject binObj)
                                {
                                    long totalBytes = 0;
                                    foreach (JProperty prop in binObj.Properties())
                                    {
                                        string b64 = prop.Value != null && prop.Value.Type == JTokenType.String
                                            ? prop.Value.Value<string>()
                                            : null;
                                        if (b64 == null) continue;
                                        long estimatedBytes = EstimateBase64DecodedLength(b64);
                                        if (estimatedBytes < 0 || totalBytes + estimatedBytes > MaxBytesPerMod)
                                        {
                                            _logger?.Warn("LowLevelSaveData: Skipped binary entry '" + prop.Name + "' for mod '" + kvp.Key + "' (exceeds per-mod cap).");
                                            continue;
                                        }
                                        try
                                        {
                                            byte[] decoded = Convert.FromBase64String(b64);
                                            if (totalBytes + decoded.Length > MaxBytesPerMod)
                                            {
                                                _logger?.Warn("LowLevelSaveData: Skipped binary entry '" + prop.Name + "' for mod '" + kvp.Key + "' (exceeds per-mod cap).");
                                                continue;
                                            }
                                            totalBytes += decoded.Length;
                                            bucket.BinaryEntries[prop.Name] = decoded;
                                        }
                                        catch (FormatException)
                                        {
                                            _logger?.Warn("LowLevelSaveData: Invalid Base64 for key '" + prop.Name + "' in mod '" + kvp.Key + "'.");
                                        }
                                    }
                                }
                            }
                            else
                            {
                                // Seamless compatibility with raw v2 sidecar objects (e.g. { "globalResearchTier": 3 })
                                foreach (JProperty prop in obj.Properties())
                                {
                                    bucket.JsonEntries[prop.Name] = prop.Value != null ? prop.Value.DeepClone() : JValue.CreateNull();
                                }
                            }
                        }
                        else
                        {
                            bucket.JsonEntries["value"] = kvp.Value.DeepClone();
                        }

                        if (bucket.JsonEntries.Count > 0 || bucket.BinaryEntries.Count > 0)
                        {
                            _buckets[kvp.Key] = bucket;
                        }
                    }
                }

                participantSnapshot = SnapshotParticipantsLocked();
            }

            for (int i = 0; i < participantSnapshot.Count; i++)
            {
                string modId = participantSnapshot[i].Key;
                var reader = new ScopedSaveDataService(this, modId);
                LowLevelSaveDataParticipant[] list = participantSnapshot[i].Value;
                for (int p = 0; p < list.Length; p++)
                {
                    try
                    {
                        list[p].OnAfterLoad(reader);
                    }
                    catch (Exception ex)
                    {
                        _logger?.Error("LowLevelSaveData: OnAfterLoad threw for mod '" + modId + "'.", ex);
                    }
                }
            }
        }

        public void ResetSessionState()
        {
            List<KeyValuePair<string, LowLevelSaveDataParticipant[]>> participantSnapshot;
            lock (_sync)
            {
                _buckets.Clear();
                participantSnapshot = SnapshotParticipantsLocked();
            }

            for (int i = 0; i < participantSnapshot.Count; i++)
            {
                string modId = participantSnapshot[i].Key;
                LowLevelSaveDataParticipant[] list = participantSnapshot[i].Value;
                for (int p = 0; p < list.Length; p++)
                {
                    try
                    {
                        list[p].OnSessionReset();
                    }
                    catch (Exception ex)
                    {
                        _logger?.Error("LowLevelSaveData: OnSessionReset threw for mod '" + modId + "'.", ex);
                    }
                }
            }
        }

        public void UnregisterMod(string modId)
        {
            if (string.IsNullOrEmpty(modId)) return;
            lock (_sync)
            {
                _buckets.Remove(modId);
                _participants.Remove(modId);
            }
        }

        private List<KeyValuePair<string, LowLevelSaveDataParticipant[]>> SnapshotParticipantsLocked()
        {
            var list = new List<KeyValuePair<string, LowLevelSaveDataParticipant[]>>(_participants.Count);
            foreach (KeyValuePair<string, List<LowLevelSaveDataParticipant>> kvp in _participants)
            {
                if (kvp.Value.Count > 0)
                {
                    list.Add(new KeyValuePair<string, LowLevelSaveDataParticipant[]>(kvp.Key, kvp.Value.ToArray()));
                }
            }
            return list;
        }

        private ModSaveBucket GetOrCreateBucketLocked(string modId)
        {
            if (!_buckets.TryGetValue(modId, out ModSaveBucket bucket))
            {
                bucket = new ModSaveBucket();
                _buckets[modId] = bucket;
            }
            return bucket;
        }

        private IReadOnlyCollection<string> GetKeys(string modId)
        {
            lock (_sync)
            {
                if (!_buckets.TryGetValue(modId, out ModSaveBucket bucket))
                {
                    return new ReadOnlyCollection<string>(new string[0]);
                }

                var keys = new HashSet<string>(bucket.JsonEntries.Keys, StringComparer.Ordinal);
                foreach (string k in bucket.BinaryEntries.Keys)
                {
                    keys.Add(k);
                }
                var sorted = new List<string>(keys);
                sorted.Sort(StringComparer.Ordinal);
                return new ReadOnlyCollection<string>(sorted);
            }
        }

        private bool TryGetJson(string modId, string key, out string rawJson)
        {
            ValidateKey(key);
            lock (_sync)
            {
                if (_buckets.TryGetValue(modId, out ModSaveBucket bucket) &&
                    bucket.JsonEntries.TryGetValue(key, out JToken token))
                {
                    rawJson = token.ToString(Formatting.None);
                    return true;
                }
            }
            rawJson = null;
            return false;
        }

        private bool TryGetBytes(string modId, string key, out byte[] data)
        {
            ValidateKey(key);
            lock (_sync)
            {
                if (_buckets.TryGetValue(modId, out ModSaveBucket bucket) &&
                    bucket.BinaryEntries.TryGetValue(key, out byte[] stored))
                {
                    data = (byte[])stored.Clone();
                    return true;
                }
            }
            data = null;
            return false;
        }

        private void SetJson(string modId, string key, string rawJson)
        {
            ValidateKey(key);
            if (rawJson == null) throw new ArgumentNullException(nameof(rawJson));
            int byteCount = System.Text.Encoding.UTF8.GetByteCount(rawJson);
            if (byteCount > MaxBytesPerMod)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(rawJson),
                    "JSON save entry for mod '" + modId + "' exceeds limit of " + MaxBytesPerMod + " bytes.");
            }
            JToken parsed = JToken.Parse(rawJson);

            lock (_sync)
            {
                ModSaveBucket bucket = GetOrCreateBucketLocked(modId);
                long existingTotal = 0;
                foreach (KeyValuePair<string, JToken> kvp in bucket.JsonEntries)
                {
                    if (!string.Equals(kvp.Key, key, StringComparison.Ordinal))
                    {
                        existingTotal += System.Text.Encoding.UTF8.GetByteCount(kvp.Value.ToString(Formatting.None));
                    }
                }
                if (existingTotal + byteCount > MaxBytesPerMod)
                {
                    throw new ArgumentOutOfRangeException(
                        nameof(rawJson),
                        "JSON save data for mod '" + modId + "' exceeds limit of " + MaxBytesPerMod + " bytes.");
                }
                bucket.BinaryEntries.Remove(key);
                bucket.JsonEntries[key] = parsed;
            }
        }

        private static long EstimateBase64DecodedLength(string base64)
        {
            if (base64.Length == 0) return 0;
            if ((base64.Length % 4) != 0) return -1;
            long len = (base64.Length / 4L) * 3L;
            if (base64[base64.Length - 1] == '=') len--;
            if (base64.Length >= 2 && base64[base64.Length - 2] == '=') len--;
            return len;
        }

        private void SetBytes(string modId, string key, byte[] data)
        {
            ValidateKey(key);
            if (data == null) throw new ArgumentNullException(nameof(data));

            lock (_sync)
            {
                ModSaveBucket bucket = GetOrCreateBucketLocked(modId);
                long existingTotal = 0;
                foreach (KeyValuePair<string, byte[]> kvp in bucket.BinaryEntries)
                {
                    if (!string.Equals(kvp.Key, key, StringComparison.Ordinal))
                    {
                        existingTotal += kvp.Value.Length;
                    }
                }
                if (existingTotal + data.Length > MaxBytesPerMod)
                {
                    throw new ArgumentOutOfRangeException(
                        nameof(data),
                        "Binary save data for mod '" + modId + "' exceeds limit of " + MaxBytesPerMod + " bytes.");
                }

                bucket.JsonEntries.Remove(key);
                bucket.BinaryEntries[key] = (byte[])data.Clone();
            }
        }

        private bool Remove(string modId, string key)
        {
            ValidateKey(key);
            lock (_sync)
            {
                if (!_buckets.TryGetValue(modId, out ModSaveBucket bucket))
                {
                    return false;
                }
                bool r1 = bucket.JsonEntries.Remove(key);
                bool r2 = bucket.BinaryEntries.Remove(key);
                return r1 || r2;
            }
        }

        private void Clear(string modId)
        {
            lock (_sync)
            {
                _buckets.Remove(modId);
            }
        }

        private IDisposable RegisterParticipant(string modId, LowLevelSaveDataParticipant participant)
        {
            if (participant == null) throw new ArgumentNullException(nameof(participant));
            lock (_sync)
            {
                if (!_participants.TryGetValue(modId, out List<LowLevelSaveDataParticipant> list))
                {
                    list = new List<LowLevelSaveDataParticipant>();
                    _participants[modId] = list;
                }
                list.Add(participant);
            }
            return new ParticipantToken(this, modId, participant);
        }

        private void UnregisterParticipant(string modId, LowLevelSaveDataParticipant participant)
        {
            lock (_sync)
            {
                if (_participants.TryGetValue(modId, out List<LowLevelSaveDataParticipant> list))
                {
                    list.Remove(participant);
                }
            }
        }

        private static void ValidateKey(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                throw new ArgumentException("Save entry key must be non-empty.", nameof(key));
            }
        }

        private sealed class ModSaveBucket
        {
            public readonly Dictionary<string, JToken> JsonEntries = new Dictionary<string, JToken>(StringComparer.Ordinal);
            public readonly Dictionary<string, byte[]> BinaryEntries = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        }

        private sealed class ParticipantToken : IDisposable
        {
            private LowLevelSaveDataStore _store;
            private readonly string _modId;
            private readonly LowLevelSaveDataParticipant _participant;

            public ParticipantToken(LowLevelSaveDataStore store, string modId, LowLevelSaveDataParticipant participant)
            {
                _store = store;
                _modId = modId;
                _participant = participant;
            }

            public void Dispose()
            {
                LowLevelSaveDataStore store = Interlocked.Exchange(ref _store, null);
                if (store != null)
                {
                    store.UnregisterParticipant(_modId, _participant);
                }
            }
        }

        private sealed class ScopedSaveDataService : ILowLevelSaveDataService
        {
            private readonly LowLevelSaveDataStore _store;
            private readonly string _modId;

            public ScopedSaveDataService(LowLevelSaveDataStore store, string modId)
            {
                _store = store;
                _modId = modId;
            }

            public IReadOnlyCollection<string> GetKeys() => _store.GetKeys(_modId);
            public bool TryGetJson(string key, out string rawJson) => _store.TryGetJson(_modId, key, out rawJson);
            public bool TryGetBytes(string key, out byte[] data) => _store.TryGetBytes(_modId, key, out data);
            public void SetJson(string key, string rawJson) => _store.SetJson(_modId, key, rawJson);
            public void SetBytes(string key, byte[] data) => _store.SetBytes(_modId, key, data);
            public bool Remove(string key) => _store.Remove(_modId, key);
            public void Clear() => _store.Clear(_modId);
            public IDisposable RegisterParticipant(LowLevelSaveDataParticipant participant) => _store.RegisterParticipant(_modId, participant);
        }
    }
}
