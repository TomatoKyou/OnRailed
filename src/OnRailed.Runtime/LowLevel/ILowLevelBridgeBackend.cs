using System.Collections.Generic;
using OnRailed.Api.LowLevel;

namespace OnRailed.Runtime.LowLevel
{
    public interface ILowLevelBridgeBackend
    {
        ILowLevelSymbolResolver CreateSymbolResolver(string modId);
        ILowLevelPatchService CreatePatchService(string modId);
        ILowLevelRenderInputService CreateRenderInputService(string modId);
        void UnregisterAllForMod(string modId);
        void Shutdown();
        IReadOnlyList<string> FormatActivePatchesReport();
    }
}
