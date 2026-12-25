using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace OnRailed.Api.Content
{
    /// <summary>
    /// Immutable definition of a custom replicable wagon registered in <c>Registries.Wagons</c>.
    /// </summary>
    public sealed class WagonDefinition
    {
        /// <summary>Maximum number of custom synced properties permitted per wagon (17 base + 14 = 31 &lt; 32 native slots).</summary>
        public const int MaxSyncedProperties = 14;

        /// <summary>Gets the model resource ID rendered for this wagon.</summary>
        public ResourceId BaseModel { get; }

        /// <summary>Gets the collision footprint (length along track, width across track) in tiles.</summary>
        public Float2 Footprint { get; }

        /// <summary>Gets the 1-indexed maximum upgrade level (minimum 1).</summary>
        public int MaxLevel { get; }

        /// <summary>Gets the station shop placement rule.</summary>
        public WagonShopRule ShopRule { get; }

        /// <summary>
        /// Gets the metadata role hint for this wagon.
        /// Note: vanilla companion Bot AI treats custom wagons as collision-only and ignores them for task targeting.
        /// </summary>
        public BotInteractionArchetype BotHint { get; }

        /// <summary>Gets the optional factory creating one <see cref="WagonBehavior"/> per spawned wagon instance.</summary>
        public Func<WagonBehavior> BehaviorFactory { get; }

        /// <summary>Gets the default item storage capacity of this wagon.</summary>
        public int StorageCapacity { get; }

        /// <summary>Gets the local stack origin offset for stored items.</summary>
        public Float3 ItemStackOffset { get; }

        /// <summary>Gets the base overheat capacity in seconds before ignition.</summary>
        public float OverheatThreshold { get; }

        /// <summary>Gets the default point-light radius in tiles (0 disables default lighting).</summary>
        public float LightRadius { get; }

        /// <summary>Gets the optional localization key for the display name.</summary>
        public string DisplayNameKey { get; }

        /// <summary>Gets the optional localization key for the shop tooltip description.</summary>
        public string DescriptionKey { get; }

        /// <summary>Gets the replicated primitive properties declared on this wagon.</summary>
        public IReadOnlyList<SyncedPropertySpec> SyncedProperties { get; }

        private WagonDefinition(Builder builder)
        {
            BaseModel = builder.BaseModel;
            Footprint = builder.Footprint;
            MaxLevel = builder.MaxLevel;
            ShopRule = builder.ShopRule;
            BotHint = builder.BotHint;
            BehaviorFactory = builder.BehaviorFactory;
            StorageCapacity = builder.StorageCapacity;
            ItemStackOffset = builder.ItemStackOffset;
            OverheatThreshold = builder.OverheatThreshold;
            LightRadius = builder.LightRadius;
            DisplayNameKey = builder.DisplayNameKey;
            DescriptionKey = builder.DescriptionKey;
            SyncedProperties = MergeSyncedProperties(builder.SyncedProperties, builder.BehaviorFactory != null ? () => builder.BehaviorFactory() : (Action)null, MaxSyncedProperties, nameof(WagonDefinition));
        }

        internal static IReadOnlyList<SyncedPropertySpec> MergeSyncedProperties(
            List<SyncedPropertySpec> explicitSpecs,
            Action behaviorProbeFactory,
            int maxAllowed,
            string ownerName)
        {
            var merged = new List<SyncedPropertySpec>(explicitSpecs);
            var seen = new Dictionary<string, SyncedPropertyValueKind>(StringComparer.Ordinal);
            for (int i = 0; i < merged.Count; i++)
            {
                seen[merged[i].Key] = merged[i].Kind;
            }

            if (behaviorProbeFactory != null)
            {
                List<SyncedPropertySpec> probed = SyncedPropertyBindingScope.ProbeBehaviorSchema(behaviorProbeFactory);
                for (int i = 0; i < probed.Count; i++)
                {
                    if (seen.TryGetValue(probed[i].Key, out SyncedPropertyValueKind existingKind))
                    {
                        if (existingKind != probed[i].Kind)
                        {
                            throw new InvalidOperationException(
                                ownerName + " synced property '" + probed[i].Key + "' type mismatch: declared " +
                                existingKind + " vs DefineSynced " + probed[i].Kind + ".");
                        }
                    }
                    else
                    {
                        seen[probed[i].Key] = probed[i].Kind;
                        merged.Add(probed[i]);
                    }
                }
            }

            if (merged.Count > maxAllowed)
            {
                throw new InvalidOperationException(
                    ownerName + " exceeds maximum synced property limit (" + maxAllowed + ").");
            }

            return new ReadOnlyCollection<SyncedPropertySpec>(merged);
        }

        /// <summary>Fluent builder for <see cref="WagonDefinition"/>.</summary>
        public sealed class Builder
        {
            internal ResourceId BaseModel { get; }
            internal Float2 Footprint { get; private set; } = new Float2(1.6f, 0.9f);
            internal int MaxLevel { get; private set; } = 3;
            internal WagonShopRule ShopRule { get; private set; } = WagonShopRule.Default;
            internal BotInteractionArchetype BotHint { get; private set; } = BotInteractionArchetype.None;
            internal Func<WagonBehavior> BehaviorFactory { get; private set; }
            internal int StorageCapacity { get; private set; } = 3;
            internal Float3 ItemStackOffset { get; private set; } = new Float3(0f, 0f, 0.65f);
            internal float OverheatThreshold { get; private set; } = 15f;
            internal float LightRadius { get; private set; }
            internal string DisplayNameKey { get; private set; } = string.Empty;
            internal string DescriptionKey { get; private set; } = string.Empty;
            internal List<SyncedPropertySpec> SyncedProperties { get; } = new List<SyncedPropertySpec>();
            private readonly HashSet<string> _keys = new HashSet<string>(StringComparer.Ordinal);

            /// <summary>Creates a new wagon definition builder using the required base model ID.</summary>
            /// <param name="baseModel">Valid model resource ID.</param>
            public Builder(ResourceId baseModel)
            {
                if (!baseModel.IsValid) throw new ArgumentException("BaseModel must be a valid ResourceId.", nameof(baseModel));
                BaseModel = baseModel;
            }

            /// <summary>Creates a new wagon definition builder with base model ID and behavior factory.</summary>
            /// <param name="baseModel">Valid model resource ID.</param>
            /// <param name="behaviorFactory">Non-null factory instantiating <see cref="WagonBehavior"/> per instance.</param>
            public Builder(ResourceId baseModel, Func<WagonBehavior> behaviorFactory)
                : this(baseModel)
            {
                BehaviorFactory = behaviorFactory ?? throw new ArgumentNullException(nameof(behaviorFactory));
            }

            /// <summary>Assigns the behavior factory invoked per spawned wagon instance.</summary>
            public Builder WithBehavior(Func<WagonBehavior> behaviorFactory)
            {
                BehaviorFactory = behaviorFactory ?? throw new ArgumentNullException(nameof(behaviorFactory));
                return this;
            }

            /// <summary>Sets the wagon collision footprint in tiles.</summary>
            public Builder WithFootprint(float length, float width)
            {
                if (length <= 0f || float.IsNaN(length) || float.IsInfinity(length))
                    throw new ArgumentOutOfRangeException(nameof(length), "Footprint length must be positive and finite.");
                if (width <= 0f || float.IsNaN(width) || float.IsInfinity(width))
                    throw new ArgumentOutOfRangeException(nameof(width), "Footprint width must be positive and finite.");

                Footprint = new Float2(length, width);
                return this;
            }

            /// <summary>Sets the 1-indexed maximum upgrade level (&gt;= 1).</summary>
            public Builder WithMaxLevel(int maxLevel)
            {
                if (maxLevel < 1) throw new ArgumentOutOfRangeException(nameof(maxLevel), "MaxLevel must be >= 1.");
                MaxLevel = maxLevel;
                return this;
            }

            /// <summary>Sets the station shop placement rule.</summary>
            public Builder WithShopRule(WagonShopRule rule)
            {
                ShopRule = rule ?? throw new ArgumentNullException(nameof(rule));
                return this;
            }

            /// <summary>
            /// Sets the metadata role hint for this wagon.
            /// Note: vanilla companion Bot AI treats custom wagons as collision-only and ignores them for task targeting.
            /// </summary>
            public Builder WithBotArchetype(BotInteractionArchetype hint)
            {
                if (!Enum.IsDefined(typeof(BotInteractionArchetype), hint))
                    throw new ArgumentOutOfRangeException(nameof(hint), "Invalid BotInteractionArchetype.");
                BotHint = hint;
                return this;
            }

            /// <summary>Sets the default item storage capacity (&gt;= 0).</summary>
            public Builder WithStorageCapacity(int capacity)
            {
                if (capacity < 0) throw new ArgumentOutOfRangeException(nameof(capacity), "StorageCapacity must be >= 0.");
                StorageCapacity = capacity;
                return this;
            }

            /// <summary>Sets the local position offset where stored items stack visually.</summary>
            public Builder WithItemStackOffset(Float3 offset)
            {
                ItemStackOffset = offset;
                return this;
            }

            /// <summary>Sets the base overheat capacity in seconds (&gt; 0 and finite).</summary>
            public Builder WithOverheatThreshold(float seconds)
            {
                if (seconds <= 0f || float.IsNaN(seconds) || float.IsInfinity(seconds))
                    throw new ArgumentOutOfRangeException(nameof(seconds), "OverheatThreshold must be positive and finite.");
                OverheatThreshold = seconds;
                return this;
            }

            /// <summary>Sets the default point-light radius in tiles (&gt;= 0 and finite).</summary>
            public Builder WithLightRadius(float radius)
            {
                if (radius < 0f || float.IsNaN(radius) || float.IsInfinity(radius))
                    throw new ArgumentOutOfRangeException(nameof(radius), "LightRadius must be non-negative and finite.");
                LightRadius = radius;
                return this;
            }

            /// <summary>Sets the localization key for the display name.</summary>
            public Builder WithDisplayNameKey(string displayNameKey)
            {
                DisplayNameKey = displayNameKey ?? string.Empty;
                return this;
            }

            /// <summary>Sets the localization key for the description tooltip.</summary>
            public Builder WithDescriptionKey(string descriptionKey)
            {
                DescriptionKey = descriptionKey ?? string.Empty;
                return this;
            }

            /// <summary>Explicitly declares a replicated primitive property on this wagon.</summary>
            public Builder WithSyncedProperty<T>(string key) where T : struct
            {
                if (SyncedProperties.Count >= MaxSyncedProperties)
                {
                    throw new InvalidOperationException(
                        "WagonDefinition cannot declare more than " + MaxSyncedProperties + " synced properties.");
                }
                var spec = new SyncedPropertySpec(key, SyncedPropertySpec.ResolveKind<T>());
                if (!_keys.Add(spec.Key))
                    throw new ArgumentException("Duplicate synced property key '" + spec.Key + "'.", nameof(key));
                SyncedProperties.Add(spec);
                return this;
            }

            /// <summary>Builds the immutable <see cref="WagonDefinition"/>.</summary>
            public WagonDefinition Build() => new WagonDefinition(this);
        }
    }

    /// <summary>
    /// Immutable definition of a custom replicable locomotive registered in <c>Registries.Locomotives</c>.
    /// </summary>
    public sealed class LocomotiveDefinition
    {
        /// <summary>Maximum number of custom synced properties permitted per locomotive.</summary>
        public const int MaxSyncedProperties = 14;

        /// <summary>Gets the model resource ID rendered for this locomotive.</summary>
        public ResourceId BaseModel { get; }

        /// <summary>Gets the collision footprint in tiles.</summary>
        public Float2 Footprint { get; }

        /// <summary>Gets the base overheat threshold in seconds before ignition.</summary>
        public float OverheatThreshold { get; }

        /// <summary>Gets the optional localization key for the display name.</summary>
        public string DisplayNameKey { get; }

        /// <summary>Gets the optional behavior factory invoked per locomotive instance.</summary>
        public Func<LocomotiveBehavior> BehaviorFactory { get; }

        /// <summary>Gets the replicated primitive properties declared on this locomotive.</summary>
        public IReadOnlyList<SyncedPropertySpec> SyncedProperties { get; }

        private LocomotiveDefinition(Builder builder)
        {
            BaseModel = builder.BaseModel;
            Footprint = builder.Footprint;
            OverheatThreshold = builder.OverheatThreshold;
            DisplayNameKey = builder.DisplayNameKey;
            BehaviorFactory = builder.BehaviorFactory;
            SyncedProperties = WagonDefinition.MergeSyncedProperties(builder.SyncedProperties, builder.BehaviorFactory != null ? () => builder.BehaviorFactory() : (Action)null, MaxSyncedProperties, nameof(LocomotiveDefinition));
        }

        /// <summary>Fluent builder for <see cref="LocomotiveDefinition"/>.</summary>
        public sealed class Builder
        {
            internal ResourceId BaseModel { get; }
            internal Float2 Footprint { get; private set; } = new Float2(1.8f, 1.0f);
            internal float OverheatThreshold { get; private set; } = 30f;
            internal string DisplayNameKey { get; private set; } = string.Empty;
            internal Func<LocomotiveBehavior> BehaviorFactory { get; private set; }
            internal List<SyncedPropertySpec> SyncedProperties { get; } = new List<SyncedPropertySpec>();
            private readonly HashSet<string> _keys = new HashSet<string>(StringComparer.Ordinal);

            /// <summary>Creates a new locomotive builder with required base model ID.</summary>
            public Builder(ResourceId baseModel)
            {
                if (!baseModel.IsValid) throw new ArgumentException("BaseModel must be a valid ResourceId.", nameof(baseModel));
                BaseModel = baseModel;
            }

            /// <summary>Creates a new locomotive builder with base model ID and behavior factory.</summary>
            public Builder(ResourceId baseModel, Func<LocomotiveBehavior> behaviorFactory)
                : this(baseModel)
            {
                BehaviorFactory = behaviorFactory ?? throw new ArgumentNullException(nameof(behaviorFactory));
            }

            /// <summary>Assigns the behavior factory invoked per spawned locomotive.</summary>
            public Builder WithBehavior(Func<LocomotiveBehavior> behaviorFactory)
            {
                BehaviorFactory = behaviorFactory ?? throw new ArgumentNullException(nameof(behaviorFactory));
                return this;
            }

            /// <summary>Sets the collision footprint in tiles.</summary>
            public Builder WithFootprint(float length, float width)
            {
                if (length <= 0f || float.IsNaN(length) || float.IsInfinity(length))
                    throw new ArgumentOutOfRangeException(nameof(length));
                if (width <= 0f || float.IsNaN(width) || float.IsInfinity(width))
                    throw new ArgumentOutOfRangeException(nameof(width));
                Footprint = new Float2(length, width);
                return this;
            }

            /// <summary>Sets the base overheat capacity in seconds (&gt; 0 and finite).</summary>
            public Builder WithOverheatThreshold(float seconds)
            {
                if (seconds <= 0f || float.IsNaN(seconds) || float.IsInfinity(seconds))
                    throw new ArgumentOutOfRangeException(nameof(seconds));
                OverheatThreshold = seconds;
                return this;
            }

            /// <summary>Sets the localization key for the display name.</summary>
            public Builder WithDisplayNameKey(string displayNameKey)
            {
                DisplayNameKey = displayNameKey ?? string.Empty;
                return this;
            }

            /// <summary>Explicitly declares a replicated primitive property.</summary>
            public Builder WithSyncedProperty<T>(string key) where T : struct
            {
                if (SyncedProperties.Count >= MaxSyncedProperties)
                {
                    throw new InvalidOperationException(
                        "LocomotiveDefinition cannot declare more than " + MaxSyncedProperties + " synced properties.");
                }
                var spec = new SyncedPropertySpec(key, SyncedPropertySpec.ResolveKind<T>());
                if (!_keys.Add(spec.Key))
                    throw new ArgumentException("Duplicate synced property key '" + spec.Key + "'.", nameof(key));
                SyncedProperties.Add(spec);
                return this;
            }

            /// <summary>Builds the immutable <see cref="LocomotiveDefinition"/>.</summary>
            public LocomotiveDefinition Build() => new LocomotiveDefinition(this);
        }
    }

    /// <summary>
    /// Immutable definition of a custom replicable item registered in <c>Registries.Items</c>.
    /// </summary>
    public sealed class ItemDefinition
    {
        /// <summary>Maximum number of custom synced properties permitted per item.</summary>
        public const int MaxSyncedProperties = 14;

        /// <summary>Gets the model resource ID rendered for this item.</summary>
        public ResourceId BaseModel { get; }

        /// <summary>Gets the collision radius in tiles.</summary>
        public float CollisionRadius { get; }

        /// <summary>Gets the maximum stack size when carried or stored.</summary>
        public int MaxStackSize { get; }

        /// <summary>Gets the optional localization key for the display name.</summary>
        public string DisplayNameKey { get; }

        /// <summary>Gets the optional behavior factory invoked per spawned item instance.</summary>
        public Func<ItemBehavior> BehaviorFactory { get; }

        /// <summary>Gets the replicated primitive properties declared on this item.</summary>
        public IReadOnlyList<SyncedPropertySpec> SyncedProperties { get; }

        private ItemDefinition(Builder builder)
        {
            BaseModel = builder.BaseModel;
            CollisionRadius = builder.CollisionRadius;
            MaxStackSize = builder.MaxStackSize;
            DisplayNameKey = builder.DisplayNameKey;
            BehaviorFactory = builder.BehaviorFactory;
            SyncedProperties = WagonDefinition.MergeSyncedProperties(builder.SyncedProperties, builder.BehaviorFactory != null ? () => builder.BehaviorFactory() : (Action)null, MaxSyncedProperties, nameof(ItemDefinition));
        }

        /// <summary>Fluent builder for <see cref="ItemDefinition"/>.</summary>
        public sealed class Builder
        {
            internal ResourceId BaseModel { get; }
            internal float CollisionRadius { get; private set; } = 0.15f;
            internal int MaxStackSize { get; private set; } = 3;
            internal string DisplayNameKey { get; private set; } = string.Empty;
            internal Func<ItemBehavior> BehaviorFactory { get; private set; }
            internal List<SyncedPropertySpec> SyncedProperties { get; } = new List<SyncedPropertySpec>();
            private readonly HashSet<string> _keys = new HashSet<string>(StringComparer.Ordinal);

            /// <summary>Creates a new item builder with required base model ID.</summary>
            public Builder(ResourceId baseModel)
            {
                if (!baseModel.IsValid) throw new ArgumentException("BaseModel must be a valid ResourceId.", nameof(baseModel));
                BaseModel = baseModel;
            }

            /// <summary>Creates a new item builder with base model ID and behavior factory.</summary>
            public Builder(ResourceId baseModel, Func<ItemBehavior> behaviorFactory)
                : this(baseModel)
            {
                BehaviorFactory = behaviorFactory ?? throw new ArgumentNullException(nameof(behaviorFactory));
            }

            /// <summary>Assigns the behavior factory invoked per spawned item.</summary>
            public Builder WithBehavior(Func<ItemBehavior> behaviorFactory)
            {
                BehaviorFactory = behaviorFactory ?? throw new ArgumentNullException(nameof(behaviorFactory));
                return this;
            }

            /// <summary>Sets the collision radius in tiles (&gt; 0 and finite).</summary>
            public Builder WithCollisionRadius(float radius)
            {
                if (radius <= 0f || float.IsNaN(radius) || float.IsInfinity(radius))
                    throw new ArgumentOutOfRangeException(nameof(radius));
                CollisionRadius = radius;
                return this;
            }

            /// <summary>Sets the maximum stack size (&gt;= 1).</summary>
            public Builder WithMaxStackSize(int maxStackSize)
            {
                if (maxStackSize < 1) throw new ArgumentOutOfRangeException(nameof(maxStackSize));
                MaxStackSize = maxStackSize;
                return this;
            }

            /// <summary>Sets the localization key for the display name.</summary>
            public Builder WithDisplayNameKey(string displayNameKey)
            {
                DisplayNameKey = displayNameKey ?? string.Empty;
                return this;
            }

            /// <summary>Explicitly declares a replicated primitive property.</summary>
            public Builder WithSyncedProperty<T>(string key) where T : struct
            {
                if (SyncedProperties.Count >= MaxSyncedProperties)
                {
                    throw new InvalidOperationException(
                        "ItemDefinition cannot declare more than " + MaxSyncedProperties + " synced properties.");
                }
                var spec = new SyncedPropertySpec(key, SyncedPropertySpec.ResolveKind<T>());
                if (!_keys.Add(spec.Key))
                    throw new ArgumentException("Duplicate synced property key '" + spec.Key + "'.", nameof(key));
                SyncedProperties.Add(spec);
                return this;
            }

            /// <summary>Builds the immutable <see cref="ItemDefinition"/>.</summary>
            public ItemDefinition Build() => new ItemDefinition(this);
        }
    }

    /// <summary>
    /// Immutable definition of a custom replicable dynamic entity registered in <c>Registries.Entities</c>.
    /// </summary>
    public sealed class EntityDefinition
    {
        /// <summary>Maximum number of custom synced properties permitted per entity.</summary>
        public const int MaxSyncedProperties = 14;

        /// <summary>Gets the model resource ID rendered for this entity.</summary>
        public ResourceId BaseModel { get; }

        /// <summary>Gets the physical size (width, height) in tiles.</summary>
        public Float2 Size { get; }

        /// <summary>Gets the collision radius in tiles.</summary>
        public float CollisionRadius { get; }

        /// <summary>Gets the initial hit points for this entity.</summary>
        public int MaxHealth { get; }

        /// <summary>Gets the movement speed parameter in tiles/second.</summary>
        public float MoveSpeed { get; }

        /// <summary>Gets the optional localization key for the display name.</summary>
        public string DisplayNameKey { get; }

        /// <summary>Gets the optional behavior factory invoked per spawned entity.</summary>
        public Func<EntityBehavior> BehaviorFactory { get; }

        /// <summary>Gets the replicated primitive properties declared on this entity.</summary>
        public IReadOnlyList<SyncedPropertySpec> SyncedProperties { get; }

        private EntityDefinition(Builder builder)
        {
            BaseModel = builder.BaseModel;
            Size = builder.Size;
            CollisionRadius = builder.CollisionRadius;
            MaxHealth = builder.MaxHealth;
            MoveSpeed = builder.MoveSpeed;
            DisplayNameKey = builder.DisplayNameKey;
            BehaviorFactory = builder.BehaviorFactory;
            SyncedProperties = WagonDefinition.MergeSyncedProperties(builder.SyncedProperties, builder.BehaviorFactory != null ? () => builder.BehaviorFactory() : (Action)null, MaxSyncedProperties, nameof(EntityDefinition));
        }

        /// <summary>Fluent builder for <see cref="EntityDefinition"/>.</summary>
        public sealed class Builder
        {
            internal ResourceId BaseModel { get; }
            internal Float2 Size { get; private set; } = new Float2(1.0f, 1.0f);
            internal float CollisionRadius { get; private set; } = 0.5f;
            internal int MaxHealth { get; private set; } = 8;
            internal float MoveSpeed { get; private set; } = 1.0f;
            internal string DisplayNameKey { get; private set; } = string.Empty;
            internal Func<EntityBehavior> BehaviorFactory { get; private set; }
            internal List<SyncedPropertySpec> SyncedProperties { get; } = new List<SyncedPropertySpec>();
            private readonly HashSet<string> _keys = new HashSet<string>(StringComparer.Ordinal);

            /// <summary>Creates a new entity builder with required base model ID.</summary>
            public Builder(ResourceId baseModel)
            {
                if (!baseModel.IsValid) throw new ArgumentException("BaseModel must be a valid ResourceId.", nameof(baseModel));
                BaseModel = baseModel;
            }

            /// <summary>Creates a new entity builder with base model ID and behavior factory.</summary>
            public Builder(ResourceId baseModel, Func<EntityBehavior> behaviorFactory)
                : this(baseModel)
            {
                BehaviorFactory = behaviorFactory ?? throw new ArgumentNullException(nameof(behaviorFactory));
            }

            /// <summary>Assigns the behavior factory invoked per spawned entity.</summary>
            public Builder WithBehavior(Func<EntityBehavior> behaviorFactory)
            {
                BehaviorFactory = behaviorFactory ?? throw new ArgumentNullException(nameof(behaviorFactory));
                return this;
            }

            /// <summary>Sets the physical bounding size in tiles.</summary>
            public Builder WithSize(float width, float height)
            {
                if (width <= 0f || float.IsNaN(width) || float.IsInfinity(width))
                    throw new ArgumentOutOfRangeException(nameof(width));
                if (height <= 0f || float.IsNaN(height) || float.IsInfinity(height))
                    throw new ArgumentOutOfRangeException(nameof(height));
                Size = new Float2(width, height);
                return this;
            }

            /// <summary>Sets the collision radius in tiles (&gt; 0 and finite).</summary>
            public Builder WithCollisionRadius(float radius)
            {
                if (radius <= 0f || float.IsNaN(radius) || float.IsInfinity(radius))
                    throw new ArgumentOutOfRangeException(nameof(radius));
                CollisionRadius = radius;
                return this;
            }

            /// <summary>Sets the maximum health (&gt;= 1).</summary>
            public Builder WithMaxHealth(int maxHealth)
            {
                if (maxHealth < 1) throw new ArgumentOutOfRangeException(nameof(maxHealth));
                MaxHealth = maxHealth;
                return this;
            }

            /// <summary>Sets the nominal move speed in tiles/second (&gt;= 0 and finite).</summary>
            public Builder WithMoveSpeed(float speed)
            {
                if (speed < 0f || float.IsNaN(speed) || float.IsInfinity(speed))
                    throw new ArgumentOutOfRangeException(nameof(speed));
                MoveSpeed = speed;
                return this;
            }

            /// <summary>Sets the localization key for the display name.</summary>
            public Builder WithDisplayNameKey(string displayNameKey)
            {
                DisplayNameKey = displayNameKey ?? string.Empty;
                return this;
            }

            /// <summary>Explicitly declares a replicated primitive property.</summary>
            public Builder WithSyncedProperty<T>(string key) where T : struct
            {
                if (SyncedProperties.Count >= MaxSyncedProperties)
                {
                    throw new InvalidOperationException(
                        "EntityDefinition cannot declare more than " + MaxSyncedProperties + " synced properties.");
                }
                var spec = new SyncedPropertySpec(key, SyncedPropertySpec.ResolveKind<T>());
                if (!_keys.Add(spec.Key))
                    throw new ArgumentException("Duplicate synced property key '" + spec.Key + "'.", nameof(key));
                SyncedProperties.Add(spec);
                return this;
            }

            /// <summary>Builds the immutable <see cref="EntityDefinition"/>.</summary>
            public EntityDefinition Build() => new EntityDefinition(this);
        }
    }

    /// <summary>
    /// Immutable definition of a custom replicable tile registered in <c>Registries.Tiles</c>.
    /// </summary>
    public sealed class TileDefinition
    {
        /// <summary>Maximum number of custom synced properties permitted per tile.</summary>
        public const int MaxSyncedProperties = 14;

        /// <summary>Gets the model resource ID rendered for this tile.</summary>
        public ResourceId BaseModel { get; }

        /// <summary>Gets whether this tile blocks movement.</summary>
        public bool IsSolid { get; }

        /// <summary>Gets whether this tile can be mined or broken.</summary>
        public bool IsBreakable { get; }

        /// <summary>Gets the hit points required to break this tile when breakable.</summary>
        public int HitPoints { get; }

        /// <summary>Gets the optional item ID dropped when this tile breaks (<c>default</c> drops nothing).</summary>
        public ResourceId DropItemId { get; }

        /// <summary>Gets the optional behavior factory invoked per spawned tile instance.</summary>
        public Func<TileBehavior> BehaviorFactory { get; }

        /// <summary>Gets the replicated primitive properties declared on this tile.</summary>
        public IReadOnlyList<SyncedPropertySpec> SyncedProperties { get; }

        private TileDefinition(Builder builder)
        {
            BaseModel = builder.BaseModel;
            IsSolid = builder.IsSolid;
            IsBreakable = builder.IsBreakable;
            HitPoints = builder.HitPoints;
            DropItemId = builder.DropItemId;
            BehaviorFactory = builder.BehaviorFactory;
            SyncedProperties = WagonDefinition.MergeSyncedProperties(builder.SyncedProperties, builder.BehaviorFactory != null ? () => builder.BehaviorFactory() : (Action)null, MaxSyncedProperties, nameof(TileDefinition));
        }

        /// <summary>Fluent builder for <see cref="TileDefinition"/>.</summary>
        public sealed class Builder
        {
            internal ResourceId BaseModel { get; }
            internal bool IsSolid { get; private set; } = true;
            internal bool IsBreakable { get; private set; } = true;
            internal int HitPoints { get; private set; } = 3;
            internal ResourceId DropItemId { get; private set; }
            internal Func<TileBehavior> BehaviorFactory { get; private set; }
            internal List<SyncedPropertySpec> SyncedProperties { get; } = new List<SyncedPropertySpec>();
            private readonly HashSet<string> _keys = new HashSet<string>(StringComparer.Ordinal);

            /// <summary>Creates a new tile builder with required base model ID.</summary>
            public Builder(ResourceId baseModel)
            {
                if (!baseModel.IsValid) throw new ArgumentException("BaseModel must be a valid ResourceId.", nameof(baseModel));
                BaseModel = baseModel;
            }

            /// <summary>Creates a new tile builder with base model ID and behavior factory.</summary>
            public Builder(ResourceId baseModel, Func<TileBehavior> behaviorFactory)
                : this(baseModel)
            {
                BehaviorFactory = behaviorFactory ?? throw new ArgumentNullException(nameof(behaviorFactory));
            }

            /// <summary>Assigns the behavior factory invoked per spawned tile.</summary>
            public Builder WithBehavior(Func<TileBehavior> behaviorFactory)
            {
                BehaviorFactory = behaviorFactory ?? throw new ArgumentNullException(nameof(behaviorFactory));
                return this;
            }

            /// <summary>Sets whether this tile blocks entity movement.</summary>
            public Builder WithSolid(bool isSolid)
            {
                IsSolid = isSolid;
                return this;
            }

            /// <summary>Sets whether this tile is breakable.</summary>
            public Builder WithBreakable(bool isBreakable)
            {
                IsBreakable = isBreakable;
                return this;
            }

            /// <summary>Sets the hit points required to break this tile (&gt;= 1).</summary>
            public Builder WithHitPoints(int hitPoints)
            {
                if (hitPoints < 1) throw new ArgumentOutOfRangeException(nameof(hitPoints));
                HitPoints = hitPoints;
                return this;
            }

            /// <summary>Sets the item dropped when this tile breaks.</summary>
            public Builder WithDropItem(ResourceId dropItemId)
            {
                if (!dropItemId.IsValid) throw new ArgumentException("DropItemId must be valid.", nameof(dropItemId));
                DropItemId = dropItemId;
                return this;
            }

            /// <summary>Explicitly declares a replicated primitive property.</summary>
            public Builder WithSyncedProperty<T>(string key) where T : struct
            {
                if (SyncedProperties.Count >= MaxSyncedProperties)
                {
                    throw new InvalidOperationException(
                        "TileDefinition cannot declare more than " + MaxSyncedProperties + " synced properties.");
                }
                var spec = new SyncedPropertySpec(key, SyncedPropertySpec.ResolveKind<T>());
                if (!_keys.Add(spec.Key))
                    throw new ArgumentException("Duplicate synced property key '" + spec.Key + "'.", nameof(key));
                SyncedProperties.Add(spec);
                return this;
            }

            /// <summary>Builds the immutable <see cref="TileDefinition"/>.</summary>
            public TileDefinition Build() => new TileDefinition(this);
        }
    }

    /// <summary>
    /// Immutable definition of a custom biome registered in <c>Registries.Biomes</c>.
    /// </summary>
    public sealed class BiomeDefinition
    {
        /// <summary>Gets the localization key for the biome display name.</summary>
        public string DisplayNameKey { get; }

        /// <summary>Gets the vanilla visual archetype biome used for base lighting and terrain fallback.</summary>
        public VanillaBiomeKind VisualArchetype { get; }

        /// <summary>Gets the optional behavior factory invoked when chunks are generated.</summary>
        public Func<BiomeBehavior> BehaviorFactory { get; }

        /// <summary>Initializes a new <see cref="BiomeDefinition"/> with default grassland visual archetype.</summary>
        /// <param name="displayNameKey">Non-empty localization key.</param>
        public BiomeDefinition(string displayNameKey)
        {
            if (string.IsNullOrWhiteSpace(displayNameKey))
                throw new ArgumentException("DisplayNameKey must be non-empty.", nameof(displayNameKey));
            DisplayNameKey = displayNameKey.Trim();
            VisualArchetype = VanillaBiomeKind.Grassland;
        }

        private BiomeDefinition(Builder builder)
        {
            DisplayNameKey = builder.DisplayNameKey;
            VisualArchetype = builder.VisualArchetype;
            BehaviorFactory = builder.BehaviorFactory;
        }

        /// <summary>Fluent builder for <see cref="BiomeDefinition"/>.</summary>
        public sealed class Builder
        {
            internal string DisplayNameKey { get; }
            internal VanillaBiomeKind VisualArchetype { get; private set; } = VanillaBiomeKind.Grassland;
            internal Func<BiomeBehavior> BehaviorFactory { get; private set; }

            /// <summary>Creates a new biome definition builder.</summary>
            public Builder(string displayNameKey)
            {
                if (string.IsNullOrWhiteSpace(displayNameKey))
                    throw new ArgumentException("DisplayNameKey must be non-empty.", nameof(displayNameKey));
                DisplayNameKey = displayNameKey.Trim();
            }

            /// <summary>Sets the base vanilla visual archetype biome.</summary>
            public Builder WithVisualArchetype(VanillaBiomeKind archetype)
            {
                if (!Enum.IsDefined(typeof(VanillaBiomeKind), archetype))
                    throw new ArgumentOutOfRangeException(nameof(archetype));
                VisualArchetype = archetype;
                return this;
            }

            /// <summary>Assigns an optional biome generation behavior factory.</summary>
            public Builder WithBehavior(Func<BiomeBehavior> behaviorFactory)
            {
                BehaviorFactory = behaviorFactory ?? throw new ArgumentNullException(nameof(behaviorFactory));
                return this;
            }

            /// <summary>Builds the immutable <see cref="BiomeDefinition"/>.</summary>
            public BiomeDefinition Build() => new BiomeDefinition(this);
        }
    }

    /// <summary>
    /// Immutable definition of a custom game mode registered in <c>Registries.GameModes</c>.
    /// </summary>
    public sealed class GameModeDefinition
    {
        /// <summary>Gets the localization key for the game mode display name.</summary>
        public string DisplayNameKey { get; }

        /// <summary>Gets the optional behavior factory driving tick, station, and game-over rules.</summary>
        public Func<GameModeBehavior> BehaviorFactory { get; }

        /// <summary>Initializes a new <see cref="GameModeDefinition"/>.</summary>
        /// <param name="displayNameKey">Non-empty localization key.</param>
        public GameModeDefinition(string displayNameKey)
        {
            if (string.IsNullOrWhiteSpace(displayNameKey))
                throw new ArgumentException("DisplayNameKey must be non-empty.", nameof(displayNameKey));
            DisplayNameKey = displayNameKey.Trim();
        }

        private GameModeDefinition(Builder builder)
        {
            DisplayNameKey = builder.DisplayNameKey;
            BehaviorFactory = builder.BehaviorFactory;
        }

        /// <summary>Fluent builder for <see cref="GameModeDefinition"/>.</summary>
        public sealed class Builder
        {
            internal string DisplayNameKey { get; }
            internal Func<GameModeBehavior> BehaviorFactory { get; private set; }

            /// <summary>Creates a new game mode builder.</summary>
            public Builder(string displayNameKey)
            {
                if (string.IsNullOrWhiteSpace(displayNameKey))
                    throw new ArgumentException("DisplayNameKey must be non-empty.", nameof(displayNameKey));
                DisplayNameKey = displayNameKey.Trim();
            }

            /// <summary>Assigns a game mode behavior factory.</summary>
            public Builder WithBehavior(Func<GameModeBehavior> behaviorFactory)
            {
                BehaviorFactory = behaviorFactory ?? throw new ArgumentNullException(nameof(behaviorFactory));
                return this;
            }

            /// <summary>Builds the immutable <see cref="GameModeDefinition"/>.</summary>
            public GameModeDefinition Build() => new GameModeDefinition(this);
        }
    }

    /// <summary>
    /// Immutable definition of a custom weather preset registered in <c>Registries.Weather</c>.
    /// </summary>
    public sealed class WeatherDefinition
    {
        /// <summary>Gets the localization key for the weather display name.</summary>
        public string DisplayNameKey { get; }

        /// <summary>Initializes a new <see cref="WeatherDefinition"/>.</summary>
        /// <param name="displayNameKey">Non-empty localization key.</param>
        public WeatherDefinition(string displayNameKey)
        {
            if (string.IsNullOrWhiteSpace(displayNameKey))
                throw new ArgumentException("DisplayNameKey must be non-empty.", nameof(displayNameKey));
            DisplayNameKey = displayNameKey.Trim();
        }

        private WeatherDefinition(Builder builder)
        {
            DisplayNameKey = builder.DisplayNameKey;
        }

        /// <summary>Fluent builder for <see cref="WeatherDefinition"/>.</summary>
        public sealed class Builder
        {
            internal string DisplayNameKey { get; }

            /// <summary>Creates a new weather builder.</summary>
            public Builder(string displayNameKey)
            {
                if (string.IsNullOrWhiteSpace(displayNameKey))
                    throw new ArgumentException("DisplayNameKey must be non-empty.", nameof(displayNameKey));
                DisplayNameKey = displayNameKey.Trim();
            }

            /// <summary>Builds the immutable <see cref="WeatherDefinition"/>.</summary>
            public WeatherDefinition Build() => new WeatherDefinition(this);
        }
    }

    /// <summary>
    /// Immutable definition of a custom JSON UI screen registered in <c>Registries.UiScreens</c>.
    /// </summary>
    public sealed class UiScreenDefinition
    {
        /// <summary>Gets the validated mod-relative normalized path to the <c>.ui.json</c> document.</summary>
        public string RelativeJsonPath { get; }

        /// <summary>Initializes a new <see cref="UiScreenDefinition"/>.</summary>
        /// <param name="relativeJsonPath">Safe relative path without root prefix or traversal segments.</param>
        public UiScreenDefinition(string relativeJsonPath)
        {
            RelativeJsonPath = ValidateRelativePath(relativeJsonPath);
        }

        private UiScreenDefinition(Builder builder)
        {
            RelativeJsonPath = builder.RelativeJsonPath;
        }

        private static string ValidateRelativePath(string relativeJsonPath)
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

            return normalized;
        }

        /// <summary>Fluent builder for <see cref="UiScreenDefinition"/>.</summary>
        public sealed class Builder
        {
            internal string RelativeJsonPath { get; }

            /// <summary>Creates a new UI screen builder.</summary>
            public Builder(string relativeJsonPath)
            {
                RelativeJsonPath = ValidateRelativePath(relativeJsonPath);
            }

            /// <summary>Builds the immutable <see cref="UiScreenDefinition"/>.</summary>
            public UiScreenDefinition Build() => new UiScreenDefinition(this);
        }
    }
}
