using System;
using System.Collections.Generic;

namespace OnRailed.Api.Events
{
    public sealed class GameInitializedEvent
    {
        public string GameBuildId { get; }
        public string FrameworkVersion { get; }
        public object GameInstance { get; }

        public GameInitializedEvent(string gameBuildId, string frameworkVersion, object gameInstance)
        {
            GameBuildId = gameBuildId ?? string.Empty;
            FrameworkVersion = frameworkVersion ?? string.Empty;
            GameInstance = gameInstance;
        }
    }

    public sealed class GameContentLoadedEvent
    {
        public string GameVersion { get; }
        public string GameBuildId { get; }
        public object GameInstance { get; }

        public GameContentLoadedEvent(string gameVersion, string gameBuildId, object gameInstance)
        {
            GameVersion = gameVersion ?? string.Empty;
            GameBuildId = gameBuildId ?? string.Empty;
            GameInstance = gameInstance;
        }
    }

    public sealed class GameTickEvent
    {
        public TimeSpan TotalGameTime { get; }
        public TimeSpan ElapsedGameTime { get; }
        public long TickCount { get; }

        public GameTickEvent(TimeSpan totalGameTime, TimeSpan elapsedGameTime, long tickCount)
        {
            TotalGameTime = totalGameTime;
            ElapsedGameTime = elapsedGameTime;
            TickCount = tickCount;
        }
    }

    public sealed class TrainSpeedCalculatingEvent
    {
        public float BaseSpeed { get; }
        public float CalculatedSpeed { get; set; }

        public TrainSpeedCalculatingEvent(float baseSpeed)
        {
            BaseSpeed = baseSpeed;
            CalculatedSpeed = baseSpeed;
        }
    }

    public sealed class StationReachedEvent
    {
        public int StatisticsTypeId { get; }
        public string ModeHint { get; }
        public float Amount { get; }

        public StationReachedEvent(int statisticsTypeId, string modeHint, float amount)
        {
            StatisticsTypeId = statisticsTypeId;
            ModeHint = modeHint ?? string.Empty;
            Amount = amount;
        }
    }

    public sealed class ShopGeneratingEvent
    {
        public int BiomeId { get; }
        public object ShopInstance { get; }
        public object GeneratedChunk { get; }

        public ShopGeneratingEvent(int biomeId, object shopInstance, object generatedChunk)
        {
            BiomeId = biomeId;
            ShopInstance = shopInstance;
            GeneratedChunk = generatedChunk;
        }
    }

    public sealed class BiomeSelectingEvent
    {
        public string SelectorTag { get; }
        public IList<int> CandidateBiomeIds { get; }

        public BiomeSelectingEvent(string selectorTag, IList<int> candidateBiomeIds)
        {
            SelectorTag = selectorTag ?? string.Empty;
            CandidateBiomeIds = candidateBiomeIds ?? new List<int>();
        }
    }

    public sealed class ChunkGeneratingEvent
    {
        public int Width { get; }
        public int Height { get; }
        public bool IsSpecial { get; }
        public int BiomeId { get; }
        public object ChunkInstance { get; }

        public ChunkGeneratingEvent(int width, int height, bool isSpecial, int biomeId, object chunkInstance)
        {
            Width = width;
            Height = height;
            IsSpecial = isSpecial;
            BiomeId = biomeId;
            ChunkInstance = chunkInstance;
        }
    }

    public sealed class GameOverCheckingEvent : ICancellableEvent
    {
        public object TrainInstance { get; }
        public bool IsCancelled { get; set; }

        public GameOverCheckingEvent(object trainInstance)
        {
            TrainInstance = trainInstance;
            IsCancelled = false;
        }
    }

    public sealed class UiBuildingEvent
    {
        public string ScreenPath { get; }
        public string JsonContent { get; set; }

        public UiBuildingEvent(string screenPath, string jsonContent)
        {
            ScreenPath = screenPath ?? string.Empty;
            JsonContent = jsonContent ?? string.Empty;
        }
    }
}
