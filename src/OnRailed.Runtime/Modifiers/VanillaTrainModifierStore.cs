using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using OnRailed.Api;
using OnRailed.Api.Content;
using OnRailed.Api.Events;
using OnRailed.Api.Modifiers;

namespace OnRailed.Runtime.Modifiers
{
    public sealed class LocomotiveModifierRule
    {
        public string OwnerModId { get; }
        public ResourceId TargetId { get; }
        public LocomotiveStat Stat { get; }
        public ModifierOp Operation { get; }
        public float Value { get; }
        public EventPriority Priority { get; }
        public long Sequence { get; }

        public LocomotiveModifierRule(
            string ownerModId,
            ResourceId targetId,
            LocomotiveStat stat,
            ModifierOp operation,
            float value,
            EventPriority priority,
            long sequence)
        {
            OwnerModId = ownerModId;
            TargetId = targetId;
            Stat = stat;
            Operation = operation;
            Value = value;
            Priority = priority;
            Sequence = sequence;
        }
    }

    public sealed class WagonModifierRule
    {
        public string OwnerModId { get; }
        public ResourceId TargetId { get; }
        public int? OnlyAtLevel { get; }
        public WagonStat Stat { get; }
        public ModifierOp Operation { get; }
        public float Value { get; }
        public EventPriority Priority { get; }
        public long Sequence { get; }

        public WagonModifierRule(
            string ownerModId,
            ResourceId targetId,
            int? onlyAtLevel,
            WagonStat stat,
            ModifierOp operation,
            float value,
            EventPriority priority,
            long sequence)
        {
            OwnerModId = ownerModId;
            TargetId = targetId;
            OnlyAtLevel = onlyAtLevel;
            Stat = stat;
            Operation = operation;
            Value = value;
            Priority = priority;
            Sequence = sequence;
        }
    }

    public sealed class RuntimeModifierEntry
    {
        public long HandleId { get; }
        public int StatKey { get; }
        public ModifierOp Operation { get; }
        public float Value { get; }
        public float RemainingSeconds { get; set; }
        public bool IsPersistent { get; }

        public RuntimeModifierEntry(long handleId, int statKey, ModifierOp operation, float value, float remainingSeconds, bool isPersistent)
        {
            HandleId = handleId;
            StatKey = statKey;
            Operation = operation;
            Value = value;
            RemainingSeconds = remainingSeconds;
            IsPersistent = isPersistent;
        }
    }

    public sealed class StartingTrainModifierEntry
    {
        public string OwnerModId { get; }
        public StartingTrainModifier Modifier { get; }
        public EventPriority Priority { get; }
        public long Sequence { get; }

        public StartingTrainModifierEntry(string ownerModId, StartingTrainModifier modifier, EventPriority priority, long sequence)
        {
            OwnerModId = ownerModId;
            Modifier = modifier;
            Priority = priority;
            Sequence = sequence;
        }
    }

    /// <summary>
    /// Thread-safe store and deterministic 5-stage synthesis pipeline for static vanilla/custom
    /// locomotive and wagon parameter modifiers (Design Section 5.4.1).
    /// </summary>
    public sealed class VanillaTrainModifierStore
    {
        private readonly object _sync = new object();
        private readonly IModLogger _logger;
        private readonly List<LocomotiveModifierRule> _locoRules = new List<LocomotiveModifierRule>();
        private readonly List<WagonModifierRule> _wagonRules = new List<WagonModifierRule>();
        private readonly List<StartingTrainModifierEntry> _startingTrainModifiers = new List<StartingTrainModifierEntry>();
        private readonly HashSet<string> _loggedOverrideConflicts = new HashSet<string>(StringComparer.Ordinal);
        private IReadOnlyList<LocomotiveModifierRule> _frozenLocoRules;
        private IReadOnlyList<WagonModifierRule> _frozenWagonRules;
        private IReadOnlyList<StartingTrainModifierEntry> _frozenStartingTrainModifiers;
        private long _nextSequence;
        private volatile bool _isFrozen;

        public bool IsFrozen => _isFrozen;

        public VanillaTrainModifierStore(IModLogger logger = null)
        {
            _logger = logger;
        }

        public IReadOnlyList<LocomotiveModifierRule> LocomotiveRules
        {
            get
            {
                if (_isFrozen && _frozenLocoRules != null) return _frozenLocoRules;
                lock (_sync)
                {
                    return new ReadOnlyCollection<LocomotiveModifierRule>(SortedLocoRulesUnsafe());
                }
            }
        }

        public IReadOnlyList<WagonModifierRule> WagonRules
        {
            get
            {
                if (_isFrozen && _frozenWagonRules != null) return _frozenWagonRules;
                lock (_sync)
                {
                    return new ReadOnlyCollection<WagonModifierRule>(SortedWagonRulesUnsafe());
                }
            }
        }

        public IReadOnlyList<StartingTrainModifierEntry> StartingTrainModifiers
        {
            get
            {
                if (_isFrozen && _frozenStartingTrainModifiers != null) return _frozenStartingTrainModifiers;
                lock (_sync)
                {
                    return new ReadOnlyCollection<StartingTrainModifierEntry>(SortedStartingTrainModifiersUnsafe());
                }
            }
        }

        public IVanillaTrainModifierRegistry CreateScopedRegistry(string modId, ModEnvironment modEnv)
        {
            if (string.IsNullOrWhiteSpace(modId))
                throw new ArgumentException("modId must be non-empty.", nameof(modId));
            return new ScopedModifierRegistry(this, modId, modEnv);
        }

        public void RegisterLocomotiveModifier(
            string ownerModId,
            ModEnvironment modEnv,
            ResourceId targetLocomotiveId,
            LocomotiveStat stat,
            ModifierOp operation,
            float value,
            EventPriority priority)
        {
            ValidateCommonRegistration(ownerModId, modEnv, targetLocomotiveId, operation, value, priority);
            if (!Enum.IsDefined(typeof(LocomotiveStat), stat))
                throw new ArgumentOutOfRangeException(nameof(stat), "Invalid LocomotiveStat.");

            lock (_sync)
            {
                EnsureNotFrozen();
                var rule = new LocomotiveModifierRule(ownerModId, targetLocomotiveId, stat, operation, value, priority, ++_nextSequence);
                _locoRules.Add(rule);
            }
        }

        public void RegisterWagonModifier(
            string ownerModId,
            ModEnvironment modEnv,
            ResourceId targetWagonId,
            int? onlyAtLevel,
            WagonStat stat,
            ModifierOp operation,
            float value,
            EventPriority priority)
        {
            ResourceId normalized = VanillaContentIds.NormalizeWagonId(targetWagonId);
            ValidateCommonRegistration(ownerModId, modEnv, normalized, operation, value, priority);
            if (!Enum.IsDefined(typeof(WagonStat), stat))
                throw new ArgumentOutOfRangeException(nameof(stat), "Invalid WagonStat.");
            if (onlyAtLevel.HasValue && onlyAtLevel.Value < 1)
                throw new ArgumentOutOfRangeException(nameof(onlyAtLevel), "Wagon level must be >= 1 (1-indexed).");

            lock (_sync)
            {
                EnsureNotFrozen();
                var rule = new WagonModifierRule(ownerModId, normalized, onlyAtLevel, stat, operation, value, priority, ++_nextSequence);
                _wagonRules.Add(rule);
            }
        }

        public void RegisterStartingTrainModifier(
            string ownerModId,
            ModEnvironment modEnv,
            StartingTrainModifier modifier,
            EventPriority priority)
        {
            if (string.IsNullOrWhiteSpace(ownerModId))
                throw new ArgumentException("ownerModId must be non-empty.", nameof(ownerModId));
            if (modEnv != ModEnvironment.Both)
                throw new InvalidOperationException("StartingTrainModifier registrations require ModEnvironment.Both (gameplay-affecting).");
            if (modifier == null)
                throw new ArgumentNullException(nameof(modifier));
            if (!Enum.IsDefined(typeof(EventPriority), priority) || priority == EventPriority.Monitor)
                throw new ArgumentOutOfRangeException(nameof(priority), "Priority must be a valid mutating EventPriority (Monitor is not allowed).");

            lock (_sync)
            {
                EnsureNotFrozen();
                _startingTrainModifiers.Add(new StartingTrainModifierEntry(ownerModId, modifier, priority, ++_nextSequence));
            }
        }

        public void UnregisterAllForMod(string modId)
        {
            if (string.IsNullOrEmpty(modId)) return;
            lock (_sync)
            {
                if (_isFrozen) return;
                _locoRules.RemoveAll(r => string.Equals(r.OwnerModId, modId, StringComparison.Ordinal));
                _wagonRules.RemoveAll(r => string.Equals(r.OwnerModId, modId, StringComparison.Ordinal));
                _startingTrainModifiers.RemoveAll(r => string.Equals(r.OwnerModId, modId, StringComparison.Ordinal));
            }
        }

        public void Freeze()
        {
            lock (_sync)
            {
                if (_isFrozen) return;
                List<LocomotiveModifierRule> sortedLoco = SortedLocoRulesUnsafe();
                List<WagonModifierRule> sortedWagon = SortedWagonRulesUnsafe();
                List<StartingTrainModifierEntry> sortedStart = SortedStartingTrainModifiersUnsafe();
                _frozenLocoRules = new ReadOnlyCollection<LocomotiveModifierRule>(sortedLoco);
                _frozenWagonRules = new ReadOnlyCollection<WagonModifierRule>(sortedWagon);
                _frozenStartingTrainModifiers = new ReadOnlyCollection<StartingTrainModifierEntry>(sortedStart);
                _isFrozen = true;
                _logger?.Info(
                    "Modifiers frozen (locomotiveRules=" + sortedLoco.Count +
                    ", wagonRules=" + sortedWagon.Count +
                    ", startingTrainModifiers=" + sortedStart.Count + ").");
            }
        }

        public bool HasAnyLocomotiveModifier(ResourceId targetId, LocomotiveStat stat)
        {
            IReadOnlyList<LocomotiveModifierRule> rules = LocomotiveRules;
            for (int i = 0; i < rules.Count; i++)
            {
                LocomotiveModifierRule r = rules[i];
                if (r.Stat == stat && (r.TargetId == VanillaContentIds.AnyLocomotive || r.TargetId == targetId))
                    return true;
            }
            return false;
        }

        public bool HasAnyWagonModifier(ResourceId targetId, WagonStat stat)
        {
            ResourceId norm = VanillaContentIds.NormalizeWagonId(targetId);
            IReadOnlyList<WagonModifierRule> rules = WagonRules;
            for (int i = 0; i < rules.Count; i++)
            {
                WagonModifierRule r = rules[i];
                if (r.Stat == stat && (r.TargetId == VanillaContentIds.AnyWagon || r.TargetId == norm))
                    return true;
            }
            return false;
        }

        public float EvaluateLocomotiveStat(
            ResourceId targetId,
            LocomotiveStat stat,
            float vanillaBase,
            IReadOnlyList<RuntimeModifierEntry> runtimeModifiers = null)
        {
            GetLocomotiveBounds(stat, out float minAllowed, out float maxAllowed);
            var overrides = new List<OverrideCandidate>();
            double flatAdd = 0.0;
            double percentAdd = 0.0;
            double multiply = 1.0;
            float clampUpper = maxAllowed;

            IReadOnlyList<LocomotiveModifierRule> rules = LocomotiveRules;
            for (int i = 0; i < rules.Count; i++)
            {
                LocomotiveModifierRule r = rules[i];
                if (r.Stat != stat) continue;
                if (r.TargetId != VanillaContentIds.AnyLocomotive && r.TargetId != targetId) continue;

                Accumulate(r.Operation, r.Value, 2, r.Priority, r.OwnerModId, r.Sequence, overrides, ref flatAdd, ref percentAdd, ref multiply, ref clampUpper, minAllowed);
            }

            if (runtimeModifiers != null)
            {
                for (int i = 0; i < runtimeModifiers.Count; i++)
                {
                    RuntimeModifierEntry rm = runtimeModifiers[i];
                    if (rm.StatKey != (int)stat) continue;
                    // Runtime temporary/persistent BaseOverride beats tier/static rules; latest HandleId wins ties
                    Accumulate(rm.Operation, rm.Value, 0, EventPriority.Highest, "runtime", -rm.HandleId, overrides, ref flatAdd, ref percentAdd, ref multiply, ref clampUpper, minAllowed);
                }
            }

            return Synthesize("loco:" + targetId + ":" + stat, vanillaBase, overrides, flatAdd, percentAdd, multiply, minAllowed, clampUpper);
        }

        public float EvaluateWagonStat(
            ResourceId targetId,
            int currentLevelOneIndexed,
            WagonStat stat,
            float vanillaBase,
            IReadOnlyList<WagonStatModifierSpec> tierAndModuleModifiers = null,
            IReadOnlyList<RuntimeModifierEntry> runtimeModifiers = null)
        {
            ResourceId norm = VanillaContentIds.NormalizeWagonId(targetId);
            GetWagonBounds(stat, out float minAllowed, out float maxAllowed);
            var overrides = new List<OverrideCandidate>();
            double flatAdd = 0.0;
            double percentAdd = 0.0;
            double multiply = 1.0;
            float clampUpper = maxAllowed;

            IReadOnlyList<WagonModifierRule> rules = WagonRules;
            for (int i = 0; i < rules.Count; i++)
            {
                WagonModifierRule r = rules[i];
                if (r.Stat != stat) continue;
                if (r.TargetId != VanillaContentIds.AnyWagon && r.TargetId != norm) continue;
                if (r.OnlyAtLevel.HasValue && r.OnlyAtLevel.Value != currentLevelOneIndexed) continue;

                Accumulate(r.Operation, r.Value, 2, r.Priority, r.OwnerModId, r.Sequence, overrides, ref flatAdd, ref percentAdd, ref multiply, ref clampUpper, minAllowed);
            }

            if (tierAndModuleModifiers != null)
            {
                for (int i = 0; i < tierAndModuleModifiers.Count; i++)
                {
                    WagonStatModifierSpec spec = tierAndModuleModifiers[i];
                    if (spec.Stat != stat) continue;
                    // Cumulative tiers (Lv.4, Lv.5...) and later attached modules beat static rules; higher index wins (-i)
                    Accumulate(spec.Operation, spec.Value, 1, EventPriority.High, "tier_or_module", -i, overrides, ref flatAdd, ref percentAdd, ref multiply, ref clampUpper, minAllowed);
                }
            }

            if (runtimeModifiers != null)
            {
                for (int i = 0; i < runtimeModifiers.Count; i++)
                {
                    RuntimeModifierEntry rm = runtimeModifiers[i];
                    if (rm.StatKey != (int)stat) continue;
                    // Runtime temporary/persistent BaseOverride beats tier/static rules; latest HandleId wins ties
                    Accumulate(rm.Operation, rm.Value, 0, EventPriority.Highest, "runtime", -rm.HandleId, overrides, ref flatAdd, ref percentAdd, ref multiply, ref clampUpper, minAllowed);
                }
            }

            return Synthesize("wagon:" + norm + ":" + stat, vanillaBase, overrides, flatAdd, percentAdd, multiply, minAllowed, clampUpper);
        }

        private float Synthesize(
            string conflictKey,
            float vanillaBase,
            List<OverrideCandidate> overrides,
            double flatAdd,
            double percentAdd,
            double multiply,
            float minAllowed,
            float maxAllowed)
        {
            double value = (float.IsNaN(vanillaBase) || float.IsInfinity(vanillaBase)) ? minAllowed : vanillaBase;

            // Stage 1: BaseOverride (SourceTier: runtime=0 < tier_or_module=1 < static=2; then EventPriority ascending, OwnerModId Ordinal, Sequence)
            if (overrides.Count > 0)
            {
                overrides.Sort((a, b) =>
                {
                    int st = a.SourceTier.CompareTo(b.SourceTier);
                    if (st != 0) return st;
                    int p = ((int)a.Priority).CompareTo((int)b.Priority);
                    if (p != 0) return p;
                    int m = string.CompareOrdinal(a.OwnerModId, b.OwnerModId);
                    return m != 0 ? m : a.Sequence.CompareTo(b.Sequence);
                });

                if (overrides.Count > 1)
                {
                    bool shouldLog;
                    lock (_loggedOverrideConflicts)
                    {
                        shouldLog = _loggedOverrideConflicts.Add(conflictKey);
                    }
                    if (shouldLog)
                    {
                        _logger?.Warn(
                            "Modifiers: Multiple BaseOverride rules collided for '" + conflictKey +
                            "'; deterministically selected '" + overrides[0].OwnerModId + "' (priority=" +
                            overrides[0].Priority + ", value=" + overrides[0].Value + ").");
                    }
                }

                value = overrides[0].Value;
            }

            // Stage 2: FlatAdd
            value += flatAdd;

            // Stage 3: PercentAdd
            double pctFactor = Math.Max(0.0, 1.0 + percentAdd);
            value *= pctFactor;

            // Stage 4: Multiply
            value *= multiply;

            // Stage 5: Clamp & sanitize
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                value = maxAllowed;
            }

            if (value < minAllowed) value = minAllowed;
            if (value > maxAllowed) value = maxAllowed;
            return (float)value;
        }

        private static void Accumulate(
            ModifierOp op,
            float value,
            byte sourceTier,
            EventPriority priority,
            string ownerModId,
            long sequence,
            List<OverrideCandidate> overrides,
            ref double flatAdd,
            ref double percentAdd,
            ref double multiply,
            ref float clampUpper,
            float minAllowed)
        {
            switch (op)
            {
                case ModifierOp.BaseOverride:
                    overrides.Add(new OverrideCandidate(sourceTier, priority, ownerModId, sequence, value));
                    break;
                case ModifierOp.FlatAdd:
                    flatAdd += value;
                    break;
                case ModifierOp.PercentAdd:
                    percentAdd += value;
                    break;
                case ModifierOp.Multiply:
                    multiply *= value;
                    break;
                case ModifierOp.Clamp:
                    float candidate = Math.Max(minAllowed, value);
                    if (candidate < clampUpper) clampUpper = candidate;
                    break;
            }
        }

        private static void GetLocomotiveBounds(LocomotiveStat stat, out float min, out float max)
        {
            switch (stat)
            {
                case LocomotiveStat.SpeedCurveBase:
                case LocomotiveStat.DistanceSpeedScale:
                case LocomotiveStat.WeightPenaltyFactor:
                case LocomotiveStat.OverheatRate:
                case LocomotiveStat.CoolingEfficiency:
                case LocomotiveStat.BrakeResponse:
                    min = 0f; max = 100f; break;
                case LocomotiveStat.OverheatCapacity:
                    min = 1f; max = 10000f; break;
                case LocomotiveStat.MaxCarriageCount:
                    min = 1f; max = 64f; break;
                default:
                    min = 0f; max = 100000f; break;
            }
        }

        private static void GetWagonBounds(WagonStat stat, out float min, out float max)
        {
            switch (stat)
            {
                case WagonStat.CraftSpeed:
                case WagonStat.MiningSpeed:
                case WagonStat.ResourceEfficiency:
                    min = 0.05f; max = 100f; break;
                case WagonStat.StorageCapacity:
                case WagonStat.TankCapacity:
                    min = 0f; max = 10000f; break;
                case WagonStat.EffectRadius:
                    min = 0f; max = 64f; break;
                case WagonStat.OverheatThreshold:
                    min = 1f; max = 10000f; break;
                case WagonStat.EffectiveLevelBonus:
                    min = -10f; max = 32f; break;
                default:
                    min = 0f; max = 100000f; break;
            }
        }

        private void ValidateCommonRegistration(
            string ownerModId,
            ModEnvironment modEnv,
            ResourceId targetId,
            ModifierOp operation,
            float value,
            EventPriority priority)
        {
            if (string.IsNullOrWhiteSpace(ownerModId))
                throw new ArgumentException("ownerModId must be non-empty.", nameof(ownerModId));
            if (modEnv != ModEnvironment.Both)
                throw new InvalidOperationException(
                    "Modifiers: Mod '" + ownerModId + "' (environment: \"" + modEnv + "\") cannot register gameplay modifiers; environment must be \"both\".");
            if (!targetId.IsValid)
                throw new ArgumentException("Target ResourceId must be valid.", nameof(targetId));
            if (!Enum.IsDefined(typeof(ModifierOp), operation))
                throw new ArgumentOutOfRangeException(nameof(operation), "Invalid ModifierOp.");
            if (!Enum.IsDefined(typeof(EventPriority), priority) || priority == EventPriority.Monitor)
                throw new ArgumentOutOfRangeException(nameof(priority), "Modifier priority must be valid and cannot be Monitor.");
            if (float.IsNaN(value) || float.IsInfinity(value))
                throw new ArgumentOutOfRangeException(nameof(value), "Modifier value must be finite.");
            if ((operation == ModifierOp.Multiply || operation == ModifierOp.Clamp) && value < 0f)
                throw new ArgumentOutOfRangeException(nameof(value), "Multiply and Clamp modifier values must be >= 0.");
        }

        private void EnsureNotFrozen()
        {
            if (_isFrozen)
                throw new InvalidOperationException("Modifiers registry is frozen; registrations are only permitted during OnInitialize.");
        }

        private List<LocomotiveModifierRule> SortedLocoRulesUnsafe()
        {
            var copy = new List<LocomotiveModifierRule>(_locoRules);
            copy.Sort((a, b) =>
            {
                int t = a.TargetId.CompareTo(b.TargetId);
                if (t != 0) return t;
                int s = ((int)a.Stat).CompareTo((int)b.Stat);
                if (s != 0) return s;
                int o = ((int)a.Operation).CompareTo((int)b.Operation);
                if (o != 0) return o;
                int p = ((int)a.Priority).CompareTo((int)b.Priority);
                if (p != 0) return p;
                int m = string.CompareOrdinal(a.OwnerModId, b.OwnerModId);
                return m != 0 ? m : a.Sequence.CompareTo(b.Sequence);
            });
            return copy;
        }

        private List<WagonModifierRule> SortedWagonRulesUnsafe()
        {
            var copy = new List<WagonModifierRule>(_wagonRules);
            copy.Sort((a, b) =>
            {
                int t = a.TargetId.CompareTo(b.TargetId);
                if (t != 0) return t;
                int lvl = (a.OnlyAtLevel ?? 0).CompareTo(b.OnlyAtLevel ?? 0);
                if (lvl != 0) return lvl;
                int s = ((int)a.Stat).CompareTo((int)b.Stat);
                if (s != 0) return s;
                int o = ((int)a.Operation).CompareTo((int)b.Operation);
                if (o != 0) return o;
                int p = ((int)a.Priority).CompareTo((int)b.Priority);
                if (p != 0) return p;
                int m = string.CompareOrdinal(a.OwnerModId, b.OwnerModId);
                return m != 0 ? m : a.Sequence.CompareTo(b.Sequence);
            });
            return copy;
        }

        private List<StartingTrainModifierEntry> SortedStartingTrainModifiersUnsafe()
        {
            var copy = new List<StartingTrainModifierEntry>(_startingTrainModifiers);
            copy.Sort((a, b) =>
            {
                int p = ((int)a.Priority).CompareTo((int)b.Priority);
                if (p != 0) return p;
                int m = string.CompareOrdinal(a.OwnerModId, b.OwnerModId);
                return m != 0 ? m : a.Sequence.CompareTo(b.Sequence);
            });
            return copy;
        }

        private readonly struct OverrideCandidate
        {
            public byte SourceTier { get; }
            public EventPriority Priority { get; }
            public string OwnerModId { get; }
            public long Sequence { get; }
            public float Value { get; }

            public OverrideCandidate(byte sourceTier, EventPriority priority, string ownerModId, long sequence, float value)
            {
                SourceTier = sourceTier;
                Priority = priority;
                OwnerModId = ownerModId;
                Sequence = sequence;
                Value = value;
            }
        }

        private sealed class ScopedModifierRegistry : IVanillaTrainModifierRegistry
        {
            private readonly VanillaTrainModifierStore _store;
            private readonly string _modId;
            private readonly ModEnvironment _modEnv;

            public bool IsFrozen => _store.IsFrozen;

            public ScopedModifierRegistry(VanillaTrainModifierStore store, string modId, ModEnvironment modEnv)
            {
                _store = store;
                _modId = modId;
                _modEnv = modEnv;
            }

            public void RegisterLocomotiveModifier(ResourceId targetLocomotiveId, LocomotiveStat stat, ModifierOp operation, float value)
                => _store.RegisterLocomotiveModifier(_modId, _modEnv, targetLocomotiveId, stat, operation, value, EventPriority.Normal);

            public void RegisterLocomotiveModifier(ResourceId targetLocomotiveId, LocomotiveStat stat, ModifierOp operation, float value, EventPriority priority)
                => _store.RegisterLocomotiveModifier(_modId, _modEnv, targetLocomotiveId, stat, operation, value, priority);

            public void RegisterWagonModifier(ResourceId targetWagonId, WagonStat stat, ModifierOp operation, float value)
                => _store.RegisterWagonModifier(_modId, _modEnv, targetWagonId, null, stat, operation, value, EventPriority.Normal);

            public void RegisterWagonModifier(ResourceId targetWagonId, WagonStat stat, ModifierOp operation, float value, EventPriority priority)
                => _store.RegisterWagonModifier(_modId, _modEnv, targetWagonId, null, stat, operation, value, priority);

            public void RegisterWagonModifierAtLevel(ResourceId targetWagonId, int level, WagonStat stat, ModifierOp operation, float value, EventPriority priority)
                => _store.RegisterWagonModifier(_modId, _modEnv, targetWagonId, level, stat, operation, value, priority);

            public void RegisterStartingTrainModifier(StartingTrainModifier modifier)
                => _store.RegisterStartingTrainModifier(_modId, _modEnv, modifier, EventPriority.Normal);

            public void RegisterStartingTrainModifier(StartingTrainModifier modifier, EventPriority priority)
                => _store.RegisterStartingTrainModifier(_modId, _modEnv, modifier, priority);
        }
    }
}
