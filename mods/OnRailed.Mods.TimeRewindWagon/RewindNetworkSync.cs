using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Xna.Framework;
using OnRailed.Api;
using OnRailed.Api.LowLevel;
using OnRailed.Api.Network;

namespace OnRailed.Mods.TimeRewindWagon
{
    internal struct SyncedPhasePacket
    {
        public int SequenceId;
        public RewindPhase Phase;
        public int WagonEntityId;
        public int ScrambleSeed;
        public int NextScrambleSeed;
        public float PhaseElapsed;
        public float ArmedRemaining;
        public float CooldownRemaining;
        public float CooldownBoostRemaining;
    }

    internal struct StreamedPlayerPose
    {
        public int EntityId;
        public Vector3 Position;
        public float RotZ;
    }

    internal struct RewindStreamPacket
    {
        public int SequenceId;
        public float PhaseElapsed;
        public float TrainProgress;
        public List<StreamedPlayerPose> Players;
    }

    internal struct FinalPlayerSlotBytes
    {
        public byte SlotIndex;
        public byte[] Bytes;
    }

    internal struct FinalPlayerStateRecord
    {
        public int EntityId;
        public Vector3 Position;
        public float RotZ;
        public List<FinalPlayerSlotBytes> Slots;
    }

    internal struct FinalPlayerSyncPacket
    {
        public int SequenceId;
        public float TrainProgress;
        public List<FinalPlayerStateRecord> Players;
    }

    internal enum ClientActionKind : byte
    {
        RequestArm = 1,
        RequestActivate = 2
    }

    /// <summary>
    /// Host-authoritative multiplayer synchronization over ILowLevelNetworkService.
    /// - SubChannel 1 (Reliable): Phase transitions, scramble seeds, and elapsed timer.
    /// - SubChannel 2 (Unreliable, ~15Hz during Rewinding): Train CHo + player coordinates for warp-free client interpolation.
    /// - SubChannel 3 (Reliable): Client -> Host dash-arm / interact-activate requests.
    /// </summary>
    internal sealed class RewindNetworkSync : IDisposable
    {
        public const ushort SubChannelPhase = 1;
        public const ushort SubChannelRewindStream = 2;
        public const ushort SubChannelClientAction = 3;
        public const ushort SubChannelFinalPlayerSync = 4;

        private readonly ILowLevelNetworkService _net;
        private readonly IModLogger _logger;
        private readonly List<IDisposable> _subs = new List<IDisposable>();

        public event Action<SyncedPhasePacket> OnPhaseReceived;
        public event Action<RewindStreamPacket> OnRewindStreamReceived;
        public event Action<int, ClientActionKind, int> OnClientActionReceived;
        public event Action<FinalPlayerSyncPacket> OnFinalPlayerSyncReceived;

        public bool IsConnected => _net != null && _net.IsConnected;
        public bool IsHostOrSingleplayer => _net == null || !_net.IsConnected || _net.IsHost;

        public RewindNetworkSync(ILowLevelNetworkService net, IModLogger logger)
        {
            _net = net;
            _logger = logger;
            if (_net != null)
            {
                _subs.Add(_net.RegisterHandler(SubChannelPhase, HandlePhasePacket));
                _subs.Add(_net.RegisterHandler(SubChannelRewindStream, HandleRewindStreamPacket));
                _subs.Add(_net.RegisterHandler(SubChannelClientAction, HandleClientActionPacket));
                _subs.Add(_net.RegisterHandler(SubChannelFinalPlayerSync, HandleFinalPlayerSyncPacket));
            }
        }

        public void BroadcastPhase(SyncedPhasePacket pkt)
        {
            if (_net == null || !_net.IsConnected || !_net.IsHost) return;
            try
            {
                using (var ms = new MemoryStream(40))
                using (var bw = new BinaryWriter(ms))
                {
                    bw.Write((byte)2); // version
                    bw.Write(pkt.SequenceId);
                    bw.Write((byte)pkt.Phase);
                    bw.Write(pkt.WagonEntityId);
                    bw.Write(pkt.ScrambleSeed);
                    bw.Write(pkt.NextScrambleSeed);
                    bw.Write(pkt.PhaseElapsed);
                    bw.Write(pkt.ArmedRemaining);
                    bw.Write(pkt.CooldownRemaining);
                    bw.Write(pkt.CooldownBoostRemaining);
                    byte[] data = ms.ToArray();
                    _net.Broadcast(SubChannelPhase, new ArraySegment<byte>(data), NetworkDelivery.Reliable);
                }
            }
            catch (Exception ex)
            {
                _logger?.Warn("TimeRewindNet: BroadcastPhase failed: " + ex.Message);
            }
        }

        public void BroadcastRewindFrame(int sequenceId, float phaseElapsed, float trainProgress, List<PlayerStateSnapshot> players)
        {
            if (_net == null || !_net.IsConnected || !_net.IsHost) return;
            try
            {
                int count = players != null ? Math.Min(players.Count, 16) : 0;
                using (var ms = new MemoryStream(16 + count * 20))
                using (var bw = new BinaryWriter(ms))
                {
                    bw.Write((byte)1);
                    bw.Write(sequenceId);
                    bw.Write(phaseElapsed);
                    bw.Write(trainProgress);
                    bw.Write((byte)count);
                    for (int i = 0; i < count; i++)
                    {
                        PlayerStateSnapshot p = players[i];
                        bw.Write(p.EntityId);
                        bw.Write(p.Position.X);
                        bw.Write(p.Position.Y);
                        bw.Write(p.Position.Z);
                        bw.Write(p.RotZ);
                    }
                    byte[] data = ms.ToArray();
                    _net.Broadcast(SubChannelRewindStream, new ArraySegment<byte>(data), NetworkDelivery.Unreliable);
                }
            }
            catch (Exception ex)
            {
                _logger?.Debug("TimeRewindNet: BroadcastRewindFrame failed: " + ex.Message);
            }
        }

        public void SendClientActionToHost(ClientActionKind kind, int wagonEntityId)
        {
            if (_net == null || !_net.IsConnected || _net.IsHost) return;
            try
            {
                using (var ms = new MemoryStream(8))
                using (var bw = new BinaryWriter(ms))
                {
                    bw.Write((byte)1);
                    bw.Write((byte)kind);
                    bw.Write(wagonEntityId);
                    byte[] data = ms.ToArray();
                    _net.SendToHost(SubChannelClientAction, new ArraySegment<byte>(data), NetworkDelivery.Reliable);
                }
            }
            catch (Exception ex)
            {
                _logger?.Warn("TimeRewindNet: SendClientActionToHost failed: " + ex.Message);
            }
        }

        public void BroadcastFinalPlayerStates(int sequenceId, float trainProgress, List<FinalPlayerStateRecord> players)
        {
            if (_net == null || !_net.IsConnected || !_net.IsHost) return;
            try
            {
                int count = players != null ? Math.Min(players.Count, 16) : 0;
                using (var ms = new MemoryStream(512))
                using (var bw = new BinaryWriter(ms))
                {
                    bw.Write((byte)1);
                    bw.Write(sequenceId);
                    bw.Write(trainProgress);
                    bw.Write((byte)count);
                    for (int i = 0; i < count; i++)
                    {
                        FinalPlayerStateRecord p = players[i];
                        bw.Write(p.EntityId);
                        bw.Write(p.Position.X);
                        bw.Write(p.Position.Y);
                        bw.Write(p.Position.Z);
                        bw.Write(p.RotZ);
                        int slotCount = p.Slots != null ? Math.Min(p.Slots.Count, 32) : 0;
                        bw.Write((byte)slotCount);
                        for (int s = 0; s < slotCount; s++)
                        {
                            FinalPlayerSlotBytes slot = p.Slots[s];
                            bw.Write(slot.SlotIndex);
                            int len = slot.Bytes?.Length ?? 0;
                            bw.Write((ushort)Math.Min(len, 1024));
                            if (len > 0)
                            {
                                bw.Write(slot.Bytes, 0, Math.Min(len, 1024));
                            }
                        }
                    }
                    byte[] data = ms.ToArray();
                    _net.Broadcast(SubChannelFinalPlayerSync, new ArraySegment<byte>(data), NetworkDelivery.Reliable);
                }
            }
            catch (Exception ex)
            {
                _logger?.Warn("TimeRewindNet: BroadcastFinalPlayerStates failed: " + ex.Message);
            }
        }

        private void HandlePhasePacket(LowLevelRawMessageContext ctx, ArraySegment<byte> payload)
        {
            if (!ctx.IsFromHost || payload.Array == null || payload.Count < 26) return;
            try
            {
                using (var ms = new MemoryStream(payload.Array, payload.Offset, payload.Count, writable: false))
                using (var br = new BinaryReader(ms))
                {
                    byte ver = br.ReadByte();
                    if (ver != 1 && ver != 2) return;
                    var pkt = new SyncedPhasePacket
                    {
                        SequenceId = br.ReadInt32(),
                        Phase = (RewindPhase)br.ReadByte(),
                        WagonEntityId = br.ReadInt32(),
                        ScrambleSeed = br.ReadInt32(),
                        NextScrambleSeed = br.ReadInt32(),
                        PhaseElapsed = br.ReadSingle(),
                        ArmedRemaining = br.ReadSingle(),
                        CooldownRemaining = ver >= 2 && ms.Position + 4 <= ms.Length ? br.ReadSingle() : 0f,
                        CooldownBoostRemaining = ver >= 2 && ms.Position + 4 <= ms.Length ? br.ReadSingle() : 0f
                    };
                    OnPhaseReceived?.Invoke(pkt);
                }
            }
            catch (Exception ex)
            {
                _logger?.Debug("TimeRewindNet: HandlePhasePacket failed: " + ex.Message);
            }
        }

        private void HandleRewindStreamPacket(LowLevelRawMessageContext ctx, ArraySegment<byte> payload)
        {
            if (!ctx.IsFromHost || payload.Array == null || payload.Count < 14) return;
            try
            {
                using (var ms = new MemoryStream(payload.Array, payload.Offset, payload.Count, writable: false))
                using (var br = new BinaryReader(ms))
                {
                    byte ver = br.ReadByte();
                    if (ver != 1) return;
                    int seq = br.ReadInt32();
                    float elapsed = br.ReadSingle();
                    float trainProg = br.ReadSingle();
                    int count = br.ReadByte();
                    var list = new List<StreamedPlayerPose>(count);
                    for (int i = 0; i < count && ms.Position + 20 <= ms.Length; i++)
                    {
                        int eid = br.ReadInt32();
                        float x = br.ReadSingle();
                        float y = br.ReadSingle();
                        float z = br.ReadSingle();
                        float rz = br.ReadSingle();
                        list.Add(new StreamedPlayerPose
                        {
                            EntityId = eid,
                            Position = new Vector3(x, y, z),
                            RotZ = rz
                        });
                    }
                    OnRewindStreamReceived?.Invoke(new RewindStreamPacket
                    {
                        SequenceId = seq,
                        PhaseElapsed = elapsed,
                        TrainProgress = trainProg,
                        Players = list
                    });
                }
            }
            catch (Exception ex)
            {
                _logger?.Debug("TimeRewindNet: HandleRewindStreamPacket failed: " + ex.Message);
            }
        }

        private void HandleClientActionPacket(LowLevelRawMessageContext ctx, ArraySegment<byte> payload)
        {
            if (_net == null || !_net.IsHost || payload.Array == null || payload.Count < 6) return;
            try
            {
                using (var ms = new MemoryStream(payload.Array, payload.Offset, payload.Count, writable: false))
                using (var br = new BinaryReader(ms))
                {
                    byte ver = br.ReadByte();
                    if (ver != 1) return;
                    var kind = (ClientActionKind)br.ReadByte();
                    int wagonEid = br.ReadInt32();
                    OnClientActionReceived?.Invoke(ctx.SenderPeerId, kind, wagonEid);
                }
            }
            catch (Exception ex)
            {
                _logger?.Debug("TimeRewindNet: HandleClientActionPacket failed: " + ex.Message);
            }
        }

        private void HandleFinalPlayerSyncPacket(LowLevelRawMessageContext ctx, ArraySegment<byte> payload)
        {
            if (!ctx.IsFromHost || payload.Array == null || payload.Count < 10) return;
            try
            {
                using (var ms = new MemoryStream(payload.Array, payload.Offset, payload.Count, writable: false))
                using (var br = new BinaryReader(ms))
                {
                    byte ver = br.ReadByte();
                    if (ver != 1) return;
                    int seq = br.ReadInt32();
                    float trainProg = br.ReadSingle();
                    int count = br.ReadByte();
                    var players = new List<FinalPlayerStateRecord>(count);
                    for (int i = 0; i < count && ms.Position + 21 <= ms.Length; i++)
                    {
                        int eid = br.ReadInt32();
                        float x = br.ReadSingle();
                        float y = br.ReadSingle();
                        float z = br.ReadSingle();
                        float rz = br.ReadSingle();
                        int slotCount = br.ReadByte();
                        var slots = new List<FinalPlayerSlotBytes>(slotCount);
                        for (int s = 0; s < slotCount && ms.Position + 3 <= ms.Length; s++)
                        {
                            byte idx = br.ReadByte();
                            int len = br.ReadUInt16();
                            if (ms.Position + len > ms.Length) break;
                            byte[] bytes = len > 0 ? br.ReadBytes(len) : new byte[0];
                            slots.Add(new FinalPlayerSlotBytes { SlotIndex = idx, Bytes = bytes });
                        }
                        players.Add(new FinalPlayerStateRecord
                        {
                            EntityId = eid,
                            Position = new Vector3(x, y, z),
                            RotZ = rz,
                            Slots = slots
                        });
                    }
                    OnFinalPlayerSyncReceived?.Invoke(new FinalPlayerSyncPacket
                    {
                        SequenceId = seq,
                        TrainProgress = trainProg,
                        Players = players
                    });
                }
            }
            catch (Exception ex)
            {
                _logger?.Warn("TimeRewindNet: HandleFinalPlayerSyncPacket failed: " + ex.Message);
            }
        }

        public void Dispose()
        {
            for (int i = 0; i < _subs.Count; i++)
            {
                try { _subs[i]?.Dispose(); } catch { }
            }
            _subs.Clear();
        }
    }
}
