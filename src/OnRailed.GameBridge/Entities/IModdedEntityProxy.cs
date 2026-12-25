using System;
using OnRailed.Api;
using OnRailed.Runtime.Network;

namespace OnRailed.GameBridge.Entities
{
    /// <summary>
    /// Interface implemented by all System.Reflection.Emit entity proxy types in OnRailed.DynamicEntities.
    /// </summary>
    public interface IModdedEntityProxy
    {
        ResourceId DefinitionId { get; }
        ReplicableEntityCategory Category { get; }
        Array GetModdedSyncSlots();
        void SetModdedSyncSlots(Array slots);
    }
}
