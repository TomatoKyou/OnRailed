using System;
using System.Collections.Generic;

namespace OnRailed.Api.LowLevel
{
    /// <summary>
    /// Read-only view over a mod's isolated <c>modCustomData</c> section within a save or replay sidecar.
    /// </summary>
    public interface ILowLevelSaveDataReader
    {
        /// <summary>Gets all keys currently stored under this mod's JSON and binary namespaces.</summary>
        /// <returns>Read-only collection of entry keys.</returns>
        IReadOnlyCollection<string> GetKeys();

        /// <summary>Attempts to read a raw JSON value by key.</summary>
        /// <param name="key">Non-empty entry key.</param>
        /// <param name="rawJson">Receives the serialized JSON string if present.</param>
        /// <returns><c>true</c> if a JSON entry with <paramref name="key"/> exists; otherwise <c>false</c>.</returns>
        bool TryGetJson(string key, out string rawJson);

        /// <summary>Attempts to read a binary blob by key (returns a defensive copy).</summary>
        /// <param name="key">Non-empty entry key.</param>
        /// <param name="data">Receives a copy of the stored byte array if present.</param>
        /// <returns><c>true</c> if a binary entry with <paramref name="key"/> exists; otherwise <c>false</c>.</returns>
        bool TryGetBytes(string key, out byte[] data);
    }

    /// <summary>
    /// Mutable writer over a mod's isolated <c>modCustomData</c> section persisted atomically in sidecar v2 files.
    /// </summary>
    public interface ILowLevelSaveDataWriter : ILowLevelSaveDataReader
    {
        /// <summary>Validates and stores a JSON payload string under <paramref name="key"/>.</summary>
        /// <param name="key">Non-empty entry key.</param>
        /// <param name="rawJson">Valid JSON string.</param>
        void SetJson(string key, string rawJson);

        /// <summary>Stores a defensive copy of a binary byte array (Base64-encoded in sidecar JSON) under <paramref name="key"/>.</summary>
        /// <param name="key">Non-empty entry key.</param>
        /// <param name="data">Non-null byte array within the per-mod size limit.</param>
        void SetBytes(string key, byte[] data);

        /// <summary>Removes a JSON or binary entry by key.</summary>
        /// <param name="key">Entry key to remove.</param>
        /// <returns><c>true</c> if an entry was removed; otherwise <c>false</c>.</returns>
        bool Remove(string key);

        /// <summary>Removes all JSON and binary entries stored for this mod in the active session.</summary>
        void Clear();
    }

    /// <summary>
    /// Base class for mod-defined world/replay persistence participants invoked around sidecar save, load, and session reset.
    /// </summary>
    public abstract class LowLevelSaveDataParticipant
    {
        /// <summary>Called immediately before writing a save or replay sidecar file.</summary>
        /// <param name="writer">Mod-isolated save writer.</param>
        public virtual void OnBeforeSave(ILowLevelSaveDataWriter writer)
        {
        }

        /// <summary>Called after a save or replay sidecar file has been validated and loaded.</summary>
        /// <param name="reader">Mod-isolated save reader.</param>
        public virtual void OnAfterLoad(ILowLevelSaveDataReader reader)
        {
        }

        /// <summary>Called when starting a fresh session or loading a save/replay without a sidecar.</summary>
        public virtual void OnSessionReset()
        {
        }
    }

    /// <summary>
    /// Arbitrary world- and replay-scoped persistence service isolated under <c>modCustomData.&lt;mod_id&gt;</c>.
    /// </summary>
    public interface ILowLevelSaveDataService : ILowLevelSaveDataWriter
    {
        /// <summary>Registers a save lifecycle participant for this mod.</summary>
        /// <param name="participant">Participant instance receiving save/load/reset callbacks.</param>
        /// <returns>Disposable registration token.</returns>
        IDisposable RegisterParticipant(LowLevelSaveDataParticipant participant);
    }
}
