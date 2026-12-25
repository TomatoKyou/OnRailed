namespace OnRailed.Api.LowLevel
{
    /// <summary>
    /// Opt-in Escape Hatch context exposing low-level reflection, scoped patching, raw networking,
    /// world/replay save data, FNA render/input hooks, and decoupled cross-mod interop.
    /// Available only to mods declaring <c>"usesLowLevelApi": true</c> in <c>onrailed.mod.json</c>.
    /// </summary>
    public interface ILowLevelModContext
    {
        /// <summary>Gets the mod identifier that owns this scoped Low-Level context.</summary>
        string ModId { get; }

        /// <summary>Gets the symbol resolver and custom static IL anchor registration service.</summary>
        ILowLevelSymbolResolver Symbols { get; }

        /// <summary>Gets the mod-scoped Harmony patch manager guarded against safety isolation tampering.</summary>
        ILowLevelPatchService Patches { get; }

        /// <summary>Gets the raw Photon Event 182/183 byte-segment messaging service routed by mod ID and sub-channel.</summary>
        ILowLevelNetworkService RawNetwork { get; }

        /// <summary>Gets the arbitrary world/replay-scoped persistence store backed by sidecar <c>modCustomData</c>.</summary>
        ILowLevelSaveDataService RawSaveData { get; }

        /// <summary>Gets the FNA render stage and input interception hook service.</summary>
        ILowLevelRenderInputService RenderInput { get; }

        /// <summary>Gets the decoupled, ResourceId-keyed inter-mod interop registry.</summary>
        ILowLevelInteropRegistry Interop { get; }
    }
}
