using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using OnRailed.Api;
using OnRailed.Api.Content;
using OnRailed.Runtime.Persistence;
using OnRailed.Runtime.Registries;

namespace OnRailed.Runtime.Network
{
    public enum ReplicableEntityCategory
    {
        Wagon = 1,
        Locomotive = 2,
        Item = 3,
        Entity = 4,
        Tile = 5
    }

    public sealed class ReplicableEntityDescriptor
    {
        public ResourceId Id { get; }
        public ReplicableEntityCategory Category { get; }
        public object Definition { get; }

        public ReplicableEntityDescriptor(ResourceId id, ReplicableEntityCategory category, object definition)
        {
            Id = id;
            Category = category;
            Definition = definition;
        }
    }

    /// <summary>
    /// Thread-safe session mapping table managing ResourceId &lt;-&gt; ushort (4096..65535) for j.jc entity replication
    /// and ResourceId &lt;-&gt; int (100..) for custom biomes across local sessions, Photon Event 181 sync, and *.sav.onrailed.json loads.
    /// </summary>
    public sealed class SessionIdMapping
    {
        public const ushort MinCustomEntityNetId = 4096;
        public const ushort MaxCustomEntityNetId = ushort.MaxValue;
        public const int MinCustomBiomeId = 100;
        public const byte MinVirtualWagonByte = 32;
        public const byte MaxVirtualWagonByte = 191;
        public const byte MinVirtualModuleByte = 192;
        public const byte MaxVirtualModuleByte = 254;

        private readonly object _sync = new object();
        private readonly List<ReplicableEntityDescriptor> _canonicalEntities = new List<ReplicableEntityDescriptor>();
        private readonly Dictionary<ResourceId, ReplicableEntityDescriptor> _descriptorById =
            new Dictionary<ResourceId, ReplicableEntityDescriptor>();
        private readonly List<ResourceId> _canonicalBiomes = new List<ResourceId>();
        private readonly HashSet<ResourceId> _biomeSet = new HashSet<ResourceId>();

        private Dictionary<ResourceId, ushort> _defaultResourceToEntityId = new Dictionary<ResourceId, ushort>();
        private Dictionary<ushort, ResourceId> _defaultEntityIdToResource = new Dictionary<ushort, ResourceId>();
        private Dictionary<ResourceId, int> _defaultResourceToBiomeId = new Dictionary<ResourceId, int>();
        private Dictionary<int, ResourceId> _defaultBiomeIdToResource = new Dictionary<int, ResourceId>();

        private Dictionary<ResourceId, ushort> _activeResourceToEntityId = new Dictionary<ResourceId, ushort>();
        private Dictionary<ushort, ResourceId> _activeEntityIdToResource = new Dictionary<ushort, ResourceId>();
        private Dictionary<ResourceId, int> _activeResourceToBiomeId = new Dictionary<ResourceId, int>();
        private Dictionary<int, ResourceId> _activeBiomeIdToResource = new Dictionary<int, ResourceId>();

        private Dictionary<ResourceId, byte> _wagonResourceToVirtualByte = new Dictionary<ResourceId, byte>();
        private Dictionary<byte, ResourceId> _virtualByteToWagonResource = new Dictionary<byte, ResourceId>();
        private Dictionary<ResourceId, byte> _moduleResourceToVirtualByte = new Dictionary<ResourceId, byte>();
        private Dictionary<byte, ResourceId> _virtualByteToModuleResource = new Dictionary<byte, ResourceId>();

        private bool _initialized;

        public event Action MappingChanged;

        public IReadOnlyList<ReplicableEntityDescriptor> CanonicalEntities
        {
            get
            {
                lock (_sync)
                {
                    return new ReadOnlyCollection<ReplicableEntityDescriptor>(
                        new List<ReplicableEntityDescriptor>(_canonicalEntities));
                }
            }
        }

        public void InitializeDefaults(ModRegistryContainer registries)
        {
            if (registries == null) throw new ArgumentNullException(nameof(registries));
            if (!registries.IsFrozen)
            {
                throw new InvalidOperationException("Registries must be frozen before initializing SessionIdMapping.");
            }

            lock (_sync)
            {
                _canonicalEntities.Clear();
                _descriptorById.Clear();
                _canonicalBiomes.Clear();
                _biomeSet.Clear();

                CollectEntities(registries.Wagons.Entries, ReplicableEntityCategory.Wagon);
                CollectEntities(registries.Locomotives.Entries, ReplicableEntityCategory.Locomotive);
                CollectEntities(registries.Items.Entries, ReplicableEntityCategory.Item);
                CollectEntities(registries.Entities.Entries, ReplicableEntityCategory.Entity);
                CollectEntities(registries.Tiles.Entries, ReplicableEntityCategory.Tile);

                // Deterministic canonical sort: Category ascending, then ResourceId Ordinal
                _canonicalEntities.Sort((a, b) =>
                {
                    int c = ((int)a.Category).CompareTo((int)b.Category);
                    return c != 0 ? c : a.Id.CompareTo(b.Id);
                });

                int maxCapacity = MaxCustomEntityNetId - MinCustomEntityNetId + 1;
                if (_canonicalEntities.Count > maxCapacity)
                {
                    throw new InvalidOperationException(
                        "Registered replicable entity count (" + _canonicalEntities.Count +
                        ") exceeds available ushort ID space (" + maxCapacity + ").");
                }

                _defaultResourceToEntityId = new Dictionary<ResourceId, ushort>(_canonicalEntities.Count);
                _defaultEntityIdToResource = new Dictionary<ushort, ResourceId>(_canonicalEntities.Count);
                for (int i = 0; i < _canonicalEntities.Count; i++)
                {
                    ushort netId = (ushort)(MinCustomEntityNetId + i);
                    ResourceId resId = _canonicalEntities[i].Id;
                    _defaultResourceToEntityId[resId] = netId;
                    _defaultEntityIdToResource[netId] = resId;
                }

                foreach (KeyValuePair<ResourceId, BiomeDefinition> kvp in registries.Biomes.Entries)
                {
                    _canonicalBiomes.Add(kvp.Key);
                    _biomeSet.Add(kvp.Key);
                }
                _canonicalBiomes.Sort();

                _defaultResourceToBiomeId = new Dictionary<ResourceId, int>(_canonicalBiomes.Count);
                _defaultBiomeIdToResource = new Dictionary<int, ResourceId>(_canonicalBiomes.Count);
                for (int i = 0; i < _canonicalBiomes.Count; i++)
                {
                    int biomeId = MinCustomBiomeId + i;
                    ResourceId resId = _canonicalBiomes[i];
                    _defaultResourceToBiomeId[resId] = biomeId;
                    _defaultBiomeIdToResource[biomeId] = resId;
                }

                // Allocate deterministic virtual HH byte codes for custom wagons (32..191) and wagon modules (192..254)
                var wagonIds = new List<ResourceId>();
                foreach (KeyValuePair<ResourceId, WagonDefinition> kvp in registries.Wagons.Entries)
                {
                    wagonIds.Add(kvp.Key);
                }
                wagonIds.Sort();
                int maxWagonBytes = MaxVirtualWagonByte - MinVirtualWagonByte + 1;
                if (wagonIds.Count > maxWagonBytes)
                {
                    throw new InvalidOperationException(
                        "Registered custom wagon count (" + wagonIds.Count + ") exceeds virtual shop byte capacity (" + maxWagonBytes + ").");
                }
                _wagonResourceToVirtualByte = new Dictionary<ResourceId, byte>(wagonIds.Count);
                _virtualByteToWagonResource = new Dictionary<byte, ResourceId>(wagonIds.Count);
                for (int i = 0; i < wagonIds.Count; i++)
                {
                    byte b = (byte)(MinVirtualWagonByte + i);
                    _wagonResourceToVirtualByte[wagonIds[i]] = b;
                    _virtualByteToWagonResource[b] = wagonIds[i];
                }

                var moduleIds = new List<ResourceId>();
                foreach (KeyValuePair<ResourceId, OnRailed.Api.Modifiers.WagonModuleDefinition> kvp in registries.WagonModules.Entries)
                {
                    moduleIds.Add(kvp.Key);
                }
                moduleIds.Sort();
                int maxModuleBytes = MaxVirtualModuleByte - MinVirtualModuleByte + 1;
                if (moduleIds.Count > maxModuleBytes)
                {
                    throw new InvalidOperationException(
                        "Registered wagon module count (" + moduleIds.Count + ") exceeds virtual shop byte capacity (" + maxModuleBytes + ").");
                }
                _moduleResourceToVirtualByte = new Dictionary<ResourceId, byte>(moduleIds.Count);
                _virtualByteToModuleResource = new Dictionary<byte, ResourceId>(moduleIds.Count);
                for (int i = 0; i < moduleIds.Count; i++)
                {
                    byte b = (byte)(MinVirtualModuleByte + i);
                    _moduleResourceToVirtualByte[moduleIds[i]] = b;
                    _virtualByteToModuleResource[b] = moduleIds[i];
                }

                _initialized = true;
                ResetToDefaultsUnsafe();
            }
        }

        public bool TryGetVirtualWagonByte(ResourceId wagonId, out byte virtualByte)
        {
            lock (_sync)
            {
                return _wagonResourceToVirtualByte.TryGetValue(wagonId, out virtualByte);
            }
        }

        public bool TryGetWagonResourceByVirtualByte(byte virtualByte, out ResourceId wagonId)
        {
            lock (_sync)
            {
                return _virtualByteToWagonResource.TryGetValue(virtualByte, out wagonId);
            }
        }

        public bool TryGetVirtualModuleByte(ResourceId moduleId, out byte virtualByte)
        {
            lock (_sync)
            {
                return _moduleResourceToVirtualByte.TryGetValue(moduleId, out virtualByte);
            }
        }

        public bool TryGetModuleResourceByVirtualByte(byte virtualByte, out ResourceId moduleId)
        {
            lock (_sync)
            {
                return _virtualByteToModuleResource.TryGetValue(virtualByte, out moduleId);
            }
        }

        public void ResetToDefaults()
        {
            Action notify;
            lock (_sync)
            {
                if (!_initialized) return;
                ResetToDefaultsUnsafe();
                notify = MappingChanged;
            }
            notify?.Invoke();
        }

        public bool TryGetEntityNetId(ResourceId id, out ushort netId)
        {
            lock (_sync)
            {
                return _activeResourceToEntityId.TryGetValue(id, out netId);
            }
        }

        public bool TryGetEntityResourceId(ushort netId, out ResourceId id)
        {
            lock (_sync)
            {
                return _activeEntityIdToResource.TryGetValue(netId, out id);
            }
        }

        public bool TryGetBiomeId(ResourceId id, out int biomeId)
        {
            lock (_sync)
            {
                return _activeResourceToBiomeId.TryGetValue(id, out biomeId);
            }
        }

        public IReadOnlyDictionary<ushort, ResourceId> SnapshotEntityIdToResource()
        {
            lock (_sync)
            {
                return new ReadOnlyDictionary<ushort, ResourceId>(new Dictionary<ushort, ResourceId>(_activeEntityIdToResource));
            }
        }

        public IReadOnlyDictionary<ResourceId, ushort> SnapshotResourceToEntityId()
        {
            lock (_sync)
            {
                return new ReadOnlyDictionary<ResourceId, ushort>(new Dictionary<ResourceId, ushort>(_activeResourceToEntityId));
            }
        }

        public IReadOnlyDictionary<int, ResourceId> SnapshotBiomeIdToResource()
        {
            lock (_sync)
            {
                return new ReadOnlyDictionary<int, ResourceId>(new Dictionary<int, ResourceId>(_activeBiomeIdToResource));
            }
        }

        public IReadOnlyDictionary<ResourceId, int> SnapshotResourceToBiomeId()
        {
            lock (_sync)
            {
                return new ReadOnlyDictionary<ResourceId, int>(new Dictionary<ResourceId, int>(_activeResourceToBiomeId));
            }
        }

        public void SnapshotResourceMappings(
            out Dictionary<ResourceId, ushort> entities,
            out Dictionary<ResourceId, int> biomes)
        {
            lock (_sync)
            {
                entities = new Dictionary<ResourceId, ushort>(_activeResourceToEntityId);
                biomes = new Dictionary<ResourceId, int>(_activeResourceToBiomeId);
            }
        }

        public void SnapshotIdMappings(
            out Dictionary<ushort, ResourceId> entities,
            out Dictionary<int, ResourceId> biomes)
        {
            lock (_sync)
            {
                entities = new Dictionary<ushort, ResourceId>(_activeEntityIdToResource);
                biomes = new Dictionary<int, ResourceId>(_activeBiomeIdToResource);
            }
        }

        public bool ApplyHostSync(
            IReadOnlyDictionary<ResourceId, ushort> hostEntities,
            IReadOnlyDictionary<ResourceId, int> hostBiomes,
            out string errorReason)
        {
            errorReason = null;
            Action notify;
            lock (_sync)
            {
                EnsureInitialized();

                if (hostEntities == null || hostEntities.Count != _canonicalEntities.Count)
                {
                    errorReason = "Host entity registry count (" + (hostEntities != null ? hostEntities.Count : 0) +
                                  ") does not match local count (" + _canonicalEntities.Count + ").";
                    return false;
                }

                var newResToEnt = new Dictionary<ResourceId, ushort>(hostEntities.Count);
                var newEntToRes = new Dictionary<ushort, ResourceId>(hostEntities.Count);
                foreach (KeyValuePair<ResourceId, ushort> kvp in hostEntities)
                {
                    if (!_descriptorById.ContainsKey(kvp.Key))
                    {
                        errorReason = "Host registered unknown entity '" + kvp.Key + "'.";
                        return false;
                    }
                    if (kvp.Value < MinCustomEntityNetId)
                    {
                        errorReason = "Host assigned reserved vanilla entity ID " + kvp.Value + " (< " + MinCustomEntityNetId + ") to '" + kvp.Key + "'.";
                        return false;
                    }
                    if (newEntToRes.ContainsKey(kvp.Value))
                    {
                        errorReason = "Host assigned duplicate ushort ID " + kvp.Value + ".";
                        return false;
                    }
                    newResToEnt[kvp.Key] = kvp.Value;
                    newEntToRes[kvp.Value] = kvp.Key;
                }

                if (hostBiomes == null || hostBiomes.Count != _canonicalBiomes.Count)
                {
                    errorReason = "Host biome registry count (" + (hostBiomes != null ? hostBiomes.Count : 0) +
                                  ") does not match local count (" + _canonicalBiomes.Count + ").";
                    return false;
                }

                var newResToBiome = new Dictionary<ResourceId, int>(hostBiomes.Count);
                var newBiomeToRes = new Dictionary<int, ResourceId>(hostBiomes.Count);
                foreach (KeyValuePair<ResourceId, int> kvp in hostBiomes)
                {
                    if (!_biomeSet.Contains(kvp.Key))
                    {
                        errorReason = "Host registered unknown biome '" + kvp.Key + "'.";
                        return false;
                    }
                    if (kvp.Value < MinCustomBiomeId)
                    {
                        errorReason = "Host assigned reserved vanilla biome ID " + kvp.Value + " (< " + MinCustomBiomeId + ") to '" + kvp.Key + "'.";
                        return false;
                    }
                    if (newBiomeToRes.ContainsKey(kvp.Value))
                    {
                        errorReason = "Host assigned duplicate biome ID " + kvp.Value + ".";
                        return false;
                    }
                    newResToBiome[kvp.Key] = kvp.Value;
                    newBiomeToRes[kvp.Value] = kvp.Key;
                }

                _activeResourceToEntityId = newResToEnt;
                _activeEntityIdToResource = newEntToRes;
                _activeResourceToBiomeId = newResToBiome;
                _activeBiomeIdToResource = newBiomeToRes;
                notify = MappingChanged;
            }

            notify?.Invoke();
            return true;
        }

        public bool ApplySaveSidecar(
            SaveSidecarMetadata sidecar,
            IReadOnlyList<ModMetadata> activeMods,
            out string errorReason,
            out List<string> missingMods)
        {
            errorReason = null;
            missingMods = new List<string>();

            if (sidecar == null)
            {
                errorReason = "Save sidecar metadata is null.";
                return false;
            }

            Action notify;
            lock (_sync)
            {
                EnsureInitialized();

                var activeModIds = new HashSet<string>(StringComparer.Ordinal);
                if (activeMods != null)
                {
                    for (int i = 0; i < activeMods.Count; i++)
                    {
                        if (activeMods[i] != null)
                        {
                            activeModIds.Add(activeMods[i].Id);
                        }
                    }
                }

                if (sidecar.Mods != null)
                {
                    for (int i = 0; i < sidecar.Mods.Count; i++)
                    {
                        SaveSidecarModEntry req = sidecar.Mods[i];
                        if (req != null && !string.IsNullOrWhiteSpace(req.Id) && !activeModIds.Contains(req.Id))
                        {
                            missingMods.Add(req.Id + "@" + (req.Version ?? "*"));
                        }
                    }
                }

                if (missingMods.Count > 0)
                {
                    errorReason = "Missing required mod(s) for save file: " + string.Join(", ", missingMods);
                    return false;
                }

                var newResToEnt = new Dictionary<ResourceId, ushort>(_canonicalEntities.Count);
                var newEntToRes = new Dictionary<ushort, ResourceId>(_canonicalEntities.Count);
                int maxSavedUshort = MinCustomEntityNetId - 1;

                if (sidecar.EntityTypeMap != null)
                {
                    foreach (KeyValuePair<string, string> kvp in sidecar.EntityTypeMap)
                {
                    if (!ushort.TryParse(kvp.Key, NumberStyles.None, CultureInfo.InvariantCulture, out ushort savedId) ||
                        savedId < MinCustomEntityNetId)
                    {
                        errorReason = "Invalid entity ushort ID '" + kvp.Key + "' in save sidecar.";
                        return false;
                    }

                    if (!ResourceId.TryParse(kvp.Value, out ResourceId resId) || !_descriptorById.ContainsKey(resId))
                    {
                        missingMods.Add(kvp.Value ?? "<invalid>");
                        errorReason = "Saved entity type '" + kvp.Value + "' (ID " + savedId + ") is not registered by any active mod.";
                        return false;
                    }

                    if (newEntToRes.ContainsKey(savedId) || newResToEnt.ContainsKey(resId))
                    {
                        errorReason = "Duplicate entity ID or ResourceId in save sidecar ('" + kvp.Key + "' -> '" + kvp.Value + "').";
                        return false;
                    }

                    newResToEnt[resId] = savedId;
                    newEntToRes[savedId] = resId;
                    if (savedId > maxSavedUshort)
                    {
                        maxSavedUshort = savedId;
                    }
                }
                }

                // Allocate maxSavedUshort + 1 onwards for newly installed mod entities
                int nextEntityId = Math.Max(MinCustomEntityNetId, maxSavedUshort + 1);
                for (int i = 0; i < _canonicalEntities.Count; i++)
                {
                    ResourceId resId = _canonicalEntities[i].Id;
                    if (newResToEnt.ContainsKey(resId))
                    {
                        continue;
                    }

                    while (nextEntityId <= MaxCustomEntityNetId && newEntToRes.ContainsKey((ushort)nextEntityId))
                    {
                        nextEntityId++;
                    }

                    if (nextEntityId > MaxCustomEntityNetId)
                    {
                        // Wrap scan from MinCustomEntityNetId for gaps if saved IDs reached 65535
                        int gap = MinCustomEntityNetId;
                        while (gap <= MaxCustomEntityNetId && newEntToRes.ContainsKey((ushort)gap))
                        {
                            gap++;
                        }
                        if (gap > MaxCustomEntityNetId)
                        {
                            errorReason = "Exhausted ushort entity ID space while rebinding save sidecar.";
                            return false;
                        }
                        nextEntityId = gap;
                    }

                    ushort assigned = (ushort)nextEntityId++;
                    newResToEnt[resId] = assigned;
                    newEntToRes[assigned] = resId;
                }

                var newResToBiome = new Dictionary<ResourceId, int>(_canonicalBiomes.Count);
                var newBiomeToRes = new Dictionary<int, ResourceId>(_canonicalBiomes.Count);
                int maxSavedBiomeId = MinCustomBiomeId - 1;

                if (sidecar.BiomeIdMap != null)
                {
                    foreach (KeyValuePair<string, string> kvp in sidecar.BiomeIdMap)
                    {
                        if (!int.TryParse(kvp.Key, NumberStyles.None, CultureInfo.InvariantCulture, out int savedBiomeId) ||
                            savedBiomeId < MinCustomBiomeId)
                        {
                            errorReason = "Invalid biome ID '" + kvp.Key + "' in save sidecar.";
                            return false;
                        }

                        if (!ResourceId.TryParse(kvp.Value, out ResourceId resId) || !_biomeSet.Contains(resId))
                        {
                            missingMods.Add(kvp.Value ?? "<invalid>");
                            errorReason = "Saved biome '" + kvp.Value + "' (ID " + savedBiomeId + ") is not registered by any active mod.";
                            return false;
                        }

                        if (newBiomeToRes.ContainsKey(savedBiomeId) || newResToBiome.ContainsKey(resId))
                        {
                            errorReason = "Duplicate biome ID or ResourceId in save sidecar ('" + kvp.Key + "' -> '" + kvp.Value + "').";
                            return false;
                        }

                        newResToBiome[resId] = savedBiomeId;
                        newBiomeToRes[savedBiomeId] = resId;
                        if (savedBiomeId > maxSavedBiomeId)
                        {
                            maxSavedBiomeId = savedBiomeId;
                        }
                    }
                }

                int nextBiomeId = Math.Max(MinCustomBiomeId, maxSavedBiomeId + 1);
                for (int i = 0; i < _canonicalBiomes.Count; i++)
                {
                    ResourceId resId = _canonicalBiomes[i];
                    if (newResToBiome.ContainsKey(resId))
                    {
                        continue;
                    }

                    while (newBiomeToRes.ContainsKey(nextBiomeId))
                    {
                        nextBiomeId++;
                    }

                    int assigned = nextBiomeId++;
                    newResToBiome[resId] = assigned;
                    newBiomeToRes[assigned] = resId;
                }

                _activeResourceToEntityId = newResToEnt;
                _activeEntityIdToResource = newEntToRes;
                _activeResourceToBiomeId = newResToBiome;
                _activeBiomeIdToResource = newBiomeToRes;
                notify = MappingChanged;
            }

            notify?.Invoke();
            return true;
        }

        private void CollectEntities<TDef>(
            IReadOnlyCollection<KeyValuePair<ResourceId, TDef>> entries,
            ReplicableEntityCategory category) where TDef : class
        {
            foreach (KeyValuePair<ResourceId, TDef> kvp in entries)
            {
                if (_descriptorById.ContainsKey(kvp.Key))
                {
                    throw new InvalidOperationException(
                        "Duplicate replicable entity ResourceId '" + kvp.Key + "' across entity registries. " +
                        "Each replicable entity ResourceId must be unique across Wagons, Locomotives, Items, Entities, and Tiles.");
                }

                var desc = new ReplicableEntityDescriptor(kvp.Key, category, kvp.Value);
                _canonicalEntities.Add(desc);
                _descriptorById[kvp.Key] = desc;
            }
        }

        private void ResetToDefaultsUnsafe()
        {
            _activeResourceToEntityId = new Dictionary<ResourceId, ushort>(_defaultResourceToEntityId);
            _activeEntityIdToResource = new Dictionary<ushort, ResourceId>(_defaultEntityIdToResource);
            _activeResourceToBiomeId = new Dictionary<ResourceId, int>(_defaultResourceToBiomeId);
            _activeBiomeIdToResource = new Dictionary<int, ResourceId>(_defaultBiomeIdToResource);
        }

        private void EnsureInitialized()
        {
            if (!_initialized)
            {
                throw new InvalidOperationException("SessionIdMapping has not been initialized.");
            }
        }
    }
}
