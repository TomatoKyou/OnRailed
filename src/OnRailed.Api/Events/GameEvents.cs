using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace OnRailed.Api.Events
{
    /// <summary>Raised after the FNA game instance completes <c>Initialize()</c>.</summary>
    public sealed class GameInitializedEvent
    {
        /// <summary>Gets the detected Steam BuildID.</summary>
        public string GameBuildId { get; }
        /// <summary>Gets the active OnRailed framework version.</summary>
        public string FrameworkVersion { get; }
        /// <summary>Gets the game instance object.</summary>
        public object GameInstance { get; }

        /// <summary>Initializes a new <see cref="GameInitializedEvent"/>.</summary>
        public GameInitializedEvent(string gameBuildId, string frameworkVersion, object gameInstance)
        {
            GameBuildId = gameBuildId ?? string.Empty;
            FrameworkVersion = frameworkVersion ?? string.Empty;
            GameInstance = gameInstance;
        }
    }

    /// <summary>Raised after the game completes <c>LoadContent()</c>.</summary>
    public sealed class GameContentLoadedEvent
    {
        /// <summary>Gets the vanilla display version string.</summary>
        public string GameVersion { get; }
        /// <summary>Gets the detected Steam BuildID.</summary>
        public string GameBuildId { get; }
        /// <summary>Gets the game instance object.</summary>
        public object GameInstance { get; }

        /// <summary>Initializes a new <see cref="GameContentLoadedEvent"/>.</summary>
        public GameContentLoadedEvent(string gameVersion, string gameBuildId, object gameInstance)
        {
            GameVersion = gameVersion ?? string.Empty;
            GameBuildId = gameBuildId ?? string.Empty;
            GameInstance = gameInstance;
        }
    }

    /// <summary>Raised every frame after <c>Game.Update</c>.</summary>
    public sealed class GameTickEvent
    {
        /// <summary>Gets total elapsed game time.</summary>
        public TimeSpan TotalGameTime { get; }
        /// <summary>Gets elapsed time since the previous frame.</summary>
        public TimeSpan ElapsedGameTime { get; }
        /// <summary>Gets the monotonically increasing tick counter.</summary>
        public long TickCount { get; }

        /// <summary>Initializes a new <see cref="GameTickEvent"/>.</summary>
        public GameTickEvent(TimeSpan totalGameTime, TimeSpan elapsedGameTime, long tickCount)
        {
            TotalGameTime = totalGameTime;
            ElapsedGameTime = elapsedGameTime;
            TickCount = tickCount;
        }
    }

    /// <summary>Raised whenever train speed is calculated so mods can inspect or adjust <see cref="CalculatedSpeed"/>.</summary>
    public sealed class TrainSpeedCalculatingEvent
    {
        /// <summary>Gets the unadjusted (post-modifier) speed in tiles/second.</summary>
        public float BaseSpeed { get; }
        /// <summary>Gets or sets the final speed in tiles/second.</summary>
        public float CalculatedSpeed { get; set; }

        /// <summary>Initializes a new <see cref="TrainSpeedCalculatingEvent"/>.</summary>
        public TrainSpeedCalculatingEvent(float baseSpeed)
        {
            BaseSpeed = baseSpeed;
            CalculatedSpeed = baseSpeed;
        }
    }

    /// <summary>Raised when the train arrives at a station.</summary>
    public sealed class StationReachedEvent
    {
        /// <summary>Gets the vanilla statistics event ID.</summary>
        public int StatisticsTypeId { get; }
        /// <summary>Gets the mode hint (<c>"Quick"</c>, <c>"Versus"</c>, <c>"Endless"</c>, or <c>"EndStation"</c>).</summary>
        public string ModeHint { get; }
        /// <summary>Gets the recorded distance or count value.</summary>
        public float Amount { get; }

        /// <summary>Initializes a new <see cref="StationReachedEvent"/>.</summary>
        public StationReachedEvent(int statisticsTypeId, string modeHint, float amount)
        {
            StatisticsTypeId = statisticsTypeId;
            ModeHint = modeHint ?? string.Empty;
            Amount = amount;
        }
    }

    /// <summary>Raised after a station shop chunk is generated.</summary>
    public sealed class ShopGeneratingEvent
    {
        /// <summary>Gets the target biome numeric identifier.</summary>
        public int BiomeId { get; }
        /// <summary>Gets the raw vanilla shop instance.</summary>
        public object ShopInstance { get; }
        /// <summary>Gets the raw generated map chunk instance.</summary>
        public object GeneratedChunk { get; }

        /// <summary>Initializes a new <see cref="ShopGeneratingEvent"/>.</summary>
        public ShopGeneratingEvent(int biomeId, object shopInstance, object generatedChunk)
        {
            BiomeId = biomeId;
            ShopInstance = shopInstance;
            GeneratedChunk = generatedChunk;
        }
    }

    /// <summary>Raised when candidate biomes are selected for a session.</summary>
    public sealed class BiomeSelectingEvent
    {
        /// <summary>Gets the selector context tag (<c>"endless"</c>, <c>"quick"</c>, or <c>"versus"</c>).</summary>
        public string SelectorTag { get; }
        /// <summary>Gets the mutable candidate biome numeric ID list.</summary>
        public IList<int> CandidateBiomeIds { get; }

        /// <summary>Initializes a new <see cref="BiomeSelectingEvent"/>.</summary>
        public BiomeSelectingEvent(string selectorTag, IList<int> candidateBiomeIds)
        {
            SelectorTag = selectorTag ?? string.Empty;
            CandidateBiomeIds = candidateBiomeIds ?? new List<int>();
        }
    }

    /// <summary>Raised when a new map chunk is constructed.</summary>
    public sealed class ChunkGeneratingEvent
    {
        /// <summary>Gets chunk width in tiles.</summary>
        public int Width { get; }
        /// <summary>Gets chunk height in tiles.</summary>
        public int Height { get; }
        /// <summary>Gets whether this chunk is a special/shop chunk.</summary>
        public bool IsSpecial { get; }
        /// <summary>Gets the biome numeric identifier.</summary>
        public int BiomeId { get; }
        /// <summary>Gets the raw chunk object.</summary>
        public object ChunkInstance { get; }

        /// <summary>Initializes a new <see cref="ChunkGeneratingEvent"/>.</summary>
        public ChunkGeneratingEvent(int width, int height, bool isSpecial, int biomeId, object chunkInstance)
        {
            Width = width;
            Height = height;
            IsSpecial = isSpecial;
            BiomeId = biomeId;
            ChunkInstance = chunkInstance;
        }
    }

    /// <summary>Raised before a train enters game-over state; set <see cref="IsCancelled"/> to prevent defeat.</summary>
    public sealed class GameOverCheckingEvent : ICancellableEvent
    {
        /// <summary>Gets the raw train entity object.</summary>
        public object TrainInstance { get; }
        /// <summary>Gets or sets whether game over should be cancelled.</summary>
        public bool IsCancelled { get; set; }

        /// <summary>Initializes a new <see cref="GameOverCheckingEvent"/>.</summary>
        public GameOverCheckingEvent(object trainInstance)
        {
            TrainInstance = trainInstance;
            IsCancelled = false;
        }
    }

    /// <summary>Raised after loading a JSON UI screen definition so mods can transform <see cref="JsonContent"/>.</summary>
    public sealed class UiBuildingEvent
    {
        /// <summary>Gets the logical UI screen path.</summary>
        public string ScreenPath { get; }
        /// <summary>Gets or sets the JSON document string.</summary>
        public string JsonContent { get; set; }

        /// <summary>Initializes a new <see cref="UiBuildingEvent"/>.</summary>
        public UiBuildingEvent(string screenPath, string jsonContent)
        {
            ScreenPath = screenPath ?? string.Empty;
            JsonContent = jsonContent ?? string.Empty;
        }
    }

    /// <summary>Raised when a Photon Event 180 handshake is rejected due to mod or schema mismatch.</summary>
    public sealed class MultiplayerHandshakeRejectedEvent
    {
        /// <summary>Gets the peer ID involved in the rejection.</summary>
        public int PeerId { get; }
        /// <summary>Gets the human-readable rejection reason.</summary>
        public string Reason { get; }
        /// <summary>Gets the list of mismatched mod or schema entries.</summary>
        public IReadOnlyList<string> MismatchedMods { get; }

        /// <summary>Initializes a new <see cref="MultiplayerHandshakeRejectedEvent"/>.</summary>
        public MultiplayerHandshakeRejectedEvent(int peerId, string reason, IReadOnlyList<string> mismatchedMods)
        {
            PeerId = peerId;
            Reason = reason ?? string.Empty;
            MismatchedMods = mismatchedMods != null
                ? new ReadOnlyCollection<string>(new List<string>(mismatchedMods))
                : new ReadOnlyCollection<string>(new string[0]);
        }
    }

    /// <summary>Raised when loading a save or replay is safely aborted due to missing mods or corrupt sidecar data.</summary>
    public sealed class SaveLoadAbortedEvent
    {
        /// <summary>Gets the storage-relative path of the save or replay file.</summary>
        public string SavePath { get; }
        /// <summary>Gets the human-readable abort reason.</summary>
        public string Reason { get; }
        /// <summary>Gets the list of missing mod or content identifiers.</summary>
        public IReadOnlyList<string> MissingMods { get; }

        /// <summary>Initializes a new <see cref="SaveLoadAbortedEvent"/>.</summary>
        public SaveLoadAbortedEvent(string savePath, string reason, IReadOnlyList<string> missingMods)
        {
            SavePath = savePath ?? string.Empty;
            Reason = reason ?? string.Empty;
            MissingMods = missingMods != null
                ? new ReadOnlyCollection<string>(new List<string>(missingMods))
                : new ReadOnlyCollection<string>(new string[0]);
        }
    }
}
