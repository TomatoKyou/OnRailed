using System.Collections.Generic;

namespace OnRailed.Api.Assets
{
    /// <summary>
    /// Provides read-only queries over all mod-supplied presentation assets (3D models, 2D sprites,
    /// audio clips, and JSON UI documents) discovered and mounted by OnRailed.
    /// </summary>
    public interface IAssetService
    {
        /// <summary>Checks whether a mod-registered 3D model exists for <paramref name="modelId"/>.</summary>
        bool HasModel(ResourceId modelId);

        /// <summary>Checks whether a 3D model exists by raw dictionary key.</summary>
        bool HasModel(string key);

        /// <summary>Checks whether a mod-registered 2D sprite exists for <paramref name="spriteId"/>.</summary>
        bool HasSprite(ResourceId spriteId);

        /// <summary>Checks whether a 2D sprite exists by raw dictionary key.</summary>
        bool HasSprite(string key);

        /// <summary>Checks whether a mod-registered sound asset exists for <paramref name="soundId"/>.</summary>
        bool HasSound(ResourceId soundId);

        /// <summary>Checks whether a mod-registered JSON UI document exists for <paramref name="uiId"/>.</summary>
        bool HasUiDocument(ResourceId uiId);

        /// <summary>Attempts to retrieve raw JSON text for a mounted UI document name.</summary>
        bool TryGetUiJson(string documentName, out string json);

        /// <summary>Gets all registered mod 3D model identifiers.</summary>
        IReadOnlyCollection<ResourceId> RegisteredModels { get; }

        /// <summary>Gets all registered mod 2D sprite identifiers.</summary>
        IReadOnlyCollection<ResourceId> RegisteredSprites { get; }

        /// <summary>Gets all registered mod audio clip identifiers.</summary>
        IReadOnlyCollection<ResourceId> RegisteredSounds { get; }

        /// <summary>Gets all registered mod JSON UI document identifiers.</summary>
        IReadOnlyCollection<ResourceId> RegisteredUiDocuments { get; }
    }
}
