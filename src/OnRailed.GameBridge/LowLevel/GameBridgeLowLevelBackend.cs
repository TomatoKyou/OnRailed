using System.Collections.Generic;
using System.Runtime.CompilerServices;
using OnRailed.Api.LowLevel;
using OnRailed.Runtime.LowLevel;

[assembly: InternalsVisibleTo("OnRailed.NetSim.Tests")]

namespace OnRailed.GameBridge.LowLevel
{
    internal sealed class GameBridgeLowLevelBackend : ILowLevelBridgeBackend
    {
        private readonly LowLevelSymbolService _symbols;
        private readonly LowLevelPatchManager _patches;
        private readonly LowLevelRenderInputHooks _renderInput;

        public GameBridgeLowLevelBackend(
            LowLevelSymbolService symbols,
            LowLevelPatchManager patches,
            LowLevelRenderInputHooks renderInput)
        {
            _symbols = symbols;
            _patches = patches;
            _renderInput = renderInput;
        }

        public ILowLevelSymbolResolver CreateSymbolResolver(string modId) =>
            _symbols.CreateScopedResolver(modId);

        public ILowLevelPatchService CreatePatchService(string modId) =>
            _patches.CreateScopedService(modId);

        public ILowLevelRenderInputService CreateRenderInputService(string modId) =>
            _renderInput.CreateScopedService(modId);

        public void UnregisterAllForMod(string modId)
        {
            _renderInput.UnregisterAllForMod(modId);
            _patches.UnpatchAllForMod(modId);
            _symbols.UnregisterMod(modId);
        }

        public void Shutdown()
        {
            _renderInput.ClearAll();
            _patches.UnpatchAll();
        }

        public IReadOnlyList<string> FormatActivePatchesReport() =>
            _patches.FormatActivePatchesReport();
    }
}
