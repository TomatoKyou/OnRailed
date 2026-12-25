using System;

namespace OnRailed.Api.Network
{
    /// <summary>
    /// Delivery guarantee for custom named Photon messaging channels.
    /// </summary>
    public enum NetworkDelivery
    {
        /// <summary>Reliable ordered delivery over EventCode 182.</summary>
        Reliable = 0,
        /// <summary>Unreliable low-latency delivery over EventCode 183.</summary>
        Unreliable = 1
    }

    /// <summary>
    /// Metadata describing a received custom channel message.
    /// </summary>
    public readonly struct NetworkMessageContext
    {
        /// <summary>Gets the named channel resource identifier.</summary>
        public ResourceId Channel { get; }
        /// <summary>Gets the Photon sender peer ID.</summary>
        public int SenderPeerId { get; }
        /// <summary>Gets whether the sender is the authenticated room host.</summary>
        public bool IsFromHost { get; }
        /// <summary>Gets the delivery mode on which the message arrived.</summary>
        public NetworkDelivery Delivery { get; }

        /// <summary>Initializes a new <see cref="NetworkMessageContext"/>.</summary>
        public NetworkMessageContext(ResourceId channel, int senderPeerId, bool isFromHost, NetworkDelivery delivery)
        {
            Channel = channel;
            SenderPeerId = senderPeerId;
            IsFromHost = isFromHost;
            Delivery = delivery;
        }
    }

    /// <summary>
    /// Mod-scoped named network messaging service over OnRailed Photon channels (EventCodes 182/183).
    /// All registered channel callbacks are dispatched on the main game thread during <c>Game.Update</c>.
    /// </summary>
    public interface INetworkService
    {
        /// <summary>Gets whether a Photon multiplayer transport session is currently connected.</summary>
        bool IsConnected { get; }
        /// <summary>Gets whether the local peer is the room host.</summary>
        bool IsHost { get; }
        /// <summary>Gets the local peer ID inside the room (-1 when offline).</summary>
        int LocalPeerId { get; }

        /// <summary>Subscribes a main-thread message handler to a named channel.</summary>
        IDisposable RegisterChannel(ResourceId channel, Action<NetworkMessageContext, byte[]> handler);
        /// <summary>Unregisters all handlers owned by the calling mod on <paramref name="channel"/>.</summary>
        bool UnregisterChannel(ResourceId channel);

        /// <summary>Sends a payload to the authenticated room host.</summary>
        void SendToHost(ResourceId channel, byte[] payload, NetworkDelivery delivery = NetworkDelivery.Reliable);
        /// <summary>Sends a payload to a specific peer in the room.</summary>
        void SendToPeer(int peerId, ResourceId channel, byte[] payload, NetworkDelivery delivery = NetworkDelivery.Reliable);
        /// <summary>Broadcasts a payload to all verified peers in the room.</summary>
        void Broadcast(ResourceId channel, byte[] payload, NetworkDelivery delivery = NetworkDelivery.Reliable);
    }
}
