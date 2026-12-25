using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using OnRailed.Api;
using OnRailed.GameBridge.Symbols;
using OnRailed.Runtime;
using OnRailed.Runtime.Network;

namespace OnRailed.GameBridge.Network
{
    internal sealed class GamePhotonTransportBridge : IPhotonTransportAdapter
    {
        private const byte PhotonInternalStatusFloor = 210;
        private const byte PhotonEventLeave = 254;
        private const byte PhotonEventJoin = 255;

        private static RuntimeSession _session;
        private static IModLogger _logger;
        private static GamePhotonTransportBridge _activeBridge;
        private static readonly int[] EmptyPeerIds = new int[0];

        private readonly List<int> _polledPeerIds = new List<int>(8);
        private int _pollFrameCounter;
        private bool _lastPollInRoom;

        private readonly Type _photonTransportType;
        private readonly MethodInfo _getTransportMethod;
        private readonly MethodInfo _isHostMethod;
        private readonly MethodInfo _getLocalPeerIdMethod;
        private readonly MethodInfo _getRoomPeersMethod;
        private readonly FieldInfo _peerIdField;
        private readonly FieldInfo _peerIsHostField;
        private readonly MethodInfo _sendToPeerMethod;
        private readonly MethodInfo _sendBroadcastMethod;
        private readonly MethodInfo _disconnectMethod;

        private GamePhotonTransportBridge(SymbolBindingManager symbols)
        {
            _photonTransportType = symbols.ResolveType(SymbolKeys.Types.PhotonTransport);
            _getTransportMethod = symbols.ResolveMethod(SymbolKeys.Methods.GameGetTransport);
            _isHostMethod = symbols.ResolveMethod(SymbolKeys.Methods.PhotonIsHost);
            _getLocalPeerIdMethod = symbols.ResolveMethod(SymbolKeys.Methods.PhotonGetLocalPeerId);
            _getRoomPeersMethod = symbols.ResolveMethod(SymbolKeys.Methods.PhotonGetRoomPeers);
            _peerIdField = symbols.ResolveField(SymbolKeys.Fields.PhotonRoomPeerId);
            _peerIsHostField = symbols.ResolveField(SymbolKeys.Fields.PhotonRoomPeerIsHost);
            _sendToPeerMethod = symbols.ResolveMethod(SymbolKeys.Methods.PhotonSendToPeer);
            _sendBroadcastMethod = symbols.ResolveMethod(SymbolKeys.Methods.PhotonSendBroadcast);
            _disconnectMethod = symbols.ResolveMethod(SymbolKeys.Methods.PhotonDisconnect);
        }

        internal static int Install(
            Harmony harmony,
            RuntimeSession session,
            SymbolBindingManager symbols,
            IModLogger logger,
            out bool essentialOk)
        {
            _session = session;
            _logger = logger;

            var adapter = new GamePhotonTransportBridge(symbols);
            _activeBridge = adapter;
            session.Multiplayer.AttachTransport(adapter);

            // When no multiplayer-isolated mods ("both"/"host") are loaded, leave vanilla Photon rooms 100% untouched.
            if (!session.RequiresMultiplayerIsolation)
            {
                essentialOk = true;
                logger?.Info("PhotonSync: Inactive (no multiplayer-isolated mods loaded; vanilla room traffic untouched).");
                return 0;
            }

            int patched = 0;

            MethodInfo onEvent = symbols.ResolveMethod(SymbolKeys.Methods.PhotonOnEventCallback);
            bool eventOk = MethodLookup.TryPatch(
                harmony,
                onEvent,
                prefix: new HarmonyMethod(typeof(GamePhotonTransportBridge), nameof(OnPhotonEventCallbackPrefix)),
                postfix: new HarmonyMethod(typeof(GamePhotonTransportBridge), nameof(OnPhotonEventCallbackPostfix)),
                logger,
                "PhotonSync: " + symbols.DescribeMethod(SymbolKeys.Methods.PhotonOnEventCallback) + " [EventCodes 180..183 & room join/leave]");
            if (eventOk)
            {
                patched++;
            }

            MethodInfo disconnect = symbols.ResolveMethod(SymbolKeys.Methods.PhotonDisconnect);
            bool disconnectOk = MethodLookup.TryPatch(
                harmony,
                disconnect,
                prefix: null,
                postfix: new HarmonyMethod(typeof(GamePhotonTransportBridge), nameof(OnPhotonDisconnectPostfix)),
                logger,
                "PhotonSync: " + symbols.DescribeMethod(SymbolKeys.Methods.PhotonDisconnect) + " [reset session registry & config overrides]");
            if (disconnectOk)
            {
                patched++;
            }

            essentialOk = eventOk &&
                          disconnectOk &&
                          adapter._photonTransportType != null &&
                          adapter._getTransportMethod != null &&
                          adapter._isHostMethod != null &&
                          adapter._getLocalPeerIdMethod != null &&
                          adapter._getRoomPeersMethod != null &&
                          adapter._peerIdField != null &&
                          adapter._peerIsHostField != null &&
                          adapter._sendToPeerMethod != null &&
                          adapter._sendBroadcastMethod != null &&
                          adapter._disconnectMethod != null;

            return patched;
        }

        public bool IsConnected => GetTransportInstance() != null && LocalPeerId >= 0;

        public bool IsHost
        {
            get
            {
                object transport = GetTransportInstance();
                if (transport == null || _isHostMethod == null) return false;
                try
                {
                    return (bool)_isHostMethod.Invoke(transport, null);
                }
                catch
                {
                    return false;
                }
            }
        }

        public int LocalPeerId
        {
            get
            {
                object transport = GetTransportInstance();
                if (transport == null || _getLocalPeerIdMethod == null) return -1;
                try
                {
                    return (int)_getLocalPeerIdMethod.Invoke(transport, null);
                }
                catch
                {
                    return -1;
                }
            }
        }

        public int HostPeerId
        {
            get
            {
                object transport = GetTransportInstance();
                if (transport == null || _getRoomPeersMethod == null || _peerIdField == null || _peerIsHostField == null)
                {
                    return -1;
                }

                try
                {
                    if (_getRoomPeersMethod.Invoke(transport, null) is IEnumerable peers)
                    {
                        foreach (object peer in peers)
                        {
                            if (peer != null && (bool)_peerIsHostField.GetValue(peer))
                            {
                                return (int)_peerIdField.GetValue(peer);
                            }
                        }
                    }
                }
                catch
                {
                }
                return -1;
            }
        }

        internal static void PollActiveTransport(double elapsedSeconds)
        {
            GamePhotonTransportBridge bridge = _activeBridge;
            RuntimeSession session = _session;
            if (bridge == null || session == null || !session.RequiresMultiplayerIsolation)
            {
                return;
            }

            bridge.PollRoomMembership(session, elapsedSeconds);
        }

        private void PollRoomMembership(RuntimeSession session, double elapsedSeconds)
        {
            object transport = GetTransportInstance();
            int localPeerId = -1;
            if (transport != null && _getLocalPeerIdMethod != null)
            {
                try { localPeerId = (int)_getLocalPeerIdMethod.Invoke(transport, null); }
                catch { localPeerId = -1; }
            }

            bool inRoomNow = transport != null && localPeerId >= 0;
            if (!inRoomNow)
            {
                if (_lastPollInRoom)
                {
                    _lastPollInRoom = false;
                    _pollFrameCounter = 0;
                    _polledPeerIds.Clear();
                    session.Multiplayer.SyncRoomMembership(false, -1, false, -1, EmptyPeerIds, elapsedSeconds);
                }
                return;
            }

            // On transition into a room, poll immediately; thereafter sample room peers every 5 frames (~12Hz)
            // to match PhotonTransport::B()'s periodic BMJ refresh cadence with negligible GC overhead.
            bool justEntered = !_lastPollInRoom;
            _lastPollInRoom = true;
            _pollFrameCounter++;
            if (!justEntered && (_pollFrameCounter % 5) != 0)
            {
                return;
            }

            bool isHost = false;
            if (_isHostMethod != null)
            {
                try { isHost = (bool)_isHostMethod.Invoke(transport, null); }
                catch { isHost = false; }
            }

            int hostPeerId = -1;
            _polledPeerIds.Clear();
            if (_getRoomPeersMethod != null && _peerIdField != null && _peerIsHostField != null)
            {
                try
                {
                    if (_getRoomPeersMethod.Invoke(transport, null) is IEnumerable peers)
                    {
                        foreach (object peer in peers)
                        {
                            if (peer == null) continue;
                            int pid = (int)_peerIdField.GetValue(peer);
                            _polledPeerIds.Add(pid);
                            if ((bool)_peerIsHostField.GetValue(peer))
                            {
                                hostPeerId = pid;
                            }
                        }
                    }
                }
                catch
                {
                    _polledPeerIds.Clear();
                }
            }

            // Multiply elapsedSeconds by 5 when sampling every 5 frames so retry timers track real wall time accurately.
            double effectiveDt = justEntered ? elapsedSeconds : elapsedSeconds * 5.0;
            session.Multiplayer.SyncRoomMembership(true, localPeerId, isHost, hostPeerId, _polledPeerIds, effectiveDt);
        }

        public void SendToPeer(byte eventCode, byte[] data, bool reliable, int targetPeerId)
        {
            object transport = GetTransportInstance();
            if (transport == null || _sendToPeerMethod == null) return;
            byte[] payload = data ?? new byte[0];
            try
            {
                _sendToPeerMethod.Invoke(transport, new object[]
                {
                    eventCode,
                    payload,
                    0,
                    payload.Length,
                    reliable,
                    targetPeerId
                });
            }
            catch (Exception ex)
            {
                _logger?.Error("PhotonSync: SendToPeer failed (eventCode=" + eventCode + ", targetPeer=" + targetPeerId + ", bytes=" + payload.Length + ").", ex);
            }
        }

        public void Broadcast(byte eventCode, byte[] data, bool reliable)
        {
            object transport = GetTransportInstance();
            if (transport == null || _sendBroadcastMethod == null) return;
            byte[] payload = data ?? new byte[0];
            try
            {
                _sendBroadcastMethod.Invoke(transport, new object[]
                {
                    eventCode,
                    payload,
                    0,
                    payload.Length,
                    reliable
                });
            }
            catch (Exception ex)
            {
                _logger?.Error("PhotonSync: Broadcast failed (eventCode=" + eventCode + ", bytes=" + payload.Length + ").", ex);
            }
        }

        public void Disconnect()
        {
            object transport = GetTransportInstance();
            if (transport == null || _disconnectMethod == null) return;
            try
            {
                _disconnectMethod.Invoke(transport, null);
            }
            catch (Exception ex)
            {
                _logger?.Warn("PhotonSync: Error invoking native Photon disconnect: " + ex.Message);
            }
        }

        private object GetTransportInstance()
        {
            if (_getTransportMethod == null || _photonTransportType == null) return null;
            try
            {
                object instance = _getTransportMethod.Invoke(null, null);
                return instance != null && _photonTransportType.IsInstanceOfType(instance)
                    ? instance
                    : null;
            }
            catch
            {
                return null;
            }
        }

        private static bool OnPhotonEventCallbackPrefix(int __0, byte __1, byte[] __2, int __3)
        {
            // Drop all gameplay/replication events (< 210) from peers rejected by Event 180 handshake
            if (__1 < PhotonInternalStatusFloor && _session != null && _session.Multiplayer.IsPeerRejected(__0))
            {
                return false;
            }

            if (!OnRailedEventCodes.IsReservedOnRailedCode(__1))
            {
                return true;
            }

            try
            {
                _session?.Multiplayer.EnqueueIncomingPhotonEvent(__0, __1, __2, __3);
            }
            catch (Exception ex)
            {
                _logger?.Error("PhotonSync: Unhandled error enqueueing EventCode " + __1 + ".", ex);
            }

            return false;
        }

        private static void OnPhotonEventCallbackPostfix(int __0, byte __1)
        {
            if (_session == null) return;

            try
            {
                if (__1 == PhotonEventJoin)
                {
                    _session.Multiplayer.EnqueuePeerJoined(__0);
                }
                else if (__1 == PhotonEventLeave)
                {
                    _session.Multiplayer.EnqueuePeerLeft(__0);
                }
            }
            catch (Exception ex)
            {
                _logger?.Error("PhotonSync: Error enqueueing room join/leave event (" + __1 + ") for peer " + __0 + ".", ex);
            }
        }

        private static void OnPhotonDisconnectPostfix()
        {
            try
            {
                _session?.Multiplayer.EnqueueDisconnected();
            }
            catch (Exception ex)
            {
                _logger?.Error("PhotonSync: Error enqueueing disconnect cleanup.", ex);
            }
        }
    }
}
