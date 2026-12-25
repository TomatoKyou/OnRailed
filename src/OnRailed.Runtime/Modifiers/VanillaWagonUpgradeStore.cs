using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using OnRailed.Api;
using OnRailed.Api.Content;
using OnRailed.Api.Events;
using OnRailed.Api.Modifiers;

namespace OnRailed.Runtime.Modifiers
{
    public sealed class RegisteredUpgradeTier
    {
        public string OwnerModId { get; }
        public ResourceId WagonId { get; }
        public int Level { get; }
        public UpgradeTierDefinition Definition { get; }

        public RegisteredUpgradeTier(string ownerModId, ResourceId wagonId, int level, UpgradeTierDefinition definition)
        {
            OwnerModId = ownerModId;
            WagonId = wagonId;
            Level = level;
            Definition = definition;
        }
    }

    public sealed class RegisteredShopOfferModifier
    {
        public string OwnerModId { get; }
        public EventPriority Priority { get; }
        public long Sequence { get; }
        public ShopOfferModifier Modifier { get; }

        public RegisteredShopOfferModifier(string ownerModId, EventPriority priority, long sequence, ShopOfferModifier modifier)
        {
            OwnerModId = ownerModId;
            Priority = priority;
            Sequence = sequence;
            Modifier = modifier;
        }
    }

    /// <summary>
    /// Thread-safe store managing extended Lv.4+ wagon upgrade tiers and station shop offer modifiers (Design Section 5.4.2).
    /// </summary>
    public sealed class VanillaWagonUpgradeStore
    {
        public const int MinExtendedLevel = 4;
        public const int MaxExtendedLevel = 32;

        private readonly object _sync = new object();
        private readonly IModLogger _logger;
        private readonly Dictionary<TierKey, RegisteredUpgradeTier> _tiers = new Dictionary<TierKey, RegisteredUpgradeTier>();
        private readonly Dictionary<ResourceId, int> _maxLevelByWagon = new Dictionary<ResourceId, int>();
        private readonly List<RegisteredShopOfferModifier> _shopModifiers = new List<RegisteredShopOfferModifier>();
        private IReadOnlyList<RegisteredUpgradeTier> _frozenTiers;
        private IReadOnlyList<RegisteredShopOfferModifier> _frozenShopModifiers;
        private long _nextSequence;
        private volatile bool _isFrozen;

        public bool IsFrozen => _isFrozen;

        public VanillaWagonUpgradeStore(IModLogger logger = null)
        {
            _logger = logger;
        }

        public IReadOnlyList<RegisteredUpgradeTier> Tiers
        {
            get
            {
                if (_isFrozen && _frozenTiers != null) return _frozenTiers;
                lock (_sync)
                {
                    return new ReadOnlyCollection<RegisteredUpgradeTier>(SortedTiersUnsafe());
                }
            }
        }

        public IReadOnlyList<RegisteredShopOfferModifier> ShopModifiers
        {
            get
            {
                if (_isFrozen && _frozenShopModifiers != null) return _frozenShopModifiers;
                lock (_sync)
                {
                    return new ReadOnlyCollection<RegisteredShopOfferModifier>(SortedShopModifiersUnsafe());
                }
            }
        }

        public IVanillaWagonUpgradeRegistry CreateScopedRegistry(string modId, ModEnvironment modEnv)
        {
            if (string.IsNullOrWhiteSpace(modId))
                throw new ArgumentException("modId must be non-empty.", nameof(modId));
            return new ScopedUpgradeRegistry(this, modId, modEnv);
        }

        public void RegisterTier(
            string ownerModId,
            ModEnvironment modEnv,
            ResourceId targetWagonId,
            int level,
            UpgradeTierDefinition tierDefinition)
        {
            if (string.IsNullOrWhiteSpace(ownerModId))
                throw new ArgumentException("ownerModId must be non-empty.", nameof(ownerModId));
            if (modEnv != ModEnvironment.Both)
                throw new InvalidOperationException(
                    "Upgrades: Mod '" + ownerModId + "' (environment: \"" + modEnv + "\") cannot register upgrade tiers; environment must be \"both\".");
            if (!targetWagonId.IsValid)
                throw new ArgumentException("Target wagon ResourceId must be valid.", nameof(targetWagonId));
            if (level < MinExtendedLevel || level > MaxExtendedLevel)
                throw new ArgumentOutOfRangeException(
                    nameof(level),
                    "Extended upgrade tier level must be in range [" + MinExtendedLevel + ", " + MaxExtendedLevel + "] (1-indexed).");
            if (tierDefinition == null)
                throw new ArgumentNullException(nameof(tierDefinition));

            ResourceId normalized = VanillaContentIds.NormalizeWagonId(targetWagonId);
            var key = new TierKey(normalized, level);

            lock (_sync)
            {
                if (_isFrozen)
                    throw new InvalidOperationException("Upgrades registry is frozen; RegisterTier is only permitted during OnInitialize.");
                if (_tiers.TryGetValue(key, out RegisteredUpgradeTier existing))
                    throw new InvalidOperationException(
                        "Upgrades: Duplicate tier registration for '" + normalized + "' Lv." + level +
                        " (already registered by '" + existing.OwnerModId + "').");

                _tiers[key] = new RegisteredUpgradeTier(ownerModId, normalized, level, tierDefinition);
                if (!_maxLevelByWagon.TryGetValue(normalized, out int curMax) || level > curMax)
                {
                    _maxLevelByWagon[normalized] = level;
                }
            }
        }

        public void RegisterShopOfferModifier(
            string ownerModId,
            ModEnvironment modEnv,
            ShopOfferModifier modifier,
            EventPriority priority)
        {
            if (string.IsNullOrWhiteSpace(ownerModId))
                throw new ArgumentException("ownerModId must be non-empty.", nameof(ownerModId));
            if (modEnv != ModEnvironment.Both && modEnv != ModEnvironment.Host)
                throw new InvalidOperationException(
                    "Upgrades: Mod '" + ownerModId + "' (environment: \"" + modEnv + "\") cannot register shop offer modifiers.");
            if (modifier == null)
                throw new ArgumentNullException(nameof(modifier));
            if (!Enum.IsDefined(typeof(EventPriority), priority) || priority == EventPriority.Monitor)
                throw new ArgumentOutOfRangeException(nameof(priority), "ShopOfferModifier priority must be valid and cannot be Monitor.");

            lock (_sync)
            {
                if (_isFrozen)
                    throw new InvalidOperationException("Upgrades registry is frozen; RegisterShopOfferModifier is only permitted during OnInitialize.");
                _shopModifiers.Add(new RegisteredShopOfferModifier(ownerModId, priority, ++_nextSequence, modifier));
            }
        }

        public bool TryGetTier(ResourceId targetWagonId, int level, out UpgradeTierDefinition tierDefinition)
        {
            tierDefinition = null;
            if (!targetWagonId.IsValid || level < MinExtendedLevel) return false;
            ResourceId norm = VanillaContentIds.NormalizeWagonId(targetWagonId);
            lock (_sync)
            {
                if (_tiers.TryGetValue(new TierKey(norm, level), out RegisteredUpgradeTier reg))
                {
                    tierDefinition = reg.Definition;
                    return true;
                }
            }
            return false;
        }

        public int GetMaxRegisteredLevel(ResourceId targetWagonId)
        {
            if (!targetWagonId.IsValid) return 0;
            ResourceId norm = VanillaContentIds.NormalizeWagonId(targetWagonId);
            lock (_sync)
            {
                return _maxLevelByWagon.TryGetValue(norm, out int maxLvl) ? maxLvl : 0;
            }
        }

        public void CollectCumulativeTierModifiers(ResourceId wagonId, int currentLevelOneIndexed, List<WagonStatModifierSpec> output)
        {
            if (output == null || currentLevelOneIndexed < MinExtendedLevel) return;
            ResourceId norm = VanillaContentIds.NormalizeWagonId(wagonId);
            lock (_sync)
            {
                for (int lvl = MinExtendedLevel; lvl <= currentLevelOneIndexed; lvl++)
                {
                    if (_tiers.TryGetValue(new TierKey(norm, lvl), out RegisteredUpgradeTier reg))
                    {
                        IReadOnlyList<WagonStatModifierSpec> mods = reg.Definition.StatModifiers;
                        for (int i = 0; i < mods.Count; i++)
                        {
                            output.Add(mods[i]);
                        }
                    }
                }
            }
        }

        public void CollectCumulativeSubmeshes(ResourceId wagonId, int currentLevelOneIndexed, List<SubmeshAttachmentSpec> output)
        {
            if (output == null || currentLevelOneIndexed < MinExtendedLevel) return;
            ResourceId norm = VanillaContentIds.NormalizeWagonId(wagonId);
            lock (_sync)
            {
                for (int lvl = MinExtendedLevel; lvl <= currentLevelOneIndexed; lvl++)
                {
                    if (_tiers.TryGetValue(new TierKey(norm, lvl), out RegisteredUpgradeTier reg))
                    {
                        IReadOnlyList<SubmeshAttachmentSpec> subs = reg.Definition.Submeshes;
                        for (int i = 0; i < subs.Count; i++)
                        {
                            output.Add(subs[i]);
                        }
                    }
                }
            }
        }

        public void UnregisterAllForMod(string modId)
        {
            if (string.IsNullOrEmpty(modId)) return;
            lock (_sync)
            {
                if (_isFrozen) return;

                var toRemove = new List<TierKey>();
                foreach (KeyValuePair<TierKey, RegisteredUpgradeTier> kvp in _tiers)
                {
                    if (string.Equals(kvp.Value.OwnerModId, modId, StringComparison.Ordinal))
                    {
                        toRemove.Add(kvp.Key);
                    }
                }
                for (int i = 0; i < toRemove.Count; i++)
                {
                    _tiers.Remove(toRemove[i]);
                }

                _maxLevelByWagon.Clear();
                foreach (KeyValuePair<TierKey, RegisteredUpgradeTier> kvp in _tiers)
                {
                    if (!_maxLevelByWagon.TryGetValue(kvp.Key.WagonId, out int cur) || kvp.Key.Level > cur)
                    {
                        _maxLevelByWagon[kvp.Key.WagonId] = kvp.Key.Level;
                    }
                }

                _shopModifiers.RemoveAll(m => string.Equals(m.OwnerModId, modId, StringComparison.Ordinal));
            }
        }

        public void Freeze()
        {
            lock (_sync)
            {
                if (_isFrozen) return;
                List<RegisteredUpgradeTier> sortedTiers = SortedTiersUnsafe();
                List<RegisteredShopOfferModifier> sortedShop = SortedShopModifiersUnsafe();
                _frozenTiers = new ReadOnlyCollection<RegisteredUpgradeTier>(sortedTiers);
                _frozenShopModifiers = new ReadOnlyCollection<RegisteredShopOfferModifier>(sortedShop);
                _isFrozen = true;
                _logger?.Info("Upgrades frozen (tiers=" + sortedTiers.Count + ", shopModifiers=" + sortedShop.Count + ").");
            }
        }

        public void InvokeCollectCandidates(IShopCandidateContext context)
        {
            if (context == null) return;
            IReadOnlyList<RegisteredShopOfferModifier> mods = ShopModifiers;
            for (int i = 0; i < mods.Count; i++)
            {
                try
                {
                    mods[i].Modifier.OnCollectCandidates(context);
                }
                catch (Exception ex)
                {
                    _logger?.Error("ShopOfferModifier.OnCollectCandidates failed for mod '" + mods[i].OwnerModId + "'.", ex);
                }
            }
        }

        public void InvokeOffersGenerated(IShopGeneratedContext context)
        {
            if (context == null) return;
            IReadOnlyList<RegisteredShopOfferModifier> mods = ShopModifiers;
            for (int i = 0; i < mods.Count; i++)
            {
                try
                {
                    mods[i].Modifier.OnOffersGenerated(context);
                }
                catch (Exception ex)
                {
                    _logger?.Error("ShopOfferModifier.OnOffersGenerated failed for mod '" + mods[i].OwnerModId + "'.", ex);
                }
            }
        }

        private List<RegisteredUpgradeTier> SortedTiersUnsafe()
        {
            var copy = new List<RegisteredUpgradeTier>(_tiers.Values);
            copy.Sort((a, b) =>
            {
                int w = a.WagonId.CompareTo(b.WagonId);
                return w != 0 ? w : a.Level.CompareTo(b.Level);
            });
            return copy;
        }

        private List<RegisteredShopOfferModifier> SortedShopModifiersUnsafe()
        {
            var copy = new List<RegisteredShopOfferModifier>(_shopModifiers);
            copy.Sort((a, b) =>
            {
                int p = ((int)a.Priority).CompareTo((int)b.Priority);
                if (p != 0) return p;
                int m = string.CompareOrdinal(a.OwnerModId, b.OwnerModId);
                return m != 0 ? m : a.Sequence.CompareTo(b.Sequence);
            });
            return copy;
        }

        private readonly struct TierKey : IEquatable<TierKey>
        {
            public ResourceId WagonId { get; }
            public int Level { get; }

            public TierKey(ResourceId wagonId, int level)
            {
                WagonId = wagonId;
                Level = level;
            }

            public bool Equals(TierKey other) => WagonId == other.WagonId && Level == other.Level;
            public override bool Equals(object obj) => obj is TierKey other && Equals(other);
            public override int GetHashCode() => (WagonId.GetHashCode() * 397) ^ Level;
        }

        private sealed class ScopedUpgradeRegistry : IVanillaWagonUpgradeRegistry
        {
            private readonly VanillaWagonUpgradeStore _store;
            private readonly string _modId;
            private readonly ModEnvironment _modEnv;

            public bool IsFrozen => _store.IsFrozen;

            public ScopedUpgradeRegistry(VanillaWagonUpgradeStore store, string modId, ModEnvironment modEnv)
            {
                _store = store;
                _modId = modId;
                _modEnv = modEnv;
            }

            public void RegisterTier(ResourceId targetWagonId, int level, UpgradeTierDefinition tierDefinition)
                => _store.RegisterTier(_modId, _modEnv, targetWagonId, level, tierDefinition);

            public bool TryGetTier(ResourceId targetWagonId, int level, out UpgradeTierDefinition tierDefinition)
                => _store.TryGetTier(targetWagonId, level, out tierDefinition);

            public int GetMaxRegisteredLevel(ResourceId targetWagonId)
                => _store.GetMaxRegisteredLevel(targetWagonId);

            public void RegisterShopOfferModifier(ShopOfferModifier modifier)
                => _store.RegisterShopOfferModifier(_modId, _modEnv, modifier, EventPriority.Normal);

            public void RegisterShopOfferModifier(ShopOfferModifier modifier, EventPriority priority)
                => _store.RegisterShopOfferModifier(_modId, _modEnv, modifier, priority);
        }
    }
}
