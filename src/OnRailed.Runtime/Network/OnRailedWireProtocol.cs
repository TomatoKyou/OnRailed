using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using OnRailed.Api;
using OnRailed.Api.Content;

namespace OnRailed.Runtime.Network
{
    public static class OnRailedEventCodes
    {
        public const byte Handshake = 180;
        public const byte RegistrySync = 181;
        public const byte ChannelReliable = 182;
        public const byte ChannelUnreliable = 183;

        /// <summary>Reserved internal channel on Event 182 carrying live vanilla wagon extension deltas.</summary>
        public static readonly ResourceId WagonExtensionSyncChannel = new ResourceId("onrailed", "wagon_ext_sync");

        /// <summary>Reserved internal channel on Event 182 carrying host-authoritative combat actions (e.g. remote player kill).</summary>
        public static readonly ResourceId CombatActionChannel = new ResourceId("onrailed", "combat_action");

        public static bool IsReservedOnRailedCode(byte eventCode) =>
            eventCode >= Handshake && eventCode <= ChannelUnreliable;
    }

    public sealed class SyncedWireValue
    {
        public SyncedPropertyValueKind Kind { get; set; }
        public long RawBits { get; set; }

        public static SyncedWireValue FromBool(bool v) => new SyncedWireValue { Kind = SyncedPropertyValueKind.Bool, RawBits = v ? 1L : 0L };
        public static SyncedWireValue FromInt32(int v) => new SyncedWireValue { Kind = SyncedPropertyValueKind.Int32, RawBits = v };
        public static SyncedWireValue FromUInt32(uint v) => new SyncedWireValue { Kind = SyncedPropertyValueKind.UInt32, RawBits = v };
        public static SyncedWireValue FromInt64(long v) => new SyncedWireValue { Kind = SyncedPropertyValueKind.Int64, RawBits = v };
        public static SyncedWireValue FromSingle(float v) => new SyncedWireValue { Kind = SyncedPropertyValueKind.Single, RawBits = BitConverter.DoubleToInt64Bits(v) };
        public static SyncedWireValue FromDouble(double v) => new SyncedWireValue { Kind = SyncedPropertyValueKind.Double, RawBits = BitConverter.DoubleToInt64Bits(v) };

        public bool AsBool() => RawBits != 0L;
        public int AsInt32() => unchecked((int)RawBits);
        public uint AsUInt32() => unchecked((uint)RawBits);
        public long AsInt64() => RawBits;
        public float AsSingle() => (float)BitConverter.Int64BitsToDouble(RawBits);
        public double AsDouble() => BitConverter.Int64BitsToDouble(RawBits);
    }

    public sealed class VanillaCarriageExtensionWireEntry
    {
        public int TrainId { get; set; }
        public int CarriageIndex { get; set; }
        public int EntityNetId { get; set; }
        public string WagonTypeId { get; set; } = string.Empty;
        public int ExtendedLevel { get; set; }
        public List<string> AttachedModules { get; set; } = new List<string>();
        public Dictionary<string, SyncedWireValue> SyncedProperties { get; set; } =
            new Dictionary<string, SyncedWireValue>(StringComparer.Ordinal);
    }

    public enum HandshakeFrameKind : byte
    {
        ClientHello = 1,
        HostReject = 2,
        HostRequestHello = 3
    }

    public sealed class HandshakeModItem
    {
        public string Id { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public ModEnvironment Environment { get; set; } = ModEnvironment.Both;
    }

    public sealed class HandshakeHelloFrame
    {
        public string FrameworkVersion { get; set; } = string.Empty;
        public string GameBuildId { get; set; } = string.Empty;
        public string GameplaySchemaHash { get; set; } = string.Empty;
        public List<HandshakeModItem> Mods { get; set; } = new List<HandshakeModItem>();
    }

    public sealed class HandshakeRejectFrame
    {
        public string Reason { get; set; } = string.Empty;
        public List<string> MismatchedMods { get; set; } = new List<string>();
    }

    public sealed class RegistrySyncFrame
    {
        public string GameplaySchemaHash { get; set; } = string.Empty;
        public Dictionary<ResourceId, ushort> EntityIds { get; set; } = new Dictionary<ResourceId, ushort>();
        public Dictionary<ResourceId, int> BiomeIds { get; set; } = new Dictionary<ResourceId, int>();
        public Dictionary<string, Dictionary<string, string>> HostEnforcedConfigs { get; set; } =
            new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        public List<VanillaCarriageExtensionWireEntry> VanillaTrainExtensions { get; set; } =
            new List<VanillaCarriageExtensionWireEntry>();
    }

    /// <summary>
    /// Hardened, bounded binary wire serializer for OnRailed Photon EventCodes 180..183.
    /// </summary>
    public static class OnRailedWireProtocol
    {
        private static readonly byte[] Magic = { (byte)'O', (byte)'N', (byte)'R', (byte)'L' };
        public const byte ProtocolVersion = 1;
        public const int MaxPacketBytes = 190000;
        public const int MaxChannelPayloadBytes = 48 * 1024;
        private const int MaxCollectionEntries = 16384;
        private const int MaxStringBytes = 65536;

        public static byte[] EncodeHandshakeRequestHello()
        {
            using (var ms = new MemoryStream(16))
            using (var bw = new BinaryWriter(ms, Encoding.UTF8))
            {
                WriteHeader(bw, OnRailedEventCodes.Handshake);
                bw.Write((byte)HandshakeFrameKind.HostRequestHello);
                return ms.ToArray();
            }
        }

        public static byte[] EncodeHandshakeHello(HandshakeHelloFrame frame)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));

            using (var ms = new MemoryStream(256))
            using (var bw = new BinaryWriter(ms, Encoding.UTF8))
            {
                WriteHeader(bw, OnRailedEventCodes.Handshake);
                bw.Write((byte)HandshakeFrameKind.ClientHello);
                WriteString(bw, frame.FrameworkVersion);
                WriteString(bw, frame.GameBuildId);
                WriteString(bw, frame.GameplaySchemaHash);

                var validMods = new List<HandshakeModItem>();
                if (frame.Mods != null)
                {
                    for (int i = 0; i < frame.Mods.Count; i++)
                    {
                        if (frame.Mods[i] != null) validMods.Add(frame.Mods[i]);
                    }
                }

                bw.Write(validMods.Count);
                for (int i = 0; i < validMods.Count; i++)
                {
                    WriteString(bw, validMods[i].Id);
                    WriteString(bw, validMods[i].Version);
                    bw.Write((byte)validMods[i].Environment);
                }

                return EnsureSizeLimit(ms.ToArray());
            }
        }

        public static byte[] EncodeHandshakeReject(HandshakeRejectFrame frame)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));

            using (var ms = new MemoryStream(128))
            using (var bw = new BinaryWriter(ms, Encoding.UTF8))
            {
                WriteHeader(bw, OnRailedEventCodes.Handshake);
                bw.Write((byte)HandshakeFrameKind.HostReject);
                WriteString(bw, frame.Reason);
                int count = frame.MismatchedMods != null ? frame.MismatchedMods.Count : 0;
                bw.Write(count);
                for (int i = 0; i < count; i++)
                {
                    WriteString(bw, frame.MismatchedMods[i]);
                }

                return EnsureSizeLimit(ms.ToArray());
            }
        }

        public static bool TryDecodeHandshake(
            byte[] buffer,
            int length,
            out HandshakeFrameKind kind,
            out HandshakeHelloFrame hello,
            out HandshakeRejectFrame reject)
        {
            kind = 0;
            hello = null;
            reject = null;

            try
            {
                using (BinaryReader br = OpenReader(buffer, length, OnRailedEventCodes.Handshake))
                {
                    if (br == null) return false;
                    kind = (HandshakeFrameKind)br.ReadByte();

                    if (kind == HandshakeFrameKind.HostRequestHello)
                    {
                        return IsFullyConsumed(br);
                    }

                    if (kind == HandshakeFrameKind.ClientHello)
                    {
                        var h = new HandshakeHelloFrame
                        {
                            FrameworkVersion = ReadString(br),
                            GameBuildId = ReadString(br),
                            GameplaySchemaHash = ReadString(br)
                        };
                        int count = ReadBoundedCount(br, minEntryBytes: 9);
                        var seenModIds = new HashSet<string>(StringComparer.Ordinal);
                        for (int i = 0; i < count; i++)
                        {
                            string id = ReadString(br);
                            string ver = ReadString(br);
                            byte envRaw = br.ReadByte();
                            if (string.IsNullOrEmpty(id) ||
                                !Enum.IsDefined(typeof(ModEnvironment), (int)envRaw) ||
                                !seenModIds.Add(id))
                            {
                                return false;
                            }
                            h.Mods.Add(new HandshakeModItem { Id = id, Version = ver, Environment = (ModEnvironment)envRaw });
                        }
                        if (!IsFullyConsumed(br)) return false;
                        hello = h;
                        return true;
                    }

                    if (kind == HandshakeFrameKind.HostReject)
                    {
                        var r = new HandshakeRejectFrame
                        {
                            Reason = ReadString(br)
                        };
                        int count = ReadBoundedCount(br, minEntryBytes: 4);
                        for (int i = 0; i < count; i++)
                        {
                            r.MismatchedMods.Add(ReadString(br));
                        }
                        if (!IsFullyConsumed(br)) return false;
                        reject = r;
                        return true;
                    }

                    return false;
                }
            }
            catch
            {
                return false;
            }
        }

        public static byte[] EncodeRegistrySync(RegistrySyncFrame frame)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));

            using (var ms = new MemoryStream(512))
            using (var bw = new BinaryWriter(ms, Encoding.UTF8))
            {
                WriteHeader(bw, OnRailedEventCodes.RegistrySync);
                WriteString(bw, frame.GameplaySchemaHash);

                var entKeys = frame.EntityIds != null ? new List<ResourceId>(frame.EntityIds.Keys) : new List<ResourceId>();
                entKeys.Sort();
                bw.Write(entKeys.Count);
                for (int i = 0; i < entKeys.Count; i++)
                {
                    WriteString(bw, entKeys[i].ToString());
                    bw.Write(frame.EntityIds[entKeys[i]]);
                }

                var biomeKeys = frame.BiomeIds != null ? new List<ResourceId>(frame.BiomeIds.Keys) : new List<ResourceId>();
                biomeKeys.Sort();
                bw.Write(biomeKeys.Count);
                for (int i = 0; i < biomeKeys.Count; i++)
                {
                    WriteString(bw, biomeKeys[i].ToString());
                    bw.Write(frame.BiomeIds[biomeKeys[i]]);
                }

                var modIds = new List<string>();
                if (frame.HostEnforcedConfigs != null)
                {
                    foreach (KeyValuePair<string, Dictionary<string, string>> kvp in frame.HostEnforcedConfigs)
                    {
                        if (!string.IsNullOrEmpty(kvp.Key) && kvp.Value != null)
                        {
                            modIds.Add(kvp.Key);
                        }
                    }
                }
                modIds.Sort(StringComparer.Ordinal);

                bw.Write(modIds.Count);
                for (int i = 0; i < modIds.Count; i++)
                {
                    string modId = modIds[i];
                    Dictionary<string, string> entries = frame.HostEnforcedConfigs[modId];
                    WriteString(bw, modId);

                    var sortedEntryKeys = new List<string>(entries.Keys);
                    sortedEntryKeys.Sort(StringComparer.Ordinal);
                    bw.Write(sortedEntryKeys.Count);
                    for (int k = 0; k < sortedEntryKeys.Count; k++)
                    {
                        string key = sortedEntryKeys[k];
                        WriteString(bw, key);
                        WriteString(bw, entries[key]);
                    }
                }

                WriteWagonExtensionList(bw, frame.VanillaTrainExtensions);

                return EnsureSizeLimit(ms.ToArray());
            }
        }

        public static byte[] EncodeWagonExtensionDelta(IReadOnlyList<VanillaCarriageExtensionWireEntry> entries)
        {
            using (var ms = new MemoryStream(256))
            using (var bw = new BinaryWriter(ms, Encoding.UTF8))
            {
                WriteWagonExtensionList(bw, entries);
                return EnsureSizeLimit(ms.ToArray());
            }
        }

        public static bool TryDecodeWagonExtensionDelta(byte[] payload, out List<VanillaCarriageExtensionWireEntry> entries)
        {
            entries = null;
            if (payload == null || payload.Length < 4 || payload.Length > MaxPacketBytes)
            {
                return false;
            }
            try
            {
                using (var ms = new MemoryStream(payload, writable: false))
                using (var br = new BinaryReader(ms, Encoding.UTF8))
                {
                    entries = ReadWagonExtensionList(br);
                    return IsFullyConsumed(br);
                }
            }
            catch
            {
                entries = null;
                return false;
            }
        }

        private static void WriteWagonExtensionList(BinaryWriter bw, IReadOnlyList<VanillaCarriageExtensionWireEntry> list)
        {
            int count = list != null ? list.Count : 0;
            bw.Write(count);
            for (int i = 0; i < count; i++)
            {
                VanillaCarriageExtensionWireEntry e = list[i] ?? new VanillaCarriageExtensionWireEntry();
                bw.Write(e.TrainId);
                bw.Write(e.CarriageIndex);
                bw.Write(e.EntityNetId);
                WriteString(bw, e.WagonTypeId);
                bw.Write(e.ExtendedLevel);

                int modCount = e.AttachedModules != null ? e.AttachedModules.Count : 0;
                bw.Write(modCount);
                for (int m = 0; m < modCount; m++)
                {
                    WriteString(bw, e.AttachedModules[m]);
                }

                var propKeys = e.SyncedProperties != null
                    ? new List<string>(e.SyncedProperties.Keys)
                    : new List<string>();
                propKeys.Sort(StringComparer.Ordinal);
                bw.Write(propKeys.Count);
                for (int p = 0; p < propKeys.Count; p++)
                {
                    string key = propKeys[p];
                    SyncedWireValue val = e.SyncedProperties[key] ?? new SyncedWireValue();
                    WriteString(bw, key);
                    bw.Write((byte)val.Kind);
                    bw.Write(val.RawBits);
                }
            }
        }

        private static List<VanillaCarriageExtensionWireEntry> ReadWagonExtensionList(BinaryReader br)
        {
            int count = ReadBoundedCount(br, minEntryBytes: 24);
            var list = new List<VanillaCarriageExtensionWireEntry>(count);
            for (int i = 0; i < count; i++)
            {
                var e = new VanillaCarriageExtensionWireEntry
                {
                    TrainId = br.ReadInt32(),
                    CarriageIndex = br.ReadInt32(),
                    EntityNetId = br.ReadInt32(),
                    WagonTypeId = ReadString(br),
                    ExtendedLevel = br.ReadInt32()
                };

                int modCount = ReadBoundedCount(br, minEntryBytes: 4);
                for (int m = 0; m < modCount; m++)
                {
                    e.AttachedModules.Add(ReadString(br));
                }

                int propCount = ReadBoundedCount(br, minEntryBytes: 13);
                for (int p = 0; p < propCount; p++)
                {
                    string key = ReadString(br);
                    byte kindRaw = br.ReadByte();
                    long rawBits = br.ReadInt64();
                    if (string.IsNullOrEmpty(key) || !Enum.IsDefined(typeof(SyncedPropertyValueKind), (int)kindRaw))
                    {
                        throw new InvalidDataException("Invalid synced property entry in wagon extension wire payload.");
                    }
                    if (e.SyncedProperties.ContainsKey(key))
                    {
                        throw new InvalidDataException("Duplicate synced property key '" + key + "' in wagon extension wire payload.");
                    }
                    e.SyncedProperties[key] = new SyncedWireValue
                    {
                        Kind = (SyncedPropertyValueKind)kindRaw,
                        RawBits = rawBits
                    };
                }

                list.Add(e);
            }
            return list;
        }

        public static bool TryDecodeRegistrySync(byte[] buffer, int length, out RegistrySyncFrame frame)
        {
            frame = null;
            try
            {
                using (BinaryReader br = OpenReader(buffer, length, OnRailedEventCodes.RegistrySync))
                {
                    if (br == null) return false;
                    var f = new RegistrySyncFrame
                    {
                        GameplaySchemaHash = ReadString(br)
                    };

                    int entCount = ReadBoundedCount(br, minEntryBytes: 6);
                    for (int i = 0; i < entCount; i++)
                    {
                        string idStr = ReadString(br);
                        ushort netId = br.ReadUInt16();
                        if (!ResourceId.TryParse(idStr, out ResourceId resId) || f.EntityIds.ContainsKey(resId))
                        {
                            return false;
                        }
                        f.EntityIds[resId] = netId;
                    }

                    int biomeCount = ReadBoundedCount(br, minEntryBytes: 8);
                    for (int i = 0; i < biomeCount; i++)
                    {
                        string idStr = ReadString(br);
                        int biomeId = br.ReadInt32();
                        if (!ResourceId.TryParse(idStr, out ResourceId resId) || f.BiomeIds.ContainsKey(resId))
                        {
                            return false;
                        }
                        f.BiomeIds[resId] = biomeId;
                    }

                    int modCount = ReadBoundedCount(br, minEntryBytes: 8);
                    for (int i = 0; i < modCount; i++)
                    {
                        string modId = ReadString(br);
                        if (string.IsNullOrEmpty(modId) || f.HostEnforcedConfigs.ContainsKey(modId))
                        {
                            return false;
                        }

                        int entryCount = ReadBoundedCount(br, minEntryBytes: 8);
                        var dict = new Dictionary<string, string>(Math.Min(entryCount, 64), StringComparer.Ordinal);
                        for (int j = 0; j < entryCount; j++)
                        {
                            string key = ReadString(br);
                            string val = ReadString(br);
                            if (string.IsNullOrEmpty(key) || dict.ContainsKey(key))
                            {
                                return false;
                            }
                            dict[key] = val;
                        }
                        f.HostEnforcedConfigs[modId] = dict;
                    }

                    // Optional trailing section for backward compatibility with M3 payloads
                    if (br.BaseStream.Position < br.BaseStream.Length)
                    {
                        f.VanillaTrainExtensions = ReadWagonExtensionList(br);
                    }

                    if (!IsFullyConsumed(br)) return false;
                    frame = f;
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        public static byte[] EncodeChannelMessage(byte eventCode, ResourceId channel, byte[] payload)
        {
            if (payload == null) payload = new byte[0];
            return EncodeChannelMessage(eventCode, channel, new ArraySegment<byte>(payload, 0, payload.Length));
        }

        public static byte[] EncodeChannelMessage(byte eventCode, ResourceId channel, ArraySegment<byte> payload)
        {
            if (eventCode != OnRailedEventCodes.ChannelReliable && eventCode != OnRailedEventCodes.ChannelUnreliable)
            {
                throw new ArgumentOutOfRangeException(nameof(eventCode));
            }
            if (!channel.IsValid) throw new ArgumentException("Channel must be a valid ResourceId.", nameof(channel));
            if (payload.Array == null)
            {
                payload = new ArraySegment<byte>(new byte[0], 0, 0);
            }
            if (payload.Count > MaxChannelPayloadBytes)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(payload),
                    "Channel payload (" + payload.Count + " bytes) exceeds limit (" + MaxChannelPayloadBytes + " bytes).");
            }

            using (var ms = new MemoryStream(32 + payload.Count))
            using (var bw = new BinaryWriter(ms, Encoding.UTF8))
            {
                WriteHeader(bw, eventCode);
                WriteString(bw, channel.ToString());
                bw.Write(payload.Count);
                if (payload.Count > 0)
                {
                    bw.Write(payload.Array, payload.Offset, payload.Count);
                }
                return EnsureSizeLimit(ms.ToArray());
            }
        }

        public static bool TryDecodeChannelMessage(
            byte eventCode,
            byte[] buffer,
            int length,
            out ResourceId channel,
            out byte[] payload)
        {
            channel = default(ResourceId);
            payload = null;

            try
            {
                using (BinaryReader br = OpenReader(buffer, length, eventCode))
                {
                    if (br == null) return false;
                    string chStr = ReadString(br);
                    if (!ResourceId.TryParse(chStr, out channel)) return false;

                    int payloadLen = br.ReadInt32();
                    long remaining = br.BaseStream.Length - br.BaseStream.Position;
                    int maxAllowed = channel == OnRailedEventCodes.WagonExtensionSyncChannel
                        ? MaxPacketBytes
                        : MaxChannelPayloadBytes;
                    if (payloadLen < 0 || payloadLen > maxAllowed || payloadLen != remaining)
                    {
                        return false;
                    }

                    payload = br.ReadBytes(payloadLen);
                    return payload.Length == payloadLen && IsFullyConsumed(br);
                }
            }
            catch
            {
                return false;
            }
        }

        private const byte CombatActionKindPlayerKill = 1;

        public static byte[] EncodePlayerKillRequest(int playerEntityId)
        {
            using (var ms = new MemoryStream(5))
            using (var bw = new BinaryWriter(ms, Encoding.UTF8))
            {
                bw.Write(CombatActionKindPlayerKill);
                bw.Write(playerEntityId);
                return ms.ToArray();
            }
        }

        public static bool TryDecodePlayerKillRequest(byte[] payload, out int playerEntityId)
        {
            playerEntityId = 0;
            if (payload == null || payload.Length != 5) return false;
            using (var ms = new MemoryStream(payload))
            using (var br = new BinaryReader(ms, Encoding.UTF8))
            {
                byte kind = br.ReadByte();
                if (kind != CombatActionKindPlayerKill) return false;
                playerEntityId = br.ReadInt32();
                return playerEntityId != 0;
            }
        }

        private static void WriteHeader(BinaryWriter bw, byte eventCode)
        {
            bw.Write(Magic, 0, 4);
            bw.Write(ProtocolVersion);
            bw.Write(eventCode);
        }

        private static BinaryReader OpenReader(byte[] buffer, int length, byte expectedEventCode)
        {
            if (buffer == null || length < 6 || length > buffer.Length || length > MaxPacketBytes)
            {
                return null;
            }

            if (buffer[0] != Magic[0] || buffer[1] != Magic[1] || buffer[2] != Magic[2] || buffer[3] != Magic[3])
            {
                return null;
            }

            if (buffer[4] != ProtocolVersion || buffer[5] != expectedEventCode)
            {
                return null;
            }

            var ms = new MemoryStream(buffer, 0, length, writable: false);
            ms.Position = 6;
            return new BinaryReader(ms, Encoding.UTF8);
        }

        private static bool IsFullyConsumed(BinaryReader br) =>
            br.BaseStream.Position == br.BaseStream.Length;

        private static void WriteString(BinaryWriter bw, string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                bw.Write(0);
                return;
            }

            byte[] bytes = Encoding.UTF8.GetBytes(value);
            if (bytes.Length > MaxStringBytes)
            {
                throw new InvalidOperationException("Wire string exceeds maximum allowed byte length (" + MaxStringBytes + ").");
            }
            bw.Write(bytes.Length);
            bw.Write(bytes, 0, bytes.Length);
        }

        private static string ReadString(BinaryReader br)
        {
            int len = br.ReadInt32();
            if (len == 0) return string.Empty;
            long remaining = br.BaseStream.Length - br.BaseStream.Position;
            if (len < 0 || len > MaxStringBytes || len > remaining)
            {
                throw new InvalidDataException("Invalid wire string length: " + len);
            }
            byte[] bytes = br.ReadBytes(len);
            return Encoding.UTF8.GetString(bytes);
        }

        private static int ReadBoundedCount(BinaryReader br, int minEntryBytes)
        {
            int count = br.ReadInt32();
            long remaining = br.BaseStream.Length - br.BaseStream.Position;
            if (count < 0 || count > MaxCollectionEntries || (long)count * minEntryBytes > remaining)
            {
                throw new InvalidDataException("Invalid wire collection count: " + count);
            }
            return count;
        }

        private static byte[] EnsureSizeLimit(byte[] packet)
        {
            if (packet.Length > MaxPacketBytes)
            {
                throw new InvalidOperationException(
                    "OnRailed network packet (" + packet.Length + " bytes) exceeds maximum limit (" + MaxPacketBytes + " bytes).");
            }
            return packet;
        }
    }
}
