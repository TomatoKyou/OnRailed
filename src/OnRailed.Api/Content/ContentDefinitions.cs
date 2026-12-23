using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace OnRailed.Api.Content
{
    public sealed class WagonDefinition
    {
        public ResourceId BaseModel { get; }
        public Float2 Footprint { get; }
        public int MaxLevel { get; }
        public IReadOnlyList<SyncedPropertySpec> SyncedProperties { get; }

        private WagonDefinition(Builder builder)
        {
            BaseModel = builder.BaseModel;
            Footprint = builder.Footprint;
            MaxLevel = builder.MaxLevel;
            SyncedProperties = new ReadOnlyCollection<SyncedPropertySpec>(new List<SyncedPropertySpec>(builder.SyncedProperties));
        }

        public sealed class Builder
        {
            internal ResourceId BaseModel { get; }
            internal Float2 Footprint { get; private set; } = new Float2(1.6f, 0.9f);
            internal int MaxLevel { get; private set; } = 3;
            internal List<SyncedPropertySpec> SyncedProperties { get; } = new List<SyncedPropertySpec>();
            private readonly HashSet<string> _keys = new HashSet<string>(StringComparer.Ordinal);

            public Builder(ResourceId baseModel)
            {
                if (!baseModel.IsValid) throw new ArgumentException("BaseModel must be a valid ResourceId.", nameof(baseModel));
                BaseModel = baseModel;
            }

            public Builder WithFootprint(float length, float width)
            {
                if (length <= 0f || float.IsNaN(length) || float.IsInfinity(length))
                    throw new ArgumentOutOfRangeException(nameof(length), "Footprint length must be positive and finite.");
                if (width <= 0f || float.IsNaN(width) || float.IsInfinity(width))
                    throw new ArgumentOutOfRangeException(nameof(width), "Footprint width must be positive and finite.");

                Footprint = new Float2(length, width);
                return this;
            }

            public Builder WithMaxLevel(int maxLevel)
            {
                if (maxLevel < 1) throw new ArgumentOutOfRangeException(nameof(maxLevel), "MaxLevel must be >= 1.");
                MaxLevel = maxLevel;
                return this;
            }

            public Builder WithSyncedProperty<T>(string key) where T : struct
            {
                var spec = new SyncedPropertySpec(key, SyncedPropertySpec.ResolveKind<T>());
                if (!_keys.Add(spec.Key))
                    throw new ArgumentException("Duplicate synced property key '" + spec.Key + "'.", nameof(key));
                SyncedProperties.Add(spec);
                return this;
            }

            public WagonDefinition Build() => new WagonDefinition(this);
        }
    }

    public sealed class LocomotiveDefinition
    {
        public ResourceId BaseModel { get; }
        public Float2 Footprint { get; }
        public IReadOnlyList<SyncedPropertySpec> SyncedProperties { get; }

        private LocomotiveDefinition(Builder builder)
        {
            BaseModel = builder.BaseModel;
            Footprint = builder.Footprint;
            SyncedProperties = new ReadOnlyCollection<SyncedPropertySpec>(new List<SyncedPropertySpec>(builder.SyncedProperties));
        }

        public sealed class Builder
        {
            internal ResourceId BaseModel { get; }
            internal Float2 Footprint { get; private set; } = new Float2(1.8f, 1.0f);
            internal List<SyncedPropertySpec> SyncedProperties { get; } = new List<SyncedPropertySpec>();
            private readonly HashSet<string> _keys = new HashSet<string>(StringComparer.Ordinal);

            public Builder(ResourceId baseModel)
            {
                if (!baseModel.IsValid) throw new ArgumentException("BaseModel must be a valid ResourceId.", nameof(baseModel));
                BaseModel = baseModel;
            }

            public Builder WithFootprint(float length, float width)
            {
                if (length <= 0f || float.IsNaN(length) || float.IsInfinity(length))
                    throw new ArgumentOutOfRangeException(nameof(length));
                if (width <= 0f || float.IsNaN(width) || float.IsInfinity(width))
                    throw new ArgumentOutOfRangeException(nameof(width));
                Footprint = new Float2(length, width);
                return this;
            }

            public Builder WithSyncedProperty<T>(string key) where T : struct
            {
                var spec = new SyncedPropertySpec(key, SyncedPropertySpec.ResolveKind<T>());
                if (!_keys.Add(spec.Key))
                    throw new ArgumentException("Duplicate synced property key '" + spec.Key + "'.", nameof(key));
                SyncedProperties.Add(spec);
                return this;
            }

            public LocomotiveDefinition Build() => new LocomotiveDefinition(this);
        }
    }

    public sealed class ItemDefinition
    {
        public ResourceId BaseModel { get; }
        public float CollisionRadius { get; }
        public int MaxStackSize { get; }
        public IReadOnlyList<SyncedPropertySpec> SyncedProperties { get; }

        private ItemDefinition(Builder builder)
        {
            BaseModel = builder.BaseModel;
            CollisionRadius = builder.CollisionRadius;
            MaxStackSize = builder.MaxStackSize;
            SyncedProperties = new ReadOnlyCollection<SyncedPropertySpec>(new List<SyncedPropertySpec>(builder.SyncedProperties));
        }

        public sealed class Builder
        {
            internal ResourceId BaseModel { get; }
            internal float CollisionRadius { get; private set; } = 0.15f;
            internal int MaxStackSize { get; private set; } = 3;
            internal List<SyncedPropertySpec> SyncedProperties { get; } = new List<SyncedPropertySpec>();
            private readonly HashSet<string> _keys = new HashSet<string>(StringComparer.Ordinal);

            public Builder(ResourceId baseModel)
            {
                if (!baseModel.IsValid) throw new ArgumentException("BaseModel must be a valid ResourceId.", nameof(baseModel));
                BaseModel = baseModel;
            }

            public Builder WithCollisionRadius(float radius)
            {
                if (radius <= 0f || float.IsNaN(radius) || float.IsInfinity(radius))
                    throw new ArgumentOutOfRangeException(nameof(radius));
                CollisionRadius = radius;
                return this;
            }

            public Builder WithMaxStackSize(int maxStackSize)
            {
                if (maxStackSize < 1) throw new ArgumentOutOfRangeException(nameof(maxStackSize));
                MaxStackSize = maxStackSize;
                return this;
            }

            public Builder WithSyncedProperty<T>(string key) where T : struct
            {
                var spec = new SyncedPropertySpec(key, SyncedPropertySpec.ResolveKind<T>());
                if (!_keys.Add(spec.Key))
                    throw new ArgumentException("Duplicate synced property key '" + spec.Key + "'.", nameof(key));
                SyncedProperties.Add(spec);
                return this;
            }

            public ItemDefinition Build() => new ItemDefinition(this);
        }
    }

    public sealed class EntityDefinition
    {
        public ResourceId BaseModel { get; }
        public Float2 Size { get; }
        public float CollisionRadius { get; }
        public IReadOnlyList<SyncedPropertySpec> SyncedProperties { get; }

        private EntityDefinition(Builder builder)
        {
            BaseModel = builder.BaseModel;
            Size = builder.Size;
            CollisionRadius = builder.CollisionRadius;
            SyncedProperties = new ReadOnlyCollection<SyncedPropertySpec>(new List<SyncedPropertySpec>(builder.SyncedProperties));
        }

        public sealed class Builder
        {
            internal ResourceId BaseModel { get; }
            internal Float2 Size { get; private set; } = new Float2(1.0f, 1.0f);
            internal float CollisionRadius { get; private set; } = 0.5f;
            internal List<SyncedPropertySpec> SyncedProperties { get; } = new List<SyncedPropertySpec>();
            private readonly HashSet<string> _keys = new HashSet<string>(StringComparer.Ordinal);

            public Builder(ResourceId baseModel)
            {
                if (!baseModel.IsValid) throw new ArgumentException("BaseModel must be a valid ResourceId.", nameof(baseModel));
                BaseModel = baseModel;
            }

            public Builder WithSize(float width, float height)
            {
                if (width <= 0f || float.IsNaN(width) || float.IsInfinity(width))
                    throw new ArgumentOutOfRangeException(nameof(width));
                if (height <= 0f || float.IsNaN(height) || float.IsInfinity(height))
                    throw new ArgumentOutOfRangeException(nameof(height));
                Size = new Float2(width, height);
                return this;
            }

            public Builder WithCollisionRadius(float radius)
            {
                if (radius <= 0f || float.IsNaN(radius) || float.IsInfinity(radius))
                    throw new ArgumentOutOfRangeException(nameof(radius));
                CollisionRadius = radius;
                return this;
            }

            public Builder WithSyncedProperty<T>(string key) where T : struct
            {
                var spec = new SyncedPropertySpec(key, SyncedPropertySpec.ResolveKind<T>());
                if (!_keys.Add(spec.Key))
                    throw new ArgumentException("Duplicate synced property key '" + spec.Key + "'.", nameof(key));
                SyncedProperties.Add(spec);
                return this;
            }

            public EntityDefinition Build() => new EntityDefinition(this);
        }
    }

    public sealed class TileDefinition
    {
        public ResourceId BaseModel { get; }
        public bool IsSolid { get; }
        public bool IsBreakable { get; }
        public IReadOnlyList<SyncedPropertySpec> SyncedProperties { get; }

        private TileDefinition(Builder builder)
        {
            BaseModel = builder.BaseModel;
            IsSolid = builder.IsSolid;
            IsBreakable = builder.IsBreakable;
            SyncedProperties = new ReadOnlyCollection<SyncedPropertySpec>(new List<SyncedPropertySpec>(builder.SyncedProperties));
        }

        public sealed class Builder
        {
            internal ResourceId BaseModel { get; }
            internal bool IsSolid { get; private set; } = true;
            internal bool IsBreakable { get; private set; } = true;
            internal List<SyncedPropertySpec> SyncedProperties { get; } = new List<SyncedPropertySpec>();
            private readonly HashSet<string> _keys = new HashSet<string>(StringComparer.Ordinal);

            public Builder(ResourceId baseModel)
            {
                if (!baseModel.IsValid) throw new ArgumentException("BaseModel must be a valid ResourceId.", nameof(baseModel));
                BaseModel = baseModel;
            }

            public Builder WithSolid(bool isSolid)
            {
                IsSolid = isSolid;
                return this;
            }

            public Builder WithBreakable(bool isBreakable)
            {
                IsBreakable = isBreakable;
                return this;
            }

            public Builder WithSyncedProperty<T>(string key) where T : struct
            {
                var spec = new SyncedPropertySpec(key, SyncedPropertySpec.ResolveKind<T>());
                if (!_keys.Add(spec.Key))
                    throw new ArgumentException("Duplicate synced property key '" + spec.Key + "'.", nameof(key));
                SyncedProperties.Add(spec);
                return this;
            }

            public TileDefinition Build() => new TileDefinition(this);
        }
    }

    public sealed class BiomeDefinition
    {
        public string DisplayNameKey { get; }

        public BiomeDefinition(string displayNameKey)
        {
            if (string.IsNullOrWhiteSpace(displayNameKey))
                throw new ArgumentException("DisplayNameKey must be non-empty.", nameof(displayNameKey));
            DisplayNameKey = displayNameKey.Trim();
        }
    }

    public sealed class GameModeDefinition
    {
        public string DisplayNameKey { get; }

        public GameModeDefinition(string displayNameKey)
        {
            if (string.IsNullOrWhiteSpace(displayNameKey))
                throw new ArgumentException("DisplayNameKey must be non-empty.", nameof(displayNameKey));
            DisplayNameKey = displayNameKey.Trim();
        }
    }

    public sealed class WeatherDefinition
    {
        public string DisplayNameKey { get; }

        public WeatherDefinition(string displayNameKey)
        {
            if (string.IsNullOrWhiteSpace(displayNameKey))
                throw new ArgumentException("DisplayNameKey must be non-empty.", nameof(displayNameKey));
            DisplayNameKey = displayNameKey.Trim();
        }
    }

    public sealed class UiScreenDefinition
    {
        public string RelativeJsonPath { get; }

        public UiScreenDefinition(string relativeJsonPath)
        {
            if (string.IsNullOrWhiteSpace(relativeJsonPath))
                throw new ArgumentException("RelativeJsonPath must be non-empty.", nameof(relativeJsonPath));

            string normalized = relativeJsonPath.Trim().Replace('\\', '/');
            if (normalized.StartsWith("/", StringComparison.Ordinal) ||
                normalized.IndexOf(':') >= 0)
            {
                throw new ArgumentException("RelativeJsonPath must be a relative path without root or drive prefix.", nameof(relativeJsonPath));
            }

            string[] segments = normalized.Split('/');
            for (int i = 0; i < segments.Length; i++)
            {
                if (string.IsNullOrEmpty(segments[i]) ||
                    string.Equals(segments[i], ".", StringComparison.Ordinal) ||
                    string.Equals(segments[i], "..", StringComparison.Ordinal))
                {
                    throw new ArgumentException("RelativeJsonPath must not contain empty, '.', or '..' segments.", nameof(relativeJsonPath));
                }
            }

            RelativeJsonPath = normalized;
        }
    }
}
