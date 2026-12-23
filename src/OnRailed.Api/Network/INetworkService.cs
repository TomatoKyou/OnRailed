using System;

namespace OnRailed.Api.Network
{
    public enum NetworkDelivery
    {
        Reliable = 0,
        Unreliable = 1
    }

    public readonly struct NetworkMessageContext
    {
        public ResourceId Channel { get; }
        public int SenderPeerId { get; }
        public bool IsFromHost { get; }
        public NetworkDelivery Delivery { get; }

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
    /// All registered channel callbacks are dispatched on the main game thread during Game.Update.
    /// </summary>
    public interface INetworkService
    {
        bool IsConnected { get; }
        bool IsHost { get; }
        int LocalPeerId { get; }

        IDisposable RegisterChannel(ResourceId channel, Action<NetworkMessageContext, byte[]> handler);
        bool UnregisterChannel(ResourceId channel);

        void SendToHost(ResourceId channel, byte[] payload, NetworkDelivery delivery = NetworkDelivery.Reliable);
        void SendToPeer(int peerId, ResourceId channel, byte[] payload, NetworkDelivery delivery = NetworkDelivery.Reliable);
        void Broadcast(ResourceId channel, byte[] payload, NetworkDelivery delivery = NetworkDelivery.Reliable);
    }
}
