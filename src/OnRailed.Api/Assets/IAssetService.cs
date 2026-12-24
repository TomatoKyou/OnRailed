using System.Collections.Generic;

namespace OnRailed.Api.Assets
{
    /// <summary>
    /// Provides read-only queries over all mod-supplied presentation assets (3D models, 2D sprites,
    /// audio clips, and JSON UI documents) discovered and mounted by OnRailed.
    /// </summary>
    public interface IAssetService
    {
        bool HasModel(ResourceId modelId);
        bool HasModel(string key);

        bool HasSprite(ResourceId spriteId);
        bool HasSprite(string key);

        bool HasSound(ResourceId soundId);

        bool HasUiDocument(ResourceId uiId);
        bool TryGetUiJson(string documentName, out string json);

        IReadOnlyCollection<ResourceId> RegisteredModels { get; }
        IReadOnlyCollection<ResourceId> RegisteredSprites { get; }
        IReadOnlyCollection<ResourceId> RegisteredSounds { get; }
        IReadOnlyCollection<ResourceId> RegisteredUiDocuments { get; }
    }
}
