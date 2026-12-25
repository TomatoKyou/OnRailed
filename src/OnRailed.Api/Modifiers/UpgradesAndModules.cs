using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using OnRailed.Api.Content;
using OnRailed.Api.Events;

namespace OnRailed.Api.Modifiers
{
    /// <summary>
    /// Immutable visual submesh attachment specification rendered alongside a wagon or upgrade tier.
    /// </summary>
    public sealed class SubmeshAttachmentSpec
    {
        /// <summary>Gets the model resource identifier (mod-injected or vanilla key).</summary>
        public ResourceId ModelId { get; }

        /// <summary>Gets the local position offset relative to the carriage center.</summary>
        public Float3 LocalOffset { get; }

        /// <summary>Gets the local Euler rotation in radians.</summary>
        public Float3 LocalRotationRadians { get; }

        /// <summary>Gets the local non-uniform scale factor.</summary>
        public Float3 LocalScale { get; }

        /// <summary>Initializes a new <see cref="SubmeshAttachmentSpec"/>.</summary>
        /// <param name="modelId">Valid model resource ID.</param>
        /// <param name="localOffset">Local translation offset.</param>
        /// <param name="localRotationRadians">Local Euler rotation in radians.</param>
        /// <param name="localScale">Local scale factor (components must be &gt; 0 and finite).</param>
        public SubmeshAttachmentSpec(ResourceId modelId, Float3 localOffset, Float3 localRotationRadians, Float3 localScale)
        {
            if (!modelId.IsValid) throw new ArgumentException("ModelId must be a valid ResourceId.", nameof(modelId));
            if (localScale.X <= 0f || localScale.Y <= 0f || localScale.Z <= 0f)
            {
                throw new ArgumentOutOfRangeException(nameof(localScale), "LocalScale components must be > 0.");
            }
            ModelId = modelId;
            LocalOffset = localOffset;
            LocalRotationRadians = localRotationRadians;
            LocalScale = localScale;
        }
    }

    /// <summary>
    /// Immutable definition of an extended wagon upgrade tier (Lv.4 or higher).
    /// </summary>
    public sealed class UpgradeTierDefinition
    {
        /// <summary>Gets the base bolt cost required to purchase this upgrade tier.</summary>
        public int BoltPrice { get; }

        /// <summary>Gets the optional localization key describing this upgrade tier.</summary>
        public string DescriptionKey { get; }

        /// <summary>Gets the optional replacement model ID when a wagon reaches this tier (<c>default</c> keeps previous model).</summary>
        public ResourceId ModelOverride { get; }

        /// <summary>Gets the cumulative stat modifiers applied while the wagon is at or above this tier.</summary>
        public IReadOnlyList<WagonStatModifierSpec> StatModifiers { get; }

        /// <summary>Gets additional visual submeshes rendered while the wagon is at or above this tier.</summary>
        public IReadOnlyList<SubmeshAttachmentSpec> Submeshes { get; }

        private UpgradeTierDefinition(Builder builder)
        {
            BoltPrice = builder.BoltPrice;
            DescriptionKey = builder.DescriptionKey;
            ModelOverride = builder.ModelOverride;
            StatModifiers = new ReadOnlyCollection<WagonStatModifierSpec>(new List<WagonStatModifierSpec>(builder.StatModifiers));
            Submeshes = new ReadOnlyCollection<SubmeshAttachmentSpec>(new List<SubmeshAttachmentSpec>(builder.Submeshes));
        }

        /// <summary>Fluent builder for <see cref="UpgradeTierDefinition"/>.</summary>
        public sealed class Builder
        {
            internal int BoltPrice { get; }
            internal string DescriptionKey { get; private set; } = string.Empty;
            internal ResourceId ModelOverride { get; private set; }
            internal List<WagonStatModifierSpec> StatModifiers { get; } = new List<WagonStatModifierSpec>();
            internal List<SubmeshAttachmentSpec> Submeshes { get; } = new List<SubmeshAttachmentSpec>();

            /// <summary>Creates a new upgrade tier builder with the required bolt cost.</summary>
            /// <param name="boltPrice">Non-negative bolt price.</param>
            public Builder(int boltPrice)
            {
                if (boltPrice < 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(boltPrice), "BoltPrice must be >= 0.");
                }
                BoltPrice = boltPrice;
            }

            /// <summary>Sets the localization key for the shop upgrade tooltip description.</summary>
            /// <param name="descriptionKey">Non-null localization key.</param>
            /// <returns>This builder instance.</returns>
            public Builder WithDescriptionKey(string descriptionKey)
            {
                DescriptionKey = descriptionKey ?? string.Empty;
                return this;
            }

            /// <summary>Overrides the carriage base model when reaching this tier.</summary>
            /// <param name="modelId">Valid model resource ID.</param>
            /// <returns>This builder instance.</returns>
            public Builder WithModelOverride(ResourceId modelId)
            {
                if (!modelId.IsValid) throw new ArgumentException("ModelId must be valid.", nameof(modelId));
                ModelOverride = modelId;
                return this;
            }

            /// <summary>Adds a cumulative stat modifier granted by this tier.</summary>
            /// <param name="stat">Target wagon stat.</param>
            /// <param name="operation">Five-stage synthesis operation.</param>
            /// <param name="value">Finite modifier value.</param>
            /// <returns>This builder instance.</returns>
            public Builder WithStatModifier(WagonStat stat, ModifierOp operation, float value)
            {
                StatModifiers.Add(new WagonStatModifierSpec(stat, operation, value));
                return this;
            }

            /// <summary>Adds a visual submesh rendered at the given local offset with zero rotation and unit scale.</summary>
            /// <param name="modelId">Valid model resource ID.</param>
            /// <param name="localOffset">Local translation offset.</param>
            /// <returns>This builder instance.</returns>
            public Builder WithSubmeshAttachment(ResourceId modelId, Float3 localOffset)
            {
                Submeshes.Add(new SubmeshAttachmentSpec(modelId, localOffset, Float3.Zero, Float3.One));
                return this;
            }

            /// <summary>Adds a visual submesh with full offset, rotation, and scale control.</summary>
            /// <param name="modelId">Valid model resource ID.</param>
            /// <param name="localOffset">Local translation offset.</param>
            /// <param name="localRotationRadians">Local Euler rotation in radians.</param>
            /// <param name="localScale">Local scale factor.</param>
            /// <returns>This builder instance.</returns>
            public Builder WithSubmeshAttachment(ResourceId modelId, Float3 localOffset, Float3 localRotationRadians, Float3 localScale)
            {
                Submeshes.Add(new SubmeshAttachmentSpec(modelId, localOffset, localRotationRadians, localScale));
                return this;
            }

            /// <summary>Builds the immutable <see cref="UpgradeTierDefinition"/>.</summary>
            /// <returns>A new <see cref="UpgradeTierDefinition"/>.</returns>
            public UpgradeTierDefinition Build() => new UpgradeTierDefinition(this);
        }
    }

    /// <summary>
    /// Base class for attachable wagon module behaviors. Subclass this instead of implementing an interface
    /// so future lifecycle hooks can be added without breaking binary compatibility on net452.
    /// </summary>
    public abstract class WagonModuleBehavior
    {
        /// <summary>
        /// Declares a replicated primitive property scoped to this attached module instance.
        /// Changes on the host replicate over Event 182 and persist in save sidecar v2.
        /// </summary>
        /// <typeparam name="T">Supported value type (<c>bool</c>, <c>int</c>, <c>uint</c>, <c>long</c>, <c>float</c>, <c>double</c>).</typeparam>
        /// <param name="key">Unique property key within this module definition.</param>
        /// <param name="defaultValue">Default initial value.</param>
        /// <returns>A handle to the replicated property.</returns>
        protected ISyncedProperty<T> DefineSynced<T>(string key, T defaultValue) where T : struct
        {
            return SyncedPropertyBindingScope.BindOrThrow<T>(key, defaultValue);
        }

        /// <summary>Called when the module is attached to a wagon carriage (including save/sync restoration).</summary>
        /// <param name="hostWagon">The carriage hosting this module.</param>
        public virtual void OnAttached(IWagonInstance hostWagon) { }

        /// <summary>Called when the module is detached or the host wagon is disposed.</summary>
        /// <param name="hostWagon">The carriage that hosted this module.</param>
        public virtual void OnDetached(IWagonInstance hostWagon) { }

        /// <summary>Called each simulation tick while attached to an active wagon.</summary>
        /// <param name="hostWagon">The carriage hosting this module.</param>
        /// <param name="world">World context for tile/entity queries and actions.</param>
        /// <param name="tick">Current tick timing data.</param>
        public virtual void OnTick(IWagonInstance hostWagon, IWorldContext world, GameTick tick) { }

        /// <summary>Called when a player interacts with the host wagon.</summary>
        /// <param name="hostWagon">The carriage hosting this module.</param>
        /// <param name="player">Interacting player.</param>
        /// <param name="handItem">Item currently held by the player.</param>
        public virtual void OnPlayerInteract(IWagonInstance hostWagon, IPlayer player, IItemStack handItem) { }

        /// <summary>Called during the host wagon's 3D render pass to draw custom attachment parts.</summary>
        /// <param name="hostWagon">The carriage hosting this module.</param>
        /// <param name="renderer">Scoped submesh renderer.</param>
        public virtual void OnRenderAttachment(IWagonInstance hostWagon, IModelRenderer renderer) { }
    }

    /// <summary>
    /// Immutable definition of an attachable upgrade module for vanilla and custom wagons.
    /// </summary>
    public sealed class WagonModuleDefinition
    {
        /// <summary>Maximum number of synced properties permitted per wagon module.</summary>
        public const int MaxSyncedProperties = 14;

        /// <summary>Gets the model resource identifier rendered for this module.</summary>
        public ResourceId ModelId { get; }

        /// <summary>Gets the factory creating one <see cref="WagonModuleBehavior"/> per attachment instance.</summary>
        public Func<WagonModuleBehavior> BehaviorFactory { get; }

        /// <summary>Gets the base bolt price when sold in station shops.</summary>
        public int BoltPrice { get; }

        /// <summary>Gets the shop lottery weight (0 disables random shop appearance).</summary>
        public float ShopWeight { get; }

        /// <summary>Gets the maximum number of copies of this module allowed on a single wagon.</summary>
        public int MaxPerWagon { get; }

        /// <summary>Gets the default local offset where the module model is rendered on its host wagon.</summary>
        public Float3 AttachmentOffset { get; }

        /// <summary>Gets the default local scale for rendering the module model.</summary>
        public Float3 AttachmentScale { get; }

        /// <summary>Gets the optional localization key for the module display name.</summary>
        public string DisplayNameKey { get; }

        /// <summary>Gets the optional localization key for the module description.</summary>
        public string DescriptionKey { get; }

        /// <summary>Gets the compatible host wagon IDs (empty allows any non-locomotive wagon).</summary>
        public IReadOnlyList<ResourceId> CompatibleWagons { get; }

        /// <summary>Gets the stat modifiers applied to the host wagon while attached.</summary>
        public IReadOnlyList<WagonStatModifierSpec> StatModifiers { get; }

        /// <summary>Gets the replicated primitive property specifications declared by this module.</summary>
        public IReadOnlyList<SyncedPropertySpec> SyncedProperties { get; }

        private WagonModuleDefinition(Builder builder)
        {
            ModelId = builder.ModelId;
            BehaviorFactory = builder.BehaviorFactory;
            BoltPrice = builder.BoltPrice;
            ShopWeight = builder.ShopWeight;
            MaxPerWagon = builder.MaxPerWagon;
            AttachmentOffset = builder.AttachmentOffset;
            AttachmentScale = builder.AttachmentScale;
            DisplayNameKey = builder.DisplayNameKey;
            DescriptionKey = builder.DescriptionKey;
            CompatibleWagons = new ReadOnlyCollection<ResourceId>(new List<ResourceId>(builder.CompatibleWagons));
            StatModifiers = new ReadOnlyCollection<WagonStatModifierSpec>(new List<WagonStatModifierSpec>(builder.StatModifiers));

            var mergedProps = new List<SyncedPropertySpec>(builder.SyncedProperties);
            var seen = new Dictionary<string, SyncedPropertyValueKind>(StringComparer.Ordinal);
            for (int i = 0; i < mergedProps.Count; i++)
            {
                seen[mergedProps[i].Key] = mergedProps[i].Kind;
            }

            List<SyncedPropertySpec> probed = SyncedPropertyBindingScope.ProbeBehaviorSchema(() => builder.BehaviorFactory());
            for (int i = 0; i < probed.Count; i++)
            {
                if (seen.TryGetValue(probed[i].Key, out SyncedPropertyValueKind existingKind))
                {
                    if (existingKind != probed[i].Kind)
                    {
                        throw new InvalidOperationException(
                            "WagonModuleDefinition synced property '" + probed[i].Key + "' type mismatch: declared " +
                            existingKind + " vs DefineSynced " + probed[i].Kind + ".");
                    }
                }
                else
                {
                    seen[probed[i].Key] = probed[i].Kind;
                    mergedProps.Add(probed[i]);
                }
            }
            if (mergedProps.Count > MaxSyncedProperties)
            {
                throw new InvalidOperationException(
                    "WagonModuleDefinition exceeds maximum synced property count (" + MaxSyncedProperties + ").");
            }
            SyncedProperties = new ReadOnlyCollection<SyncedPropertySpec>(mergedProps);
        }

        /// <summary>Checks whether this module can be attached to the specified wagon ID.</summary>
        /// <param name="wagonId">Canonical wagon ID.</param>
        /// <returns><c>true</c> if compatible.</returns>
        public bool IsCompatibleWith(ResourceId wagonId)
        {
            if (CompatibleWagons.Count == 0) return true;
            ResourceId normalized = VanillaContentIds.NormalizeWagonId(wagonId);
            for (int i = 0; i < CompatibleWagons.Count; i++)
            {
                if (CompatibleWagons[i] == normalized) return true;
            }
            return false;
        }

        /// <summary>Fluent builder for <see cref="WagonModuleDefinition"/>.</summary>
        public sealed class Builder
        {
            internal ResourceId ModelId { get; }
            internal Func<WagonModuleBehavior> BehaviorFactory { get; }
            internal int BoltPrice { get; private set; } = 2;
            internal float ShopWeight { get; private set; } = 1.0f;
            internal int MaxPerWagon { get; private set; } = 1;
            internal Float3 AttachmentOffset { get; private set; } = new Float3(0f, 0f, 1.1f);
            internal Float3 AttachmentScale { get; private set; } = new Float3(0.45f, 0.45f, 0.45f);
            internal string DisplayNameKey { get; private set; } = string.Empty;
            internal string DescriptionKey { get; private set; } = string.Empty;
            internal List<ResourceId> CompatibleWagons { get; } = new List<ResourceId>();
            internal List<WagonStatModifierSpec> StatModifiers { get; } = new List<WagonStatModifierSpec>();
            internal List<SyncedPropertySpec> SyncedProperties { get; } = new List<SyncedPropertySpec>();
            private readonly HashSet<string> _keys = new HashSet<string>(StringComparer.Ordinal);

            /// <summary>Creates a new wagon module builder with required model ID and behavior factory.</summary>
            /// <param name="modelId">Valid model resource ID.</param>
            /// <param name="behaviorFactory">Non-null factory instantiating module behavior.</param>
            public Builder(ResourceId modelId, Func<WagonModuleBehavior> behaviorFactory)
            {
                if (!modelId.IsValid) throw new ArgumentException("ModelId must be a valid ResourceId.", nameof(modelId));
                ModelId = modelId;
                BehaviorFactory = behaviorFactory ?? throw new ArgumentNullException(nameof(behaviorFactory));
            }

            /// <summary>Sets the base bolt cost in station shops.</summary>
            public Builder WithBoltPrice(int boltPrice)
            {
                if (boltPrice < 0) throw new ArgumentOutOfRangeException(nameof(boltPrice), "BoltPrice must be >= 0.");
                BoltPrice = boltPrice;
                return this;
            }

            /// <summary>Sets the relative shop lottery weight (0 disables random shop draws).</summary>
            public Builder WithShopWeight(float weight)
            {
                if (float.IsNaN(weight) || float.IsInfinity(weight) || weight < 0f)
                {
                    throw new ArgumentOutOfRangeException(nameof(weight), "ShopWeight must be finite and >= 0.");
                }
                ShopWeight = weight;
                return this;
            }

            /// <summary>Sets the maximum copies of this module permitted on one wagon.</summary>
            public Builder WithMaxPerWagon(int maxPerWagon)
            {
                if (maxPerWagon < 1) throw new ArgumentOutOfRangeException(nameof(maxPerWagon), "MaxPerWagon must be >= 1.");
                MaxPerWagon = maxPerWagon;
                return this;
            }

            /// <summary>Sets the default visual attachment offset relative to the host wagon center.</summary>
            public Builder WithAttachmentOffset(Float3 offset)
            {
                AttachmentOffset = offset;
                return this;
            }

            /// <summary>Sets the default visual attachment scale.</summary>
            public Builder WithAttachmentScale(Float3 scale)
            {
                if (scale.X <= 0f || scale.Y <= 0f || scale.Z <= 0f)
                {
                    throw new ArgumentOutOfRangeException(nameof(scale), "AttachmentScale components must be > 0.");
                }
                AttachmentScale = scale;
                return this;
            }

            /// <summary>Adds a compatible host wagon ID (leaving empty allows all non-locomotive wagons).</summary>
            public Builder WithCompatibleWagon(ResourceId wagonId)
            {
                if (!wagonId.IsValid) throw new ArgumentException("WagonId must be a valid ResourceId.", nameof(wagonId));
                ResourceId norm = VanillaContentIds.NormalizeWagonId(wagonId);
                if (!CompatibleWagons.Contains(norm))
                {
                    CompatibleWagons.Add(norm);
                }
                return this;
            }

            /// <summary>Adds a stat modifier granted to the host wagon while attached.</summary>
            public Builder WithStatModifier(WagonStat stat, ModifierOp operation, float value)
            {
                StatModifiers.Add(new WagonStatModifierSpec(stat, operation, value));
                return this;
            }

            /// <summary>Explicitly declares a replicated primitive property on this module.</summary>
            public Builder WithSyncedProperty<T>(string key) where T : struct
            {
                if (SyncedProperties.Count >= MaxSyncedProperties)
                {
                    throw new InvalidOperationException(
                        "WagonModuleDefinition cannot declare more than " + MaxSyncedProperties + " synced properties.");
                }
                var spec = new SyncedPropertySpec(key, SyncedPropertySpec.ResolveKind<T>());
                if (!_keys.Add(spec.Key))
                {
                    throw new ArgumentException("Duplicate synced property key '" + spec.Key + "'.", nameof(key));
                }
                SyncedProperties.Add(spec);
                return this;
            }

            /// <summary>Sets the localization key for the module display name.</summary>
            public Builder WithDisplayNameKey(string displayNameKey)
            {
                DisplayNameKey = displayNameKey ?? string.Empty;
                return this;
            }

            /// <summary>Sets the localization key for the module description.</summary>
            public Builder WithDescriptionKey(string descriptionKey)
            {
                DescriptionKey = descriptionKey ?? string.Empty;
                return this;
            }

            /// <summary>Builds the immutable <see cref="WagonModuleDefinition"/>.</summary>
            public WagonModuleDefinition Build() => new WagonModuleDefinition(this);
        }
    }

    /// <summary>
    /// Kind of offer placed on a station shop pedestal.
    /// </summary>
    public enum ShopOfferKind
    {
        /// <summary>Upgrade offer applied to an existing carriage.</summary>
        WagonUpgrade = 0,
        /// <summary>New wagon purchase offer.</summary>
        NewWagon = 1,
        /// <summary>Attachable wagon module offer.</summary>
        WagonModule = 2,
        /// <summary>Locomotive engine upgrade offer.</summary>
        EngineUpgrade = 3
    }

    /// <summary>
    /// Mutable candidate lottery context passed to <see cref="ShopOfferModifier.OnCollectCandidates"/> before shop offers are rolled.
    /// </summary>
    public interface IShopCandidateContext
    {
        /// <summary>Gets the target biome of the next route segment.</summary>
        VanillaBiomeKind TargetBiome { get; }

        /// <summary>Gets the train entering the station shop.</summary>
        ITrain Train { get; }

        /// <summary>Gets the player team's current available bolts.</summary>
        int AvailableBolts { get; }

        /// <summary>Overrides the selection weight of a vanilla or custom wagon candidate.</summary>
        /// <param name="wagonId">Canonical wagon ID.</param>
        /// <param name="weight">Finite non-negative selection weight.</param>
        void SetWagonWeight(ResourceId wagonId, float weight);

        /// <summary>Removes a wagon from the candidate pool for this shop visit.</summary>
        /// <param name="wagonId">Canonical wagon ID.</param>
        void RemoveWagonCandidate(ResourceId wagonId);

        /// <summary>Overrides the selection weight of a registered attachable module candidate.</summary>
        /// <param name="moduleId">Registered module ID.</param>
        /// <param name="weight">Finite non-negative selection weight.</param>
        void SetModuleWeight(ResourceId moduleId, float weight);

        /// <summary>Removes a module from the candidate pool for this shop visit.</summary>
        /// <param name="moduleId">Registered module ID.</param>
        void RemoveModuleCandidate(ResourceId moduleId);
    }

    /// <summary>
    /// Represents a single generated offer slot inside a station shop.
    /// </summary>
    public interface IShopOfferSlot
    {
        /// <summary>Gets the pedestal slot index.</summary>
        int SlotIndex { get; }

        /// <summary>Gets the offer category.</summary>
        ShopOfferKind Kind { get; }

        /// <summary>Gets the target wagon, engine, or module resource ID.</summary>
        ResourceId TargetId { get; }

        /// <summary>Gets the 1-indexed target level for upgrade offers (0 otherwise).</summary>
        int TargetLevel { get; }

        /// <summary>Gets or sets the bolt price charged for this offer.</summary>
        int BoltPrice { get; set; }
    }

    /// <summary>
    /// Context passed to <see cref="ShopOfferModifier.OnOffersGenerated"/> after station offers have been placed.
    /// </summary>
    public interface IShopGeneratedContext
    {
        /// <summary>Gets the target biome of the next route segment.</summary>
        VanillaBiomeKind TargetBiome { get; }

        /// <summary>Gets the train entering the station shop.</summary>
        ITrain Train { get; }

        /// <summary>Gets the list of generated offer slots (prices are mutable).</summary>
        IReadOnlyList<IShopOfferSlot> Offers { get; }
    }

    /// <summary>
    /// Base class for modifying station shop candidate weights and generated offer pricing.
    /// Subclass this abstract class to customize shop rolls safely on net452.
    /// </summary>
    public abstract class ShopOfferModifier
    {
        /// <summary>Called before shop pedestals are rolled to adjust candidate weights or remove offers.</summary>
        /// <param name="context">Mutable candidate pool context.</param>
        public virtual void OnCollectCandidates(IShopCandidateContext context) { }

        /// <summary>Called after shop pedestals are created to inspect or adjust offer prices.</summary>
        /// <param name="context">Generated offer slots context.</param>
        public virtual void OnOffersGenerated(IShopGeneratedContext context) { }
    }

    /// <summary>
    /// Registry for extended Lv.4+ wagon upgrade tiers and station shop offer modifiers.
    /// Registrations are only permitted during <see cref="IModEntrypoint.OnInitialize"/> by <see cref="ModEnvironment.Both"/> mods.
    /// </summary>
    public interface IVanillaWagonUpgradeRegistry
    {
        /// <summary>Gets whether the upgrade registry has been frozen after initialization.</summary>
        bool IsFrozen { get; }

        /// <summary>
        /// Registers an extended upgrade tier (1-indexed level 4 through 32) for a vanilla or custom wagon.
        /// Must be called during <see cref="IModEntrypoint.OnInitialize"/>.
        /// </summary>
        /// <param name="targetWagonId">Canonical wagon ID.</param>
        /// <param name="level">1-indexed tier level (must be in range [4, 32]).</param>
        /// <param name="tierDefinition">Non-null upgrade tier definition.</param>
        void RegisterTier(ResourceId targetWagonId, int level, UpgradeTierDefinition tierDefinition);

        /// <summary>Looks up a registered extended upgrade tier.</summary>
        /// <param name="targetWagonId">Canonical wagon ID.</param>
        /// <param name="level">1-indexed tier level.</param>
        /// <param name="tierDefinition">Receives the tier definition when found.</param>
        /// <returns><c>true</c> if registered.</returns>
        bool TryGetTier(ResourceId targetWagonId, int level, out UpgradeTierDefinition tierDefinition);

        /// <summary>Gets the highest registered extended 1-indexed level for a wagon (0 if none registered).</summary>
        /// <param name="targetWagonId">Canonical wagon ID.</param>
        /// <returns>The maximum registered level, or 0.</returns>
        int GetMaxRegisteredLevel(ResourceId targetWagonId);

        /// <summary>
        /// Registers a shop offer modifier at <see cref="EventPriority.Normal"/> priority.
        /// Must be called during <see cref="IModEntrypoint.OnInitialize"/>.
        /// </summary>
        /// <param name="modifier">Non-null modifier instance.</param>
        void RegisterShopOfferModifier(ShopOfferModifier modifier);

        /// <summary>
        /// Registers a shop offer modifier with an explicit ordering priority.
        /// Must be called during <see cref="IModEntrypoint.OnInitialize"/>.
        /// </summary>
        /// <param name="modifier">Non-null modifier instance.</param>
        /// <param name="priority">Ordering priority.</param>
        void RegisterShopOfferModifier(ShopOfferModifier modifier, EventPriority priority);
    }
}
