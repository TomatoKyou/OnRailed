using System;
using System.Collections.Generic;
using System.ComponentModel;

namespace OnRailed.Api.Content
{
    /// <summary>
    /// Internal runtime contract invoked by <see cref="SyncedPropertyBindingScope"/> when binding
    /// <c>DefineSynced&lt;T&gt;</c> calls to native <c>LP&lt;T&gt;</c> replication slots or schema probing.
    /// Not intended for direct implementation by mods.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public interface ISyncedPropertyBinder
    {
        /// <summary>Binds a replicated primitive property key to a concrete runtime handle.</summary>
        ISyncedProperty<T> Bind<T>(string key, T defaultValue) where T : struct;
    }

    /// <summary>
    /// Thread-static ambient scope used by OnRailed to bind <c>DefineSynced&lt;T&gt;</c> calls during
    /// definition schema probing and live entity instantiation.
    /// Not intended for direct use by mods.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class SyncedPropertyBindingScope
    {
        [ThreadStatic]
        private static ISyncedPropertyBinder _activeBinder;

        /// <summary>Pushes a binder onto the current thread for the lifetime of the returned scope.</summary>
        public static IDisposable Enter(ISyncedPropertyBinder binder)
        {
            if (binder == null) throw new ArgumentNullException(nameof(binder));
            ISyncedPropertyBinder previous = _activeBinder;
            _activeBinder = binder;
            return new ScopeGuard(previous);
        }

        internal static ISyncedProperty<T> BindOrThrow<T>(string key, T defaultValue) where T : struct
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                throw new ArgumentException("Synced property key must be non-empty.", nameof(key));
            }
            SyncedPropertySpec.ResolveKind<T>();

            if (_activeBinder != null)
            {
                return _activeBinder.Bind(key.Trim(), defaultValue);
            }

            // Fallback in-memory property if constructed outside a live entity scope (e.g. unit testing)
            return new DetachedSyncedProperty<T>(key.Trim(), defaultValue);
        }

        internal static List<SyncedPropertySpec> ProbeBehaviorSchema(Action factoryInvoke)
        {
            var probe = new SchemaProbeBinder();
            using (Enter(probe))
            {
                try
                {
                    factoryInvoke();
                }
                catch
                {
                    // Do not fail Build() if user behavior constructor inspects live state during schema probe.
                    // Explicit Builder.WithSyncedProperty<T> declarations still remain authoritative.
                }
            }
            return probe.Specs;
        }

        private sealed class ScopeGuard : IDisposable
        {
            private readonly ISyncedPropertyBinder _previous;
            private bool _disposed;

            public ScopeGuard(ISyncedPropertyBinder previous)
            {
                _previous = previous;
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                _activeBinder = _previous;
            }
        }

        private sealed class SchemaProbeBinder : ISyncedPropertyBinder
        {
            private readonly Dictionary<string, SyncedPropertyValueKind> _keys = new Dictionary<string, SyncedPropertyValueKind>(StringComparer.Ordinal);
            public List<SyncedPropertySpec> Specs { get; } = new List<SyncedPropertySpec>();

            public ISyncedProperty<T> Bind<T>(string key, T defaultValue) where T : struct
            {
                var spec = new SyncedPropertySpec(key, SyncedPropertySpec.ResolveKind<T>());
                if (_keys.TryGetValue(spec.Key, out SyncedPropertyValueKind existingKind))
                {
                    if (existingKind != spec.Kind)
                    {
                        throw new InvalidOperationException(
                            "Duplicate synced property key '" + spec.Key + "' declared with conflicting types (" +
                            existingKind + " vs " + spec.Kind + ").");
                    }
                }
                else
                {
                    _keys[spec.Key] = spec.Kind;
                    Specs.Add(spec);
                }
                return new DetachedSyncedProperty<T>(spec.Key, defaultValue);
            }
        }

        private sealed class DetachedSyncedProperty<T> : ISyncedProperty<T> where T : struct
        {
            public string Key { get; }
            public T DefaultValue { get; }
            public T Value { get; set; }

            public DetachedSyncedProperty(string key, T defaultValue)
            {
                Key = key;
                DefaultValue = defaultValue;
                Value = defaultValue;
            }
        }
    }

    /// <summary>
    /// Base class for custom wagon behavior scripts. Inherit this class and override only the hooks you need.
    /// </summary>
    public abstract class WagonBehavior
    {
        /// <summary>
        /// Declares a replicated primitive property backed by Unrailed's native <c>LP&lt;T&gt;</c> slots.
        /// Call from your subclass constructor or field initializers so it is auto-discovered for <c>GameplaySchemaHash</c>.
        /// </summary>
        protected ISyncedProperty<T> DefineSynced<T>(string key, T defaultValue) where T : struct
        {
            return SyncedPropertyBindingScope.BindOrThrow<T>(key, defaultValue);
        }

        /// <summary>Called when the wagon is attached to a train formation.</summary>
        public virtual void OnAttached(IWagonInstance self, ITrain train) { }

        /// <summary>Called every simulation tick (~60 Hz) while the wagon is active.</summary>
        public virtual void OnTick(IWagonInstance self, IWorldContext world, GameTick tick) { }

        /// <summary>Returns whether the player may perform the dash/interact action on this wagon.</summary>
        public virtual bool CanPlayerInteract(IWagonInstance self, IPlayer player, IItemStack handItem) => false;

        /// <summary>Called when a player performs the interact action on this wagon.</summary>
        public virtual void OnPlayerInteract(IWagonInstance self, IPlayer player, IItemStack handItem) { }

        /// <summary>Returns whether this wagon accepts incoming items of type <paramref name="itemId"/>.</summary>
        public virtual bool CanAcceptItem(IWagonInstance self, ResourceId itemId) => false;

        /// <summary>Called after an item has been stored on this wagon.</summary>
        public virtual void OnItemStored(IWagonInstance self, ResourceId itemId) { }

        /// <summary>Called after an item has been removed/extracted from this wagon.</summary>
        public virtual void OnItemExtracted(IWagonInstance self, ResourceId itemId) { }

        /// <summary>Called whenever the wagon's 1-indexed upgrade level changes.</summary>
        public virtual void OnLevelChanged(IWagonInstance self, int newLevel) { }

        /// <summary>Called during the 3D render pass to draw extra submeshes or animated parts.</summary>
        public virtual void OnRenderParts(IWagonInstance self, IModelRenderer renderer) { }

        /// <summary>Called when the wagon is destroyed or removed from the world.</summary>
        public virtual void OnRemoved(IWagonInstance self) { }
    }

    /// <summary>
    /// Base class for custom locomotive engine behavior scripts.
    /// </summary>
    public abstract class LocomotiveBehavior
    {
        /// <summary>Declares a replicated primitive property backed by Unrailed's native <c>LP&lt;T&gt;</c> slots.</summary>
        protected ISyncedProperty<T> DefineSynced<T>(string key, T defaultValue) where T : struct
        {
            return SyncedPropertyBindingScope.BindOrThrow<T>(key, defaultValue);
        }

        /// <summary>Called every simulation tick (~60 Hz) while the locomotive is active.</summary>
        public virtual void OnTick(ILocomotiveInstance self, IWorldContext world, GameTick tick) { }

        /// <summary>Called when the train departs a station and begins moving.</summary>
        public virtual void OnStartMoving(ILocomotiveInstance self) { }

        /// <summary>Called when the train stops at a station.</summary>
        public virtual void OnStopMoving(ILocomotiveInstance self) { }

        /// <summary>Called during the 3D render pass to draw extra locomotive parts.</summary>
        public virtual void OnRenderParts(ILocomotiveInstance self, IModelRenderer renderer) { }
    }

    /// <summary>
    /// Base class for custom item behavior scripts.
    /// </summary>
    public abstract class ItemBehavior
    {
        /// <summary>Declares a replicated primitive property backed by Unrailed's native <c>LP&lt;T&gt;</c> slots.</summary>
        protected ISyncedProperty<T> DefineSynced<T>(string key, T defaultValue) where T : struct
        {
            return SyncedPropertyBindingScope.BindOrThrow<T>(key, defaultValue);
        }

        /// <summary>Called each simulation tick while the item entity exists in the world.</summary>
        public virtual void OnTick(IWorldEntity self, IWorldContext world, GameTick tick) { }

        /// <summary>Called when a player picks up this item.</summary>
        public virtual void OnPickedUp(IWorldEntity self, IPlayer player) { }

        /// <summary>Called when a player drops this item into the world.</summary>
        public virtual void OnDropped(IWorldEntity self, Float3 worldPosition) { }

        /// <summary>Called when a player uses this item.</summary>
        public virtual void OnUsed(IWorldEntity self, IPlayer player, IWorldContext world) { }
    }

    /// <summary>
    /// Base class for custom dynamic entity (animal/enemy/prop) behavior scripts.
    /// </summary>
    public abstract class EntityBehavior
    {
        /// <summary>Declares a replicated primitive property backed by Unrailed's native <c>LP&lt;T&gt;</c> slots.</summary>
        protected ISyncedProperty<T> DefineSynced<T>(string key, T defaultValue) where T : struct
        {
            return SyncedPropertyBindingScope.BindOrThrow<T>(key, defaultValue);
        }

        /// <summary>Called once after the entity is spawned into the world.</summary>
        public virtual void OnSpawned(IWorldEntity self, IWorldContext world) { }

        /// <summary>Called each simulation tick while the entity is alive.</summary>
        public virtual void OnTick(IWorldEntity self, IWorldContext world, GameTick tick) { }

        /// <summary>Called when a player interacts with or strikes this entity.</summary>
        public virtual void OnInteracted(IWorldEntity self, IPlayer player, IWorldContext world) { }

        /// <summary>Called when the entity is defeated or destroyed.</summary>
        public virtual void OnDefeated(IWorldEntity self, IWorldContext world) { }
    }

    /// <summary>
    /// Base class for custom world tile behavior scripts.
    /// </summary>
    public abstract class TileBehavior
    {
        /// <summary>Declares a replicated primitive property backed by Unrailed's native <c>LP&lt;T&gt;</c> slots.</summary>
        protected ISyncedProperty<T> DefineSynced<T>(string key, T defaultValue) where T : struct
        {
            return SyncedPropertyBindingScope.BindOrThrow<T>(key, defaultValue);
        }

        /// <summary>Called each simulation tick while the tile entity is active.</summary>
        public virtual void OnTick(IWorldEntity self, IWorldContext world, GameTick tick) { }
    }

    /// <summary>
    /// Base class for custom biome generation hooks.
    /// </summary>
    public abstract class BiomeBehavior
    {
        /// <summary>Called when a map chunk is generated for this biome.</summary>
        public virtual void OnChunkGenerated(IWorldContext world, int width, int height, bool isShopChunk) { }
    }

    /// <summary>
    /// Base class for custom game mode rule hooks.
    /// </summary>
    public abstract class GameModeBehavior
    {
        /// <summary>Called on each simulation tick while the game mode is active.</summary>
        public virtual void OnTick(IWorldContext world, GameTick tick) { }

        /// <summary>Called when the train reaches a station.</summary>
        public virtual void OnStationReached(IWorldContext world, float distance) { }

        /// <summary>Return <c>true</c> to cancel an impending game-over state.</summary>
        public virtual bool ShouldPreventGameOver(ITrain train, IWorldContext world) => false;
    }
}
