using System;
using OnRailed.Api.Network;

namespace OnRailed.Api.LowLevel
{
    /// <summary>
    /// Metadata describing a raw Low-Level network message delivered on the main game thread.
    /// </summary>
    public sealed class LowLevelRawMessageContext
    {
        /// <summary>Gets the owning mod identifier.</summary>
        public string ModId { get; }

        /// <summary>Gets the numeric sub-channel identifier within the mod namespace.</summary>
        public ushort SubChannelId { get; }

        /// <summary>Gets the Photon peer ID of the sender.</summary>
        public int SenderPeerId { get; }

        /// <summary>Gets whether the sender is the session host.</summary>
        public bool IsFromHost { get; }

        /// <summary>Gets the delivery mode (<see cref="NetworkDelivery.Reliable"/> or <see cref="NetworkDelivery.Unreliable"/>).</summary>
        public NetworkDelivery Delivery { get; }

        /// <summary>Initializes a new <see cref="LowLevelRawMessageContext"/> instance.</summary>
        /// <param name="modId">Owning mod identifier.</param>
        /// <param name="subChannelId">Sub-channel identifier.</param>
        /// <param name="senderPeerId">Sender Photon peer ID.</param>
        /// <param name="isFromHost"><c>true</c> if sent by the host peer.</param>
        /// <param name="delivery">Message delivery mode.</param>
        public LowLevelRawMessageContext(
            string modId,
            ushort subChannelId,
            int senderPeerId,
            bool isFromHost,
            NetworkDelivery delivery)
        {
            ModId = modId ?? string.Empty;
            SubChannelId = subChannelId;
            SenderPeerId = senderPeerId;
            IsFromHost = isFromHost;
            Delivery = delivery;
        }
    }

    /// <summary>
    /// Delegate invoked on the main game thread when a raw Low-Level network packet arrives.
    /// </summary>
    /// <param name="context">Message routing and sender metadata.</param>
    /// <param name="payload">Payload byte segment (valid during callback invocation).</param>
    public delegate void LowLevelRawMessageHandler(LowLevelRawMessageContext context, ArraySegment<byte> payload);

    /// <summary>
    /// Low-overhead raw byte-segment messaging service multiplexed over Photon Event 182 (Reliable) and Event 183 (Unreliable).
    /// Inherits handshake peer verification, main-thread dispatch, and payload size caps from the core transport coordinator.
    /// </summary>
    public interface ILowLevelNetworkService
    {
        /// <summary>Gets whether a Photon multiplayer session is currently connected.</summary>
        bool IsConnected { get; }

        /// <summary>Gets whether the local peer is the room host.</summary>
        bool IsHost { get; }

        /// <summary>Gets the local Photon peer ID, or <c>-1</c> when disconnected.</summary>
        int LocalPeerId { get; }

        /// <summary>Gets the maximum permitted payload length in bytes per message.</summary>
        int MaxPayloadBytes { get; }

        /// <summary>Registers a main-thread handler for the specified mod-local sub-channel ID.</summary>
        /// <param name="subChannelId">Mod-local sub-channel identifier (<c>0..65535</c>).</param>
        /// <param name="handler">Callback invoked on incoming verified messages.</param>
        /// <returns>Disposable subscription token.</returns>
        IDisposable RegisterHandler(ushort subChannelId, LowLevelRawMessageHandler handler);

        /// <summary>Unregisters all handlers owned by this mod on the specified sub-channel ID.</summary>
        /// <param name="subChannelId">Sub-channel identifier.</param>
        /// <returns><c>true</c> if at least one handler was removed; otherwise <c>false</c>.</returns>
        bool UnregisterHandler(ushort subChannelId);

        /// <summary>Sends a raw byte segment to the room host.</summary>
        /// <param name="subChannelId">Mod-local sub-channel identifier.</param>
        /// <param name="payload">Bytes to send (must not exceed <see cref="MaxPayloadBytes"/>).</param>
        /// <param name="delivery">Reliable (Event 182) or Unreliable (Event 183).</param>
        void SendToHost(ushort subChannelId, ArraySegment<byte> payload, NetworkDelivery delivery);

        /// <summary>Sends a raw byte segment to a specific peer (host authority rules apply).</summary>
        /// <param name="peerId">Target Photon peer ID.</param>
        /// <param name="subChannelId">Mod-local sub-channel identifier.</param>
        /// <param name="payload">Bytes to send (must not exceed <see cref="MaxPayloadBytes"/>).</param>
        /// <param name="delivery">Reliable (Event 182) or Unreliable (Event 183).</param>
        void SendToPeer(int peerId, ushort subChannelId, ArraySegment<byte> payload, NetworkDelivery delivery);

        /// <summary>Broadcasts a raw byte segment to all verified peers in the room.</summary>
        /// <param name="subChannelId">Mod-local sub-channel identifier.</param>
        /// <param name="payload">Bytes to send (must not exceed <see cref="MaxPayloadBytes"/>).</param>
        /// <param name="delivery">Reliable (Event 182) or Unreliable (Event 183).</param>
        void Broadcast(ushort subChannelId, ArraySegment<byte> payload, NetworkDelivery delivery);
    }
}
