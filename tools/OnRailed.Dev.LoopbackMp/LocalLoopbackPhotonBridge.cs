using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using HarmonyLib;
using OnRailed.Api;
using OnRailed.Api.LowLevel;

namespace OnRailed.Dev.LoopbackMp
{
    /// <summary>
    /// Opt-in developer-only localhost (127.0.0.1) TCP loopback replacement for Unrailed's native PhotonBridge (a.aP).
    /// Activated ONLY when environment variable <c>ONRAILED_LOOPBACK</c> is set (e.g. "host" or "client").
    /// Leaves normal production play 100% untouched when unset, while letting a single PC run Host + Client
    /// windows through Unrailed's full real k.kq / N.NB / LobbyGuard / GamePhotonTransportBridge pipeline.
    /// </summary>
    public static class LocalLoopbackPhotonBridge
    {
        public const string EnvModeVar = "ONRAILED_LOOPBACK";
        public const string EnvPortVar = "ONRAILED_LOOPBACK_PORT";
        public const int DefaultPort = 29456;

        // a.am enum integer values (verified from UnrailedPC.dll):
        // EE=0, Ee=1, EF=2, Ef=3, EG=4 (ConnectedToMaster), Eg=5, EH=6 (InRoom), Eh=7, EI=8, Ei=9, EJ=10 (Disconnected)
        private const int StateConnectedToMaster = 4;
        private const int StateInRoom = 6;
        private const int StateDisconnected = 10;

        private const int MaxFrameBytes = 4 * 1024 * 1024;
        private const int PlayerDataLength = 84;
        private const string FallbackRoomName = "_onrailed_roomLOOP";

        private const byte MsgHello = 1;
        private const byte MsgHelloAck = 2;
        private const byte MsgPeerSnapshot = 3;
        private const byte MsgRoomState = 4;
        private const byte MsgPlayerData = 5;
        private const byte MsgRaiseEvent = 6;

        private static readonly object StateLock = new object();
        private static readonly ConcurrentQueue<InboundEvent> InboundEvents = new ConcurrentQueue<InboundEvent>();
        private static readonly Dictionary<int, PeerRecord> Peers = new Dictionary<int, PeerRecord>();
        private static readonly Dictionary<int, ClientConnection> HostClients = new Dictionary<int, ClientConnection>();

        private static IModLogger _logger;
        private static string _role;
        private static bool _isHostRole;
        private static int _port = DefaultPort;
        private static string _localNick = "LoopbackPlayer";
        private static string _localUserId = "loopback_player";
        private static byte[] _localPlayerData = new byte[PlayerDataLength];

        private static int _state = StateDisconnected;
        private static int _localPeerId = -1;
        private static RoomRecord _room = new RoomRecord();
        private static int _nextPeerId = 2;

        // Networking objects
        private static TcpListener _listener;
        private static Thread _acceptThread;
        private static TcpClient _clientTcp;
        private static NetworkStream _clientStream;
        private static Thread _clientReadThread;
        private static readonly object ClientWriteLock = new object();
        private static volatile bool _running;

        // Cached UnrailedPC reflection handles for a.aP / a.an / a.aO / a.am / k.kq
        private static Type _stateEnumType;
        private static FieldInfo _eyCallbackField;
        private static FieldInfo _kqRegionField;
        private static Type _anType;
        private static FieldInfo _anPeerIdField;
        private static MethodInfo _anSetNickMethod;
        private static MethodInfo _anSetUserIdMethod;
        private static MethodInfo _anSetPlayerDataMethod;
        private static MethodInfo _anSetIsMasterMethod;
        private static MethodInfo _anSetIsLocalMethod;
        private static MethodInfo _anSetIsFriendMethod;
        private static ConstructorInfo _kvpPeerCtor;
        private static Type _peerListType;
        private static MethodInfo _peerListAddMethod;

        private static Type _aoType;
        private static MethodInfo _aoSetNameMethod;
        private static MethodInfo _aoSetOpenMethod;
        private static MethodInfo _aoSetVisibleMethod;
        private static FieldInfo _aoMasterField;
        private static FieldInfo _aoVersionField;
        private static FieldInfo _aoMaxPlayersField;
        private static FieldInfo _aoGameModeField;
        private static FieldInfo _aoDifficultyField;
        private static FieldInfo _aoPlayerCountField;
        private static FieldInfo _aoBiomeField;
        private static FieldInfo _aoScoreField;

        private static bool _initialized;

        public static bool IsEnabled => !string.IsNullOrWhiteSpace(GetRoleRaw());

        public static bool IsHostRole => string.Equals(GetSanitizedRole(), "host", StringComparison.OrdinalIgnoreCase);

        public static string GetSanitizedRole()
        {
            string raw = GetRoleRaw();
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            var sb = new StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (char.IsLetterOrDigit(c) || c == '_' || c == '-')
                {
                    sb.Append(char.ToLowerInvariant(c));
                }
            }
            return sb.ToString();
        }

        public static string WindowTitleTag
        {
            get
            {
                string r = GetSanitizedRole();
                if (string.IsNullOrEmpty(r)) return string.Empty;
                return _isHostRole
                    ? " [LOOPBACK HOST :" + _port + "]"
                    : " [LOOPBACK " + r.ToUpperInvariant() + " :" + _port + "]";
            }
        }

        private static string GetRoleRaw()
        {
            try { return Environment.GetEnvironmentVariable(EnvModeVar); }
            catch { return null; }
        }

        public static int Install(Harmony harmony, ILowLevelSymbolResolver symbols, IModLogger logger)
        {
            string role = GetSanitizedRole();
            if (string.IsNullOrEmpty(role) || harmony == null || symbols == null)
            {
                return 0;
            }

            _logger = logger;
            _role = role;
            _isHostRole = string.Equals(role, "host", StringComparison.OrdinalIgnoreCase);
            _port = ParsePort();
            _localNick = _isHostRole ? "LoopbackHost" : ("Loopback_" + role);
            _localUserId = "onrailed_loopback_" + role;

            Type apType = symbols.TryResolveType("PhotonBridge", out Type tAp) ? tAp : symbols.GameAssembly?.GetType("a.aP", false);
            Type kqType = symbols.TryResolveType("PhotonTransport", out Type tKq) ? tKq : symbols.GameAssembly?.GetType("k.kq", false);
            _aoType = symbols.TryResolveType("PhotonRoomInfo", out Type tAo) ? tAo : symbols.GameAssembly?.GetType("a.aO", false);
            if (apType == null || kqType == null || _aoType == null)
            {
                logger?.Error("LoopbackPhoton: Core Photon symbols missing; cannot install loopback transport.");
                return 0;
            }

            if (!ResolveStructHandles(apType, kqType))
            {
                logger?.Error("LoopbackPhoton: Failed resolving a.an / a.aO / a.am reflection handles.");
                return 0;
            }

            int patched = 0;
            // Use Priority.Low on methods that LobbyGuard also prefixes (opJoinOrCreateRoom, opJoinRoom, setRoomSettings)
            // so LobbyGuard still runs first and normalizes room names just like live multiplayer!
            patched += PatchPrefix(harmony, apType.GetMethod("B", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null), nameof(IsInitializedPrefix), Priority.Normal);
            patched += PatchPrefix(harmony, apType.GetMethod("A", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(string), typeof(string) }, null), nameof(InitPrefix), Priority.Low);
            patched += PatchPrefix(harmony, apType.GetMethod("A", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(string) }, null), nameof(PingRegionPrefix), Priority.Normal);
            patched += PatchPrefix(harmony, apType.GetMethod("b", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null), nameof(DisposePrefix), Priority.Normal);
            patched += PatchPrefix(harmony, apType.GetMethod("C", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null), nameof(DisconnectPrefix), Priority.Normal);
            patched += PatchPrefix(harmony, apType.GetMethod("c", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null), nameof(GetStatePrefix), Priority.Normal);
            patched += PatchPrefix(harmony, apType.GetMethod("d", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null), nameof(ServicePrefix), Priority.Normal);
            patched += PatchPrefix(harmony, apType.GetMethod("e", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null), nameof(LeaveRoomPrefix), Priority.Normal);
            patched += PatchPrefix(harmony, apType.GetMethod("F", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null), nameof(GetIdInRoomPrefix), Priority.Normal);
            patched += PatchPrefix(harmony, apType.GetMethod("f", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null), nameof(GetLocalPlayerPrefix), Priority.Normal);
            patched += PatchPrefix(harmony, apType.GetMethod("G", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null), nameof(GetPlayersInRoomPrefix), Priority.Normal);
            patched += PatchPrefix(harmony, apType.GetMethod("g", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null), nameof(GetCurrentRoomPrefix), Priority.Normal);

            // Connect / Room / Event / PlayerData wrappers on a.aP
            MethodInfo[] allAp = apType.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);
            for (int i = 0; i < allAp.Length; i++)
            {
                MethodInfo m = allAp[i];
                ParameterInfo[] ps = m.GetParameters();
                if (m.Name == "A" && m.ReturnType == typeof(bool) && ps.Length == 7 && ps[0].ParameterType == typeof(string))
                {
                    patched += PatchPrefix(harmony, m, nameof(ConnectRegionMasterPrefix), Priority.Normal);
                }
                else if (m.Name == "A" && m.ReturnType == typeof(bool) && ps.Length == 6 && ps[0].ParameterType == typeof(string) && ps[1].ParameterType == typeof(string))
                {
                    patched += PatchPrefix(harmony, m, nameof(ConnectNameServerPrefix), Priority.Normal);
                }
                else if (m.Name == "A" && m.ReturnType == typeof(bool) && ps.Length == 6 && ps[0].ParameterType == typeof(string) && ps[1].ParameterType == typeof(bool))
                {
                    patched += PatchPrefix(harmony, m, nameof(OpJoinOrCreateRoomPrefix), Priority.Low);
                }
                else if (m.Name == "a" && m.ReturnType == typeof(bool) && ps.Length == 1 && ps[0].ParameterType == typeof(string))
                {
                    patched += PatchPrefix(harmony, m, nameof(OpJoinRoomPrefix), Priority.Low);
                }
                else if (m.Name == "B" && m.ReturnType == typeof(bool) && ps.Length == 1 && ps[0].ParameterType == typeof(string))
                {
                    patched += PatchPrefix(harmony, m, nameof(OpJoinRandomRoomPrefix), Priority.Low);
                }
                else if (m.Name == "A" && m.ReturnType == typeof(bool) && ps.Length == 8 && ps[0].ParameterType == typeof(string))
                {
                    patched += PatchPrefix(harmony, m, nameof(SetRoomSettingsPrefix), Priority.Low);
                }
                else if (m.Name == "A" && m.ReturnType == typeof(bool) && ps.Length == 2 && ps[0].ParameterType == typeof(int) && ps[1].ParameterType == typeof(int))
                {
                    patched += PatchPrefix(harmony, m, nameof(SetRoomPlayerCountAndScorePrefix), Priority.Normal);
                }
                else if (m.Name == "A" && m.ReturnType == typeof(bool) && ps.Length == 5 && ps[0].ParameterType == typeof(byte) && ps[1].ParameterType == typeof(byte[]))
                {
                    patched += PatchPrefix(harmony, m, nameof(OpRaiseEventPrefix), Priority.Normal);
                }
                else if (m.Name == "A" && m.ReturnType == typeof(void) && ps.Length == 1 && ps[0].ParameterType == typeof(byte[]))
                {
                    patched += PatchPrefix(harmony, m, nameof(SetLocalPlayerDataPrefix), Priority.Normal);
                }
            }

            // Bypass Steam ticket / NameServer region ping on k.kq
            // IMPORTANT: Do NOT patch k.kq::A(string, bool) at Phase 2 (before H.HR singleton exists),
            // because its body instantiates L.LK whose static .cctor calls new L.Lz(-1,-1) -> i.iZ..ctor() -> HR.A().F()!
            // Instead, k.kq::A(string, bool) runs untouched and hits KqTicketPrefix + ConnectNameServerPrefix cleanly.
            MethodInfo kqTicket = kqType.GetMethod("B", BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { typeof(bool) }, null);
            patched += PatchPrefix(harmony, kqTicket, nameof(KqTicketPrefix), Priority.Normal);

            MethodInfo kqPingRegions = kqType.GetMethod("A", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(Action<bool>) }, null);
            patched += PatchPrefix(harmony, kqPingRegions, nameof(KqPingRegionsPrefix), Priority.Normal);

            MethodInfo kqGetRegion = kqType.GetMethod("I", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
            patched += PatchPrefix(harmony, kqGetRegion, nameof(KqGetRegionPrefix), Priority.Normal);

            _initialized = true;
            _state = StateConnectedToMaster;
            AppDomain.CurrentDomain.ProcessExit += (s, e) => ShutdownNetworking();

            logger?.Warn(
                "LoopbackPhoton: DEV MODE ACTIVE (role=" + _role +
                ", endpoint=127.0.0.1:" + _port +
                ", patched=" + patched + "). Live Photon Cloud is bypassed.");
            return patched;
        }

        private static int ParsePort()
        {
            try
            {
                string raw = Environment.GetEnvironmentVariable(EnvPortVar);
                if (!string.IsNullOrWhiteSpace(raw) && int.TryParse(raw.Trim(), out int p) && p >= 1024 && p <= 65535)
                {
                    return p;
                }
            }
            catch { }
            return DefaultPort;
        }

        private static bool ResolveStructHandles(Type apType, Type kqType)
        {
            _eyCallbackField = apType.GetField("Ey", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _kqRegionField = kqType.GetField("Blw", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

            MethodInfo getState = apType.GetMethod("c", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
            _stateEnumType = getState?.ReturnType;

            MethodInfo getLocal = apType.GetMethod("f", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
            _anType = getLocal?.ReturnType;

            if (_eyCallbackField == null || _stateEnumType == null || _anType == null || _aoType == null)
            {
                return false;
            }

            _anPeerIdField = _anType.GetField("En", BindingFlags.Instance | BindingFlags.Public);
            _anSetNickMethod = _anType.GetMethod("A", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(string) }, null);
            _anSetUserIdMethod = _anType.GetMethod("a", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(string) }, null);
            _anSetPlayerDataMethod = _anType.GetMethod("A", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(byte[]) }, null);
            _anSetIsMasterMethod = _anType.GetMethod("A", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(bool) }, null);
            _anSetIsLocalMethod = _anType.GetMethod("a", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(bool) }, null);
            _anSetIsFriendMethod = _anType.GetMethod("B", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(bool) }, null);

            Type kvpType = typeof(KeyValuePair<,>).MakeGenericType(typeof(int), _anType);
            _kvpPeerCtor = kvpType.GetConstructor(new[] { typeof(int), _anType });
            _peerListType = typeof(List<>).MakeGenericType(kvpType);
            _peerListAddMethod = _peerListType.GetMethod("Add", new[] { kvpType });

            _aoSetNameMethod = _aoType.GetMethod("A", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(string) }, null);
            _aoSetOpenMethod = _aoType.GetMethod("A", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(bool) }, null);
            _aoSetVisibleMethod = _aoType.GetMethod("a", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(bool) }, null);
            _aoMasterField = _aoType.GetField("EQ", BindingFlags.Instance | BindingFlags.Public);
            _aoVersionField = _aoType.GetField("Eq", BindingFlags.Instance | BindingFlags.Public);
            _aoMaxPlayersField = _aoType.GetField("ER", BindingFlags.Instance | BindingFlags.Public);
            _aoGameModeField = _aoType.GetField("Er", BindingFlags.Instance | BindingFlags.Public);
            _aoDifficultyField = _aoType.GetField("ES", BindingFlags.Instance | BindingFlags.Public);
            _aoPlayerCountField = _aoType.GetField("Es", BindingFlags.Instance | BindingFlags.Public);
            _aoBiomeField = _aoType.GetField("ET", BindingFlags.Instance | BindingFlags.Public);
            _aoScoreField = _aoType.GetField("Et", BindingFlags.Instance | BindingFlags.Public);

            return _anPeerIdField != null &&
                   _anSetNickMethod != null &&
                   _anSetUserIdMethod != null &&
                   _anSetPlayerDataMethod != null &&
                   _anSetIsMasterMethod != null &&
                   _anSetIsLocalMethod != null &&
                   _kvpPeerCtor != null &&
                   _peerListAddMethod != null &&
                   _aoSetNameMethod != null &&
                   _aoMasterField != null;
        }

        private static int PatchPrefix(Harmony harmony, MethodInfo target, string prefixName, int priority)
        {
            if (target == null) return 0;
            try
            {
                var hm = new HarmonyMethod(typeof(LocalLoopbackPhotonBridge), prefixName) { priority = priority };
                harmony.Patch(target, prefix: hm);
                return 1;
            }
            catch (Exception ex)
            {
                _logger?.Error("LoopbackPhoton: Failed patching " + target.DeclaringType.FullName + "::" + target.Name + ".", ex);
                return 0;
            }
        }

        // ---- Harmony Prefixes on k.kq & a.aP ----

        private static bool KqGetRegionPrefix(object __instance, ref string __result)
        {
            string cur = null;
            try { cur = _kqRegionField?.GetValue(__instance) as string; }
            catch { }
            __result = string.IsNullOrEmpty(cur) ? "jp" : cur;
            return false;
        }

        private static bool KqTicketPrefix(ref string __result)
        {
            __result = "ticket=onrailed_loopback_" + _role;
            return false;
        }

        private static bool KqPingRegionsPrefix(Action<bool> __0)
        {
            try { __0?.Invoke(true); }
            catch { }
            return false;
        }

        private static bool IsInitializedPrefix(ref bool __result)
        {
            __result = _initialized;
            return false;
        }

        private static bool InitPrefix(ref bool __result)
        {
            _initialized = true;
            __result = true;
            return false;
        }

        private static bool PingRegionPrefix()
        {
            return false;
        }

        private static bool DisposePrefix()
        {
            ShutdownNetworking();
            return false;
        }

        private static bool DisconnectPrefix()
        {
            ShutdownNetworking();
            lock (StateLock)
            {
                _state = StateDisconnected;
            }
            return false;
        }

        private static bool ConnectRegionMasterPrefix(ref bool __result)
        {
            lock (StateLock)
            {
                if (_state != StateInRoom) _state = StateConnectedToMaster;
            }
            __result = true;
            return false;
        }

        private static bool ConnectNameServerPrefix(ref bool __result)
        {
            lock (StateLock)
            {
                if (_state != StateInRoom) _state = StateConnectedToMaster;
            }
            __result = true;
            return false;
        }

        private static bool GetStatePrefix(ref object __result)
        {
            int st;
            lock (StateLock) { st = _state; }
            __result = Enum.ToObject(_stateEnumType, st);
            return false;
        }

        private static bool ServicePrefix(object __instance)
        {
            if (__instance == null || _eyCallbackField == null) return false;
            Delegate ey = _eyCallbackField.GetValue(__instance) as Delegate;
            if (ey == null) return false;

            int processed = 0;
            while (processed < 512 && InboundEvents.TryDequeue(out InboundEvent ev))
            {
                processed++;
                try
                {
                    Delegate[] list = ey.GetInvocationList();
                    var args = new object[] { ev.SenderPeerId, ev.EventCode, ev.Payload, ev.Payload.Length };
                    for (int i = 0; i < list.Length; i++)
                    {
                        list[i].DynamicInvoke(args);
                    }
                }
                catch (Exception ex)
                {
                    Exception inner = ex is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex;
                    _logger?.Error("LoopbackPhoton: Error dispatching inbound event " + ev.EventCode + " from peer " + ev.SenderPeerId + ".", inner);
                }
            }
            return false;
        }

        private static bool OpJoinOrCreateRoomPrefix(string __0, bool __1, int __2, int __3, int __4, int __5, ref bool __result)
        {
            if (!_isHostRole)
            {
                // Even if the developer accidentally clicked "Create" in the Client window, connect to local Host!
                __result = StartClientJoin(__0);
                return false;
            }

            __result = StartHostRoom(
                string.IsNullOrEmpty(__0) || __0.Length < 4 ? FallbackRoomName : __0,
                isOpen: __1,
                maxPlayers: __2 > 0 ? __2 : 4,
                version: __3 > 0 ? __3 : 14,
                gameMode: __5);
            return false;
        }

        private static bool OpJoinRoomPrefix(string __0, ref bool __result)
        {
            if (_isHostRole)
            {
                __result = StartHostRoom(
                    string.IsNullOrEmpty(__0) || __0.Length < 4 ? FallbackRoomName : __0,
                    isOpen: true,
                    maxPlayers: 4,
                    version: 14,
                    gameMode: 0);
                return false;
            }

            __result = StartClientJoin(__0);
            return false;
        }

        private static bool OpJoinRandomRoomPrefix(string __0, ref bool __result)
        {
            if (_isHostRole)
            {
                __result = StartHostRoom(FallbackRoomName, isOpen: true, maxPlayers: 4, version: 14, gameMode: 0);
                return false;
            }

            __result = StartClientJoin(FallbackRoomName);
            return false;
        }

        private static bool SetRoomSettingsPrefix(string __0, bool __1, bool __2, int __3, int __4, int __5, int __6, int __7, ref bool __result)
        {
            RoomRecord snapshot;
            lock (StateLock)
            {
                if (!string.IsNullOrEmpty(__0) && __0.Length >= 4) _room.Name = __0;
                _room.IsOpen = __1;
                _room.IsVisible = __2;
                _room.PlayerCount = __3;
                _room.GameMode = __4;
                _room.Difficulty = __5;
                _room.Biome = __6;
                _room.Score = __7;
                snapshot = _room.Clone();
            }

            if (_isHostRole)
            {
                BroadcastRoomStateFromHost(snapshot);
            }
            __result = true;
            return false;
        }

        private static bool SetRoomPlayerCountAndScorePrefix(int __0, int __1, ref bool __result)
        {
            RoomRecord snapshot;
            lock (StateLock)
            {
                _room.PlayerCount = __0;
                _room.Score = __1;
                snapshot = _room.Clone();
            }

            if (_isHostRole)
            {
                BroadcastRoomStateFromHost(snapshot);
            }
            __result = true;
            return false;
        }

        private static bool LeaveRoomPrefix(ref bool __result)
        {
            ShutdownNetworking();
            lock (StateLock)
            {
                _state = StateConnectedToMaster;
            }
            __result = true;
            return false;
        }

        private static bool GetIdInRoomPrefix(ref int __result)
        {
            lock (StateLock)
            {
                __result = _state == StateInRoom ? _localPeerId : -1;
            }
            return false;
        }

        private static bool OpRaiseEventPrefix(byte __0, byte[] __1, int __2, bool __3, int __4, ref bool __result)
        {
            int count = __1 == null ? 0 : Math.Max(0, Math.Min(__2, __1.Length));
            var payload = new byte[count];
            if (count > 0) Buffer.BlockCopy(__1, 0, payload, 0, count);

            int localPeer;
            lock (StateLock)
            {
                if (_state != StateInRoom || _localPeerId < 0)
                {
                    __result = false;
                    return false;
                }
                localPeer = _localPeerId;
            }

            if (_isHostRole)
            {
                RouteEventOnHost(localPeer, __4, __0, payload);
                __result = true;
            }
            else
            {
                __result = SendFrameFromClient(EncodeRaiseEvent(localPeer, __4, __0, payload));
            }
            return false;
        }

        private static bool SetLocalPlayerDataPrefix(byte[] __0)
        {
            var copy = NormalizePlayerData(__0);
            int localPeer;
            bool inRoom;
            lock (StateLock)
            {
                _localPlayerData = copy;
                localPeer = _localPeerId;
                inRoom = _state == StateInRoom && localPeer >= 0;
                if (inRoom && Peers.TryGetValue(localPeer, out PeerRecord self))
                {
                    self.PlayerData = copy;
                }
            }

            if (inRoom)
            {
                if (_isHostRole)
                {
                    BroadcastPeerSnapshotFromHost();
                }
                else
                {
                    SendFrameFromClient(EncodePlayerDataUpdate(localPeer, copy));
                }
            }
            return false;
        }

        private static bool GetLocalPlayerPrefix(ref object __result)
        {
            PeerRecord rec;
            int localPeer;
            lock (StateLock)
            {
                localPeer = _localPeerId;
                if (localPeer >= 0 && Peers.TryGetValue(localPeer, out PeerRecord found))
                {
                    rec = found.Clone();
                }
                else
                {
                    rec = new PeerRecord
                    {
                        PeerId = localPeer >= 0 ? localPeer : (_isHostRole ? 1 : 2),
                        Nickname = _localNick,
                        UserId = _localUserId,
                        IsMaster = _isHostRole,
                        PlayerData = (byte[])_localPlayerData.Clone()
                    };
                }
            }

            __result = BuildNativeAnStruct(rec, isLocal: true);
            return false;
        }

        private static bool GetPlayersInRoomPrefix(ref object __result)
        {
            var list = Activator.CreateInstance(_peerListType);
            List<PeerRecord> snapshot;
            int localPeer;
            lock (StateLock)
            {
                localPeer = _localPeerId;
                snapshot = new List<PeerRecord>(Peers.Count);
                if (_state == StateInRoom)
                {
                    foreach (PeerRecord p in Peers.Values)
                    {
                        snapshot.Add(p.Clone());
                    }
                }
            }

            snapshot.Sort((a, b) => a.PeerId.CompareTo(b.PeerId));
            for (int i = 0; i < snapshot.Count; i++)
            {
                PeerRecord p = snapshot[i];
                object anBox = BuildNativeAnStruct(p, isLocal: p.PeerId == localPeer);
                object kvp = _kvpPeerCtor.Invoke(new object[] { p.PeerId, anBox });
                _peerListAddMethod.Invoke(list, new[] { kvp });
            }

            __result = list;
            return false;
        }

        private static bool GetCurrentRoomPrefix(ref object __result)
        {
            RoomRecord r;
            lock (StateLock) { r = _room.Clone(); }
            __result = BuildNativeAoStruct(r);
            return false;
        }

        // ---- Native Struct Builders (a.an & a.aO) ----

        private static object BuildNativeAnStruct(PeerRecord rec, bool isLocal)
        {
            object boxed = Activator.CreateInstance(_anType);
            // IMPORTANT: Vanilla a.aP::A(byte*, string, int) writes P_0[P_2] = 0 (1-byte off-by-one into the next field),
            // so we MUST write fixed buffers strictly in memory layout order: El (nick) -> EM (userId) -> EN (playerData) -> En (peerId).
            _anSetNickMethod.Invoke(boxed, new object[] { TruncateAscii(rec.Nickname, 48) });
            _anSetUserIdMethod.Invoke(boxed, new object[] { TruncateAscii(rec.UserId, 48) });
            _anSetPlayerDataMethod.Invoke(boxed, new object[] { NormalizePlayerData(rec.PlayerData) });
            _anPeerIdField.SetValue(boxed, rec.PeerId);
            _anSetIsMasterMethod.Invoke(boxed, new object[] { rec.IsMaster });
            _anSetIsLocalMethod.Invoke(boxed, new object[] { isLocal });
            _anSetIsFriendMethod?.Invoke(boxed, new object[] { true });
            return boxed;
        }

        private static object BuildNativeAoStruct(RoomRecord r)
        {
            object boxed = Activator.CreateInstance(_aoType);
            // IMPORTANT: Set Ep (name) BEFORE EQ (MasterPeerId) because vanilla a.aP::A writes P_0[60] = 0 into EQ byte 0.
            string roomName = string.IsNullOrEmpty(r.Name) || r.Name.Length < 4 ? FallbackRoomName : r.Name;
            _aoSetNameMethod.Invoke(boxed, new object[] { TruncateAscii(roomName, 48) });
            _aoMasterField.SetValue(boxed, r.MasterPeerId);
            _aoVersionField?.SetValue(boxed, r.Version);
            _aoMaxPlayersField?.SetValue(boxed, r.MaxPlayers);
            _aoGameModeField?.SetValue(boxed, r.GameMode);
            _aoDifficultyField?.SetValue(boxed, r.Difficulty);
            _aoPlayerCountField?.SetValue(boxed, r.PlayerCount);
            _aoBiomeField?.SetValue(boxed, r.Biome);
            _aoScoreField?.SetValue(boxed, r.Score);
            _aoSetOpenMethod?.Invoke(boxed, new object[] { r.IsOpen });
            _aoSetVisibleMethod?.Invoke(boxed, new object[] { r.IsVisible });
            return boxed;
        }

        private static byte[] NormalizePlayerData(byte[] raw)
        {
            var buf = new byte[PlayerDataLength];
            if (raw != null && raw.Length > 0)
            {
                Buffer.BlockCopy(raw, 0, buf, 0, Math.Min(raw.Length, PlayerDataLength));
            }
            return buf;
        }

        private static string TruncateAscii(string s, int maxLen)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            return s.Length <= maxLen ? s : s.Substring(0, maxLen);
        }

        // ---- Host TCP Server ----

        private static bool StartHostRoom(string roomName, bool isOpen, int maxPlayers, int version, int gameMode)
        {
            ShutdownNetworking();

            try
            {
                var listener = new TcpListener(IPAddress.Loopback, _port);
                listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                listener.Start();

                lock (StateLock)
                {
                    _listener = listener;
                    _running = true;
                    _localPeerId = 1;
                    _nextPeerId = 2;
                    _state = StateInRoom;
                    _room = new RoomRecord
                    {
                        Name = roomName,
                        MasterPeerId = 1,
                        Version = version,
                        MaxPlayers = maxPlayers,
                        GameMode = gameMode,
                        IsOpen = isOpen,
                        IsVisible = true,
                        PlayerCount = 1
                    };
                    Peers.Clear();
                    Peers[1] = new PeerRecord
                    {
                        PeerId = 1,
                        Nickname = _localNick,
                        UserId = _localUserId,
                        IsMaster = true,
                        PlayerData = NormalizePlayerData(_localPlayerData)
                    };
                }

                _acceptThread = new Thread(HostAcceptLoop) { IsBackground = true, Name = "OnRailed.LoopbackHost.Accept" };
                _acceptThread.Start(listener);

                _logger?.Info("LoopbackPhoton[Host]: Listening on 127.0.0.1:" + _port + " (room='" + roomName + "').");
                return true;
            }
            catch (Exception ex)
            {
                _logger?.Error("LoopbackPhoton[Host]: Failed starting TCP listener on 127.0.0.1:" + _port + ".", ex);
                ShutdownNetworking();
                return false;
            }
        }

        private static void HostAcceptLoop(object state)
        {
            var listener = (TcpListener)state;
            while (_running)
            {
                TcpClient tcp;
                try
                {
                    tcp = listener.AcceptTcpClient();
                }
                catch
                {
                    break;
                }

                tcp.NoDelay = true;
                var worker = new Thread(HostClientLoop) { IsBackground = true, Name = "OnRailed.LoopbackHost.Client" };
                worker.Start(tcp);
            }
        }

        private static void HostClientLoop(object state)
        {
            var tcp = (TcpClient)state;
            ClientConnection conn = null;
            try
            {
                NetworkStream stream = tcp.GetStream();

                // First frame from client MUST be MsgHello
                byte[] helloFrame = ReadFrame(stream);
                if (helloFrame == null || helloFrame.Length < 1 || helloFrame[0] != MsgHello)
                {
                    return;
                }

                DecodeHello(helloFrame, out string nick, out string userId, out byte[] pdata);

                int assignedId;
                RoomRecord roomSnap;
                List<PeerRecord> peerSnap;
                lock (StateLock)
                {
                    if (!_running || _state != StateInRoom) return;
                    assignedId = _nextPeerId++;
                    var rec = new PeerRecord
                    {
                        PeerId = assignedId,
                        Nickname = string.IsNullOrEmpty(nick) ? ("LoopbackClient" + assignedId) : nick,
                        UserId = string.IsNullOrEmpty(userId) ? ("loopback_client_" + assignedId) : userId,
                        IsMaster = false,
                        PlayerData = NormalizePlayerData(pdata)
                    };
                    Peers[assignedId] = rec;
                    conn = new ClientConnection(assignedId, tcp, stream);
                    HostClients[assignedId] = conn;
                    _room.PlayerCount = Peers.Count;
                    roomSnap = _room.Clone();
                    peerSnap = SnapshotPeersLocked();
                }

                _logger?.Info("LoopbackPhoton[Host]: Accepted loopback client peer=" + assignedId + " ('" + nick + "').");

                conn.SendFrame(EncodeHelloAck(assignedId, roomSnap, peerSnap));
                BroadcastPeerSnapshotFromHost();

                // Read loop for client frames
                while (_running)
                {
                    byte[] frame = ReadFrame(stream);
                    if (frame == null || frame.Length < 1) break;

                    byte msgType = frame[0];
                    if (msgType == MsgRaiseEvent)
                    {
                        DecodeRaiseEvent(frame, out _, out int targetPeer, out byte code, out byte[] payload);
                        RouteEventOnHost(assignedId, targetPeer, code, payload);
                    }
                    else if (msgType == MsgPlayerData)
                    {
                        DecodePlayerDataUpdate(frame, out _, out byte[] updated);
                        lock (StateLock)
                        {
                            if (Peers.TryGetValue(assignedId, out PeerRecord existing))
                            {
                                existing.PlayerData = NormalizePlayerData(updated);
                            }
                        }
                        BroadcastPeerSnapshotFromHost();
                    }
                }
            }
            catch (Exception ex)
            {
                if (_running)
                {
                    _logger?.Warn("LoopbackPhoton[Host]: Client connection ended: " + ex.Message);
                }
            }
            finally
            {
                if (conn != null)
                {
                    bool removed;
                    lock (StateLock)
                    {
                        removed = HostClients.Remove(conn.PeerId);
                        Peers.Remove(conn.PeerId);
                        _room.PlayerCount = Peers.Count;
                    }
                    if (removed)
                    {
                        _logger?.Info("LoopbackPhoton[Host]: Loopback client peer=" + conn.PeerId + " disconnected.");
                        BroadcastPeerSnapshotFromHost();
                    }
                }
                try { tcp.Close(); } catch { }
            }
        }

        private static void RouteEventOnHost(int senderPeerId, int targetPeerId, byte eventCode, byte[] payload)
        {
            // Deliver to Host itself if Host isn't the sender and target matches
            if (senderPeerId != 1 && (targetPeerId < 0 || targetPeerId == 1))
            {
                InboundEvents.Enqueue(new InboundEvent(senderPeerId, eventCode, payload));
            }

            List<ClientConnection> targets;
            lock (StateLock)
            {
                targets = new List<ClientConnection>(HostClients.Count);
                foreach (ClientConnection c in HostClients.Values)
                {
                    if (c.PeerId == senderPeerId) continue;
                    if (targetPeerId < 0 || targetPeerId == c.PeerId)
                    {
                        targets.Add(c);
                    }
                }
            }

            if (targets.Count == 0) return;
            byte[] encoded = EncodeRaiseEvent(senderPeerId, targetPeerId, eventCode, payload);
            for (int i = 0; i < targets.Count; i++)
            {
                targets[i].SendFrame(encoded);
            }
        }

        private static void BroadcastPeerSnapshotFromHost()
        {
            List<PeerRecord> peerSnap;
            List<ClientConnection> clients;
            lock (StateLock)
            {
                peerSnap = SnapshotPeersLocked();
                clients = new List<ClientConnection>(HostClients.Values);
            }

            if (clients.Count == 0) return;
            byte[] frame = EncodePeerSnapshot(peerSnap);
            for (int i = 0; i < clients.Count; i++)
            {
                clients[i].SendFrame(frame);
            }
        }

        private static void BroadcastRoomStateFromHost(RoomRecord roomSnap)
        {
            List<ClientConnection> clients;
            lock (StateLock)
            {
                clients = new List<ClientConnection>(HostClients.Values);
            }
            if (clients.Count == 0) return;
            byte[] frame = EncodeRoomState(roomSnap);
            for (int i = 0; i < clients.Count; i++)
            {
                clients[i].SendFrame(frame);
            }
        }

        // ---- Client TCP Connection ----

        private static bool StartClientJoin(string requestedRoom)
        {
            ShutdownNetworking();

            TcpClient tcp = null;
            try
            {
                tcp = new TcpClient { NoDelay = true };
                IAsyncResult ar = tcp.BeginConnect(IPAddress.Loopback, _port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(2500))
                {
                    try { tcp.Close(); } catch { }
                    _logger?.Warn("LoopbackPhoton[Client]: Timed out connecting to 127.0.0.1:" + _port + " (start an online room on the Host window first).");
                    return false;
                }
                tcp.EndConnect(ar);

                NetworkStream stream = tcp.GetStream();
                stream.ReadTimeout = 3000;

                byte[] localData;
                lock (StateLock) { localData = NormalizePlayerData(_localPlayerData); }

                WriteFrame(stream, EncodeHello(_localNick, _localUserId, localData));

                byte[] ack = ReadFrame(stream);
                if (ack == null || ack.Length < 1 || ack[0] != MsgHelloAck)
                {
                    try { tcp.Close(); } catch { }
                    _logger?.Warn("LoopbackPhoton[Client]: Invalid HelloAck from 127.0.0.1:" + _port + ".");
                    return false;
                }

                DecodeHelloAck(ack, out int assignedId, out RoomRecord roomRec, out List<PeerRecord> peers);
                stream.ReadTimeout = Timeout.Infinite;

                lock (StateLock)
                {
                    _clientTcp = tcp;
                    _clientStream = stream;
                    _running = true;
                    _localPeerId = assignedId;
                    _room = roomRec;
                    Peers.Clear();
                    for (int i = 0; i < peers.Count; i++)
                    {
                        Peers[peers[i].PeerId] = peers[i];
                    }
                    _state = StateInRoom;
                }

                _clientReadThread = new Thread(ClientReadLoop) { IsBackground = true, Name = "OnRailed.LoopbackClient.Read" };
                _clientReadThread.Start(stream);

                _logger?.Info("LoopbackPhoton[Client]: Joined local Host 127.0.0.1:" + _port + " as peer=" + assignedId + " (room='" + roomRec.Name + "').");
                return true;
            }
            catch (Exception ex)
            {
                try { tcp?.Close(); } catch { }
                _logger?.Warn("LoopbackPhoton[Client]: Could not connect to 127.0.0.1:" + _port + " (" + ex.Message + "). Create an online room on the Host window first.");
                lock (StateLock)
                {
                    _state = StateConnectedToMaster;
                    _localPeerId = -1;
                }
                return false;
            }
        }

        private static void ClientReadLoop(object state)
        {
            var stream = (NetworkStream)state;
            try
            {
                while (_running)
                {
                    byte[] frame = ReadFrame(stream);
                    if (frame == null || frame.Length < 1) break;

                    byte msgType = frame[0];
                    if (msgType == MsgRaiseEvent)
                    {
                        DecodeRaiseEvent(frame, out int senderPeer, out _, out byte code, out byte[] payload);
                        InboundEvents.Enqueue(new InboundEvent(senderPeer, code, payload));
                    }
                    else if (msgType == MsgPeerSnapshot)
                    {
                        List<PeerRecord> peers = DecodePeerSnapshot(frame);
                        lock (StateLock)
                        {
                            Peers.Clear();
                            for (int i = 0; i < peers.Count; i++)
                            {
                                Peers[peers[i].PeerId] = peers[i];
                            }
                            _room.PlayerCount = Peers.Count;
                        }
                    }
                    else if (msgType == MsgRoomState)
                    {
                        RoomRecord r = DecodeRoomState(frame);
                        lock (StateLock)
                        {
                            _room = r;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                if (_running)
                {
                    _logger?.Warn("LoopbackPhoton[Client]: Disconnected from local Host: " + ex.Message);
                }
            }
            finally
            {
                lock (StateLock)
                {
                    _running = false;
                    _localPeerId = -1;
                    Peers.Clear();
                    if (_state == StateInRoom) _state = StateConnectedToMaster;
                }
            }
        }

        private static bool SendFrameFromClient(byte[] frame)
        {
            NetworkStream stream;
            lock (StateLock) { stream = _clientStream; }
            if (stream == null) return false;
            try
            {
                lock (ClientWriteLock)
                {
                    WriteFrame(stream, frame);
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static void ShutdownNetworking()
        {
            _running = false;
            TcpListener listener;
            TcpClient clientTcp;
            List<ClientConnection> clients;
            lock (StateLock)
            {
                listener = _listener;
                _listener = null;
                clientTcp = _clientTcp;
                _clientTcp = null;
                _clientStream = null;
                clients = new List<ClientConnection>(HostClients.Values);
                HostClients.Clear();
                Peers.Clear();
                _localPeerId = -1;
            }

            try { listener?.Stop(); } catch { }
            try { clientTcp?.Close(); } catch { }
            for (int i = 0; i < clients.Count; i++)
            {
                clients[i].Close();
            }
            while (InboundEvents.TryDequeue(out _)) { }
        }

        private static List<PeerRecord> SnapshotPeersLocked()
        {
            var list = new List<PeerRecord>(Peers.Count);
            foreach (PeerRecord p in Peers.Values)
            {
                list.Add(p.Clone());
            }
            list.Sort((a, b) => a.PeerId.CompareTo(b.PeerId));
            return list;
        }

        // ---- Framing & Serialization ----

        private static void WriteFrame(Stream stream, byte[] body)
        {
            byte[] header = BitConverter.GetBytes(body.Length);
            stream.Write(header, 0, 4);
            stream.Write(body, 0, body.Length);
            stream.Flush();
        }

        private static byte[] ReadFrame(Stream stream)
        {
            byte[] header = ReadExact(stream, 4);
            if (header == null) return null;
            int len = BitConverter.ToInt32(header, 0);
            if (len <= 0 || len > MaxFrameBytes) return null;
            return ReadExact(stream, len);
        }

        private static byte[] ReadExact(Stream stream, int count)
        {
            var buf = new byte[count];
            int offset = 0;
            while (offset < count)
            {
                int n = stream.Read(buf, offset, count - offset);
                if (n <= 0) return null;
                offset += n;
            }
            return buf;
        }

        private static byte[] EncodeHello(string nick, string userId, byte[] pdata)
        {
            using (var ms = new MemoryStream())
            using (var bw = new BinaryWriter(ms, Encoding.UTF8))
            {
                bw.Write(MsgHello);
                bw.Write(nick ?? string.Empty);
                bw.Write(userId ?? string.Empty);
                byte[] norm = NormalizePlayerData(pdata);
                bw.Write(norm.Length);
                bw.Write(norm);
                return ms.ToArray();
            }
        }

        private static void DecodeHello(byte[] frame, out string nick, out string userId, out byte[] pdata)
        {
            using (var ms = new MemoryStream(frame, 1, frame.Length - 1))
            using (var br = new BinaryReader(ms, Encoding.UTF8))
            {
                nick = br.ReadString();
                userId = br.ReadString();
                int len = br.ReadInt32();
                pdata = len > 0 && len <= 1024 ? br.ReadBytes(len) : new byte[PlayerDataLength];
            }
        }

        private static byte[] EncodeHelloAck(int assignedPeerId, RoomRecord room, List<PeerRecord> peers)
        {
            using (var ms = new MemoryStream())
            using (var bw = new BinaryWriter(ms, Encoding.UTF8))
            {
                bw.Write(MsgHelloAck);
                bw.Write(assignedPeerId);
                WriteRoom(bw, room);
                WritePeers(bw, peers);
                return ms.ToArray();
            }
        }

        private static void DecodeHelloAck(byte[] frame, out int assignedPeerId, out RoomRecord room, out List<PeerRecord> peers)
        {
            using (var ms = new MemoryStream(frame, 1, frame.Length - 1))
            using (var br = new BinaryReader(ms, Encoding.UTF8))
            {
                assignedPeerId = br.ReadInt32();
                room = ReadRoom(br);
                peers = ReadPeers(br);
            }
        }

        private static byte[] EncodePeerSnapshot(List<PeerRecord> peers)
        {
            using (var ms = new MemoryStream())
            using (var bw = new BinaryWriter(ms, Encoding.UTF8))
            {
                bw.Write(MsgPeerSnapshot);
                WritePeers(bw, peers);
                return ms.ToArray();
            }
        }

        private static List<PeerRecord> DecodePeerSnapshot(byte[] frame)
        {
            using (var ms = new MemoryStream(frame, 1, frame.Length - 1))
            using (var br = new BinaryReader(ms, Encoding.UTF8))
            {
                return ReadPeers(br);
            }
        }

        private static byte[] EncodeRoomState(RoomRecord room)
        {
            using (var ms = new MemoryStream())
            using (var bw = new BinaryWriter(ms, Encoding.UTF8))
            {
                bw.Write(MsgRoomState);
                WriteRoom(bw, room);
                return ms.ToArray();
            }
        }

        private static RoomRecord DecodeRoomState(byte[] frame)
        {
            using (var ms = new MemoryStream(frame, 1, frame.Length - 1))
            using (var br = new BinaryReader(ms, Encoding.UTF8))
            {
                return ReadRoom(br);
            }
        }

        private static byte[] EncodePlayerDataUpdate(int peerId, byte[] pdata)
        {
            using (var ms = new MemoryStream())
            using (var bw = new BinaryWriter(ms, Encoding.UTF8))
            {
                bw.Write(MsgPlayerData);
                bw.Write(peerId);
                byte[] norm = NormalizePlayerData(pdata);
                bw.Write(norm.Length);
                bw.Write(norm);
                return ms.ToArray();
            }
        }

        private static void DecodePlayerDataUpdate(byte[] frame, out int peerId, out byte[] pdata)
        {
            using (var ms = new MemoryStream(frame, 1, frame.Length - 1))
            using (var br = new BinaryReader(ms, Encoding.UTF8))
            {
                peerId = br.ReadInt32();
                int len = br.ReadInt32();
                pdata = len > 0 && len <= 1024 ? br.ReadBytes(len) : new byte[PlayerDataLength];
            }
        }

        private static byte[] EncodeRaiseEvent(int senderPeerId, int targetPeerId, byte eventCode, byte[] payload)
        {
            int len = payload?.Length ?? 0;
            var frame = new byte[1 + 4 + 4 + 1 + 4 + len];
            frame[0] = MsgRaiseEvent;
            Buffer.BlockCopy(BitConverter.GetBytes(senderPeerId), 0, frame, 1, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(targetPeerId), 0, frame, 5, 4);
            frame[9] = eventCode;
            Buffer.BlockCopy(BitConverter.GetBytes(len), 0, frame, 10, 4);
            if (len > 0) Buffer.BlockCopy(payload, 0, frame, 14, len);
            return frame;
        }

        private static void DecodeRaiseEvent(byte[] frame, out int senderPeerId, out int targetPeerId, out byte eventCode, out byte[] payload)
        {
            senderPeerId = BitConverter.ToInt32(frame, 1);
            targetPeerId = BitConverter.ToInt32(frame, 5);
            eventCode = frame[9];
            int len = BitConverter.ToInt32(frame, 10);
            if (len < 0 || 14 + len > frame.Length) len = Math.Max(0, frame.Length - 14);
            payload = new byte[len];
            if (len > 0) Buffer.BlockCopy(frame, 14, payload, 0, len);
        }

        private static void WriteRoom(BinaryWriter bw, RoomRecord r)
        {
            bw.Write(r.Name ?? FallbackRoomName);
            bw.Write(r.MasterPeerId);
            bw.Write(r.Version);
            bw.Write(r.MaxPlayers);
            bw.Write(r.GameMode);
            bw.Write(r.Difficulty);
            bw.Write(r.PlayerCount);
            bw.Write(r.Biome);
            bw.Write(r.Score);
            bw.Write(r.IsOpen);
            bw.Write(r.IsVisible);
        }

        private static RoomRecord ReadRoom(BinaryReader br)
        {
            return new RoomRecord
            {
                Name = br.ReadString(),
                MasterPeerId = br.ReadInt32(),
                Version = br.ReadInt32(),
                MaxPlayers = br.ReadInt32(),
                GameMode = br.ReadInt32(),
                Difficulty = br.ReadInt32(),
                PlayerCount = br.ReadInt32(),
                Biome = br.ReadInt32(),
                Score = br.ReadInt32(),
                IsOpen = br.ReadBoolean(),
                IsVisible = br.ReadBoolean()
            };
        }

        private static void WritePeers(BinaryWriter bw, List<PeerRecord> peers)
        {
            bw.Write(peers.Count);
            for (int i = 0; i < peers.Count; i++)
            {
                PeerRecord p = peers[i];
                bw.Write(p.PeerId);
                bw.Write(p.Nickname ?? string.Empty);
                bw.Write(p.UserId ?? string.Empty);
                bw.Write(p.IsMaster);
                byte[] norm = NormalizePlayerData(p.PlayerData);
                bw.Write(norm.Length);
                bw.Write(norm);
            }
        }

        private static List<PeerRecord> ReadPeers(BinaryReader br)
        {
            int count = br.ReadInt32();
            var list = new List<PeerRecord>(Math.Max(0, count));
            for (int i = 0; i < count; i++)
            {
                int id = br.ReadInt32();
                string nick = br.ReadString();
                string uid = br.ReadString();
                bool master = br.ReadBoolean();
                int len = br.ReadInt32();
                byte[] data = len > 0 && len <= 1024 ? br.ReadBytes(len) : new byte[PlayerDataLength];
                list.Add(new PeerRecord
                {
                    PeerId = id,
                    Nickname = nick,
                    UserId = uid,
                    IsMaster = master,
                    PlayerData = NormalizePlayerData(data)
                });
            }
            return list;
        }

        // ---- Internal Models ----

        private sealed class PeerRecord
        {
            public int PeerId;
            public string Nickname;
            public string UserId;
            public bool IsMaster;
            public byte[] PlayerData = new byte[PlayerDataLength];

            public PeerRecord Clone()
            {
                return new PeerRecord
                {
                    PeerId = PeerId,
                    Nickname = Nickname,
                    UserId = UserId,
                    IsMaster = IsMaster,
                    PlayerData = NormalizePlayerData(PlayerData)
                };
            }
        }

        private sealed class RoomRecord
        {
            public string Name = FallbackRoomName;
            public int MasterPeerId = 1;
            public int Version = 14;
            public int MaxPlayers = 4;
            public int GameMode;
            public int Difficulty;
            public int PlayerCount = 1;
            public int Biome;
            public int Score;
            public bool IsOpen = true;
            public bool IsVisible = true;

            public RoomRecord Clone() => (RoomRecord)MemberwiseClone();
        }

        private struct InboundEvent
        {
            public readonly int SenderPeerId;
            public readonly byte EventCode;
            public readonly byte[] Payload;

            public InboundEvent(int senderPeerId, byte eventCode, byte[] payload)
            {
                SenderPeerId = senderPeerId;
                EventCode = eventCode;
                Payload = payload ?? new byte[0];
            }
        }

        private sealed class ClientConnection
        {
            private readonly object _writeLock = new object();
            private readonly TcpClient _tcp;
            private readonly NetworkStream _stream;
            public int PeerId { get; }

            public ClientConnection(int peerId, TcpClient tcp, NetworkStream stream)
            {
                PeerId = peerId;
                _tcp = tcp;
                _stream = stream;
            }

            public void SendFrame(byte[] frame)
            {
                try
                {
                    lock (_writeLock)
                    {
                        WriteFrame(_stream, frame);
                    }
                }
                catch { }
            }

            public void Close()
            {
                try { _tcp.Close(); } catch { }
            }
        }
    }
}
