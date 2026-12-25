using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Microsoft.Xna.Framework;
using OnRailed.Api;
using OnRailed.Api.Content;

namespace OnRailed.Mods.TimeRewindWagon
{
    internal struct PlayerStateSnapshot
    {
        public int EntityId;
        public Vector3 Position;
        public float RotZ;
        public bool IsBot;
    }

    /// <summary>
    /// Universal 15-second L.Lq delta ring buffer & exact reverse-playback engine reusing Unrailed's native
    /// j.jF / L.Lq / n.na / j.jc synchronization machinery (identical serialization layer to Save/Replay/Multiplayer).
    /// </summary>
    internal sealed class LqTimelineRecorder
    {
        private sealed class TrackedEntityState
        {
            public int EntityId;
            public ushort TypeId;
            public bool IsProtected;
            public bool SkipAllLq;
            public bool AliveNow;
            public bool AliveAtCursor;
            public int SlotCount;
            public byte[][] LastSlots;
            public byte[][] CursorSlots;
        }

        private struct SlotDelta
        {
            public int EntityId;
            public byte SlotIndex;
            public byte[] OldBytes;
            public byte[] NewBytes;
        }

        private struct DestroyedEntityRecord
        {
            public int EntityId;
            public ushort TypeId;
            public byte[][] PreDeathSlots;
        }

        private struct WagonDebrisSnapshot
        {
            public int WagonEntityId;
            public DebrisParticleFrame[] Particles;
        }

        private sealed class TimelineTick
        {
            public float Clock;
            public List<int> CreatedEntityIds;
            public List<DestroyedEntityRecord> DestroyedEntities;
            public List<SlotDelta> SlotDeltas;
            public List<WagonDebrisSnapshot> WagonDebris;
            public float TrainProgress;
            public List<PlayerStateSnapshot> Players;
        }

        private const float SampleIntervalSeconds = 1f / 15f; // 15 Hz
        private const int MaxSlotsPerEntity = 32;

        private readonly GameReflectionBridge _bridge;
        private readonly LqRuntimeBridge _lq;
        private readonly IModLogger _logger;

        private readonly Dictionary<int, TrackedEntityState> _tracked = new Dictionary<int, TrackedEntityState>(2048);
        private readonly List<TimelineTick> _ticks = new List<TimelineTick>(960);
        private readonly HashSet<int> _dirtyEntityIds = new HashSet<int>();
        private readonly List<int> _pendingCreates = new List<int>(32);
        private readonly HashSet<int> _pendingCreateSet = new HashSet<int>();
        private readonly List<DestroyedEntityRecord> _pendingDestroys = new List<DestroyedEntityRecord>(32);
        private readonly HashSet<int> _pendingDestroySet = new HashSet<int>();

        // Scratch buffers to eliminate per-slot GC allocations during normal recording & rewind
        private readonly LqSlotKey[] _scratchKeys = new LqSlotKey[MaxSlotsPerEntity];
        private readonly MemoryStream _writeMs = new MemoryStream(1024);
        private readonly BinaryWriter _writeBw;
        private readonly byte[] _floatInterpBuf = new byte[4];
        private readonly HashSet<int> _scratchParentChangedIds = new HashSet<int>();
        private readonly HashSet<long> _scratchAppliedSlots = new HashSet<long>();
        private readonly List<DestroyedEntityRecord> _scratchStepRecreated = new List<DestroyedEntityRecord>(16);
        private readonly List<object> _scratchRecreatedObjs = new List<object>(16);
        private readonly Dictionary<int, int> _scratchChangedMap = new Dictionary<int, int>(64);
        private readonly List<int> _scratchToPrune = new List<int>(64);
        private readonly List<long> _lastInterpolatedSlots = new List<long>(64);
        private readonly HashSet<int> _scratchRecreatedIdSet = new HashSet<int>();

        private object _activeEntityManager;
        private bool _baselineCaptured;
        private bool _ixHookObserved;
        private bool _isFrozen;
        private int _fallbackTileScanCounter;
        private float _clock;
        private float _sampleAccum;
        private float _minSafeTrainProgress;

        // Rewind playback state
        private bool _isRewinding;
        private bool _needInitialSnapFromFreeze;
        private float _rewindStartClock;
        private float _rewindSpanSeconds;
        private float _trainRewindSpanSeconds;
        private int _rewindTickCursor;
        private int _trainRewindTickCursor;

        // Rewind diagnostic counters (logged once at EndRewind for instant verification)
        private int _dbgCreatedUndone;
        private int _dbgDestroyedRecreated;
        private int _dbgDiscreteEntities;
        private int _dbgDiscreteSlots;
        private int _dbgInterpSlots;
        private int _dbgSlotErrors;
        private string _dbgFirstSlotError;
        private string _dbgStartPlayers;

        public bool IsApplyingRewind => _isRewinding;
        public bool IsFrozen
        {
            get => _isFrozen;
            set => _isFrozen = value;
        }
        public bool HasHistory => _ticks.Count >= 2;
        public float RecordedSpanSeconds => _ticks.Count >= 2 ? Math.Max(0f, _ticks[_ticks.Count - 1].Clock - _ticks[0].Clock) : 0f;
        public float CurrentClock => _clock;
        public float MinSafeTrainProgress => _minSafeTrainProgress;

        public LqTimelineRecorder(GameReflectionBridge bridge, LqRuntimeBridge lqBridge, IModLogger logger)
        {
            _bridge = bridge;
            _lq = lqBridge;
            _logger = logger;
            _writeBw = new BinaryWriter(_writeMs, Encoding.UTF8, leaveOpen: true);
        }

        public void Clear()
        {
            _tracked.Clear();
            _ticks.Clear();
            _dirtyEntityIds.Clear();
            _pendingCreates.Clear();
            _pendingCreateSet.Clear();
            _pendingDestroys.Clear();
            _pendingDestroySet.Clear();
            _activeEntityManager = null;
            _baselineCaptured = false;
            _isFrozen = false;
            _clock = 0f;
            _sampleAccum = 0f;
            _minSafeTrainProgress = 0f;
            _isRewinding = false;
            _needInitialSnapFromFreeze = false;
            _rewindTickCursor = -1;
            _lastInterpolatedSlots.Clear();
        }

        // ---- Event-Driven Native Hooks (Called by TimeRewindController Harmony Patches) ----

        public void OnEntityTimelineDirty(object ixInstance)
        {
            if (_isRewinding || _isFrozen || !_baselineCaptured || !_lq.IsReady) return;
            object ent = _lq.GetTimelineEntity(ixInstance);
            if (ent == null) return;
            _ixHookObserved = true;
            int id = _lq.GetEntityId(ent);
            if (id > 0) _dirtyEntityIds.Add(id);
        }

        public void OnEntityAdded(object entityManager, object entity)
        {
            if (_isRewinding || _isFrozen || !_baselineCaptured || !_lq.IsReady || entity == null) return;
            if (_activeEntityManager != null && !ReferenceEquals(entityManager, _activeEntityManager)) return;
            if (!_lq.IsSyncedEntity(entity) || _lq.ShouldSkipAllLq(entity)) return;
            if (!_lq.TryGetTypeId(entity.GetType(), out ushort typeId)) return;

            int id = _lq.GetEntityId(entity);
            if (id <= 0) return;

            if (_pendingDestroySet.Remove(id))
            {
                // Entity ID reused immediately within same tick (rare) -> drop pending destroy
                for (int i = _pendingDestroys.Count - 1; i >= 0; i--)
                {
                    if (_pendingDestroys[i].EntityId == id) _pendingDestroys.RemoveAt(i);
                }
            }

            if (_pendingCreateSet.Add(id))
            {
                _pendingCreates.Add(id);
            }
            _dirtyEntityIds.Add(id);

            if (!_tracked.TryGetValue(id, out TrackedEntityState state))
            {
                state = new TrackedEntityState
                {
                    EntityId = id,
                    TypeId = typeId,
                    IsProtected = _lq.IsProtectedEntity(entity),
                    SkipAllLq = _lq.ShouldSkipAllLq(entity),
                    AliveNow = true
                };
                _tracked[id] = state;
            }
            else
            {
                state.TypeId = typeId;
                state.AliveNow = true;
            }
        }

        public void OnEntityRemoving(object entityManager, int entityId)
        {
            if (_isRewinding || _isFrozen || !_baselineCaptured || !_lq.IsReady || entityId <= 0) return;
            if (_activeEntityManager != null && !ReferenceEquals(entityManager, _activeEntityManager)) return;

            // If created and destroyed inside the exact same 67ms tick, cancel both out!
            if (_pendingCreateSet.Remove(entityId))
            {
                _pendingCreates.Remove(entityId);
                _tracked.Remove(entityId);
                return;
            }

            if (!_pendingDestroySet.Add(entityId)) return;

            object entity = _lq.TryGetEntity(entityManager, entityId);
            if (_tracked.TryGetValue(entityId, out TrackedEntityState state))
            {
                if (state.IsProtected || state.SkipAllLq)
                {
                    _pendingDestroySet.Remove(entityId);
                    return;
                }

                // Prefer exact pre-tick healthy LastSlots (captured before the killing blow mutated fields);
                // fallback to live capture right before m() runs if LastSlots hasn't been populated yet.
                byte[][] preDeath = state.LastSlots;
                if (preDeath == null && entity != null)
                {
                    preDeath = CaptureAllSlotsAlloc(entity, out _);
                }
                state.AliveNow = false;
                if (preDeath != null)
                {
                    _pendingDestroys.Add(new DestroyedEntityRecord
                    {
                        EntityId = entityId,
                        TypeId = state.TypeId,
                        PreDeathSlots = preDeath
                    });
                }
            }
            else if (entity != null && _lq.IsSyncedEntity(entity) && !_lq.IsProtectedEntity(entity) &&
                     !_lq.ShouldSkipAllLq(entity) && _lq.TryGetTypeId(entity.GetType(), out ushort typeId))
            {
                byte[][] preDeath = CaptureAllSlotsAlloc(entity, out _);
                if (preDeath != null)
                {
                    _pendingDestroys.Add(new DestroyedEntityRecord
                    {
                        EntityId = entityId,
                        TypeId = typeId,
                        PreDeathSlots = preDeath
                    });
                }
            }
        }

        // ---- 15Hz Recording ----

        public void TickRecord(float dt, float maxHistorySeconds, object anchorEntity, ITrain train)
        {
            if (_isRewinding || _isFrozen || !_lq.IsReady) return;

            object em = ResolveActiveEntityManager(anchorEntity);
            if (em == null) return;

            if (!ReferenceEquals(em, _activeEntityManager))
            {
                // Entered a new world / session -> reset cleanly
                Clear();
                _activeEntityManager = em;
            }

            if (!_baselineCaptured)
            {
                CaptureInitialBaseline(em);
                _baselineCaptured = true;
                object primaryTrain = _bridge.GetPrimaryTrain();
                float curProg = _bridge.GetTrainProgress(primaryTrain);
                _minSafeTrainProgress = Math.Max(_bridge.GetMinSafeTrainProgress(primaryTrain), curProg);
                RecordTickSample(em, maxHistorySeconds);
                return;
            }

            _clock += dt;
            _sampleAccum += dt;
            if (_sampleAccum < SampleIntervalSeconds) return;
            _sampleAccum = 0f;

            RecordTickSample(em, maxHistorySeconds);
        }

        private object ResolveActiveEntityManager(object anchorEntity)
        {
            if (anchorEntity != null)
            {
                object em = _lq.GetEntityManagerFromEntity(anchorEntity);
                if (em != null) return em;
            }
            object primaryTrain = _bridge.GetPrimaryTrain();
            if (primaryTrain != null)
            {
                object em = _lq.GetEntityManagerFromEntity(primaryTrain);
                if (em != null) return em;
            }
            if (_bridge.LastTrainSystem != null)
            {
                object em = _lq.GetEntityManagerFromEntity(_bridge.LastTrainSystem);
                if (em != null) return em;
            }
            return _activeEntityManager;
        }

        private void CaptureInitialBaseline(object em)
        {
            IEnumerable all = _lq.EnumerateAllEntities(em);
            if (all == null) return;

            int captured = 0;
            foreach (object entity in all)
            {
                if (entity == null || _lq.IsDisposed(entity) || !_lq.IsSyncedEntity(entity)) continue;
                if (_lq.ShouldSkipAllLq(entity)) continue;
                if (!_lq.TryGetTypeId(entity.GetType(), out ushort typeId)) continue;

                int id = _lq.GetEntityId(entity);
                if (id <= 0) continue;

                byte[][] slots = CaptureAllSlotsAlloc(entity, out int slotCount);
                _tracked[id] = new TrackedEntityState
                {
                    EntityId = id,
                    TypeId = typeId,
                    IsProtected = _lq.IsProtectedEntity(entity),
                    SkipAllLq = false,
                    AliveNow = true,
                    SlotCount = slotCount,
                    LastSlots = slots
                };
                captured++;
            }

            _logger?.Info("LqTimelineRecorder: Captured initial L.Lq baseline for " + captured + " synced entity(s).");
        }

        private void RecordTickSample(object em, float maxHistorySeconds)
        {
            var tick = new TimelineTick
            {
                Clock = _clock,
                TrainProgress = _bridge.GetTrainProgress(_bridge.GetPrimaryTrain()),
                Players = CapturePlayerPoses(),
                WagonDebris = CaptureActiveWagonDebris()
            };

            // 1. Drain pending creations & destructions
            if (_pendingCreates.Count > 0)
            {
                tick.CreatedEntityIds = new List<int>(_pendingCreates);
                _pendingCreates.Clear();
                _pendingCreateSet.Clear();
            }

            if (_pendingDestroys.Count > 0)
            {
                tick.DestroyedEntities = new List<DestroyedEntityRecord>(_pendingDestroys);
                _pendingDestroys.Clear();
                _pendingDestroySet.Clear();
            }

            // 2. Always include dynamic non-tile entities (~100-250 entities) + any IX-dirty tiles (or periodic tile scan if IX absent e.g. Tutorial)
            _fallbackTileScanCounter++;
            bool scanTilesFallback = !_ixHookObserved && (_fallbackTileScanCounter % 3 == 0);

            IEnumerable all = _lq.EnumerateAllEntities(em);
            if (all != null)
            {
                foreach (object entity in all)
                {
                    if (entity == null || _lq.IsDisposed(entity)) continue;
                    int id = _lq.GetEntityId(entity);
                    if (id <= 0) continue;

                    bool isTile = _lq.IsTileCell(entity);
                    if (isTile && !scanTilesFallback && !_dirtyEntityIds.Contains(id)) continue;

                    if (!_lq.IsSyncedEntity(entity) || _lq.ShouldSkipAllLq(entity)) continue;

                    if (!_tracked.TryGetValue(id, out TrackedEntityState state))
                    {
                        if (!_lq.TryGetTypeId(entity.GetType(), out ushort typeId)) continue;
                        // Discovered an entity created without firing hook (e.g. spawned before hook registered)
                        byte[][] initial = CaptureAllSlotsAlloc(entity, out int sc);
                        state = new TrackedEntityState
                        {
                            EntityId = id,
                            TypeId = typeId,
                            IsProtected = _lq.IsProtectedEntity(entity),
                            SkipAllLq = false,
                            AliveNow = true,
                            SlotCount = sc,
                            LastSlots = initial
                        };
                        _tracked[id] = state;
                        if (!state.IsProtected)
                        {
                            if (tick.CreatedEntityIds == null) tick.CreatedEntityIds = new List<int>(4);
                            if (!tick.CreatedEntityIds.Contains(id)) tick.CreatedEntityIds.Add(id);
                        }
                        continue;
                    }

                    if (!state.AliveNow) continue;

                    if (state.LastSlots == null)
                    {
                        // Newly created entity settling its initial fields in its birth tick
                        state.LastSlots = CaptureAllSlotsAlloc(entity, out int sc);
                        state.SlotCount = sc;
                        continue;
                    }

                    DiffEntitySlots(entity, state, tick);
                }
            }

            _dirtyEntityIds.Clear();
            _ticks.Add(tick);

            // 3. Prune ticks older than maxHistorySeconds + 1.0s buffer
            float cutoff = _clock - (maxHistorySeconds + 1.0f);
            int removeCount = 0;
            while (removeCount < _ticks.Count - 2 && _ticks[removeCount].Clock < cutoff)
            {
                removeCount++;
            }

            if (removeCount > 0)
            {
                _scratchToPrune.Clear();
                for (int i = 0; i < removeCount; i++)
                {
                    TimelineTick old = _ticks[i];
                    if (old.DestroyedEntities != null)
                    {
                        for (int d = 0; d < old.DestroyedEntities.Count; d++)
                        {
                            int deadId = old.DestroyedEntities[d].EntityId;
                            if (_tracked.TryGetValue(deadId, out TrackedEntityState st) && !st.AliveNow)
                            {
                                _scratchToPrune.Add(deadId);
                            }
                        }
                    }
                }
                _ticks.RemoveRange(0, removeCount);
                for (int i = 0; i < _scratchToPrune.Count; i++)
                {
                    _tracked.Remove(_scratchToPrune[i]);
                }
            }
        }

        private void DiffEntitySlots(object entity, TrackedEntityState state, TimelineTick tick)
        {
            int count = _lq.CollectSlots(entity, _scratchKeys);
            if (count <= 0) return;

            if (state.LastSlots.Length != count)
            {
                Array.Resize(ref state.LastSlots, count);
                state.SlotCount = count;
            }

            LqSlotKey ownerSlot = _lq.GetEntityOwnerSlot(entity);

            for (int s = 0; s < count; s++)
            {
                LqSlotKey key = _scratchKeys[s];
                if (!key.IsValid) continue;
                // Skip DCO ownership slot (never rewind player ownership!)
                if (ownerSlot.IsValid && key.Equals(ownerSlot)) continue;

                byte[] prevBytes = state.LastSlots[s];
                if (!_lq.SlotHasValue(key))
                {
                    if (prevBytes != null)
                    {
                        RecordSlotDelta(tick, state, s, prevBytes, null);
                    }
                    continue;
                }

                int len = TrySerializeSlotToScratch(key, entity);
                if (len < 0) continue;

                if (!ScratchEqualsBytes(prevBytes, len))
                {
                    byte[] copy = new byte[len];
                    Buffer.BlockCopy(_writeMs.GetBuffer(), 0, copy, 0, len);
                    RecordSlotDelta(tick, state, s, prevBytes, copy);
                }
            }
        }

        private static void RecordSlotDelta(TimelineTick tick, TrackedEntityState state, int slotIdx, byte[] oldBytes, byte[] newBytes)
        {
            if (tick.SlotDeltas == null) tick.SlotDeltas = new List<SlotDelta>(16);
            tick.SlotDeltas.Add(new SlotDelta
            {
                EntityId = state.EntityId,
                SlotIndex = (byte)slotIdx,
                OldBytes = oldBytes,
                NewBytes = newBytes
            });
            state.LastSlots[slotIdx] = newBytes;
        }

        private byte[][] CaptureAllSlotsAlloc(object entity, out int slotCount)
        {
            slotCount = _lq.CollectSlots(entity, _scratchKeys);
            if (slotCount <= 0) return null;

            LqSlotKey ownerSlot = _lq.GetEntityOwnerSlot(entity);
            byte[][] result = new byte[slotCount][];
            for (int s = 0; s < slotCount; s++)
            {
                LqSlotKey key = _scratchKeys[s];
                if (!key.IsValid) continue;
                if (ownerSlot.IsValid && key.Equals(ownerSlot)) continue;
                if (!_lq.SlotHasValue(key)) continue;

                int len = TrySerializeSlotToScratch(key, entity);
                if (len >= 0)
                {
                    byte[] copy = new byte[len];
                    Buffer.BlockCopy(_writeMs.GetBuffer(), 0, copy, 0, len);
                    result[s] = copy;
                }
            }
            return result;
        }

        private int TrySerializeSlotToScratch(LqSlotKey key, object entity)
        {
            try
            {
                _writeMs.Position = 0;
                _writeMs.SetLength(0);
                _lq.WriteSlot(key, entity, _writeBw);
                _writeBw.Flush();
                return (int)_writeMs.Length;
            }
            catch
            {
                return -1;
            }
        }

        private bool ScratchEqualsBytes(byte[] existing, int scratchLen)
        {
            if (existing == null || existing.Length != scratchLen) return false;
            byte[] buf = _writeMs.GetBuffer();
            for (int i = 0; i < scratchLen; i++)
            {
                if (existing[i] != buf[i]) return false;
            }
            return true;
        }

        private List<WagonDebrisSnapshot> CaptureActiveWagonDebris()
        {
            object nativeTrain = _bridge.GetPrimaryTrain();
            IList carriages = _bridge.GetTrainCarriages(nativeTrain);
            if (carriages == null || carriages.Count == 0) return null;

            List<WagonDebrisSnapshot> result = null;
            for (int i = 0; i < carriages.Count; i++)
            {
                object wagon = carriages[i];
                if (wagon == null || !_bridge.IsWagonDestroyed(wagon)) continue;
                DebrisParticleFrame[] particles = _bridge.CaptureWagonDebris(wagon);
                if (particles == null) continue;
                if (result == null) result = new List<WagonDebrisSnapshot>(4);
                result.Add(new WagonDebrisSnapshot
                {
                    WagonEntityId = _bridge.GetEntityId(wagon),
                    Particles = particles
                });
            }
            return result;
        }

        private List<PlayerStateSnapshot> CapturePlayerPoses()
        {
            IList players = _bridge.GetWorldPlayers();
            if (players == null || players.Count == 0) return null;
            var list = new List<PlayerStateSnapshot>(players.Count);
            for (int i = 0; i < players.Count; i++)
            {
                object np = players[i];
                if (np == null) continue;
                list.Add(new PlayerStateSnapshot
                {
                    EntityId = _bridge.GetEntityId(np),
                    Position = _bridge.GetLocalPos(np),
                    RotZ = _bridge.GetRotationZ(np),
                    IsBot = _bridge.IsPlayerBot(np)
                });
            }
            return list;
        }

        // ---- 3x Reverse Playback Engine ----

        public void BeginRewind(float requestedWorldSeconds, float requestedTrainSeconds)
        {
            _isRewinding = true;
            _needInitialSnapFromFreeze = false;
            _isFrozen = false;
            _pendingCreates.Clear();
            _pendingCreateSet.Clear();
            _pendingDestroys.Clear();
            _pendingDestroySet.Clear();
            _dirtyEntityIds.Clear();
            _lastInterpolatedSlots.Clear();

            if (_ticks.Count == 0)
            {
                _rewindStartClock = _clock;
                _rewindSpanSeconds = 0f;
                _trainRewindSpanSeconds = 0f;
                _rewindTickCursor = -1;
                _trainRewindTickCursor = -1;
                return;
            }

            _rewindStartClock = _ticks[_ticks.Count - 1].Clock;
            object primaryTrain = _bridge.GetPrimaryTrain();
            float effectiveFloor = Math.Max(_minSafeTrainProgress, _bridge.GetMinSafeTrainProgress(primaryTrain));
            _minSafeTrainProgress = effectiveFloor;

            int minSafeTickIdx = 0;
            while (minSafeTickIdx < _ticks.Count - 1 && _ticks[minSafeTickIdx].TrainProgress < effectiveFloor - 0.01f)
            {
                minSafeTickIdx++;
            }

            float oldestClock = _ticks[minSafeTickIdx].Clock;
            float maxSafeSpan = Math.Max(0f, _rewindStartClock - oldestClock);
            float clampedWorldReq = Math.Max(0f, requestedWorldSeconds);
            float clampedTrainReq = Math.Max(clampedWorldReq, requestedTrainSeconds);
            _rewindSpanSeconds = Math.Min(clampedWorldReq, maxSafeSpan);
            _trainRewindSpanSeconds = Math.Min(clampedTrainReq, maxSafeSpan);
            _rewindTickCursor = _ticks.Count - 1;
            _trainRewindTickCursor = _ticks.Count - 1;

            // Initialize per-entity rewind cursors from exact pre-rewind LastSlots
            // (Do NOT eagerly revive derailed wagons here — let L.Lq rewind each wagon's coO & debris naturally in reverse order!)
            foreach (TrackedEntityState st in _tracked.Values)
            {
                st.AliveAtCursor = st.AliveNow;
                if (st.LastSlots != null)
                {
                    st.CursorSlots = (byte[][])st.LastSlots.Clone();
                }
                else
                {
                    st.CursorSlots = null;
                }
            }

            _dbgCreatedUndone = 0;
            _dbgDestroyedRecreated = 0;
            _dbgDiscreteEntities = 0;
            _dbgDiscreteSlots = 0;
            _dbgInterpSlots = 0;
            _dbgSlotErrors = 0;
            _dbgFirstSlotError = null;
            _dbgStartPlayers = FormatCurrentPlayersSummary();

            _logger?.Info("LqTimelineRecorder: BeginRewind worldSpan=" + _rewindSpanSeconds.ToString("F2") +
                          "s trainSpan=" + _trainRewindSpanSeconds.ToString("F2") +
                          "s across " + _ticks.Count + " L.Lq delta tick(s) (" + _tracked.Count + " tracked entities, players=" + _dbgStartPlayers + ").");
        }

        public void ApplyRewindStep(
            float progress01,
            object anchorEntity,
            out float outTrainProgress,
            List<PlayerStateSnapshot> outPlayers)
        {
            outPlayers?.Clear();
            object nativeTrain = _bridge.GetPrimaryTrain();
            outTrainProgress = _bridge.GetTrainProgress(nativeTrain);

            if (!_isRewinding || !_lq.IsReady || _ticks.Count == 0 || _rewindTickCursor < 0) return;

            object em = ResolveActiveEntityManager(anchorEntity);
            if (em == null) return;

            float targetClock = _rewindStartClock - RubiksCubeAnimator.Clamp01(progress01) * _rewindSpanSeconds;
            const double ApplyTimeMs = 0.0;

            _scratchAppliedSlots.Clear();
            _scratchStepRecreated.Clear();
            _scratchRecreatedObjs.Clear();
            _scratchRecreatedIdSet.Clear();
            _scratchChangedMap.Clear();

            // If we froze on derailment (so players may have walked around during the 10s grace window),
            // snap all live protected entities (train/wagons/players) back to the exact pre-crash frame first!
            if (_needInitialSnapFromFreeze)
            {
                _needInitialSnapFromFreeze = false;
                SnapFrozenProtectedEntities(em, ApplyTimeMs);
            }

            bool anyEntityLifecycleChanged = false;
            int prevCursor = _rewindTickCursor;

            // Step backward across every tick whose Clock > targetClock
            while (_rewindTickCursor > 0 && _ticks[_rewindTickCursor].Clock > targetClock)
            {
                TimelineTick tick = _ticks[_rewindTickCursor];
                _rewindTickCursor--;

                // 1. Undo creations (destroy entities born in this tick, detaching surviving children first!)
                if (tick.CreatedEntityIds != null && tick.CreatedEntityIds.Count > 0)
                {
                    for (int i = tick.CreatedEntityIds.Count - 1; i >= 0; i--)
                    {
                        int createdId = tick.CreatedEntityIds[i];
                        if (_tracked.TryGetValue(createdId, out TrackedEntityState st))
                        {
                            st.AliveAtCursor = false;
                            if (st.IsProtected) continue;
                        }

                        object ent = _lq.TryGetEntity(em, createdId);
                        if (ent != null && !_lq.IsDisposed(ent) && !_lq.IsProtectedEntity(ent))
                        {
                            DetachSurvivingChildren(ent);
                            _lq.DestroyEntity(ent);
                            _dbgCreatedUndone++;
                            anyEntityLifecycleChanged = true;
                        }
                    }

                    if (anyEntityLifecycleChanged)
                    {
                        _lq.FlushEntityManager(em);
                        anyEntityLifecycleChanged = false;
                    }
                }

                // 2. Undo destructions (recreate dead entities with their EXACT original DCT EntityId!)
                if (tick.DestroyedEntities != null && tick.DestroyedEntities.Count > 0)
                {
                    for (int i = tick.DestroyedEntities.Count - 1; i >= 0; i--)
                    {
                        DestroyedEntityRecord rec = tick.DestroyedEntities[i];
                        if (_lq.EntityManagerContains(em, rec.EntityId)) continue;

                        object recreated = RecreateEntitySkeleton(em, rec);
                        if (recreated != null)
                        {
                            _scratchStepRecreated.Add(rec);
                            _scratchRecreatedObjs.Add(recreated);
                            _scratchRecreatedIdSet.Add(rec.EntityId);
                            _dbgDestroyedRecreated++;
                            anyEntityLifecycleChanged = true;

                            if (!_tracked.TryGetValue(rec.EntityId, out TrackedEntityState st))
                            {
                                st = new TrackedEntityState
                                {
                                    EntityId = rec.EntityId,
                                    TypeId = rec.TypeId,
                                    IsProtected = false,
                                    SkipAllLq = false
                                };
                                _tracked[rec.EntityId] = st;
                            }
                            st.AliveAtCursor = true;
                            st.CursorSlots = rec.PreDeathSlots != null ? (byte[][])rec.PreDeathSlots.Clone() : null;
                            st.SlotCount = st.CursorSlots?.Length ?? 0;
                        }
                    }

                    if (anyEntityLifecycleChanged)
                    {
                        _lq.FlushEntityManager(em);
                        anyEntityLifecycleChanged = false;
                    }
                }

                // 3. Roll back SlotDeltas into each entity's CursorSlots (in reverse order)
                if (tick.SlotDeltas != null && tick.SlotDeltas.Count > 0)
                {
                    for (int i = tick.SlotDeltas.Count - 1; i >= 0; i--)
                    {
                        SlotDelta d = tick.SlotDeltas[i];
                        if (!_tracked.TryGetValue(d.EntityId, out TrackedEntityState st) || st.SkipAllLq) continue;
                        if (st.CursorSlots == null || d.SlotIndex >= st.CursorSlots.Length) continue;

                        st.CursorSlots[d.SlotIndex] = d.OldBytes;
                        _scratchChangedMap[d.EntityId] = 1;
                        long slotUid = ((long)d.EntityId << 8) | d.SlotIndex;
                        _scratchAppliedSlots.Add(slotUid);
                    }
                }
            }

            // If cursor crossed a tick boundary, ensure any float slots interpolated on the previous frame
            // snap cleanly to their exact CursorSlots value so nothing ever freezes mid-interpolation!
            if (_rewindTickCursor != prevCursor && _lastInterpolatedSlots.Count > 0)
            {
                for (int i = 0; i < _lastInterpolatedSlots.Count; i++)
                {
                    long uid = _lastInterpolatedSlots[i];
                    int eid = (int)(uid >> 8);
                    _scratchChangedMap[eid] = 1;
                    _scratchAppliedSlots.Add(uid);
                }
                _lastInterpolatedSlots.Clear();
            }

            // Pass 1: Populate ALL L.Lq slots on newly recreated entities (non-parent slots first, DCW parent slot last!)
            for (int i = 0; i < _scratchRecreatedObjs.Count; i++)
            {
                object ent = _scratchRecreatedObjs[i];
                DestroyedEntityRecord rec = _scratchStepRecreated[i];
                if (ent == null || _lq.IsDisposed(ent)) continue;

                byte[][] slotsToApply = (_tracked.TryGetValue(rec.EntityId, out TrackedEntityState st) && st.CursorSlots != null)
                    ? st.CursorSlots
                    : rec.PreDeathSlots;

                if (slotsToApply != null)
                {
                    ApplyAllSlotsToEntity(ent, slotsToApply, ApplyTimeMs);
                }

                // Finish native revival (exact equivalent of N.NA save-load post-step)
                _lq.SetRemoteFlag(ent, false);
                _lq.SetShadowFlag(ent, false);
                _lq.InitializeRecreatedOwnership(ent);
                _bridge.SyncRailStateAfterRewind(ent);
                RefreshResourceModelIfIntact(ent);
                MarkAllNonOwnerSlotsDirty(ent);
            }

            // Pass 2: Apply exact stepped-back L.Lq slots on modified existing entities (skip already-populated recreated ones)
            if (_scratchAppliedSlots.Count > 0)
            {
                ApplyDiscreteChangedSlots(em, ApplyTimeMs);
            }

            // Pass 3: 60 FPS smooth float interpolation & reverse debris reassembly between _ticks[_rewindTickCursor] and _ticks[_rewindTickCursor + 1]
            int nextIdx = _rewindTickCursor + 1;
            TimelineTick prevTickRef = _ticks[_rewindTickCursor];
            TimelineTick nextTickRef = (nextIdx > 0 && nextIdx < _ticks.Count) ? _ticks[nextIdx] : null;
            float interpAlpha = 0f;

            if (nextTickRef != null)
            {
                float span = nextTickRef.Clock - prevTickRef.Clock;
                interpAlpha = span > 1e-5f ? RubiksCubeAnimator.Clamp01((targetClock - prevTickRef.Clock) / span) : 0f;

                ApplySmoothFloatInterpolation(em, nextTickRef, interpAlpha, ApplyTimeMs);
                outTrainProgress = RubiksCubeAnimator.Lerp(prevTickRef.TrainProgress, nextTickRef.TrainProgress, interpAlpha);
            }
            else
            {
                outTrainProgress = prevTickRef.TrainProgress;
            }

            // Pass 4: Natural sequential wagon revival cleanup, reverse debris playback, carriage positioning & player velocity zeroing
            if (nativeTrain != null)
            {
                IList carriages = _bridge.GetTrainCarriages(nativeTrain);
                if (carriages != null)
                {
                    for (int i = 0; i < carriages.Count; i++)
                    {
                        object wagon = carriages[i];
                        if (wagon == null) continue;
                        if (!_bridge.IsWagonDestroyed(wagon))
                        {
                            // Wagon's coO has naturally rewound to false -> clear lingering cok debris & restore collision!
                            _bridge.ClearWagonDebrisAndRestoreCollision(wagon);
                        }
                        else if (prevTickRef.WagonDebris != null)
                        {
                            // Wagon is still exploded at this point in time -> smoothly fly scattered voxel debris backward!
                            int wid = _bridge.GetEntityId(wagon);
                            DebrisParticleFrame[] prevDebris = FindWagonDebris(prevTickRef.WagonDebris, wid);
                            DebrisParticleFrame[] nextDebris = FindWagonDebris(nextTickRef?.WagonDebris, wid);
                            if (prevDebris != null)
                            {
                                _bridge.ApplyWagonDebris(wagon, prevDebris, nextDebris, interpAlpha);
                            }
                        }
                    }
                }

                float liveProg = _bridge.GetTrainProgress(nativeTrain);
                float safeFloor = Math.Max(_minSafeTrainProgress, _bridge.GetMinSafeTrainProgress(nativeTrain));

                if (_trainRewindSpanSeconds > _rewindSpanSeconds + 0.01f && _trainRewindTickCursor >= 0)
                {
                    float trainTargetClock = _rewindStartClock - RubiksCubeAnimator.Clamp01(progress01) * _trainRewindSpanSeconds;
                    while (_trainRewindTickCursor > 0 && _ticks[_trainRewindTickCursor].Clock > trainTargetClock)
                    {
                        _trainRewindTickCursor--;
                    }

                    TimelineTick tPrev = _ticks[_trainRewindTickCursor];
                    int tNextIdx = _trainRewindTickCursor + 1;
                    float desiredTrainProg;
                    if (tNextIdx > 0 && tNextIdx < _ticks.Count)
                    {
                        TimelineTick tNext = _ticks[tNextIdx];
                        float tSpan = tNext.Clock - tPrev.Clock;
                        float tAlpha = tSpan > 1e-5f ? RubiksCubeAnimator.Clamp01((trainTargetClock - tPrev.Clock) / tSpan) : 0f;
                        desiredTrainProg = RubiksCubeAnimator.Lerp(tPrev.TrainProgress, tNext.TrainProgress, tAlpha);
                    }
                    else
                    {
                        desiredTrainProg = tPrev.TrainProgress;
                    }

                    if (desiredTrainProg < safeFloor) desiredTrainProg = safeFloor;
                    _bridge.SetTrainProgress(nativeTrain, desiredTrainProg, markNetworkDirty: true);
                    liveProg = desiredTrainProg;
                }
                else if (liveProg < safeFloor)
                {
                    _bridge.SetTrainProgress(nativeTrain, safeFloor, markNetworkDirty: true);
                    liveProg = safeFloor;
                }
                else
                {
                    _bridge.RepositionTrainCarriages(nativeTrain);
                }
                outTrainProgress = liveProg;
            }

            IList livePlayers = _bridge.GetWorldPlayers();
            if (livePlayers != null)
            {
                for (int i = 0; i < livePlayers.Count; i++)
                {
                    object np = livePlayers[i];
                    if (np == null) continue;
                    _bridge.StopPhysicsMotion(np);
                    if (outPlayers != null)
                    {
                        outPlayers.Add(new PlayerStateSnapshot
                        {
                            EntityId = _bridge.GetEntityId(np),
                            Position = _bridge.GetLocalPos(np),
                            RotZ = _bridge.GetRotationZ(np),
                            IsBot = _bridge.IsPlayerBot(np)
                        });
                    }
                }
            }
        }

        public void EndRewind()
        {
            if (!_isRewinding) return;

            // Truncate undone future ticks so future recording continues cleanly from the new present!
            if (_rewindTickCursor >= 0 && _rewindTickCursor + 1 < _ticks.Count)
            {
                _ticks.RemoveRange(_rewindTickCursor + 1, _ticks.Count - (_rewindTickCursor + 1));
            }

            if (_ticks.Count > 0)
            {
                _clock = _ticks[_ticks.Count - 1].Clock;
            }

            // Commit cursor state as the new LastSlots / AliveNow
            _scratchToPrune.Clear();
            foreach (KeyValuePair<int, TrackedEntityState> kvp in _tracked)
            {
                TrackedEntityState st = kvp.Value;
                st.AliveNow = st.AliveAtCursor;
                if (st.CursorSlots != null)
                {
                    st.LastSlots = st.CursorSlots;
                    st.CursorSlots = null;
                }
                if (!st.AliveNow && !st.IsProtected)
                {
                    // Check if dead entity wasn't alive in any remaining tick -> safe to prune later
                }
            }

            _sampleAccum = 0f;
            _dirtyEntityIds.Clear();
            _pendingCreates.Clear();
            _pendingCreateSet.Clear();
            _pendingDestroys.Clear();
            _pendingDestroySet.Clear();
            _isRewinding = false;
            _rewindTickCursor = -1;
            _trainRewindTickCursor = -1;

            ReviveTrainIfCrashed();
            object nativeTrain = _bridge.GetPrimaryTrain();
            if (nativeTrain != null)
            {
                _bridge.RepositionTrainCarriages(nativeTrain);
            }

            _logger?.Info("LqTimelineRecorder: EndRewind committed new present at clock=" + _clock.ToString("F2") +
                          "s (" + _ticks.Count + " history ticks retained; undoneCreated=" + _dbgCreatedUndone +
                          ", recreatedDestroyed=" + _dbgDestroyedRecreated +
                          ", discreteEnts=" + _dbgDiscreteEntities +
                          ", discreteSlots=" + _dbgDiscreteSlots +
                          ", interpSlots=" + _dbgInterpSlots +
                          ", slotErrors=" + _dbgSlotErrors +
                          ", players=" + FormatCurrentPlayersSummary() + ").");
            if (_dbgFirstSlotError != null)
            {
                _logger?.Warn("LqTimelineRecorder: First slot error during rewind: " + _dbgFirstSlotError);
            }
        }

        // ---- Entity Recreation & L.Lq Application Helpers ----

        private object RecreateEntitySkeleton(object em, DestroyedEntityRecord rec)
        {
            try
            {
                object entity = _lq.CreateEntityByTypeId(rec.TypeId);
                if (entity == null) return null;

                _lq.SetEntityId(entity, rec.EntityId);
                _lq.SetRemoteFlag(entity, true);
                _lq.SetShadowFlag(entity, true); // Suppress live gameplay side-effects during initial L.Lq population
                _lq.EnsureSyncInitialized(entity);
                _lq.AddEntityToManager(em, entity, spawnChildren: false);
                return entity;
            }
            catch (Exception ex)
            {
                _logger?.Warn("LqTimelineRecorder: Failed recreating entity id=" + rec.EntityId + " typeId=" + rec.TypeId + ": " + ex.Message);
                return null;
            }
        }

        private void DetachSurvivingChildren(object entity)
        {
            // M.Mc::m() cascades F(false) to all children in DCw!
            // Detach children before destroying an undone-created entity so pre-existing tools/items resting on it are NEVER deleted!
            IList children = _bridge.GetChildren(entity);
            if (children == null || children.Count == 0) return;

            var snapshot = new object[children.Count];
            for (int i = 0; i < children.Count; i++) snapshot[i] = children[i];
            for (int i = 0; i < snapshot.Length; i++)
            {
                if (snapshot[i] != null)
                {
                    _bridge.SetParent(snapshot[i], null);
                }
            }
        }

        private void SnapFrozenProtectedEntities(object em, double timeMs)
        {
            foreach (TrackedEntityState st in _tracked.Values)
            {
                if (!st.IsProtected || st.SkipAllLq || !st.AliveAtCursor || st.CursorSlots == null) continue;
                object ent = _lq.TryGetEntity(em, st.EntityId);
                if (ent == null || _lq.IsDisposed(ent) || _lq.IsTileCell(ent)) continue;
                ApplyAllSlotsToEntity(ent, st.CursorSlots, timeMs);
            }
        }

        private void ApplyAllSlotsToEntity(object entity, byte[][] slots, double timeMs)
        {
            int count = _lq.CollectSlots(entity, _scratchKeys);
            if (count <= 0) return;

            LqSlotKey ownerSlot = _lq.GetEntityOwnerSlot(entity);
            LqSlotKey parentSlot = _lq.GetSpatialParentSlot(entity);
            int deferredParentIdx = -1;

            bool prevBef = _lq.GetShadowFlag(entity);
            _lq.SetShadowFlag(entity, true);
            try
            {
                int limit = Math.Min(count, slots.Length);
                for (int s = 0; s < limit; s++)
                {
                    LqSlotKey key = _scratchKeys[s];
                    if (!key.IsValid || slots[s] == null) continue;
                    if (ownerSlot.IsValid && key.Equals(ownerSlot)) continue;
                    if (parentSlot.IsValid && key.Equals(parentSlot))
                    {
                        deferredParentIdx = s;
                        continue;
                    }

                    ApplySlotBytesSafe(key, entity, slots[s], timeMs);
                }

                if (deferredParentIdx >= 0 && slots[deferredParentIdx] != null)
                {
                    ApplySlotBytesSafe(_scratchKeys[deferredParentIdx], entity, slots[deferredParentIdx], timeMs);
                }
            }
            finally
            {
                _lq.SetShadowFlag(entity, prevBef);
            }
        }

        private void ApplyDiscreteChangedSlots(object em, double timeMs)
        {
            foreach (int entityId in _scratchChangedMap.Keys)
            {
                if (_scratchRecreatedIdSet.Contains(entityId)) continue;
                if (!_tracked.TryGetValue(entityId, out TrackedEntityState st) || !st.AliveAtCursor || st.CursorSlots == null)
                    continue;

                object ent = _lq.TryGetEntity(em, entityId);
                if (ent == null || _lq.IsDisposed(ent)) continue;

                int count = _lq.CollectSlots(ent, _scratchKeys);
                if (count <= 0) continue;

                LqSlotKey ownerSlot = _lq.GetEntityOwnerSlot(ent);
                LqSlotKey parentSlot = _lq.GetSpatialParentSlot(ent);
                int deferredParentIdx = -1;
                _dbgDiscreteEntities++;

                // Temporarily enable shadow mode (BEF=true) so Host-side authoritative guards like
                // o.or::A(jF) and o.or::a(byte) (which reject DCW/orientation edits when DCq && !BEF)
                // allow un-placing rails & restoring states cleanly just like native save/replay deserialization.
                bool prevBef = _lq.GetShadowFlag(ent);
                _lq.SetShadowFlag(ent, true);
                try
                {
                    int limit = Math.Min(count, st.CursorSlots.Length);
                    for (int s = 0; s < limit; s++)
                    {
                        long uid = ((long)entityId << 8) | (uint)s;
                        if (!_scratchAppliedSlots.Contains(uid)) continue;

                        LqSlotKey key = _scratchKeys[s];
                        if (!key.IsValid || st.CursorSlots[s] == null) continue;
                        if (ownerSlot.IsValid && key.Equals(ownerSlot)) continue;

                        if (parentSlot.IsValid && key.Equals(parentSlot))
                        {
                            deferredParentIdx = s;
                            continue;
                        }

                        ApplySlotBytesSafe(key, ent, st.CursorSlots[s], timeMs);
                        _dbgDiscreteSlots++;
                    }

                    if (deferredParentIdx >= 0 && st.CursorSlots[deferredParentIdx] != null)
                    {
                        ApplySlotBytesSafe(_scratchKeys[deferredParentIdx], ent, st.CursorSlots[deferredParentIdx], timeMs);
                        _dbgDiscreteSlots++;
                    }
                }
                finally
                {
                    _lq.SetShadowFlag(ent, prevBef);
                }

                _bridge.SyncRailStateAfterRewind(ent);
                RefreshResourceModelIfIntact(ent);
            }
        }

        private void ApplySmoothFloatInterpolation(object em, TimelineTick nextTick, float alpha, double timeMs)
        {
            _lastInterpolatedSlots.Clear();
            if (nextTick.SlotDeltas == null || nextTick.SlotDeltas.Count == 0) return;

            // Identify any entity whose DCW parent changed in nextTick -> skip position interpolation across coordinate frames!
            _scratchParentChangedIds.Clear();
            for (int i = 0; i < nextTick.SlotDeltas.Count; i++)
            {
                SlotDelta d = nextTick.SlotDeltas[i];
                object ent = _lq.TryGetEntity(em, d.EntityId);
                if (ent == null || _lq.IsDisposed(ent)) continue;

                LqSlotKey parentSlot = _lq.GetSpatialParentSlot(ent);
                if (!parentSlot.IsValid) continue;

                int count = _lq.CollectSlots(ent, _scratchKeys);
                if (d.SlotIndex < count && _scratchKeys[d.SlotIndex].Equals(parentSlot))
                {
                    _scratchParentChangedIds.Add(d.EntityId);
                }
            }

            for (int i = 0; i < nextTick.SlotDeltas.Count; i++)
            {
                SlotDelta d = nextTick.SlotDeltas[i];
                if (d.OldBytes == null || d.NewBytes == null || d.OldBytes.Length != 4 || d.NewBytes.Length != 4) continue;
                if (_scratchParentChangedIds.Contains(d.EntityId)) continue;

                object ent = _lq.TryGetEntity(em, d.EntityId);
                if (ent == null || _lq.IsDisposed(ent)) continue;

                int count = _lq.CollectSlots(ent, _scratchKeys);
                if (d.SlotIndex >= count) continue;

                LqSlotKey key = _scratchKeys[d.SlotIndex];
                if (!key.IsValid || !_lq.IsFloatSlot(key.Byi)) continue;

                float a = BitConverter.ToSingle(d.OldBytes, 0);
                float b = BitConverter.ToSingle(d.NewBytes, 0);
                if (float.IsNaN(a) || float.IsInfinity(a) || float.IsNaN(b) || float.IsInfinity(b)) continue;

                LqSlotKey rotSlot = _lq.GetSpatialRotationSlot(ent);
                float interpolated;
                if (rotSlot.IsValid && key.Equals(rotSlot))
                {
                    interpolated = LerpAngle(a, b, alpha);
                }
                else
                {
                    // Avoid rubber-banding across sudden teleports (>5 units in 67ms)
                    if (Math.Abs(b - a) > 5.0f) continue;
                    interpolated = RubiksCubeAnimator.Lerp(a, b, alpha);
                }

                byte[] fb = BitConverter.GetBytes(interpolated);
                _floatInterpBuf[0] = fb[0];
                _floatInterpBuf[1] = fb[1];
                _floatInterpBuf[2] = fb[2];
                _floatInterpBuf[3] = fb[3];

                ApplySlotBytesSafe(key, ent, _floatInterpBuf, timeMs);
                _dbgInterpSlots++;
                _lastInterpolatedSlots.Add(((long)d.EntityId << 8) | d.SlotIndex);
            }
        }

        private void ApplySlotBytesSafe(LqSlotKey key, object entity, byte[] bytes, double timeMs)
        {
            if (bytes == null || bytes.Length == 0) return;
            try
            {
                using (var ms = new MemoryStream(bytes, writable: false))
                using (var br = new BinaryReader(ms, Encoding.UTF8))
                {
                    _lq.RestoreSlotSingle(key, entity, br, timeMs);
                }
            }
            catch (Exception ex)
            {
                _dbgSlotErrors++;
                if (_dbgFirstSlotError == null)
                {
                    _dbgFirstSlotError = (entity != null ? entity.GetType().FullName : "null") +
                                         " slot(Byi=" + key.Byi + ",Ayk=" + key.Ayk + "): " + ex.GetType().Name + ": " + ex.Message;
                }
            }
        }

        private void MarkAllNonOwnerSlotsDirty(object entity)
        {
            if (entity == null || !_lq.IsReady) return;
            int count = _lq.CollectSlots(entity, _scratchKeys);
            if (count <= 0) return;
            LqSlotKey ownerSlot = _lq.GetEntityOwnerSlot(entity);
            for (int s = 0; s < count; s++)
            {
                LqSlotKey key = _scratchKeys[s];
                if (!key.IsValid || (ownerSlot.IsValid && key.Equals(ownerSlot))) continue;
                try { _lq.MarkSlotDirty(key, entity); } catch { }
            }
        }

        private string FormatCurrentPlayersSummary()
        {
            IList players = _bridge.GetWorldPlayers();
            if (players == null || players.Count == 0) return "none";
            var sb = new StringBuilder();
            for (int i = 0; i < players.Count; i++)
            {
                object np = players[i];
                if (np == null) continue;
                if (sb.Length > 0) sb.Append(", ");
                int id = _bridge.GetEntityId(np);
                Vector3 p = _bridge.GetLocalPos(np);
                float rz = _bridge.GetRotationZ(np);
                sb.Append('#').Append(id).Append('(')
                  .Append(p.X.ToString("F1")).Append(',').Append(p.Y.ToString("F1"))
                  .Append(",rz=").Append(rz.ToString("F2")).Append(')');
            }
            return sb.ToString();
        }

        private static DebrisParticleFrame[] FindWagonDebris(List<WagonDebrisSnapshot> list, int wagonEntityId)
        {
            if (list == null) return null;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].WagonEntityId == wagonEntityId) return list[i].Particles;
            }
            return null;
        }

        private void ReviveTrainIfCrashed()
        {
            object nativeTrain = _bridge.GetPrimaryTrain();
            if (nativeTrain == null) return;

            if (_bridge.IsTrainCrashed(nativeTrain))
            {
                _bridge.SetTrainCrashed(nativeTrain, false);
            }

            IList carriages = _bridge.GetTrainCarriages(nativeTrain);
            if (carriages != null)
            {
                for (int i = 0; i < carriages.Count; i++)
                {
                    object wagon = carriages[i];
                    if (wagon != null)
                    {
                        _bridge.ReviveWagon(wagon);
                    }
                }
            }
        }

        private void RefreshResourceModelIfIntact(object entity)
        {
            if (entity == null) return;
            if (_bridge.TreeType != null && _bridge.TreeType.IsInstanceOfType(entity))
            {
                _bridge.UpdateResourceVisualFrame(entity, _bridge.GetTreeHits(entity));
            }
            else if (_bridge.RockType != null && _bridge.RockType.IsInstanceOfType(entity))
            {
                _bridge.UpdateResourceVisualFrame(entity, _bridge.GetRockHits(entity));
            }
        }

        public static float LerpAngle(float a, float b, float t)
        {
            float diff = (b - a) % (float)(Math.PI * 2.0);
            if (diff > Math.PI) diff -= (float)(Math.PI * 2.0);
            if (diff < -Math.PI) diff += (float)(Math.PI * 2.0);
            return a + diff * t;
        }
    }
}
