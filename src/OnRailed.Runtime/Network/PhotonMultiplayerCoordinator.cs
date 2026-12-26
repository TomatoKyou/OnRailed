using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using OnRailed.Api;
using OnRailed.Api.Events;
using OnRailed.Api.LowLevel;
using OnRailed.Api.Network;
using OnRailed.Runtime.Versioning;

namespace OnRailed.Runtime.Network
{
    public interface IPhotonTransportAdapter
    {
        bool IsConnected { get; }
        bool IsHost { get; }
        int LocalPeerId { get; }
        int HostPeerId { get; }

        void SendToPeer(byte eventCode, byte[] data, bool reliable, int targetPeerId);
        void Broadcast(byte eventCode, byte[] data, bool reliable);
        void Disconnect();
    }

    /// <summary>
    /// Coordinates Photon EventCodes 180 (Handshake), 181 (Registry + HostEnforced Config Sync),
    /// and 182/183 (Named Reliable/Unreliable Mod Channels) across Host and Client peers.
    /// Background Photon events are queued and drained deterministically on the main thread via PumpPendingEvents().
    /// </summary>
    public sealed class PhotonMultiplayerCoordinator
    {
        private const int MaxPendingInboundQueue = 4096;

        private readonly object _sync = new object();
        private readonly RuntimeSession _session;
        private readonly IModLogger _logger;
        private readonly ConcurrentQueue<PendingWorkItem> _inboundQueue = new ConcurrentQueue<PendingWorkItem>();
        private readonly Dictionary<ResourceId, ChannelSubscription[]> _channels =
            new Dictionary<ResourceId, ChannelSubscription[]>();
        private readonly HashSet<int> _verifiedClientPeers = new HashSet<int>();
        private readonly HashSet<int> _rejectedPeers = new HashSet<int>();
        private readonly HashSet<int> _observedRoomPeers = new HashSet<int>();
        private readonly Dictionary<int, PeerRetryState> _hostHandshakeRetries =
            new Dictionary<int, PeerRetryState>();

        private IPhotonTransportAdapter _transport;
        private int _pendingQueueCount;
        private int _hostPeerId = -1;
        private bool _clientSyncCompleted;
        private long _connectionEpoch;
        private bool _observedInRoom;
        private bool _observedWasHost;
        private double _clientHelloRetryTimer;
        private int _clientHelloAttempts;

        private const double InitialRetryIntervalSeconds = 1.5;
        private const double SubsequentRetryIntervalSeconds = 2.0;
        private const int MaxHostRequestRetries = 5;
        private const int MaxClientHelloRetries = 10;

        private struct PeerRetryState
        {
            public double TimeRemaining;
            public int RetriesRemaining;

            public PeerRetryState(double timeRemaining, int retriesRemaining)
            {
                TimeRemaining = timeRemaining;
                RetriesRemaining = retriesRemaining;
            }
        }

        public PhotonMultiplayerCoordinator(RuntimeSession session, IModLogger logger = null)
        {
            _session = session ?? throw new ArgumentNullException(nameof(session));
            _logger = logger;
        }

        public bool IsClientSyncCompleted
        {
            get { lock (_sync) { return _clientSyncCompleted; } }
        }

        public bool IsConnectedNonHostClient
        {
            get
            {
                IPhotonTransportAdapter transport;
                bool synced;
                lock (_sync)
                {
                    transport = _transport;
                    synced = _clientSyncCompleted;
                }
                if (synced) return true;
                return transport != null && transport.IsConnected && !transport.IsHost;
            }
        }

        public int HostPeerId
        {
            get { lock (_sync) { return _hostPeerId; } }
        }

        public void AttachTransport(IPhotonTransportAdapter transport)
        {
            lock (_sync)
            {
                _transport = transport;
            }
        }

        public INetworkService CreateScopedNetworkService(string modId)
        {
            if (string.IsNullOrWhiteSpace(modId))
                throw new ArgumentException("modId must be non-empty.", nameof(modId));
            return new ScopedNetworkService(this, modId);
        }

        public ILowLevelNetworkService CreateScopedLowLevelNetworkService(string modId)
        {
            if (string.IsNullOrWhiteSpace(modId))
                throw new ArgumentException("modId must be non-empty.", nameof(modId));
            return new ScopedLowLevelNetworkService(this, modId);
        }

        public bool IsPeerVerified(int peerId)
        {
            lock (_sync)
            {
                return _verifiedClientPeers.Contains(peerId);
            }
        }

        public bool IsPeerRejected(int peerId)
        {
            lock (_sync)
            {
                return _rejectedPeers.Contains(peerId);
            }
        }

        // Thread-safe enqueue methods for background Photon callbacks
        public void EnqueuePeerJoined(int peerId) =>
            TryEnqueueWork(PendingWorkItem.ForJoin(peerId, ReadEpoch()));

        public void EnqueuePeerLeft(int peerId) =>
            TryEnqueueWork(PendingWorkItem.ForLeave(peerId, ReadEpoch()));

        public void EnqueueDisconnected()
        {
            // Advance epoch immediately so stale queued Event 180/181 packets before disconnect are discarded
            lock (_sync)
            {
                _connectionEpoch++;
                _verifiedClientPeers.Clear();
                _rejectedPeers.Clear();
                _observedRoomPeers.Clear();
                _hostHandshakeRetries.Clear();
                _observedInRoom = false;
                _observedWasHost = false;
                _clientHelloRetryTimer = 0;
                _clientHelloAttempts = 0;
                _hostPeerId = -1;
                _clientSyncCompleted = false;
            }

            TryEnqueueWork(PendingWorkItem.ForDisconnect());
        }

        public bool EnqueueIncomingPhotonEvent(int senderPeerId, byte eventCode, byte[] data, int length)
        {
            if (!OnRailedEventCodes.IsReservedOnRailedCode(eventCode))
            {
                return false;
            }

            if (data == null || length < 0 || length > data.Length || length > OnRailedWireProtocol.MaxPacketBytes)
            {
                return true;
            }

            if (IsPeerRejected(senderPeerId))
            {
                return true;
            }

            var copy = new byte[length];
            if (length > 0)
            {
                Buffer.BlockCopy(data, 0, copy, 0, length);
            }

            TryEnqueueWork(PendingWorkItem.ForPacket(senderPeerId, eventCode, copy, ReadEpoch()));
            return true;
        }

        /// <summary>
        /// Synchronizes live Photon room membership on the main game thread.
        /// Required because native PhotonBridge.dll handles joinRoomEventAction (255) and leaveRoomEventAction (254)
        /// internally without forwarding them to the managed custom-event callback.
        /// </summary>
        public void SyncRoomMembership(
            bool isConnected,
            int localPeerId,
            bool isHost,
            int hostPeerId,
            IReadOnlyList<int> roomPeerIds,
            double elapsedSeconds)
        {
            if (!_session.RequiresMultiplayerIsolation)
            {
                return;
            }

            double dt = elapsedSeconds > 0 && !double.IsNaN(elapsedSeconds) && !double.IsInfinity(elapsedSeconds)
                ? Math.Min(elapsedSeconds, 1.0)
                : 0.0;

            bool inRoomNow = isConnected && localPeerId >= 0;
            if (!inRoomNow)
            {
                bool shouldDisconnect;
                lock (_sync)
                {
                    shouldDisconnect = _observedInRoom;
                }
                if (shouldDisconnect)
                {
                    EnqueueDisconnected();
                }
                return;
            }

            // Wait until PhotonTransport::B()'s periodic peer-table snapshot (BMJ / BMK) includes localPeerId,
            // guaranteeing IsHost and HostPeerId are authoritative before initiating Event 180 handshakes.
            if (roomPeerIds == null || roomPeerIds.Count == 0 || !ContainsPeerId(roomPeerIds, localPeerId))
            {
                return;
            }

            IPhotonTransportAdapter transport = GetTransport();
            if (transport == null)
            {
                return;
            }

            bool enteringRoom;
            bool promotedToHost = false;
            int previousHostPeerId = -1;
            List<int> newlyJoinedRemotePeers = null;
            List<int> departedRemotePeers = null;
            List<int> retryHostRequests = null;
            bool shouldSendClientHello = false;
            int clientHelloTargetHost = hostPeerId;

            lock (_sync)
            {
                enteringRoom = !_observedInRoom;
                if (enteringRoom)
                {
                    _observedInRoom = true;
                    _observedWasHost = isHost;
                    _observedRoomPeers.Clear();
                    _hostHandshakeRetries.Clear();
                    _clientHelloRetryTimer = 0;
                    _clientHelloAttempts = 0;

                    for (int i = 0; i < roomPeerIds.Count; i++)
                    {
                        int p = roomPeerIds[i];
                        if (p == localPeerId || p < 0) continue;
                        _observedRoomPeers.Add(p);
                        if (isHost && !_verifiedClientPeers.Contains(p) && !_rejectedPeers.Contains(p))
                        {
                            if (newlyJoinedRemotePeers == null) newlyJoinedRemotePeers = new List<int>();
                            newlyJoinedRemotePeers.Add(p);
                            _hostHandshakeRetries[p] = new PeerRetryState(InitialRetryIntervalSeconds, MaxHostRequestRetries);
                        }
                    }

                    if (!isHost)
                    {
                        if (hostPeerId >= 0) _hostPeerId = hostPeerId;
                        if (!_clientSyncCompleted)
                        {
                            shouldSendClientHello = true;
                            _clientHelloAttempts = 1;
                            _clientHelloRetryTimer = InitialRetryIntervalSeconds;
                        }
                    }
                }
                else
                {
                    if (!_observedWasHost && isHost)
                    {
                        promotedToHost = true;
                        _observedWasHost = true;
                        previousHostPeerId = _hostPeerId;
                        _hostPeerId = -1;
                        _clientSyncCompleted = false;
                        _clientHelloRetryTimer = 0;
                        _clientHelloAttempts = 0;
                        _observedRoomPeers.Clear();
                        _hostHandshakeRetries.Clear();

                        for (int i = 0; i < roomPeerIds.Count; i++)
                        {
                            int p = roomPeerIds[i];
                            if (p == localPeerId || p < 0) continue;
                            _observedRoomPeers.Add(p);
                            if (!_verifiedClientPeers.Contains(p) && !_rejectedPeers.Contains(p))
                            {
                                _hostHandshakeRetries[p] = new PeerRetryState(SubsequentRetryIntervalSeconds, MaxHostRequestRetries);
                            }
                        }
                    }
                    else if (isHost)
                    {
                        // Detect newly joined remote peers
                        for (int i = 0; i < roomPeerIds.Count; i++)
                        {
                            int p = roomPeerIds[i];
                            if (p == localPeerId || p < 0) continue;
                            if (_observedRoomPeers.Add(p))
                            {
                                if (!_verifiedClientPeers.Contains(p) && !_rejectedPeers.Contains(p))
                                {
                                    if (newlyJoinedRemotePeers == null) newlyJoinedRemotePeers = new List<int>();
                                    newlyJoinedRemotePeers.Add(p);
                                    _hostHandshakeRetries[p] = new PeerRetryState(InitialRetryIntervalSeconds, MaxHostRequestRetries);
                                }
                            }
                        }

                        // Detect departed remote peers
                        foreach (int existing in _observedRoomPeers)
                        {
                            if (!ContainsPeerId(roomPeerIds, existing))
                            {
                                if (departedRemotePeers == null) departedRemotePeers = new List<int>();
                                departedRemotePeers.Add(existing);
                            }
                        }
                        if (departedRemotePeers != null)
                        {
                            for (int i = 0; i < departedRemotePeers.Count; i++)
                            {
                                _observedRoomPeers.Remove(departedRemotePeers[i]);
                                _hostHandshakeRetries.Remove(departedRemotePeers[i]);
                            }
                        }

                        // Advance retry timers for still-unverified peers
                        if (_hostHandshakeRetries.Count > 0 && dt > 0)
                        {
                            var retryKeys = new List<int>(_hostHandshakeRetries.Keys);
                            for (int i = 0; i < retryKeys.Count; i++)
                            {
                                int p = retryKeys[i];
                                if (_verifiedClientPeers.Contains(p) || _rejectedPeers.Contains(p) || !_observedRoomPeers.Contains(p))
                                {
                                    _hostHandshakeRetries.Remove(p);
                                    continue;
                                }

                                PeerRetryState st = _hostHandshakeRetries[p];
                                st.TimeRemaining -= dt;
                                if (st.TimeRemaining <= 0)
                                {
                                    if (st.RetriesRemaining > 0)
                                    {
                                        if (retryHostRequests == null) retryHostRequests = new List<int>();
                                        retryHostRequests.Add(p);
                                        st.RetriesRemaining--;
                                        st.TimeRemaining = SubsequentRetryIntervalSeconds;
                                        _hostHandshakeRetries[p] = st;
                                    }
                                    else
                                    {
                                        _hostHandshakeRetries.Remove(p);
                                    }
                                }
                                else
                                {
                                    _hostHandshakeRetries[p] = st;
                                }
                            }
                        }
                    }
                    else
                    {
                        // Non-host client: track peers & detect host migration or retry ClientHello until Event 181 arrives
                        _observedWasHost = false;
                        _observedRoomPeers.Clear();
                        for (int i = 0; i < roomPeerIds.Count; i++)
                        {
                            int p = roomPeerIds[i];
                            if (p != localPeerId && p >= 0) _observedRoomPeers.Add(p);
                        }

                        if (hostPeerId >= 0 && _hostPeerId >= 0 && hostPeerId != _hostPeerId)
                        {
                            _hostPeerId = hostPeerId;
                            _clientSyncCompleted = false;
                            _clientHelloAttempts = 1;
                            _clientHelloRetryTimer = InitialRetryIntervalSeconds;
                            shouldSendClientHello = true;
                        }
                        else if (!_clientSyncCompleted)
                        {
                            if (hostPeerId >= 0 && _hostPeerId < 0) _hostPeerId = hostPeerId;
                            if (dt > 0 && _clientHelloAttempts < MaxClientHelloRetries)
                            {
                                _clientHelloRetryTimer -= dt;
                                if (_clientHelloRetryTimer <= 0)
                                {
                                    _clientHelloAttempts++;
                                    _clientHelloRetryTimer = SubsequentRetryIntervalSeconds;
                                    shouldSendClientHello = true;
                                }
                            }
                        }
                        else
                        {
                            _clientHelloRetryTimer = 0;
                        }
                    }
                }
            }

            if (enteringRoom)
            {
                _logger?.Info(
                    "NetSync: Entered modded Photon room (localPeer=" + localPeerId +
                    ", isHost=" + isHost +
                    ", hostPeer=" + hostPeerId +
                    ", peers=" + roomPeerIds.Count + ").");
            }

            if (promotedToHost)
            {
                _session.ClearAllRemoteConfigOverrides();
                byte[] req = OnRailedWireProtocol.EncodeHandshakeRequestHello();
                transport.Broadcast(OnRailedEventCodes.Handshake, req, reliable: true);
                _logger?.Info(
                    "NetSync: Promoted to Host" +
                    (previousHostPeerId >= 0 ? " after peer " + previousHostPeerId + " left" : string.Empty) +
                    "; cleared remote config overrides and requested Event 180 re-handshake.");
                return;
            }

            if (departedRemotePeers != null)
            {
                for (int i = 0; i < departedRemotePeers.Count; i++)
                {
                    ProcessPeerLeft(departedRemotePeers[i]);
                }
            }

            if (newlyJoinedRemotePeers != null)
            {
                for (int i = 0; i < newlyJoinedRemotePeers.Count; i++)
                {
                    int p = newlyJoinedRemotePeers[i];
                    byte[] req = OnRailedWireProtocol.EncodeHandshakeRequestHello();
                    transport.SendToPeer(OnRailedEventCodes.Handshake, req, reliable: true, p);
                    _logger?.Info("NetSync: Peer " + p + " joined modded room; requested Event 180 handshake.");
                }
            }

            if (retryHostRequests != null)
            {
                for (int i = 0; i < retryHostRequests.Count; i++)
                {
                    int p = retryHostRequests[i];
                    byte[] req = OnRailedWireProtocol.EncodeHandshakeRequestHello();
                    transport.SendToPeer(OnRailedEventCodes.Handshake, req, reliable: true, p);
                    _logger?.Info("NetSync: Re-requested Event 180 handshake from unverified peer " + p + ".");
                }
            }

            if (shouldSendClientHello)
            {
                SendClientHello(transport, clientHelloTargetHost);
            }
        }

        private static bool ContainsPeerId(IReadOnlyList<int> peerIds, int target)
        {
            for (int i = 0; i < peerIds.Count; i++)
            {
                if (peerIds[i] == target) return true;
            }
            return false;
        }

        /// <summary>
        /// Drains all queued Photon handshake, registry-sync, join/leave, and mod channel messages on the main game thread.
        /// </summary>
        public void PumpPendingEvents()
        {
            while (_inboundQueue.TryDequeue(out PendingWorkItem item))
            {
                Interlocked.Decrement(ref _pendingQueueCount);

                if (item.Kind == WorkKind.Disconnect)
                {
                    ResetSessionStateOnMainThread();
                    continue;
                }

                if (item.Epoch != ReadEpoch())
                {
                    continue;
                }

                switch (item.Kind)
                {
                    case WorkKind.Join:
                        ProcessPeerJoined(item.PeerId);
                        break;
                    case WorkKind.Leave:
                        ProcessPeerLeft(item.PeerId);
                        break;
                    case WorkKind.Packet:
                        ProcessIncomingPhotonEvent(item.PeerId, item.EventCode, item.Data, item.Data.Length, item.Epoch);
                        break;
                }
            }
        }

        // Synchronous convenience entry points (enqueue + immediate main-thread pump for deterministic callers/tests)
        public void OnPeerJoined(int peerId)
        {
            EnqueuePeerJoined(peerId);
            PumpPendingEvents();
        }

        public void OnPeerLeft(int peerId)
        {
            EnqueuePeerLeft(peerId);
            PumpPendingEvents();
        }

        public void OnDisconnected()
        {
            EnqueueDisconnected();
            PumpPendingEvents();
        }

        public bool HandleIncomingPhotonEvent(int senderPeerId, byte eventCode, byte[] data, int length)
        {
            if (!EnqueueIncomingPhotonEvent(senderPeerId, eventCode, data, length))
            {
                return false;
            }
            PumpPendingEvents();
            return true;
        }

        public void BroadcastUpdatedRegistrySync()
        {
            if (!_session.RequiresMultiplayerIsolation) return;

            IPhotonTransportAdapter transport;
            List<int> verifiedPeers;
            lock (_sync)
            {
                transport = _transport;
                if (transport == null || _verifiedClientPeers.Count == 0) return;
                verifiedPeers = new List<int>(_verifiedClientPeers);
            }

            if (!transport.IsConnected || !transport.IsHost)
            {
                return;
            }

            byte[] syncBytes;
            try
            {
                syncBytes = EncodeAuthoritativeRegistrySync();
            }
            catch (Exception ex)
            {
                _logger?.Error("NetSync: Failed encoding updated Event 181 RegistrySync after ID rebind.", ex);
                return;
            }

            for (int i = 0; i < verifiedPeers.Count; i++)
            {
                transport.SendToPeer(OnRailedEventCodes.RegistrySync, syncBytes, reliable: true, verifiedPeers[i]);
            }
            _logger?.Info("NetSync: Re-broadcast updated Event 181 ID table to " + verifiedPeers.Count + " verified peer(s).");
        }

        private void ProcessPeerJoined(int peerId)
        {
            // Never inject EventCode 180 frames into vanilla Photon rooms when no multiplayer-isolated mods are loaded!
            if (!_session.RequiresMultiplayerIsolation)
            {
                return;
            }

            IPhotonTransportAdapter transport = GetTransport();
            if (transport == null || !transport.IsConnected) return;

            lock (_sync)
            {
                _rejectedPeers.Remove(peerId);
            }

            int localPeerId = transport.LocalPeerId;
            if (transport.IsHost)
            {
                if (peerId != localPeerId && !IsPeerVerified(peerId))
                {
                    byte[] req = OnRailedWireProtocol.EncodeHandshakeRequestHello();
                    transport.SendToPeer(OnRailedEventCodes.Handshake, req, reliable: true, peerId);
                    _logger?.Info("NetSync: Peer " + peerId + " joined modded room; requested Event 180 handshake.");
                }
            }
            else if (peerId == localPeerId || !IsClientSyncCompleted)
            {
                int authHost = transport.HostPeerId;
                if (authHost >= 0)
                {
                    lock (_sync) { _hostPeerId = authHost; }
                }
                SendClientHello(transport, authHost);
            }
        }

        private void ProcessPeerLeft(int peerId)
        {
            IPhotonTransportAdapter transport = GetTransport();
            bool wasKnownHost = false;

            lock (_sync)
            {
                _verifiedClientPeers.Remove(peerId);
                _rejectedPeers.Remove(peerId);
                if (peerId == _hostPeerId && _hostPeerId >= 0)
                {
                    wasKnownHost = true;
                    _hostPeerId = -1;
                    _clientSyncCompleted = false;
                }
            }

            if (wasKnownHost && transport != null && transport.IsConnected && _session.RequiresMultiplayerIsolation)
            {
                if (transport.IsHost)
                {
                    // Local client was promoted to Host after host migration: revert to local configs and request Event 180 handshake
                    _session.ClearAllRemoteConfigOverrides();
                    byte[] req = OnRailedWireProtocol.EncodeHandshakeRequestHello();
                    transport.Broadcast(OnRailedEventCodes.Handshake, req, reliable: true);
                    _logger?.Info("NetSync: Promoted to Host after peer " + peerId + " left; cleared remote config overrides and requested Event 180 re-handshake.");
                }
                else
                {
                    int newHost = transport.HostPeerId;
                    if (newHost >= 0)
                    {
                        lock (_sync) { _hostPeerId = newHost; }
                    }
                    SendClientHello(transport, newHost);
                }
            }
        }

        private void ResetSessionStateOnMainThread()
        {
            _session.IdMapping.ResetToDefaults();
            _session.ClearAllRemoteConfigOverrides();
            _session.ClearRemoteVanillaTrainExtensions();
            _session.LowLevelSaveData.ResetSessionState();
            _logger?.Info("NetSync: Disconnected from multiplayer session; restored default registry IDs, local configs, save state, and cleared remote wagon extensions.");
        }

        public void BroadcastWagonExtensionDelta(IReadOnlyList<VanillaCarriageExtensionWireEntry> deltaEntries)
        {
            if (deltaEntries == null || deltaEntries.Count == 0 || !_session.RequiresMultiplayerIsolation)
            {
                return;
            }

            IPhotonTransportAdapter transport;
            List<int> verifiedPeers;
            lock (_sync)
            {
                transport = _transport;
                if (transport == null || _verifiedClientPeers.Count == 0) return;
                verifiedPeers = new List<int>(_verifiedClientPeers);
            }

            if (!transport.IsConnected || !transport.IsHost)
            {
                return;
            }

            byte[] packet;
            try
            {
                byte[] payload = OnRailedWireProtocol.EncodeWagonExtensionDelta(deltaEntries);
                packet = OnRailedWireProtocol.EncodeChannelMessage(
                    OnRailedEventCodes.ChannelReliable,
                    OnRailedEventCodes.WagonExtensionSyncChannel,
                    payload);
            }
            catch (Exception ex)
            {
                _logger?.Error("NetSync: Failed encoding Event 182 wagon extension delta.", ex);
                return;
            }

            for (int i = 0; i < verifiedPeers.Count; i++)
            {
                transport.SendToPeer(OnRailedEventCodes.ChannelReliable, packet, reliable: true, verifiedPeers[i]);
            }
        }

        /// <summary>
        /// Raised on client peers when the verified host requests a native kill on a player entity
        /// (needed because P.PK.B(NV) only executes on the peer owning DCP).
        /// </summary>
        public event Action<int> RemotePlayerKillRequested;

        public bool BroadcastPlayerKillRequest(int playerEntityId)
        {
            if (playerEntityId == 0)
            {
                return false;
            }

            IPhotonTransportAdapter transport;
            List<int> verifiedPeers;
            lock (_sync)
            {
                transport = _transport;
                if (transport == null || _verifiedClientPeers.Count == 0) return false;
                verifiedPeers = new List<int>(_verifiedClientPeers);
            }

            if (!transport.IsConnected || !transport.IsHost)
            {
                return false;
            }

            byte[] packet;
            try
            {
                byte[] payload = OnRailedWireProtocol.EncodePlayerKillRequest(playerEntityId);
                packet = OnRailedWireProtocol.EncodeChannelMessage(
                    OnRailedEventCodes.ChannelReliable,
                    OnRailedEventCodes.CombatActionChannel,
                    payload);
            }
            catch (Exception ex)
            {
                _logger?.Error("NetSync: Failed encoding Event 182 combat player-kill request.", ex);
                return false;
            }

            for (int i = 0; i < verifiedPeers.Count; i++)
            {
                transport.SendToPeer(OnRailedEventCodes.ChannelReliable, packet, reliable: true, verifiedPeers[i]);
            }
            return true;
        }

        private void ProcessIncomingPhotonEvent(int senderPeerId, byte eventCode, byte[] data, int length, long epoch)
        {
            IPhotonTransportAdapter transport = GetTransport();
            if (transport == null) return;

            try
            {
                switch (eventCode)
                {
                    case OnRailedEventCodes.Handshake:
                        HandleHandshakePacket(transport, senderPeerId, data, length);
                        break;
                    case OnRailedEventCodes.RegistrySync:
                        HandleRegistrySyncPacket(transport, senderPeerId, data, length, epoch);
                        break;
                    case OnRailedEventCodes.ChannelReliable:
                        HandleChannelPacket(transport, senderPeerId, eventCode, NetworkDelivery.Reliable, data, length);
                        break;
                    case OnRailedEventCodes.ChannelUnreliable:
                        HandleChannelPacket(transport, senderPeerId, eventCode, NetworkDelivery.Unreliable, data, length);
                        break;
                }
            }
            catch (Exception ex)
            {
                _logger?.Error("NetSync: Error processing incoming OnRailed event " + eventCode + " from peer " + senderPeerId + ".", ex);
            }
        }

        public void UnregisterAllChannelsForMod(string modId)
        {
            if (string.IsNullOrEmpty(modId)) return;

            lock (_sync)
            {
                var keys = new List<ResourceId>(_channels.Keys);
                for (int k = 0; k < keys.Count; k++)
                {
                    ResourceId ch = keys[k];
                    ChannelSubscription[] current = _channels[ch];
                    var remaining = new List<ChannelSubscription>(current.Length);
                    for (int i = 0; i < current.Length; i++)
                    {
                        if (string.Equals(current[i].ModId, modId, StringComparison.Ordinal))
                        {
                            current[i].MarkDisposed();
                        }
                        else
                        {
                            remaining.Add(current[i]);
                        }
                    }

                    if (remaining.Count == 0) _channels.Remove(ch);
                    else _channels[ch] = remaining.ToArray();
                }
            }
        }

        public void ClearAllChannels()
        {
            lock (_sync)
            {
                _connectionEpoch++;
                foreach (ChannelSubscription[] arr in _channels.Values)
                {
                    for (int i = 0; i < arr.Length; i++) arr[i].MarkDisposed();
                }
                _channels.Clear();
                _verifiedClientPeers.Clear();
                _rejectedPeers.Clear();
                _hostPeerId = -1;
                _clientSyncCompleted = false;
            }
        }

        private void SendClientHello(IPhotonTransportAdapter transport, int targetHostPeerId)
        {
            HandshakeHelloFrame hello = BuildLocalHelloFrame();
            byte[] packet = OnRailedWireProtocol.EncodeHandshakeHello(hello);
            if (targetHostPeerId >= 0)
            {
                transport.SendToPeer(OnRailedEventCodes.Handshake, packet, reliable: true, targetHostPeerId);
            }
            else
            {
                transport.Broadcast(OnRailedEventCodes.Handshake, packet, reliable: true);
            }
            _logger?.Info("NetSync: Sent Event 180 ClientHello (GameplaySchemaHash=" + hello.GameplaySchemaHash + ").");
        }

        private HandshakeHelloFrame BuildLocalHelloFrame()
        {
            var frame = new HandshakeHelloFrame
            {
                FrameworkVersion = _session.FrameworkVersion.ToString(),
                GameBuildId = _session.GameBuildId,
                GameplaySchemaHash = _session.GameplaySchemaHash
            };

            IReadOnlyList<ModMetadata> mods = _session.InitializedModMetadata;
            for (int i = 0; i < mods.Count; i++)
            {
                // Only "both" mods participate in cross-peer multiplayer schema handshake (Design Section 8)
                if (mods[i].Environment != ModEnvironment.Both)
                {
                    continue;
                }
                frame.Mods.Add(new HandshakeModItem
                {
                    Id = mods[i].Id,
                    Version = mods[i].Version,
                    Environment = ModEnvironment.Both
                });
            }

            return frame;
        }

        private bool IsAuthenticatedHostSender(IPhotonTransportAdapter transport, int senderPeerId)
        {
            int authHost = transport.HostPeerId;
            if (authHost >= 0)
            {
                return senderPeerId == authHost;
            }

            lock (_sync)
            {
                return _hostPeerId < 0 || senderPeerId == _hostPeerId;
            }
        }

        private void HandleHandshakePacket(IPhotonTransportAdapter transport, int senderPeerId, byte[] data, int length)
        {
            if (!OnRailedWireProtocol.TryDecodeHandshake(
                data,
                length,
                out HandshakeFrameKind kind,
                out HandshakeHelloFrame hello,
                out HandshakeRejectFrame reject))
            {
                _logger?.Warn("NetSync: Dropped malformed Event 180 packet from peer " + senderPeerId + ".");
                return;
            }

            if (kind == HandshakeFrameKind.HostRequestHello)
            {
                if (!transport.IsHost)
                {
                    if (!IsAuthenticatedHostSender(transport, senderPeerId))
                    {
                        _logger?.Warn("NetSync: Ignored spoofed HostRequestHello from non-host peer " + senderPeerId + ".");
                        return;
                    }

                    lock (_sync) { _hostPeerId = senderPeerId; }
                    SendClientHello(transport, senderPeerId);
                }
                return;
            }

            if (kind == HandshakeFrameKind.HostReject)
            {
                if (!transport.IsHost && reject != null)
                {
                    if (!IsAuthenticatedHostSender(transport, senderPeerId))
                    {
                        _logger?.Warn("NetSync: Ignored spoofed HostReject kick attempt from non-host peer " + senderPeerId + ".");
                        return;
                    }

                    _logger?.Error(
                        "NetSync: Disconnecting — Host rejected multiplayer handshake: " + reject.Reason +
                        (reject.MismatchedMods.Count > 0 ? " [" + string.Join(", ", reject.MismatchedMods) + "]" : string.Empty));
                    _session.EventBus.Publish(new MultiplayerHandshakeRejectedEvent(senderPeerId, reject.Reason, reject.MismatchedMods));
                    transport.Disconnect();
                }
                return;
            }

            if (kind == HandshakeFrameKind.ClientHello && transport.IsHost && hello != null)
            {
                if (senderPeerId == transport.LocalPeerId)
                {
                    return;
                }

                // Deduplicate repeated ClientHello packets from already-verified or already-rejected peers (DoS guard)
                lock (_sync)
                {
                    if (_rejectedPeers.Contains(senderPeerId) || _verifiedClientPeers.Contains(senderPeerId))
                    {
                        return;
                    }
                }

                if (!ValidateClientHello(hello, out string rejectReason, out List<string> diffs))
                {
                    RejectPeer(transport, senderPeerId, rejectReason, diffs);
                    return;
                }

                byte[] syncBytes;
                int entCount;
                int biomeCount;
                try
                {
                    syncBytes = EncodeAuthoritativeRegistrySync(out entCount, out biomeCount);
                }
                catch (Exception ex)
                {
                    _logger?.Error("NetSync: Failed encoding Event 181 RegistrySync for peer " + senderPeerId + ".", ex);
                    RejectPeer(
                        transport,
                        senderPeerId,
                        "Host failed encoding Event 181 registry sync payload: " + ex.Message,
                        new List<string>());
                    return;
                }

                lock (_sync)
                {
                    _rejectedPeers.Remove(senderPeerId);
                    _verifiedClientPeers.Add(senderPeerId);
                }

                transport.SendToPeer(OnRailedEventCodes.RegistrySync, syncBytes, reliable: true, senderPeerId);
                _logger?.Info(
                    "NetSync: Peer " + senderPeerId + " passed Event 180 handshake (GameplaySchemaHash=" +
                    hello.GameplaySchemaHash + "); sent Event 181 registry & config sync (" +
                    entCount + " entities, " + biomeCount + " biomes).");
            }
        }

        private byte[] EncodeAuthoritativeRegistrySync() => EncodeAuthoritativeRegistrySync(out _, out _);

        private byte[] EncodeAuthoritativeRegistrySync(out int entityCount, out int biomeCount)
        {
            _session.IdMapping.SnapshotResourceMappings(
                out Dictionary<ResourceId, ushort> entities,
                out Dictionary<ResourceId, int> biomes);

            entityCount = entities.Count;
            biomeCount = biomes.Count;

            var syncFrame = new RegistrySyncFrame
            {
                GameplaySchemaHash = _session.GameplaySchemaHash,
                EntityIds = entities,
                BiomeIds = biomes,
                HostEnforcedConfigs = _session.ExportAllHostEnforcedConfigs(),
                VanillaTrainExtensions = _session.ExportVanillaTrainExtensionsForWire()
            };

            return OnRailedWireProtocol.EncodeRegistrySync(syncFrame);
        }

        private void RejectPeer(IPhotonTransportAdapter transport, int senderPeerId, string rejectReason, List<string> diffs)
        {
            lock (_sync)
            {
                _verifiedClientPeers.Remove(senderPeerId);
                _rejectedPeers.Add(senderPeerId);
            }

            _logger?.Warn(
                "NetSync: Rejecting peer " + senderPeerId + " handshake — " + rejectReason +
                (diffs.Count > 0 ? " [" + string.Join(", ", diffs) + "]" : string.Empty));

            byte[] rejBytes = OnRailedWireProtocol.EncodeHandshakeReject(new HandshakeRejectFrame
            {
                Reason = rejectReason,
                MismatchedMods = diffs
            });
            transport.SendToPeer(OnRailedEventCodes.Handshake, rejBytes, reliable: true, senderPeerId);
            _session.EventBus.Publish(new MultiplayerHandshakeRejectedEvent(senderPeerId, rejectReason, diffs));
        }

        private bool ValidateClientHello(HandshakeHelloFrame clientHello, out string reason, out List<string> diffs)
        {
            reason = null;
            diffs = new List<string>();

            if (!string.Equals(_session.GameBuildId, clientHello.GameBuildId, StringComparison.Ordinal))
            {
                diffs.Add("gameBuildId(host=" + _session.GameBuildId + ",client=" + clientHello.GameBuildId + ")");
                reason = "Game BuildID mismatch between Host and Client.";
                return false;
            }

            if (!SemVersion.TryParse(clientHello.FrameworkVersion, out SemVersion clientFw, allowPartial: false) ||
                clientFw.Major != _session.FrameworkVersion.Major ||
                clientFw.Minor != _session.FrameworkVersion.Minor)
            {
                diffs.Add("onrailed(host=" + _session.FrameworkVersion + ",client=" + clientHello.FrameworkVersion + ")");
                reason = "Incompatible OnRailed framework version between Host and Client.";
                return false;
            }

            var hostRequiredBoth = new Dictionary<string, string>(StringComparer.Ordinal);
            IReadOnlyList<ModMetadata> localMods = _session.InitializedModMetadata;
            for (int i = 0; i < localMods.Count; i++)
            {
                if (localMods[i].Environment == ModEnvironment.Both)
                {
                    hostRequiredBoth[localMods[i].Id] = localMods[i].Version;
                }
            }

            var clientBoth = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < clientHello.Mods.Count; i++)
            {
                HandshakeModItem cm = clientHello.Mods[i];
                if (cm == null || string.IsNullOrEmpty(cm.Id))
                {
                    reason = "Malformed mod entry in ClientHello.";
                    return false;
                }
                if (cm.Environment == ModEnvironment.Both)
                {
                    if (clientBoth.ContainsKey(cm.Id))
                    {
                        reason = "Duplicate mod ID '" + cm.Id + "' in ClientHello.";
                        return false;
                    }
                    clientBoth[cm.Id] = cm.Version ?? string.Empty;
                }
            }

            foreach (KeyValuePair<string, string> req in hostRequiredBoth)
            {
                if (!clientBoth.TryGetValue(req.Key, out string clientVer))
                {
                    diffs.Add("missing:" + req.Key + "@" + req.Value);
                }
                else if (!string.Equals(req.Value, clientVer, StringComparison.Ordinal))
                {
                    diffs.Add("version:" + req.Key + "(host=" + req.Value + ",client=" + clientVer + ")");
                }
            }

            foreach (KeyValuePair<string, string> extra in clientBoth)
            {
                if (!hostRequiredBoth.ContainsKey(extra.Key))
                {
                    diffs.Add("extra:" + extra.Key + "@" + extra.Value);
                }
            }

            if (diffs.Count > 0)
            {
                reason = "Required multiplayer mod list mismatch between Host and Client.";
                return false;
            }

            if (!string.Equals(_session.GameplaySchemaHash, clientHello.GameplaySchemaHash, StringComparison.OrdinalIgnoreCase))
            {
                diffs.Add("schemaHash(host=" + _session.GameplaySchemaHash + ",client=" + clientHello.GameplaySchemaHash + ")");
                reason = "GameplaySchemaHash mismatch (registry schema or assets/data/*.json differs).";
                return false;
            }

            return true;
        }

        private void HandleRegistrySyncPacket(
            IPhotonTransportAdapter transport,
            int senderPeerId,
            byte[] data,
            int length,
            long epoch)
        {
            if (transport.IsHost)
            {
                return;
            }

            if (!IsAuthenticatedHostSender(transport, senderPeerId))
            {
                _logger?.Warn("NetSync: Ignored spoofed Event 181 RegistrySync from non-host peer " + senderPeerId + ".");
                return;
            }

            if (!OnRailedWireProtocol.TryDecodeRegistrySync(data, length, out RegistrySyncFrame frame) || frame == null)
            {
                _logger?.Error("NetSync: Received malformed Event 181 RegistrySync from host peer " + senderPeerId + "; disconnecting.");
                transport.Disconnect();
                return;
            }

            if (!string.Equals(frame.GameplaySchemaHash, _session.GameplaySchemaHash, StringComparison.OrdinalIgnoreCase))
            {
                string reason = "Event 181 GameplaySchemaHash mismatch (host=" + frame.GameplaySchemaHash + ", local=" + _session.GameplaySchemaHash + ").";
                _logger?.Error("NetSync: " + reason + " Disconnecting.");
                _session.EventBus.Publish(new MultiplayerHandshakeRejectedEvent(senderPeerId, reason, new[] { reason }));
                transport.Disconnect();
                return;
            }

            if (ReadEpoch() != epoch)
            {
                return;
            }

            if (!_session.IdMapping.ApplyHostSync(frame.EntityIds, frame.BiomeIds, out string mapError))
            {
                string reason = "Failed applying Host Event 181 ID table: " + mapError;
                _logger?.Error("NetSync: " + reason + " Disconnecting.");
                _session.EventBus.Publish(new MultiplayerHandshakeRejectedEvent(senderPeerId, reason, new[] { reason }));
                transport.Disconnect();
                return;
            }

            _session.ApplyRemoteHostEnforcedConfigs(frame.HostEnforcedConfigs);
            _session.ApplyRemoteVanillaTrainExtensions(frame.VanillaTrainExtensions);

            bool disconnectedConcurrently = false;
            lock (_sync)
            {
                if (_connectionEpoch != epoch)
                {
                    disconnectedConcurrently = true;
                }
                else
                {
                    _hostPeerId = senderPeerId;
                    _clientSyncCompleted = true;
                }
            }

            if (disconnectedConcurrently)
            {
                _session.IdMapping.ResetToDefaults();
                _session.ClearAllRemoteConfigOverrides();
                _session.ClearRemoteVanillaTrainExtensions();
                return;
            }

            _logger?.Info(
                "NetSync: Applied Host Event 181 registry & config sync from peer " + senderPeerId +
                " (" + frame.EntityIds.Count + " entities, " + frame.BiomeIds.Count + " biomes, " +
                frame.VanillaTrainExtensions.Count + " wagon extension(s)).");
        }

        private void HandleChannelPacket(
            IPhotonTransportAdapter transport,
            int senderPeerId,
            byte eventCode,
            NetworkDelivery delivery,
            byte[] data,
            int length)
        {
            // Query native transport properties OUTSIDE _sync to prevent lock-order inversions
            bool localIsHost = transport.IsHost;
            int localPeerId = transport.LocalPeerId;
            int authHostPeerId = transport.HostPeerId;

            bool isFromHost;
            lock (_sync)
            {
                if (localIsHost)
                {
                    if (!_verifiedClientPeers.Contains(senderPeerId) && senderPeerId != localPeerId)
                    {
                        _logger?.Warn("NetSync: Dropped channel event " + eventCode + " from unverified peer " + senderPeerId + ".");
                        return;
                    }
                    isFromHost = senderPeerId == localPeerId;
                }
                else
                {
                    if (senderPeerId != localPeerId && !_clientSyncCompleted)
                    {
                        return;
                    }
                    int effectiveHost = authHostPeerId >= 0 ? authHostPeerId : _hostPeerId;
                    isFromHost = effectiveHost >= 0 && senderPeerId == effectiveHost;
                }
            }

            if (!OnRailedWireProtocol.TryDecodeChannelMessage(eventCode, data, length, out ResourceId channel, out byte[] payload))
            {
                _logger?.Warn("NetSync: Dropped malformed channel packet (code=" + eventCode + ") from peer " + senderPeerId + ".");
                return;
            }

            // Internal OnRailed channel for live vanilla wagon extension deltas (never exposed to mod subscriptions)
            if (channel == OnRailedEventCodes.WagonExtensionSyncChannel)
            {
                if (eventCode != OnRailedEventCodes.ChannelReliable || !isFromHost || localIsHost)
                {
                    if (!isFromHost && !localIsHost)
                    {
                        _logger?.Warn("NetSync: Ignored spoofed onrailed:wagon_ext_sync packet from non-host peer " + senderPeerId + ".");
                    }
                    return;
                }

                if (OnRailedWireProtocol.TryDecodeWagonExtensionDelta(payload, out List<VanillaCarriageExtensionWireEntry> delta))
                {
                    _session.ApplyRemoteVanillaTrainExtensions(delta);
                }
                else
                {
                    _logger?.Warn("NetSync: Dropped malformed onrailed:wagon_ext_sync delta payload from host.");
                }
                return;
            }

            // Internal OnRailed channel for host-authoritative combat actions (never exposed to mod subscriptions)
            if (channel == OnRailedEventCodes.CombatActionChannel)
            {
                if (eventCode != OnRailedEventCodes.ChannelReliable || !isFromHost || localIsHost)
                {
                    if (!isFromHost && !localIsHost)
                    {
                        _logger?.Warn("NetSync: Ignored spoofed onrailed:combat_action packet from non-host peer " + senderPeerId + ".");
                    }
                    return;
                }

                if (OnRailedWireProtocol.TryDecodePlayerKillRequest(payload, out int targetPlayerEntityId))
                {
                    try
                    {
                        RemotePlayerKillRequested?.Invoke(targetPlayerEntityId);
                    }
                    catch (Exception ex)
                    {
                        _logger?.Error("NetSync: Error dispatching remote player kill for entity " + targetPlayerEntityId + ".", ex);
                    }
                }
                else
                {
                    _logger?.Warn("NetSync: Dropped malformed onrailed:combat_action payload from host.");
                }
                return;
            }

            ChannelSubscription[] snapshot;
            lock (_sync)
            {
                if (!_channels.TryGetValue(channel, out snapshot) || snapshot.Length == 0)
                {
                    return;
                }
            }

            var ctx = new NetworkMessageContext(channel, senderPeerId, isFromHost, delivery);
            for (int i = 0; i < snapshot.Length; i++)
            {
                ChannelSubscription sub = snapshot[i];
                if (sub.IsDisposed) continue;
                try
                {
                    byte[] view = snapshot.Length == 1 ? payload : (byte[])payload.Clone();
                    sub.Handler(ctx, view);
                }
                catch (Exception ex)
                {
                    _logger?.Error(
                        "NetSync: Mod '" + sub.ModId + "' threw while handling channel '" + channel + "' message.",
                        ex);
                }
            }
        }

        private static void ValidateModChannelNamespace(string modId, ResourceId channel)
        {
            if (!channel.IsValid)
            {
                throw new ArgumentException("Channel must be a valid ResourceId.", nameof(channel));
            }

            if (string.Equals(channel.Namespace, "onrailed", StringComparison.Ordinal) ||
                string.Equals(channel.Namespace, "unrailed", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "Mod '" + modId + "' cannot use reserved channel namespace '" + channel.Namespace + "'.");
            }
        }

        private IDisposable SubscribeChannel(string modId, ResourceId channel, Action<NetworkMessageContext, byte[]> handler)
        {
            ValidateModChannelNamespace(modId, channel);
            if (handler == null) throw new ArgumentNullException(nameof(handler));

            var sub = new ChannelSubscription(modId, channel, handler);
            lock (_sync)
            {
                ChannelSubscription[] existing = _channels.TryGetValue(channel, out ChannelSubscription[] arr)
                    ? arr
                    : new ChannelSubscription[0];
                var next = new ChannelSubscription[existing.Length + 1];
                Array.Copy(existing, next, existing.Length);
                next[existing.Length] = sub;
                _channels[channel] = next;
            }

            return new ChannelToken(this, sub);
        }

        private bool UnsubscribeChannel(string modId, ResourceId channel)
        {
            if (!channel.IsValid) return false;

            lock (_sync)
            {
                if (!_channels.TryGetValue(channel, out ChannelSubscription[] current) || current.Length == 0)
                {
                    return false;
                }

                var remaining = new List<ChannelSubscription>(current.Length);
                bool removed = false;
                for (int i = 0; i < current.Length; i++)
                {
                    if (string.Equals(current[i].ModId, modId, StringComparison.Ordinal))
                    {
                        current[i].MarkDisposed();
                        removed = true;
                    }
                    else
                    {
                        remaining.Add(current[i]);
                    }
                }

                if (!removed) return false;
                if (remaining.Count == 0) _channels.Remove(channel);
                else _channels[channel] = remaining.ToArray();
                return true;
            }
        }

        private void RemoveSubscription(ChannelSubscription target)
        {
            lock (_sync)
            {
                target.MarkDisposed();
                if (!_channels.TryGetValue(target.Channel, out ChannelSubscription[] current) || current.Length == 0)
                {
                    return;
                }

                var remaining = new List<ChannelSubscription>(current.Length);
                for (int i = 0; i < current.Length; i++)
                {
                    if (!ReferenceEquals(current[i], target))
                    {
                        remaining.Add(current[i]);
                    }
                }

                if (remaining.Count == 0) _channels.Remove(target.Channel);
                else _channels[target.Channel] = remaining.ToArray();
            }
        }

        private void SendOnChannel(string modId, ResourceId channel, byte[] payload, NetworkDelivery delivery, int? targetPeerId, bool toHostOnly)
        {
            byte[] safePayload = payload ?? new byte[0];
            SendOnChannel(modId, channel, new ArraySegment<byte>(safePayload, 0, safePayload.Length), delivery, targetPeerId, toHostOnly);
        }

        private void SendOnChannel(string modId, ResourceId channel, ArraySegment<byte> payload, NetworkDelivery delivery, int? targetPeerId, bool toHostOnly)
        {
            ValidateModChannelNamespace(modId, channel);

            if (!_session.RequiresMultiplayerIsolation)
            {
                throw new InvalidOperationException(
                    "Cannot transmit custom EventCode 182/183 channel packets when multiplayer lobby isolation is inactive.");
            }

            IPhotonTransportAdapter transport;
            int knownHostPeer;
            lock (_sync)
            {
                transport = _transport;
                knownHostPeer = _hostPeerId;
            }

            if (transport == null || !transport.IsConnected)
            {
                throw new InvalidOperationException("Cannot send network message while multiplayer transport is disconnected.");
            }

            byte code = delivery == NetworkDelivery.Reliable
                ? OnRailedEventCodes.ChannelReliable
                : OnRailedEventCodes.ChannelUnreliable;
            bool reliable = delivery == NetworkDelivery.Reliable;
            byte[] packet = OnRailedWireProtocol.EncodeChannelMessage(code, channel, payload);

            int localPeerId = transport.LocalPeerId;
            if (toHostOnly)
            {
                if (transport.IsHost)
                {
                    HandleChannelPacket(transport, localPeerId, code, delivery, packet, packet.Length);
                    return;
                }

                int effectiveHost = transport.HostPeerId >= 0 ? transport.HostPeerId : knownHostPeer;
                if (effectiveHost < 0)
                {
                    throw new InvalidOperationException("Cannot SendToHost before Host peer ID is established via Event 180/181 handshake.");
                }

                transport.SendToPeer(code, packet, reliable, effectiveHost);
                return;
            }

            if (targetPeerId.HasValue)
            {
                if (targetPeerId.Value == localPeerId)
                {
                    HandleChannelPacket(transport, localPeerId, code, delivery, packet, packet.Length);
                }
                else
                {
                    transport.SendToPeer(code, packet, reliable, targetPeerId.Value);
                }
                return;
            }

            transport.Broadcast(code, packet, reliable);
        }

        private IPhotonTransportAdapter GetTransport()
        {
            lock (_sync) { return _transport; }
        }

        private long ReadEpoch()
        {
            lock (_sync) { return _connectionEpoch; }
        }

        private void TryEnqueueWork(PendingWorkItem item)
        {
            if (Interlocked.Increment(ref _pendingQueueCount) > MaxPendingInboundQueue)
            {
                Interlocked.Decrement(ref _pendingQueueCount);
                _logger?.Warn("NetSync: Inbound Photon work queue full (" + MaxPendingInboundQueue + "); dropping packet.");
                return;
            }
            _inboundQueue.Enqueue(item);
        }

        private enum WorkKind : byte
        {
            Join = 1,
            Leave = 2,
            Disconnect = 3,
            Packet = 4
        }

        private struct PendingWorkItem
        {
            public WorkKind Kind;
            public int PeerId;
            public byte EventCode;
            public byte[] Data;
            public long Epoch;

            public static PendingWorkItem ForJoin(int peerId, long epoch) =>
                new PendingWorkItem { Kind = WorkKind.Join, PeerId = peerId, Epoch = epoch };

            public static PendingWorkItem ForLeave(int peerId, long epoch) =>
                new PendingWorkItem { Kind = WorkKind.Leave, PeerId = peerId, Epoch = epoch };

            public static PendingWorkItem ForDisconnect() =>
                new PendingWorkItem { Kind = WorkKind.Disconnect };

            public static PendingWorkItem ForPacket(int peerId, byte eventCode, byte[] data, long epoch) =>
                new PendingWorkItem { Kind = WorkKind.Packet, PeerId = peerId, EventCode = eventCode, Data = data, Epoch = epoch };
        }

        private sealed class ChannelSubscription
        {
            private volatile bool _disposed;
            public string ModId { get; }
            public ResourceId Channel { get; }
            public Action<NetworkMessageContext, byte[]> Handler { get; }
            public bool IsDisposed => _disposed;

            public ChannelSubscription(string modId, ResourceId channel, Action<NetworkMessageContext, byte[]> handler)
            {
                ModId = modId;
                Channel = channel;
                Handler = handler;
            }

            public void MarkDisposed() => _disposed = true;
        }

        private sealed class ChannelToken : IDisposable
        {
            private PhotonMultiplayerCoordinator _owner;
            private ChannelSubscription _sub;

            public ChannelToken(PhotonMultiplayerCoordinator owner, ChannelSubscription sub)
            {
                _owner = owner;
                _sub = sub;
            }

            public void Dispose()
            {
                PhotonMultiplayerCoordinator owner = Interlocked.Exchange(ref _owner, null);
                ChannelSubscription sub = Interlocked.Exchange(ref _sub, null);
                if (owner != null && sub != null)
                {
                    owner.RemoveSubscription(sub);
                }
            }
        }

        private sealed class ScopedNetworkService : INetworkService
        {
            private readonly PhotonMultiplayerCoordinator _root;
            private readonly string _modId;

            public ScopedNetworkService(PhotonMultiplayerCoordinator root, string modId)
            {
                _root = root;
                _modId = modId;
            }

            public bool IsConnected
            {
                get
                {
                    IPhotonTransportAdapter t = _root.GetTransport();
                    return t != null && t.IsConnected;
                }
            }

            public bool IsHost
            {
                get
                {
                    IPhotonTransportAdapter t = _root.GetTransport();
                    return t != null && t.IsHost;
                }
            }

            public int LocalPeerId
            {
                get
                {
                    IPhotonTransportAdapter t = _root.GetTransport();
                    return t != null ? t.LocalPeerId : -1;
                }
            }

            public IDisposable RegisterChannel(ResourceId channel, Action<NetworkMessageContext, byte[]> handler) =>
                _root.SubscribeChannel(_modId, channel, handler);

            public bool UnregisterChannel(ResourceId channel) =>
                _root.UnsubscribeChannel(_modId, channel);

            public void SendToHost(ResourceId channel, byte[] payload, NetworkDelivery delivery = NetworkDelivery.Reliable) =>
                _root.SendOnChannel(_modId, channel, payload, delivery, targetPeerId: null, toHostOnly: true);

            public void SendToPeer(int peerId, ResourceId channel, byte[] payload, NetworkDelivery delivery = NetworkDelivery.Reliable) =>
                _root.SendOnChannel(_modId, channel, payload, delivery, targetPeerId: peerId, toHostOnly: false);

            public void Broadcast(ResourceId channel, byte[] payload, NetworkDelivery delivery = NetworkDelivery.Reliable) =>
                _root.SendOnChannel(_modId, channel, payload, delivery, targetPeerId: null, toHostOnly: false);
        }

        private sealed class ScopedLowLevelNetworkService : ILowLevelNetworkService
        {
            private readonly PhotonMultiplayerCoordinator _root;
            private readonly string _modId;

            public ScopedLowLevelNetworkService(PhotonMultiplayerCoordinator root, string modId)
            {
                _root = root;
                _modId = modId;
            }

            public bool IsConnected
            {
                get
                {
                    IPhotonTransportAdapter t = _root.GetTransport();
                    return t != null && t.IsConnected;
                }
            }

            public bool IsHost
            {
                get
                {
                    IPhotonTransportAdapter t = _root.GetTransport();
                    return t != null && t.IsHost;
                }
            }

            public int LocalPeerId
            {
                get
                {
                    IPhotonTransportAdapter t = _root.GetTransport();
                    return t != null ? t.LocalPeerId : -1;
                }
            }

            public int MaxPayloadBytes
            {
                get { return OnRailedWireProtocol.MaxChannelPayloadBytes; }
            }

            public IDisposable RegisterHandler(ushort subChannelId, LowLevelRawMessageHandler handler)
            {
                if (handler == null) throw new ArgumentNullException(nameof(handler));
                var channel = BuildSubChannelId(subChannelId);
                return _root.SubscribeChannel(_modId, channel, (ctx, data) =>
                {
                    var rawCtx = new LowLevelRawMessageContext(_modId, subChannelId, ctx.SenderPeerId, ctx.IsFromHost, ctx.Delivery);
                    byte[] safe = data ?? new byte[0];
                    handler(rawCtx, new ArraySegment<byte>(safe, 0, safe.Length));
                });
            }

            public bool UnregisterHandler(ushort subChannelId) =>
                _root.UnsubscribeChannel(_modId, BuildSubChannelId(subChannelId));

            public void SendToHost(ushort subChannelId, ArraySegment<byte> payload, NetworkDelivery delivery) =>
                _root.SendOnChannel(_modId, BuildSubChannelId(subChannelId), payload, delivery, targetPeerId: null, toHostOnly: true);

            public void SendToPeer(int peerId, ushort subChannelId, ArraySegment<byte> payload, NetworkDelivery delivery) =>
                _root.SendOnChannel(_modId, BuildSubChannelId(subChannelId), payload, delivery, targetPeerId: peerId, toHostOnly: false);

            public void Broadcast(ushort subChannelId, ArraySegment<byte> payload, NetworkDelivery delivery) =>
                _root.SendOnChannel(_modId, BuildSubChannelId(subChannelId), payload, delivery, targetPeerId: null, toHostOnly: false);

            private ResourceId BuildSubChannelId(ushort subChannelId) =>
                new ResourceId(_modId, "ll_raw/" + subChannelId);
        }
    }
}
