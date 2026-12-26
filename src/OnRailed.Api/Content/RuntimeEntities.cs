using System;
using System.Collections.Generic;
using OnRailed.Api.Audio;
using OnRailed.Api.Modifiers;

namespace OnRailed.Api.Content
{
    /// <summary>
    /// Opaque handle representing a runtime temporary or persistent modifier applied to a train or wagon.
    /// </summary>
    public readonly struct TemporaryModifierHandle : IEquatable<TemporaryModifierHandle>
    {
        /// <summary>Sentinel invalid handle.</summary>
        public static readonly TemporaryModifierHandle Invalid = new TemporaryModifierHandle(0L);

        /// <summary>Gets the unique runtime identifier for this modifier handle.</summary>
        public long Id { get; }

        /// <summary>Gets whether this handle references an active modifier registration.</summary>
        public bool IsValid => Id > 0L;

        /// <summary>Initializes a new <see cref="TemporaryModifierHandle"/>.</summary>
        /// <param name="id">Positive handle identifier.</param>
        public TemporaryModifierHandle(long id)
        {
            Id = id;
        }

        /// <inheritdoc />
        public bool Equals(TemporaryModifierHandle other) => Id == other.Id;

        /// <inheritdoc />
        public override bool Equals(object obj) => obj is TemporaryModifierHandle other && Equals(other);

        /// <inheritdoc />
        public override int GetHashCode() => Id.GetHashCode();

        /// <summary>Tests handle equality.</summary>
        public static bool operator ==(TemporaryModifierHandle left, TemporaryModifierHandle right) => left.Equals(right);

        /// <summary>Tests handle inequality.</summary>
        public static bool operator !=(TemporaryModifierHandle left, TemporaryModifierHandle right) => !left.Equals(right);

        /// <inheritdoc />
        public override string ToString() => IsValid ? "TempMod#" + Id : "TempMod#Invalid";
    }

    /// <summary>
    /// Read/inspect view over an item or stack held by a player or stored on a wagon.
    /// </summary>
    public interface IItemStack
    {
        /// <summary>Gets the canonical <see cref="ResourceId"/> of the item.</summary>
        ResourceId ItemId { get; }

        /// <summary>Gets the stack count (0 when empty).</summary>
        int Count { get; }

        /// <summary>Gets whether this stack represents no item.</summary>
        bool IsEmpty { get; }

        /// <summary>Gets whether this item is a vanilla water bucket.</summary>
        bool IsWaterBucket { get; }

        /// <summary>Gets whether this water bucket currently holds water.</summary>
        bool IsWaterBucketFilled { get; }

        /// <summary>Sets the water fill state when <see cref="IsWaterBucket"/> is <c>true</c>.</summary>
        /// <param name="filled"><c>true</c> to fill, <c>false</c> to empty.</param>
        /// <returns><c>true</c> if the item is a bucket and its state was updated.</returns>
        bool TrySetWaterBucketFilled(bool filled);

        /// <summary>
        /// Consumes water from a filled water bucket (sets empty, syncs in multiplayer, and optionally plays the bucket sound).
        /// Returns <c>false</c> if this item is not a filled water bucket.
        /// </summary>
        /// <param name="playSound"><c>true</c> to play the vanilla bucket-use sound effect.</param>
        /// <returns><c>true</c> if water was consumed.</returns>
        bool TryConsumeWater(bool playSound = true);
    }

    /// <summary>
    /// Runtime view over a human or bot player entity.
    /// </summary>
    public interface IPlayer
    {
        /// <summary>Gets the replicated entity ID of the player.</summary>
        int EntityId { get; }

        /// <summary>Gets the 0-indexed player slot.</summary>
        int PlayerIndex { get; }

        /// <summary>Gets whether this player is controlled by the companion bot AI.</summary>
        bool IsBot { get; }

        /// <summary>Gets whether this player is currently dead or waiting to respawn.</summary>
        bool IsDead { get; }

        /// <summary>Gets the player's current world position.</summary>
        Float3 WorldPosition { get; }

        /// <summary>Gets the player's normalized facing direction vector.</summary>
        Float3 FacingDirection { get; }

        /// <summary>Gets the item stack currently held in the player's hands.</summary>
        IItemStack HeldItem { get; }

        /// <summary>Spawns and places the specified items directly into the player's hands if compatible.</summary>
        /// <param name="itemId">Vanilla or custom item ID.</param>
        /// <param name="count">Number of items to give (&gt;= 1).</param>
        /// <returns><c>true</c> if at least one item was given.</returns>
        bool TryGiveItem(ResourceId itemId, int count);

        /// <summary>Consumes matching items from the player's hands.</summary>
        /// <param name="itemId">Vanilla or custom item ID.</param>
        /// <param name="maxCount">Maximum number of items to take (&gt;= 1).</param>
        /// <returns>The actual number of items taken.</returns>
        int TryTakeHeldItem(ResourceId itemId, int maxCount);

        /// <summary>Transfers matching items from the player's hands onto <paramref name="targetWagon"/>.</summary>
        /// <param name="targetWagon">Destination wagon instance.</param>
        /// <param name="maxCount">Maximum number of items to transfer (&gt;= 1).</param>
        /// <returns>The actual number of items transferred.</returns>
        int TryTransferHeldToWagon(IWagonInstance targetWagon, int maxCount);

        /// <summary>Transfers matching items from <paramref name="sourceWagon"/> into the player's hands.</summary>
        /// <param name="sourceWagon">Source wagon instance.</param>
        /// <param name="itemId">Item ID to withdraw.</param>
        /// <param name="maxCount">Maximum number of items to transfer (&gt;= 1).</param>
        /// <returns>The actual number of items transferred.</returns>
        int TryTransferFromWagonToHand(IWagonInstance sourceWagon, ResourceId itemId, int maxCount);

        /// <summary>Displays a vanilla speech-bubble icon above the player.</summary>
        /// <param name="vanillaIconKey">Vanilla icon sprite key (e.g. <c>"Wood"</c>, <c>"Iron"</c>, <c>"Track"</c>).</param>
        /// <param name="durationSeconds">Display duration in seconds (&gt; 0).</param>
        void ShowSpeechIcon(string vanillaIconKey, float durationSeconds);

        /// <summary>
        /// Kills this player using the native death and respawn routine.
        /// In multiplayer, automatically relays the kill request to the owning peer when invoked from the host.
        /// </summary>
        /// <returns><c>true</c> if the player was killed locally or a kill request was dispatched to the owning peer.</returns>
        bool TryKill();
    }

    /// <summary>
    /// Immutable snapshot of a world map tile's classification and state.
    /// </summary>
    public interface ITileInfo
    {
        /// <summary>Gets the integer grid coordinate of the tile.</summary>
        TileCoord Coord { get; }

        /// <summary>Gets the world-space center position of the tile.</summary>
        Float3 WorldCenter { get; }

        /// <summary>Gets the high-level classification of the tile.</summary>
        TileKind Kind { get; }

        /// <summary>Gets whether players and entities can walk onto this tile.</summary>
        bool IsWalkable { get; }

        /// <summary>Gets whether rails or items can be built/placed on this tile.</summary>
        bool IsBuildable { get; }

        /// <summary>Gets whether a rail track occupies this tile.</summary>
        bool HasRail { get; }

        /// <summary>Gets whether a bridge occupies this tile.</summary>
        bool HasBridge { get; }

        /// <summary>Gets remaining harvest hits for tree/rock resource tiles (0 otherwise).</summary>
        int RemainingHitPoints { get; }

        /// <summary>Gets the snow or space-dust height on this tile (0 when clear).</summary>
        float SnowDepth { get; }

        /// <summary>Gets the discrete snow or space-dust layer count on this tile (0..4).</summary>
        int SnowLayers { get; }

        /// <summary>Gets the custom tile <see cref="ResourceId"/> when <see cref="Kind"/> is <see cref="TileKind.CustomTile"/>.</summary>
        ResourceId CustomTileId { get; }
    }

    /// <summary>
    /// Runtime view over a dynamic world entity (dropped item, animal, enemy, projectile, or custom entity).
    /// </summary>
    public interface IWorldEntity
    {
        /// <summary>Gets the replicated entity identifier.</summary>
        int EntityId { get; }

        /// <summary>Gets the broad entity category.</summary>
        WorldEntityKind Kind { get; }

        /// <summary>Gets the canonical <see cref="ResourceId"/> when known (<c>default</c> for unclassified vanilla entities).</summary>
        ResourceId DefinitionId { get; }

        /// <summary>Gets or sets the entity's world-space position.</summary>
        Float3 WorldPosition { get; set; }

        /// <summary>Gets or sets the entity's velocity vector (tiles/second).</summary>
        Float3 Velocity { get; set; }

        /// <summary>Gets whether the entity is currently carried by a player or stored on a wagon.</summary>
        bool IsHeldOrStored { get; }

        /// <summary>Gets whether the entity has not yet been destroyed/disposed.</summary>
        bool IsAlive { get; }

        /// <summary>Gets the current hit points for creature entities (animals/enemies), or <c>-1</c> if not applicable.</summary>
        int HitPoints { get; }

        /// <summary>Gets whether this entity is dead or depleted.</summary>
        bool IsDead { get; }

        /// <summary>
        /// Applies damage to a creature entity (animal or enemy) with native debris, SFX, and multiplayer sync.
        /// </summary>
        /// <param name="amount">Positive damage amount (&gt;= 1).</param>
        /// <returns><c>true</c> if damage was applied.</returns>
        bool TryDamage(int amount = 1);

        /// <summary>
        /// Immediately kills a creature entity (animal or enemy) with native debris, SFX, and multiplayer sync.
        /// </summary>
        /// <returns><c>true</c> if the entity was killed.</returns>
        bool TryKill();

        /// <summary>Removes and destroys this entity from the world.</summary>
        void Destroy();
    }

    /// <summary>
    /// Scoped 3D submesh renderer passed to <see cref="WagonBehavior.OnRenderParts"/>,
    /// <see cref="LocomotiveBehavior.OnRenderParts"/>, and <see cref="WagonModuleBehavior.OnRenderAttachment"/>.
    /// </summary>
    public interface IModelRenderer
    {
        /// <summary>Draws a mod-registered model relative to the host carriage.</summary>
        void DrawModel(ResourceId modelId, Float3 localOffset, Float3 localRotationRadians, Float3 localScale);

        /// <summary>Draws a vanilla or registered model by exact lookup key relative to the host carriage.</summary>
        void DrawModel(string modelKey, Float3 localOffset, Float3 localRotationRadians, Float3 localScale);

        /// <summary>Draws a tinted mod-registered model relative to the host carriage.</summary>
        void DrawModelTinted(ResourceId modelId, Float3 localOffset, Float3 localRotationRadians, Float3 localScale, ColorRgba tint);

        /// <summary>Draws a tinted vanilla or registered model by exact lookup key relative to the host carriage.</summary>
        void DrawModelTinted(string modelKey, Float3 localOffset, Float3 localRotationRadians, Float3 localScale, ColorRgba tint);
    }

    /// <summary>
    /// Runtime view and control interface over an active train formation.
    /// </summary>
    public interface ITrain
    {
        /// <summary>Gets the train identifier.</summary>
        int TrainId { get; }

        /// <summary>Gets the world position of the locomotive head.</summary>
        Float3 HeadPosition { get; }

        /// <summary>Gets the biome currently occupied by the locomotive.</summary>
        VanillaBiomeKind CurrentBiome { get; }

        /// <summary>Gets whether the train is currently moving along the tracks.</summary>
        bool IsMoving { get; }

        /// <summary>Gets whether this train has triggered game over.</summary>
        bool IsGameOver { get; }

        /// <summary>Gets the effective train speed in tiles per second after modifiers.</summary>
        float CurrentSpeed { get; }

        /// <summary>Gets the unbraked biome base speed in tiles per second.</summary>
        float BaseSpeed { get; }

        /// <summary>Gets or sets the brake speed reduction (tiles per second).</summary>
        float BrakeReduction { get; set; }

        /// <summary>Gets the number of connected rails ahead of the locomotive.</summary>
        int TracksAheadCount { get; }

        /// <summary>Gets the maximum number of carriages (including locomotive) allowed on this train.</summary>
        int MaxCarriageCapacity { get; }

        /// <summary>Gets the combined overheat ratio (0.0 to 1.0) across all carriages.</summary>
        float TotalOverheatRatio { get; }

        /// <summary>Gets the locomotive carriage at index 0 (<c>null</c> if absent).</summary>
        ILocomotiveInstance Locomotive { get; }

        /// <summary>Gets an ordered read-only snapshot of all carriages (index 0 = locomotive).</summary>
        IReadOnlyList<IWagonInstance> Carriages { get; }

        /// <summary>Gets the carriage at the specified 0-indexed formation position, or <c>null</c> if out of range.</summary>
        IWagonInstance GetCarriageAt(int carriageIndex);

        /// <summary>Starts or stops the train movement state.</summary>
        void SetMoving(bool moving);

        /// <summary>Subtracts <paramref name="amount"/> seconds of overheat from every carriage on this train.</summary>
        void CoolAll(float amount);

        /// <summary>Resets overheat to 0 on every carriage on this train.</summary>
        void ExtinguishAll();

        /// <summary>Applies a timed speed modifier to this train (expires automatically).</summary>
        TemporaryModifierHandle ApplyTemporarySpeedModifier(ModifierOp operation, float value, float durationSeconds);

        /// <summary>Applies a persistent runtime speed modifier until explicitly removed.</summary>
        TemporaryModifierHandle ApplyPersistentSpeedModifier(ModifierOp operation, float value);

        /// <summary>Removes a previously applied temporary or persistent speed modifier.</summary>
        bool RemoveTemporaryModifier(TemporaryModifierHandle handle);
    }

    /// <summary>
    /// Runtime view and control interface over a single vanilla or custom wagon (or locomotive) carriage.
    /// All level properties are 1-indexed (1 = Lv.1, 4 = Lv.4).
    /// </summary>
    public interface IWagonInstance
    {
        /// <summary>Gets the replicated entity identifier.</summary>
        int EntityId { get; }

        /// <summary>Gets the canonical <see cref="ResourceId"/> of this wagon type.</summary>
        ResourceId DefinitionId { get; }

        /// <summary>Gets whether this carriage is a mod-registered custom wagon.</summary>
        bool IsCustomWagon { get; }

        /// <summary>Gets whether this carriage is a locomotive engine.</summary>
        bool IsLocomotive { get; }

        /// <summary>Gets whether this carriage is currently inside a station shop safe zone.</summary>
        bool IsInShop { get; }

        /// <summary>Gets the parent train formation (<c>null</c> while detached or in shop preview).</summary>
        ITrain Train { get; }

        /// <summary>Gets the 0-indexed slot inside <see cref="ITrain.Carriages"/> (-1 if unattached).</summary>
        int CarriageIndex { get; }

        /// <summary>Gets the carriage's current world-space position.</summary>
        Float3 WorldPosition { get; }

        /// <summary>Gets the carriage's current Euler rotation in radians.</summary>
        Float3 RotationRadians { get; }

        /// <summary>Gets the carriage immediately ahead (towards the locomotive), or <c>null</c>.</summary>
        IWagonInstance FrontNeighbor { get; }

        /// <summary>Gets the carriage immediately behind (towards the tail), or <c>null</c>.</summary>
        IWagonInstance BackNeighbor { get; }

        /// <summary>Gets a carriage relative to this one (negative = towards locomotive, positive = towards tail).</summary>
        IWagonInstance GetRelativeWagon(int signedOffset);

        /// <summary>Gets all neighbor carriages within <paramref name="maxCarriageDistance"/> steps (excluding self).</summary>
        IReadOnlyList<IWagonInstance> GetNeighborsWithinDistance(int maxCarriageDistance);

        /// <summary>Gets or sets the 1-indexed upgrade level (clamped to [1, <see cref="MaxLevel"/>]).</summary>
        int Level { get; set; }

        /// <summary>Gets the effective 1-indexed level including supercharger and modifier bonuses.</summary>
        int EffectiveLevel { get; }

        /// <summary>Gets the 1-indexed maximum upgrade level including registered Lv.4+ tiers.</summary>
        int MaxLevel { get; }

        /// <summary>Gets or sets the current overheat value in seconds (0 to <see cref="MaxOverheat"/>).</summary>
        float Overheat { get; set; }

        /// <summary>Gets or sets the maximum overheat threshold in seconds before ignition.</summary>
        float MaxOverheat { get; set; }

        /// <summary>Gets whether this carriage is currently burning/overheated.</summary>
        bool IsBurning { get; }

        /// <summary>Gets whether this carriage has exploded/been destroyed.</summary>
        bool IsDestroyed { get; }

        /// <summary>Adds heat delta (seconds) to this carriage.</summary>
        void AddOverheat(float delta);

        /// <summary>Reduces overheat by the specified non-negative amount (seconds).</summary>
        void CoolDown(float amount);

        /// <summary>Extinguishes and resets overheat to 0.</summary>
        void Extinguish();

        /// <summary>Immediately overheats and ignites this carriage.</summary>
        void Ignite();

        /// <summary>Gets or sets whether players can pass through this carriage (ghost mode).</summary>
        bool IsPassThrough { get; set; }

        /// <summary>Gets the total count of stored items on this carriage.</summary>
        int GetStoredItemCount();

        /// <summary>Gets the count of stored items matching <paramref name="itemId"/>.</summary>
        int GetStoredItemCount(ResourceId itemId);

        /// <summary>Returns a snapshot of item stacks stored on this carriage.</summary>
        IReadOnlyList<IItemStack> GetStoredItems();

        /// <summary>Checks whether this carriage can accept another item of type <paramref name="itemId"/>.</summary>
        bool CanAcceptItem(ResourceId itemId);

        /// <summary>Creates and stores up to <paramref name="count"/> items on this carriage.</summary>
        /// <returns>The number of items actually stored.</returns>
        int TryStoreNewItem(ResourceId itemId, int count);

        /// <summary>Consumes and removes up to <paramref name="count"/> matching items from this carriage.</summary>
        /// <returns>The number of items actually consumed.</returns>
        int TryConsumeItem(ResourceId itemId, int count);

        /// <summary>Transfers up to <paramref name="maxCount"/> matching items from this carriage to <paramref name="targetWagon"/>.</summary>
        /// <returns>The number of items actually transferred.</returns>
        int TryTransferItemTo(IWagonInstance targetWagon, ResourceId itemId, int maxCount);

        /// <summary>Pulls up to <paramref name="maxCount"/> matching items from neighbor carriages within <paramref name="maxCarriageDistance"/>.</summary>
        /// <returns>The number of items actually pulled.</returns>
        int TryPullItemFromNeighbors(ResourceId itemId, int maxCount, int maxCarriageDistance);

        /// <summary>Pushes up to <paramref name="maxCount"/> matching items into neighbor carriages within <paramref name="maxCarriageDistance"/>.</summary>
        /// <returns>The number of items actually pushed.</returns>
        int TryPushItemToNeighbors(ResourceId itemId, int maxCount, int maxCarriageDistance);

        /// <summary>Displays a 3D progress bar above the carriage (clamped to [0, 1]).</summary>
        void SetProgressIndicator(float normalizedProgress);

        /// <summary>Displays a 3D progress bar at the given local offset above the carriage.</summary>
        void SetProgressIndicator(float normalizedProgress, Float3 localOffset);

        /// <summary>Hides the custom 3D progress bar on this carriage.</summary>
        void ClearProgressIndicator();

        /// <summary>Displays floating 3D status text above this carriage.</summary>
        void SetFloatingText(string text, Float3 localOffset, ColorRgba color);

        /// <summary>Hides custom floating 3D status text on this carriage.</summary>
        void ClearFloatingText();

        /// <summary>Displays a vanilla floating icon bubble above this carriage.</summary>
        void SetStatusIcon(string vanillaIconKey);

        /// <summary>Removes any custom floating status icon bubble on this carriage.</summary>
        void ClearStatusIcon();

        /// <summary>Evaluates a <see cref="WagonStat"/> combining static, tier, module, and temporary modifiers.</summary>
        float EvaluateStat(WagonStat stat, float baseValue);

        /// <summary>Applies a timed runtime synergy modifier to this carriage.</summary>
        TemporaryModifierHandle ApplyTemporaryModifier(WagonStat stat, ModifierOp operation, float value, float durationSeconds);

        /// <summary>Applies a persistent runtime synergy modifier until explicitly removed.</summary>
        TemporaryModifierHandle ApplyPersistentModifier(WagonStat stat, ModifierOp operation, float value);

        /// <summary>Removes a previously applied temporary or persistent modifier from this carriage.</summary>
        bool RemoveTemporaryModifier(TemporaryModifierHandle handle);

        /// <summary>Gets the ordered list of module IDs currently attached to this carriage.</summary>
        IReadOnlyList<ResourceId> AttachedModuleIds { get; }

        /// <summary>Checks whether at least one copy of <paramref name="moduleId"/> is attached.</summary>
        bool HasModule(ResourceId moduleId);

        /// <summary>Checks whether <paramref name="moduleId"/> may be attached to this carriage.</summary>
        bool CanAttachModule(ResourceId moduleId);

        /// <summary>Attaches <paramref name="moduleId"/> to this carriage (replicates on host).</summary>
        bool TryAttachModule(ResourceId moduleId);

        /// <summary>Detaches one copy of <paramref name="moduleId"/> from this carriage (replicates on host).</summary>
        bool TryDetachModule(ResourceId moduleId);

        /// <summary>Gets or sets the dynamic point-light outer radius in tiles (0 disables custom lighting).</summary>
        float LightRadius { get; set; }

        /// <summary>Gets or sets the dynamic point-light intensity (0 disables custom lighting).</summary>
        float LightIntensity { get; set; }

        /// <summary>Replaces the carriage's rendered main model with a mod-registered model.</summary>
        void SetMainModel(ResourceId modelId);

        /// <summary>Replaces the carriage's rendered main model with a vanilla model key.</summary>
        void SetMainModel(string vanillaModelName);

        /// <summary>Switches the active model animation clip by vanilla animation enum name.</summary>
        void SetAnimation(string animationName);

        /// <summary>Sets the normalized animation playback progress in [0, 1].</summary>
        void SetAnimationProgress(float normalizedProgress);

        /// <summary>Configures and starts/stops a vanilla particle emitter attached to this carriage.</summary>
        void SetParticleEmitter(ParticlePreset preset, bool active, Float3 localOffset, Float3 scale);

        /// <summary>Triggers a brief steam-vent burst particle effect above this carriage.</summary>
        void EmitSteamBurst();

        /// <summary>Plays a mod-supplied audio clip on the Effects bus.</summary>
        AudioPlaybackHandle PlayModSound(ResourceId soundId, float volume);

        /// <summary>Plays a vanilla FMOD sound event at this carriage's world position.</summary>
        void PlayVanillaSound(string vanillaSoundEventName);
    }

    /// <summary>
    /// Specialized carriage view for locomotive engine instances.
    /// </summary>
    public interface ILocomotiveInstance : IWagonInstance
    {
        /// <summary>Gets or sets whether automatic overheat accumulation is active.</summary>
        bool IsOverheatingEnabled { get; set; }

        /// <summary>Gets or sets whether the crash warning indicator is active above the engine.</summary>
        bool IsCrashWarningActive { get; set; }

        /// <summary>Evaluates a <see cref="LocomotiveStat"/> combining static and temporary modifiers.</summary>
        float EvaluateLocomotiveStat(LocomotiveStat stat, float baseValue);
    }

    /// <summary>
    /// Runtime world access interface providing tile queries/mutation, entity queries/spawning/explosions, and audio.
    /// </summary>
    public interface IWorldContext
    {
        /// <summary>Gets whether the local peer has simulation host authority.</summary>
        bool IsHostAuthority { get; }

        /// <summary>Gets all active trains currently in the world.</summary>
        IReadOnlyList<ITrain> Trains { get; }

        /// <summary>Gets all active players currently in the world.</summary>
        IReadOnlyList<IPlayer> Players { get; }

        /// <summary>Gets or sets the team's available bolt balance in the current station shop (0 if no shop exists).</summary>
        int ShopBolts { get; set; }

        /// <summary>Converts a world-space position to its enclosing integer tile coordinate.</summary>
        TileCoord WorldToTile(Float3 worldPosition);

        /// <summary>Converts an integer tile coordinate to its world-space center position.</summary>
        Float3 TileToWorldCenter(TileCoord coord);

        /// <summary>Gets a snapshot of the tile at <paramref name="coord"/>.</summary>
        ITileInfo GetTile(TileCoord coord);

        /// <summary>Gets a snapshot of the tile at <c>(x, y)</c>.</summary>
        ITileInfo GetTile(int x, int y);

        /// <summary>Queries all tiles whose centers lie within <paramref name="radius"/> of <paramref name="center"/>.</summary>
        IReadOnlyList<ITileInfo> QueryTilesInRadius(Float3 center, float radius);

        /// <summary>Queries all tiles within <paramref name="radius"/> of <paramref name="wagon"/>.</summary>
        IReadOnlyList<ITileInfo> QueryTilesAroundWagon(IWagonInstance wagon, float radius);

        /// <summary>Applies harvesting hits to a tree or rock resource tile, dropping wood/iron when broken.</summary>
        bool DamageResourceTile(TileCoord coord, int hitAmount);

        /// <summary>Immediately harvests/breaks a tree or rock resource tile.</summary>
        bool HarvestResourceTileImmediate(TileCoord coord, bool spawnDrop);

        /// <summary>Applies harvesting hits to all tree and rock tiles within <paramref name="radius"/>.</summary>
        /// <returns>The number of resource tiles hit.</returns>
        int MineResourcesInRadius(Float3 center, float radius, int hitAmount);

        /// <summary>Clears one layer of snow or space dust at <paramref name="coord"/>.</summary>
        bool ClearSnowAt(TileCoord coord);

        /// <summary>Clears snow or space dust at <paramref name="coord"/> (one layer or all remaining layers).</summary>
        /// <param name="coord">Target tile coordinate.</param>
        /// <param name="clearAllLayers"><c>true</c> to clear all snow layers at once; <c>false</c> to clear one layer.</param>
        /// <returns><c>true</c> if snow was present and a clear effect was spawned.</returns>
        bool ClearSnowAt(TileCoord coord, bool clearAllLayers);

        /// <summary>
        /// Queries all tiles intersected by the horizontal line segment from <paramref name="start"/> to <paramref name="end"/>,
        /// ordered by distance along the segment.
        /// </summary>
        /// <param name="start">Segment start position in world space.</param>
        /// <param name="end">Segment end position in world space.</param>
        /// <param name="width">Optional beam width in tiles (&gt;= 0). When 0, returns tiles intersected by the center line.</param>
        IReadOnlyList<ITileInfo> QueryTilesAlongSegment(Float3 start, Float3 end, float width = 0f);

        /// <summary>
        /// Queries dynamic world entities whose horizontal position lies within <paramref name="halfWidth"/> of the segment,
        /// ordered by distance along the segment.
        /// </summary>
        /// <param name="start">Segment start position in world space.</param>
        /// <param name="end">Segment end position in world space.</param>
        /// <param name="halfWidth">Maximum perpendicular distance from the segment (&gt;= 0).</param>
        /// <param name="kindFilter">Optional entity kind filter.</param>
        IReadOnlyList<IWorldEntity> QueryEntitiesAlongSegment(Float3 start, Float3 end, float halfWidth, WorldEntityKind? kindFilter = null);

        /// <summary>
        /// Queries players whose horizontal position lies within <paramref name="halfWidth"/> of the segment,
        /// ordered by distance along the segment.
        /// </summary>
        /// <param name="start">Segment start position in world space.</param>
        /// <param name="end">Segment end position in world space.</param>
        /// <param name="halfWidth">Maximum perpendicular distance from the segment (&gt;= 0).</param>
        IReadOnlyList<IPlayer> QueryPlayersAlongSegment(Float3 start, Float3 end, float halfWidth);

        /// <summary>Places a rail track at <paramref name="coord"/>, optionally connecting it to <paramref name="connectToTrain"/>.</summary>
        bool TryPlaceRail(TileCoord coord, ITrain connectToTrain);

        /// <summary>Places a bridge across a water or lava tile at <paramref name="coord"/>.</summary>
        bool TryPlaceBridge(TileCoord coord);

        /// <summary>Spawns a vanilla tree or rock resource tile at <paramref name="coord"/>.</summary>
        bool TrySpawnResourceTile(TileCoord coord, TileKind resourceKind);

        /// <summary>Spawns a mod-registered custom tile entity at <paramref name="coord"/>.</summary>
        bool TryPlaceCustomTile(TileCoord coord, ResourceId customTileId);

        /// <summary>Overrides walkability and buildability flags on the tile at <paramref name="coord"/>.</summary>
        bool SetTilePassability(TileCoord coord, bool walkable, bool buildable);

        /// <summary>Queries all dynamic world entities within <paramref name="radius"/> of <paramref name="center"/>.</summary>
        IReadOnlyList<IWorldEntity> QueryEntitiesInRadius(Float3 center, float radius);

        /// <summary>Queries all uncarried dropped items within <paramref name="radius"/> of <paramref name="center"/>.</summary>
        IReadOnlyList<IWorldEntity> QueryDroppedItemsInRadius(Float3 center, float radius);

        /// <summary>Queries all animals within <paramref name="radius"/> of <paramref name="center"/>.</summary>
        IReadOnlyList<IWorldEntity> QueryAnimalsInRadius(Float3 center, float radius);

        /// <summary>Queries all enemies within <paramref name="radius"/> of <paramref name="center"/>.</summary>
        IReadOnlyList<IWorldEntity> QueryEnemiesInRadius(Float3 center, float radius);

        /// <summary>Queries all players within <paramref name="radius"/> of <paramref name="center"/>.</summary>
        IReadOnlyList<IPlayer> QueryPlayersInRadius(Float3 center, float radius);

        /// <summary>Vacuums dropped items within <paramref name="radius"/> directly into <paramref name="targetWagon"/>.</summary>
        /// <returns>The number of items collected.</returns>
        int AttractDroppedItemsToWagon(Float3 center, float radius, IWagonInstance targetWagon, int maxItems);

        /// <summary>Applies radial pull velocity to dynamic entities within <paramref name="radius"/> toward <paramref name="targetCenter"/>.</summary>
        /// <returns>The number of entities pulled.</returns>
        int PullEntitiesToward(Float3 targetCenter, float radius, float pullSpeed);

        /// <summary>Spawns a vanilla or mod-registered item entity at <paramref name="worldPosition"/>.</summary>
        IWorldEntity SpawnItem(ResourceId itemId, Float3 worldPosition);

        /// <summary>Launches a vanilla or mod-registered item along a parabolic arc from <paramref name="origin"/> to <paramref name="targetPosition"/>.</summary>
        IWorldEntity EjectItemArc(ResourceId itemId, Float3 origin, Float3 targetPosition);

        /// <summary>Spawns a mod-registered custom entity at <paramref name="worldPosition"/>.</summary>
        IWorldEntity SpawnCustomEntity(ResourceId entityId, Float3 worldPosition);

        /// <summary>Triggers a radial explosion shockwave, optionally harvesting resources and destroying entities.</summary>
        /// <returns>The number of tiles and entities affected.</returns>
        int TriggerExplosion(Float3 center, float radius, bool breakResources, bool damageEntities);

        /// <summary>Plays a mod-supplied audio clip on the Effects bus.</summary>
        AudioPlaybackHandle PlayModSound(ResourceId soundId, float volume);

        /// <summary>Plays a vanilla FMOD sound event at <paramref name="worldPosition"/>.</summary>
        void PlayVanillaSound(string vanillaSoundEventName, Float3 worldPosition);
    }
}
